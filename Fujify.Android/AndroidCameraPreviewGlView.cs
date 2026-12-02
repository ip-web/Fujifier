using System;
using System.Runtime.InteropServices;
using System.Threading;
using Android.Graphics;
using Android.Opengl;
using Android.Util;
using Android.Views;
using Avalonia.Threading;
using Fujify.Controls;
using Fujify.Services.Camera;
using Java.Nio;
using SkiaSharp;

namespace Fujify.Android
{
    internal sealed class AndroidCameraViewfinderFactory : ICameraViewfinderPlatformFactory
    {
        public ICameraViewfinderHost? CreateViewfinderHost()
        {
            return new AndroidCameraPreviewGlView();
        }

        public void DestroyViewfinderHost(ICameraViewfinderHost host)
        {
            host.RequestDestroySurface();
        }
    }

    /// <summary>
    /// Headless zero-copy OpenGL ES 2.0/3.0 camera viewfinder renderer that executes inside Avalonia's Skia GL context
    /// via ICameraViewfinderSkiaHost, rendering SurfaceTexture + 2D-tiled 17x17x17 3D LUT + optical shaders into an
    /// offscreen FBO texture drawn by Skia underneath all camera HUD controls, grids, level, and shutters,
    /// plus simultaneous hardware MediaCodec pass when recording video.
    /// </summary>
    internal sealed class AndroidCameraPreviewGlView : Java.Lang.Object,
        SurfaceTexture.IOnFrameAvailableListener,
        ICameraViewfinderSkiaHost
    {
        private const string LogTag = "FujifierCamGL";
        private const int LegacyLutSize = RealTimeFilmPreviewRenderer.CubeSize; // 33
        private const uint GlTexture2dTarget = 0x0DE1;
        private const uint GlRgba8SizedFormat = 0x8058;
        private const int GlRgba16fInternalFormat = 0x881A;
        private const int GlHalfFloatType = 0x140B;
        private const int GlViewportEnum = 0x0BA2;
        private const int GlCullFaceEnum = 0x0B44;
        private const int GlArrayBufferBindingEnum = 0x8894;

        private struct GpuShaderParams
        {
            public CameraGpuLutMode Mode;
            public int LutSize;
            public int LutCols;
            public int AtlasW;
            public int AtlasH;
            public float[] WbMat;
            public float ExposureGain;
            public float AcrosR, AcrosG, AcrosB;
            public float DrK;
            public float LutBlend;
            public float ContrastSlope;
            public float Contrast, Shadows, Highlights, Blacks, Whites;
            public float SatMult, VibAmt;
            public float UseDirectLinear;
            public float BleachBypass, Fade;
            public bool HasCurves;
            public OpticalShaderParams Optical;
        }

        private readonly object _stateLock = new();
        private readonly float[] _stMatrix = new float[16];
        private ushort[]? _pendingLutRgba16f;
        private byte[]? _pendingLutRgba8;
        private int _pendingLutW = 216;
        private int _pendingLutH = 198;
        private byte[]? _pendingCurveRgba;
        private bool _lutDirty = true;
        private bool _curveDirty;
        private bool _hasPipelinePayload;
        private string _packedLutCacheKey = "";
        private bool _useHalfFloatLut = true;
        private bool _opticalDirty = true;
        private GpuShaderParams _shaderParams = CreateDefaultShaderParams();

        private int _streamW = 1440;
        private int _streamH = 1080;
        private int _frameW = 1080;
        private int _frameH = 1440;
        private int _outputW;
        private int _outputH;
        private bool _mirrorH;
        private volatile bool _hasNewFrame;
        private volatile bool _isDestroyed;
        private bool _hasRenderedOutput;

        private global::Android.Opengl.EGLDisplay? _eglDisplay;
        private global::Android.Opengl.EGLContext? _eglContext;
        private global::Android.Opengl.EGLConfig? _eglConfig;
        private bool _ownsOffscreenPbuffer;
        private global::Android.Opengl.EGLSurface? _pbufferSurface;

        private int _programId;
        private int _vboId;
        private int _fboId;
        private int _outputTexId;
        private int _cameraTexId;
        private int _lutTexId;
        private int _curveTexId;
        private int _uStMatrixLoc;
        private int _uCamTexLoc;
        private int _uLutTexLoc;
        private int _uCurveTexLoc;
        private int _uTexelSizeLoc;
        private int _uModeLoc;
        private int _uLutDimLoc;
        private int _uWbRow0Loc;
        private int _uWbRow1Loc;
        private int _uWbRow2Loc;
        private int _uExpAcrosLoc;
        private int _uTone0Loc;
        private int _uTone1Loc;
        private int _uColorLoc;
        private int _uBleachLoc;
        private int _uHdfLoc;
        private int _uHalationLoc;
        private int _uFadeLoc;
        private int _uGrainLoc;
        private int _uTimeLoc;
        private int _uHasCurvesLoc;
        private int _aPosLoc;
        private int _aTexLoc;

        private SurfaceTexture? _surfaceTexture;
        private Surface? _previewSurface;
        private GRContext? _cachedSkiaGrContext;
        private SKImage? _cachedOutputSkImage;
        private SKBitmap? _swFallbackBitmap;
        private byte[]? _swReadPixelsBuf;
        private readonly SKPaint _blackBgPaint = new() { Color = SKColors.Black, Style = SKPaintStyle.Fill };

        private AndroidCameraVideoRecorder? _activeRecorder;
        private AndroidCameraVideoRecorder? _pendingDetachRecorder;
        private global::Android.Opengl.EGLSurface? _videoEglSurface;

        private Action? _invalidateVisual;
        private long _invalidatePendingSinceMs;

        public event Action<Surface>? PreviewSurfaceReady;
        public event Action? PreviewSurfaceDestroyed;

        public bool IsGpuSurfaceReady => _previewSurface != null && _previewSurface.IsValid && !_isDestroyed;
        public Surface? PreviewSurface => _isDestroyed ? null : _previewSurface;
        public bool HasPendingRenderWork => !_isDestroyed && (_hasNewFrame || _lutDirty || _opticalDirty || _curveDirty || !_hasRenderedOutput);

        private static GpuShaderParams CreateDefaultShaderParams() => new()
        {
            Mode = CameraGpuLutMode.Neutral,
            LutSize = 33,
            LutCols = 6,
            AtlasW = 198,
            AtlasH = 198,
            WbMat = [1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f],
            ExposureGain = 1f,
            AcrosR = 1f,
            AcrosG = 1f,
            AcrosB = 1f,
            LutBlend = 1f,
            ContrastSlope = 1f,
            SatMult = 1f
        };

        public AndroidCameraPreviewGlView()
        {
            global::Android.Opengl.Matrix.SetIdentityM(_stMatrix, 0);
            (_pendingLutRgba16f, _pendingLutRgba8, _pendingLutW, _pendingLutH) = BuildIdentityLutAtlas(33);
        }

        public void AttachInvalidateAction(Action? invalidateVisual)
        {
            Interlocked.Exchange(ref _invalidatePendingSinceMs, 0);
            _invalidateVisual = invalidateVisual;
            if (invalidateVisual != null)
            {
                TriggerInvalidate();
            }
        }

        public void ClearPendingInvalidate()
        {
            Interlocked.Exchange(ref _invalidatePendingSinceMs, 0);
        }

        public void UpdateLutAndOpticalParams(float[] rgbCube, OpticalShaderParams optical)
        {
            lock (_stateLock)
            {
                if (_hasPipelinePayload)
                {
                    _shaderParams.Optical = optical;
                    _opticalDirty = true;
                    TriggerInvalidate();
                    return;
                }
            }

            if (rgbCube != null && rgbCube.Length >= LegacyLutSize * LegacyLutSize * LegacyLutSize * 3)
            {
                int n = LegacyLutSize;
                int cols = (int)Math.Ceiling(Math.Sqrt(n));
                int rows = (n + cols - 1) / cols;
                int atlasW = cols * n;
                int atlasH = rows * n;
                ushort[] halfRgba = new ushort[atlasW * atlasH * 4];
                byte[] byteRgba = new byte[atlasW * atlasH * 4];
                ushort oneHalf = BitConverter.HalfToUInt16Bits((System.Half)1f);

                for (int b = 0; b < n; b++)
                {
                    int row = b / cols;
                    int col = b - row * cols;
                    for (int g = 0; g < n; g++)
                    {
                        for (int r = 0; r < n; r++)
                        {
                            int srcIdx = ((r * n + g) * n + b) * 3;
                            int dstX = col * n + r;
                            int dstY = row * n + g;
                            int dstIdx = (dstY * atlasW + dstX) * 4;

                            float cr = Math.Clamp(rgbCube[srcIdx], 0f, 1f);
                            float cg = Math.Clamp(rgbCube[srcIdx + 1], 0f, 1f);
                            float cb = Math.Clamp(rgbCube[srcIdx + 2], 0f, 1f);

                            halfRgba[dstIdx] = BitConverter.HalfToUInt16Bits((System.Half)cr);
                            halfRgba[dstIdx + 1] = BitConverter.HalfToUInt16Bits((System.Half)cg);
                            halfRgba[dstIdx + 2] = BitConverter.HalfToUInt16Bits((System.Half)cb);
                            halfRgba[dstIdx + 3] = oneHalf;

                            byteRgba[dstIdx] = (byte)Math.Clamp((int)(cr * 255f + 0.5f), 0, 255);
                            byteRgba[dstIdx + 1] = (byte)Math.Clamp((int)(cg * 255f + 0.5f), 0, 255);
                            byteRgba[dstIdx + 2] = (byte)Math.Clamp((int)(cb * 255f + 0.5f), 0, 255);
                            byteRgba[dstIdx + 3] = 255;
                        }
                    }
                }
                lock (_stateLock)
                {
                    _pendingLutRgba16f = halfRgba;
                    _pendingLutRgba8 = byteRgba;
                    _pendingLutW = atlasW;
                    _pendingLutH = atlasH;
                    _lutDirty = true;
                    _shaderParams.Mode = CameraGpuLutMode.PrebakedCompositeSrgb;
                    _shaderParams.LutSize = n;
                    _shaderParams.LutCols = cols;
                    _shaderParams.AtlasW = atlasW;
                    _shaderParams.AtlasH = atlasH;
                    _shaderParams.Optical = optical;
                    _opticalDirty = true;
                }
            }
            else
            {
                lock (_stateLock)
                {
                    _shaderParams.Optical = optical;
                    _opticalDirty = true;
                }
            }
            TriggerInvalidate();
        }

        public void UpdatePipelinePayload(CameraGpuPipelinePayload payload)
        {
            if (payload == null) return;

            bool needPackLut = payload.LutDataRgb != null &&
                               payload.LutSize >= 2 &&
                               payload.LutDataRgb.Length >= payload.LutSize * payload.LutSize * payload.LutSize * 3 &&
                               (!string.Equals(_packedLutCacheKey, payload.LutCacheKey, StringComparison.Ordinal) ||
                                payload.Mode == CameraGpuLutMode.PrebakedCompositeSrgb);

            ushort[]? newHalf = null;
            byte[]? newByte = null;
            int n = Math.Max(2, payload.LutSize > 0 ? payload.LutSize : _shaderParams.LutSize);
            int cols = (int)Math.Ceiling(Math.Sqrt(n));
            int rows = (n + cols - 1) / cols;
            int atlasW = cols * n;
            int atlasH = rows * n;

            if (needPackLut && payload.LutDataRgb != null)
            {
                float[] data = payload.LutDataRgb;
                newHalf = new ushort[atlasW * atlasH * 4];
                newByte = new byte[atlasW * atlasH * 4];
                ushort oneHalf = BitConverter.HalfToUInt16Bits((System.Half)1f);

                for (int b = 0; b < n; b++)
                {
                    int row = b / cols;
                    int col = b - row * cols;
                    for (int g = 0; g < n; g++)
                    {
                        for (int r = 0; r < n; r++)
                        {
                            int srcIdx = ((b * n + g) * n + r) * 3;
                            int dstX = col * n + r;
                            int dstY = row * n + g;
                            int dstIdx = (dstY * atlasW + dstX) * 4;

                            float cr = Math.Clamp(data[srcIdx], 0f, 1f);
                            float cg = Math.Clamp(data[srcIdx + 1], 0f, 1f);
                            float cb = Math.Clamp(data[srcIdx + 2], 0f, 1f);

                            newHalf[dstIdx] = BitConverter.HalfToUInt16Bits((System.Half)cr);
                            newHalf[dstIdx + 1] = BitConverter.HalfToUInt16Bits((System.Half)cg);
                            newHalf[dstIdx + 2] = BitConverter.HalfToUInt16Bits((System.Half)cb);
                            newHalf[dstIdx + 3] = oneHalf;

                            newByte[dstIdx] = (byte)Math.Clamp((int)(cr * 255f + 0.5f), 0, 255);
                            newByte[dstIdx + 1] = (byte)Math.Clamp((int)(cg * 255f + 0.5f), 0, 255);
                            newByte[dstIdx + 2] = (byte)Math.Clamp((int)(cb * 255f + 0.5f), 0, 255);
                            newByte[dstIdx + 3] = 255;
                        }
                    }
                }
            }

            lock (_stateLock)
            {
                _hasPipelinePayload = true;
                if (newHalf != null && newByte != null)
                {
                    _pendingLutRgba16f = newHalf;
                    _pendingLutRgba8 = newByte;
                    _pendingLutW = atlasW;
                    _pendingLutH = atlasH;
                    _packedLutCacheKey = payload.LutCacheKey;
                    _lutDirty = true;
                }
                else if (payload.LutDataRgb != null && payload.LutSize >= 2)
                {
                    // Reuse cached dimensions matching this packed key
                    atlasW = cols * n;
                    atlasH = rows * n;
                }

                if (payload.Curve1DRgba != null && payload.Curve1DRgba.Length >= 257 * 4)
                {
                    _pendingCurveRgba = payload.Curve1DRgba;
                    _curveDirty = true;
                }

                _shaderParams = new GpuShaderParams
                {
                    Mode = payload.Mode,
                    LutSize = n,
                    LutCols = cols,
                    AtlasW = atlasW,
                    AtlasH = atlasH,
                    WbMat = payload.WbMatrix3x3,
                    ExposureGain = payload.ExposureGain,
                    AcrosR = payload.AcrosR,
                    AcrosG = payload.AcrosG,
                    AcrosB = payload.AcrosB,
                    DrK = payload.DrK,
                    LutBlend = payload.LutBlend,
                    ContrastSlope = payload.ContrastSlope,
                    Contrast = payload.Contrast,
                    Shadows = payload.Shadows,
                    Highlights = payload.Highlights,
                    Blacks = payload.Blacks,
                    Whites = payload.Whites,
                    SatMult = payload.SatMult,
                    VibAmt = payload.VibAmt,
                    UseDirectLinear = payload.UseDirectLinearInput ? 1f : 0f,
                    BleachBypass = payload.BleachBypass,
                    Fade = payload.Fade,
                    HasCurves = payload.Curve1DRgba != null,
                    Optical = payload.Optical
                };
                _opticalDirty = true;
            }
            TriggerInvalidate();
        }

        public void SetStreamSize(int streamWidth, int streamHeight)
        {
            _streamW = Math.Max(1, streamWidth);
            _streamH = Math.Max(1, streamHeight);
            try
            {
                _surfaceTexture?.SetDefaultBufferSize(_streamW, _streamH);
            }
            catch { }
            TriggerInvalidate();
        }

        public void SetFrameGeometry(int frameWidth, int frameHeight, bool mirrorHorizontal)
        {
            _frameW = Math.Max(1, frameWidth);
            _frameH = Math.Max(1, frameHeight);
            _mirrorH = mirrorHorizontal;
            TriggerInvalidate();
        }

        public void AttachVideoRecorder(AndroidCameraVideoRecorder? recorder)
        {
            lock (_stateLock)
            {
                if (_activeRecorder != null && !ReferenceEquals(_activeRecorder, recorder))
                {
                    _pendingDetachRecorder = _activeRecorder;
                }
                _activeRecorder = recorder;
            }
            TriggerInvalidate();
        }

        public void RequestDestroySurface()
        {
            _isDestroyed = true;
            _invalidateVisual = null;
            PreviewSurfaceDestroyed?.Invoke();
            ReleaseVideoEglSurface();
            ReleaseOutputSkImage();

            var surf = _previewSurface;
            _previewSurface = null;
            var st = _surfaceTexture;
            _surfaceTexture = null;
            try { surf?.Release(); } catch { }
            try { st?.Release(); } catch { }

            if (_ownsOffscreenPbuffer)
            {
                ReleaseOffscreenPbufferContext();
            }
            _swFallbackBitmap?.Dispose();
            _swFallbackBitmap = null;
            _blackBgPaint.Dispose();
        }

        public void OnFrameAvailable(SurfaceTexture? surfaceTexture)
        {
            if (_isDestroyed) return;
            _hasNewFrame = true;
            TriggerInvalidate();
        }

        private void TriggerInvalidate()
        {
            if (_isDestroyed) return;
            var action = _invalidateVisual;
            if (action == null) return;
            long now = Environment.TickCount64;
            long prev = Interlocked.Read(ref _invalidatePendingSinceMs);
            if (prev == 0 || now - prev > 120)
            {
                if (Interlocked.CompareExchange(ref _invalidatePendingSinceMs, now, prev) == prev)
                {
                    action();
                }
            }
        }

        public bool RenderSkiaFrame(SKCanvas canvas, GRContext? grContext, SKRect destBounds)
        {
            Interlocked.Exchange(ref _invalidatePendingSinceMs, 0);
            if (_isDestroyed || destBounds.Width <= 0 || destBounds.Height <= 0)
            {
                return false;
            }

            try
            {
                if (grContext != null && grContext.Backend == GRBackend.OpenGL)
                {
                    return RenderOnSkiaOpenGl(canvas, grContext, destBounds);
                }

                return RenderOnSoftwareFallback(canvas, destBounds);
            }
            catch (Exception ex)
            {
                Log.Warn(LogTag, $"RenderSkiaFrame error: {ex.Message}");
                return false;
            }
        }

        private bool RenderOnSkiaOpenGl(SKCanvas canvas, GRContext grContext, SKRect destBounds)
        {
            var curCtx = EGL14.EglGetCurrentContext();
            var curDisp = EGL14.EglGetCurrentDisplay();
            var curDraw = EGL14.EglGetCurrentSurface(EGL14.EglDraw);
            var curRead = EGL14.EglGetCurrentSurface(EGL14.EglRead);
            if (curCtx == null || curCtx == EGL14.EglNoContext || curDisp == null)
            {
                return false;
            }

            int[] oldFbo = new int[1];
            int[] oldVp = new int[4];
            int[] oldArrBuf = new int[1];
            GLES20.GlGetIntegerv(GLES20.GlFramebufferBinding, oldFbo, 0);
            GLES20.GlGetIntegerv(GlViewportEnum, oldVp, 0);
            GLES20.GlGetIntegerv(GlArrayBufferBindingEnum, oldArrBuf, 0);

            bool touchedRawGl = false;

            if (_ownsOffscreenPbuffer)
            {
                ReleaseOffscreenPbufferContext();
            }

            bool sameContext = _eglContext != null && curCtx.Equals(_eglContext);
            if (!sameContext || _programId == 0 || _surfaceTexture == null)
            {
                ReleaseOutputSkImage();
                ReleaseVideoEglSurface();
                CaptureEglConfig(curDisp, curCtx);
                _eglDisplay = curDisp;
                _eglContext = curCtx;
                InitGlResourcesInCurrentContext();
                touchedRawGl = true;
            }

            EnsureOffscreenFboSized(_frameW, _frameH, grContext, ref touchedRawGl);

            bool needRedraw = _hasNewFrame || _lutDirty || _curveDirty || _opticalDirty || !_hasRenderedOutput;
            if (needRedraw && _surfaceTexture != null && _programId != 0 && _fboId != 0)
            {
                touchedRawGl = true;
                bool frameUpdated = false;
                if (_hasNewFrame)
                {
                    _hasNewFrame = false;
                    try
                    {
                        _surfaceTexture.UpdateTexImage();
                        _surfaceTexture.GetTransformMatrix(_stMatrix);
                        frameUpdated = true;
                    }
                    catch (Exception ex)
                    {
                        Log.Warn(LogTag, $"UpdateTexImage error: {ex.Message}");
                    }
                }

                bool lutUploaded = UploadPendingLutIfDirty();

                if (frameUpdated || (_hasRenderedOutput && (lutUploaded || _opticalDirty)))
                {
                    GpuShaderParams shaderParams;
                    AndroidCameraVideoRecorder? rec;
                    bool shouldReleaseVideoSurf;
                    lock (_stateLock)
                    {
                        shaderParams = _shaderParams;
                        _opticalDirty = false;
                        rec = _activeRecorder;
                        shouldReleaseVideoSurf = _pendingDetachRecorder != null || rec == null;
                        _pendingDetachRecorder = null;
                    }

                    if (shouldReleaseVideoSurf && rec == null)
                    {
                        ReleaseVideoEglSurface();
                    }

                    PrepareCleanGlPassState();
                    GLES20.GlBindFramebuffer(GLES20.GlFramebuffer, _fboId);
                    GLES20.GlViewport(0, 0, _outputW, _outputH);
                    GLES20.GlClearColor(0f, 0f, 0f, 1f);
                    GLES20.GlClear(GLES20.GlColorBufferBit);
                    DrawQuadPass(_outputW, _outputH, shaderParams);
                    _hasRenderedOutput = true;

                    if (rec?.InputSurface != null && _eglConfig != null && curDraw != null && curRead != null)
                    {
                        RenderVideoEncoderFrame(curDisp, curDraw, curRead, curCtx, rec, shaderParams);
                    }
                }
            }

            if (touchedRawGl)
            {
                GLES20.GlBindBuffer(GLES20.GlArrayBuffer, oldArrBuf[0]);
                GLES20.GlBindFramebuffer(GLES20.GlFramebuffer, oldFbo[0]);
                GLES20.GlViewport(oldVp[0], oldVp[1], oldVp[2], oldVp[3]);
                GLES20.GlActiveTexture(GLES20.GlTexture0);
                grContext.ResetContext();
            }

            canvas.DrawRect(destBounds, _blackBgPaint);

            if (_hasRenderedOutput && _outputTexId != 0 && _outputW > 0 && _outputH > 0)
            {
                var skImg = EnsureCachedOutputSkImage(grContext);
                if (skImg != null)
                {
                    var drawRect = ComputeAspectFitRect(destBounds, _outputW, _outputH);
                    canvas.DrawImage(skImg, drawRect, new SKSamplingOptions(SKFilterMode.Linear));
                }
                else
                {
                    ReadFboToBitmapFallback(canvas, destBounds);
                }
            }

            return true;
        }

        private void ReadFboToBitmapFallback(SKCanvas canvas, SKRect destBounds)
        {
            if (_fboId == 0 || _outputW <= 0 || _outputH <= 0) return;
            try
            {
                int needed = _outputW * _outputH * 4;
                if (_swReadPixelsBuf == null || _swReadPixelsBuf.Length != needed)
                {
                    _swReadPixelsBuf = new byte[needed];
                }
                int[] prevFbo = new int[1];
                GLES20.GlGetIntegerv(GLES20.GlFramebufferBinding, prevFbo, 0);
                GLES20.GlBindFramebuffer(GLES20.GlFramebuffer, _fboId);
                using var bb = ByteBuffer.Wrap(_swReadPixelsBuf);
                bb.Position(0);
                GLES20.GlReadPixels(0, 0, _outputW, _outputH, GLES20.GlRgba, GLES20.GlUnsignedByte, bb);
                GLES20.GlBindFramebuffer(GLES20.GlFramebuffer, prevFbo[0]);

                if (_swFallbackBitmap == null || _swFallbackBitmap.Width != _outputW || _swFallbackBitmap.Height != _outputH)
                {
                    _swFallbackBitmap?.Dispose();
                    _swFallbackBitmap = new SKBitmap(_outputW, _outputH, SKColorType.Rgba8888, SKAlphaType.Premul);
                }
                IntPtr ptr = _swFallbackBitmap.GetPixels();
                if (ptr != IntPtr.Zero)
                {
                    int rowBytes = _outputW * 4;
                    for (int y = 0; y < _outputH; y++)
                    {
                        Marshal.Copy(_swReadPixelsBuf, (_outputH - 1 - y) * rowBytes, IntPtr.Add(ptr, y * rowBytes), rowBytes);
                    }
                    _swFallbackBitmap.NotifyPixelsChanged();
                    var drawRect = ComputeAspectFitRect(destBounds, _outputW, _outputH);
                    canvas.DrawBitmap(_swFallbackBitmap, drawRect);
                }
            }
            catch (Exception ex)
            {
                Log.Warn(LogTag, $"ReadFboToBitmapFallback error: {ex.Message}");
            }
        }

        private bool RenderOnSoftwareFallback(SKCanvas canvas, SKRect destBounds)
        {
            if (!EnsureOffscreenPbufferContext())
            {
                return false;
            }

            if (EGL14.EglMakeCurrent(_eglDisplay, _pbufferSurface, _pbufferSurface, _eglContext))
            {
                if (_programId == 0 || _surfaceTexture == null)
                {
                    InitGlResourcesInCurrentContext();
                }

                bool dummyTouched = false;
                EnsureOffscreenFboSized(_frameW, _frameH, null, ref dummyTouched);

                if (_hasNewFrame && _surfaceTexture != null)
                {
                    _hasNewFrame = false;
                    try
                    {
                        _surfaceTexture.UpdateTexImage();
                        _surfaceTexture.GetTransformMatrix(_stMatrix);
                    }
                    catch { }
                }

                UploadPendingLutIfDirty();

                if (_surfaceTexture != null && _programId != 0 && _fboId != 0)
                {
                    GpuShaderParams shaderParams;
                    lock (_stateLock)
                    {
                        shaderParams = _shaderParams;
                        _opticalDirty = false;
                    }

                    PrepareCleanGlPassState();
                    GLES20.GlBindFramebuffer(GLES20.GlFramebuffer, _fboId);
                    GLES20.GlViewport(0, 0, _outputW, _outputH);
                    GLES20.GlClearColor(0f, 0f, 0f, 1f);
                    GLES20.GlClear(GLES20.GlColorBufferBit);
                    DrawQuadPass(_outputW, _outputH, shaderParams);
                    GLES20.GlFinish();

                    int needed = _outputW * _outputH * 4;
                    if (_swReadPixelsBuf == null || _swReadPixelsBuf.Length != needed)
                    {
                        _swReadPixelsBuf = new byte[needed];
                    }
                    using var bb = ByteBuffer.Wrap(_swReadPixelsBuf);
                    bb.Position(0);
                    GLES20.GlReadPixels(0, 0, _outputW, _outputH, GLES20.GlRgba, GLES20.GlUnsignedByte, bb);

                    if (_swFallbackBitmap == null || _swFallbackBitmap.Width != _outputW || _swFallbackBitmap.Height != _outputH)
                    {
                        _swFallbackBitmap?.Dispose();
                        _swFallbackBitmap = new SKBitmap(_outputW, _outputH, SKColorType.Rgba8888, SKAlphaType.Premul);
                    }

                    IntPtr ptr = _swFallbackBitmap.GetPixels();
                    if (ptr != IntPtr.Zero)
                    {
                        int rowBytes = _outputW * 4;
                        for (int y = 0; y < _outputH; y++)
                        {
                            int srcRow = (_outputH - 1 - y) * rowBytes;
                            Marshal.Copy(_swReadPixelsBuf, srcRow, IntPtr.Add(ptr, y * rowBytes), rowBytes);
                        }
                        _swFallbackBitmap.NotifyPixelsChanged();
                        _hasRenderedOutput = true;
                    }

                    GLES20.GlBindFramebuffer(GLES20.GlFramebuffer, 0);
                }

                EGL14.EglMakeCurrent(_eglDisplay, EGL14.EglNoSurface, EGL14.EglNoSurface, EGL14.EglNoContext);
            }

            canvas.DrawRect(destBounds, _blackBgPaint);
            if (_hasRenderedOutput && _swFallbackBitmap != null)
            {
                var drawRect = ComputeAspectFitRect(destBounds, _outputW, _outputH);
                canvas.DrawBitmap(_swFallbackBitmap, drawRect);
            }
            return true;
        }

        private static SKRect ComputeAspectFitRect(SKRect bounds, int srcW, int srcH)
        {
            double srcAspect = (double)srcW / Math.Max(1, srcH);
            double dstAspect = bounds.Width / Math.Max(1f, bounds.Height);
            float drawW, drawH, drawX, drawY;
            if (dstAspect > srcAspect)
            {
                drawH = bounds.Height;
                drawW = (float)(drawH * srcAspect);
                drawX = bounds.Left + (bounds.Width - drawW) * 0.5f;
                drawY = bounds.Top;
            }
            else
            {
                drawW = bounds.Width;
                drawH = (float)(drawW / srcAspect);
                drawX = bounds.Left;
                drawY = bounds.Top + (bounds.Height - drawH) * 0.5f;
            }
            return SKRect.Create(drawX, drawY, drawW, drawH);
        }

        private void InitGlResourcesInCurrentContext()
        {
            string? glVer = GLES20.GlGetString(GLES20.GlVersion);
            _useHalfFloatLut = !string.IsNullOrEmpty(glVer) && glVer.Contains("OpenGL ES 3.", StringComparison.OrdinalIgnoreCase);

            CompileProgram();
            InitQuadVbo();

            int[] tex = new int[4];
            GLES20.GlGenTextures(4, tex, 0);
            _cameraTexId = tex[0];
            _lutTexId = tex[1];
            _outputTexId = tex[2];
            _curveTexId = tex[3];

            int[] fbos = new int[1];
            GLES20.GlGenFramebuffers(1, fbos, 0);
            _fboId = fbos[0];

            GLES20.GlBindTexture(GLES11Ext.GlTextureExternalOes, _cameraTexId);
            GLES20.GlTexParameteri(GLES11Ext.GlTextureExternalOes, GLES20.GlTextureMinFilter, GLES20.GlLinear);
            GLES20.GlTexParameteri(GLES11Ext.GlTextureExternalOes, GLES20.GlTextureMagFilter, GLES20.GlLinear);
            GLES20.GlTexParameteri(GLES11Ext.GlTextureExternalOes, GLES20.GlTextureWrapS, GLES20.GlClampToEdge);
            GLES20.GlTexParameteri(GLES11Ext.GlTextureExternalOes, GLES20.GlTextureWrapT, GLES20.GlClampToEdge);
            GLES20.GlBindTexture(GLES11Ext.GlTextureExternalOes, 0);

            GLES20.GlBindTexture(GLES20.GlTexture2d, _lutTexId);
            GLES20.GlTexParameteri(GLES20.GlTexture2d, GLES20.GlTextureMinFilter, GLES20.GlLinear);
            GLES20.GlTexParameteri(GLES20.GlTexture2d, GLES20.GlTextureMagFilter, GLES20.GlLinear);
            GLES20.GlTexParameteri(GLES20.GlTexture2d, GLES20.GlTextureWrapS, GLES20.GlClampToEdge);
            GLES20.GlTexParameteri(GLES20.GlTexture2d, GLES20.GlTextureWrapT, GLES20.GlClampToEdge);
            GLES20.GlBindTexture(GLES20.GlTexture2d, 0);

            GLES20.GlBindTexture(GLES20.GlTexture2d, _curveTexId);
            GLES20.GlTexParameteri(GLES20.GlTexture2d, GLES20.GlTextureMinFilter, GLES20.GlLinear);
            GLES20.GlTexParameteri(GLES20.GlTexture2d, GLES20.GlTextureMagFilter, GLES20.GlLinear);
            GLES20.GlTexParameteri(GLES20.GlTexture2d, GLES20.GlTextureWrapS, GLES20.GlClampToEdge);
            GLES20.GlTexParameteri(GLES20.GlTexture2d, GLES20.GlTextureWrapT, GLES20.GlClampToEdge);
            GLES20.GlBindTexture(GLES20.GlTexture2d, 0);

            GLES20.GlBindTexture(GLES20.GlTexture2d, _outputTexId);
            GLES20.GlTexParameteri(GLES20.GlTexture2d, GLES20.GlTextureMinFilter, GLES20.GlLinear);
            GLES20.GlTexParameteri(GLES20.GlTexture2d, GLES20.GlTextureMagFilter, GLES20.GlLinear);
            GLES20.GlTexParameteri(GLES20.GlTexture2d, GLES20.GlTextureWrapS, GLES20.GlClampToEdge);
            GLES20.GlTexParameteri(GLES20.GlTexture2d, GLES20.GlTextureWrapT, GLES20.GlClampToEdge);
            GLES20.GlBindTexture(GLES20.GlTexture2d, 0);

            lock (_stateLock)
            {
                _lutDirty = true;
                _curveDirty = _pendingCurveRgba != null;
                _opticalDirty = true;
            }
            _outputW = 0;
            _outputH = 0;
            _hasRenderedOutput = false;

            var oldSurf = _previewSurface;
            var oldSt = _surfaceTexture;

            _surfaceTexture = new SurfaceTexture(_cameraTexId);
            _surfaceTexture.SetDefaultBufferSize(Math.Max(1, _streamW), Math.Max(1, _streamH));
            try
            {
                var mainLooper = global::Android.OS.Looper.MainLooper;
                if (mainLooper != null)
                {
                    _surfaceTexture.SetOnFrameAvailableListener(this, new global::Android.OS.Handler(mainLooper));
                }
                else
                {
                    _surfaceTexture.SetOnFrameAvailableListener(this);
                }
            }
            catch
            {
                _surfaceTexture.SetOnFrameAvailableListener(this);
            }
            _previewSurface = new Surface(_surfaceTexture);

            try { oldSurf?.Release(); } catch { }
            try { oldSt?.Release(); } catch { }

            var readySurf = _previewSurface;
            Dispatcher.UIThread.Post(() =>
            {
                if (!_isDestroyed && readySurf.IsValid)
                {
                    PreviewSurfaceReady?.Invoke(readySurf);
                }
            });
        }

        private void EnsureOffscreenFboSized(int targetW, int targetH, GRContext? grContext, ref bool touchedRawGl)
        {
            targetW = Math.Max(1, targetW);
            targetH = Math.Max(1, targetH);
            if (_outputTexId == 0 || _fboId == 0 || (_outputW == targetW && _outputH == targetH))
            {
                return;
            }

            touchedRawGl = true;
            if (grContext != null)
            {
                grContext.Flush();
            }
            ReleaseOutputSkImage();

            GLES20.GlBindTexture(GLES20.GlTexture2d, _outputTexId);
            GLES20.GlTexImage2D(
                GLES20.GlTexture2d, 0, GLES20.GlRgba,
                targetW, targetH, 0,
                GLES20.GlRgba, GLES20.GlUnsignedByte, null);
            GLES20.GlBindTexture(GLES20.GlTexture2d, 0);

            GLES20.GlBindFramebuffer(GLES20.GlFramebuffer, _fboId);
            GLES20.GlFramebufferTexture2D(
                GLES20.GlFramebuffer, GLES20.GlColorAttachment0,
                GLES20.GlTexture2d, _outputTexId, 0);

            _outputW = targetW;
            _outputH = targetH;
            _hasRenderedOutput = false;
        }

        private SKImage? EnsureCachedOutputSkImage(GRContext grContext)
        {
            if (_cachedOutputSkImage != null && ReferenceEquals(_cachedSkiaGrContext, grContext))
            {
                return _cachedOutputSkImage;
            }

            ReleaseOutputSkImage();
            if (_outputTexId == 0 || _outputW <= 0 || _outputH <= 0) return null;

            var glInfo = new GRGlTextureInfo(GlTexture2dTarget, (uint)_outputTexId, GlRgba8SizedFormat);
            using var backendTex = new GRBackendTexture(_outputW, _outputH, false, glInfo);
            _cachedOutputSkImage = SKImage.FromTexture(grContext, backendTex, GRSurfaceOrigin.BottomLeft, SKColorType.Rgba8888);
            if (_cachedOutputSkImage == null)
            {
                var unsizedInfo = new GRGlTextureInfo(GlTexture2dTarget, (uint)_outputTexId, (uint)GLES20.GlRgba);
                using var unsizedBackend = new GRBackendTexture(_outputW, _outputH, false, unsizedInfo);
                _cachedOutputSkImage = SKImage.FromTexture(grContext, unsizedBackend, GRSurfaceOrigin.BottomLeft, SKColorType.Rgba8888);
            }
            _cachedSkiaGrContext = grContext;
            return _cachedOutputSkImage;
        }

        private void ReleaseOutputSkImage()
        {
            _cachedOutputSkImage?.Dispose();
            _cachedOutputSkImage = null;
            _cachedSkiaGrContext = null;
        }

        private bool UploadPendingLutIfDirty()
        {
            bool uploadedAny = false;
            ushort[]? halfUpload = null;
            byte[]? byteUpload = null;
            int atlasW = 0, atlasH = 0;
            byte[]? curveUpload = null;
            lock (_stateLock)
            {
                if (_lutDirty)
                {
                    halfUpload = _pendingLutRgba16f;
                    byteUpload = _pendingLutRgba8;
                    atlasW = _pendingLutW;
                    atlasH = _pendingLutH;
                    _lutDirty = false;
                }
                if (_curveDirty)
                {
                    curveUpload = _pendingCurveRgba;
                    _curveDirty = false;
                }
            }

            if (byteUpload != null && _lutTexId != 0 && atlasW > 0 && atlasH > 0)
            {
                uploadedAny = true;
                GLES20.GlBindTexture(GLES20.GlTexture2d, _lutTexId);
                GLES20.GlPixelStorei(GLES20.GlUnpackAlignment, 1);

                bool uploadedHalf = false;
                if (_useHalfFloatLut && halfUpload != null)
                {
                    while (GLES20.GlGetError() != GLES20.GlNoError) { }
                    byte[] rawHalfBytes = new byte[halfUpload.Length * 2];
                    System.Buffer.BlockCopy(halfUpload, 0, rawHalfBytes, 0, rawHalfBytes.Length);
                    using var hbb = ByteBuffer.AllocateDirect(rawHalfBytes.Length);
                    hbb.Put(rawHalfBytes);
                    hbb.Position(0);
                    GLES20.GlTexImage2D(
                        GLES20.GlTexture2d, 0, GlRgba16fInternalFormat,
                        atlasW, atlasH, 0,
                        GLES20.GlRgba, GlHalfFloatType, hbb);
                    if (GLES20.GlGetError() == GLES20.GlNoError)
                    {
                        uploadedHalf = true;
                    }
                    else
                    {
                        _useHalfFloatLut = false;
                    }
                }

                if (!uploadedHalf)
                {
                    using var bb = ByteBuffer.AllocateDirect(byteUpload.Length);
                    bb.Put(byteUpload);
                    bb.Position(0);
                    GLES20.GlTexImage2D(
                        GLES20.GlTexture2d, 0, GLES20.GlRgba,
                        atlasW, atlasH, 0,
                        GLES20.GlRgba, GLES20.GlUnsignedByte, bb);
                }
                GLES20.GlBindTexture(GLES20.GlTexture2d, 0);
            }

            if (curveUpload != null && curveUpload.Length >= 257 * 4 && _curveTexId != 0)
            {
                uploadedAny = true;
                GLES20.GlBindTexture(GLES20.GlTexture2d, _curveTexId);
                GLES20.GlPixelStorei(GLES20.GlUnpackAlignment, 1);
                using var cbb = ByteBuffer.AllocateDirect(257 * 4);
                cbb.Put(curveUpload, 0, 257 * 4);
                cbb.Position(0);
                GLES20.GlTexImage2D(
                    GLES20.GlTexture2d, 0, GLES20.GlRgba,
                    257, 1, 0,
                    GLES20.GlRgba, GLES20.GlUnsignedByte, cbb);
                GLES20.GlBindTexture(GLES20.GlTexture2d, 0);
            }
            return uploadedAny;
        }

        private static void PrepareCleanGlPassState()
        {
            GLES20.GlDisable(GLES20.GlScissorTest);
            GLES20.GlDisable(GLES20.GlBlend);
            GLES20.GlDisable(GLES20.GlDepthTest);
            GLES20.GlDisable(GLES20.GlStencilTest);
            GLES20.GlDisable(GlCullFaceEnum);
            GLES20.GlColorMask(true, true, true, true);
        }

        private void DrawQuadPass(int w, int h, GpuShaderParams p)
        {
            if (_programId == 0 || _vboId == 0) return;

            GLES20.GlUseProgram(_programId);
            GLES20.GlActiveTexture(GLES20.GlTexture0);
            GLES20.GlBindTexture(GLES11Ext.GlTextureExternalOes, _cameraTexId);
            GLES20.GlUniform1i(_uCamTexLoc, 0);

            GLES20.GlActiveTexture(GLES20.GlTexture1);
            GLES20.GlBindTexture(GLES20.GlTexture2d, _lutTexId);
            GLES20.GlUniform1i(_uLutTexLoc, 1);

            GLES20.GlActiveTexture(GLES20.GlTexture2);
            GLES20.GlBindTexture(GLES20.GlTexture2d, _curveTexId);
            GLES20.GlUniform1i(_uCurveTexLoc, 2);

            GLES20.GlUniformMatrix4fv(_uStMatrixLoc, 1, false, _stMatrix, 0);
            GLES20.GlUniform2f(_uTexelSizeLoc, 1f / Math.Max(1, w), 1f / Math.Max(1, h));
            GLES20.GlUniform1f(_uModeLoc, (float)(int)p.Mode);
            GLES20.GlUniform4f(_uLutDimLoc, p.LutSize, p.LutCols, Math.Max(1, p.AtlasW), Math.Max(1, p.AtlasH));

            float[] wb = p.WbMat is { Length: >= 9 } ? p.WbMat : [1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f];
            GLES20.GlUniform3f(_uWbRow0Loc, wb[0], wb[1], wb[2]);
            GLES20.GlUniform3f(_uWbRow1Loc, wb[3], wb[4], wb[5]);
            GLES20.GlUniform3f(_uWbRow2Loc, wb[6], wb[7], wb[8]);
            GLES20.GlUniform4f(_uExpAcrosLoc, p.ExposureGain, p.AcrosR, p.AcrosG, p.AcrosB);
            GLES20.GlUniform4f(_uTone0Loc, p.DrK, p.LutBlend, p.ContrastSlope, p.Contrast);
            GLES20.GlUniform4f(_uTone1Loc, p.Shadows, p.Highlights, p.Blacks, p.Whites);
            GLES20.GlUniform4f(_uColorLoc, p.SatMult, p.VibAmt, p.UseDirectLinear, 0f);
            GLES20.GlUniform1f(_uHasCurvesLoc, p.HasCurves ? 1f : 0f);

            GLES20.GlUniform1f(_uBleachLoc, p.BleachBypass);
            GLES20.GlUniform1f(_uHdfLoc, p.Optical.HighlightDiffusion);
            GLES20.GlUniform1f(_uHalationLoc, p.Optical.Halation);
            GLES20.GlUniform1f(_uFadeLoc, p.Fade);
            GLES20.GlUniform1f(_uGrainLoc, p.Optical.GrainAmount);
            GLES20.GlUniform1f(_uTimeLoc, (float)((DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() % 10000L) * 0.001));

            GLES20.GlBindBuffer(GLES20.GlArrayBuffer, _vboId);
            if (_aPosLoc >= 0)
            {
                GLES20.GlEnableVertexAttribArray(_aPosLoc);
                GLES20.GlVertexAttribPointer(_aPosLoc, 2, GLES20.GlFloat, false, 16, 0);
            }
            if (_aTexLoc >= 0)
            {
                GLES20.GlEnableVertexAttribArray(_aTexLoc);
                GLES20.GlVertexAttribPointer(_aTexLoc, 2, GLES20.GlFloat, false, 16, 8);
            }
            GLES20.GlDrawArrays(GLES20.GlTriangleStrip, 0, 4);
            if (_aPosLoc >= 0) GLES20.GlDisableVertexAttribArray(_aPosLoc);
            if (_aTexLoc >= 0) GLES20.GlDisableVertexAttribArray(_aTexLoc);
            GLES20.GlBindBuffer(GLES20.GlArrayBuffer, 0);
            GLES20.GlActiveTexture(GLES20.GlTexture0);
        }

        private void RenderVideoEncoderFrame(
            global::Android.Opengl.EGLDisplay disp,
            global::Android.Opengl.EGLSurface restoreDraw,
            global::Android.Opengl.EGLSurface restoreRead,
            global::Android.Opengl.EGLContext ctx,
            AndroidCameraVideoRecorder rec,
            GpuShaderParams shaderParams)
        {
            if (rec.InputSurface == null) return;
            try
            {
                if (_videoEglSurface == null && _eglConfig != null)
                {
                    int[] attribs = { EGL14.EglNone };
                    _videoEglSurface = EGL14.EglCreateWindowSurface(disp, _eglConfig, rec.InputSurface, attribs, 0);
                }

                if (_videoEglSurface != null && _videoEglSurface != EGL14.EglNoSurface)
                {
                    if (EGL14.EglMakeCurrent(disp, _videoEglSurface, _videoEglSurface, ctx))
                    {
                        PrepareCleanGlPassState();
                        GLES20.GlBindFramebuffer(GLES20.GlFramebuffer, 0);
                        GLES20.GlViewport(0, 0, rec.VideoWidth, rec.VideoHeight);
                        GLES20.GlClearColor(0f, 0f, 0f, 1f);
                        GLES20.GlClear(GLES20.GlColorBufferBit);
                        DrawQuadPass(rec.VideoWidth, rec.VideoHeight, shaderParams);
                        EGL14.EglSwapBuffers(disp, _videoEglSurface);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn(LogTag, $"Video EGL frame error: {ex.Message}");
            }
            finally
            {
                try { EGL14.EglMakeCurrent(disp, restoreDraw, restoreRead, ctx); } catch { }
            }
        }

        private void CaptureEglConfig(global::Android.Opengl.EGLDisplay disp, global::Android.Opengl.EGLContext ctx)
        {
            try
            {
                int[] val = new int[1];
                if (EGL14.EglQueryContext(disp, ctx, EGL14.EglConfigId, val, 0))
                {
                    int[] cfgAttr =
                    {
                        EGL14.EglConfigId, val[0],
                        EGL14.EglNone
                    };
                    var configs = new global::Android.Opengl.EGLConfig[1];
                    int[] numCfg = new int[1];
                    if (EGL14.EglChooseConfig(disp, cfgAttr, 0, configs, 0, 1, numCfg, 0) && numCfg[0] > 0)
                    {
                        _eglConfig = configs[0];
                    }
                }
            }
            catch { }
        }

        private bool EnsureOffscreenPbufferContext()
        {
            if (_ownsOffscreenPbuffer && _eglDisplay != null && _eglContext != null && _pbufferSurface != null)
            {
                return true;
            }

            try
            {
                var disp = EGL14.EglGetDisplay(EGL14.EglDefaultDisplay);
                if (disp == null || disp == EGL14.EglNoDisplay) return false;
                int[] ver = new int[2];
                if (!EGL14.EglInitialize(disp, ver, 0, ver, 1)) return false;

                int[] cfgAttr =
                {
                    EGL14.EglRenderableType, EGL14.EglOpenglEs2Bit,
                    EGL14.EglSurfaceType, EGL14.EglPbufferBit,
                    EGL14.EglRedSize, 8,
                    EGL14.EglGreenSize, 8,
                    EGL14.EglBlueSize, 8,
                    EGL14.EglAlphaSize, 8,
                    EGL14.EglNone
                };
                var configs = new global::Android.Opengl.EGLConfig[1];
                int[] numCfg = new int[1];
                if (!EGL14.EglChooseConfig(disp, cfgAttr, 0, configs, 0, 1, numCfg, 0) || numCfg[0] <= 0 || configs[0] == null)
                {
                    return false;
                }

                int[] ctxAttr = { EGL14.EglContextClientVersion, 2, EGL14.EglNone };
                var ctx = EGL14.EglCreateContext(disp, configs[0], EGL14.EglNoContext, ctxAttr, 0);
                if (ctx == null || ctx == EGL14.EglNoContext) return false;

                int[] pbAttr = { EGL14.EglWidth, 1, EGL14.EglHeight, 1, EGL14.EglNone };
                var pbuf = EGL14.EglCreatePbufferSurface(disp, configs[0], pbAttr, 0);
                if (pbuf == null || pbuf == EGL14.EglNoSurface)
                {
                    EGL14.EglDestroyContext(disp, ctx);
                    return false;
                }

                _eglDisplay = disp;
                _eglConfig = configs[0];
                _eglContext = ctx;
                _pbufferSurface = pbuf;
                _ownsOffscreenPbuffer = true;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private void ReleaseOffscreenPbufferContext()
        {
            if (!_ownsOffscreenPbuffer) return;
            _ownsOffscreenPbuffer = false;
            if (_eglDisplay != null)
            {
                if (_pbufferSurface != null)
                {
                    try { EGL14.EglDestroySurface(_eglDisplay, _pbufferSurface); } catch { }
                    _pbufferSurface = null;
                }
                if (_eglContext != null)
                {
                    try { EGL14.EglDestroyContext(_eglDisplay, _eglContext); } catch { }
                    _eglContext = null;
                }
            }
        }

        private void ReleaseVideoEglSurface()
        {
            if (_videoEglSurface != null && _eglDisplay != null)
            {
                try { EGL14.EglDestroySurface(_eglDisplay, _videoEglSurface); } catch { }
                _videoEglSurface = null;
            }
        }

        private void InitQuadVbo()
        {
            float[] quadData =
            {
                // x,    y,   u,   v
                -1f, -1f, 0f, 0f,
                 1f, -1f, 1f, 0f,
                -1f,  1f, 0f, 1f,
                 1f,  1f, 1f, 1f
            };

            int[] vbos = new int[1];
            GLES20.GlGenBuffers(1, vbos, 0);
            _vboId = vbos[0];

            using var buf = ByteBuffer.AllocateDirect(quadData.Length * 4).Order(ByteOrder.NativeOrder()!).AsFloatBuffer();
            buf.Put(quadData);
            buf.Position(0);

            GLES20.GlBindBuffer(GLES20.GlArrayBuffer, _vboId);
            GLES20.GlBufferData(GLES20.GlArrayBuffer, quadData.Length * 4, buf, GLES20.GlStaticDraw);
            GLES20.GlBindBuffer(GLES20.GlArrayBuffer, 0);
        }

        private void CompileProgram()
        {
            const string vertSrc =
                "attribute vec2 aPosition;\n" +
                "attribute vec2 aTexCoord;\n" +
                "uniform mat4 uSTMatrix;\n" +
                "varying vec2 vTexCoord;\n" +
                "void main() {\n" +
                "    gl_Position = vec4(aPosition, 0.0, 1.0);\n" +
                "    vTexCoord = (uSTMatrix * vec4(aTexCoord, 0.0, 1.0)).xy;\n" +
                "}\n";

            const string fragSrc =
                "#extension GL_OES_EGL_image_external : require\n" +
                "precision highp float;\n" +
                "varying vec2 vTexCoord;\n" +
                "uniform samplerExternalOES uCameraTexture;\n" +
                "uniform sampler2D uLutTexture;\n" +
                "uniform sampler2D uCurveTexture;\n" +
                "uniform vec2 uTexelSize;\n" +
                "uniform float uMode;\n" +
                "uniform vec4 uLutDim;\n" +
                "uniform vec3 uWbRow0;\n" +
                "uniform vec3 uWbRow1;\n" +
                "uniform vec3 uWbRow2;\n" +
                "uniform vec4 uExpAcros;\n" +
                "uniform vec4 uTone0;\n" +
                "uniform vec4 uTone1;\n" +
                "uniform vec4 uColor;\n" +
                "uniform float uHasCurves;\n" +
                "uniform float uBleachBypass;\n" +
                "uniform float uHdf;\n" +
                "uniform float uHalation;\n" +
                "uniform float uFade;\n" +
                "uniform float uGrain;\n" +
                "uniform float uTime;\n" +
                "float hash12(vec2 p) {\n" +
                "    vec3 p3 = fract(vec3(p.xyx) * 0.1031);\n" +
                "    p3 += dot(p3, p3.yzx + 33.33);\n" +
                "    return fract((p3.x + p3.y) * p3.z);\n" +
                "}\n" +
                "vec3 srgbToLin(vec3 c) {\n" +
                "    vec3 cl = clamp(c, 0.0, 1.0);\n" +
                "    vec3 lo = cl / 12.92;\n" +
                "    vec3 hi = pow(max(cl + 0.055, vec3(0.09545)) / 1.055, vec3(2.4));\n" +
                "    return vec3(\n" +
                "        cl.r <= 0.04045 ? lo.r : hi.r,\n" +
                "        cl.g <= 0.04045 ? lo.g : hi.g,\n" +
                "        cl.b <= 0.04045 ? lo.b : hi.b\n" +
                "    );\n" +
                "}\n" +
                "vec3 linToSrgb(vec3 c) {\n" +
                "    vec3 cl = max(c, vec3(0.0));\n" +
                "    vec3 lo = cl * 12.92;\n" +
                "    vec3 hi = 1.055 * pow(max(cl, vec3(0.0031308)), vec3(1.0 / 2.4)) - 0.055;\n" +
                "    return clamp(vec3(\n" +
                "        cl.r <= 0.0031308 ? lo.r : hi.r,\n" +
                "        cl.g <= 0.0031308 ? lo.g : hi.g,\n" +
                "        cl.b <= 0.0031308 ? lo.b : hi.b\n" +
                "    ), 0.0, 1.0);\n" +
                "}\n" +
                "vec3 expandDisplayToScene(vec3 c) {\n" +
                "    vec3 x = max(c, vec3(0.0));\n" +
                "    vec3 d = 0.18 * pow(max(x / 0.18, vec3(1e-6)), vec3(0.82));\n" +
                "    vec3 lo = vec3(x.r <= 0.0 ? 0.0 : d.r, x.g <= 0.0 ? 0.0 : d.g, x.b <= 0.0 ? 0.0 : d.b);\n" +
                "    vec3 ex = d * 0.7712434 / max(vec3(0.0666), vec3(1.0) - 1.270870 * d);\n" +
                "    return vec3(\n" +
                "        x.r <= 0.18 ? lo.r : (x.r >= 1.0 ? 8.5 * x.r : ex.r),\n" +
                "        x.g <= 0.18 ? lo.g : (x.g >= 1.0 ? 8.5 * x.g : ex.g),\n" +
                "        x.b <= 0.18 ? lo.b : (x.b >= 1.0 ? 8.5 * x.b : ex.b)\n" +
                "    );\n" +
                "}\n" +
                "vec3 linToFGamut(vec3 c) {\n" +
                "    return max(vec3(0.0), vec3(\n" +
                "        0.627403896 * c.r + 0.329283038 * c.g + 0.043313066 * c.b,\n" +
                "        0.069097289 * c.r + 0.919540395 * c.g + 0.011362316 * c.b,\n" +
                "        0.016391439 * c.r + 0.088013308 * c.g + 0.895595253 * c.b\n" +
                "    ));\n" +
                "}\n" +
                "vec3 encodeFLog2(vec3 c) {\n" +
                "    vec3 x = max(c, vec3(0.0));\n" +
                "    vec3 lo = 8.799461 * x + 0.092864;\n" +
                "    vec3 hi = (0.245281 * 0.30102999566) * log2(max(5.555556 * x + 0.064829, vec3(1e-6))) + 0.384316;\n" +
                "    return clamp(vec3(\n" +
                "        x.r < 0.000889 ? lo.r : hi.r,\n" +
                "        x.g < 0.000889 ? lo.g : hi.g,\n" +
                "        x.b < 0.000889 ? lo.b : hi.b\n" +
                "    ), 0.0, 1.0);\n" +
                "}\n" +
                "vec3 encodeStandardLog(vec3 c) {\n" +
                "    vec3 x = max(c, vec3(0.0));\n" +
                "    vec3 lo = 6.2 * x + 0.095;\n" +
                "    vec3 hi = (0.255 * 0.30102999566) * log2(max(5.555556 * x + 0.0472, vec3(1e-6))) + 0.422;\n" +
                "    return clamp(vec3(\n" +
                "        x.r < 0.002 ? lo.r : hi.r,\n" +
                "        x.g < 0.002 ? lo.g : hi.g,\n" +
                "        x.b < 0.002 ? lo.b : hi.b\n" +
                "    ), 0.0, 1.0);\n" +
                "}\n" +
                "vec3 sampleLut3D(vec3 c) {\n" +
                "    vec3 cl = clamp(c, 0.0, 1.0);\n" +
                "    float n = max(uLutDim.x, 2.0);\n" +
                "    float cols = max(uLutDim.y, 1.0);\n" +
                "    float aw = max(uLutDim.z, 1.0);\n" +
                "    float ah = max(uLutDim.w, 1.0);\n" +
                "    float nm1 = n - 1.0;\n" +
                "    float bScaled = cl.b * nm1;\n" +
                "    float b0 = floor(bScaled);\n" +
                "    float b1 = min(b0 + 1.0, nm1);\n" +
                "    float bf = bScaled - b0;\n" +
                "    float rx = cl.r * nm1 + 0.5;\n" +
                "    float gy = cl.g * nm1 + 0.5;\n" +
                "    float row0 = floor(b0 / cols);\n" +
                "    float col0 = b0 - row0 * cols;\n" +
                "    float row1 = floor(b1 / cols);\n" +
                "    float col1 = b1 - row1 * cols;\n" +
                "    vec2 uv0 = vec2((col0 * n + rx) / aw, (row0 * n + gy) / ah);\n" +
                "    vec2 uv1 = vec2((col1 * n + rx) / aw, (row1 * n + gy) / ah);\n" +
                "    vec3 c0 = texture2D(uLutTexture, uv0).rgb;\n" +
                "    vec3 c1 = texture2D(uLutTexture, uv1).rgb;\n" +
                "    return mix(c0, c1, bf);\n" +
                "}\n" +
                "float sampleCurveChan(float v, int ch) {\n" +
                "    float u = (clamp(v, 0.0, 1.0) * 256.0 + 0.5) / 257.0;\n" +
                "    vec4 s = texture2D(uCurveTexture, vec2(u, 0.5));\n" +
                "    if (ch == 0) return s.r;\n" +
                "    if (ch == 1) return s.g;\n" +
                "    if (ch == 2) return s.b;\n" +
                "    return s.a;\n" +
                "}\n" +
                "vec3 evaluateColor(vec3 rawSrc, float triPre) {\n" +
                "    if (uMode > 4.5) {\n" +
                "        return sampleLut3D(clamp(rawSrc + vec3(triPre), 0.0, 1.0));\n" +
                "    }\n" +
                "    vec3 lin0 = srgbToLin(clamp(rawSrc + vec3(triPre), 0.0, 1.0));\n" +
                "    vec3 lin = max(vec3(0.0), vec3(\n" +
                "        dot(uWbRow0, lin0),\n" +
                "        dot(uWbRow1, lin0),\n" +
                "        dot(uWbRow2, lin0)\n" +
                "    )) * uExpAcros.x * uExpAcros.yzw;\n" +
                "    float drK = uTone0.x;\n" +
                "    if (drK > 0.0) {\n" +
                "        float lumDr = dot(lin, vec3(0.2126, 0.7152, 0.0722));\n" +
                "        if (lumDr > 0.18) {\n" +
                "            float ex = lumDr - 0.18;\n" +
                "            float tLum = 0.18 + ex / (1.0 + drK * ex);\n" +
                "            lin *= tLum / lumDr;\n" +
                "        }\n" +
                "    }\n" +
                "    vec3 sceneLin = uColor.z > 0.5 ? lin : expandDisplayToScene(lin);\n" +
                "    vec3 col;\n" +
                "    float blend = uTone0.y;\n" +
                "    if (uMode < 0.5) {\n" +
                "        col = linToSrgb(lin);\n" +
                "    } else if (uMode < 1.5) {\n" +
                "        col = encodeFLog2(linToFGamut(sceneLin));\n" +
                "    } else if (uMode < 2.5) {\n" +
                "        vec3 fg = linToFGamut(sceneLin);\n" +
                "        col = sampleLut3D(encodeFLog2(fg));\n" +
                "        if (blend < 0.999) {\n" +
                "            col = mix(linToSrgb(lin), col, blend);\n" +
                "        }\n" +
                "    } else if (uMode < 3.5) {\n" +
                "        vec3 lg = encodeStandardLog(sceneLin);\n" +
                "        col = sampleLut3D(lg);\n" +
                "        if (blend < 0.999) {\n" +
                "            col = mix(linToSrgb(lin), col, blend);\n" +
                "        }\n" +
                "    } else {\n" +
                "        vec3 sr = linToSrgb(lin);\n" +
                "        col = sampleLut3D(sr);\n" +
                "        if (blend < 0.999) {\n" +
                "            col = mix(sr, col, blend);\n" +
                "        }\n" +
                "    }\n" +
                "    if (abs(uTone0.w) > 0.05 || abs(uTone1.x) > 0.05 || abs(uTone1.y) > 0.05 || abs(uTone1.z) > 0.05 || abs(uTone1.w) > 0.05) {\n" +
                "        float dLum = dot(col, vec3(0.2126, 0.7152, 0.0722));\n" +
                "        if (dLum > 1e-5) {\n" +
                "            float tLum = dLum;\n" +
                "            if (abs(uTone0.w) > 0.05) tLum = clamp(0.5 + (tLum - 0.5) * uTone0.z, 0.0, 1.0);\n" +
                "            if (abs(uTone1.x) > 0.05) { float wS = (1.0 - tLum) * (1.0 - tLum); tLum = clamp(tLum + (uTone1.x / 100.0) * 0.28 * wS, 0.0, 1.0); }\n" +
                "            if (abs(uTone1.y) > 0.05) { float wH = tLum * tLum; tLum = clamp(tLum + (uTone1.y / 100.0) * 0.26 * wH, 0.0, 1.0); }\n" +
                "            if (abs(uTone1.z) > 0.05) { float wB = pow(max(1.0 - tLum, 0.0), 3.0); tLum = clamp(tLum + (uTone1.z / 100.0) * 0.20 * wB, 0.0, 1.0); }\n" +
                "            if (abs(uTone1.w) > 0.05) { float wW = pow(max(tLum, 0.0), 3.0); tLum = clamp(tLum + (uTone1.w / 100.0) * 0.22 * wW, 0.0, 1.0); }\n" +
                "            col = clamp(col * (tLum / dLum), 0.0, 1.0);\n" +
                "        }\n" +
                "    }\n" +
                "    if (uHasCurves > 0.5) {\n" +
                "        col = vec3(\n" +
                "            sampleCurveChan(sampleCurveChan(col.r, 0), 3),\n" +
                "            sampleCurveChan(sampleCurveChan(col.g, 1), 3),\n" +
                "            sampleCurveChan(sampleCurveChan(col.b, 2), 3)\n" +
                "        );\n" +
                "    }\n" +
                "    if (abs(uColor.x - 1.0) > 0.001 || abs(uColor.y) > 0.005) {\n" +
                "        float sLum = dot(col, vec3(0.2126, 0.7152, 0.0722));\n" +
                "        float hiC = max(col.r, max(col.g, col.b));\n" +
                "        float loC = min(col.r, min(col.g, col.b));\n" +
                "        float cSat = hiC > 1e-5 ? (hiC - loC) / hiC : 0.0;\n" +
                "        float effSat = max(0.0, uColor.x + uColor.y * (1.0 - cSat));\n" +
                "        col = clamp(vec3(sLum) + (col - vec3(sLum)) * effSat, 0.0, 1.0);\n" +
                "    }\n" +
                "    if (uBleachBypass > 0.001) {\n" +
                "        float bbLum = dot(col, vec3(0.2126, 0.7152, 0.0722));\n" +
                "        float bbCon = bbLum * bbLum * (3.0 - 2.0 * bbLum);\n" +
                "        float mono = clamp(bbLum + (bbCon - bbLum) * 0.65, 0.0, 1.0);\n" +
                "        vec3 desat = mix(col, vec3(mono), 0.62);\n" +
                "        col = mix(col, desat, uBleachBypass);\n" +
                "    }\n" +
                "    if (uFade > 0.001) {\n" +
                "        float blackLift = uFade * 0.11;\n" +
                "        float whiteComp = 1.0 - uFade * 0.06;\n" +
                "        col = clamp(vec3(blackLift) + col * (whiteComp - blackLift), 0.0, 1.0);\n" +
                "    }\n" +
                "    return col;\n" +
                "}\n" +
                "void main() {\n" +
                "    float tri = (hash12(gl_FragCoord.xy) - hash12(gl_FragCoord.xy + vec2(17.3, 31.7))) / 255.0;\n" +
                "    float preTri = uMode > 0.5 ? tri * 0.75 : 0.0;\n" +
                "    vec3 src = texture2D(uCameraTexture, vTexCoord).rgb;\n" +
                "    vec3 color = evaluateColor(src, preTri);\n" +
                "    if (uHdf > 0.005 || uHalation > 0.005) {\n" +
                "        vec2 d = uTexelSize * 8.0;\n" +
                "        vec3 blur = vec3(0.0);\n" +
                "        blur += evaluateColor(texture2D(uCameraTexture, clamp(vTexCoord + vec2(d.x, 0.0), 0.0, 1.0)).rgb, 0.0);\n" +
                "        blur += evaluateColor(texture2D(uCameraTexture, clamp(vTexCoord - vec2(d.x, 0.0), 0.0, 1.0)).rgb, 0.0);\n" +
                "        blur += evaluateColor(texture2D(uCameraTexture, clamp(vTexCoord + vec2(0.0, d.y), 0.0, 1.0)).rgb, 0.0);\n" +
                "        blur += evaluateColor(texture2D(uCameraTexture, clamp(vTexCoord - vec2(0.0, d.y), 0.0, 1.0)).rgb, 0.0);\n" +
                "        blur *= 0.25;\n" +
                "        float blLum = dot(blur, vec3(0.2126, 0.7152, 0.0722));\n" +
                "        float mask = clamp((blLum - 0.62) / 0.38, 0.0, 1.0);\n" +
                "        mask *= mask;\n" +
                "        vec3 glow = blur * mask;\n" +
                "        if (uHdf > 0.005) {\n" +
                "            color = 1.0 - (1.0 - color) * (1.0 - clamp(glow * (uHdf * 0.55), 0.0, 0.9));\n" +
                "        }\n" +
                "        if (uHalation > 0.005) {\n" +
                "            float hAmt = uHalation * 0.65;\n" +
                "            color.r = clamp(color.r + glow.r * hAmt, 0.0, 1.0);\n" +
                "            color.g = clamp(color.g + glow.r * hAmt * 0.16, 0.0, 1.0);\n" +
                "        }\n" +
                "    }\n" +
                "    if (uGrain > 0.005) {\n" +
                "        float n = (hash12(gl_FragCoord.xy + vec2(uTime * 137.0, uTime * 291.0)) - 0.5) * (uGrain * 0.075);\n" +
                "        color = clamp(color + vec3(n), 0.0, 1.0);\n" +
                "    }\n" +
                "    color = clamp(color + vec3(tri), 0.0, 1.0);\n" +
                "    gl_FragColor = vec4(color, 1.0);\n" +
                "}\n";

            int vs = CompileShader(GLES20.GlVertexShader, vertSrc);
            int fs = CompileShader(GLES20.GlFragmentShader, fragSrc);
            _programId = GLES20.GlCreateProgram();
            GLES20.GlAttachShader(_programId, vs);
            GLES20.GlAttachShader(_programId, fs);
            GLES20.GlLinkProgram(_programId);
            int[] linked = new int[1];
            GLES20.GlGetProgramiv(_programId, GLES20.GlLinkStatus, linked, 0);
            if (linked[0] == 0)
            {
                Log.Error(LogTag, $"Program link error: {GLES20.GlGetProgramInfoLog(_programId)}");
                GLES20.GlDeleteProgram(_programId);
                _programId = 0;
            }
            GLES20.GlDeleteShader(vs);
            GLES20.GlDeleteShader(fs);
            if (_programId == 0) return;

            _aPosLoc = GLES20.GlGetAttribLocation(_programId, "aPosition");
            _aTexLoc = GLES20.GlGetAttribLocation(_programId, "aTexCoord");
            _uStMatrixLoc = GLES20.GlGetUniformLocation(_programId, "uSTMatrix");
            _uCamTexLoc = GLES20.GlGetUniformLocation(_programId, "uCameraTexture");
            _uLutTexLoc = GLES20.GlGetUniformLocation(_programId, "uLutTexture");
            _uCurveTexLoc = GLES20.GlGetUniformLocation(_programId, "uCurveTexture");
            _uTexelSizeLoc = GLES20.GlGetUniformLocation(_programId, "uTexelSize");
            _uModeLoc = GLES20.GlGetUniformLocation(_programId, "uMode");
            _uLutDimLoc = GLES20.GlGetUniformLocation(_programId, "uLutDim");
            _uWbRow0Loc = GLES20.GlGetUniformLocation(_programId, "uWbRow0");
            _uWbRow1Loc = GLES20.GlGetUniformLocation(_programId, "uWbRow1");
            _uWbRow2Loc = GLES20.GlGetUniformLocation(_programId, "uWbRow2");
            _uExpAcrosLoc = GLES20.GlGetUniformLocation(_programId, "uExpAcros");
            _uTone0Loc = GLES20.GlGetUniformLocation(_programId, "uTone0");
            _uTone1Loc = GLES20.GlGetUniformLocation(_programId, "uTone1");
            _uColorLoc = GLES20.GlGetUniformLocation(_programId, "uColor");
            _uHasCurvesLoc = GLES20.GlGetUniformLocation(_programId, "uHasCurves");
            _uBleachLoc = GLES20.GlGetUniformLocation(_programId, "uBleachBypass");
            _uHdfLoc = GLES20.GlGetUniformLocation(_programId, "uHdf");
            _uHalationLoc = GLES20.GlGetUniformLocation(_programId, "uHalation");
            _uFadeLoc = GLES20.GlGetUniformLocation(_programId, "uFade");
            _uGrainLoc = GLES20.GlGetUniformLocation(_programId, "uGrain");
            _uTimeLoc = GLES20.GlGetUniformLocation(_programId, "uTime");
        }

        private static int CompileShader(int type, string src)
        {
            int shader = GLES20.GlCreateShader(type);
            GLES20.GlShaderSource(shader, src);
            GLES20.GlCompileShader(shader);
            int[] compiled = new int[1];
            GLES20.GlGetShaderiv(shader, GLES20.GlCompileStatus, compiled, 0);
            if (compiled[0] == 0)
            {
                string log = GLES20.GlGetShaderInfoLog(shader) ?? "";
                Log.Error(LogTag, $"Shader compile error: {log}");
                GLES20.GlDeleteShader(shader);
                return 0;
            }
            return shader;
        }

        private static (ushort[] HalfRgba, byte[] ByteRgba, int AtlasW, int AtlasH) BuildIdentityLutAtlas(int n)
        {
            int cols = (int)Math.Ceiling(Math.Sqrt(n));
            int rows = (n + cols - 1) / cols;
            int atlasW = cols * n;
            int atlasH = rows * n;
            ushort[] halfRgba = new ushort[atlasW * atlasH * 4];
            byte[] byteRgba = new byte[atlasW * atlasH * 4];
            ushort oneHalf = BitConverter.HalfToUInt16Bits((System.Half)1f);
            for (int b = 0; b < n; b++)
            {
                int row = b / cols;
                int col = b - row * cols;
                float bf = b / (float)(n - 1);
                ushort bh = BitConverter.HalfToUInt16Bits((System.Half)bf);
                byte bb = (byte)Math.Round(bf * 255f);
                for (int g = 0; g < n; g++)
                {
                    float gf = g / (float)(n - 1);
                    ushort gh = BitConverter.HalfToUInt16Bits((System.Half)gf);
                    byte gb = (byte)Math.Round(gf * 255f);
                    for (int r = 0; r < n; r++)
                    {
                        float rf = r / (float)(n - 1);
                        int dstX = col * n + r;
                        int dstY = row * n + g;
                        int idx = (dstY * atlasW + dstX) * 4;
                        halfRgba[idx] = BitConverter.HalfToUInt16Bits((System.Half)rf);
                        halfRgba[idx + 1] = gh;
                        halfRgba[idx + 2] = bh;
                        halfRgba[idx + 3] = oneHalf;
                        byteRgba[idx] = (byte)Math.Round(rf * 255f);
                        byteRgba[idx + 1] = gb;
                        byteRgba[idx + 2] = bb;
                        byteRgba[idx + 3] = 255;
                    }
                }
            }
            return (halfRgba, byteRgba, atlasW, atlasH);
        }
    }
}

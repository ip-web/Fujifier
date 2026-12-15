using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using Android.Graphics;
using Android.Opengl;
using Android.Util;
using Android.Views;
using Avalonia.Threading;
using Fujify.Controls;
using Fujify.Services.Camera;
using Fujify.Services.PhotoEditor;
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
    internal sealed partial class AndroidCameraPreviewGlView : Java.Lang.Object,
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
            public int LutSize;
            public int LutCols;
            public int AtlasW;
            public int AtlasH;
            public OpticalShaderParams Optical;
            public float Highlights;
            public float Shadows;
            // Engine LUT (Fotufilm or Spektrafilm): the atlas above is the 65^3
            // display-sRGB look, so the shader samples only that atlas and skips the
            // flash/sharpness/HDF/halation/grain stages, and the renderer skips the
            // Local Laplacian tone and soft-light passes.
            public bool EngineLutMode;
        }

        private sealed class GlRenderTarget
        {
            public int Texture;
            public int Framebuffer;
            public int Width;
            public int Height;

            public void Release()
            {
                if (Texture != 0)
                {
                    GLES20.GlDeleteTextures(1, new[] { Texture }, 0);
                    Texture = 0;
                }
                if (Framebuffer != 0)
                {
                    GLES20.GlDeleteFramebuffers(1, new[] { Framebuffer }, 0);
                    Framebuffer = 0;
                }
                Width = 0;
                Height = 0;
            }

            // Drops the handles without GL calls; used when the owning context is gone.
            public void Forget()
            {
                Texture = 0;
                Framebuffer = 0;
                Width = 0;
                Height = 0;
            }

            public bool Ensure(int width, int height)
            {
                width = Math.Max(1, width);
                height = Math.Max(1, height);
                if (Texture != 0 && Framebuffer != 0 && Width == width && Height == height)
                {
                    return true;
                }

                Release();
                int[] ids = new int[1];
                GLES20.GlGenTextures(1, ids, 0);
                Texture = ids[0];
                GLES20.GlBindTexture(GLES20.GlTexture2d, Texture);
                GLES20.GlTexParameteri(GLES20.GlTexture2d, GLES20.GlTextureMinFilter, GLES20.GlLinear);
                GLES20.GlTexParameteri(GLES20.GlTexture2d, GLES20.GlTextureMagFilter, GLES20.GlLinear);
                GLES20.GlTexParameteri(GLES20.GlTexture2d, GLES20.GlTextureWrapS, GLES20.GlClampToEdge);
                GLES20.GlTexParameteri(GLES20.GlTexture2d, GLES20.GlTextureWrapT, GLES20.GlClampToEdge);
                GLES20.GlTexImage2D(
                    GLES20.GlTexture2d, 0, GLES20.GlRgba,
                    width, height, 0,
                    GLES20.GlRgba, GLES20.GlUnsignedByte, null);
                GLES20.GlBindTexture(GLES20.GlTexture2d, 0);

                GLES20.GlGenFramebuffers(1, ids, 0);
                Framebuffer = ids[0];
                GLES20.GlBindFramebuffer(GLES20.GlFramebuffer, Framebuffer);
                GLES20.GlFramebufferTexture2D(
                    GLES20.GlFramebuffer, GLES20.GlColorAttachment0,
                    GLES20.GlTexture2d, Texture, 0);
                int status = GLES20.GlCheckFramebufferStatus(GLES20.GlFramebuffer);
                GLES20.GlBindFramebuffer(GLES20.GlFramebuffer, 0);
                if (status != GLES20.GlFramebufferComplete)
                {
                    Log.Warn(LogTag, $"Soft-light framebuffer incomplete ({status}) at {width}x{height}");
                    Release();
                    return false;
                }

                Width = width;
                Height = height;
                return true;
            }
        }

        private readonly object _stateLock = new();
        private readonly float[] _stMatrix = new float[16];
        private ushort[]? _pendingLutRgba16f;
        private byte[]? _pendingLutRgba8;
        private int _pendingLutW = 216;
        private int _pendingLutH = 198;
        private bool _lutDirty = true;
        private bool _useHalfFloatLut = true;
        private bool _opticalDirty = true;
        // The engine composer LUT array is immutable and reused across frames, so the
        // same instance/size means the 65^3 atlas already holds this look.
        private float[]? _pushedEngineLutCube;
        private int _pushedEngineLutSize;
        private GpuShaderParams _shaderParams = CreateDefaultShaderParams();

        private int _streamW = 1440;
        private int _streamH = 1080;
        private int _frameW = 1080;
        private int _frameH = 1440;
        private int _outputW;
        private int _outputH;
        private bool _mirrorH;
        private int _displayRotationDeg;
        // Capture aspect as long/short; 0 = default full-frame framing (4:3). Display-only crop.
        private double _captureAspectLongOverShort;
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
        private int _uStMatrixLoc;
        private int _uCamTexLoc;
        private int _uLutTexLoc;
        private int _uTexelSizeLoc;
        private int _uLutDimLoc;
        private int _uHdfLoc;
        private int _uHalationLoc;
        private int _uGrainLoc;
        private int _uTimeLoc;
        private int _uFlashLoc;
        private int _uSharpnessLoc;
        private int _uEngineLutLoc;
        private int _aPosLoc;
        private int _aTexLoc;

        // C4e soft-light diffusion: our own ES2 multi-pass (no upstream GLSL copied).
        // Pass 1 renders cube+flash+sharpness into the existing output target; passes 2
        // and 3 blur a reduced-resolution working copy (separable taps shared with the
        // CPU stage); pass 4 screen-blends the result into a second full-size target.
        // Every program stays inside the ES2 16-vec4 fragment uniform floor (2 vectors
        // for the blur, 3 for the composite). If either program or a target cannot be
        // created, the viewfinder degrades to the existing single pass (no SoftLight).
        private int _softLightBlurProgram;
        private int _softLightCompositeProgram;
        private int _softBlurPosLoc, _softBlurTexLoc, _softBlurInputLoc, _softBlurStepLoc;
        private int _softCompPosLoc, _softCompTexLoc, _softCompOriginalLoc, _softCompBlurLoc, _softCompAmountLoc;
        private readonly GlRenderTarget _softLightFinal = new();
        private readonly GlRenderTarget _softLightWorkH = new();
        private readonly GlRenderTarget _softLightWorkV = new();
        private readonly GlRenderTarget _videoCube = new();
        private readonly GlRenderTarget _videoWorkH = new();
        private readonly GlRenderTarget _videoWorkV = new();
        private bool _softLightUnavailable;
        private int _displayTexId;
        private int _displayFboId;
        private int _cachedOutputTexId;

        // C4fg Local Laplacian Highlights/Shadows multi-pass. Cube unchanged; when
        // the sliders are active these passes build three log2-luma levels plus 1x1
        // stats, remap with the same CameraLocalTone math as the CPU capture pass,
        // and a display pass applies flash/sharpness to the toned frame. Each
        // program stays inside the ES2 16-vec4 fragment uniform floor. If the
        // pyramid/apply stages fail, the same CPU operator runs on a readback.
        private int _toneCubeProgram;
        private int _toneDownProgram;
        private int _toneStatsProgram;
        private int _toneApplyProgram;
        private int _toneDisplayProgram;
        private int _toneCubePosLoc, _toneCubeCoordLoc, _toneCubeStLoc;
        private int _toneCubeCamLoc, _toneCubeLutLoc, _toneCubeTexelLoc, _toneCubeLutDimLoc;
        private int _toneDownPosLoc, _toneDownCoordLoc, _toneDownSourceLoc, _toneDownSourceTexelLoc, _toneDownFromColorLoc;
        private int _toneStatsPosLoc, _toneStatsCoordLoc, _toneStatsSourceLoc;
        private int _toneApplyPosLoc, _toneApplyCoordLoc, _toneApplyColorLoc, _toneApplyB1Loc, _toneApplyB2Loc, _toneApplyB3Loc, _toneApplyStatsLoc;
        private int _toneApplyB1SizeLoc, _toneApplyB2SizeLoc, _toneApplyB3SizeLoc, _toneApplyHighlightsLoc, _toneApplyShadowsLoc;
        private int _toneDisplayPosLoc, _toneDisplayCoordLoc, _toneDisplayInputLoc, _toneDisplayTexelLoc;
        private int _toneDisplayFlashLoc, _toneDisplaySharpnessLoc, _toneDisplayHdfLoc, _toneDisplayHalationLoc, _toneDisplayGrainLoc, _toneDisplayTimeLoc;
        private readonly GlRenderTarget _toneColorTarget = new();
        private readonly GlRenderTarget _toneAdjustedTarget = new();
        private readonly GlRenderTarget _toneB1Target = new();
        private readonly GlRenderTarget _toneB2Target = new();
        private readonly GlRenderTarget _toneB3Target = new();
        private readonly GlRenderTarget _toneStatsTarget = new();
        private readonly GlRenderTarget _videoToneColorTarget = new();
        private readonly GlRenderTarget _videoToneAdjustedTarget = new();
        private readonly GlRenderTarget _videoToneB1Target = new();
        private readonly GlRenderTarget _videoToneB2Target = new();
        private readonly GlRenderTarget _videoToneB3Target = new();
        private readonly GlRenderTarget _videoToneStatsTarget = new();
        private bool _toneUnavailable;
        private byte[]? _toneReadbackRgba;
        private float[]? _toneCpuRgb;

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
        public bool HasPendingRenderWork => !_isDestroyed && (_hasNewFrame || _lutDirty || _opticalDirty || !_hasRenderedOutput);

        private static GpuShaderParams CreateDefaultShaderParams() => new()
        {
            LutSize = 33,
            LutCols = 6,
            AtlasW = 198,
            AtlasH = 198
        };

        public AndroidCameraPreviewGlView()
        {
            global::Android.Opengl.Matrix.SetIdentityM(_stMatrix, 0);
            var identity = PreviewLutAtlasPacker.Identity(33);
            _pendingLutRgba16f = identity.HalfRgba;
            _pendingLutRgba8 = identity.ByteRgba;
            _pendingLutW = identity.Width;
            _pendingLutH = identity.Height;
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
            if (rgbCube != null && rgbCube.Length >= LegacyLutSize * LegacyLutSize * LegacyLutSize * 3)
            {
                // The Fujifier composite bake writes its cube red-major.
                var atlas = PreviewLutAtlasPacker.PackCompositeRedMajor(rgbCube, LegacyLutSize);
                lock (_stateLock)
                {
                    _pendingLutRgba16f = atlas.HalfRgba;
                    _pendingLutRgba8 = atlas.ByteRgba;
                    _pendingLutW = atlas.Width;
                    _pendingLutH = atlas.Height;
                    _lutDirty = true;
                    _shaderParams.LutSize = atlas.Dimension;
                    _shaderParams.LutCols = atlas.Columns;
                    _shaderParams.AtlasW = atlas.Width;
                    _shaderParams.AtlasH = atlas.Height;
                    _shaderParams.Optical = optical;
                    _shaderParams.EngineLutMode = false;
                    _opticalDirty = true;
                    _pushedEngineLutCube = null;
                    _pushedEngineLutSize = 0;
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

            if ((payload.RenderingEngine == RenderingEngine.Fotufilm ||
                 payload.RenderingEngine == RenderingEngine.Spektrafilm) &&
                payload.EngineLutSize >= 2 &&
                payload.EngineLutDataRgb is { Length: > 0 } engineLutCube)
            {
                lock (_stateLock)
                {
                    if (_shaderParams.EngineLutMode &&
                        ReferenceEquals(_pushedEngineLutCube, engineLutCube) &&
                        _pushedEngineLutSize == payload.EngineLutSize)
                    {
                        // Same composed look already uploaded; recipe bakes for the
                        // Fujifier capture path do not need to re-pack it.
                        return;
                    }
                }

                // The composed look is the whole preview: push it as the atlas with
                // the engine flag that drops the Fuji tone and display-effect stages.
                var atlas = PreviewLutAtlasPacker.Pack(engineLutCube, payload.EngineLutSize);
                lock (_stateLock)
                {
                    _pendingLutRgba16f = atlas.HalfRgba;
                    _pendingLutRgba8 = atlas.ByteRgba;
                    _pendingLutW = atlas.Width;
                    _pendingLutH = atlas.Height;
                    _lutDirty = true;
                    _shaderParams.LutSize = atlas.Dimension;
                    _shaderParams.LutCols = atlas.Columns;
                    _shaderParams.AtlasW = atlas.Width;
                    _shaderParams.AtlasH = atlas.Height;
                    _shaderParams.EngineLutMode = true;
                    _shaderParams.Optical = default;
                    _shaderParams.Highlights = 0f;
                    _shaderParams.Shadows = 0f;
                    _opticalDirty = true;
                    _pushedEngineLutCube = engineLutCube;
                    _pushedEngineLutSize = payload.EngineLutSize;
                }
                TriggerInvalidate();
                return;
            }

            lock (_stateLock)
            {
                // The viewfinder samples the composite cube pushed by UpdateLutAndOpticalParams.
                // The payload's pointwise tone fields are already fused into the cube; the
                // spatial Local Laplacian Highlights/Shadows are the exception and run as a
                // post-cube multi-pass with the values carried here.
                _shaderParams.EngineLutMode = false;
                _shaderParams.Optical = payload.Optical;
                _shaderParams.Highlights = payload.Highlights;
                _shaderParams.Shadows = payload.Shadows;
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

        /// <summary>
        /// Centre-crops the viewfinder framing to the capture aspect (long/short). Zero restores
        /// the default full-frame framing. Display geometry only: the offscreen composite and the
        /// recorded/saved output are not cropped here.
        /// </summary>
        public void SetAspectRatio(double longOverShort)
        {
            double normalized = longOverShort > 0.01 ? longOverShort : 0.0;
            if (Math.Abs(normalized - _captureAspectLongOverShort) < 1e-4)
            {
                return;
            }

            _captureAspectLongOverShort = normalized;
            TriggerInvalidate();
        }

        /// <summary>
        /// Sets the current display rotation (Android <c>Surface.Rotation_0/90/180/270</c>) applied to the
        /// composited frame. The SurfaceTexture transform only takes the camera buffer to the device's
        /// natural orientation, so the viewfinder must rotate once more to face the live display: the
        /// draw rotation is counter-clockwise by the display rotation. Landscape rotations also switch the
        /// final draw to a centre-crop fill so the preview covers the display instead of letterboxing.
        /// </summary>
        public void SetDisplayRotation(int displayRotationDeg)
        {
            int normalized = ((displayRotationDeg % 360) + 360) % 360;
            if (normalized % 90 != 0)
            {
                normalized = 0;
            }
            if (normalized == _displayRotationDeg)
            {
                return;
            }

            _displayRotationDeg = normalized;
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
            ForgetSoftLightTargets();
            ForgetToneTargets();
            _displayTexId = 0;
            _displayFboId = 0;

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

            bool needRedraw = _hasNewFrame || _lutDirty || _opticalDirty || !_hasRenderedOutput;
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
                        ReleaseVideoSoftLightTargets();
                    }

                    PrepareCleanGlPassState();
                    RenderPreviewScene(_outputW, _outputH, shaderParams);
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
                    DrawOutputImage(canvas, destBounds, rect =>
                        canvas.DrawImage(skImg, rect, new SKSamplingOptions(SKFilterMode.Linear)));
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
                GLES20.GlBindFramebuffer(GLES20.GlFramebuffer, _displayFboId != 0 ? _displayFboId : _fboId);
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
                    DrawOutputImage(canvas, destBounds, rect => canvas.DrawBitmap(_swFallbackBitmap, rect));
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
                    RenderPreviewScene(_outputW, _outputH, shaderParams);
                    GLES20.GlFinish();

                    int needed = _outputW * _outputH * 4;
                    if (_swReadPixelsBuf == null || _swReadPixelsBuf.Length != needed)
                    {
                        _swReadPixelsBuf = new byte[needed];
                    }
                    using var bb = ByteBuffer.Wrap(_swReadPixelsBuf);
                    bb.Position(0);
                    GLES20.GlBindFramebuffer(GLES20.GlFramebuffer, _displayFboId != 0 ? _displayFboId : _fboId);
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
                DrawOutputImage(canvas, destBounds, rect => canvas.DrawBitmap(_swFallbackBitmap, rect));
            }
            return true;
        }

        /// <summary>
        /// Draws the composited viewfinder into the UI slot with the live display rotation applied.
        /// Portrait keeps the aspect-fit letterbox; landscape (rotation 90/270) centre-crops so the
        /// live image covers the display instead of leaving black side bars. The front camera is
        /// mirrored horizontally in display space here, after the display rotation, so the selfie
        /// preview reads left-right as in a mirror in both portrait and landscape. The mirror is a
        /// canvas transform only: the offscreen frame, the recorder and the saved JPEG/DNG stay
        /// untouched.
        /// When a capture aspect is set, the framing is centre-cropped to that aspect instead
        /// (aspect-fit inside the slot, so the whole captured frame is visible) and the HUD overlay
        /// is aligned to the same rectangle. The offscreen composite itself is never cropped.
        /// </summary>
        private void DrawOutputImage(SKCanvas canvas, SKRect destBounds, Action<SKRect> drawContent)
        {
            if (destBounds.Width <= 0 || destBounds.Height <= 0) return;

            float centerX = destBounds.Left + destBounds.Width * 0.5f;
            int rotation = _displayRotationDeg;
            double aspect = _captureAspectLongOverShort;

            // Portrait draw: aspect-fit the full frame, or aspect-fit the capture crop and scale the
            // frame so exactly the cropped region fills it (centre crop, no distortion).
            void DrawPortraitFraming(SKRect bounds)
            {
                if (aspect <= 0.0)
                {
                    drawContent(ComputeAspectFitRect(bounds, _outputW, _outputH));
                    return;
                }

                var (visible, content) = ComputeCaptureCropRects(bounds, _outputW, _outputH, aspect);
                canvas.Save();
                canvas.ClipRect(visible);
                drawContent(content);
                canvas.Restore();
            }

            if (rotation == 0 || rotation == 180)
            {
                if (!_mirrorH)
                {
                    DrawPortraitFraming(destBounds);
                    return;
                }

                canvas.Save();
                MirrorHorizontally(canvas, centerX);
                DrawPortraitFraming(destBounds);
                canvas.Restore();
                return;
            }

            // The SurfaceTexture transform already puts the buffer into the device's natural
            // orientation, so the remaining rotation to face the live display is counter-clockwise
            // by the display rotation.
            float rotationCw = (360 - rotation) % 360;
            float centerY = destBounds.Top + destBounds.Height * 0.5f;

            // In the rotated drawing space the visible slot is the UI slot rotated by -rotation,
            // which swaps its dimensions for 90/270.
            var viewport = SKRect.Create(centerX - destBounds.Height * 0.5f,
                                         centerY - destBounds.Width * 0.5f,
                                         destBounds.Height, destBounds.Width);

            canvas.Save();
            canvas.ClipRect(destBounds);
            if (_mirrorH)
            {
                // The mirror is applied before (outside) the display rotation, so it stays a
                // display-space left-right flip after the buffer is rotated into landscape.
                MirrorHorizontally(canvas, centerX);
            }
            canvas.RotateDegrees(rotationCw, centerX, centerY);

            if (aspect <= 0.0)
            {
                // Default 4:3 framing keeps today's centre-crop fill of the display.
                drawContent(ComputeAspectFillRect(viewport, _outputW, _outputH));
            }
            else
            {
                // The capture crop, centred in display space, expressed in the rotated drawing
                // space (dimensions swap for 90/270 because it is centred on the pivot).
                var displayVisible = ComputeAspectFitTargetRect(destBounds, aspect);
                var visible = SKRect.Create(
                    centerX - displayVisible.Height * 0.5f,
                    centerY - displayVisible.Width * 0.5f,
                    displayVisible.Height,
                    displayVisible.Width);
                var (framedVisible, content) = ComputeCaptureCropRects(visible, _outputW, _outputH, aspect);
                canvas.Save();
                canvas.ClipRect(framedVisible);
                drawContent(content);
                canvas.Restore();
            }

            canvas.Restore();
        }

        /// <summary>Flips the composite left-right about the vertical axis through <paramref name="pivotX"/>.</summary>
        private static void MirrorHorizontally(SKCanvas canvas, float pivotX)
        {
            canvas.Translate(pivotX, 0f);
            canvas.Scale(-1f, 1f);
            canvas.Translate(-pivotX, 0f);
        }

        private static SKRect ComputeAspectFillRect(SKRect bounds, int srcW, int srcH)
        {
            double srcAspect = (double)srcW / Math.Max(1, srcH);
            double dstAspect = bounds.Width / Math.Max(1f, bounds.Height);
            float drawW, drawH, drawX, drawY;
            if (dstAspect > srcAspect)
            {
                drawW = bounds.Width;
                drawH = (float)(drawW / srcAspect);
                drawX = bounds.Left;
                drawY = bounds.Top + (bounds.Height - drawH) * 0.5f;
            }
            else
            {
                drawH = bounds.Height;
                drawW = (float)(drawH * srcAspect);
                drawX = bounds.Left + (bounds.Width - drawW) * 0.5f;
                drawY = bounds.Top;
            }
            return SKRect.Create(drawX, drawY, drawW, drawH);
        }

        /// <summary>
        /// Visible rectangle (aspect-fit of the capture crop) and the full-frame draw rectangle
        /// scaled so the centre-cropped region exactly fills it. Both share a centre, so the crop
        /// stays centred; the draw rectangle overflows the visible one and must be clipped.
        /// </summary>
        private static (SKRect Visible, SKRect Content) ComputeCaptureCropRects(
            SKRect bounds, int srcW, int srcH, double longOverShort)
        {
            var (_, _, cropW, cropH) = CameraAspectRatio.ComputeCropRect(srcW, srcH, longOverShort);
            SKRect visible = ComputeAspectFitRect(bounds, cropW, cropH);
            float contentW = visible.Width * srcW / Math.Max(1, cropW);
            float contentH = visible.Height * srcH / Math.Max(1, cropH);
            var content = SKRect.Create(
                visible.MidX - contentW * 0.5f,
                visible.MidY - contentH * 0.5f,
                contentW,
                contentH);
            return (visible, content);
        }

        /// <summary>Centre rectangle with the given capture aspect (long/short) fitted inside <paramref name="bounds"/>.</summary>
        private static SKRect ComputeAspectFitTargetRect(SKRect bounds, double longOverShort)
        {
            double dstAspect = bounds.Width / Math.Max(1f, bounds.Height);
            double targetAspect = dstAspect >= 1.0 ? longOverShort : 1.0 / longOverShort;
            float w, h;
            if (targetAspect <= dstAspect)
            {
                h = bounds.Height;
                w = (float)(h * targetAspect);
            }
            else
            {
                w = bounds.Width;
                h = (float)(w / targetAspect);
            }
            return SKRect.Create(
                bounds.Left + (bounds.Width - w) * 0.5f,
                bounds.Top + (bounds.Height - h) * 0.5f,
                w, h);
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

            // Handles belong to the previous context (if any); drop them without GL calls.
            _softLightBlurProgram = 0;
            _softLightCompositeProgram = 0;
            _softLightUnavailable = false;
            ForgetSoftLightTargets();
            _toneCubeProgram = 0;
            _toneDownProgram = 0;
            _toneStatsProgram = 0;
            _toneApplyProgram = 0;
            _toneDisplayProgram = 0;
            _toneUnavailable = false;
            ForgetToneTargets();
            _displayTexId = 0;
            _displayFboId = 0;

            CompileProgram();
            CompileSoftLightPrograms();
            CompileTonePrograms();
            InitQuadVbo();

            int[] tex = new int[3];
            GLES20.GlGenTextures(3, tex, 0);
            _cameraTexId = tex[0];
            _lutTexId = tex[1];
            _outputTexId = tex[2];

            int[] fbos = new int[1];
            GLES20.GlGenFramebuffers(1, fbos, 0);
            _fboId = fbos[0];
            _displayTexId = _outputTexId;
            _displayFboId = _fboId;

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

            GLES20.GlBindTexture(GLES20.GlTexture2d, _outputTexId);
            GLES20.GlTexParameteri(GLES20.GlTexture2d, GLES20.GlTextureMinFilter, GLES20.GlLinear);
            GLES20.GlTexParameteri(GLES20.GlTexture2d, GLES20.GlTextureMagFilter, GLES20.GlLinear);
            GLES20.GlTexParameteri(GLES20.GlTexture2d, GLES20.GlTextureWrapS, GLES20.GlClampToEdge);
            GLES20.GlTexParameteri(GLES20.GlTexture2d, GLES20.GlTextureWrapT, GLES20.GlClampToEdge);
            GLES20.GlBindTexture(GLES20.GlTexture2d, 0);

            lock (_stateLock)
            {
                _lutDirty = true;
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
            int displayTex = _displayTexId != 0 ? _displayTexId : _outputTexId;
            if (_cachedOutputSkImage != null &&
                ReferenceEquals(_cachedSkiaGrContext, grContext) &&
                _cachedOutputTexId == displayTex)
            {
                return _cachedOutputSkImage;
            }

            ReleaseOutputSkImage();
            if (displayTex == 0 || _outputW <= 0 || _outputH <= 0) return null;

            var glInfo = new GRGlTextureInfo(GlTexture2dTarget, (uint)displayTex, GlRgba8SizedFormat);
            using var backendTex = new GRBackendTexture(_outputW, _outputH, false, glInfo);
            _cachedOutputSkImage = SKImage.FromTexture(grContext, backendTex, GRSurfaceOrigin.BottomLeft, SKColorType.Rgba8888);
            if (_cachedOutputSkImage == null)
            {
                var unsizedInfo = new GRGlTextureInfo(GlTexture2dTarget, (uint)displayTex, (uint)GLES20.GlRgba);
                using var unsizedBackend = new GRBackendTexture(_outputW, _outputH, false, unsizedInfo);
                _cachedOutputSkImage = SKImage.FromTexture(grContext, unsizedBackend, GRSurfaceOrigin.BottomLeft, SKColorType.Rgba8888);
            }
            _cachedSkiaGrContext = grContext;
            _cachedOutputTexId = displayTex;
            return _cachedOutputSkImage;
        }

        private void ReleaseOutputSkImage()
        {
            _cachedOutputSkImage?.Dispose();
            _cachedOutputSkImage = null;
            _cachedSkiaGrContext = null;
            _cachedOutputTexId = 0;
        }

        private bool UploadPendingLutIfDirty()
        {
            bool uploadedAny = false;
            ushort[]? halfUpload = null;
            byte[]? byteUpload = null;
            int atlasW = 0, atlasH = 0;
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

            GLES20.GlUniformMatrix4fv(_uStMatrixLoc, 1, false, _stMatrix, 0);
            GLES20.GlUniform2f(_uTexelSizeLoc, 1f / Math.Max(1, w), 1f / Math.Max(1, h));
            GLES20.GlUniform4f(_uLutDimLoc, p.LutSize, p.LutCols, Math.Max(1, p.AtlasW), Math.Max(1, p.AtlasH));
            GLES20.GlUniform1f(_uHdfLoc, p.Optical.HighlightDiffusion);
            GLES20.GlUniform1f(_uHalationLoc, p.Optical.Halation);
            GLES20.GlUniform1f(_uGrainLoc, p.Optical.GrainAmount);
            GLES20.GlUniform1f(_uTimeLoc, (float)((DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() % 10000L) * 0.001));
            GLES20.GlUniform1f(_uFlashLoc, p.Optical.Flash);
            GLES20.GlUniform1f(_uSharpnessLoc, p.Optical.SrgbSharpness);
            GLES20.GlUniform1f(_uEngineLutLoc, p.EngineLutMode ? 1f : 0f);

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

        // Preview scene: plain single pass when SoftLight is off, multi-pass otherwise.
        // The final (composited) texture is recorded for the Skia draw and readback.
        private void RenderPreviewScene(int width, int height, GpuShaderParams p)
        {
            // Fotufilm's composed LUT is the whole look: no soft-light diffusion.
            float strength = p.EngineLutMode ? 0f : Math.Clamp(p.Optical.SoftLight, 0f, 1f);
            if (strength >= CameraDisplayOperators.SoftLightMinStrength &&
                TryRenderSoftLightPreview(width, height, p, strength))
            {
                _displayTexId = _softLightFinal.Texture;
                _displayFboId = _softLightFinal.Framebuffer;
                return;
            }

            GLES20.GlBindFramebuffer(GLES20.GlFramebuffer, _fboId);
            GLES20.GlViewport(0, 0, width, height);
            GLES20.GlClearColor(0f, 0f, 0f, 1f);
            GLES20.GlClear(GLES20.GlColorBufferBit);
            if (!RenderToneAwarePass(width, height, p, _fboId, false))
            {
                DrawQuadPass(width, height, p);
            }
            _displayTexId = _outputTexId;
            _displayFboId = _fboId;
        }

        private bool TryRenderSoftLightPreview(int width, int height, GpuShaderParams p, float strength)
        {
            if (_softLightUnavailable || _softLightBlurProgram == 0 || _softLightCompositeProgram == 0)
            {
                return false;
            }

            var (workingW, workingH) = CameraDisplayOperators.SoftLightWorkingSize(width, height);
            if (!_softLightFinal.Ensure(width, height) ||
                !_softLightWorkH.Ensure(workingW, workingH) ||
                !_softLightWorkV.Ensure(workingW, workingH))
            {
                _softLightUnavailable = true;
                ReleasePreviewSoftLightTargets();
                return false;
            }

            while (GLES20.GlGetError() != GLES20.GlNoError) { }

            // Cube -> local tone -> flash + sharpness into the existing output target.
            GLES20.GlBindFramebuffer(GLES20.GlFramebuffer, _fboId);
            GLES20.GlViewport(0, 0, width, height);
            GLES20.GlClearColor(0f, 0f, 0f, 1f);
            GLES20.GlClear(GLES20.GlColorBufferBit);
            if (!RenderToneAwarePass(width, height, p, _fboId, false))
            {
                DrawQuadPass(width, height, p);
            }

            DrawSoftLightBlurPass(
                _softLightWorkH, _outputTexId,
                CameraDisplayOperators.SoftLightHorizontalSpread / workingW, 0f);
            DrawSoftLightBlurPass(
                _softLightWorkV, _softLightWorkH.Texture,
                0f, CameraDisplayOperators.SoftLightVerticalSpread / workingH);
            DrawSoftLightCompositePass(
                _outputTexId, _softLightWorkV.Texture,
                _softLightFinal.Framebuffer, width, height, strength);

            if (GLES20.GlGetError() != GLES20.GlNoError)
            {
                Log.Warn(LogTag, "Soft-light preview pass failed; falling back to the single pass");
                _softLightUnavailable = true;
                ReleasePreviewSoftLightTargets();
                return false;
            }
            return true;
        }

        private void RenderVideoScene(AndroidCameraVideoRecorder rec, GpuShaderParams p)
        {
            int width = Math.Max(1, rec.VideoWidth);
            int height = Math.Max(1, rec.VideoHeight);
            float strength = Math.Clamp(p.Optical.SoftLight, 0f, 1f);
            if (strength >= CameraDisplayOperators.SoftLightMinStrength &&
                TryRenderSoftLightVideo(width, height, p, strength))
            {
                return;
            }

            GLES20.GlBindFramebuffer(GLES20.GlFramebuffer, 0);
            GLES20.GlViewport(0, 0, width, height);
            GLES20.GlClearColor(0f, 0f, 0f, 1f);
            GLES20.GlClear(GLES20.GlColorBufferBit);
            if (!RenderToneAwarePass(width, height, p, 0, true))
            {
                DrawQuadPass(width, height, p);
            }
        }

        private bool TryRenderSoftLightVideo(int width, int height, GpuShaderParams p, float strength)
        {
            if (_softLightUnavailable || _softLightBlurProgram == 0 || _softLightCompositeProgram == 0)
            {
                return false;
            }

            var (workingW, workingH) = CameraDisplayOperators.SoftLightWorkingSize(width, height);
            if (!_videoCube.Ensure(width, height) ||
                !_videoWorkH.Ensure(workingW, workingH) ||
                !_videoWorkV.Ensure(workingW, workingH))
            {
                _softLightUnavailable = true;
                ReleaseVideoSoftLightTargets();
                return false;
            }

            while (GLES20.GlGetError() != GLES20.GlNoError) { }

            GLES20.GlBindFramebuffer(GLES20.GlFramebuffer, _videoCube.Framebuffer);
            GLES20.GlViewport(0, 0, width, height);
            GLES20.GlClearColor(0f, 0f, 0f, 1f);
            GLES20.GlClear(GLES20.GlColorBufferBit);
            if (!RenderToneAwarePass(width, height, p, _videoCube.Framebuffer, true))
            {
                DrawQuadPass(width, height, p);
            }

            DrawSoftLightBlurPass(
                _videoWorkH, _videoCube.Texture,
                CameraDisplayOperators.SoftLightHorizontalSpread / workingW, 0f);
            DrawSoftLightBlurPass(
                _videoWorkV, _videoWorkH.Texture,
                0f, CameraDisplayOperators.SoftLightVerticalSpread / workingH);
            DrawSoftLightCompositePass(
                _videoCube.Texture, _videoWorkV.Texture, 0, width, height, strength);

            if (GLES20.GlGetError() != GLES20.GlNoError)
            {
                Log.Warn(LogTag, "Soft-light video pass failed; falling back to the single pass");
                _softLightUnavailable = true;
                ReleaseVideoSoftLightTargets();
                return false;
            }
            return true;
        }

        private void DrawSoftLightBlurPass(GlRenderTarget target, int sourceTexture, float stepX, float stepY)
        {
            GLES20.GlBindFramebuffer(GLES20.GlFramebuffer, target.Framebuffer);
            GLES20.GlViewport(0, 0, target.Width, target.Height);
            GLES20.GlClearColor(0f, 0f, 0f, 1f);
            GLES20.GlClear(GLES20.GlColorBufferBit);
            GLES20.GlUseProgram(_softLightBlurProgram);
            GLES20.GlActiveTexture(GLES20.GlTexture0);
            GLES20.GlBindTexture(GLES20.GlTexture2d, sourceTexture);
            GLES20.GlUniform1i(_softBlurInputLoc, 0);
            GLES20.GlUniform2f(_softBlurStepLoc, stepX, stepY);
            DrawSoftLightQuad(_softBlurPosLoc, _softBlurTexLoc);
        }

        private void DrawSoftLightCompositePass(
            int originalTexture, int blurTexture, int destFramebuffer,
            int width, int height, float strength)
        {
            GLES20.GlBindFramebuffer(GLES20.GlFramebuffer, destFramebuffer);
            GLES20.GlViewport(0, 0, width, height);
            GLES20.GlClearColor(0f, 0f, 0f, 1f);
            GLES20.GlClear(GLES20.GlColorBufferBit);
            GLES20.GlUseProgram(_softLightCompositeProgram);
            GLES20.GlActiveTexture(GLES20.GlTexture0);
            GLES20.GlBindTexture(GLES20.GlTexture2d, originalTexture);
            GLES20.GlUniform1i(_softCompOriginalLoc, 0);
            GLES20.GlActiveTexture(GLES20.GlTexture1);
            GLES20.GlBindTexture(GLES20.GlTexture2d, blurTexture);
            GLES20.GlUniform1i(_softCompBlurLoc, 1);
            GLES20.GlUniform1f(_softCompAmountLoc, strength);
            DrawSoftLightQuad(_softCompPosLoc, _softCompTexLoc);
            GLES20.GlActiveTexture(GLES20.GlTexture0);
        }

        private void DrawSoftLightQuad(int positionLoc, int texCoordLoc)
        {
            if (_vboId == 0) return;
            GLES20.GlBindBuffer(GLES20.GlArrayBuffer, _vboId);
            if (positionLoc >= 0)
            {
                GLES20.GlEnableVertexAttribArray(positionLoc);
                GLES20.GlVertexAttribPointer(positionLoc, 2, GLES20.GlFloat, false, 16, 0);
            }
            if (texCoordLoc >= 0)
            {
                GLES20.GlEnableVertexAttribArray(texCoordLoc);
                GLES20.GlVertexAttribPointer(texCoordLoc, 2, GLES20.GlFloat, false, 16, 8);
            }
            GLES20.GlDrawArrays(GLES20.GlTriangleStrip, 0, 4);
            if (positionLoc >= 0) GLES20.GlDisableVertexAttribArray(positionLoc);
            if (texCoordLoc >= 0) GLES20.GlDisableVertexAttribArray(texCoordLoc);
            GLES20.GlBindBuffer(GLES20.GlArrayBuffer, 0);
        }

        private void ReleasePreviewSoftLightTargets()
        {
            _softLightFinal.Release();
            _softLightWorkH.Release();
            _softLightWorkV.Release();
        }

        private void ReleaseVideoSoftLightTargets()
        {
            _videoCube.Release();
            _videoWorkH.Release();
            _videoWorkV.Release();
        }

        private void ForgetSoftLightTargets()
        {
            _softLightFinal.Forget();
            _softLightWorkH.Forget();
            _softLightWorkV.Forget();
            _videoCube.Forget();
            _videoWorkH.Forget();
            _videoWorkV.Forget();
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
                        RenderVideoScene(rec, shaderParams);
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

            const string fragSrcTemplate =
                "#extension GL_OES_EGL_image_external : require\n" +
                "precision highp float;\n" +
                "// C4c: the viewfinder samples the 33^3 composite cube baked by\n" +
                "// RealTimeFilmPreviewRenderer/CameraDisplayOperators. No Photon GLSL is\n" +
                "// copied here; the CPU bake is the only implementation of the C4b batch.\n" +
                "// C4d: DirectFlash and sRGB sharpness are post-cube display terms mirroring\n" +
                "// the shared CameraDisplayOperators math; strengths are injected below from\n" +
                "// those C# constants so the CPU and GL paths cannot drift.\n" +
                "varying vec2 vTexCoord;\n" +
                "uniform samplerExternalOES uCameraTexture;\n" +
                "uniform sampler2D uLutTexture;\n" +
                "uniform vec2 uTexelSize;\n" +
                "uniform vec4 uLutDim;\n" +
                "uniform float uHdf;\n" +
                "uniform float uHalation;\n" +
                "uniform float uGrain;\n" +
                "uniform float uTime;\n" +
                "uniform float uFlash;\n" +
                "uniform float uSharpness;\n" +
                "uniform float uEngineLut;\n" +
                "float hash12(vec2 p) {\n" +
                "    vec3 p3 = fract(vec3(p.xyx) * 0.1031);\n" +
                "    p3 += dot(p3, p3.yzx + 33.33);\n" +
                "    return fract((p3.x + p3.y) * p3.z);\n" +
                "}\n" +
                CameraPreviewDither.GlslHelpers +
                "vec3 applyDirectFlash(vec3 c, vec2 uv) {\n" +
                "    if (uFlash <= 0.0005) {\n" +
                "        return c;\n" +
                "    }\n" +
                "    float aspect = uTexelSize.y / max(uTexelSize.x, 0.000001);\n" +
                "    vec2 p = vec2((uv.x - 0.5) * aspect, uv.y - 0.5);\n" +
                "    float cornerNorm = sqrt(0.25 * aspect * aspect + 0.25);\n" +
                "    float radiusSq = clamp(dot(p, p) / (cornerNorm * cornerNorm), 0.0, 1.0);\n" +
                "    float edge = 1.0 - radiusSq;\n" +
                "    float falloff = edge * edge;\n" +
                "    float boost = uFlash * __FLASH_BOOST__ * falloff;\n" +
                "    vec3 headroom = clamp(vec3(1.0) - c, 0.0, 1.0);\n" +
                "    return c + vec3(boost) * headroom;\n" +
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
                "vec3 evaluateColor(vec3 rawSrc) {\n" +
                "    return sampleLut3D(clamp(rawSrc, 0.0, 1.0));\n" +
                "}\n" +
                "void main() {\n" +
                "    float ditherOffset = (previewDither(gl_FragCoord.xy) - 0.5) / 255.0;\n" +
                "    vec3 src = texture2D(uCameraTexture, vTexCoord).rgb;\n" +
                "    if (uEngineLut > 0.5) {\n" +
                "        // Engine LUT (Fotufilm/Spektrafilm): the 65^3 display-sRGB look\n" +
                "        // is the whole preview. No flash, sharpness, HDF, halation or\n" +
                "        // grain; the shared ordered dither is the final write.\n" +
                "        vec3 look = sampleLut3D(clamp(src, 0.0, 1.0));\n" +
                "        gl_FragColor = vec4(clamp(look + vec3(ditherOffset), 0.0, 1.0), 1.0);\n" +
                "        return;\n" +
                "    }\n" +
                "    vec3 color = evaluateColor(src);\n" +
                "    color = applyDirectFlash(color, vTexCoord);\n" +
                "    if (abs(uSharpness) > 0.0005) {\n" +
                "        vec2 sd = uTexelSize * __SHARP_TAP_SCALE__;\n" +
                "        vec2 uvE = clamp(vTexCoord + vec2(sd.x, 0.0), 0.0, 1.0);\n" +
                "        vec2 uvW = clamp(vTexCoord - vec2(sd.x, 0.0), 0.0, 1.0);\n" +
                "        vec2 uvS = clamp(vTexCoord + vec2(0.0, sd.y), 0.0, 1.0);\n" +
                "        vec2 uvN = clamp(vTexCoord - vec2(0.0, sd.y), 0.0, 1.0);\n" +
                "        vec3 cE = applyDirectFlash(evaluateColor(texture2D(uCameraTexture, uvE).rgb), uvE);\n" +
                "        vec3 cW = applyDirectFlash(evaluateColor(texture2D(uCameraTexture, uvW).rgb), uvW);\n" +
                "        vec3 cS = applyDirectFlash(evaluateColor(texture2D(uCameraTexture, uvS).rgb), uvS);\n" +
                "        vec3 cN = applyDirectFlash(evaluateColor(texture2D(uCameraTexture, uvN).rgb), uvN);\n" +
                "        vec3 blurred = (cE + cW + cS + cN) * 0.25;\n" +
                "        color = clamp(color + uSharpness * __SHARP_GAIN__ * (color - blurred), 0.0, 1.0);\n" +
                "    }\n" +
                "    if (uHdf > 0.005 || uHalation > 0.005) {\n" +
                "        vec2 d = uTexelSize * 8.0;\n" +
                "        vec3 blur = vec3(0.0);\n" +
                "        blur += evaluateColor(texture2D(uCameraTexture, clamp(vTexCoord + vec2(d.x, 0.0), 0.0, 1.0)).rgb);\n" +
                "        blur += evaluateColor(texture2D(uCameraTexture, clamp(vTexCoord - vec2(d.x, 0.0), 0.0, 1.0)).rgb);\n" +
                "        blur += evaluateColor(texture2D(uCameraTexture, clamp(vTexCoord + vec2(0.0, d.y), 0.0, 1.0)).rgb);\n" +
                "        blur += evaluateColor(texture2D(uCameraTexture, clamp(vTexCoord - vec2(0.0, d.y), 0.0, 1.0)).rgb);\n" +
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
                "    color = clamp(color + vec3(ditherOffset), 0.0, 1.0);\n" +
                "    gl_FragColor = vec4(color, 1.0);\n" +
                "}\n";

            string fragSrc = fragSrcTemplate
                .Replace("__FLASH_BOOST__", GlslFloat(CameraDisplayOperators.FlashMaxBoost))
                .Replace("__SHARP_TAP_SCALE__", GlslFloat(CameraDisplayOperators.SrgbSharpnessTapScale))
                .Replace("__SHARP_GAIN__", GlslFloat(CameraDisplayOperators.SrgbSharpnessGain));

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
            _uTexelSizeLoc = GLES20.GlGetUniformLocation(_programId, "uTexelSize");
            _uLutDimLoc = GLES20.GlGetUniformLocation(_programId, "uLutDim");
            _uHdfLoc = GLES20.GlGetUniformLocation(_programId, "uHdf");
            _uHalationLoc = GLES20.GlGetUniformLocation(_programId, "uHalation");
            _uGrainLoc = GLES20.GlGetUniformLocation(_programId, "uGrain");
            _uTimeLoc = GLES20.GlGetUniformLocation(_programId, "uTime");
            _uFlashLoc = GLES20.GlGetUniformLocation(_programId, "uFlash");
            _uSharpnessLoc = GLES20.GlGetUniformLocation(_programId, "uSharpness");
            _uEngineLutLoc = GLES20.GlGetUniformLocation(_programId, "uEngineLut");
        }

        private void CompileSoftLightPrograms()
        {
            const string vertSrc =
                "attribute vec2 aPosition;\n" +
                "attribute vec2 aTexCoord;\n" +
                "varying vec2 vTexCoord;\n" +
                "void main() {\n" +
                "    gl_Position = vec4(aPosition, 0.0, 1.0);\n" +
                "    vTexCoord = aTexCoord;\n" +
                "}\n";

            _softLightBlurProgram = LinkSoftLightProgram(vertSrc, BuildSoftLightBlurFragmentSource());
            if (_softLightBlurProgram != 0)
            {
                _softBlurPosLoc = GLES20.GlGetAttribLocation(_softLightBlurProgram, "aPosition");
                _softBlurTexLoc = GLES20.GlGetAttribLocation(_softLightBlurProgram, "aTexCoord");
                _softBlurInputLoc = GLES20.GlGetUniformLocation(_softLightBlurProgram, "uInputTexture");
                _softBlurStepLoc = GLES20.GlGetUniformLocation(_softLightBlurProgram, "uBlurStep");
            }

            _softLightCompositeProgram = LinkSoftLightProgram(vertSrc, BuildSoftLightCompositeFragmentSource());
            if (_softLightCompositeProgram != 0)
            {
                _softCompPosLoc = GLES20.GlGetAttribLocation(_softLightCompositeProgram, "aPosition");
                _softCompTexLoc = GLES20.GlGetAttribLocation(_softLightCompositeProgram, "aTexCoord");
                _softCompOriginalLoc = GLES20.GlGetUniformLocation(_softLightCompositeProgram, "uOriginalTexture");
                _softCompBlurLoc = GLES20.GlGetUniformLocation(_softLightCompositeProgram, "uSoftLightTexture");
                _softCompAmountLoc = GLES20.GlGetUniformLocation(_softLightCompositeProgram, "uSoftLight");
            }

            if (_softLightBlurProgram == 0 || _softLightCompositeProgram == 0)
            {
                _softLightUnavailable = true;
            }
        }

        private int LinkSoftLightProgram(string vertexSource, string fragmentSource)
        {
            int vs = CompileShader(GLES20.GlVertexShader, vertexSource);
            int fs = CompileShader(GLES20.GlFragmentShader, fragmentSource);
            if (vs == 0 || fs == 0)
            {
                if (vs != 0) GLES20.GlDeleteShader(vs);
                if (fs != 0) GLES20.GlDeleteShader(fs);
                return 0;
            }

            int program = GLES20.GlCreateProgram();
            GLES20.GlAttachShader(program, vs);
            GLES20.GlAttachShader(program, fs);
            GLES20.GlLinkProgram(program);
            int[] linked = new int[1];
            GLES20.GlGetProgramiv(program, GLES20.GlLinkStatus, linked, 0);
            GLES20.GlDeleteShader(vs);
            GLES20.GlDeleteShader(fs);
            if (linked[0] == 0)
            {
                Log.Error(LogTag, $"Soft-light program link error: {GLES20.GlGetProgramInfoLog(program)}");
                GLES20.GlDeleteProgram(program);
                return 0;
            }
            return program;
        }

        private static string BuildSoftLightBlurFragmentSource()
        {
            string taps = "";
            float[] offsets = CameraDisplayOperators.SoftLightBlurOffsets;
            float[] weights = CameraDisplayOperators.SoftLightBlurWeights;
            for (int i = 0; i < offsets.Length; i++)
            {
                string offset = GlslFloatPrecise(offsets[i]);
                string weight = GlslFloatPrecise(weights[i]);
                taps +=
                    "    sum += texture2D(uInputTexture, clamp(vTexCoord + " + offset + " * uBlurStep, 0.0, 1.0)).rgb * " + weight + ";\n" +
                    "    sum += texture2D(uInputTexture, clamp(vTexCoord - " + offset + " * uBlurStep, 0.0, 1.0)).rgb * " + weight + ";\n";
            }

            return
                "precision highp float;\n" +
                "// C4e own ES2 separable soft-light blur: one axis per pass, taps and\n" +
                "// weights injected from CameraDisplayOperators (shared with the CPU).\n" +
                "varying vec2 vTexCoord;\n" +
                "uniform sampler2D uInputTexture;\n" +
                "uniform vec2 uBlurStep;\n" +
                "void main() {\n" +
                "    vec3 sum = texture2D(uInputTexture, vTexCoord).rgb * " +
                GlslFloatPrecise(CameraDisplayOperators.SoftLightBlurCenterWeight) + ";\n" +
                taps +
                "    gl_FragColor = vec4(sum, 1.0);\n" +
                "}\n";
        }

        private static string BuildSoftLightCompositeFragmentSource()
        {
            return
                "precision highp float;\n" +
                "// C4e own ES2 screen-blend composite; constants injected from\n" +
                "// CameraDisplayOperators so CPU and GL cannot drift.\n" +
                "varying vec2 vTexCoord;\n" +
                "uniform sampler2D uOriginalTexture;\n" +
                "uniform sampler2D uSoftLightTexture;\n" +
                "uniform float uSoftLight;\n" +
                CameraPreviewDither.GlslHelpers +
                "void main() {\n" +
                "    float ditherOffset = (previewDither(gl_FragCoord.xy) - 0.5) / 255.0;\n" +
                "    vec4 color = texture2D(uOriginalTexture, vTexCoord);\n" +
                "    vec3 softBlur = texture2D(uSoftLightTexture, vTexCoord).rgb;\n" +
                "    vec3 screen = vec3(1.0) - (vec3(1.0) - color.rgb) * (vec3(1.0) - softBlur);\n" +
                "    vec3 softGlow = mix(color.rgb, screen, " +
                GlslFloatPrecise(CameraDisplayOperators.SoftLightScreenMix) + ");\n" +
                "    color.rgb = mix(color.rgb, softGlow, uSoftLight * " +
                GlslFloatPrecise(CameraDisplayOperators.SoftLightStrengthScale) + ");\n" +
                "    float softLuma = dot(softBlur, vec3(0.2126, 0.7152, 0.0722));\n" +
                "    color.rgb += vec3(softLuma) * (uSoftLight * " +
                GlslFloatPrecise(CameraDisplayOperators.SoftLightLumaLift) + ");\n" +
                "    color.rgb = (color.rgb - vec3(0.5)) * (vec3(1.0 - uSoftLight * " +
                GlslFloatPrecise(CameraDisplayOperators.SoftLightContrastSoften) + ")) + vec3(0.5);\n" +
                "    gl_FragColor = vec4(clamp(color.rgb + vec3(ditherOffset), 0.0, 1.0), 1.0);\n" +
                "}\n";
        }

        // GLSL ES has no "1f"; always emit a decimal point for float literals.
        private static string GlslFloat(float value) =>
            value.ToString("0.0###", CultureInfo.InvariantCulture);

        // Soft-light taps include a 0.000005 weight; keep enough digits to survive
        // the round-trip into GLSL float literals.
        private static string GlslFloatPrecise(float value) =>
            value.ToString("0.0#######", CultureInfo.InvariantCulture);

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
    }
}

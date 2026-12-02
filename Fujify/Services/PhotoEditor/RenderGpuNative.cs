/*
 * This file is part of Fujify.
 *
 * Copyright (C) 2024 Isidore Paulin contact@ipweb.dev
 *
 * This program is free software: you can redistribute it and/or modify
 * it under the terms of the GNU General Public License as published by
 * the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version.
 *
 * This program is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the
 * GNU General Public License for more details.
 *
 * You should have received a copy of the GNU General Public License
 * along with this program. If not, see <https://www.gnu.org/licenses/>.
 */

using System;
using System.Runtime.InteropServices;

namespace Fujify.Services.PhotoEditor
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Vec4f
    {
        public float X;
        public float Y;
        public float Z;
        public float W;

        public Vec4f(float x, float y, float z, float w)
        {
            X = x;
            Y = y;
            Z = z;
            W = w;
        }
    }

    /// <summary>
    /// Byte-for-byte mirror of Rust `NativeGpuUniforms` (`native/render_gpu_ffi/src/types.rs`).
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeGpuUniforms
    {
        public Vec4f ViewRect;
        public Vec4f SwapParams;
        public Vec4f ImgSize;
        public Vec4f RoiNormRect;
        public Vec4f RoiPixelOffset;

        public Vec4f WbRow0;
        public Vec4f WbRow1;
        public Vec4f WbRow2;
        public Vec4f ExposureAcros;
        public Vec4f SceneParams;
        public Vec4f ToneFlags;
        public Vec4f LutParams;

        public Vec4f DisplayFlags;
        public Vec4f ColorParams;

        public Vec4f DetailParams;
        public Vec4f ShpParams;
        public Vec4f VigParams;
        public Vec4f VigParams2;
        public Vec4f GrainParams;

        public Vec4f PtHeader;
        public Vec4f PtA0; public Vec4f PtA1; public Vec4f PtA2; public Vec4f PtA3;
        public Vec4f PtB0; public Vec4f PtB1; public Vec4f PtB2; public Vec4f PtB3;
        public Vec4f PtC0; public Vec4f PtC1; public Vec4f PtC2; public Vec4f PtC3;

        public Vec4f GradeShd;
        public Vec4f GradeMid;
        public Vec4f GradeHlt;
        public Vec4f GradeGlb;
        public Vec4f GradeBlendBal;
    }

    internal static class RenderGpuNative
    {
        public const uint HandleHeadless = 0;
        public const uint HandleHwnd = 1;
        public const uint HandleNsView = 2;
        public const uint HandleAndroidNativeWindow = 3;
        public const uint HandleUiView = 4;
        public const uint HandleXlib = 5;

        private const string LibName = "render_gpu_ffi";

        static RenderGpuNative()
        {
            NativeLibraryResolver.EnsureRegistered();
        }

        [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
        public static extern uint rgpu_abi_version();

        [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr rgpu_create_renderer(
            uint handleKind,
            UIntPtr windowHandle,
            UIntPtr displayHandle,
            uint width,
            uint height);

        [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void rgpu_destroy_renderer(IntPtr ptr);

        [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void rgpu_resize(IntPtr ptr, uint width, uint height);

        [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
        public static extern uint rgpu_upload_base_image(
            IntPtr ptr,
            uint isRoi,
            uint width,
            uint height,
            ref ushort rgba16f,
            UIntPtr u16Len,
            uint radTex,
            uint radClar,
            uint radShp);

        [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
        public static extern uint rgpu_update_detail_radii(
            IntPtr ptr,
            uint isRoi,
            uint radTex,
            uint radClar,
            uint radShp);

        [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
        public static extern uint rgpu_upload_lut1d(
            IntPtr ptr,
            uint width,
            uint height,
            ref ushort rgba16f,
            UIntPtr u16Len);

        [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
        public static extern uint rgpu_upload_film_lut(
            IntPtr ptr,
            uint width,
            uint height,
            ref ushort rgba16f,
            UIntPtr u16Len);

        [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void rgpu_clear_roi(IntPtr ptr);

        [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
        public static extern uint rgpu_set_uniforms_and_present(
            IntPtr ptr,
            uint isRoiUniforms,
            in NativeGpuUniforms uniforms,
            uint doPresent);

        [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
        public static extern uint rgpu_render_headless_bgra(
            IntPtr ptr,
            uint outW,
            uint outH,
            [Out] byte[] outBgra,
            UIntPtr outLen);
    }

    /// <summary>
    /// Stateful C# wrapper around a native `NativeGpuRenderer` pointer that minimizes GPU texture uploads
    /// across slider drags, pan/zoom gestures, LUT swaps, and zoomed ROI transitions.
    /// </summary>
    internal sealed class NativeGpuSession : IDisposable
    {
        private readonly object _sync = new();
        private IntPtr _renderer;

        private long _uploadedFullBaseVer;
        private int _uploadedFullRadKey = -1;
        private long _uploadedRoiBaseVer;
        private int _uploadedRoiRadKey = -1;
        private bool _hasRoi;

        private int _cachedLut1DSig;
        private bool _hasUploadedLut1D;
        private int _r0Sig, _r1Sig, _r2Sig, _r3Sig;
        private readonly Half[] _lut1DBuf = new Half[GpuPhotoRenderPipeline.Lut1DWidth * GpuPhotoRenderPipeline.Lut1DHeight * 4];

        private LutCube3D? _uploadedFilmLutRef;
        private int _filmLutSize = 2;
        private int _filmLutCols = 2;

        private float _viewX, _viewY, _viewW, _viewH;
        private float _swapW = 1f, _swapH = 1f;
        private GpuRenderFrame? _lastFullFrame;
        private GpuRenderFrame? _lastRoiFrame;

        public bool IsCreated
        {
            get { lock (_sync) return _renderer != IntPtr.Zero; }
        }

        public bool Create(uint handleKind, UIntPtr windowHandle, UIntPtr displayHandle, uint width, uint height)
        {
            lock (_sync)
            {
                DestroyLocked();
                _swapW = Math.Max(1f, width);
                _swapH = Math.Max(1f, height);
                try
                {
                    if (RenderGpuNative.rgpu_abi_version() != 1) return false;
                    _renderer = RenderGpuNative.rgpu_create_renderer(handleKind, windowHandle, displayHandle, Math.Max(1u, width), Math.Max(1u, height));
                    return _renderer != IntPtr.Zero;
                }
                catch
                {
                    _renderer = IntPtr.Zero;
                    return false;
                }
            }
        }

        public void Resize(uint width, uint height)
        {
            lock (_sync)
            {
                if (_renderer == IntPtr.Zero) return;
                _swapW = Math.Max(1f, width);
                _swapH = Math.Max(1f, height);
                RenderGpuNative.rgpu_resize(_renderer, Math.Max(1u, width), Math.Max(1u, height));
            }
        }

        public void SetViewportRect(double x, double y, double w, double h, double swapW, double swapH, bool presentIfReady)
        {
            lock (_sync)
            {
                _viewX = (float)x;
                _viewY = (float)y;
                _viewW = (float)w;
                _viewH = (float)h;
                _swapW = Math.Max(1f, (float)swapW);
                _swapH = Math.Max(1f, (float)swapH);
                if (_renderer == IntPtr.Zero || !presentIfReady || _lastFullFrame == null) return;

                if (_hasRoi && _lastRoiFrame != null)
                {
                    PushUniformsLocked(_lastFullFrame, isRoi: false, doPresent: false);
                    PushUniformsLocked(_lastRoiFrame, isRoi: true, doPresent: true);
                }
                else
                {
                    PushUniformsLocked(_lastFullFrame, isRoi: false, doPresent: true);
                }
            }
        }

        public bool RenderFrame(GpuRenderFrame fullFrame, GpuRenderFrame? roiFrame, bool present = true)
        {
            lock (_sync)
            {
                if (_renderer == IntPtr.Zero) return false;

                if (!EnsureSlotUploadedLocked(fullFrame.Base, isRoi: false)) return false;

                if (roiFrame != null)
                {
                    if (!EnsureSlotUploadedLocked(roiFrame.Base, isRoi: true)) return false;
                    _hasRoi = true;
                }
                else if (_hasRoi)
                {
                    RenderGpuNative.rgpu_clear_roi(_renderer);
                    _hasRoi = false;
                }

                var activeEdit = (roiFrame ?? fullFrame).Edit;
                var activeLut = (roiFrame ?? fullFrame).FilmLut;
                EnsureLut1DLocked(activeEdit, out bool lut1DHasData);
                EnsureFilmLutLocked(activeLut);

                _lastFullFrame = fullFrame;
                _lastRoiFrame = roiFrame;

                if (roiFrame != null)
                {
                    if (!PushUniformsLocked(fullFrame, isRoi: false, doPresent: false, lut1DHasData)) return false;
                    return PushUniformsLocked(roiFrame, isRoi: true, doPresent: present, lut1DHasData);
                }
                return PushUniformsLocked(fullFrame, isRoi: false, doPresent: present, lut1DHasData);
            }
        }

        public bool RenderHeadlessBgra(uint outW, uint outH, byte[] dstBgra)
        {
            lock (_sync)
            {
                if (_renderer == IntPtr.Zero || dstBgra.Length < checked((int)(outW * outH * 4))) return false;
                return RenderGpuNative.rgpu_render_headless_bgra(_renderer, outW, outH, dstBgra, (UIntPtr)dstBgra.Length) != 0;
            }
        }

        public void ClearRoi()
        {
            lock (_sync)
            {
                if (_renderer == IntPtr.Zero || !_hasRoi) return;
                _hasRoi = false;
                _lastRoiFrame = null;
                RenderGpuNative.rgpu_clear_roi(_renderer);
                if (_lastFullFrame != null)
                {
                    PushUniformsLocked(_lastFullFrame, isRoi: false, doPresent: true);
                }
            }
        }

        private bool EnsureSlotUploadedLocked(RawPhotoRenderEngine.GpuBaseSnapshot snap, bool isRoi)
        {
            Half[]? halfRgba = snap.BaseHalfRgba;
            if (halfRgba == null || halfRgba.Length < snap.Width * snap.Height * 4) return false;

            int radKey = HashCode.Combine(snap.TexRadius, snap.ClarRadius, snap.ShpRadius);
            long cachedVer = isRoi ? _uploadedRoiBaseVer : _uploadedFullBaseVer;
            int cachedRad = isRoi ? _uploadedRoiRadKey : _uploadedFullRadKey;

            if (cachedVer != snap.BaseVersion)
            {
                var u16Span = MemoryMarshal.Cast<Half, ushort>(halfRgba.AsSpan(0, snap.Width * snap.Height * 4));
                uint ok = RenderGpuNative.rgpu_upload_base_image(
                    _renderer,
                    isRoi ? 1u : 0u,
                    (uint)snap.Width,
                    (uint)snap.Height,
                    ref u16Span[0],
                    (UIntPtr)u16Span.Length,
                    (uint)snap.TexRadius,
                    (uint)snap.ClarRadius,
                    (uint)snap.ShpRadius);
                if (ok == 0) return false;
                if (isRoi)
                {
                    _uploadedRoiBaseVer = snap.BaseVersion;
                    _uploadedRoiRadKey = radKey;
                }
                else
                {
                    _uploadedFullBaseVer = snap.BaseVersion;
                    _uploadedFullRadKey = radKey;
                }
            }
            else if (cachedRad != radKey)
            {
                uint ok = RenderGpuNative.rgpu_update_detail_radii(
                    _renderer,
                    isRoi ? 1u : 0u,
                    (uint)snap.TexRadius,
                    (uint)snap.ClarRadius,
                    (uint)snap.ShpRadius);
                if (ok == 0) return false;
                if (isRoi) _uploadedRoiRadKey = radKey;
                else _uploadedFullRadKey = radKey;
            }
            return true;
        }

        private void EnsureLut1DLocked(RawEditParameters p, out bool lut1DHasData)
        {
            if (!GpuPhotoRenderPipeline.NeedsLut1D(p))
            {
                lut1DHasData = false;
                return;
            }
            lut1DHasData = true;
            int sig = GpuPhotoRenderPipeline.ComputeLut1DSignature(p);
            if (_hasUploadedLut1D && _cachedLut1DSig == sig) return;

            GpuPhotoRenderPipeline.FillLut1DHalfBuffer(p, _lut1DBuf, ref _r0Sig, ref _r1Sig, ref _r2Sig, ref _r3Sig, !_hasUploadedLut1D);
            var u16Span = MemoryMarshal.Cast<Half, ushort>(_lut1DBuf.AsSpan());
            if (RenderGpuNative.rgpu_upload_lut1d(_renderer, GpuPhotoRenderPipeline.Lut1DWidth, GpuPhotoRenderPipeline.Lut1DHeight, ref u16Span[0], (UIntPtr)u16Span.Length) != 0)
            {
                _cachedLut1DSig = sig;
                _hasUploadedLut1D = true;
            }
        }

        private void EnsureFilmLutLocked(LutCube3D? lut)
        {
            if (lut == null || lut.Size < 2)
            {
                _filmLutSize = 2;
                _filmLutCols = 2;
                return;
            }
            if (ReferenceEquals(_uploadedFilmLutRef, lut)) return;

            int cols = (int)MathF.Ceiling(MathF.Sqrt(lut.Size));
            Half[] halfRgba = GpuPhotoRenderPipeline.BuildFilmLutAtlasHalf(lut, cols, out int w, out int h);
            var u16Span = MemoryMarshal.Cast<Half, ushort>(halfRgba.AsSpan());
            if (RenderGpuNative.rgpu_upload_film_lut(_renderer, (uint)w, (uint)h, ref u16Span[0], (UIntPtr)u16Span.Length) != 0)
            {
                _uploadedFilmLutRef = lut;
                _filmLutSize = lut.Size;
                _filmLutCols = cols;
            }
        }

        private bool PushUniformsLocked(GpuRenderFrame frame, bool isRoi, bool doPresent, bool? lut1DHasDataOverride = null)
        {
            bool lut1DHas = lut1DHasDataOverride ?? GpuPhotoRenderPipeline.NeedsLut1D(frame.Edit);
            NativeGpuUniforms u = default;
            GpuPhotoRenderPipeline.PopulateNativeUniforms(
                ref u,
                frame.Base,
                frame,
                _filmLutSize,
                _filmLutCols,
                _viewX,
                _viewY,
                _viewW,
                _viewH,
                _swapW,
                _swapH,
                isRoiPass: isRoi,
                lut1DHasData: lut1DHas);
            return RenderGpuNative.rgpu_set_uniforms_and_present(_renderer, isRoi ? 1u : 0u, in u, doPresent ? 1u : 0u) != 0;
        }

        private void DestroyLocked()
        {
            if (_renderer != IntPtr.Zero)
            {
                RenderGpuNative.rgpu_destroy_renderer(_renderer);
                _renderer = IntPtr.Zero;
            }
            _uploadedFullBaseVer = 0;
            _uploadedFullRadKey = -1;
            _uploadedRoiBaseVer = 0;
            _uploadedRoiRadKey = -1;
            _hasRoi = false;
            _hasUploadedLut1D = false;
            _uploadedFilmLutRef = null;
            _lastFullFrame = null;
            _lastRoiFrame = null;
        }

        public void Dispose()
        {
            lock (_sync) DestroyLocked();
        }
    }
}

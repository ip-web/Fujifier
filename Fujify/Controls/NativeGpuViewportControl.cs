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
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Fujify.Services.PhotoEditor;

namespace Fujify.Controls
{
    /// <summary>
    /// Platform hook registered by Fujify.Android (using Android SurfaceView + libandroid.so ANativeWindow_fromSurface)
    /// so the shared Fujify project can embed a hardware wgpu SurfaceView on Android without referencing Mono.Android.
    /// </summary>
    public interface INativeGpuAndroidSurfaceFactory
    {
        IPlatformHandle CreateAndroidSurface(
            IPlatformHandle parent,
            Action<IntPtr, int, int> onSurfaceReady,
            Action<int, int> onSurfaceResized,
            Action onSurfaceDestroyed);

        void DestroyAndroidSurface(IPlatformHandle handle);
    }

    public static class NativeGpuPlatformBridge
    {
        public static INativeGpuAndroidSurfaceFactory? AndroidSurfaceFactory { get; set; }
    }

    /// <summary>
    /// Native OS child surface hosted directly inside the Avalonia viewport and driven by `render_gpu_ffi` (wgpu DX12/Metal/Vulkan).
    /// Bypasses Avalonia retained composition and Skia during Loupe editing, swaps cleanly back to Avalonia when hidden
    /// for overlays, Crop, Masks, Compare, Before/After, or modals while keeping GPU VRAM state alive.
    /// </summary>
    public sealed class NativeGpuViewportControl : NativeControlHost
    {
        public static readonly StyledProperty<object?> RenderFrameProperty =
            AvaloniaProperty.Register<NativeGpuViewportControl, object?>(nameof(RenderFrame));

        public static readonly StyledProperty<long> FrameVersionProperty =
            AvaloniaProperty.Register<NativeGpuViewportControl, long>(nameof(FrameVersion));

        public static readonly StyledProperty<object?> RoiFrameProperty =
            AvaloniaProperty.Register<NativeGpuViewportControl, object?>(nameof(RoiFrame));

        private readonly NativeGpuSession _session = new();
        private bool? _lastAvailability;
        private IntPtr _androidWindowHandle;
        private uint _surfaceKind;
        private UIntPtr _windowPtr;
        private UIntPtr _displayPtr;
        private double _viewX, _viewY, _viewW, _viewH;
        private bool _hasViewRect;

        static NativeGpuViewportControl()
        {
            AffectsMeasure<NativeGpuViewportControl>();
        }

        public object? RenderFrame
        {
            get => GetValue(RenderFrameProperty);
            set => SetValue(RenderFrameProperty, value);
        }

        public long FrameVersion
        {
            get => GetValue(FrameVersionProperty);
            set => SetValue(FrameVersionProperty, value);
        }

        public object? RoiFrame
        {
            get => GetValue(RoiFrameProperty);
            set => SetValue(RoiFrameProperty, value);
        }

        public event Action<bool>? NativeGpuAvailabilityChanged;

        public bool IsNativeRendererActive => _session.IsCreated;

        private const int GwlExStyle = -20;
        private const int GwlpWndProc = -4;
        private const int WsExTransparent = 0x00000020;
        private const uint WmNcHitTest = 0x0084;
        private const uint GaParent = 1;
        private const uint GaRoot = 2;
        private static readonly IntPtr HtTransparent = new(-1);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        private IntPtr _win32Hwnd;
        private readonly System.Collections.Generic.Dictionary<IntPtr, IntPtr> _win32OrigWndProcs = new();
        private WndProcDelegate? _transparentWndProc;
        private IntPtr _transparentWndProcPtr;

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnableWindow(IntPtr hWnd, [MarshalAs(UnmanagedType.Bool)] bool bEnable);

        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
        private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
        private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
        private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
        private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [DllImport("user32.dll")]
        private static extern IntPtr CallWindowProcW(IntPtr lpPrevWndFunc, IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        private static IntPtr GetWindowLongPtrCompat(IntPtr hWnd, int nIndex) =>
            IntPtr.Size == 8 ? GetWindowLongPtr64(hWnd, nIndex) : new IntPtr(GetWindowLong32(hWnd, nIndex));

        private static IntPtr SetWindowLongPtrCompat(IntPtr hWnd, int nIndex, IntPtr dwNewLong) =>
            IntPtr.Size == 8 ? SetWindowLongPtr64(hWnd, nIndex, dwNewLong) : new IntPtr(SetWindowLong32(hWnd, nIndex, dwNewLong.ToInt32()));

        private IntPtr TransparentChildWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg == WmNcHitTest)
            {
                return HtTransparent;
            }
            if (_win32OrigWndProcs.TryGetValue(hWnd, out IntPtr orig) && orig != IntPtr.Zero)
            {
                return CallWindowProcW(orig, hWnd, msg, wParam, lParam);
            }
            return IntPtr.Zero;
        }

        private void EnsureSingleWin32HwndHitTestTransparent(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;

            if (_transparentWndProcPtr == IntPtr.Zero)
            {
                _transparentWndProc ??= TransparentChildWndProc;
                _transparentWndProcPtr = Marshal.GetFunctionPointerForDelegate(_transparentWndProc);
            }

            IntPtr currentProc = GetWindowLongPtrCompat(hwnd, GwlpWndProc);
            if (currentProc != _transparentWndProcPtr)
            {
                IntPtr prev = SetWindowLongPtrCompat(hwnd, GwlpWndProc, _transparentWndProcPtr);
                if (prev != IntPtr.Zero && prev != _transparentWndProcPtr)
                {
                    _win32OrigWndProcs[hwnd] = prev;
                }
            }

            IntPtr exStyle = GetWindowLongPtrCompat(hwnd, GwlExStyle);
            if ((exStyle.ToInt64() & WsExTransparent) == 0)
            {
                SetWindowLongPtrCompat(hwnd, GwlExStyle, new IntPtr(exStyle.ToInt64() | WsExTransparent));
            }
            // Keep child/holder HWNDs enabled: WS_DISABLED causes Win32 to swallow clicks instead of honoring HTTRANSPARENT.
            EnableWindow(hwnd, true);
        }

        private void EnsureWin32HitTestTransparent(IntPtr childHwnd)
        {
            if (!OperatingSystem.IsWindows() || childHwnd == IntPtr.Zero) return;

            _win32Hwnd = childHwnd;
            // Avalonia's Win32NativeControlHost wraps the child HWND inside an intermediate DumbWindow holder
            // before parenting to TopLevel; walk up and mark both child and holder transparent up to (not including) root.
            IntPtr root = GetAncestor(childHwnd, GaRoot);
            IntPtr cur = childHwnd;
            for (int depth = 0; depth < 6 && cur != IntPtr.Zero && cur != root; depth++)
            {
                EnsureSingleWin32HwndHitTestTransparent(cur);
                IntPtr parent = GetAncestor(cur, GaParent);
                if (parent == cur) break;
                cur = parent;
            }
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            Size arranged = base.ArrangeOverride(finalSize);
            EnsureWin32HitTestTransparent(_win32Hwnd);
            return arranged;
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == RenderFrameProperty ||
                change.Property == FrameVersionProperty ||
                change.Property == RoiFrameProperty)
            {
                EnsureWin32HitTestTransparent(_win32Hwnd);
                PresentCurrentFrameIfReady();
            }
            else if (change.Property == BoundsProperty)
            {
                EnsureWin32HitTestTransparent(_win32Hwnd);
                ResizeSurfaceToBounds();
            }
            else if (change.Property == IsVisibleProperty && IsVisible)
            {
                EnsureWin32HitTestTransparent(_win32Hwnd);
                ResizeSurfaceToBounds();
                PresentCurrentFrameIfReady();
            }
            else if (change.Property == IsEnabledProperty)
            {
                EnsureWin32HitTestTransparent(_win32Hwnd);
            }
        }

        public void SetViewportTransform(double viewX, double viewY, double viewW, double viewH, double vpW, double vpH)
        {
            double dpi = GetDpiScale();
            _viewX = viewX * dpi;
            _viewY = viewY * dpi;
            _viewW = Math.Max(1.0, viewW * dpi);
            _viewH = Math.Max(1.0, viewH * dpi);
            _hasViewRect = true;

            double swapW = Math.Max(1.0, vpW * dpi);
            double swapH = Math.Max(1.0, vpH * dpi);
            _session.SetViewportRect(_viewX, _viewY, _viewW, _viewH, swapW, swapH, presentIfReady: IsVisible && _session.IsCreated);
        }

        internal bool TryRenderLiveFrame(GpuRenderFrame fullFrame, GpuRenderFrame? roiFrame)
        {
            if (!_session.IsCreated) return false;
            EnsureDefaultViewRect();
            return _session.RenderFrame(fullFrame, roiFrame, present: IsVisible);
        }

        private void PresentCurrentFrameIfReady()
        {
            if (!IsVisible || !_session.IsCreated) return;
            EnsureWin32HitTestTransparent(_win32Hwnd);
            if (RenderFrame is not GpuRenderFrame fullFrame) return;
            EnsureDefaultViewRect();
            _session.RenderFrame(fullFrame, RoiFrame as GpuRenderFrame, present: true);
        }

        private void EnsureDefaultViewRect()
        {
            if (_hasViewRect) return;
            double dpi = GetDpiScale();
            _viewX = 0;
            _viewY = 0;
            _viewW = Math.Max(1.0, Bounds.Width * dpi);
            _viewH = Math.Max(1.0, Bounds.Height * dpi);
            _hasViewRect = _viewW > 1 && _viewH > 1;
        }

        private double GetDpiScale()
        {
            double s = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
            return double.IsFinite(s) && s > 0.1 ? s : 1.0;
        }

        private void ResizeSurfaceToBounds()
        {
            if (!_session.IsCreated) return;
            double dpi = GetDpiScale();
            uint pw = (uint)Math.Max(1, Math.Ceiling(Bounds.Width * dpi));
            uint ph = (uint)Math.Max(1, Math.Ceiling(Bounds.Height * dpi));
            _session.Resize(pw, ph);
        }

        private void ReportAvailability(bool available)
        {
            if (_lastAvailability == available) return;
            _lastAvailability = available;
            NativeGpuAvailabilityChanged?.Invoke(available);
        }

        protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
        {
            if (OperatingSystem.IsAndroid() && NativeGpuPlatformBridge.AndroidSurfaceFactory != null)
            {
                return NativeGpuPlatformBridge.AndroidSurfaceFactory.CreateAndroidSurface(
                    parent,
                    onSurfaceReady: (aNativeWindow, w, h) =>
                    {
                        _androidWindowHandle = aNativeWindow;
                        _surfaceKind = RenderGpuNative.HandleAndroidNativeWindow;
                        _windowPtr = (UIntPtr)(ulong)aNativeWindow.ToInt64();
                        _displayPtr = UIntPtr.Zero;
                        bool ok = _session.Create(_surfaceKind, _windowPtr, _displayPtr, (uint)Math.Max(1, w), (uint)Math.Max(1, h));
                        ReportAvailability(ok);
                        if (ok) PresentCurrentFrameIfReady();
                    },
                    onSurfaceResized: (w, h) =>
                    {
                        _session.Resize((uint)Math.Max(1, w), (uint)Math.Max(1, h));
                        PresentCurrentFrameIfReady();
                    },
                    onSurfaceDestroyed: () =>
                    {
                        _session.Dispose();
                        _androidWindowHandle = IntPtr.Zero;
                    });
            }

            IPlatformHandle handle = base.CreateNativeControlCore(parent);
            if (handle.Handle == IntPtr.Zero)
            {
                ReportAvailability(false);
                return handle;
            }

            uint kind = 0;
            if (OperatingSystem.IsWindows())
            {
                kind = RenderGpuNative.HandleHwnd;
                // Subclass child swapchain HWND with WM_NCHITTEST -> HTTRANSPARENT and WS_EX_TRANSPARENT
                // so Avalonia's post-attach IsEnabled sync cannot steal pointer/drag/hover events from ViewportHost.
                EnsureWin32HitTestTransparent(handle.Handle);
            }
            else if (OperatingSystem.IsMacOS() || OperatingSystem.IsMacCatalyst())
            {
                kind = RenderGpuNative.HandleNsView;
            }
            else if (OperatingSystem.IsIOS())
            {
                kind = RenderGpuNative.HandleUiView;
            }
            else if (OperatingSystem.IsLinux())
            {
                kind = RenderGpuNative.HandleXlib;
            }

            double dpi = GetDpiScale();
            uint pw = (uint)Math.Max(1, Math.Ceiling(Math.Max(100.0, Bounds.Width) * dpi));
            uint ph = (uint)Math.Max(1, Math.Ceiling(Math.Max(100.0, Bounds.Height) * dpi));

            _surfaceKind = kind;
            _windowPtr = (UIntPtr)(ulong)handle.Handle.ToInt64();
            _displayPtr = UIntPtr.Zero;

            bool created = kind != 0 && _session.Create(_surfaceKind, _windowPtr, _displayPtr, pw, ph);
            ReportAvailability(created);
            if (created) PresentCurrentFrameIfReady();
            return handle;
        }

        protected override void DestroyNativeControlCore(IPlatformHandle control)
        {
            if (OperatingSystem.IsWindows() && _win32OrigWndProcs.Count > 0)
            {
                foreach (var kv in _win32OrigWndProcs)
                {
                    if (kv.Key != IntPtr.Zero && kv.Value != IntPtr.Zero)
                    {
                        SetWindowLongPtrCompat(kv.Key, GwlpWndProc, kv.Value);
                    }
                }
                _win32OrigWndProcs.Clear();
                _win32Hwnd = IntPtr.Zero;
            }
            _session.Dispose();
            if (OperatingSystem.IsAndroid() && NativeGpuPlatformBridge.AndroidSurfaceFactory != null)
            {
                NativeGpuPlatformBridge.AndroidSurfaceFactory.DestroyAndroidSurface(control);
            }
            base.DestroyNativeControlCore(control);
        }
    }
}

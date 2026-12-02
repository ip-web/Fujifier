/*
 * This file is part of Fujify.
 *
 * Copyright (C) 2024 Isidore Paulin contact@ipweb.dev
 *
 * This program is free software: you can redistribute it and/or modify
 * it under the terms of the GNU General Public License as published by
 * the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version.
 */

using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Media;
using Avalonia.Rendering.Composition;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;
using Fujify.Services.Camera;
using SkiaSharp;

namespace Fujify.Controls
{
    public interface ICameraViewfinderSkiaHost : ICameraViewfinderHost
    {
        void AttachInvalidateAction(Action? invalidateVisual);
        void ClearPendingInvalidate() { }
        bool HasPendingRenderWork => false;
        bool RenderSkiaFrame(SKCanvas canvas, GRContext? grContext, SKRect destBounds);
    }

    public interface ICameraViewfinderPlatformFactory
    {
        ICameraViewfinderHost? CreateViewfinderHost();
        void DestroyViewfinderHost(ICameraViewfinderHost host);
    }

    public static class CameraViewfinderPlatformBridge
    {
        public static ICameraViewfinderPlatformFactory? Factory { get; set; }
        public static bool IsGpuViewfinderSupported => OperatingSystem.IsAndroid() && Factory != null;
    }

    /// <summary>
    /// Composited Skia-lease GLES viewfinder control for zero-copy live 3D LUT camera preview on Android.
    /// Drives full-bounds Compositor updates via CompositionCustomVisualHandler so every camera frame
    /// repaints cleanly underneath HUD controls, grids, level, and shutters without partial dirty-rect stalls.
    /// </summary>
    public sealed class CameraGpuViewfinderHost : Control
    {
        public static readonly StyledProperty<ICameraViewfinderHost?> HostProperty =
            AvaloniaProperty.Register<CameraGpuViewfinderHost, ICameraViewfinderHost?>(
                nameof(Host),
                defaultBindingMode: BindingMode.TwoWay);

        public static readonly StyledProperty<long> FrameTickProperty =
            AvaloniaProperty.Register<CameraGpuViewfinderHost, long>(nameof(FrameTick));

        private CompositionCustomVisual? _customVisual;

        static CameraGpuViewfinderHost()
        {
            AffectsRender<CameraGpuViewfinderHost>(HostProperty, FrameTickProperty);
        }

        public long FrameTick
        {
            get => GetValue(FrameTickProperty);
            set => SetValue(FrameTickProperty, value);
        }

        public ICameraViewfinderHost? Host
        {
            get => GetValue(HostProperty);
            set => SetValue(HostProperty, value);
        }

        public event Action<ICameraViewfinderHost?>? HostChanged;

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            if (OperatingSystem.IsAndroid() && CameraViewfinderPlatformBridge.Factory != null && Host == null)
            {
                try
                {
                    var host = CameraViewfinderPlatformBridge.Factory.CreateViewfinderHost();
                    Host = host;
                    HostChanged?.Invoke(host);
                }
                catch
                {
                    // Fall back cleanly if GPU host creation fails
                }
            }

            EnsureCompositionVisual();
            WireInvalidateCallback();
            SyncCompositionState();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            var oldHost = Host;
            if (oldHost is ICameraViewfinderSkiaHost skiaHost)
            {
                skiaHost.AttachInvalidateAction(null);
            }

            if (_customVisual != null)
            {
                _customVisual.SendHandlerMessage(new SetHostMessage(null, false));
                ElementComposition.SetElementChildVisual(this, null);
                _customVisual = null;
            }

            Host = null;
            HostChanged?.Invoke(null);
            if (oldHost != null && OperatingSystem.IsAndroid() && CameraViewfinderPlatformBridge.Factory != null)
            {
                try
                {
                    CameraViewfinderPlatformBridge.Factory.DestroyViewfinderHost(oldHost);
                }
                catch { }
            }
            base.OnDetachedFromVisualTree(e);
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == IsVisibleProperty || change.Property == HostProperty)
            {
                if (change.Property == HostProperty)
                {
                    WireInvalidateCallback();
                }
                SyncCompositionState();
            }
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            var arranged = base.ArrangeOverride(finalSize);
            if (_customVisual != null && arranged.Width > 0 && arranged.Height > 0)
            {
                _customVisual.Size = new Vector(arranged.Width, arranged.Height);
                _customVisual.SendHandlerMessage(WakeFrameMessage.Instance);
            }
            else if (arranged.Width > 0 && arranged.Height > 0 && Host != null)
            {
                FrameTick = unchecked(FrameTick + 1);
                InvalidateVisual();
            }
            return arranged;
        }

        private void EnsureCompositionVisual()
        {
            if (_customVisual != null) return;
            var elementVisual = ElementComposition.GetElementVisual(this);
            if (elementVisual == null) return;

            var custom = elementVisual.Compositor.CreateCustomVisual(new ViewfinderCompositionHandler());
            if (Bounds.Width > 0 && Bounds.Height > 0)
            {
                custom.Size = new Vector(Bounds.Width, Bounds.Height);
            }
            ElementComposition.SetElementChildVisual(this, custom);
            _customVisual = custom;
        }

        private void WireInvalidateCallback()
        {
            if (Host is not ICameraViewfinderSkiaHost skiaHost) return;
            skiaHost.AttachInvalidateAction(() =>
            {
                void DispatchWake()
                {
                    skiaHost.ClearPendingInvalidate();
                    var custom = _customVisual;
                    if (custom != null)
                    {
                        custom.SendHandlerMessage(WakeFrameMessage.Instance);
                    }
                    else if (IsVisible)
                    {
                        FrameTick = unchecked(FrameTick + 1);
                        InvalidateVisual();
                    }
                }

                if (Dispatcher.UIThread.CheckAccess())
                {
                    DispatchWake();
                }
                else
                {
                    Dispatcher.UIThread.Post(DispatchWake, DispatcherPriority.Normal);
                }
            });
        }

        private void SyncCompositionState()
        {
            if (_customVisual == null) return;
            if (Bounds.Width > 0 && Bounds.Height > 0)
            {
                _customVisual.Size = new Vector(Bounds.Width, Bounds.Height);
            }
            _customVisual.SendHandlerMessage(new SetHostMessage(Host as ICameraViewfinderSkiaHost, IsVisible));
        }

        public override void Render(DrawingContext context)
        {
            // Fallback path only when CompositionCustomVisual is unavailable (e.g. non-composited tests)
            if (_customVisual != null) return;
            var bounds = new Rect(0, 0, Bounds.Width, Bounds.Height);
            if (bounds.Width <= 0 || bounds.Height <= 0) return;

            if (Host is ICameraViewfinderSkiaHost skiaHost)
            {
                context.Custom(new ViewfinderDrawOp(bounds, skiaHost));
            }
        }

        private sealed class WakeFrameMessage
        {
            public static readonly WakeFrameMessage Instance = new();
        }

        private sealed class SetHostMessage
        {
            public SetHostMessage(ICameraViewfinderSkiaHost? host, bool active)
            {
                Host = host;
                Active = active;
            }
            public ICameraViewfinderSkiaHost? Host { get; }
            public bool Active { get; }
        }

        private sealed class ViewfinderCompositionHandler : CompositionCustomVisualHandler
        {
            private ICameraViewfinderSkiaHost? _skiaHost;
            private bool _active;
            private bool _forceDraw;
            private double _lastRenderW;
            private double _lastRenderH;

            public override Rect GetRenderBounds() =>
                new Rect(0, 0, Math.Max(0, EffectiveSize.X), Math.Max(0, EffectiveSize.Y));

            public override void OnMessage(object message)
            {
                if (message is SetHostMessage setHost)
                {
                    _skiaHost = setHost.Host;
                    _active = setHost.Active;
                    _forceDraw = _active && _skiaHost != null;
                    if (_active && _skiaHost != null)
                    {
                        Invalidate();
                        RegisterForNextAnimationFrameUpdate();
                    }
                }
                else if (ReferenceEquals(message, WakeFrameMessage.Instance))
                {
                    _forceDraw = true;
                    if (_active && _skiaHost != null)
                    {
                        Invalidate();
                    }
                }
            }

            public override void OnAnimationFrameUpdate()
            {
                if (!_active || _skiaHost == null) return;

                RegisterForNextAnimationFrameUpdate();
                bool sizeChanged = EffectiveSize.X > 0 && EffectiveSize.Y > 0 &&
                    (Math.Abs(EffectiveSize.X - _lastRenderW) > 0.5 || Math.Abs(EffectiveSize.Y - _lastRenderH) > 0.5);
                if (_forceDraw || sizeChanged || _skiaHost.HasPendingRenderWork)
                {
                    _forceDraw = false;
                    Invalidate();
                }
            }

            public override void OnRender(ImmediateDrawingContext drawingContext)
            {
                if (!_active || _skiaHost == null) return;
                double w = EffectiveSize.X;
                double h = EffectiveSize.Y;
                if (w <= 0 || h <= 0) return;
                _lastRenderW = w;
                _lastRenderH = h;

                var leaseFeature = drawingContext.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) as ISkiaSharpApiLeaseFeature;
                if (leaseFeature == null) return;

                using var lease = leaseFeature.Lease();
                var dstRect = SKRect.Create(0f, 0f, (float)w, (float)h);
                _skiaHost.RenderSkiaFrame(lease.SkCanvas, lease.GrContext, dstRect);
            }
        }

        private sealed class ViewfinderDrawOp : ICustomDrawOperation
        {
            private readonly Rect _bounds;
            private readonly ICameraViewfinderSkiaHost _skiaHost;

            public ViewfinderDrawOp(Rect bounds, ICameraViewfinderSkiaHost skiaHost)
            {
                _bounds = bounds;
                _skiaHost = skiaHost;
            }

            public Rect Bounds => _bounds;
            public void Dispose() { }
            public bool HitTest(Point p) => false;
            public bool Equals(ICustomDrawOperation? other) => false;

            public void Render(ImmediateDrawingContext context)
            {
                var leaseFeature = context.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) as ISkiaSharpApiLeaseFeature;
                if (leaseFeature == null) return;

                using var lease = leaseFeature.Lease();
                var dstRect = SKRect.Create(0f, 0f, (float)_bounds.Width, (float)_bounds.Height);
                _skiaHost.RenderSkiaFrame(lease.SkCanvas, lease.GrContext, dstRect);
            }
        }
    }
}

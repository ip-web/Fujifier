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
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Fujify.Services.PhotoEditor;
using SkiaSharp;

namespace Fujify.Controls
{
    /// <summary>
    /// GPU-accelerated Avalonia control that draws live RAW slider adjustments directly onto the
    /// swapchain framebuffer via Avalonia's ISkiaSharpApiLeaseFeature and SKRuntimeEffect (SKSL).
    /// Supports drawing a cropped zoomed-to-viewport ROI overlay at 1:1 sharpness on top of the
    /// cached background display frame with zero overdraw via SKClipOperation.Difference.
    /// </summary>
    public sealed class GpuPreviewCanvas : Control
    {
        public static readonly StyledProperty<object?> RenderFrameProperty =
            AvaloniaProperty.Register<GpuPreviewCanvas, object?>(nameof(RenderFrame));

        public static readonly StyledProperty<long> FrameVersionProperty =
            AvaloniaProperty.Register<GpuPreviewCanvas, long>(nameof(FrameVersion));

        public static readonly StyledProperty<bool> IsOverlayActiveProperty =
            AvaloniaProperty.Register<GpuPreviewCanvas, bool>(nameof(IsOverlayActive));

        public static readonly StyledProperty<object?> RoiFrameProperty =
            AvaloniaProperty.Register<GpuPreviewCanvas, object?>(nameof(RoiFrame));

        public static readonly StyledProperty<Rect> RoiBoundsProperty =
            AvaloniaProperty.Register<GpuPreviewCanvas, Rect>(nameof(RoiBounds));

        private GpuPhotoRenderPipeline? _pipeline;
        private bool? _lastReportedHardwareGpu;

        static GpuPreviewCanvas()
        {
            AffectsRender<GpuPreviewCanvas>(RenderFrameProperty, FrameVersionProperty, IsOverlayActiveProperty, RoiFrameProperty, RoiBoundsProperty);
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

        public bool IsOverlayActive
        {
            get => GetValue(IsOverlayActiveProperty);
            set => SetValue(IsOverlayActiveProperty, value);
        }

        public object? RoiFrame
        {
            get => GetValue(RoiFrameProperty);
            set => SetValue(RoiFrameProperty, value);
        }

        public Rect RoiBounds
        {
            get => GetValue(RoiBoundsProperty);
            set => SetValue(RoiBoundsProperty, value);
        }

        public event Action<bool>? HardwareGpuAvailabilityChanged;

        internal void AttachPipeline(GpuPhotoRenderPipeline pipeline)
        {
            _pipeline = pipeline;
        }

        private void ReportHardwareGpu(bool hasHw)
        {
            if (_lastReportedHardwareGpu == hasHw) return;
            _lastReportedHardwareGpu = hasHw;
            HardwareGpuAvailabilityChanged?.Invoke(hasHw);
        }

        public override void Render(DrawingContext context)
        {
            var bounds = new Rect(0, 0, Bounds.Width, Bounds.Height);
            if (bounds.Width <= 0 || bounds.Height <= 0) return;

            bool shouldDraw = IsOverlayActive && _pipeline != null && (RenderFrame is GpuRenderFrame || RoiFrame is GpuRenderFrame);
            if (!shouldDraw && _lastReportedHardwareGpu.HasValue)
            {
                return;
            }

            GpuRenderFrame? frame = shouldDraw ? RenderFrame as GpuRenderFrame : null;
            GpuRenderFrame? roiFrame = shouldDraw ? RoiFrame as GpuRenderFrame : null;
            context.Custom(new GpuDrawOp(bounds, _pipeline, frame, roiFrame, RoiBounds, ReportHardwareGpu));
        }

        private sealed class GpuDrawOp : ICustomDrawOperation
        {
            private readonly Rect _bounds;
            private readonly GpuPhotoRenderPipeline? _pipeline;
            private readonly GpuRenderFrame? _frame;
            private readonly GpuRenderFrame? _roiFrame;
            private readonly Rect _roiBounds;
            private readonly Action<bool> _onHardwareGpuDetected;

            public GpuDrawOp(
                Rect bounds,
                GpuPhotoRenderPipeline? pipeline,
                GpuRenderFrame? frame,
                GpuRenderFrame? roiFrame,
                Rect roiBounds,
                Action<bool> onHardwareGpuDetected)
            {
                _bounds = bounds;
                _pipeline = pipeline;
                _frame = frame;
                _roiFrame = roiFrame;
                _roiBounds = roiBounds;
                _onHardwareGpuDetected = onHardwareGpuDetected;
            }

            public Rect Bounds => _bounds;
            public void Dispose() { }
            public bool HitTest(Point p) => false;
            public bool Equals(ICustomDrawOperation? other) => false;

            public void Render(ImmediateDrawingContext context)
            {
                var leaseFeature = context.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) as ISkiaSharpApiLeaseFeature;
                if (leaseFeature == null)
                {
                    _onHardwareGpuDetected(false);
                    return;
                }

                using var lease = leaseFeature.Lease();
                bool hasHw = lease.GrContext != null && (_pipeline == null || _pipeline.SupportsHardwareContext(lease.GrContext));
                if (!hasHw)
                {
                    _onHardwareGpuDetected(false);
                    return;
                }

                if (_pipeline != null)
                {
                    var dstRect = new SKRect(0, 0, (float)_bounds.Width, (float)_bounds.Height);
                    bool hasRoi = _roiFrame != null && _roiBounds.Width > 1 && _roiBounds.Height > 1;
                    if (hasRoi)
                    {
                        var roiRect = SKRect.Create((float)_roiBounds.X, (float)_roiBounds.Y, (float)_roiBounds.Width, (float)_roiBounds.Height);
                        if (_frame != null)
                        {
                            lease.SkCanvas.Save();
                            lease.SkCanvas.ClipRect(roiRect, SKClipOperation.Difference);
                            if (!_pipeline.DrawFrame(lease.SkCanvas, lease.GrContext, dstRect, _frame, isRoiSlot: false))
                            {
                                lease.SkCanvas.Restore();
                                _onHardwareGpuDetected(false);
                                return;
                            }
                            lease.SkCanvas.Restore();
                        }
                        if (!_pipeline.DrawFrame(lease.SkCanvas, lease.GrContext, roiRect, _roiFrame!, isRoiSlot: true))
                        {
                            _onHardwareGpuDetected(false);
                            return;
                        }
                    }
                    else if (_frame != null)
                    {
                        if (!_pipeline.DrawFrame(lease.SkCanvas, lease.GrContext, dstRect, _frame, isRoiSlot: false))
                        {
                            _onHardwareGpuDetected(false);
                            return;
                        }
                    }
                }
                _onHardwareGpuDetected(true);
            }
        }
    }
}

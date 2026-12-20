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

namespace Fujify.Services.PhotoEditor
{
    internal enum ViewportViewKind
    {
        Fit,
        Roi
    }

    /// <summary>The image-space to screen-space transform of the stage
    /// canvas. Values are DIPs; <see cref="DpiScale"/> converts to physical
    /// device pixels.</summary>
    internal readonly record struct ViewportStageView(
        double Scale,
        double PanX,
        double PanY,
        double ViewportW,
        double ViewportH,
        double DpiScale);

    /// <summary>Everything a rendered viewport frame was drawn for. A frame
    /// carries its tag through the host and the UI apply so an older frame
    /// can never be mistaken for the current view. <see cref="RequestSeq"/>
    /// is monotonic per editor/epoch; <see cref="EditSeq"/> is the content
    /// generation (only an edit or a non-view render changes it).</summary>
    internal readonly record struct ViewportViewTag(
        ViewportViewKind Kind,
        int RoiX,
        int RoiY,
        int RoiW,
        int RoiH,
        int TargetW,
        int TargetH,
        double Zoom,
        double CenterX,
        double CenterY,
        int ViewportPhysW,
        int ViewportPhysH,
        long EditSeq,
        long RequestSeq,
        long Epoch)
    {
        public static ViewportViewTag Fit(
            int targetW, int targetH, int viewportPhysW, int viewportPhysH,
            double zoom, double centerX, double centerY,
            long editSeq, long requestSeq, long epoch) =>
            new(ViewportViewKind.Fit, 0, 0, targetW, targetH, targetW, targetH,
                zoom, centerX, centerY, viewportPhysW, viewportPhysH,
                editSeq, requestSeq, epoch);

        public static ViewportViewTag Roi(
            int roiX, int roiY, int roiW, int roiH, int targetW, int targetH,
            int viewportPhysW, int viewportPhysH,
            double zoom, double centerX, double centerY,
            long editSeq, long requestSeq, long epoch) =>
            new(ViewportViewKind.Roi, roiX, roiY, roiW, roiH, targetW, targetH,
                zoom, centerX, centerY, viewportPhysW, viewportPhysH,
                editSeq, requestSeq, epoch);

        public bool SameFrameView(in ViewportViewTag other) =>
            Kind == other.Kind &&
            RoiX == other.RoiX && RoiY == other.RoiY &&
            RoiW == other.RoiW && RoiH == other.RoiH &&
            TargetW == other.TargetW && TargetH == other.TargetH &&
            Math.Abs(Zoom - other.Zoom) < 1e-6 &&
            ViewportPhysW == other.ViewportPhysW &&
            ViewportPhysH == other.ViewportPhysH;
    }

    /// <summary>Change between two stage views. The offsets are DIPs; the
    /// device values apply the viewport's DPI scale and the renderer's
    /// round-half-away-from-zero device-pixel rule.</summary>
    internal readonly record struct ViewportViewDelta(
        double ScaleRatio,
        double OffsetX,
        double OffsetY,
        int DeviceX,
        int DeviceY);

    /// <summary>How a frame rendered for one view sits under a newer view.
    /// ROI frames stay anchored at the source rectangle they were drawn for
    /// (image-space anchoring), so the stage matrix already applies the exact
    /// view difference; the placement records the residual source/device
    /// shift for diagnostics and tests.</summary>
    internal readonly record struct ViewportFramePlacement(
        int Left,
        int Top,
        int Width,
        int Height,
        double ShiftSourceX,
        double ShiftSourceY,
        int ShiftDeviceX,
        int ShiftDeviceY);

    /// <summary>One focal pinch update. <see cref="StartZoom"/>,
    /// <see cref="StartPanX"/> and <see cref="StartPanY"/> are latched from the
    /// applied stage transform when the gesture begins (never from the view
    /// model's fit flag), <see cref="CumulativeScale"/> is Avalonia's cumulative
    /// pinch scale and <see cref="OriginX"/>/<see cref="OriginY"/> are the
    /// focal point in viewport DIPs.</summary>
    internal readonly record struct FocalPinchInput(
        double StartZoom,
        double StartPanX,
        double StartPanY,
        double CumulativeScale,
        double OriginX,
        double OriginY,
        double ViewportWidthDip,
        double ViewportHeightDip,
        int ReferenceWidth,
        int ReferenceHeight,
        double DpiScale);

    /// <summary>The clamped, device-snapped view a focal pinch asks for.
    /// <see cref="Zoom"/> is user-facing (100 % = one image pixel per device
    /// pixel), <see cref="DipScale"/> is the stage matrix scale.</summary>
    internal readonly record struct FocalPinchResult(
        double Zoom,
        double DipScale,
        double PanX,
        double PanY,
        bool AtMinZoom,
        bool AtMaxZoom);

    /// <summary>Pure viewport view/transform arithmetic shared by the view,
    /// the view model and the headless tests.</summary>
    internal static class ViewportFrameMath
    {
        /// <summary>Nominal user zoom range. A pinch that starts outside it
        /// keeps its own bound so its first event is still identity.</summary>
        public const double MinUserZoom = 0.05;
        public const double MaxUserZoom = 6.0;

        /// <summary>Viewport DPI scale, or 1.0 when the value is unusable
        /// (non-finite or at most 0.1).</summary>
        public static double NormalizeDpiScale(double dpiScale) =>
            double.IsFinite(dpiScale) && dpiScale > 0.1 ? dpiScale : 1.0;

        /// <summary>B1-003: 100 % zoom means one image pixel per device pixel,
        /// so the DIP transform scale is the user-facing zoom divided by the
        /// render scaling.</summary>
        public static double ComputeDipScale(double zoomLevel, double dpiScale) =>
            zoomLevel / NormalizeDpiScale(dpiScale);

        /// <summary>Inverse of <see cref="ComputeDipScale"/>: DIP scale to
        /// user-facing zoom.</summary>
        public static double ComputeZoomLevel(double dipScale, double dpiScale) =>
            dipScale * NormalizeDpiScale(dpiScale);

        /// <summary>Rounds a DIP offset to the nearest whole device pixel using
        /// the same away-from-zero rule as the viewport ROI rounding.</summary>
        public static double SnapToDevicePixels(double dip, double dpiScale)
        {
            if (!double.IsFinite(dip) || !double.IsFinite(dpiScale) || dpiScale <= 0.01) return dip;
            return Math.Round(dip * dpiScale, MidpointRounding.AwayFromZero) / dpiScale;
        }

        public static double SnapPan(double pan, double dpiScale) =>
            SnapToDevicePixels(pan, dpiScale);

        public static int DevicePixels(double dip, double dpiScale)
        {
            if (!double.IsFinite(dip) || !double.IsFinite(dpiScale) || dpiScale <= 0.01) return 0;
            return (int)Math.Round(dip * dpiScale, MidpointRounding.AwayFromZero);
        }

        /// <summary>Viewport ROI in source pixels: floor the origin and ceil
        /// the far edge so every partially covered source pixel is rendered.
        /// Kept identical to PhotoEditorView.ComputeViewportRoi.</summary>
        public static (int X, int Y, int Width, int Height) ComputeViewportRoi(
            double vpW, double vpH, int refW, int refH,
            double panX, double panY, double scale)
        {
            if (refW <= 0 || refH <= 0 || scale <= 0) return (0, 0, 0, 0);

            int x0 = Math.Clamp((int)Math.Floor((0.0 - panX) / scale), 0, Math.Max(0, refW - 1));
            int y0 = Math.Clamp((int)Math.Floor((0.0 - panY) / scale), 0, Math.Max(0, refH - 1));
            int x1 = Math.Clamp((int)Math.Ceiling((vpW - panX) / scale), x0 + 1, refW);
            int y1 = Math.Clamp((int)Math.Ceiling((vpH - panY) / scale), y0 + 1, refH);
            return (x0, y0, x1 - x0, y1 - y0);
        }

        /// <summary>Keeps the image at least as large as the viewport when it
        /// is bigger than the viewport, otherwise centres it. Identical to
        /// PhotoEditorView.ClampPanOffset.</summary>
        public static void ClampPanOffset(
            double vpW, double vpH, int refW, int refH, double scale,
            ref double panX, ref double panY)
        {
            double scaledW = refW * scale;
            double scaledH = refH * scale;

            if (scaledW <= vpW) panX = (vpW - scaledW) * 0.5;
            else panX = Math.Clamp(panX, vpW - scaledW, 0.0);

            if (scaledH <= vpH) panY = (vpH - scaledH) * 0.5;
            else panY = Math.Clamp(panY, vpH - scaledH, 0.0);
        }

        /// <summary>
        /// Focal pinch: keeps the image point under the focal origin fixed
        /// while scaling, clamps the user zoom to
        /// <see cref="MinUserZoom"/>..<see cref="MaxUserZoom"/> (one-way when
        /// the gesture starts outside that range), clamps the origin to the
        /// viewport, snaps the pan to whole device pixels and clamps the pan to
        /// the image edges.
        /// </summary>
        public static bool TryComputeFocalPinch(
            in FocalPinchInput input, out FocalPinchResult result)
        {
            result = default;
            if (!double.IsFinite(input.StartZoom) || input.StartZoom <= 0) return false;
            if (!double.IsFinite(input.CumulativeScale) || input.CumulativeScale <= 0) return false;
            if (!double.IsFinite(input.StartPanX) || !double.IsFinite(input.StartPanY)) return false;
            if (!double.IsFinite(input.OriginX) || !double.IsFinite(input.OriginY)) return false;
            if (!double.IsFinite(input.ViewportWidthDip) || input.ViewportWidthDip <= 0 ||
                !double.IsFinite(input.ViewportHeightDip) || input.ViewportHeightDip <= 0)
            {
                return false;
            }
            if (input.ReferenceWidth <= 0 || input.ReferenceHeight <= 0) return false;

            double dpi = NormalizeDpiScale(input.DpiScale);
            double startDip = ComputeDipScale(input.StartZoom, dpi);

            // One-way clamp: the nominal range applies, but a gesture that
            // starts outside it keeps its own bound, so cumulative 1 is the
            // identity instead of a jump (a large fit zoom at high DPI).
            double minZoom = Math.Min(MinUserZoom, input.StartZoom);
            double maxZoom = Math.Max(MaxUserZoom, input.StartZoom);
            double zoom = Math.Clamp(input.StartZoom * input.CumulativeScale, minZoom, maxZoom);
            double dipScale = ComputeDipScale(zoom, dpi);

            double originX = Math.Clamp(input.OriginX, 0.0, input.ViewportWidthDip);
            double originY = Math.Clamp(input.OriginY, 0.0, input.ViewportHeightDip);
            double ratio = dipScale / startDip;
            // A no-scale-change event keeps the exact start pan: the focal
            // formula would introduce rounding even at ratio 1.
            double panX = ratio == 1.0 ? input.StartPanX : originX - (originX - input.StartPanX) * ratio;
            double panY = ratio == 1.0 ? input.StartPanY : originY - (originY - input.StartPanY) * ratio;

            ClampPanOffset(
                input.ViewportWidthDip, input.ViewportHeightDip,
                input.ReferenceWidth, input.ReferenceHeight, dipScale,
                ref panX, ref panY);
            // An event that does not change the scale (the first event of a
            // gesture, or one pinned by the clamp) must not move the view at
            // all, not even by the sub-device-pixel snap.
            if (ratio != 1.0)
            {
                panX = SnapPan(panX, dpi);
                panY = SnapPan(panY, dpi);
                ClampPanOffset(
                    input.ViewportWidthDip, input.ViewportHeightDip,
                    input.ReferenceWidth, input.ReferenceHeight, dipScale,
                    ref panX, ref panY);
            }

            result = new FocalPinchResult(
                zoom, dipScale, panX, panY,
                AtMinZoom: zoom <= minZoom + 1e-9,
                AtMaxZoom: zoom >= maxZoom - 1e-9);
            return true;
        }

        public static ViewportViewDelta Between(
            in ViewportStageView from, in ViewportStageView to)
        {
            double ratio = from.Scale > 0 ? to.Scale / from.Scale : 1.0;
            double dx = to.PanX - from.PanX;
            double dy = to.PanY - from.PanY;
            double dpi = to.DpiScale > 0.01 ? to.DpiScale : 1.0;
            return new ViewportViewDelta(
                ratio, dx, dy, DevicePixels(dx, dpi), DevicePixels(dy, dpi));
        }

        public static ViewportStageView Apply(
            in ViewportStageView view, in ViewportViewDelta delta) =>
            view with
            {
                Scale = view.Scale * delta.ScaleRatio,
                PanX = view.PanX + delta.OffsetX,
                PanY = view.PanY + delta.OffsetY
            };

        /// <summary>Device-space offset for a source-pixel delta at a given
        /// user zoom (1.0 = one source pixel per device pixel). This mirrors
        /// the renderer's target placement: whole device pixels, half away
        /// from zero. Fractional zoom is rounded once, never accumulated.</summary>
        public static int RoundSourceDeltaToDevice(double sourceDelta, double zoom)
        {
            if (!double.IsFinite(sourceDelta) || !double.IsFinite(zoom)) return 0;
            return (int)Math.Round(sourceDelta * zoom, MidpointRounding.AwayFromZero);
        }

        /// <summary>Places the latest frame for <paramref name="frame"/> under
        /// a newer <paramref name="target"/> view. The ROI stays at the source
        /// rectangle it was rendered for; the stage matrix supplies the exact
        /// view difference. A fit frame covers the whole image and is never
        /// treated as a ROI placement.</summary>
        public static ViewportFramePlacement PlaceFrame(
            in ViewportViewTag frame, in ViewportViewTag target, double zoom)
        {
            if (frame.Kind == ViewportViewKind.Fit)
            {
                return new ViewportFramePlacement(
                    0, 0, frame.TargetW, frame.TargetH, 0, 0, 0, 0);
            }
            double sx = frame.RoiX - target.RoiX;
            double sy = frame.RoiY - target.RoiY;
            return new ViewportFramePlacement(
                frame.RoiX, frame.RoiY, frame.RoiW, frame.RoiH,
                sx, sy,
                RoundSourceDeltaToDevice(sx, zoom),
                RoundSourceDeltaToDevice(sy, zoom));
        }

        /// <summary>True when a frame was rendered for exactly this view; the
        /// sequence, epoch and content generation must also agree for an idle
        /// exact frame.</summary>
        public static bool IsExact(
            in ViewportViewTag frame, in ViewportViewTag target) =>
            frame.Epoch == target.Epoch &&
            frame.EditSeq == target.EditSeq &&
            frame.SameFrameView(target);

        /// <summary>True when the frame's view equals the target view, ignoring
        /// request/edit sequence (used to accept a latest-completed frame for
        /// an unchanged view).</summary>
        public static bool SameView(in ViewportViewTag frame, in ViewportViewTag target) =>
            frame.Kind == target.Kind && frame.SameFrameView(target);
    }
}

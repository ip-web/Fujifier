/*
 * This file is part of Fujifier.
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
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 * GNU General Public License for more details.
 *
 * You should have received a copy of the GNU General Public License
 * along with this program.  If not, see <https://www.gnu.org/licenses/>.
 */

using System;

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// The one conversion between the frames a spot lives in.
    ///
    /// - source: the RAW's own orientation, width W over height H. The
    ///   native retouch runs here before geometry, and native patch
    ///   points are both over the source width.
    /// - plane: the displayed orientation after the edit's quarter turns
    ///   and mirror, before crop. Saved spot points and their source
    ///   offsets are normalized in this frame (x over plane width, y over
    ///   plane height); a spot's size is a fraction of the plane's long
    ///   edge.
    /// - canvas: the plane after the edit's crop, what the user sees and
    ///   what the preview canvas measures. The view's ReferencePixel
    ///   width/height are the full-resolution canvas size, and the ROI the
    ///   engine is asked for is in canvas pixels.
    ///
    /// The geometry below is the vendored one (greycard-edit
    /// `Geometry::to_source`/`to_plane`, `plane_size`, `perspective`), on
    /// normalized coordinates so the mapper needs only the frame aspect.
    /// </summary>
    public static class SpotCoordinateMapper
    {
        private const double Horizon = 1e-4;
        private const float MaxTilt = 40f;
        private const float MaxAngle = 45f;
        private const double BoundsFront = 1.0 / 16.0;
        private const double BoundsReach = 8.0;
        private const double Tolerance = 1e-5;

        /// <summary>The source's shape with the edit's quarter turns
        /// applied, before crop, in pixels.</summary>
        public static (int Width, int Height) PlaneSize(RawEditParameters edit, int sourceWidth, int sourceHeight)
        {
            int steps = Steps(edit);
            return steps % 2 == 1
                ? (Math.Max(1, sourceHeight), Math.Max(1, sourceWidth))
                : (Math.Max(1, sourceWidth), Math.Max(1, sourceHeight));
        }

        /// <summary>A rectangle of the plane in plane pixels: the crop in
        /// force, including the largest upright fit a straighten or a
        /// keystone takes. The engine's frame and the editor's canvas.</summary>
        public readonly record struct FrameRect(double X, double Y, double Width, double Height);

        /// <summary>The frame the engine develops and the editor shows.
        /// Unturned and untilted it is the edit's crop; a straighten or a
        /// keystone shrinks it to the largest upright rectangle that fits,
        /// exactly as the vendored Geometry::effective_crop does.</summary>
        public static FrameRect Frame(RawEditParameters edit, float sourceAspect)
        {
            Orientation geometry = Orientation.Of(edit, sourceAspect);
            double pw = geometry.PlaneWidth;
            double ph = geometry.PlaneHeight;
            double x = 0, y = 0, w = 1, h = 1;
            if (edit.HasCrop)
            {
                x = Math.Clamp(edit.CropLeft, 0f, 1f);
                y = Math.Clamp(edit.CropTop, 0f, 1f);
                w = Math.Clamp(edit.CropWidth, 0.01f, 1f);
                h = Math.Clamp(edit.CropHeight, 0.01f, 1f);
                if (!geometry.Fits(x, y, w, h))
                {
                    (x, y, w, h) = geometry.LargestFit(0.5, 0.5, pw / ph);
                }
            }
            else
            {
                (x, y, w, h) = geometry.LargestFit(0.5, 0.5, pw / ph);
            }
            return new FrameRect(x * pw, y * ph, w * pw, h * ph);
        }

        /// <summary>The full-resolution canvas the editor shows: the frame,
        /// in pixels. This is the one display frame the pointer, the overlay
        /// and the preview share. No crop and no tilt leave it the whole
        /// plane; a quarter turn swaps the sides; a straighten or a keystone
        /// fits a smaller rectangle.</summary>
        public static (int Width, int Height) CanvasSize(RawEditParameters edit, int sourceWidth, int sourceHeight)
        {
            FrameRect frame = FramePixels(edit, sourceWidth, sourceHeight);
            return (Math.Max(1, (int)Math.Round(frame.Width)),
                    Math.Max(1, (int)Math.Round(frame.Height)));
        }

        /// <summary>The frame in source pixels. The normalized frame above
        /// is measured with the source height as the unit (both the plane's
        /// sides follow the source's), so the height scales it.</summary>
        public static FrameRect FramePixels(RawEditParameters edit, int sourceWidth, int sourceHeight)
        {
            float aspect = sourceWidth / (float)Math.Max(1, sourceHeight);
            FrameRect frame = Frame(edit, aspect);
            float scale = Math.Max(1, sourceHeight);
            return new FrameRect(
                frame.X * scale, frame.Y * scale,
                frame.Width * scale, frame.Height * scale);
        }

        /// <summary>Canvas normalized point to plane normalized: undo the
        /// crop and the straighten fit. Mirrors the editor's
        /// DisplayedNormalizedToUncropped.</summary>
        public static (float Ux, float Uy) DisplayedToPlane(
            RawEditParameters edit, float dx, float dy, float sourceAspect)
        {
            Orientation geometry = Orientation.Of(edit, sourceAspect);
            FrameRect frame = Frame(edit, sourceAspect);
            double px = frame.X + dx * frame.Width;
            double py = frame.Y + dy * frame.Height;
            return (
                Math.Clamp((float)(px / geometry.PlaneWidth), 0f, 1f),
                Math.Clamp((float)(py / geometry.PlaneHeight), 0f, 1f));
        }

        /// <summary>Plane normalized point to canvas normalized: apply the
        /// crop and the straighten fit. Mirrors the editor's
        /// UncroppedToDisplayedNormalized.</summary>
        public static (float Dx, float Dy) PlaneToDisplayed(
            RawEditParameters edit, float ux, float uy, float sourceAspect)
        {
            Orientation geometry = Orientation.Of(edit, sourceAspect);
            FrameRect frame = Frame(edit, sourceAspect);
            return (
                (float)((ux * geometry.PlaneWidth - frame.X) / frame.Width),
                (float)((uy * geometry.PlaneHeight - frame.Y) / frame.Height));
        }

        /// <summary>Plane normalized (x over plane width, y over plane
        /// height) to source normalized. `sourceAspect` is the source's
        /// width over height.</summary>
        public static (float X, float Y) PlaneToSource(
            RawEditParameters edit, float ux, float uy, float sourceAspect)
        {
            Orientation geometry = Orientation.Of(edit, sourceAspect);
            double px = ux * geometry.PlaneWidth;
            double py = uy * geometry.PlaneHeight;
            (double sx, double sy) = geometry.ToSourcePixels(px, py);
            return ((float)(sx / geometry.SourceWidth), (float)(sy / geometry.SourceHeight));
        }

        /// <summary>Source normalized to plane normalized, the inverse.</summary>
        public static (float Ux, float Uy) SourceToPlane(
            RawEditParameters edit, float sx, float sy, float sourceAspect)
        {
            Orientation geometry = Orientation.Of(edit, sourceAspect);
            (double px, double py) = geometry.ToPlanePixels(
                sx * geometry.SourceWidth, sy * geometry.SourceHeight);
            return ((float)(px / geometry.PlaneWidth), (float)(py / geometry.PlaneHeight));
        }

        /// <summary>
        /// The local derivative of <see cref="PlaneToSource"/> at a plane
        /// point: row per source axis, column per plane axis. The map is
        /// affine under a quarter turn or a mirror and projective under a
        /// straighten or a keystone, so a shape is carried across by this
        /// Jacobian to the first order.
        /// </summary>
        public static (double Jxx, double Jxy, double Jyx, double Jyy) PlaneToSourceJacobian(
            RawEditParameters edit, float ux, float uy, float sourceAspect)
        {
            Orientation geometry = Orientation.Of(edit, sourceAspect);
            geometry.SourceJacobianPixels(
                ux * geometry.PlaneWidth, uy * geometry.PlaneHeight,
                out double jxx, out double jxy, out double jyx, out double jyy);
            // Chain the pixel derivative through the normalized frames: each
            // column scales by the plane side it differentiates (x column by
            // PlaneWidth, y column by PlaneHeight), each row by the
            // reciprocal of the source side it lands on (x row by
            // SourceWidth, y row by SourceHeight).
            return (
                jxx * geometry.PlaneWidth / geometry.SourceWidth,
                jxy * geometry.PlaneHeight / geometry.SourceWidth,
                jyx * geometry.PlaneWidth / geometry.SourceHeight,
                jyy * geometry.PlaneHeight / geometry.SourceHeight);
        }

        /// <summary>A saved plane point as the native patch point: both
        /// coordinates over the source width, which is what
        /// greycard-edit's retouch reads.</summary>
        public static (float X, float Y) PlaneToNative(
            RawEditParameters edit, float ux, float uy, float sourceAspect)
        {
            (float sx, float sy) = PlaneToSource(edit, ux, uy, sourceAspect);
            float aspect = SafeAspect(sourceAspect);
            return (sx, sy / aspect);
        }

        /// <summary>A saved plane offset as a native source offset, both
        /// over the source width. Mapping the two endpoints (rather than
        /// rotating the vector) keeps the keystone exact.</summary>
        public static (float X, float Y) PlaneOffsetToNative(
            RawEditParameters edit, float ux, float uy, float dx, float dy, float sourceAspect)
        {
            (float ax, float ay) = PlaneToSource(edit, ux, uy, sourceAspect);
            (float bx, float by) = PlaneToSource(edit, ux + dx, uy + dy, sourceAspect);
            float aspect = SafeAspect(sourceAspect);
            return (bx - ax, (by - ay) / aspect);
        }

        /// <summary>The native radius as a fraction of the source width:
        /// the saved size is a fraction of the plane's long edge, and a
        /// quarter turn or mirror leaves the long edge the same.</summary>
        public static float NativeRadius(float sizeLongEdge, float sourceAspect) =>
            sizeLongEdge * MathF.Max(1f, 1f / SafeAspect(sourceAspect));

        /// <summary>The native radius in source (and canvas) pixels.</summary>
        public static double NativeRadiusPixels(float sizeLongEdge, float sourceAspect, int sourceWidth) =>
            NativeRadius(sizeLongEdge, sourceAspect) * sourceWidth;

        /// <summary>A plane point in full-resolution canvas pixels, the
        /// coordinates the view's stage canvas uses.</summary>
        public static (double X, double Y) PlaneToCanvasPixels(
            RawEditParameters edit, float ux, float uy, int sourceWidth, int sourceHeight)
        {
            (int pw, int ph) = PlaneSize(edit, sourceWidth, sourceHeight);
            FrameRect frame = FramePixels(edit, sourceWidth, sourceHeight);
            return (ux * pw - frame.X, uy * ph - frame.Y);
        }

        /// <summary>A plane point on screen at a view scale and pan, for
        /// the overlay and the tests. The view stage is the full canvas.
        /// </summary>
        public static (double X, double Y) PlaneToScreen(
            RawEditParameters edit, float ux, float uy, int sourceWidth, int sourceHeight,
            double scale, double panX, double panY)
        {
            (double x, double y) = PlaneToCanvasPixels(edit, ux, uy, sourceWidth, sourceHeight);
            return (x * scale + panX, y * scale + panY);
        }

        /// <summary>A native patch point (both over the source width) back
        /// to the plane, for verifying that the overlay and the pixels
        /// coincide.</summary>
        public static (float Ux, float Uy) NativeToPlane(
            RawEditParameters edit, float nativeX, float nativeY, float sourceAspect)
        {
            float aspect = SafeAspect(sourceAspect);
            return SourceToPlane(edit, nativeX, nativeY * aspect, aspect);
        }

        private static int Steps(RawEditParameters edit) =>
            ((edit.Rotation90Steps % 4) + 4) % 4;

        private static float SafeAspect(float sourceAspect) =>
            float.IsFinite(sourceAspect) && sourceAspect > 0.01f
                ? Math.Clamp(sourceAspect, 0.01f, 100f)
                : GreyCardEditMapper.DefaultFrameAspect;

        /// <summary>The orientation and fine geometry in normalized pixel
        /// coordinates: the plane sized from an aspect, the matrix, and the
        /// perspective row the vendored geometry uses.</summary>
        private readonly struct Orientation
        {
            public double SourceWidth { get; }
            public double SourceHeight { get; }
            public double PlaneWidth { get; }
            public double PlaneHeight { get; }
            private double M00 { get; }
            private double M01 { get; }
            private double M10 { get; }
            private double M11 { get; }
            private double K0 { get; }
            private double K1 { get; }
            private double Angle { get; }

            private Orientation(
                double sourceWidth, double sourceHeight,
                double planeWidth, double planeHeight,
                double m00, double m01, double m10, double m11,
                double k0, double k1, double angle)
            {
                Angle = angle;
                SourceWidth = sourceWidth;
                SourceHeight = sourceHeight;
                PlaneWidth = planeWidth;
                PlaneHeight = planeHeight;
                M00 = m00;
                M01 = m01;
                M10 = m10;
                M11 = m11;
                K0 = k0;
                K1 = k1;
            }

            public static Orientation Of(RawEditParameters edit, float sourceAspect)
            {
                float aspect = SafeAspect(sourceAspect);
                double w = aspect, h = 1.0;
                int steps = Steps(edit);
                var (turns, flip) = GreyCardEditMapper.ToGreyCardFacing(
                    steps, edit.FlipHorizontal, edit.FlipVertical);
                double pw = turns % 2 == 1 ? h : w;
                double ph = turns % 2 == 1 ? w : h;
                double angle = -Math.Clamp(edit.StraightenAngleDeg, -MaxAngle, MaxAngle)
                    * Math.PI / 180.0;
                double cs = Math.Cos(angle), sn = Math.Sin(angle);
                double[,] r = { { cs, -sn }, { sn, cs } };
                double[,] q = turns switch
                {
                    1 => new double[,] { { 0, -1 }, { 1, 0 } },
                    2 => new double[,] { { -1, 0 }, { 0, -1 } },
                    3 => new double[,] { { 0, 1 }, { -1, 0 } },
                    _ => new double[,] { { 1, 0 }, { 0, 1 } },
                };
                double m00 = q[0, 0] * r[0, 0] + q[0, 1] * r[1, 0];
                double m01 = q[0, 0] * r[0, 1] + q[0, 1] * r[1, 1];
                double m10 = q[1, 0] * r[0, 0] + q[1, 1] * r[1, 0];
                double m11 = q[1, 0] * r[0, 1] + q[1, 1] * r[1, 1];
                if (flip)
                {
                    m00 = -m00;
                    m01 = -m01;
                }
                float planeAspect = steps % 2 == 1 ? 1f / aspect : aspect;
                (float vertical, float horizontal) = GreyCardEditMapper.PerspectiveTilt(
                    edit.PerspectiveVertical, edit.PerspectiveHorizontal, planeAspect);
                double kv = Math.Tan(Math.Clamp(vertical, -MaxTilt, MaxTilt) * Math.PI / 180.0);
                double kh = Math.Tan(Math.Clamp(horizontal, -MaxTilt, MaxTilt) * Math.PI / 180.0);
                double k0 = kh / (pw / 2.0);
                double k1 = -kv / (ph / 2.0);
                return new Orientation(w, h, pw, ph, m00, m01, m10, m11, k0, k1, angle);
            }

            /// <summary>Whether a crop (plane fractions) lands on the
            /// source: every corner in front of the horizon, inside the
            /// source, and within the bounds the vendored Geometry::fits
            /// takes.</summary>
            public bool Fits(double x, double y, double w, double h)
            {
                double x0 = x * PlaneWidth, y0 = y * PlaneHeight;
                double x1 = (x + w) * PlaneWidth, y1 = (y + h) * PlaneHeight;
                return FitsPoint(x0, y0) && FitsPoint(x1, y0) &&
                    FitsPoint(x0, y1) && FitsPoint(x1, y1);
            }

            private bool FitsPoint(double px, double py)
            {
                if (!InFront(px, py))
                {
                    return false;
                }
                double dx = px - PlaneWidth / 2.0;
                double dy = py - PlaneHeight / 2.0;
                if (Math.Abs(dx) > BoundsReach * PlaneWidth / 2.0 ||
                    Math.Abs(dy) > BoundsReach * PlaneHeight / 2.0 ||
                    1.0 + K0 * dx + K1 * dy > 1.0 / BoundsFront)
                {
                    return false;
                }
                (double sx, double sy) = ToSourcePixels(px, py);
                // The vendored fit allows 0.01 source pixels; normalized
                // here, one unit is the source height, so use 0.01/H.
                return sx >= -Tolerance && sy >= -Tolerance &&
                    sx <= SourceWidth + Tolerance && sy <= SourceHeight + Tolerance;
            }

            public bool InFront(double px, double py) =>
                1.0 + K0 * (px - PlaneWidth / 2.0) + K1 * (py - PlaneHeight / 2.0) > Horizon;

            /// <summary>The centered fit of `ratio` about `(cx, cy)`, as
            /// fractions of the plane: the vendored Geometry::largest_fit,
            /// a binary search of the half size against the source edges,
            /// snapped to the edges when nothing is turned.</summary>
            public (double X, double Y, double W, double H) LargestFit(
                double cx, double cy, double ratio)
            {
                double a = ratio, b = 1.0;
                double lo = 0.0, hi = Math.Max(PlaneWidth, PlaneHeight);
                for (int i = 0; i < 48; i++)
                {
                    double mid = (lo + hi) / 2.0;
                    if (Fits(cx - a * mid / PlaneWidth, cy - b * mid / PlaneHeight,
                             2.0 * a * mid / PlaneWidth, 2.0 * b * mid / PlaneHeight))
                    {
                        lo = mid;
                    }
                    else
                    {
                        hi = mid;
                    }
                }
                double x = cx - a * lo / PlaneWidth;
                double y = cy - b * lo / PlaneHeight;
                double w = 2.0 * a * lo / PlaneWidth;
                double h = 2.0 * b * lo / PlaneHeight;
                if (Math.Abs(Angle) < 1e-9)
                {
                    double x1 = Math.Min(x + w, 1.0);
                    double y1 = Math.Min(y + h, 1.0);
                    x = Math.Max(x, 0.0);
                    y = Math.Max(y, 0.0);
                    w = x1 - x;
                    h = y1 - y;
                }
                return (x, y, w, h);
            }

            public (double X, double Y) ToSourcePixels(double px, double py)
            {
                double dx = px - PlaneWidth / 2.0;
                double dy = py - PlaneHeight / 2.0;
                double d = Math.Max(1.0 + K0 * dx + K1 * dy, Horizon);
                dx /= d;
                dy /= d;
                return (
                    SourceWidth / 2.0 + M00 * dx + M01 * dy,
                    SourceHeight / 2.0 + M10 * dx + M11 * dy);
            }

            public (double X, double Y) ToPlanePixels(double sx, double sy)
            {
                double dx = sx - SourceWidth / 2.0;
                double dy = sy - SourceHeight / 2.0;
                double ux = M00 * dx + M10 * dy;
                double uy = M01 * dx + M11 * dy;
                double d = Math.Max(1.0 - K0 * ux - K1 * uy, Horizon);
                return (
                    PlaneWidth / 2.0 + ux / d,
                    PlaneHeight / 2.0 + uy / d);
            }

            /// <summary>The derivative of <see cref="ToSourcePixels"/>:
            /// <paramref name="jXx"/> is the source x per plane x, and so
            /// on, a row per source axis.</summary>
            public void SourceJacobianPixels(
                double px, double py,
                out double jXx, out double jXy, out double jYx, out double jYy)
            {
                double dx = px - PlaneWidth / 2.0;
                double dy = py - PlaneHeight / 2.0;
                double d = Math.Max(1.0 + K0 * dx + K1 * dy, Horizon);
                double ex = dx / d;
                double ey = dy / d;
                // The perspective divide's own derivative.
                double exX = (1.0 - ex * K0) / d;
                double exY = -ex * K1 / d;
                double eyX = -ey * K0 / d;
                double eyY = (1.0 - ey * K1) / d;
                jXx = M00 * exX + M01 * eyX;
                jXy = M00 * exY + M01 * eyY;
                jYx = M10 * exX + M11 * eyX;
                jYy = M10 * exY + M11 * eyY;
            }
        }
    }
}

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
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 * GNU General Public License for more details.
 *
 * You should have received a copy of the GNU General Public License
 * along with this program.  If not, see <https://www.gnu.org/licenses/>.
 */

using System;
using System.Collections.Generic;

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// The covered region of one healing stroke as a single closed contour:
    /// the union of the round brush discs swept along the stroke polyline
    /// (a capsule chain). The overlay draws one outline and one translucent
    /// fill per stroke instead of a stack of overlapping circles.
    /// </summary>
    public static class HealStrokeGeometry
    {
        public readonly record struct Point(double X, double Y);

        /// <summary>Below this the offset lines meet so far away (a turn
        /// past ~151 degrees) that the arc is the better inner edge.</summary>
        private const double MinMiterDenominator = 0.25;

        /// <summary>
        /// Builds the closed contour of the stroke's covered area, in the
        /// same pixel space as the input points. Outer corners are round
        /// joins; inner corners are the intersection of the two offset
        /// edges, so no contour point lies farther than
        /// <paramref name="radius"/> from the polyline.
        /// </summary>
        public static IReadOnlyList<Point> BuildContour(
            IReadOnlyList<Point> points, double radius, int arcSegments = 12)
        {
            var contour = new List<Point>();
            if (points == null || points.Count == 0)
            {
                return contour;
            }
            double r = Math.Max(0.5, radius);
            var pts = RemoveDuplicatePoints(points);

            if (pts.Count == 1)
            {
                int segments = Math.Max(16, arcSegments * 4);
                for (int i = 0; i < segments; i++)
                {
                    double angle = 2.0 * Math.PI * i / segments;
                    contour.Add(new Point(
                        pts[0].X + Math.Cos(angle) * r,
                        pts[0].Y + Math.Sin(angle) * r));
                }
                return contour;
            }

            AppendForwardSide(contour, pts, r, arcSegments, includeFirst: true);

            Point firstDir = Unit(pts[1].X - pts[0].X, pts[1].Y - pts[0].Y);
            Point lastDir = Unit(
                pts[^1].X - pts[^2].X, pts[^1].Y - pts[^2].Y);
            Point nLast = Normal(lastDir);
            Point nFirst = Normal(firstDir);

            AppendArc(contour, pts[^1], r,
                Math.Atan2(nLast.Y, nLast.X), Math.Atan2(-nLast.Y, -nLast.X),
                ccw: false, arcSegments, includeStart: false);

            var reversed = new List<Point>(pts.Count);
            for (int i = pts.Count - 1; i >= 0; i--)
            {
                reversed.Add(pts[i]);
            }
            AppendForwardSide(contour, reversed, r, arcSegments, includeFirst: false);

            AppendArc(contour, pts[0], r,
                Math.Atan2(-nFirst.Y, -nFirst.X), Math.Atan2(nFirst.Y, nFirst.X),
                ccw: false, arcSegments, includeStart: false);
            return contour;
        }

        private static List<Point> RemoveDuplicatePoints(IReadOnlyList<Point> points)
        {
            var pts = new List<Point>(points.Count) { points[0] };
            for (int i = 1; i < points.Count; i++)
            {
                Point prev = pts[^1];
                if (Math.Abs(points[i].X - prev.X) > 1e-6 ||
                    Math.Abs(points[i].Y - prev.Y) > 1e-6)
                {
                    pts.Add(points[i]);
                }
            }
            return pts;
        }

        /// <summary>
        /// The left edge of the capsule chain, from the first point's left
        /// offset to the last point's left offset. Every stroke point carries
        /// a round brush disc, so on the outer side of a turn both edges
        /// connect through an arc of that disc, exactly <c>radius</c> from
        /// the polyline. On the inner side the union's boundary is the sharp
        /// meeting of the two offset lines, which the arc would cut inside
        /// of, so the intersection is emitted there instead.
        /// </summary>
        private static void AppendForwardSide(
            List<Point> dst, IReadOnlyList<Point> pts, double r,
            int arcSegments, bool includeFirst)
        {
            Point dir0 = Unit(pts[1].X - pts[0].X, pts[1].Y - pts[0].Y);
            Point norm0 = Normal(dir0);
            if (includeFirst)
            {
                dst.Add(new Point(pts[0].X + norm0.X * r, pts[0].Y + norm0.Y * r));
            }

            for (int i = 1; i < pts.Count - 1; i++)
            {
                Point d0 = Unit(pts[i].X - pts[i - 1].X, pts[i].Y - pts[i - 1].Y);
                Point d1 = Unit(pts[i + 1].X - pts[i].X, pts[i + 1].Y - pts[i].Y);
                Point n0 = Normal(d0);
                Point n1 = Normal(d1);
                double cross = d0.X * d1.Y - d0.Y * d1.X;
                double dot = d0.X * d1.X + d0.Y * d1.Y;

                if (Math.Abs(cross) < 1e-9)
                {
                    dst.Add(new Point(pts[i].X + n0.X * r, pts[i].Y + n0.Y * r));
                }
                else if (cross > 0 && 1.0 + dot > MinMiterDenominator)
                {
                    // A left turn bends the left side inward: the two
                    // offset lines meet at p + r (n0 + n1) / (1 + d0.d1),
                    // exactly radius from both segments.
                    double scale = r / (1.0 + dot);
                    dst.Add(new Point(
                        pts[i].X + (n0.X + n1.X) * scale,
                        pts[i].Y + (n0.Y + n1.Y) * scale));
                }
                else
                {
                    // Outer side, or a near-reversal whose intersection
                    // runs away: the disc arc stays inside the union.
                    AppendArc(dst, pts[i], r,
                        Math.Atan2(n0.Y, n0.X), Math.Atan2(n1.Y, n1.X),
                        ccw: cross > 0, arcSegments, includeStart: true);
                }
            }

            Point dirLast = Unit(
                pts[^1].X - pts[^2].X, pts[^1].Y - pts[^2].Y);
            Point normLast = Normal(dirLast);
            dst.Add(new Point(pts[^1].X + normLast.X * r, pts[^1].Y + normLast.Y * r));
        }

        private static void AppendArc(
            List<Point> dst, Point center, double r,
            double startAngle, double endAngle, bool ccw,
            int arcSegments, bool includeStart)
        {
            double sweep = ccw
                ? NormalizeAngle(endAngle - startAngle)
                : NormalizeAngle(startAngle - endAngle);
            if (sweep < 1e-6)
            {
                if (includeStart)
                {
                    dst.Add(new Point(
                        center.X + Math.Cos(startAngle) * r,
                        center.Y + Math.Sin(startAngle) * r));
                }
                return;
            }
            double direction = ccw ? 1.0 : -1.0;
            int steps = Math.Max(2, (int)Math.Ceiling(sweep / (Math.PI / arcSegments)));
            for (int i = includeStart ? 0 : 1; i <= steps; i++)
            {
                double angle = startAngle + direction * sweep * i / steps;
                dst.Add(new Point(
                    center.X + Math.Cos(angle) * r,
                    center.Y + Math.Sin(angle) * r));
            }
        }

        private static Point Unit(double x, double y)
        {
            double len = Math.Sqrt(x * x + y * y);
            return len < 1e-12 ? new Point(1, 0) : new Point(x / len, y / len);
        }

        private static Point Normal(Point dir) => new(-dir.Y, dir.X);

        private static double NormalizeAngle(double angle)
        {
            double twoPi = 2.0 * Math.PI;
            double a = angle % twoPi;
            return a < 0 ? a + twoPi : a;
        }
    }
}

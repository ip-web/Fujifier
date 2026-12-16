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
using Fujify.Services.PhotoEditor;
using Xunit;

namespace Fujify.Tests
{
    // The unified healing-zone outline: one closed contour per stroke, the
    // capsule union of its round brush discs.
    [Trait("Category", "Fast")]
    public class HealStrokeGeometryTests
    {
        [Fact]
        public void SinglePoint_ContourIsOneCircleOfTheBrushRadius()
        {
            var contour = HealStrokeGeometry.BuildContour(
                new[] { new HealStrokeGeometry.Point(50, 60) }, 12);

            Assert.True(contour.Count >= 16);
            foreach (var p in contour)
            {
                double d = Math.Sqrt((p.X - 50) * (p.X - 50) + (p.Y - 60) * (p.Y - 60));
                Assert.InRange(d, 11.4, 12.6);
            }
        }

        [Fact]
        public void TwoPoints_ContourCoversTheCapsuleAndNothingElse()
        {
            var contour = HealStrokeGeometry.BuildContour(
                new[] { new HealStrokeGeometry.Point(0, 0), new HealStrokeGeometry.Point(100, 0) }, 10);

            Assert.True(contour.Count > 16);
            foreach (var p in contour)
            {
                Assert.InRange(DistanceToSegment(p, 0, 0, 100, 0), 9.4, 10.6);
            }

            var (minX, minY, maxX, maxY) = Bounds(contour);
            Assert.InRange(minX, -10.7, -9.3);
            Assert.InRange(maxX, 109.3, 110.7);
            Assert.InRange(minY, -10.7, -9.3);
            Assert.InRange(maxY, 9.3, 10.7);
        }

        [Fact]
        public void RightAngleTurn_UsesRoundOuterJoinAndNoMiterSpike()
        {
            var contour = HealStrokeGeometry.BuildContour(
                new[]
                {
                    new HealStrokeGeometry.Point(0, 0),
                    new HealStrokeGeometry.Point(100, 0),
                    new HealStrokeGeometry.Point(100, 100),
                }, 10);

            foreach (var p in contour)
            {
                double d = Math.Min(
                    DistanceToSegment(p, 0, 0, 100, 0),
                    DistanceToSegment(p, 100, 0, 100, 100));
                Assert.InRange(d, 0.0, 10.6);
            }

            var (minX, minY, maxX, maxY) = Bounds(contour);
            Assert.InRange(minX, -10.7, -9.3);
            Assert.InRange(minY, -10.7, -9.3);
            Assert.InRange(maxX, 99.3, 110.7);
            Assert.InRange(maxY, 99.3, 110.7);
        }

        [Fact]
        public void RightAngleTurn_InnerJoinIsTheOffsetLinesIntersection()
        {
            var contour = HealStrokeGeometry.BuildContour(
                new[]
                {
                    new HealStrokeGeometry.Point(0, 0),
                    new HealStrokeGeometry.Point(100, 0),
                    new HealStrokeGeometry.Point(100, 100),
                }, 10);

            // On the inner side of the turn the capsule union's edge is
            // where the two offset edges meet, (90, 10), not the vertex
            // disc's arc.
            Assert.Contains(contour,
                p => Math.Abs(p.X - 90.0) < 1e-9 && Math.Abs(p.Y - 10.0) < 1e-9);

            // A point inside the union between the old arc and that corner
            // must be inside the outline; a point outside the union is not.
            Assert.True(IsInside(contour, 91, 9));
            Assert.False(IsInside(contour, 89, 11));
        }

        [Fact]
        public void EmptyStroke_ReturnsNoContour()
        {
            Assert.Empty(HealStrokeGeometry.BuildContour(
                Array.Empty<HealStrokeGeometry.Point>(), 8));
        }

        private static bool IsInside(
            IReadOnlyList<HealStrokeGeometry.Point> polygon, double x, double y)
        {
            bool inside = false;
            for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
            {
                HealStrokeGeometry.Point a = polygon[i];
                HealStrokeGeometry.Point b = polygon[j];
                if ((a.Y > y) != (b.Y > y) &&
                    x < (b.X - a.X) * (y - a.Y) / (b.Y - a.Y) + a.X)
                {
                    inside = !inside;
                }
            }
            return inside;
        }

        private static double DistanceToSegment(
            HealStrokeGeometry.Point p, double x1, double y1, double x2, double y2)
        {
            double dx = x2 - x1, dy = y2 - y1;
            double lenSq = dx * dx + dy * dy;
            double t = lenSq < 1e-12 ? 0 : ((p.X - x1) * dx + (p.Y - y1) * dy) / lenSq;
            t = Math.Clamp(t, 0, 1);
            double cx = x1 + t * dx, cy = y1 + t * dy;
            return Math.Sqrt((p.X - cx) * (p.X - cx) + (p.Y - cy) * (p.Y - cy));
        }

        private static (double MinX, double MinY, double MaxX, double MaxY) Bounds(
            IReadOnlyList<HealStrokeGeometry.Point> points)
        {
            double minX = double.MaxValue, minY = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue;
            foreach (var p in points)
            {
                minX = Math.Min(minX, p.X);
                minY = Math.Min(minY, p.Y);
                maxX = Math.Max(maxX, p.X);
                maxY = Math.Max(maxY, p.Y);
            }
            return (minX, minY, maxX, maxY);
        }
    }
}

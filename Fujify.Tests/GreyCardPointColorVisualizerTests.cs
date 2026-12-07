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

using Fujify.Services.PhotoEditor;
using Xunit;

namespace Fujify.Tests
{
    [Trait("Category", "Fast")]
    public class GreyCardPointColorVisualizerTests
    {
        [Fact]
        public void InRangeKeepsColorAndOutOfRangeGoesGrey()
        {
            var target = OkLabColorMath.SampleSrgbToPointColorTarget(0.80f, 0.30f, 0.10f);
            // Two pixels: the target's own orange, and a blue far in hue.
            byte[] bgra =
            [
                // Blue's BGRA.
                230, 40, 20, 255,
                // Orange's BGRA.
                26, 77, 204, 255
            ];
            GreyCardPointColorVisualizer.Apply(bgra, 2, 1, target);

            // The orange is the target: its weight is one and the bytes
            // stay as they were.
            Assert.Equal(204, bgra[4 + 2]);
            Assert.Equal(77, bgra[4 + 1]);
            Assert.Equal(26, bgra[4]);

            // The blue is out of range: its chroma goes and it keeps its
            // lightness, so the three channels meet within a code.
            Assert.InRange(System.Math.Abs(bgra[2] - bgra[0]), 0, 2);
            Assert.InRange(System.Math.Abs(bgra[1] - bgra[0]), 0, 2);
            Assert.Equal(255, bgra[3]);
        }
    }
}
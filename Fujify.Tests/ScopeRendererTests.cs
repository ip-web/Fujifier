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
using Fujify.Services.PhotoEditor;
using Xunit;

namespace Fujify.Tests
{
    [Trait("Category", "Fast")]
    public class ScopeRendererTests
    {
        private static byte[] Solid(int width, int height, byte b, byte g, byte r)
        {
            var bgra = new byte[width * height * 4];
            for (int i = 0; i < bgra.Length; i += 4)
            {
                bgra[i] = b;
                bgra[i + 1] = g;
                bgra[i + 2] = r;
                bgra[i + 3] = 255;
            }
            return bgra;
        }

        [Fact]
        public void Waveform_GreyPutsItsEnergyOnOneLine()
        {
            const int w = 64, h = 32, outW = 120, outH = 60;
            byte[] source = Solid(w, h, 128, 128, 128);
            byte[]? pixels = ScopeRenderer.Render(source, w, h, ScopeKind.Waveform, outW, outH);

            Assert.NotNull(pixels);
            Assert.Equal(outW * outH * 4, pixels!.Length);

            int bestRow = 0;
            long bestEnergy = 0;
            for (int y = 0; y < outH; y++)
            {
                long energy = 0;
                for (int x = 0; x < outW; x++)
                {
                    int i = (y * outW + x) * 4;
                    energy += pixels![i] + pixels[i + 1] + pixels[i + 2];
                }
                if (energy > bestEnergy)
                {
                    bestEnergy = energy;
                    bestRow = y;
                }
            }
            int expectedRow = (int)((255 - 128) * (outH - 1) / 255f);
            Assert.InRange(bestRow, expectedRow - 1, expectedRow + 1);
        }

        [Fact]
        public void Parade_RedFrameLightsOnlyTheRedPanel()
        {
            const int w = 64, h = 32, outW = 120, outH = 60;
            byte[] source = Solid(w, h, 0, 0, 200);
            byte[]? pixels = ScopeRenderer.Render(source, w, h, ScopeKind.Parade, outW, outH);

            Assert.NotNull(pixels);
            int panel = outW / 3;
            bool redLit = false;
            bool greenLit = false;
            bool blueLit = false;
            for (int y = 0; y < outH; y++)
            {
                for (int x = 0; x < panel; x++)
                {
                    int baseIndex = (y * outW + x) * 4;
                    redLit |= pixels![baseIndex + 2] > 40;
                    greenLit |= pixels[baseIndex + 1] > 40;
                    blueLit |= pixels[baseIndex] > 40;
                }
            }
            Assert.True(redLit, "red panel should show the red channel");
            Assert.False(greenLit, "green panel should be empty for a pure red frame");
            Assert.False(blueLit, "blue panel should be empty for a pure red frame");
        }

        [Fact]
        public void Vectorscope_GreySitsAtTheCentreAndColourLeavesIt()
        {
            const int outSize = 120;
            const int center = outSize / 2;
            // 255 samples all land in the centre bin, so the density term is 1
            // and the bin mean is the grey value itself.
            byte[] grey = Solid(15, 17, 128, 128, 128);
            byte[]? greyScope = ScopeRenderer.Render(
                grey, 15, 17, ScopeKind.Vectorscope, outSize, outSize);
            Assert.NotNull(greyScope);
            Assert.Equal(outSize * outSize * 4, greyScope!.Length);

            int centerIndex = (center * outSize + center) * 4;
            Assert.True(greyScope[centerIndex] > 60,
                "the neutral sample must light the centre bin");
            Assert.Equal(greyScope[centerIndex], greyScope[centerIndex + 1]);
            Assert.Equal(greyScope[centerIndex], greyScope[centerIndex + 2]);
            Assert.Equal(0, ColouredPixelCount(greyScope));

            byte[] colour = Solid(15, 17, 0, 0, 220);
            byte[]? colourScope = ScopeRenderer.Render(
                colour, 15, 17, ScopeKind.Vectorscope, outSize, outSize);
            Assert.NotNull(colourScope);

            (double x, double y, int count) = ColouredCentroid(colourScope!);
            Assert.True(count > 0, "a saturated red sample must reach the vectorscope");
            double distance = Math.Sqrt(
                (x - center) * (x - center) + (y - center) * (y - center));
            Assert.True(distance > outSize * 0.25,
                $"the red sample landed {distance:F1}px from the centre");
        }

        [Fact]
        public void Vectorscope_DenseBinKeepsTheMeanColourInsteadOfTurningBlack()
        {
            const int outSize = 120;
            const int w = 64, h = 64; // 4096 samples land in the one red bin
            byte[] source = Solid(w, h, 0, 0, 220);
            byte[]? pixels = ScopeRenderer.Render(source, w, h, ScopeKind.Vectorscope, outSize, outSize);

            Assert.NotNull(pixels);
            int red = 0;
            for (int i = 0; i < pixels!.Length; i += 4)
            {
                if (pixels[i + 2] > 100 && pixels[i + 1] < 60 && pixels[i] < 60)
                {
                    red++;
                }
            }
            Assert.True(red > 0, "a bin with more than 255 identical red samples must not be rendered black");
        }

        private static int ColouredPixelCount(byte[] bgra)
        {
            int count = 0;
            for (int i = 0; i < bgra.Length; i += 4)
            {
                byte b = bgra[i];
                byte g = bgra[i + 1];
                byte r = bgra[i + 2];
                if (r > 20 && r > g + 10 && r > b + 10) count++;
            }
            return count;
        }

        private static (double X, double Y, int Count) ColouredCentroid(byte[] bgra)
        {
            const int size = 120;
            double sumX = 0, sumY = 0;
            int count = 0;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    int i = (y * size + x) * 4;
                    byte b = bgra[i];
                    byte g = bgra[i + 1];
                    byte r = bgra[i + 2];
                    if (r > 20 && r > g + 10 && r > b + 10)
                    {
                        sumX += x;
                        sumY += y;
                        count++;
                    }
                }
            }
            return count == 0 ? (0, 0, 0) : (sumX / count, sumY / count, count);
        }

        [Fact]
        public void Render_RejectsInvalidInput()
        {
            Assert.Null(ScopeRenderer.Render(Array.Empty<byte>(), 0, 10, ScopeKind.Waveform, 100, 60));
            Assert.Null(ScopeRenderer.Render(new byte[4], 1, 1, ScopeKind.Histogram, 100, 60));
        }

        [Fact]
        public void Render_RejectsABufferShorterThanWidthTimesHeightTimesFour()
        {
            const int w = 8, h = 8;
            byte[] shortBuffer = new byte[w * h * 4 - 4];
            foreach (ScopeKind kind in new[] { ScopeKind.Waveform, ScopeKind.Parade, ScopeKind.Vectorscope })
            {
                Assert.Null(ScopeRenderer.Render(shortBuffer, w, h, kind, 60, 60));
            }

            // width * height * 4 overflows to a negative int here; the guard must use
            // a long multiply so an under-sized buffer is still rejected.
            Assert.Null(ScopeRenderer.Render(new byte[w * h * 4], int.MaxValue, 2, ScopeKind.Waveform, 60, 60));
        }
    }
}

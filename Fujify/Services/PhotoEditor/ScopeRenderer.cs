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
    public enum ScopeKind
    {
        Histogram,
        Waveform,
        Parade,
        Vectorscope
    }

    /// <summary>
    /// CPU scopes over the rendered display buffer: luminance waveform, an RGB
    /// parade, and a vectorscope on Cb/Cr. The histogram keeps its polygon path;
    /// these render into a small BGRA bitmap for the panel.
    /// </summary>
    public static class ScopeRenderer
    {
        public static byte[]? Render(byte[] bgra, int width, int height, ScopeKind kind, int outWidth, int outHeight)
        {
            if (bgra == null || width <= 0 || height <= 0 || outWidth <= 0 || outHeight <= 0 ||
                (long)bgra.Length < (long)width * height * 4)
            {
                return null;
            }

            return kind switch
            {
                ScopeKind.Waveform => RenderWaveform(bgra, width, height, outWidth, outHeight),
                ScopeKind.Parade => RenderParade(bgra, width, height, outWidth, outHeight),
                ScopeKind.Vectorscope => RenderVectorscope(bgra, width, height, outWidth, outHeight),
                _ => null
            };
        }

        private static byte[] RenderWaveform(byte[] bgra, int width, int height, int outWidth, int outHeight)
        {
            var counts = new int[outWidth * outHeight];
            int step = SampleStep(width, height, 180000);
            for (int y = 0; y < height; y += step)
            {
                int row = y * width;
                for (int x = 0; x < width; x += step)
                {
                    int s = (row + x) * 4;
                    float luma = 0.2126f * bgra[s + 2] + 0.7152f * bgra[s + 1] + 0.0722f * bgra[s];
                    int col = Math.Min(outWidth - 1, x * outWidth / width);
                    int line = Math.Clamp((int)((255f - luma) * (outHeight - 1) / 255f), 0, outHeight - 1);
                    counts[line * outWidth + col]++;
                }
            }

            int max = Max(counts);
            var pixels = new byte[outWidth * outHeight * 4];
            float scale = max > 0 ? 1f / max : 0f;
            for (int i = 0; i < counts.Length; i++)
            {
                float v = MathF.Sqrt(counts[i] * scale);
                byte g = (byte)Math.Clamp((int)(v * 235f), 0, 255);
                byte b = (byte)(g / 4);
                byte r = (byte)(g / 6);
                Write(pixels, i, b, g, r);
            }

            DrawRows(pixels, outWidth, outHeight, new byte[] { 40, 40, 40 });
            return pixels;
        }

        private static byte[] RenderParade(byte[] bgra, int width, int height, int outWidth, int outHeight)
        {
            int panelWidth = Math.Max(1, outWidth / 3);
            var red = new int[panelWidth * outHeight];
            var green = new int[panelWidth * outHeight];
            var blue = new int[panelWidth * outHeight];
            int step = SampleStep(width, height, 180000);
            for (int y = 0; y < height; y += step)
            {
                int row = y * width;
                for (int x = 0; x < width; x += step)
                {
                    int s = (row + x) * 4;
                    int col = Math.Min(panelWidth - 1, x * panelWidth / width);
                    Add(red, col, bgra[s + 2], outHeight, panelWidth);
                    Add(green, col, bgra[s + 1], outHeight, panelWidth);
                    Add(blue, col, bgra[s], outHeight, panelWidth);
                }
            }

            int maxR = Max(red);
            int maxG = Max(green);
            int maxB = Max(blue);
            var pixels = new byte[outWidth * outHeight * 4];
            for (int y = 0; y < outHeight; y++)
            {
                for (int x = 0; x < panelWidth; x++)
                {
                    int idx = y * panelWidth + x;
                    float vr = maxR > 0 ? MathF.Sqrt(red[idx] / (float)maxR) : 0f;
                    float vg = maxG > 0 ? MathF.Sqrt(green[idx] / (float)maxG) : 0f;
                    float vb = maxB > 0 ? MathF.Sqrt(blue[idx] / (float)maxB) : 0f;
                    int o = y * outWidth + x;
                    Write(pixels, o, 0, 0, (byte)(vr * 225f));
                    o = y * outWidth + panelWidth + x;
                    Write(pixels, o, 0, (byte)(vg * 225f), 0);
                    o = y * outWidth + panelWidth * 2 + x;
                    Write(pixels, o, (byte)(vb * 225f), 0, 0);
                }
            }

            for (int panel = 1; panel < 3; panel++)
            {
                int x = panel * panelWidth;
                for (int y = 0; y < outHeight; y++)
                {
                    int o = y * outWidth + x;
                    Blend(pixels, o, 30, 30, 30);
                }
            }
            DrawRows(pixels, outWidth, outHeight, new byte[] { 30, 30, 30 });
            return pixels;
        }

        private static byte[] RenderVectorscope(byte[] bgra, int width, int height, int outWidth, int outHeight)
        {
            int size = Math.Min(outWidth, outHeight);
            float center = size * 0.5f;
            float radius = size * 0.48f;
            var counts = new int[size * size];
            var rSum = new int[size * size];
            var gSum = new int[size * size];
            var bSum = new int[size * size];

            int step = SampleStep(width, height, 200000);
            for (int y = 0; y < height; y += step)
            {
                int row = y * width;
                for (int x = 0; x < width; x += step)
                {
                    int s = (row + x) * 4;
                    float b = bgra[s];
                    float g = bgra[s + 1];
                    float r = bgra[s + 2];
                    float luma = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                    float cb = (b - luma) * 0.5389f / 255f;
                    float cr = (r - luma) * 0.6350f / 255f;
                    int px = (int)MathF.Round(center + cb * radius * 2f);
                    int py = (int)MathF.Round(center - cr * radius * 2f);
                    if (px < 0 || px >= size || py < 0 || py >= size)
                    {
                        continue;
                    }
                    int idx = py * size + px;
                    counts[idx]++;
                    rSum[idx] += (int)r;
                    gSum[idx] += (int)g;
                    bSum[idx] += (int)b;
                }
            }

            int max = Max(counts);
            var pixels = new byte[outWidth * outHeight * 4];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    int idx = y * size + x;
                    if (counts[idx] == 0)
                    {
                        continue;
                    }
                    float density = max > 0 ? MathF.Sqrt(counts[idx] / (float)max) : 0f;
                    float inv = 1f / counts[idx];
                    byte r = (byte)Math.Clamp(rSum[idx] * inv * density, 0f, 255f);
                    byte g = (byte)Math.Clamp(gSum[idx] * inv * density, 0f, 255f);
                    byte b = (byte)Math.Clamp(bSum[idx] * inv * density, 0f, 255f);
                    int o = (y + (outHeight - size) / 2) * outWidth + x + (outWidth - size) / 2;
                    Write(pixels, o, b, g, r);
                }
            }

            int cx = (outWidth - size) / 2 + size / 2;
            int cy = (outHeight - size) / 2 + size / 2;
            for (int i = 0; i < size; i++)
            {
                Blend(pixels, cy * outWidth + (outWidth - size) / 2 + i, 45, 45, 45);
                Blend(pixels, ((outHeight - size) / 2 + i) * outWidth + cx, 45, 45, 45);
            }
            int circleRadius = (int)(radius * 0.75f);
            for (int a = 0; a < 360; a += 3)
            {
                int px = cx + (int)(MathF.Cos(a * MathF.PI / 180f) * circleRadius);
                int py = cy + (int)(MathF.Sin(a * MathF.PI / 180f) * circleRadius);
                if (px >= 0 && px < outWidth && py >= 0 && py < outHeight)
                {
                    Blend(pixels, py * outWidth + px, 35, 35, 35);
                }
            }
            return pixels;
        }

        private static void Add(int[] counts, int col, byte value, int outHeight, int panelWidth)
        {
            int line = Math.Clamp((int)((255 - value) * (outHeight - 1) / 255f), 0, outHeight - 1);
            counts[line * panelWidth + col]++;
        }

        private static void DrawRows(byte[] pixels, int outWidth, int outHeight, byte[] colour)
        {
            for (int row = 0; row < 4; row++)
            {
                int y = Math.Min(outHeight - 1, row * (outHeight - 1) / 3);
                for (int x = 0; x < outWidth; x++)
                {
                    Blend(pixels, y * outWidth + x, colour[2], colour[1], colour[0]);
                }
            }
        }

        private static int SampleStep(int width, int height, int targetSamples)
        {
            double pixels = (double)width * height;
            return Math.Max(1, (int)Math.Sqrt(pixels / targetSamples));
        }

        private static int Max(int[] values)
        {
            int max = 0;
            for (int i = 0; i < values.Length; i++)
            {
                if (values[i] > max)
                {
                    max = values[i];
                }
            }
            return max;
        }

        private static void Write(byte[] pixels, int index, byte b, byte g, byte r)
        {
            int o = index * 4;
            pixels[o] = b;
            pixels[o + 1] = g;
            pixels[o + 2] = r;
            pixels[o + 3] = 255;
        }

        private static void Blend(byte[] pixels, int index, byte b, byte g, byte r)
        {
            int o = index * 4;
            pixels[o] = (byte)Math.Max(pixels[o], b);
            pixels[o + 1] = (byte)Math.Max(pixels[o + 1], g);
            pixels[o + 2] = (byte)Math.Max(pixels[o + 2], r);
        }
    }
}

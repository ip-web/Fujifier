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
using System.Collections.Generic;

namespace Fujify.Services.Camera
{
    /// <summary>
    /// Pure self-timer plan. The view model only schedules the delay; this decides whether a
    /// delay applies and how long it lasts. Video start never waits on the timer.
    /// </summary>
    public static class CameraSelfTimer
    {
        /// <summary>Delay choices in seconds; 0 is "Off".</summary>
        public static readonly IReadOnlyList<int> Delays = new[] { 0, 3, 5, 10 };

        /// <summary>Clamps a persisted delay to one of the offered choices (Off by default).</summary>
        public static int NormalizeSeconds(int seconds) => seconds is 3 or 5 or 10 ? seconds : 0;

        public static bool IsActive(int seconds) => seconds > 0;

        /// <summary>
        /// True when a still shutter press must wait for the countdown. Video recording and a zero
        /// delay start immediately.
        /// </summary>
        public static bool ShouldDelay(bool isVideoMode, int seconds) => !isVideoMode && seconds > 0;
    }

    /// <summary>
    /// Maps the persisted JPEG-quality tier to the encoder quality used for the graded capture.
    /// Encode-only: the color pipeline is unchanged, so DNG output is unaffected.
    /// </summary>
    public static class CameraJpegQuality
    {
        public static readonly IReadOnlyList<string> Qualities = new[] { "High", "Medium", "Low" };

        public static string Normalize(string? value)
        {
            foreach (string quality in Qualities)
            {
                if (string.Equals(quality, value?.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    return quality;
                }
            }
            return "High";
        }

        /// <summary>Encoder quality (0-100) for the tier. High ≥ Medium ≥ Low.</summary>
        public static int EncoderQuality(string? value) => Normalize(value) switch
        {
            "Low" => 65,
            "Medium" => 80,
            _ => 92
        };
    }

    /// <summary>
    /// Maps the white-balance preset chips to Kelvin. Auto leaves the sensor white balance in
    /// charge; the custom Kelvin ruler in the expert panel keeps working independently.
    /// </summary>
    public static class CameraWhiteBalancePresets
    {
        public const string Auto = "Auto";
        public const string Custom = "Custom";

        public static readonly IReadOnlyList<string> Presets = new[]
        {
            Auto, "Daylight", "Cloudy", "Shade", "Tungsten", "Fluorescent"
        };

        public static bool IsAuto(string? preset) =>
            string.Equals(preset?.Trim(), Auto, StringComparison.OrdinalIgnoreCase);

        /// <summary>Kelvin value for a named preset; unknown/auto values fall back to daylight (5500 K).</summary>
        public static float KelvinFor(string? preset) => preset?.Trim().ToLowerInvariant() switch
        {
            "cloudy" => 6500f,
            "shade" => 7500f,
            "tungsten" => 3200f,
            "fluorescent" => 4000f,
            _ => 5500f
        };

        /// <summary>
        /// Nearest named preset within <paramref name="toleranceKelvin"/>, else <see cref="Custom"/>.
        /// Used only to highlight the active chip; not persisted.
        /// </summary>
        public static string MatchKelvin(float kelvin, float toleranceKelvin = 120f)
        {
            string best = Custom;
            float bestDiff = toleranceKelvin;
            foreach (string preset in Presets)
            {
                if (IsAuto(preset)) continue;
                float diff = MathF.Abs(KelvinFor(preset) - kelvin);
                if (diff <= bestDiff)
                {
                    bestDiff = diff;
                    best = preset;
                }
            }
            return best;
        }
    }

    /// <summary>
    /// Decides whether a captured front-camera JPEG is horizontally mirrored, and performs the flip
    /// on packed BGRA bytes. Preview mirroring is platform-side and separate from this.
    /// </summary>
    public static class CameraCaptureMirror
    {
        public static bool ShouldMirror(bool isFrontCamera, bool mirrorFrontSetting) =>
            isFrontCamera && mirrorFrontSetting;

        /// <summary>Copies <paramref name="src"/> into <paramref name="dst"/> flipped left-to-right.</summary>
        public static void FlipBgraHorizontal(byte[] src, int width, int height, byte[] dst)
        {
            if (width <= 0 || height <= 0) return;
            int rowBytes = width * 4;
            if (src.Length < rowBytes * height || dst.Length < rowBytes * height) return;

            for (int y = 0; y < height; y++)
            {
                int rowOffset = y * rowBytes;
                for (int x = 0; x < width; x++)
                {
                    int sx = rowOffset + (width - 1 - x) * 4;
                    int dx = rowOffset + x * 4;
                    dst[dx] = src[sx];
                    dst[dx + 1] = src[sx + 1];
                    dst[dx + 2] = src[sx + 2];
                    dst[dx + 3] = src[sx + 3];
                }
            }
        }
    }

    /// <summary>
    /// Reduces a 256-bin luma histogram to a fixed number of normalized heights (square-root scaled
    /// so shadow detail stays visible). Pure: covered by headless tests.
    /// </summary>
    public static class CameraHistogramMath
    {
        /// <summary>Heights in [0,1], one per bucket, bucket 0 = darkest.</summary>
        public static double[] BucketedHeights(int[]? bins256, int buckets)
        {
            buckets = Math.Clamp(buckets, 1, 256);
            var heights = new double[buckets];
            BucketedHeights(bins256, heights.AsSpan());
            return heights;
        }

        /// <summary>
        /// Allocation-free form: fills <paramref name="heights"/> (at most 256
        /// buckets) with the same normalized heights so the camera can reuse one
        /// display buffer for every channel update.
        /// </summary>
        public static void BucketedHeights(int[]? bins256, Span<double> heights)
        {
            if (heights.Length > 256) heights = heights[..256];
            heights.Clear();
            int n = bins256 == null ? 0 : Math.Min(256, bins256.Length);
            if (n <= 0 || heights.IsEmpty) return;

            // Ignore the extreme end bins when scaling so a clipped spike does not flatten everything.
            int max = 1;
            int lo = n > 4 ? 2 : 0;
            int hi = n > 4 ? n - 2 : n;
            for (int i = lo; i < hi; i++)
            {
                if (bins256![i] > max) max = bins256[i];
            }

            int buckets = heights.Length;
            for (int b = 0; b < buckets; b++)
            {
                int start = b * n / buckets;
                int end = (b + 1) * n / buckets;
                if (end <= start) end = Math.Min(n, start + 1);
                long sum = 0;
                for (int i = start; i < end; i++) sum += bins256![i];
                double avg = sum / (double)Math.Max(1, end - start);
                heights[b] = Math.Min(1.0, Math.Sqrt(avg / max));
            }
        }
    }

    /// <summary>
    /// Pure gate for the Android volume-button shutter. The platform only forwards a volume key when
    /// the camera owns the screen, is in photo mode and is not already capturing.
    /// </summary>
    public static class CameraVolumeShutterPlanner
    {
        public static bool ShouldCapture(bool settingEnabled, bool running, bool videoMode, bool busy) =>
            settingEnabled && running && !videoMode && !busy;
    }

    /// <summary>
    /// Bridge between the Android activity's volume-key handler and the live camera screen. The
    /// camera view installs <see cref="TryTriggerShutter"/> while attached; returning true consumes
    /// the key. No-op on platforms that never install a handler.
    /// </summary>
    public static class CameraVolumeShutterBridge
    {
        public static Func<bool>? TryTriggerShutter { get; set; }
    }
}

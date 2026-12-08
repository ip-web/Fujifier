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
using System.Linq;

namespace Fujify.Services.Camera
{
    /// <summary>Video encoder family used by the camera recorder.</summary>
    public enum CameraVideoCodec
    {
        H264,
        Hevc
    }

    /// <summary>
    /// Video recording support advertised by the platform camera head. The settings UI shows only
    /// the resolutions / codecs / frame rates listed here, so a device never offers a dead control.
    /// </summary>
    public sealed class CameraVideoCapabilities
    {
        public bool IsSupported { get; init; }
        public bool SupportsAudio { get; init; } = true;
        public bool SupportsHevc { get; init; }
        public bool SupportsStabilization { get; init; }

        /// <summary>Supported resolution tiers, at most "720p", "1080p" and "4K", ascending.</summary>
        public IReadOnlyList<string> SupportedResolutions { get; init; } = Array.Empty<string>();

        /// <summary>Supported capture frame rates (for example 30 and 60), ascending.</summary>
        public IReadOnlyList<int> SupportedFrameRates { get; init; } = Array.Empty<int>();
    }

    /// <summary>
    /// Fully resolved recording request handed to the platform recorder. <see cref="Width"/> and
    /// <see cref="Height"/> are the encoder surface dimensions (display aspect preserved);
    /// <see cref="Resolution"/> keeps the tier so iOS can choose the matching session preset.
    /// </summary>
    public sealed record CameraVideoSettings(
        string Resolution,
        CameraVideoCodec Codec,
        int Width,
        int Height,
        int FrameRate,
        string BitrateQuality,
        bool RecordAudio,
        bool Stabilize,
        string Orientation)
    {
        /// <summary>Encoder bitrate for the resolved dimensions at the chosen quality tier.</summary>
        public int BitrateBps => CameraVideoSettingsPlanner.BitrateBps(Width, Height, FrameRate, BitrateQuality);

        /// <summary>Baseline request used by callers that only know the audio flag.</summary>
        public static CameraVideoSettings Default(bool recordAudio) => new(
            "1080p", CameraVideoCodec.H264, 1920, 1080, 30, "High", recordAudio, false, "Auto");
    }

    /// <summary>
    /// Pure mapping between persisted camera video defaults, hardware capabilities and the concrete
    /// recorder request. No platform calls: covered by headless unit tests.
    /// </summary>
    public static class CameraVideoSettingsPlanner
    {
        public static readonly IReadOnlyList<string> Resolutions = new[] { "720p", "1080p", "4K" };
        public static readonly IReadOnlyList<int> FrameRates = new[] { 30, 60 };
        public static readonly IReadOnlyList<string> BitrateQualities = new[] { "High", "Medium", "Low" };
        public static readonly IReadOnlyList<string> Orientations = new[] { "Auto", "Portrait", "Landscape" };

        /// <summary>Target height (or width in portrait) of the encoded video, in lines.</summary>
        public static int ShortSide(string? resolution) => resolution?.Trim().ToLowerInvariant() switch
        {
            "720p" => 720,
            "4k" => 2160,
            _ => 1080
        };

        public static string NormalizeResolution(string? value)
        {
            foreach (string tier in Resolutions)
            {
                if (string.Equals(tier, value?.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    return tier;
                }
            }
            return "1080p";
        }

        public static string NormalizeBitrateQuality(string? value)
        {
            foreach (string quality in BitrateQualities)
            {
                if (string.Equals(quality, value?.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    return quality;
                }
            }
            return "High";
        }

        public static string NormalizeOrientation(string? value)
        {
            foreach (string orientation in Orientations)
            {
                if (string.Equals(orientation, value?.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    return orientation;
                }
            }
            return "Auto";
        }

        /// <summary>HEVC is honoured only when the device advertises it; otherwise H.264.</summary>
        public static CameraVideoCodec NormalizeCodec(string? value, bool supportsHevc)
        {
            bool wantsHevc = string.Equals(value?.Trim(), "HEVC", StringComparison.OrdinalIgnoreCase);
            return wantsHevc && supportsHevc ? CameraVideoCodec.Hevc : CameraVideoCodec.H264;
        }

        /// <summary>Picks the requested frame rate when supported, else the highest supported tier.</summary>
        public static int NormalizeFrameRate(int frameRate, IReadOnlyList<int>? supported)
        {
            if (supported == null || supported.Count == 0)
            {
                return frameRate >= 60 ? 60 : 30;
            }

            if (supported.Contains(frameRate))
            {
                return frameRate;
            }

            return supported[supported.Count - 1];
        }

        /// <summary>
        /// Resolves the encoder surface size for a resolution tier while preserving the viewfinder
        /// aspect. The short side matches the tier (720/1080/2160 lines); dimensions stay even for
        /// H.264/HEVC macroblock alignment.
        /// </summary>
        public static (int Width, int Height) ResolveEncodeSize(string resolution, int previewWidth, int previewHeight)
        {
            int shortSide = ShortSide(resolution);
            int w = previewWidth > 0 ? previewWidth : 1920;
            int h = previewHeight > 0 ? previewHeight : 1080;
            double aspect = (double)w / Math.Max(1, h);

            // The tier names the short side (1920x1080 for "1080p", 1080x1920 in portrait); the
            // long side follows the viewfinder aspect so the frame is never stretched.
            double longShortRatio = aspect >= 1.0 ? aspect : 1.0 / aspect;
            int longSide = (int)Math.Round(shortSide * longShortRatio);

            int encW;
            int encH;
            if (w >= h)
            {
                encH = shortSide;
                encW = longSide;
            }
            else
            {
                encW = shortSide;
                encH = longSide;
            }

            encW &= ~1;
            encH &= ~1;
            return (Math.Max(320, encW), Math.Max(240, encH));
        }

        /// <summary>Bits per second for a resolution/frame-rate pair at the chosen quality tier.</summary>
        public static int BitrateBps(int width, int height, int frameRate, string quality)
        {
            double bitsPerPixel = NormalizeBitrateQuality(quality) switch
            {
                "Low" => 0.07,
                "Medium" => 0.12,
                _ => 0.20
            };

            long bps = (long)(Math.Max(1, width) * (long)Math.Max(1, height) * Math.Clamp(frameRate, 1, 240) * bitsPerPixel);
            return (int)Math.Clamp(bps, 1_000_000, 120_000_000);
        }

        /// <summary>
        /// Maps the orientation preference to the MediaMuxer rotation hint. The encoded frame is in
        /// the device's natural orientation, so "Auto" follows the live display rotation; the fixed
        /// modes keep playback upright regardless of how the phone is held.
        /// </summary>
        public static int ResolveRotationHint(string? orientation, int displayRotationDeg)
        {
            int rotation = ((displayRotationDeg % 360) + 360) % 360;
            if (rotation is not (0 or 90 or 180 or 270))
            {
                rotation = 0;
            }

            return NormalizeOrientation(orientation) switch
            {
                "Portrait" => rotation % 180 == 0 ? rotation : 0,
                "Landscape" => rotation is 90 or 270 ? rotation : 90,
                _ => rotation
            };
        }

        /// <summary>Clamps a persisted resolution to a tier the device advertises (nearest at or below).</summary>
        public static string NormalizeSupportedResolution(string? value, IReadOnlyList<string>? supported)
        {
            string requested = NormalizeResolution(value);
            if (supported == null || supported.Count == 0)
            {
                return requested;
            }

            int requestedIndex = IndexOf(Resolutions, requested);
            string? best = null;
            int bestIndex = -1;
            foreach (string tier in supported)
            {
                int idx = IndexOf(Resolutions, NormalizeResolution(tier));
                if (idx <= requestedIndex && idx > bestIndex)
                {
                    best = tier;
                    bestIndex = idx;
                }
            }

            if (best != null)
            {
                return NormalizeResolution(best);
            }

            // Nothing at or below the request: use the smallest supported tier.
            int smallest = int.MaxValue;
            string smallestTier = requested;
            foreach (string tier in supported)
            {
                int idx = IndexOf(Resolutions, NormalizeResolution(tier));
                if (idx >= 0 && idx < smallest)
                {
                    smallest = idx;
                    smallestTier = NormalizeResolution(tier);
                }
            }
            return smallestTier;
        }

        private static int IndexOf(IReadOnlyList<string> list, string value)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i], value, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
            return -1;
        }

        /// <summary>
        /// Produces the recorder request from persisted defaults plus the live capability snapshot.
        /// A null snapshot keeps every persisted value (camera not opened yet) but still resolves
        /// encode dimensions and bitrate from the supplied preview aspect.
        /// </summary>
        public static CameraVideoSettings Build(
            string resolution,
            string codec,
            int frameRate,
            string bitrateQuality,
            string orientation,
            bool recordAudio,
            bool stabilize,
            CameraVideoCapabilities? capabilities,
            int previewWidth,
            int previewHeight)
        {
            string resolvedResolution = capabilities != null && capabilities.SupportedResolutions.Count > 0
                ? NormalizeSupportedResolution(resolution, capabilities.SupportedResolutions)
                : NormalizeResolution(resolution);

            CameraVideoCodec resolvedCodec = NormalizeCodec(codec, capabilities?.SupportsHevc ?? false);
            int resolvedFrameRate = NormalizeFrameRate(frameRate, capabilities?.SupportedFrameRates);
            string resolvedQuality = NormalizeBitrateQuality(bitrateQuality);
            var (width, height) = ResolveEncodeSize(resolvedResolution, previewWidth, previewHeight);
            bool audio = recordAudio && (capabilities?.SupportsAudio ?? true);
            bool stabilizeEnabled = stabilize && (capabilities?.SupportsStabilization ?? false);

            return new CameraVideoSettings(
                resolvedResolution,
                resolvedCodec,
                width,
                height,
                resolvedFrameRate,
                resolvedQuality,
                audio,
                stabilizeEnabled,
                NormalizeOrientation(orientation));
        }
    }
}
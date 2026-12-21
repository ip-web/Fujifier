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
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Fujify.Services.PhotoEditor
{
    public enum RecipeFieldKey
    {
        FilmSimulation,
        DynamicRange,
        DRangePriority,
        GrainEffect,
        GrainSize,
        ColorChromeEffect,
        ColorChromeFxBlue,
        WhiteBalance,
        WbShift,
        WbShiftRed,
        WbShiftBlue,
        Highlight,
        Shadow,
        Color,
        Sharpness,
        HighIsoNr,
        Clarity,
        ExposureCompensation,
        ToneCurve,
        ColorFilter,
        MonochromaticColor,
        CameraMetadata
    }

    public sealed record FujifilmRecipeParseField(
        RecipeFieldKey FieldKey,
        string CanonicalName,
        string ParsedSummary,
        bool WasFuzzyMatched,
        string RawLine);

    public sealed class FujifilmRecipeParseResult
    {
        public bool Success => MatchedFields.Count > 0;
        public RawEditParameters Parameters { get; init; } = new();
        public string? DetectedTitle { get; set; }
        public List<FujifilmRecipeParseField> MatchedFields { get; } = new();
        public List<string> Warnings { get; } = new();
        public List<string> UnrecognizedLines { get; } = new();

        public int SettingsAppliedCount =>
            MatchedFields.Count(f => f.FieldKey != RecipeFieldKey.CameraMetadata);

        public string BuildCompactSummary()
        {
            if (!Success)
            {
                return "No Fujifilm recipe fields detected.";
            }

            var core = MatchedFields
                .Where(f => f.FieldKey != RecipeFieldKey.CameraMetadata)
                .Select(f => $"{f.CanonicalName}: {f.ParsedSummary}")
                .ToList();

            string header = string.IsNullOrWhiteSpace(DetectedTitle)
                ? $"{SettingsAppliedCount} setting(s) detected"
                : $"\"{DetectedTitle}\" — {SettingsAppliedCount} setting(s) detected";

            var sb = new StringBuilder();
            sb.AppendLine(header);
            if (core.Count > 0)
            {
                sb.Append(string.Join("  |  ", core));
            }

            if (Warnings.Count > 0)
            {
                sb.AppendLine();
                sb.Append("Notes: ").Append(string.Join("; ", Warnings));
            }

            if (UnrecognizedLines.Count > 0)
            {
                sb.AppendLine();
                sb.Append("Skipped: ").Append(string.Join(" | ", UnrecognizedLines.Take(3)));
                if (UnrecognizedLines.Count > 3)
                {
                    sb.Append($" (+{UnrecognizedLines.Count - 3} more)");
                }
            }

            return sb.ToString();
        }
    }

    /// <summary>
    /// Fault-tolerant parser for plain-text Fujifilm film recipes copied from blogs, videos,
    /// Fuji X Weekly, Reddit, and personal notes. Handles alternate spellings, punctuation/formatting
    /// variations, combined values, and common typos via normalized token &amp; Damerau-Levenshtein matching.
    /// </summary>
    public static class FujifilmRecipeParser
    {
        private readonly record struct KeyAlias(string Phrase, RecipeFieldKey Key, int MinLength = 2);

        private sealed record FilmAlias(
            string Phrase,
            FilmProfileId ProfileId,
            string DisplayName,
            string? WarningNote = null,
            MonoColorFilter? ImpliedFilter = null);

        private static readonly KeyAlias[] KeyAliases =
        [
            new("film simulation", RecipeFieldKey.FilmSimulation, 4),
            new("film sim", RecipeFieldKey.FilmSimulation, 4),
            new("filmsim", RecipeFieldKey.FilmSimulation, 5),
            new("simulation", RecipeFieldKey.FilmSimulation, 5),
            new("film profile", RecipeFieldKey.FilmSimulation, 5),
            new("film look", RecipeFieldKey.FilmSimulation, 5),
            new("recipe", RecipeFieldKey.FilmSimulation, 5),
            new("film", RecipeFieldKey.FilmSimulation, 4),
            new("sim", RecipeFieldKey.FilmSimulation, 3),

            new("dynamic range priority", RecipeFieldKey.DRangePriority, 6),
            new("d range priority", RecipeFieldKey.DRangePriority, 6),
            new("drange priority", RecipeFieldKey.DRangePriority, 6),
            new("dr priority", RecipeFieldKey.DRangePriority, 5),
            new("dynamic range", RecipeFieldKey.DynamicRange, 4),
            new("dyn range", RecipeFieldKey.DynamicRange, 4),
            new("d range", RecipeFieldKey.DynamicRange, 4),
            new("dr", RecipeFieldKey.DynamicRange, 2),

            new("grain size", RecipeFieldKey.GrainSize, 5),
            new("grain effect size", RecipeFieldKey.GrainSize, 6),
            new("grain effect", RecipeFieldKey.GrainEffect, 4),
            new("film grain", RecipeFieldKey.GrainEffect, 5),
            new("grain roughness", RecipeFieldKey.GrainEffect, 6),
            new("grain", RecipeFieldKey.GrainEffect, 4),

            new("color chrome fx blue", RecipeFieldKey.ColorChromeFxBlue, 6),
            new("colour chrome fx blue", RecipeFieldKey.ColorChromeFxBlue, 6),
            new("color chrome blue", RecipeFieldKey.ColorChromeFxBlue, 6),
            new("colour chrome blue", RecipeFieldKey.ColorChromeFxBlue, 6),
            new("chrome fx blue", RecipeFieldKey.ColorChromeFxBlue, 6),
            new("chrome blue", RecipeFieldKey.ColorChromeFxBlue, 5),
            new("cc fx blue", RecipeFieldKey.ColorChromeFxBlue, 5),
            new("cc blue", RecipeFieldKey.ColorChromeFxBlue, 4),
            new("fx blue", RecipeFieldKey.ColorChromeFxBlue, 4),

            new("color chrome effect", RecipeFieldKey.ColorChromeEffect, 5),
            new("colour chrome effect", RecipeFieldKey.ColorChromeEffect, 5),
            new("color chrome", RecipeFieldKey.ColorChromeEffect, 5),
            new("colour chrome", RecipeFieldKey.ColorChromeEffect, 5),
            new("chrome effect", RecipeFieldKey.ColorChromeEffect, 5),
            new("cce", RecipeFieldKey.ColorChromeEffect, 3),

            new("white balance shift", RecipeFieldKey.WbShift, 5),
            new("wb shift red", RecipeFieldKey.WbShiftRed, 5),
            new("wb shift blue", RecipeFieldKey.WbShiftBlue, 5),
            new("wb shift", RecipeFieldKey.WbShift, 4),
            new("color shift", RecipeFieldKey.WbShift, 5),
            new("colour shift", RecipeFieldKey.WbShift, 5),
            new("red shift", RecipeFieldKey.WbShiftRed, 5),
            new("blue shift", RecipeFieldKey.WbShiftBlue, 5),
            new("white balance", RecipeFieldKey.WhiteBalance, 4),
            new("white bal", RecipeFieldKey.WhiteBalance, 5),
            new("color temperature", RecipeFieldKey.WhiteBalance, 6),
            new("temperature", RecipeFieldKey.WhiteBalance, 5),
            new("kelvin", RecipeFieldKey.WhiteBalance, 4),
            new("wb", RecipeFieldKey.WhiteBalance, 2),

            new("highlight tone", RecipeFieldKey.Highlight, 5),
            new("highlights tone", RecipeFieldKey.Highlight, 5),
            new("highlights", RecipeFieldKey.Highlight, 4),
            new("highlight", RecipeFieldKey.Highlight, 4),
            new("h tone", RecipeFieldKey.Highlight, 4),
            new("htone", RecipeFieldKey.Highlight, 4),

            new("shadow tone", RecipeFieldKey.Shadow, 5),
            new("shadows tone", RecipeFieldKey.Shadow, 5),
            new("shadows", RecipeFieldKey.Shadow, 4),
            new("shadow", RecipeFieldKey.Shadow, 4),
            new("s tone", RecipeFieldKey.Shadow, 4),
            new("stone", RecipeFieldKey.Shadow, 5),

            new("tone curve", RecipeFieldKey.ToneCurve, 5),
            new("highlight shadow", RecipeFieldKey.ToneCurve, 6),
            new("tone", RecipeFieldKey.ToneCurve, 4),

            new("color", RecipeFieldKey.Color, 4),
            new("colour", RecipeFieldKey.Color, 4),
            new("saturation", RecipeFieldKey.Color, 4),
            new("chrome saturation", RecipeFieldKey.Color, 6),
            new("chroma", RecipeFieldKey.Color, 4),

            new("sharpness", RecipeFieldKey.Sharpness, 4),
            new("sharpening", RecipeFieldKey.Sharpness, 5),
            new("sharp", RecipeFieldKey.Sharpness, 4),

            new("high iso noise reduction", RecipeFieldKey.HighIsoNr, 5),
            new("high iso nr", RecipeFieldKey.HighIsoNr, 5),
            new("noise reduction", RecipeFieldKey.HighIsoNr, 5),
            new("iso nr", RecipeFieldKey.HighIsoNr, 4),
            new("nr", RecipeFieldKey.HighIsoNr, 2),

            new("clarity", RecipeFieldKey.Clarity, 4),

            new("exposure compensation", RecipeFieldKey.ExposureCompensation, 5),
            new("exp compensation", RecipeFieldKey.ExposureCompensation, 5),
            new("exp comp", RecipeFieldKey.ExposureCompensation, 5),
            new("exposure", RecipeFieldKey.ExposureCompensation, 4),
            new("ev", RecipeFieldKey.ExposureCompensation, 2),

            new("color filter", RecipeFieldKey.ColorFilter, 5),
            new("colour filter", RecipeFieldKey.ColorFilter, 5),
            new("acros filter", RecipeFieldKey.ColorFilter, 5),
            new("mono filter", RecipeFieldKey.ColorFilter, 5),
            new("filter", RecipeFieldKey.ColorFilter, 5),

            new("monochromatic color", RecipeFieldKey.MonochromaticColor, 6),
            new("monochromatic colour", RecipeFieldKey.MonochromaticColor, 6),
            new("mono color", RecipeFieldKey.MonochromaticColor, 5),

            new("iso", RecipeFieldKey.CameraMetadata, 3),
            new("camera", RecipeFieldKey.CameraMetadata, 4),
            new("sensor", RecipeFieldKey.CameraMetadata, 4),
            new("shutter", RecipeFieldKey.CameraMetadata, 5),
            new("aperture", RecipeFieldKey.CameraMetadata, 5),
            new("lens", RecipeFieldKey.CameraMetadata, 4),
            new("metering", RecipeFieldKey.CameraMetadata, 5),
            new("color space", RecipeFieldKey.CameraMetadata, 6),
            new("author", RecipeFieldKey.CameraMetadata, 5),
            new("creator", RecipeFieldKey.CameraMetadata, 5)
        ];

        private static readonly FilmAlias[] FilmAliases =
        [
            new("eterna bleach bypass", FilmProfileId.EternaBleachBypass, "ETERNA Bleach Bypass"),
            new("bleach bypass", FilmProfileId.EternaBleachBypass, "ETERNA Bleach Bypass"),
            new("eterna bb", FilmProfileId.EternaBleachBypass, "ETERNA Bleach Bypass"),
            new("eterna / cinema", FilmProfileId.Eterna, "ETERNA / Cinema"),
            new("eterna cinema", FilmProfileId.Eterna, "ETERNA / Cinema"),
            new("eterna", FilmProfileId.Eterna, "ETERNA / Cinema"),
            new("cinema", FilmProfileId.Eterna, "ETERNA / Cinema"),

            new("reala ace", FilmProfileId.RealaAce, "REALA ACE"),
            new("reala", FilmProfileId.RealaAce, "REALA ACE"),

            new("classic negative", FilmProfileId.ClassicNegative, "CLASSIC Neg."),
            new("classic neg", FilmProfileId.ClassicNegative, "CLASSIC Neg."),
            new("classic chrome", FilmProfileId.ClassicChrome, "CLASSIC CHROME"),
            new("nostalgic negative", FilmProfileId.ClassicNegative, "CLASSIC Neg.",
                "Nostalgic Neg. approximated with CLASSIC Neg. (no separate Nostalgic Neg. LUT installed)."),
            new("nostalgic neg", FilmProfileId.ClassicNegative, "CLASSIC Neg.",
                "Nostalgic Neg. approximated with CLASSIC Neg. (no separate Nostalgic Neg. LUT installed)."),

            new("pro neg std", FilmProfileId.ProNegStd, "PRO Neg. Std"),
            new("pro neg standard", FilmProfileId.ProNegStd, "PRO Neg. Std"),
            new("pro negative standard", FilmProfileId.ProNegStd, "PRO Neg. Std"),
            new("pro neg hi", FilmProfileId.ProNegStd, "PRO Neg. Std",
                "PRO Neg. Hi approximated with PRO Neg. Std (no separate PRO Neg. Hi LUT installed)."),
            new("pro neg high", FilmProfileId.ProNegStd, "PRO Neg. Std",
                "PRO Neg. Hi approximated with PRO Neg. Std (no separate PRO Neg. Hi LUT installed)."),
            new("pro negative high", FilmProfileId.ProNegStd, "PRO Neg. Std",
                "PRO Neg. Hi approximated with PRO Neg. Std (no separate PRO Neg. Hi LUT installed)."),

            new("provia / standard", FilmProfileId.Provia, "PROVIA / Standard"),
            new("provia standard", FilmProfileId.Provia, "PROVIA / Standard"),
            new("provia", FilmProfileId.Provia, "PROVIA / Standard"),
            new("standard", FilmProfileId.Provia, "PROVIA / Standard"),

            new("velvia / vivid", FilmProfileId.Velvia, "Velvia / Vivid"),
            new("velvia vivid", FilmProfileId.Velvia, "Velvia / Vivid"),
            new("velvia", FilmProfileId.Velvia, "Velvia / Vivid"),
            new("vivid", FilmProfileId.Velvia, "Velvia / Vivid"),

            new("astia / soft", FilmProfileId.Astia, "ASTIA / Soft"),
            new("astia soft", FilmProfileId.Astia, "ASTIA / Soft"),
            new("astia", FilmProfileId.Astia, "ASTIA / Soft"),
            new("soft", FilmProfileId.Astia, "ASTIA / Soft"),

            new("acros", FilmProfileId.Acros, "ACROS"),
            new("monochrome", FilmProfileId.Acros, "ACROS", "Monochrome mapped to ACROS."),
            new("black and white", FilmProfileId.Acros, "ACROS", "Black & White mapped to ACROS."),
            new("black white", FilmProfileId.Acros, "ACROS", "Black & White mapped to ACROS."),
            new("b&w", FilmProfileId.Acros, "ACROS", "B&W mapped to ACROS."),
            new("bw", FilmProfileId.Acros, "ACROS", "B&W mapped to ACROS."),
            new("sepia", FilmProfileId.Acros, "ACROS", "Sepia mapped to ACROS."),

            new("f-log2", FilmProfileId.FLog2Flat, "F-Log2 Flat"),
            new("flog2", FilmProfileId.FLog2Flat, "F-Log2 Flat"),
            new("neutral", FilmProfileId.Neutral, "Neutral")
        ];

        private static readonly Dictionary<string, FilmAlias> ShortFilmCodes = new(StringComparer.OrdinalIgnoreCase)
        {
            ["std"] = new("std", FilmProfileId.Provia, "PROVIA / Standard"),
            ["v"] = new("v", FilmProfileId.Velvia, "Velvia / Vivid"),
            ["s"] = new("s", FilmProfileId.Astia, "ASTIA / Soft"),
            ["cc"] = new("cc", FilmProfileId.ClassicChrome, "CLASSIC CHROME"),
            ["nc"] = new("nc", FilmProfileId.ClassicNegative, "CLASSIC Neg."),
            ["nn"] = new("nn", FilmProfileId.ClassicNegative, "CLASSIC Neg.",
                "Nostalgic Neg. (NN) approximated with CLASSIC Neg."),
            ["ns"] = new("ns", FilmProfileId.ProNegStd, "PRO Neg. Std"),
            ["nh"] = new("nh", FilmProfileId.ProNegStd, "PRO Neg. Std",
                "PRO Neg. Hi (NH) approximated with PRO Neg. Std."),
            ["e"] = new("e", FilmProfileId.Eterna, "ETERNA / Cinema"),
            ["eb"] = new("eb", FilmProfileId.EternaBleachBypass, "ETERNA Bleach Bypass"),
            ["ra"] = new("ra", FilmProfileId.RealaAce, "REALA ACE"),
            ["a"] = new("a", FilmProfileId.Acros, "ACROS"),
            ["aye"] = new("aye", FilmProfileId.Acros, "ACROS", ImpliedFilter: MonoColorFilter.Yellow),
            ["ar"] = new("ar", FilmProfileId.Acros, "ACROS", ImpliedFilter: MonoColorFilter.Red),
            ["ag"] = new("ag", FilmProfileId.Acros, "ACROS", ImpliedFilter: MonoColorFilter.Green),
            ["ye"] = new("ye", FilmProfileId.Acros, "ACROS", ImpliedFilter: MonoColorFilter.Yellow),
        };

        private static readonly Regex FractionRangeRegex = new(
            @"([+-]?\s*\d+(?:\s+\d+\s*/\s*\d+|\s*/\s*\d+|(?:[.,]\d+)?))\s*(?:to|~|-+|–)\s*([+-]?\s*\d+(?:\s+\d+\s*/\s*\d+|\s*/\s*\d+|(?:[.,]\d+)?))",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex MixedFractionRegex = new(
            @"([+-]?)\s*(\d+)\s+(\d+)\s*/\s*(\d+)",
            RegexOptions.Compiled);

        private static readonly Regex SimpleFractionRegex = new(
            @"([+-]?)\s*(\d+)\s*/\s*(\d+)",
            RegexOptions.Compiled);

        private static readonly Regex DecimalNumberRegex = new(
            @"([+-]?\s*(?:\d+(?:[.,]\d+)?|[.,]\d+))",
            RegexOptions.Compiled);

        private static readonly Regex KelvinRegex = new(
            @"\b(\d{4,5})\s*k\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex BareKelvinRegex = new(
            @"\b([2-9]\d{3}|10000)\b",
            RegexOptions.Compiled);

        public static FujifilmRecipeParseResult Parse(string? text, RawEditParameters? preservePhotoContextFrom = null)
        {
            var parameters = CreateCleanRecipeBase(preservePhotoContextFrom);
            var result = new FujifilmRecipeParseResult { Parameters = parameters };

            if (string.IsNullOrWhiteSpace(text))
            {
                return result;
            }

            bool seenAnyField = false;
            var lines = SplitIntoLogicalSegments(text);

            foreach (string rawLine in lines)
            {
                string cleaned = CleanLinePrefix(rawLine);
                if (string.IsNullOrWhiteSpace(cleaned)) continue;

                // Ignore URL lines / pure divider bars
                if (IsIgnoredLine(cleaned)) continue;

                if (TryExtractKeyValue(cleaned, out var keyMatch, out string valueText))
                {
                    seenAnyField = true;
                    ApplyParsedField(keyMatch.Key, keyMatch.WasFuzzy, valueText, rawLine.Trim(), result);
                }
                else if (TryParseStandaloneLine(cleaned, rawLine.Trim(), result))
                {
                    seenAnyField = true;
                }
                else
                {
                    // Before discarding as unrecognized, see if a leading non-URL line is a recipe title
                    if (!seenAnyField && string.IsNullOrWhiteSpace(result.DetectedTitle) && LooksLikeRecipeTitle(cleaned))
                    {
                        result.DetectedTitle = cleaned.Trim('#', '*', '"', '\'', ' ').Trim();
                    }
                    else
                    {
                        result.UnrecognizedLines.Add(cleaned);
                    }
                }
            }

            // If title ended up empty, don't fail; callers can synthesize from FilmProfile
            if (result.Warnings.Count > 1)
            {
                var distinctWarnings = result.Warnings.Distinct(StringComparer.Ordinal).ToList();
                result.Warnings.Clear();
                result.Warnings.AddRange(distinctWarnings);
            }

            return result;
        }

        private static RawEditParameters CreateCleanRecipeBase(RawEditParameters? context)
        {
            var p = new RawEditParameters();
            if (context == null) return p;

            // Preserve target photo optics, rotation & crop so pasting a recipe look doesn't undo framing
            p.LensCorrectionMode = context.LensCorrectionMode;
            p.LensProfileMaker = context.LensProfileMaker;
            p.LensProfileModel = context.LensProfileModel;
            p.LensCropFactor = context.LensCropFactor;
            p.LensFocalLengthMm = context.LensFocalLengthMm;
            p.LensAperture = context.LensAperture;
            p.LensFixDistortion = context.LensFixDistortion;
            p.LensDistortionAmount = context.LensDistortionAmount;
            p.LensFixChromaticAberration = context.LensFixChromaticAberration;
            p.LensFixVignetting = context.LensFixVignetting;
            p.LensVignetteAmount = context.LensVignetteAmount;
            p.LensManualDistortion = context.LensManualDistortion;
            p.LensManualCaRed = context.LensManualCaRed;
            p.LensManualCaBlue = context.LensManualCaBlue;
            p.LensManualVignette = context.LensManualVignette;
            p.LensConstrainCrop = context.LensConstrainCrop;

            p.Rotation90Steps = context.Rotation90Steps;
            p.FlipHorizontal = context.FlipHorizontal;
            p.FlipVertical = context.FlipVertical;
            p.StraightenAngleDeg = context.StraightenAngleDeg;
            p.CropLeft = context.CropLeft;
            p.CropTop = context.CropTop;
            p.CropWidth = context.CropWidth;
            p.CropHeight = context.CropHeight;
            p.CropAspectPreset = context.CropAspectPreset;
            p.CropCustomWidthRatio = context.CropCustomWidthRatio;
            p.CropCustomHeightRatio = context.CropCustomHeightRatio;
            p.CropAspectPortrait = context.CropAspectPortrait;
            return p;
        }

        private static List<string> SplitIntoLogicalSegments(string text)
        {
            string normalized = NormalizeUnicodeSymbols(text);
            var segments = new List<string>();
            string[] rawLines = normalized.Split(["\r\n", "\n", "\r"], StringSplitOptions.RemoveEmptyEntries);

            foreach (string line in rawLines)
            {
                string trimmed = line.Trim();
                if (string.IsNullOrWhiteSpace(trimmed)) continue;

                // Markdown table row: "| Key | Value |" -> treat 2-column row as "Key: Value"
                if (trimmed.Contains('|'))
                {
                    var pipeParts = trimmed.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                    if (pipeParts.Length == 2 &&
                        !pipeParts[0].Contains(':') &&
                        !pipeParts[1].Contains(':') &&
                        !AllDashesOrColons(pipeParts[0]) &&
                        !AllDashesOrColons(pipeParts[1]))
                    {
                        segments.Add($"{pipeParts[0]}: {pipeParts[1]}");
                        continue;
                    }
                    if (pipeParts.Length > 1 && pipeParts.All(part => part.Contains(':') || part.Contains('=')))
                    {
                        segments.AddRange(pipeParts);
                        continue;
                    }
                }

                // Semicolon-separated pairs on one line, e.g. "Highlight: -1; Shadow: -0.5"
                if (trimmed.Contains(';'))
                {
                    var semiParts = trimmed.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                    if (semiParts.Length > 1 && semiParts.Count(p => p.Contains(':') || p.Contains('=')) >= 2)
                    {
                        segments.AddRange(semiParts);
                        continue;
                    }
                }

                segments.Add(trimmed);
            }

            return segments;
        }

        private static string NormalizeUnicodeSymbols(string input)
        {
            var sb = new StringBuilder(input.Length);
            foreach (char ch in input)
            {
                switch (ch)
                {
                    case '\u2212': // MINUS SIGN
                    case '\u2013': // EN DASH
                    case '\u2014': // EM DASH
                    case '\u2012': // FIGURE DASH
                    case '\uFE63': // SMALL HYPHEN-MINUS
                    case '\uFF0D': // FULLWIDTH HYPHEN-MINUS
                        sb.Append('-');
                        break;
                    case '\u00A0': // NBSP
                    case '\u202F':
                    case '\t':
                        sb.Append(' ');
                        break;
                    case '\u200B': // ZWSP
                    case '\uFEFF':
                        break;
                    case '\u2018':
                    case '\u2019':
                        sb.Append('\'');
                        break;
                    case '\u201C':
                    case '\u201D':
                        sb.Append('"');
                        break;
                    case '\uFF1A': // FULLWIDTH COLON
                        sb.Append(':');
                        break;
                    default:
                        sb.Append(ch);
                        break;
                }
            }
            return sb.ToString();
        }

        private static string CleanLinePrefix(string line)
        {
            string s = line.Trim();
            // Strip leading markdown bullets or checkboxes (- [ ] , - , * , • , ▪ )
            s = Regex.Replace(s, @"^(?:\[[ xX]?\]\s*|[-*•▪▸►➤]+\s+)", string.Empty);
            // Strip leading numbered list item ("1. Film Simulation: ...") while avoiding numeric values
            s = Regex.Replace(s, @"^\d{1,2}[.)]\s+(?=[A-Za-z])", string.Empty);
            // Strip markdown emphasis tokens
            s = s.Replace("**", string.Empty).Replace("__", string.Empty).Replace("`", string.Empty);
            return Regex.Replace(s, @"\s{2,}", " ").Trim();
        }

        private static bool AllDashesOrColons(string text)
        {
            foreach (char c in text)
            {
                if (c != '-' && c != ':' && c != '=' && !char.IsWhiteSpace(c)) return false;
            }
            return true;
        }

        private static bool IsIgnoredLine(string s)
        {
            if (AllDashesOrColons(s)) return true;
            if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                s.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            return false;
        }

        private static bool LooksLikeRecipeTitle(string s)
        {
            if (s.Length is < 2 or > 80) return false;
            if (s.Contains(':') && s.IndexOf(':') < s.Length - 1) return false;
            return s.Any(char.IsLetter);
        }

        private static bool TryExtractKeyValue(
            string line,
            out (RecipeFieldKey Key, bool WasFuzzy) matchedKey,
            out string valueText)
        {
            matchedKey = default;
            valueText = string.Empty;

            // 1. Standard delimiters: ":" or "=" or " - " (spaced hyphen when left matches known key)
            int colonIdx = line.IndexOf(':');
            int eqIdx = line.IndexOf('=');
            int delimIdx = -1;
            if (colonIdx > 0 && (eqIdx < 0 || colonIdx < eqIdx))
            {
                delimIdx = colonIdx;
            }
            else if (eqIdx > 0)
            {
                delimIdx = eqIdx;
            }

            if (delimIdx > 0)
            {
                string left = line[..delimIdx].Trim();
                string right = line[(delimIdx + 1)..].Trim();
                if (TryMatchKey(left, out matchedKey))
                {
                    valueText = right;
                    return true;
                }
            }

            // 2. Spaced dash separator ("Film Simulation - Reala Ace")
            int dashIdx = line.IndexOf(" - ", StringComparison.Ordinal);
            if (dashIdx > 1)
            {
                string left = line[..dashIdx].Trim();
                string right = line[(dashIdx + 3)..].Trim();
                if (TryMatchKey(left, out matchedKey))
                {
                    valueText = right;
                    return true;
                }
            }

            // 3. No punctuation delimiter: split by words from 4 words down to 1 word and test prefix match
            var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length >= 2)
            {
                int maxPrefixWords = Math.Min(4, words.Length - 1);
                // Prefer longest matching prefix first ("Color Chrome FX Blue" over "Color")
                for (int count = maxPrefixWords; count >= 1; count--)
                {
                    string candidateKey = string.Join(' ', words.Take(count));
                    string candidateValue = string.Join(' ', words.Skip(count));
                    if (string.IsNullOrWhiteSpace(candidateValue)) continue;

                    // Require exact or strict typo match when delimiter is missing
                    if (TryMatchKey(candidateKey, out matchedKey, allowLooseTwoCharMatch: false) &&
                        (!matchedKey.WasFuzzy || NormalizeCompact(candidateKey).Length >= 5))
                    {
                        valueText = candidateValue;
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool TryMatchKey(
            string rawKey,
            out (RecipeFieldKey Key, bool WasFuzzy) result,
            bool allowLooseTwoCharMatch = true)
        {
            result = default;
            // Strip parenthetical hints from keys like "Highlight (H-Tone)" or "High ISO NR (Noise Reduction)"
            string cleaned = Regex.Replace(rawKey, @"\([^)]*\)", string.Empty).Trim();
            string compact = NormalizeCompact(cleaned);
            if (string.IsNullOrEmpty(compact)) return false;

            // Exact normalized alias hit
            foreach (var alias in KeyAliases)
            {
                string aliasCompact = NormalizeCompact(alias.Phrase);
                if (string.Equals(compact, aliasCompact, StringComparison.Ordinal))
                {
                    result = (alias.Key, false);
                    return true;
                }
            }

            // Word-wise or compact fuzzy hit
            if (!allowLooseTwoCharMatch && compact.Length < 4)
            {
                return false;
            }

            int bestScore = int.MaxValue;
            int secondBestScore = int.MaxValue;
            RecipeFieldKey bestKey = default;
            int bestLenDiff = int.MaxValue;

            foreach (var alias in KeyAliases)
            {
                string aliasCompact = NormalizeCompact(alias.Phrase);
                if (aliasCompact.Length < alias.MinLength || compact.Length < 4) continue;

                int maxDist = MaxAllowedDistance(Math.Max(compact.Length, aliasCompact.Length));
                if (maxDist == 0) continue;

                if (Math.Abs(compact.Length - aliasCompact.Length) > maxDist + 1) continue;

                int dist = DamerauLevenshtein(compact, aliasCompact);
                if (dist > maxDist) continue;

                int lenDiff = Math.Abs(compact.Length - aliasCompact.Length);
                if (dist < bestScore || (dist == bestScore && lenDiff < bestLenDiff))
                {
                    if (dist < bestScore && bestKey != alias.Key)
                    {
                        secondBestScore = bestScore;
                    }
                    bestScore = dist;
                    bestKey = alias.Key;
                    bestLenDiff = lenDiff;
                }
                else if (alias.Key != bestKey && dist < secondBestScore)
                {
                    secondBestScore = dist;
                }
            }

            if (bestScore != int.MaxValue && bestScore < secondBestScore)
            {
                result = (bestKey, true);
                return true;
            }

            // Phonetic + deduplicated-letter fallback (handles e.g. "Clor Chrom Efekt", "Realla")
            string compactPhonetic = NormalizePhonetic(compact);
            bestScore = int.MaxValue;
            secondBestScore = int.MaxValue;
            bestLenDiff = int.MaxValue;
            foreach (var alias in KeyAliases)
            {
                string aliasPhonetic = NormalizePhonetic(NormalizeCompact(alias.Phrase));
                if (aliasPhonetic.Length < Math.Max(4, alias.MinLength) || compactPhonetic.Length < 4) continue;

                int maxDist = MaxAllowedDistance(Math.Max(compactPhonetic.Length, aliasPhonetic.Length));
                if (Math.Abs(compactPhonetic.Length - aliasPhonetic.Length) > maxDist + 1) continue;

                int dist = DamerauLevenshtein(compactPhonetic, aliasPhonetic);
                if (dist > maxDist) continue;

                int lenDiff = Math.Abs(compactPhonetic.Length - aliasPhonetic.Length);
                if (dist < bestScore || (dist == bestScore && lenDiff < bestLenDiff))
                {
                    if (dist < bestScore && bestKey != alias.Key)
                    {
                        secondBestScore = bestScore;
                    }
                    bestScore = dist;
                    bestKey = alias.Key;
                    bestLenDiff = lenDiff;
                }
                else if (alias.Key != bestKey && dist < secondBestScore)
                {
                    secondBestScore = dist;
                }
            }

            if (bestScore != int.MaxValue && bestScore < secondBestScore)
            {
                result = (bestKey, true);
                return true;
            }

            return false;
        }

        private static bool TryParseStandaloneLine(string line, string rawLine, FujifilmRecipeParseResult result)
        {
            // Standalone Dynamic Range line like "DR400" / "DR200"
            if (Regex.IsMatch(line, @"^DR\s*[-]?\s*(100|200|400)%?$", RegexOptions.IgnoreCase))
            {
                ApplyDynamicRange(line, false, rawLine, result);
                return true;
            }

            // Standalone WB Shift line like "R: +2 B: -3" / "+2 Red, -1 Blue" / "R+2 B-4"
            if (TryParseWbShiftTokens(line, out int r, out int b, allowPositionalFallback: false))
            {
                result.Parameters.WbShiftRed = r;
                result.Parameters.WbShiftBlue = b;
                result.MatchedFields.Add(new FujifilmRecipeParseField(
                    RecipeFieldKey.WbShift,
                    "WB Shift",
                    FormatWbShift(r, b),
                    false,
                    rawLine));
                return true;
            }

            // Standalone Kelvin line like "5500K" or "5500K, R:-1 B:-1"
            var kelvinMatch = KelvinRegex.Match(line);
            if (kelvinMatch.Success && int.TryParse(kelvinMatch.Groups[1].Value, out int k) && k is >= 2000 and <= 10000)
            {
                ApplyWhiteBalance(line, false, rawLine, result);
                return true;
            }

            // Standalone exact Film Simulation line (e.g. "Reala Ace" or "Classic Chrome")
            if (TryParseFilmSimulation(line, out var filmId, out string display, out var filter, out string? note, out bool wasFuzzy) &&
                !wasFuzzy)
            {
                RecordFilmSimulation(filmId, display, filter, note, false, rawLine, result);
                return true;
            }

            return false;
        }

        private static void ApplyParsedField(
            RecipeFieldKey key,
            bool keyWasFuzzy,
            string valueText,
            string rawLine,
            FujifilmRecipeParseResult result)
        {
            switch (key)
            {
                case RecipeFieldKey.FilmSimulation:
                    if (TryParseFilmSimulation(valueText, out var filmId, out string display, out var filter, out string? note, out bool valFuzzy))
                    {
                        RecordFilmSimulation(filmId, display, filter, note, keyWasFuzzy || valFuzzy, rawLine, result);
                    }
                    else
                    {
                        result.Warnings.Add($"Could not recognize film simulation '{valueText}'.");
                    }
                    break;

                case RecipeFieldKey.ColorFilter:
                    if (TryExtractMonoFilter(valueText, out var explicitFilter, allowBareNames: true))
                    {
                        result.Parameters.MonoFilter = explicitFilter;
                        result.MatchedFields.Add(new FujifilmRecipeParseField(
                            RecipeFieldKey.ColorFilter,
                            "Filter",
                            explicitFilter.ToString(),
                            keyWasFuzzy,
                            rawLine));
                    }
                    break;

                case RecipeFieldKey.DynamicRange:
                    ApplyDynamicRange(valueText, keyWasFuzzy, rawLine, result);
                    break;

                case RecipeFieldKey.DRangePriority:
                    ApplyDynamicRangePriority(valueText, keyWasFuzzy, rawLine, result);
                    break;

                case RecipeFieldKey.GrainEffect:
                    ApplyGrainEffect(valueText, keyWasFuzzy, rawLine, result);
                    break;

                case RecipeFieldKey.GrainSize:
                    ApplyGrainSize(valueText, keyWasFuzzy, rawLine, result);
                    break;

                case RecipeFieldKey.ColorChromeEffect:
                    if (TryParseStrength(valueText, out var cc, out bool ccFuzzy))
                    {
                        result.Parameters.ColorChrome = cc;
                        result.MatchedFields.Add(new FujifilmRecipeParseField(
                            RecipeFieldKey.ColorChromeEffect,
                            "Color Chrome",
                            cc.ToString(),
                            keyWasFuzzy || ccFuzzy,
                            rawLine));
                    }
                    else
                    {
                        result.Warnings.Add($"Unrecognized Color Chrome value '{valueText}'.");
                    }
                    break;

                case RecipeFieldKey.ColorChromeFxBlue:
                    if (TryParseStrength(valueText, out var ccb, out bool ccbFuzzy))
                    {
                        result.Parameters.ColorChromeBlue = ccb;
                        result.MatchedFields.Add(new FujifilmRecipeParseField(
                            RecipeFieldKey.ColorChromeFxBlue,
                            "FX Blue",
                            ccb.ToString(),
                            keyWasFuzzy || ccbFuzzy,
                            rawLine));
                    }
                    else
                    {
                        result.Warnings.Add($"Unrecognized Color Chrome FX Blue value '{valueText}'.");
                    }
                    break;

                case RecipeFieldKey.WhiteBalance:
                    ApplyWhiteBalance(valueText, keyWasFuzzy, rawLine, result);
                    break;

                case RecipeFieldKey.WbShift:
                    if (TryParseWbShiftTokens(valueText, out int r, out int b, allowPositionalFallback: true))
                    {
                        result.Parameters.WbShiftRed = r;
                        result.Parameters.WbShiftBlue = b;
                        result.MatchedFields.Add(new FujifilmRecipeParseField(
                            RecipeFieldKey.WbShift,
                            "WB Shift",
                            FormatWbShift(r, b),
                            keyWasFuzzy,
                            rawLine));
                    }
                    else
                    {
                        result.Warnings.Add($"Unrecognized WB Shift value '{valueText}'.");
                    }
                    break;

                case RecipeFieldKey.WbShiftRed:
                    if (TryParseFujifilmNumber(valueText, out float rVal))
                    {
                        int clampedR = Math.Clamp((int)MathF.Round(rVal), -9, 9);
                        result.Parameters.WbShiftRed = clampedR;
                        result.MatchedFields.Add(new FujifilmRecipeParseField(
                            RecipeFieldKey.WbShiftRed,
                            "WB Red",
                            $"{clampedR:+0;-0;0}",
                            keyWasFuzzy,
                            rawLine));
                    }
                    break;

                case RecipeFieldKey.WbShiftBlue:
                    if (TryParseFujifilmNumber(valueText, out float bVal))
                    {
                        int clampedB = Math.Clamp((int)MathF.Round(bVal), -9, 9);
                        result.Parameters.WbShiftBlue = clampedB;
                        result.MatchedFields.Add(new FujifilmRecipeParseField(
                            RecipeFieldKey.WbShiftBlue,
                            "WB Blue",
                            $"{clampedB:+0;-0;0}",
                            keyWasFuzzy,
                            rawLine));
                    }
                    break;

                case RecipeFieldKey.Highlight:
                    if (TryParseFujifilmNumber(valueText, out float hi))
                    {
                        ApplyHighlightStep(hi, keyWasFuzzy, rawLine, result);
                    }
                    else
                    {
                        result.Warnings.Add($"Unrecognized Highlight value '{valueText}'.");
                    }
                    break;

                case RecipeFieldKey.Shadow:
                    if (TryParseFujifilmNumber(valueText, out float sh))
                    {
                        ApplyShadowStep(sh, keyWasFuzzy, rawLine, result);
                    }
                    else
                    {
                        result.Warnings.Add($"Unrecognized Shadow value '{valueText}'.");
                    }
                    break;

                case RecipeFieldKey.ToneCurve:
                    ApplyToneCurveShorthand(valueText, keyWasFuzzy, rawLine, result);
                    break;

                case RecipeFieldKey.Color:
                    if (TryParseFujifilmNumber(valueText, out float col))
                    {
                        int stepped = Math.Clamp((int)MathF.Round(col), -4, 4);
                        result.Parameters.Saturation = stepped * 12.5f;
                        result.MatchedFields.Add(new FujifilmRecipeParseField(
                            RecipeFieldKey.Color,
                            "Color",
                            $"{stepped:+0;-0;0}",
                            keyWasFuzzy,
                            rawLine));
                    }
                    else
                    {
                        result.Warnings.Add($"Unrecognized Color value '{valueText}'.");
                    }
                    break;

                case RecipeFieldKey.Sharpness:
                    if (TryParseFujifilmNumber(valueText, out float sharp))
                    {
                        int stepped = Math.Clamp((int)MathF.Round(sharp), -4, 4);
                        result.Parameters.Sharpness = stepped > 0 ? stepped * 20f : 0f;
                        result.MatchedFields.Add(new FujifilmRecipeParseField(
                            RecipeFieldKey.Sharpness,
                            "Sharpness",
                            stepped < 0 ? $"{stepped:+0;-0;0} (0% sharpen)" : $"{stepped:+0;-0;0}",
                            keyWasFuzzy,
                            rawLine));
                    }
                    else
                    {
                        result.Warnings.Add($"Unrecognized Sharpness value '{valueText}'.");
                    }
                    break;

                case RecipeFieldKey.HighIsoNr:
                    if (TryParseFujifilmNumber(valueText, out float nr))
                    {
                        int stepped = Math.Clamp((int)MathF.Round(nr), -4, 4);
                        result.Parameters.NoiseReduction = stepped > 0 ? stepped * 20f : 0f;
                        result.MatchedFields.Add(new FujifilmRecipeParseField(
                            RecipeFieldKey.HighIsoNr,
                            "High ISO NR",
                            stepped < 0 ? $"{stepped:+0;-0;0} (0% NR)" : $"{stepped:+0;-0;0}",
                            keyWasFuzzy,
                            rawLine));
                    }
                    else
                    {
                        result.Warnings.Add($"Unrecognized High ISO NR value '{valueText}'.");
                    }
                    break;

                case RecipeFieldKey.Clarity:
                    if (TryParseFujifilmNumber(valueText, out float cl))
                    {
                        int stepped = Math.Clamp((int)MathF.Round(cl), -5, 5);
                        result.Parameters.Clarity = stepped * 15f;
                        result.MatchedFields.Add(new FujifilmRecipeParseField(
                            RecipeFieldKey.Clarity,
                            "Clarity",
                            $"{stepped:+0;-0;0}",
                            keyWasFuzzy,
                            rawLine));
                    }
                    else
                    {
                        result.Warnings.Add($"Unrecognized Clarity value '{valueText}'.");
                    }
                    break;

                case RecipeFieldKey.ExposureCompensation:
                    if (TryParseFujifilmNumber(valueText, out float ev))
                    {
                        float clamped = Math.Clamp(ev, -5f, 5f);
                        result.Parameters.ExposureEv = clamped;
                        result.MatchedFields.Add(new FujifilmRecipeParseField(
                            RecipeFieldKey.ExposureCompensation,
                            "Exposure",
                            $"{clamped:+0.00;-0.00;0.00} EV",
                            keyWasFuzzy,
                            rawLine));
                    }
                    else
                    {
                        result.Warnings.Add($"Unrecognized Exposure Compensation value '{valueText}'.");
                    }
                    break;

                case RecipeFieldKey.MonochromaticColor:
                    result.MatchedFields.Add(new FujifilmRecipeParseField(
                        RecipeFieldKey.CameraMetadata,
                        "Monochromatic Color",
                        valueText,
                        keyWasFuzzy,
                        rawLine));
                    break;

                case RecipeFieldKey.CameraMetadata:
                    result.MatchedFields.Add(new FujifilmRecipeParseField(
                        RecipeFieldKey.CameraMetadata,
                        "Info",
                        valueText,
                        keyWasFuzzy,
                        rawLine));
                    break;
            }
        }

        private static void RecordFilmSimulation(
            FilmProfileId id,
            string display,
            MonoColorFilter? filter,
            string? note,
            bool wasFuzzy,
            string rawLine,
            FujifilmRecipeParseResult result)
        {
            result.Parameters.FilmProfile = id;
            if (filter.HasValue)
            {
                result.Parameters.MonoFilter = filter.Value;
            }

            if (!string.IsNullOrWhiteSpace(note))
            {
                result.Warnings.Add(note);
            }

            string summary = filter.HasValue && filter.Value != MonoColorFilter.None
                ? $"{display} ({filter.Value})"
                : display;

            result.MatchedFields.Add(new FujifilmRecipeParseField(
                RecipeFieldKey.FilmSimulation,
                "Film Simulation",
                summary,
                wasFuzzy,
                rawLine));
        }

        private static bool TryParseFilmSimulation(
            string rawValue,
            out FilmProfileId filmId,
            out string displayName,
            out MonoColorFilter? filter,
            out string? warningNote,
            out bool wasFuzzy)
        {
            filmId = default;
            displayName = string.Empty;
            filter = null;
            warningNote = null;
            wasFuzzy = false;

            string working = rawValue.Trim();
            if (string.IsNullOrEmpty(working)) return false;

            if (TryExtractMonoFilter(working, out var detectedFilter, allowBareNames: false))
            {
                filter = detectedFilter;
                working = StripMonoFilterTokens(working);
            }

            // Remove parenthetical short tags like "Classic Chrome (CC)" or notes like "(optional)"
            string withoutParens = Regex.Replace(working, @"\([^)]*\)", " ").Trim();
            string primary = string.IsNullOrWhiteSpace(withoutParens) ? working : withoutParens;

            string compact = NormalizeCompact(primary);
            if (string.IsNullOrEmpty(compact)) return false;

            if (ShortFilmCodes.TryGetValue(compact, out var shortHit))
            {
                filmId = shortHit.ProfileId;
                displayName = shortHit.DisplayName;
                warningNote = shortHit.WarningNote;
                filter ??= shortHit.ImpliedFilter;
                return true;
            }

            // Exact normalized match
            foreach (var alias in FilmAliases)
            {
                if (string.Equals(compact, NormalizeCompact(alias.Phrase), StringComparison.Ordinal))
                {
                    filmId = alias.ProfileId;
                    displayName = alias.DisplayName;
                    warningNote = alias.WarningNote;
                    return true;
                }
            }

            // Substring containment for composite descriptions like "Fujifilm Reala Ace (Color)"
            foreach (var alias in FilmAliases.OrderByDescending(a => a.Phrase.Length))
            {
                string aliasCompact = NormalizeCompact(alias.Phrase);
                if (aliasCompact.Length >= 5 && compact.Contains(aliasCompact, StringComparison.Ordinal))
                {
                    filmId = alias.ProfileId;
                    displayName = alias.DisplayName;
                    warningNote = alias.WarningNote;
                    return true;
                }
            }

            // Fuzzy match for spelling typos (e.g., "Realla Ace", "Clasik Chrome", "Etrene", "Nostaligic Neg")
            if (compact.Length < 4) return false;

            int bestScore = int.MaxValue;
            FilmAlias? bestAlias = null;
            int bestLenDiff = int.MaxValue;

            foreach (var alias in FilmAliases)
            {
                string aliasCompact = NormalizeCompact(alias.Phrase);
                if (aliasCompact.Length < 4) continue;

                int maxDist = MaxAllowedDistance(Math.Max(compact.Length, aliasCompact.Length));
                if (Math.Abs(compact.Length - aliasCompact.Length) > maxDist + 1) continue;

                int dist = DamerauLevenshtein(compact, aliasCompact);
                if (dist > maxDist) continue;

                int lenDiff = Math.Abs(compact.Length - aliasCompact.Length);
                if (dist < bestScore || (dist == bestScore && lenDiff < bestLenDiff))
                {
                    bestScore = dist;
                    bestAlias = alias;
                    bestLenDiff = lenDiff;
                }
            }

            if (bestAlias != null)
            {
                filmId = bestAlias.ProfileId;
                displayName = bestAlias.DisplayName;
                warningNote = bestAlias.WarningNote;
                wasFuzzy = true;
                return true;
            }

            return false;
        }

        private static bool TryExtractMonoFilter(string text, out MonoColorFilter filter, bool allowBareNames)
        {
            filter = MonoColorFilter.None;
            string s = text.ToLowerInvariant();

            if (Regex.IsMatch(s, @"(?:\+|with|\()\s*(?:ye|yellow)\b|yellow\s*filter|\byellow\b", RegexOptions.IgnoreCase) ||
                (allowBareNames && Regex.IsMatch(s, @"\b(?:ye|yellow)\b")))
            {
                filter = MonoColorFilter.Yellow;
                return true;
            }
            if (Regex.IsMatch(s, @"(?:\+|with|\()\s*(?:r|red)\b|red\s*filter|\bred\b", RegexOptions.IgnoreCase) ||
                (allowBareNames && Regex.IsMatch(s, @"\b(?:r|red)\b")))
            {
                filter = MonoColorFilter.Red;
                return true;
            }
            if (Regex.IsMatch(s, @"(?:\+|with|\()\s*(?:g|green)\b|green\s*filter|\bgreen\b", RegexOptions.IgnoreCase) ||
                (allowBareNames && Regex.IsMatch(s, @"\b(?:g|green)\b")))
            {
                filter = MonoColorFilter.Green;
                return true;
            }
            if (allowBareNames && Regex.IsMatch(s, @"\b(?:std|standard|none|off)\b"))
            {
                filter = MonoColorFilter.None;
                return true;
            }

            return false;
        }

        private static string StripMonoFilterTokens(string text)
        {
            string s = Regex.Replace(text, @"\(\s*(?:ye|yellow|r|red|g|green|std|standard)(?:\s*filter)?\s*\)", " ", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"(?:\+|\s+with\s+|\s+)(?:ye|yellow|r|red|g|green|std)(?:\s*filter)?\b", " ", RegexOptions.IgnoreCase);
            return s.Trim();
        }

        private static void ApplyDynamicRange(string valueText, bool keyWasFuzzy, string rawLine, FujifilmRecipeParseResult result)
        {
            string lower = valueText.Trim().ToLowerInvariant();
            if (lower.Contains("400"))
            {
                result.Parameters.DynamicRange = DynamicRangeChoice.Dr400;
                result.MatchedFields.Add(new FujifilmRecipeParseField(RecipeFieldKey.DynamicRange, "Dynamic Range", "DR400", keyWasFuzzy, rawLine));
            }
            else if (lower.Contains("200"))
            {
                result.Parameters.DynamicRange = DynamicRangeChoice.Dr200;
                result.MatchedFields.Add(new FujifilmRecipeParseField(RecipeFieldKey.DynamicRange, "Dynamic Range", "DR200", keyWasFuzzy, rawLine));
            }
            else if (lower.Contains("100") || lower == "off")
            {
                result.Parameters.DynamicRange = DynamicRangeChoice.Dr100;
                result.MatchedFields.Add(new FujifilmRecipeParseField(RecipeFieldKey.DynamicRange, "Dynamic Range", "DR100", keyWasFuzzy, rawLine));
            }
            else if (lower.Contains("auto"))
            {
                result.Parameters.DynamicRange = DynamicRangeChoice.Dr200;
                result.Warnings.Add("Dynamic Range Auto mapped to DR200.");
                result.MatchedFields.Add(new FujifilmRecipeParseField(RecipeFieldKey.DynamicRange, "Dynamic Range", "DR200 (Auto)", keyWasFuzzy, rawLine));
            }
            else
            {
                result.Warnings.Add($"Unrecognized Dynamic Range value '{valueText}'.");
            }
        }

        private static void ApplyDynamicRangePriority(string valueText, bool keyWasFuzzy, string rawLine, FujifilmRecipeParseResult result)
        {
            if (!TryParseStrength(valueText, out var strength, out bool fuzzy))
            {
                if (valueText.Contains("auto", StringComparison.OrdinalIgnoreCase))
                {
                    result.Parameters.DynamicRange = DynamicRangeChoice.Dr200;
                    result.MatchedFields.Add(new FujifilmRecipeParseField(RecipeFieldKey.DRangePriority, "D Range Priority", "Auto -> DR200", keyWasFuzzy, rawLine));
                    return;
                }
                result.Warnings.Add($"Unrecognized D Range Priority value '{valueText}'.");
                return;
            }

            result.Parameters.DynamicRange = strength switch
            {
                EffectStrength.Strong => DynamicRangeChoice.Dr400,
                EffectStrength.Weak => DynamicRangeChoice.Dr200,
                _ => DynamicRangeChoice.Dr100
            };
            result.Warnings.Add($"D Range Priority ({strength}) mapped to DR{(int)result.Parameters.DynamicRange}.");
            result.MatchedFields.Add(new FujifilmRecipeParseField(
                RecipeFieldKey.DRangePriority,
                "D Range Priority",
                $"{strength} -> DR{(int)result.Parameters.DynamicRange}",
                keyWasFuzzy || fuzzy,
                rawLine));
        }

        private static void ApplyGrainEffect(string valueText, bool keyWasFuzzy, string rawLine, FujifilmRecipeParseResult result)
        {
            var tokens = Regex.Split(valueText, @"[\s,/&+|()]+")
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .ToList();

            EffectStrength? foundStrength = null;
            GrainSizeOption? foundSize = null;
            bool fuzzyVal = false;

            foreach (string token in tokens)
            {
                if (foundStrength == null && TryParseStrength(token, out var st, out bool stFuzzy))
                {
                    foundStrength = st;
                    fuzzyVal |= stFuzzy;
                    continue;
                }
                if (foundSize == null && TryParseGrainSizeToken(token, out var gs, out bool gsFuzzy))
                {
                    foundSize = gs;
                    fuzzyVal |= gsFuzzy;
                }
            }

            if (foundStrength == null && foundSize == null)
            {
                result.Warnings.Add($"Unrecognized Grain Effect value '{valueText}'.");
                return;
            }

            if (foundStrength.HasValue)
            {
                result.Parameters.Grain = foundStrength.Value;
                result.Parameters.GrainAmount = foundStrength.Value switch
                {
                    EffectStrength.Weak => 32f,
                    EffectStrength.Strong => 65f,
                    _ => 0f
                };
            }

            if (foundSize.HasValue)
            {
                result.Parameters.GrainSize = foundSize.Value;
                result.Parameters.GrainSizeNumeric = foundSize.Value == GrainSizeOption.Large ? 65f : 20f;
            }

            string summary = (foundStrength, foundSize) switch
            {
                (EffectStrength.Off, _) => "Off",
                ( { } s, { } g) => $"{s}, {g}",
                ( { } s, null) => s.ToString(),
                (null, { } g) => g.ToString(),
                _ => valueText
            };

            result.MatchedFields.Add(new FujifilmRecipeParseField(
                RecipeFieldKey.GrainEffect,
                "Grain Effect",
                summary,
                keyWasFuzzy || fuzzyVal,
                rawLine));
        }

        private static void ApplyGrainSize(string valueText, bool keyWasFuzzy, string rawLine, FujifilmRecipeParseResult result)
        {
            if (TryParseGrainSizeToken(valueText, out var gs, out bool fuzzy))
            {
                result.Parameters.GrainSize = gs;
                result.Parameters.GrainSizeNumeric = gs == GrainSizeOption.Large ? 65f : 20f;
                result.MatchedFields.Add(new FujifilmRecipeParseField(
                    RecipeFieldKey.GrainSize,
                    "Grain Size",
                    gs.ToString(),
                    keyWasFuzzy || fuzzy,
                    rawLine));
            }
            else
            {
                result.Warnings.Add($"Unrecognized Grain Size value '{valueText}'.");
            }
        }

        private static bool TryParseStrength(string rawValue, out EffectStrength strength, out bool wasFuzzy)
        {
            strength = default;
            wasFuzzy = false;
            string compact = NormalizeCompact(Regex.Replace(rawValue, @"\([^)]*\)", " "));
            if (string.IsNullOrEmpty(compact)) return false;

            switch (compact)
            {
                case "off":
                case "none":
                case "no":
                case "0":
                case "disabled":
                    strength = EffectStrength.Off;
                    return true;
                case "weak":
                case "low":
                case "light":
                case "mild":
                case "slight":
                case "soft":
                case "1":
                    strength = EffectStrength.Weak;
                    return true;
                case "strong":
                case "high":
                case "heavy":
                case "hard":
                case "2":
                    strength = EffectStrength.Strong;
                    return true;
            }

            if (DamerauLevenshtein(compact, "strong") <= 2)
            {
                strength = EffectStrength.Strong;
                wasFuzzy = true;
                return true;
            }
            if (DamerauLevenshtein(compact, "weak") <= 1 || compact == "week" || compact == "waek")
            {
                strength = EffectStrength.Weak;
                wasFuzzy = true;
                return true;
            }
            if (compact.Length <= 4 && DamerauLevenshtein(compact, "off") <= 1 && compact != "on")
            {
                strength = EffectStrength.Off;
                wasFuzzy = true;
                return true;
            }

            return false;
        }

        private static bool TryParseGrainSizeToken(string rawToken, out GrainSizeOption size, out bool wasFuzzy)
        {
            size = default;
            wasFuzzy = false;
            string compact = NormalizeCompact(rawToken);
            if (string.IsNullOrEmpty(compact)) return false;

            switch (compact)
            {
                case "small":
                case "fine":
                case "sm":
                case "s":
                    size = GrainSizeOption.Small;
                    return true;
                case "large":
                case "big":
                case "coarse":
                case "lg":
                case "l":
                    size = GrainSizeOption.Large;
                    return true;
            }

            if (compact.Length >= 4 && DamerauLevenshtein(compact, "small") <= 1)
            {
                size = GrainSizeOption.Small;
                wasFuzzy = true;
                return true;
            }
            if (compact.Length >= 4 && DamerauLevenshtein(compact, "large") <= 1)
            {
                size = GrainSizeOption.Large;
                wasFuzzy = true;
                return true;
            }

            return false;
        }

        private static void ApplyWhiteBalance(string valueText, bool keyWasFuzzy, string rawLine, FujifilmRecipeParseResult result)
        {
            string s = valueText.Trim();
            bool hasShift = TryParseWbShiftTokens(s, out int r, out int b, allowPositionalFallback: false);

            // Detect explicit Kelvin value first ("5500K", "Kelvin 5500", "5500 K")
            bool hasKelvin = false;
            float kelvin = 5500f;
            var kMatch = KelvinRegex.Match(s);
            if (kMatch.Success && int.TryParse(kMatch.Groups[1].Value, out int parsedK))
            {
                kelvin = Math.Clamp(parsedK, 2000f, 10000f);
                hasKelvin = true;
            }
            else
            {
                var bareK = BareKelvinRegex.Match(s);
                if (bareK.Success && int.TryParse(bareK.Groups[1].Value, out int parsedBare))
                {
                    kelvin = Math.Clamp(parsedBare, 2000f, 10000f);
                    hasKelvin = true;
                }
            }

            WhiteBalancePreset? preset = null;
            bool fuzzyPreset = false;

            if (hasKelvin)
            {
                preset = WhiteBalancePreset.Custom;
                result.Parameters.WhiteBalance = WhiteBalancePreset.Custom;
                result.Parameters.TemperatureKelvin = kelvin;
                result.Parameters.Tint = 0f;
            }
            else if (TryParseWbPresetName(s, out var parsedPreset, out fuzzyPreset, out string? note))
            {
                preset = parsedPreset;
                result.Parameters.WhiteBalance = parsedPreset;
                if (parsedPreset != WhiteBalancePreset.Custom)
                {
                    var (pk, pt) = WhiteBalanceMath.PresetToTemperatureAndTint(
                        parsedPreset, 5500f, 0f, result.Parameters.TemperatureKelvin, result.Parameters.Tint);
                    result.Parameters.TemperatureKelvin = pk;
                    result.Parameters.Tint = pt;
                }
                if (!string.IsNullOrWhiteSpace(note))
                {
                    result.Warnings.Add(note);
                }
            }

            if (hasShift)
            {
                result.Parameters.WbShiftRed = r;
                result.Parameters.WbShiftBlue = b;
            }

            if (!hasKelvin && !preset.HasValue && !hasShift)
            {
                result.Warnings.Add($"Unrecognized White Balance value '{valueText}'.");
                return;
            }

            string baseLabel = hasKelvin
                ? $"{kelvin:F0}K"
                : (preset?.ToString() ?? "Keep WB");
            string summary = hasShift ? $"{baseLabel}, {FormatWbShift(r, b)}" : baseLabel;

            result.MatchedFields.Add(new FujifilmRecipeParseField(
                RecipeFieldKey.WhiteBalance,
                "White Balance",
                summary,
                keyWasFuzzy || fuzzyPreset,
                rawLine));
        }

        private static bool TryParseWbPresetName(
            string text,
            out WhiteBalancePreset preset,
            out bool wasFuzzy,
            out string? warningNote)
        {
            preset = WhiteBalancePreset.AsShot;
            wasFuzzy = false;
            warningNote = null;

            string lower = text.ToLowerInvariant();
            if (lower.Contains("auto") || lower.Contains("awb") || lower.Contains("as shot") ||
                lower.Contains("ambience") || lower.Contains("white priority"))
            {
                preset = WhiteBalancePreset.AsShot;
                return true;
            }
            if (lower.Contains("daylight") || lower.Contains("sunlight") || lower.Contains("sunny") || lower.Contains("fine"))
            {
                preset = WhiteBalancePreset.Daylight;
                return true;
            }
            if (lower.Contains("cloudy") || lower.Contains("overcast"))
            {
                preset = WhiteBalancePreset.Cloudy;
                return true;
            }
            if (lower.Contains("shade"))
            {
                preset = WhiteBalancePreset.Shade;
                return true;
            }
            if (lower.Contains("fluorescent"))
            {
                preset = WhiteBalancePreset.Fluorescent;
                return true;
            }
            if (lower.Contains("incandescent") || lower.Contains("tungsten"))
            {
                preset = WhiteBalancePreset.Tungsten;
                return true;
            }
            if (lower.Contains("underwater"))
            {
                preset = WhiteBalancePreset.Daylight;
                warningNote = "Underwater WB mapped to Daylight.";
                return true;
            }

            // Typo fallback on words >= 4 chars
            var words = Regex.Split(lower, @"[^a-z]+").Where(w => w.Length >= 4);
            (string Word, WhiteBalancePreset Preset)[] candidates =
            [
                ("daylight", WhiteBalancePreset.Daylight),
                ("cloudy", WhiteBalancePreset.Cloudy),
                ("shade", WhiteBalancePreset.Shade),
                ("fluorescent", WhiteBalancePreset.Fluorescent),
                ("incandescent", WhiteBalancePreset.Tungsten),
                ("tungsten", WhiteBalancePreset.Tungsten),
                ("auto", WhiteBalancePreset.AsShot)
            ];

            foreach (string w in words)
            {
                foreach (var c in candidates)
                {
                    if (DamerauLevenshtein(w, c.Word) <= MaxAllowedDistance(Math.Max(w.Length, c.Word.Length)))
                    {
                        preset = c.Preset;
                        wasFuzzy = true;
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool TryParseWbShiftTokens(string text, out int red, out int blue, bool allowPositionalFallback)
        {
            red = 0;
            blue = 0;
            bool foundR = false;
            bool foundB = false;

            static bool TryMatchChannel(string source, string channelPattern, out int value, out string remaining)
            {
                value = 0;
                remaining = source;

                // 1. Explicit delimiter ("R:-1", "R: -1", "Red = -2") or directly attached sign ("R+2", "B-3")
                var m1 = Regex.Match(source, $@"\b{channelPattern}(?:\s*[:=]\s*([+-]?\s*\d+)|([+-]\d+))\b", RegexOptions.IgnoreCase);
                if (m1.Success)
                {
                    string numStr = m1.Groups[1].Success ? m1.Groups[1].Value : m1.Groups[2].Value;
                    if (TryParseSignedInt(numStr, out int parsed))
                    {
                        value = Math.Clamp(parsed, -9, 9);
                        remaining = source.Remove(m1.Index, m1.Length);
                        return true;
                    }
                }

                // 2. Value immediately before label: "-1 Red", "+2R", "-3 Blu"
                var m2 = Regex.Match(source, $@"(?<![a-zA-Z0-9])([+-]?\s*\d+)\s*{channelPattern}\b", RegexOptions.IgnoreCase);
                if (m2.Success && TryParseSignedInt(m2.Groups[1].Value, out int parsed2))
                {
                    value = Math.Clamp(parsed2, -9, 9);
                    remaining = source.Remove(m2.Index, m2.Length);
                    return true;
                }

                // 3. Space-separated value after label: "Red -1", "Blue +2"
                var m3 = Regex.Match(source, $@"\b{channelPattern}\s+([+-]?\s*\d+)\b", RegexOptions.IgnoreCase);
                if (m3.Success && TryParseSignedInt(m3.Groups[1].Value, out int parsed3))
                {
                    value = Math.Clamp(parsed3, -9, 9);
                    remaining = source.Remove(m3.Index, m3.Length);
                    return true;
                }

                return false;
            }

            string work = text;
            if (TryMatchChannel(work, "(?:red|r)", out int rv, out string afterR))
            {
                red = rv;
                foundR = true;
                work = afterR;
            }

            if (TryMatchChannel(work, "(?:blue|blu|b)", out int bv, out _))
            {
                blue = bv;
                foundB = true;
            }

            if (foundR || foundB) return true;

            if (allowPositionalFallback)
            {
                var nums = Regex.Matches(text, @"[+-]?\d+")
                    .Select(m => int.TryParse(m.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? (int?)v : null)
                    .Where(v => v.HasValue)
                    .Select(v => v!.Value)
                    .ToList();

                if (nums.Count == 2)
                {
                    red = Math.Clamp(nums[0], -9, 9);
                    blue = Math.Clamp(nums[1], -9, 9);
                    return true;
                }
            }

            return false;
        }

        private static bool TryParseSignedInt(string raw, out int val)
        {
            string compact = raw.Replace(" ", string.Empty, StringComparison.Ordinal);
            return int.TryParse(compact, NumberStyles.Integer, CultureInfo.InvariantCulture, out val);
        }

        private static string FormatWbShift(int r, int b)
        {
            string rs = r == 0 ? "0" : $"{r:+0;-0}";
            string bs = b == 0 ? "0" : $"{b:+0;-0}";
            return $"{rs} Red, {bs} Blue";
        }

        private static void ApplyHighlightStep(float rawVal, bool fuzzy, string rawLine, FujifilmRecipeParseResult result)
        {
            double stepped = Math.Round(Math.Clamp(rawVal, -2.0, 4.0) * 2.0) / 2.0;
            result.Parameters.Highlights = (float)(stepped * 25.0);
            result.MatchedFields.Add(new FujifilmRecipeParseField(
                RecipeFieldKey.Highlight,
                "Highlight",
                stepped.ToString("+0.#;-0.#;0", CultureInfo.InvariantCulture),
                fuzzy,
                rawLine));
        }

        private static void ApplyShadowStep(float rawVal, bool fuzzy, string rawLine, FujifilmRecipeParseResult result)
        {
            double stepped = Math.Round(Math.Clamp(rawVal, -2.0, 4.0) * 2.0) / 2.0;
            // Fujifilm positive shadow tone deepens shadows (negative Shadows lift in Fujify RAW pipeline)
            result.Parameters.Shadows = (float)(-stepped * 25.0);
            result.MatchedFields.Add(new FujifilmRecipeParseField(
                RecipeFieldKey.Shadow,
                "Shadow",
                stepped.ToString("+0.#;-0.#;0", CultureInfo.InvariantCulture),
                fuzzy,
                rawLine));
        }

        private static void ApplyToneCurveShorthand(string valueText, bool fuzzy, string rawLine, FujifilmRecipeParseResult result)
        {
            var hMatch = Regex.Match(valueText, @"\bh(?:ighlight)?\s*[:=]?\s*([+-]?\s*\d+(?:[.,]\d+)?)", RegexOptions.IgnoreCase);
            var sMatch = Regex.Match(valueText, @"\bs(?:hadow)?\s*[:=]?\s*([+-]?\s*\d+(?:[.,]\d+)?)", RegexOptions.IgnoreCase);
            bool any = false;

            if (hMatch.Success && TryParseFujifilmNumber(hMatch.Groups[1].Value, out float hVal))
            {
                ApplyHighlightStep(hVal, fuzzy, rawLine, result);
                any = true;
            }
            if (sMatch.Success && TryParseFujifilmNumber(sMatch.Groups[1].Value, out float sVal))
            {
                ApplyShadowStep(sVal, fuzzy, rawLine, result);
                any = true;
            }

            if (!any)
            {
                var matches = DecimalNumberRegex.Matches(valueText);
                if (matches.Count >= 2 &&
                    TryParseFujifilmNumber(matches[0].Value, out float hPos) &&
                    TryParseFujifilmNumber(matches[1].Value, out float sPos))
                {
                    ApplyHighlightStep(hPos, fuzzy, rawLine, result);
                    ApplyShadowStep(sPos, fuzzy, rawLine, result);
                    any = true;
                }
            }

            if (!any)
            {
                result.Warnings.Add($"Unrecognized Tone Curve value '{valueText}'.");
            }
        }

        private static bool TryParseFujifilmNumber(string text, out float value)
        {
            value = 0f;
            if (string.IsNullOrWhiteSpace(text)) return false;

            string working = text.Trim();

            // Check range ("+1/3 to +2/3", "-1 to +1") and average endpoints cleanly
            var rangeMatch = FractionRangeRegex.Match(working);
            if (rangeMatch.Success &&
                TryParseSingleNumberOrFraction(rangeMatch.Groups[1].Value, out float v1) &&
                TryParseSingleNumberOrFraction(rangeMatch.Groups[2].Value, out float v2))
            {
                value = (v1 + v2) * 0.5f;
                return true;
            }

            return TryParseSingleNumberOrFraction(working, out value);
        }

        private static bool TryParseSingleNumberOrFraction(string text, out float value)
        {
            value = 0f;

            var mixed = MixedFractionRegex.Match(text);
            if (mixed.Success &&
                int.TryParse(mixed.Groups[2].Value, out int whole) &&
                int.TryParse(mixed.Groups[3].Value, out int num) &&
                int.TryParse(mixed.Groups[4].Value, out int den) &&
                den != 0)
            {
                float mag = whole + (num / (float)den);
                value = mixed.Groups[1].Value == "-" ? -mag : mag;
                return true;
            }

            var frac = SimpleFractionRegex.Match(text);
            if (frac.Success &&
                int.TryParse(frac.Groups[2].Value, out int fNum) &&
                int.TryParse(frac.Groups[3].Value, out int fDen) &&
                fDen != 0)
            {
                float mag = fNum / (float)fDen;
                value = frac.Groups[1].Value == "-" ? -mag : mag;
                return true;
            }

            var dec = DecimalNumberRegex.Match(text);
            if (dec.Success)
            {
                string norm = dec.Groups[1].Value
                    .Replace(" ", string.Empty, StringComparison.Ordinal)
                    .Replace(",", ".", StringComparison.Ordinal);
                if (norm.StartsWith(".")) norm = "0" + norm;
                if (norm.StartsWith("+.")) norm = "+0" + norm[1..];
                if (norm.StartsWith("-.")) norm = "-0" + norm[1..];

                return float.TryParse(norm, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
            }

            return false;
        }

        private static string NormalizeCompact(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (char ch in s)
            {
                if (char.IsLetterOrDigit(ch))
                {
                    sb.Append(char.ToLowerInvariant(ch));
                }
            }
            return sb.ToString();
        }

        private static string NormalizePhonetic(string compact)
        {
            if (string.IsNullOrEmpty(compact)) return compact;
            string s = compact.Replace("ph", "f", StringComparison.Ordinal)
                              .Replace("ck", "c", StringComparison.Ordinal)
                              .Replace('k', 'c');
            var sb = new StringBuilder(s.Length);
            char prev = '\0';
            foreach (char ch in s)
            {
                if (ch != prev)
                {
                    sb.Append(ch);
                    prev = ch;
                }
            }
            return sb.ToString();
        }

        private static int MaxAllowedDistance(int length) => length switch
        {
            <= 3 => 0,
            <= 6 => 1,
            <= 11 => 2,
            _ => 3
        };

        /// <summary>
        /// Optimal String Alignment (restricted Damerau-Levenshtein) treating single adjacent
        /// character transpositions (e.g. "simualtion", "clarty") as edit distance 1.
        /// </summary>
        private static int DamerauLevenshtein(string a, string b)
        {
            int n = a.Length;
            int m = b.Length;
            if (n == 0) return m;
            if (m == 0) return n;

            var d = new int[n + 1, m + 1];
            for (int i = 0; i <= n; i++) d[i, 0] = i;
            for (int j = 0; j <= m; j++) d[0, j] = j;

            for (int i = 1; i <= n; i++)
            {
                for (int j = 1; j <= m; j++)
                {
                    int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                    int del = d[i - 1, j] + 1;
                    int ins = d[i, j - 1] + 1;
                    int sub = d[i - 1, j - 1] + cost;
                    int best = Math.Min(del, Math.Min(ins, sub));

                    if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                    {
                        best = Math.Min(best, d[i - 2, j - 2] + 1);
                    }

                    d[i, j] = best;
                }
            }

            return d[n, m];
        }
    }
}

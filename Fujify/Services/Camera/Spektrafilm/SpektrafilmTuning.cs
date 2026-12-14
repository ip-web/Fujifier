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
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fujify.Services.Camera.Spektrafilm
{
    /// <summary>One upstream clamp: admissible range and the value a resting document keeps.</summary>
    public readonly record struct SpektrafilmBound(float Min, float Max, float Default);

    /// <summary>
    /// The upstream tuning bounds (SpectralFilmTuning.normalized(), Apache-2.0 tree
    /// pin v1.29.2.3). Only the fields this camera exposes in S7 live here; the
    /// spatial-graph settings (diffusion, halation, grain, glare, lens blur) stay at
    /// their engine defaults and are not serialized.
    /// </summary>
    internal static class SpektrafilmLimits
    {
        public static readonly SpektrafilmBound CameraExposureEv = new(-5f, 5f, 0f);
        public static readonly SpektrafilmBound FilmGamma = new(0.1f, 3f, 1f);
        public static readonly SpektrafilmBound DirAmount = new(0f, 1f, 1f);
        public static readonly SpektrafilmBound DirSameLayer = new(0f, 1f, 1f);
        public static readonly SpektrafilmBound DirInterLayer = new(0f, 1f, 1f);
        public static readonly SpektrafilmBound SpectralBlur = new(0f, 5f, 0f);
        public static readonly SpektrafilmBound PrintExposure = new(0f, 4f, 1f);
        public static readonly SpektrafilmBound PrintMagentaShift = new(-200f, 200f, 0f);
        public static readonly SpektrafilmBound PrintYellowShift = new(-200f, 200f, 0f);
        public static readonly SpektrafilmBound PreflashExposure = new(0f, 1f, 0f);
        public static readonly SpektrafilmBound PreflashMagentaShift = new(-200f, 200f, 0f);
        public static readonly SpektrafilmBound PreflashYellowShift = new(-200f, 200f, 0f);
        public static readonly SpektrafilmBound PrintGamma = new(0.5f, 2f, 1f);
        public static readonly SpektrafilmBound PrintGammaFast = new(0.5f, 2f, 1f);
        public static readonly SpektrafilmBound PrintGammaSlow = new(0.5f, 2f, 1f);
        public static readonly SpektrafilmBound PrintGammaRed = new(0.5f, 2f, 1f);
        public static readonly SpektrafilmBound PrintGammaGreen = new(0.5f, 2f, 1f);
        public static readonly SpektrafilmBound PrintGammaBlue = new(0.5f, 2f, 1f);
        public static readonly SpektrafilmBound PrintDeveloperExhaustion = new(0f, 1f, 0f);
        public static readonly SpektrafilmBound ScanWhiteLevel = new(0f, 1f, 0.98f);
        public static readonly SpektrafilmBound ScanBlackLevel = new(0f, 1f, 0.01f);
        public static readonly SpektrafilmBound GamutKneeThreshold = new(0f, 0.99f, 0f);
        public static readonly SpektrafilmBound GamutKneeLimit = new(0.01f, 4f, 1f);
        public static readonly SpektrafilmBound GamutKneePower = new(0.1f, 16f, 6f);
        public static readonly SpektrafilmBound DyeOrder = new(0f, 5f, 0f);
        public static readonly SpektrafilmBound SpectralMethod = new(0f, 1f, 0f);
        public static readonly SpektrafilmBound InputGamutMethod = new(0f, 1f, 0f);
        public static readonly SpektrafilmBound OutputGamutMethod = new(0f, 5f, 0f);

        /// <summary>Clamps a finite value; a non-finite value returns the resting default.</summary>
        public static float Bound(float value, SpektrafilmBound bound) =>
            float.IsFinite(value) ? Math.Clamp(value, bound.Min, bound.Max) : bound.Default;

        /// <summary>Clamps a knee limit whose lower bound follows the knee threshold.</summary>
        public static float BoundKneeLimit(float value, float threshold, SpektrafilmBound bound)
        {
            if (!float.IsFinite(value)) return bound.Default;
            float min = Math.Max(bound.Min, threshold + 0.01f);
            return Math.Clamp(value, min, bound.Max);
        }
    }

    /// <summary>
    /// The Spektrafilm engine's named tuning document: a sparse set of upstream
    /// film/print/scan settings that serializes into the recipe's
    /// <c>SpektrafilmOptions</c> JSON and expands into the three flat arrays
    /// <c>spektra_generate</c> consumes.
    ///
    /// Independent reimplementation of Photon Camera's Apache-2.0
    /// <c>SpectralFilmTuning.kt</c> (pin v1.29.2.3): the same field names,
    /// defaults and clamps, a document equal to the engine defaults encodes to
    /// null, and only changed fields are written. Unknown keys and malformed
    /// values are ignored, never fatal. The spatial-graph settings and the DIR
    /// matrix are deliberately absent (S7 does not build the graph).
    /// </summary>
    internal sealed class SpektrafilmTuning
    {
        private static readonly string[] DyeOrderNames = { "CMY", "CYM", "MCY", "MYC", "YCM", "YMC" };

        // Film
        public float CameraExposureEv { get; set; }
        public float FilmGamma { get; set; } = 1f;
        public bool DirEnabled { get; set; } = true;
        public float DirAmount { get; set; } = 1f;
        public float DirSameLayer { get; set; } = 1f;
        public float DirInterLayer { get; set; } = 1f;
        public bool SpectralAdaptationWindow { get; set; } = true;
        public bool SpectralAdaptationSurface { get; set; }
        public float SpectralBlur { get; set; }
        public bool InputGamutCompression { get; set; } = true;
        public int SpectralMethod { get; set; }
        public int InputGamutMethod { get; set; }
        public float InputGamutKneeThreshold { get; set; }
        public float InputGamutKneeLimit { get; set; } = 1f;
        public float InputGamutKneePower { get; set; } = 6f;

        // Print
        public float PrintExposure { get; set; } = 1f;
        public bool PrintExposureCompensation { get; set; } = true;
        public bool PrintNormalizeExposure { get; set; } = true;
        public float PrintMagentaShift { get; set; }
        public float PrintYellowShift { get; set; }
        public float PreflashExposure { get; set; }
        public float PreflashMagentaShift { get; set; }
        public float PreflashYellowShift { get; set; }
        public bool PrintChemistryEnabled { get; set; }
        public float PrintGamma { get; set; } = 1f;
        public float PrintGammaFast { get; set; } = 1f;
        public float PrintGammaSlow { get; set; } = 1f;
        public float PrintGammaRed { get; set; } = 1f;
        public float PrintGammaGreen { get; set; } = 1f;
        public float PrintGammaBlue { get; set; } = 1f;
        public float PrintDeveloperExhaustion { get; set; }

        // Scan
        public bool ScanWhiteCorrection { get; set; }
        public float ScanWhiteLevel { get; set; } = 0.98f;
        public bool ScanBlackCorrection { get; set; }
        public float ScanBlackLevel { get; set; } = 0.01f;
        public int OutputGamutMethod { get; set; }
        public float OutputGamutKneeThreshold { get; set; }
        public float OutputGamutKneeLimit { get; set; } = 1f;
        public float OutputGamutKneePower { get; set; } = 6f;

        // Dye orders are separate C-API parameters, not array slots.
        public int FilmDyeOrder { get; set; }
        public int PrintDyeOrder { get; set; }

        public static SpektrafilmTuning CreateDefault() => new();

        public SpektrafilmTuning Copy() => new()
        {
            CameraExposureEv = CameraExposureEv,
            FilmGamma = FilmGamma,
            DirEnabled = DirEnabled,
            DirAmount = DirAmount,
            DirSameLayer = DirSameLayer,
            DirInterLayer = DirInterLayer,
            SpectralAdaptationWindow = SpectralAdaptationWindow,
            SpectralAdaptationSurface = SpectralAdaptationSurface,
            SpectralBlur = SpectralBlur,
            InputGamutCompression = InputGamutCompression,
            SpectralMethod = SpectralMethod,
            InputGamutMethod = InputGamutMethod,
            InputGamutKneeThreshold = InputGamutKneeThreshold,
            InputGamutKneeLimit = InputGamutKneeLimit,
            InputGamutKneePower = InputGamutKneePower,
            PrintExposure = PrintExposure,
            PrintExposureCompensation = PrintExposureCompensation,
            PrintNormalizeExposure = PrintNormalizeExposure,
            PrintMagentaShift = PrintMagentaShift,
            PrintYellowShift = PrintYellowShift,
            PreflashExposure = PreflashExposure,
            PreflashMagentaShift = PreflashMagentaShift,
            PreflashYellowShift = PreflashYellowShift,
            PrintChemistryEnabled = PrintChemistryEnabled,
            PrintGamma = PrintGamma,
            PrintGammaFast = PrintGammaFast,
            PrintGammaSlow = PrintGammaSlow,
            PrintGammaRed = PrintGammaRed,
            PrintGammaGreen = PrintGammaGreen,
            PrintGammaBlue = PrintGammaBlue,
            PrintDeveloperExhaustion = PrintDeveloperExhaustion,
            ScanWhiteCorrection = ScanWhiteCorrection,
            ScanWhiteLevel = ScanWhiteLevel,
            ScanBlackCorrection = ScanBlackCorrection,
            ScanBlackLevel = ScanBlackLevel,
            OutputGamutMethod = OutputGamutMethod,
            OutputGamutKneeThreshold = OutputGamutKneeThreshold,
            OutputGamutKneeLimit = OutputGamutKneeLimit,
            OutputGamutKneePower = OutputGamutKneePower,
            FilmDyeOrder = FilmDyeOrder,
            PrintDyeOrder = PrintDyeOrder
        };

        /// <summary>A copy with every value clamped to its upstream range (threshold before knee limit).</summary>
        public SpektrafilmTuning Normalize()
        {
            SpektrafilmTuning t = Copy();
            t.CameraExposureEv = SpektrafilmLimits.Bound(t.CameraExposureEv, SpektrafilmLimits.CameraExposureEv);
            t.FilmGamma = SpektrafilmLimits.Bound(t.FilmGamma, SpektrafilmLimits.FilmGamma);
            t.DirAmount = SpektrafilmLimits.Bound(t.DirAmount, SpektrafilmLimits.DirAmount);
            t.DirSameLayer = SpektrafilmLimits.Bound(t.DirSameLayer, SpektrafilmLimits.DirSameLayer);
            t.DirInterLayer = SpektrafilmLimits.Bound(t.DirInterLayer, SpektrafilmLimits.DirInterLayer);
            t.SpectralBlur = SpektrafilmLimits.Bound(t.SpectralBlur, SpektrafilmLimits.SpectralBlur);
            t.SpectralMethod = (int)SpektrafilmLimits.Bound(t.SpectralMethod, SpektrafilmLimits.SpectralMethod);
            t.InputGamutMethod = (int)SpektrafilmLimits.Bound(t.InputGamutMethod, SpektrafilmLimits.InputGamutMethod);
            t.InputGamutKneeThreshold = SpektrafilmLimits.Bound(
                t.InputGamutKneeThreshold, SpektrafilmLimits.GamutKneeThreshold);
            t.InputGamutKneeLimit = SpektrafilmLimits.BoundKneeLimit(
                t.InputGamutKneeLimit, t.InputGamutKneeThreshold, SpektrafilmLimits.GamutKneeLimit);
            t.InputGamutKneePower = SpektrafilmLimits.Bound(
                t.InputGamutKneePower, SpektrafilmLimits.GamutKneePower);

            t.PrintExposure = SpektrafilmLimits.Bound(t.PrintExposure, SpektrafilmLimits.PrintExposure);
            t.PrintMagentaShift = SpektrafilmLimits.Bound(
                t.PrintMagentaShift, SpektrafilmLimits.PrintMagentaShift);
            t.PrintYellowShift = SpektrafilmLimits.Bound(
                t.PrintYellowShift, SpektrafilmLimits.PrintYellowShift);
            t.PreflashExposure = SpektrafilmLimits.Bound(
                t.PreflashExposure, SpektrafilmLimits.PreflashExposure);
            t.PreflashMagentaShift = SpektrafilmLimits.Bound(
                t.PreflashMagentaShift, SpektrafilmLimits.PreflashMagentaShift);
            t.PreflashYellowShift = SpektrafilmLimits.Bound(
                t.PreflashYellowShift, SpektrafilmLimits.PreflashYellowShift);
            t.PrintGamma = SpektrafilmLimits.Bound(t.PrintGamma, SpektrafilmLimits.PrintGamma);
            t.PrintGammaFast = SpektrafilmLimits.Bound(t.PrintGammaFast, SpektrafilmLimits.PrintGammaFast);
            t.PrintGammaSlow = SpektrafilmLimits.Bound(t.PrintGammaSlow, SpektrafilmLimits.PrintGammaSlow);
            t.PrintGammaRed = SpektrafilmLimits.Bound(t.PrintGammaRed, SpektrafilmLimits.PrintGammaRed);
            t.PrintGammaGreen = SpektrafilmLimits.Bound(t.PrintGammaGreen, SpektrafilmLimits.PrintGammaGreen);
            t.PrintGammaBlue = SpektrafilmLimits.Bound(t.PrintGammaBlue, SpektrafilmLimits.PrintGammaBlue);
            t.PrintDeveloperExhaustion = SpektrafilmLimits.Bound(
                t.PrintDeveloperExhaustion, SpektrafilmLimits.PrintDeveloperExhaustion);

            t.ScanWhiteLevel = SpektrafilmLimits.Bound(t.ScanWhiteLevel, SpektrafilmLimits.ScanWhiteLevel);
            t.ScanBlackLevel = SpektrafilmLimits.Bound(t.ScanBlackLevel, SpektrafilmLimits.ScanBlackLevel);
            t.OutputGamutMethod = (int)SpektrafilmLimits.Bound(
                t.OutputGamutMethod, SpektrafilmLimits.OutputGamutMethod);
            t.OutputGamutKneeThreshold = SpektrafilmLimits.Bound(
                t.OutputGamutKneeThreshold, SpektrafilmLimits.GamutKneeThreshold);
            t.OutputGamutKneeLimit = SpektrafilmLimits.BoundKneeLimit(
                t.OutputGamutKneeLimit, t.OutputGamutKneeThreshold, SpektrafilmLimits.GamutKneeLimit);
            t.OutputGamutKneePower = SpektrafilmLimits.Bound(
                t.OutputGamutKneePower, SpektrafilmLimits.GamutKneePower);

            t.FilmDyeOrder = (int)SpektrafilmLimits.Bound(t.FilmDyeOrder, SpektrafilmLimits.DyeOrder);
            t.PrintDyeOrder = (int)SpektrafilmLimits.Bound(t.PrintDyeOrder, SpektrafilmLimits.DyeOrder);
            return t;
        }

        /// <summary>True when the normalized document equals the engine defaults.</summary>
        public bool IsDefault => BuildSparse(Normalize()).Count == 0;

        /// <summary>
        /// Sparse JSON for the recipe, or null when the document rests at the
        /// engine defaults. Only fields that differ from their default are written.
        /// </summary>
        public string? Encode()
        {
            JsonObject root = BuildSparse(Normalize());
            return root.Count == 0 ? null : root.ToJsonString();
        }

        /// <summary>
        /// Decodes a recipe document. Null, malformed JSON and wrong-typed fields
        /// fall back to defaults; every accepted value is clamped.
        /// </summary>
        public static SpektrafilmTuning Decode(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return CreateDefault();
            try
            {
                using JsonDocument document = JsonDocument.Parse(json);
                JsonElement root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return CreateDefault();

                SpektrafilmTuning t = CreateDefault();
                t.CameraExposureEv = ReadFloat(root, "cameraExposureEv", t.CameraExposureEv);
                t.FilmGamma = ReadFloat(root, "filmGamma", t.FilmGamma);
                t.DirEnabled = ReadBool(root, "dirEnabled", t.DirEnabled);
                t.DirAmount = ReadFloat(root, "dirAmount", t.DirAmount);
                t.DirSameLayer = ReadFloat(root, "dirSameLayer", t.DirSameLayer);
                t.DirInterLayer = ReadFloat(root, "dirInterLayer", t.DirInterLayer);
                t.SpectralAdaptationWindow = ReadBool(
                    root, "spectralAdaptationWindow", t.SpectralAdaptationWindow);
                t.SpectralAdaptationSurface = ReadBool(
                    root, "spectralAdaptationSurface", t.SpectralAdaptationSurface);
                t.SpectralBlur = ReadFloat(root, "spectralBlur", t.SpectralBlur);
                t.InputGamutCompression = ReadBool(root, "inputGamutCompression", t.InputGamutCompression);
                t.SpectralMethod = ReadInt(root, "spectralMethod", t.SpectralMethod);
                t.InputGamutMethod = ReadInt(root, "inputGamutMethod", t.InputGamutMethod);
                (t.InputGamutKneeThreshold, t.InputGamutKneeLimit, t.InputGamutKneePower) =
                    ReadKnee(root, "inputGamutKnee",
                        t.InputGamutKneeThreshold, t.InputGamutKneeLimit, t.InputGamutKneePower);
                (t.OutputGamutKneeThreshold, t.OutputGamutKneeLimit, t.OutputGamutKneePower) =
                    ReadKnee(root, "outputGamutKnee",
                        t.OutputGamutKneeThreshold, t.OutputGamutKneeLimit, t.OutputGamutKneePower);

                t.PrintExposure = ReadFloat(root, "printExposure", t.PrintExposure);
                t.PrintExposureCompensation = ReadBool(
                    root, "printExposureCompensation", t.PrintExposureCompensation);
                t.PrintNormalizeExposure = ReadBool(
                    root, "printNormalizeExposure", t.PrintNormalizeExposure);
                t.PrintMagentaShift = ReadFloat(root, "printMagentaShift", t.PrintMagentaShift);
                t.PrintYellowShift = ReadFloat(root, "printYellowShift", t.PrintYellowShift);
                t.PreflashExposure = ReadFloat(root, "preflashExposure", t.PreflashExposure);
                t.PreflashMagentaShift = ReadFloat(
                    root, "preflashMagentaShift", t.PreflashMagentaShift);
                t.PreflashYellowShift = ReadFloat(
                    root, "preflashYellowShift", t.PreflashYellowShift);
                t.PrintChemistryEnabled = ReadBool(
                    root, "printChemistryEnabled", t.PrintChemistryEnabled);
                t.PrintGamma = ReadFloat(root, "printGamma", t.PrintGamma);
                t.PrintGammaFast = ReadFloat(root, "printGammaFast", t.PrintGammaFast);
                t.PrintGammaSlow = ReadFloat(root, "printGammaSlow", t.PrintGammaSlow);
                t.PrintGammaRed = ReadFloat(root, "printGammaRed", t.PrintGammaRed);
                t.PrintGammaGreen = ReadFloat(root, "printGammaGreen", t.PrintGammaGreen);
                t.PrintGammaBlue = ReadFloat(root, "printGammaBlue", t.PrintGammaBlue);
                t.PrintDeveloperExhaustion = ReadFloat(
                    root, "printDeveloperExhaustion", t.PrintDeveloperExhaustion);

                t.ScanWhiteCorrection = ReadBool(root, "scanWhiteCorrection", t.ScanWhiteCorrection);
                t.ScanWhiteLevel = ReadFloat(root, "scanWhiteLevel", t.ScanWhiteLevel);
                t.ScanBlackCorrection = ReadBool(root, "scanBlackCorrection", t.ScanBlackCorrection);
                t.ScanBlackLevel = ReadFloat(root, "scanBlackLevel", t.ScanBlackLevel);
                t.OutputGamutMethod = ReadInt(root, "outputGamutMethod", t.OutputGamutMethod);

                t.FilmDyeOrder = ReadDyeOrder(root, "filmDyeOrder", t.FilmDyeOrder);
                t.PrintDyeOrder = ReadDyeOrder(root, "printDyeOrder", t.PrintDyeOrder);

                return t.Normalize();
            }
            catch (Exception exception) when (exception is JsonException or InvalidOperationException
                                                 or FormatException or ArgumentException)
            {
                return CreateDefault();
            }
        }

        /// <summary>
        /// Expands the document into the three flat arrays <c>spektra_generate</c>
        /// consumes. <paramref name="directScanAvailable"/> is the upstream
        /// scanner-correction availability: a positive film scans directly, and a
        /// negative is scanned from its print.
        /// </summary>
        public SpektrafilmOptions ToOptions(bool directScanAvailable)
        {
            SpektrafilmTuning t = Normalize();
            bool hasDir = t.DirEnabled && t.DirAmount > 0f &&
                          (t.DirSameLayer > 0f || t.DirInterLayer > 0f);

            var film = new float[SpektrafilmOptions.FilmOptionCount];
            film[0] = t.CameraExposureEv;
            film[1] = t.FilmGamma;
            film[2] = hasDir ? 1f : 0f;
            film[3] = hasDir ? t.DirAmount : 0f;
            film[4] = hasDir ? t.DirSameLayer : 0f;
            film[5] = hasDir ? t.DirInterLayer : 0f;
            film[6] = t.SpectralAdaptationWindow ? 1f : 0f;
            film[7] = t.SpectralAdaptationSurface ? 1f : 0f;
            film[8] = t.SpectralBlur;
            film[9] = t.InputGamutCompression ? 1f : 0f;
            film[10] = t.SpectralMethod;
            film[11] = t.InputGamutMethod;
            film[12] = t.InputGamutKneeThreshold;
            film[13] = t.InputGamutKneeLimit;
            film[14] = t.InputGamutKneePower;
            film[15] = 0f; // no DIR matrix UI in S7; slots 16..24 stay zero

            var print = new float[SpektrafilmOptions.PrintOptionCount];
            print[0] = t.PrintExposure;
            print[1] = t.PrintExposureCompensation ? t.CameraExposureEv : 0f;
            print[2] = t.PrintNormalizeExposure ? 1f : 0f;
            print[3] = t.PrintMagentaShift;
            print[4] = t.PrintYellowShift;
            print[5] = t.PreflashExposure;
            print[6] = t.PreflashExposure > 0f ? t.PreflashMagentaShift : 0f;
            print[7] = t.PreflashExposure > 0f ? t.PreflashYellowShift : 0f;
            print[8] = t.PrintChemistryEnabled ? t.PrintGamma : 1f;
            print[9] = t.PrintChemistryEnabled ? t.PrintGammaFast : 1f;
            print[10] = t.PrintChemistryEnabled ? t.PrintGammaSlow : 1f;
            print[11] = t.PrintChemistryEnabled ? t.PrintGammaRed : 1f;
            print[12] = t.PrintChemistryEnabled ? t.PrintGammaGreen : 1f;
            print[13] = t.PrintChemistryEnabled ? t.PrintGammaBlue : 1f;
            print[14] = t.PrintChemistryEnabled ? t.PrintDeveloperExhaustion : 0f;

            bool white = directScanAvailable && t.ScanWhiteCorrection;
            bool black = directScanAvailable && t.ScanBlackCorrection;
            var scan = new float[SpektrafilmOptions.ScanOptionCount];
            scan[0] = white ? 1f : 0f;
            scan[1] = white ? t.ScanWhiteLevel : 0.98f;
            scan[2] = black ? 1f : 0f;
            scan[3] = black ? t.ScanBlackLevel : 0.01f;
            scan[4] = t.OutputGamutMethod;
            scan[5] = t.OutputGamutKneeThreshold;
            scan[6] = t.OutputGamutKneeLimit;
            scan[7] = t.OutputGamutKneePower;
            scan[8] = 0.03f; // grain densityMin: not exposed in S7
            scan[9] = 0.03f;
            scan[10] = 0.03f;

            return new SpektrafilmOptions(
                film, print, scan, t.FilmDyeOrder, t.PrintDyeOrder);
        }

        /// <summary>Reads a numeric control by catalogue id; NaN when the id is unknown.</summary>
        public double Number(string field) => field switch
        {
            "cameraExposureEv" => CameraExposureEv,
            "filmGamma" => FilmGamma,
            "dirAmount" => DirAmount,
            "dirSameLayer" => DirSameLayer,
            "dirInterLayer" => DirInterLayer,
            "spectralBlur" => SpectralBlur,
            "inputGamutKneeThreshold" => InputGamutKneeThreshold,
            "inputGamutKneeLimit" => InputGamutKneeLimit,
            "inputGamutKneePower" => InputGamutKneePower,
            "printExposure" => PrintExposure,
            "printMagentaShift" => PrintMagentaShift,
            "printYellowShift" => PrintYellowShift,
            "preflashExposure" => PreflashExposure,
            "preflashMagentaShift" => PreflashMagentaShift,
            "preflashYellowShift" => PreflashYellowShift,
            "printGamma" => PrintGamma,
            "printGammaFast" => PrintGammaFast,
            "printGammaSlow" => PrintGammaSlow,
            "printGammaRed" => PrintGammaRed,
            "printGammaGreen" => PrintGammaGreen,
            "printGammaBlue" => PrintGammaBlue,
            "printDeveloperExhaustion" => PrintDeveloperExhaustion,
            "scanWhiteLevel" => ScanWhiteLevel,
            "scanBlackLevel" => ScanBlackLevel,
            "outputGamutKneeThreshold" => OutputGamutKneeThreshold,
            "outputGamutKneeLimit" => OutputGamutKneeLimit,
            "outputGamutKneePower" => OutputGamutKneePower,
            _ => double.NaN
        };

        /// <summary>Reads a flag control by catalogue id; false when the id is unknown.</summary>
        public bool Flag(string field) => field switch
        {
            "dirEnabled" => DirEnabled,
            "spectralAdaptationWindow" => SpectralAdaptationWindow,
            "spectralAdaptationSurface" => SpectralAdaptationSurface,
            "inputGamutCompression" => InputGamutCompression,
            "printExposureCompensation" => PrintExposureCompensation,
            "printNormalizeExposure" => PrintNormalizeExposure,
            "printChemistryEnabled" => PrintChemistryEnabled,
            "scanWhiteCorrection" => ScanWhiteCorrection,
            "scanBlackCorrection" => ScanBlackCorrection,
            _ => false
        };

        /// <summary>Reads a choice code by catalogue id; -1 when the id is unknown.</summary>
        public int Choice(string field) => field switch
        {
            "spectralMethod" => SpectralMethod,
            "inputGamutMethod" => InputGamutMethod,
            "outputGamutMethod" => OutputGamutMethod,
            "filmDyeOrder" => FilmDyeOrder,
            "printDyeOrder" => PrintDyeOrder,
            _ => -1
        };

        /// <summary>Sets and clamps a numeric control; false for an unknown id or non-finite value.</summary>
        public bool TrySetNumber(string field, double value)
        {
            if (!double.IsFinite(value)) return false;
            float v = (float)value;
            switch (field)
            {
                case "cameraExposureEv": CameraExposureEv = SpektrafilmLimits.Bound(v, SpektrafilmLimits.CameraExposureEv); return true;
                case "filmGamma": FilmGamma = SpektrafilmLimits.Bound(v, SpektrafilmLimits.FilmGamma); return true;
                case "dirAmount": DirAmount = SpektrafilmLimits.Bound(v, SpektrafilmLimits.DirAmount); return true;
                case "dirSameLayer": DirSameLayer = SpektrafilmLimits.Bound(v, SpektrafilmLimits.DirSameLayer); return true;
                case "dirInterLayer": DirInterLayer = SpektrafilmLimits.Bound(v, SpektrafilmLimits.DirInterLayer); return true;
                case "spectralBlur": SpectralBlur = SpektrafilmLimits.Bound(v, SpektrafilmLimits.SpectralBlur); return true;
                case "inputGamutKneeThreshold":
                    InputGamutKneeThreshold = SpektrafilmLimits.Bound(v, SpektrafilmLimits.GamutKneeThreshold);
                    InputGamutKneeLimit = Math.Max(InputGamutKneeLimit, InputGamutKneeThreshold + 0.01f);
                    return true;
                case "inputGamutKneeLimit":
                    InputGamutKneeLimit = SpektrafilmLimits.BoundKneeLimit(
                        v, InputGamutKneeThreshold, SpektrafilmLimits.GamutKneeLimit);
                    return true;
                case "inputGamutKneePower":
                    InputGamutKneePower = SpektrafilmLimits.Bound(v, SpektrafilmLimits.GamutKneePower);
                    return true;
                case "printExposure": PrintExposure = SpektrafilmLimits.Bound(v, SpektrafilmLimits.PrintExposure); return true;
                case "printMagentaShift": PrintMagentaShift = SpektrafilmLimits.Bound(v, SpektrafilmLimits.PrintMagentaShift); return true;
                case "printYellowShift": PrintYellowShift = SpektrafilmLimits.Bound(v, SpektrafilmLimits.PrintYellowShift); return true;
                case "preflashExposure": PreflashExposure = SpektrafilmLimits.Bound(v, SpektrafilmLimits.PreflashExposure); return true;
                case "preflashMagentaShift": PreflashMagentaShift = SpektrafilmLimits.Bound(v, SpektrafilmLimits.PreflashMagentaShift); return true;
                case "preflashYellowShift": PreflashYellowShift = SpektrafilmLimits.Bound(v, SpektrafilmLimits.PreflashYellowShift); return true;
                case "printGamma": PrintGamma = SpektrafilmLimits.Bound(v, SpektrafilmLimits.PrintGamma); return true;
                case "printGammaFast": PrintGammaFast = SpektrafilmLimits.Bound(v, SpektrafilmLimits.PrintGammaFast); return true;
                case "printGammaSlow": PrintGammaSlow = SpektrafilmLimits.Bound(v, SpektrafilmLimits.PrintGammaSlow); return true;
                case "printGammaRed": PrintGammaRed = SpektrafilmLimits.Bound(v, SpektrafilmLimits.PrintGammaRed); return true;
                case "printGammaGreen": PrintGammaGreen = SpektrafilmLimits.Bound(v, SpektrafilmLimits.PrintGammaGreen); return true;
                case "printGammaBlue": PrintGammaBlue = SpektrafilmLimits.Bound(v, SpektrafilmLimits.PrintGammaBlue); return true;
                case "printDeveloperExhaustion": PrintDeveloperExhaustion = SpektrafilmLimits.Bound(v, SpektrafilmLimits.PrintDeveloperExhaustion); return true;
                case "scanWhiteLevel": ScanWhiteLevel = SpektrafilmLimits.Bound(v, SpektrafilmLimits.ScanWhiteLevel); return true;
                case "scanBlackLevel": ScanBlackLevel = SpektrafilmLimits.Bound(v, SpektrafilmLimits.ScanBlackLevel); return true;
                case "outputGamutKneeThreshold":
                    OutputGamutKneeThreshold = SpektrafilmLimits.Bound(v, SpektrafilmLimits.GamutKneeThreshold);
                    OutputGamutKneeLimit = Math.Max(OutputGamutKneeLimit, OutputGamutKneeThreshold + 0.01f);
                    return true;
                case "outputGamutKneeLimit":
                    OutputGamutKneeLimit = SpektrafilmLimits.BoundKneeLimit(
                        v, OutputGamutKneeThreshold, SpektrafilmLimits.GamutKneeLimit);
                    return true;
                case "outputGamutKneePower":
                    OutputGamutKneePower = SpektrafilmLimits.Bound(v, SpektrafilmLimits.GamutKneePower);
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>Sets a flag control; false for an unknown id.</summary>
        public bool TrySetFlag(string field, bool value)
        {
            switch (field)
            {
                case "dirEnabled": DirEnabled = value; return true;
                case "spectralAdaptationWindow": SpectralAdaptationWindow = value; return true;
                case "spectralAdaptationSurface": SpectralAdaptationSurface = value; return true;
                case "inputGamutCompression": InputGamutCompression = value; return true;
                case "printExposureCompensation": PrintExposureCompensation = value; return true;
                case "printNormalizeExposure": PrintNormalizeExposure = value; return true;
                case "printChemistryEnabled": PrintChemistryEnabled = value; return true;
                case "scanWhiteCorrection": ScanWhiteCorrection = value; return true;
                case "scanBlackCorrection": ScanBlackCorrection = value; return true;
                default: return false;
            }
        }

        /// <summary>Sets a choice code, clamped to the field's range; false for an unknown id.</summary>
        public bool TrySetChoice(string field, int code)
        {
            switch (field)
            {
                case "spectralMethod":
                    SpectralMethod = (int)SpektrafilmLimits.Bound(code, SpektrafilmLimits.SpectralMethod);
                    return true;
                case "inputGamutMethod":
                    InputGamutMethod = (int)SpektrafilmLimits.Bound(code, SpektrafilmLimits.InputGamutMethod);
                    return true;
                case "outputGamutMethod":
                    OutputGamutMethod = (int)SpektrafilmLimits.Bound(code, SpektrafilmLimits.OutputGamutMethod);
                    return true;
                case "filmDyeOrder":
                    FilmDyeOrder = (int)SpektrafilmLimits.Bound(code, SpektrafilmLimits.DyeOrder);
                    return true;
                case "printDyeOrder":
                    PrintDyeOrder = (int)SpektrafilmLimits.Bound(code, SpektrafilmLimits.DyeOrder);
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>The three-letter upstream name of a dye-order code.</summary>
        public static string DyeOrderName(int code) =>
            code >= 0 && code < DyeOrderNames.Length ? DyeOrderNames[code] : DyeOrderNames[0];

        private static JsonObject BuildSparse(SpektrafilmTuning t)
        {
            var root = new JsonObject();
            AddFloat(root, "cameraExposureEv", t.CameraExposureEv, SpektrafilmLimits.CameraExposureEv);
            AddFloat(root, "filmGamma", t.FilmGamma, SpektrafilmLimits.FilmGamma);
            AddBool(root, "dirEnabled", t.DirEnabled, true);
            AddFloat(root, "dirAmount", t.DirAmount, SpektrafilmLimits.DirAmount);
            AddFloat(root, "dirSameLayer", t.DirSameLayer, SpektrafilmLimits.DirSameLayer);
            AddFloat(root, "dirInterLayer", t.DirInterLayer, SpektrafilmLimits.DirInterLayer);
            AddBool(root, "spectralAdaptationWindow", t.SpectralAdaptationWindow, true);
            AddBool(root, "spectralAdaptationSurface", t.SpectralAdaptationSurface, false);
            AddFloat(root, "spectralBlur", t.SpectralBlur, SpektrafilmLimits.SpectralBlur);
            AddBool(root, "inputGamutCompression", t.InputGamutCompression, true);
            AddInt(root, "spectralMethod", t.SpectralMethod, SpektrafilmLimits.SpectralMethod);
            AddInt(root, "inputGamutMethod", t.InputGamutMethod, SpektrafilmLimits.InputGamutMethod);
            AddKnee(root, "inputGamutKnee",
                t.InputGamutKneeThreshold, t.InputGamutKneeLimit, t.InputGamutKneePower);

            AddFloat(root, "printExposure", t.PrintExposure, SpektrafilmLimits.PrintExposure);
            AddBool(root, "printExposureCompensation", t.PrintExposureCompensation, true);
            AddBool(root, "printNormalizeExposure", t.PrintNormalizeExposure, true);
            AddFloat(root, "printMagentaShift", t.PrintMagentaShift, SpektrafilmLimits.PrintMagentaShift);
            AddFloat(root, "printYellowShift", t.PrintYellowShift, SpektrafilmLimits.PrintYellowShift);
            AddFloat(root, "preflashExposure", t.PreflashExposure, SpektrafilmLimits.PreflashExposure);
            AddFloat(root, "preflashMagentaShift", t.PreflashMagentaShift, SpektrafilmLimits.PreflashMagentaShift);
            AddFloat(root, "preflashYellowShift", t.PreflashYellowShift, SpektrafilmLimits.PreflashYellowShift);
            AddBool(root, "printChemistryEnabled", t.PrintChemistryEnabled, false);
            AddFloat(root, "printGamma", t.PrintGamma, SpektrafilmLimits.PrintGamma);
            AddFloat(root, "printGammaFast", t.PrintGammaFast, SpektrafilmLimits.PrintGammaFast);
            AddFloat(root, "printGammaSlow", t.PrintGammaSlow, SpektrafilmLimits.PrintGammaSlow);
            AddFloat(root, "printGammaRed", t.PrintGammaRed, SpektrafilmLimits.PrintGammaRed);
            AddFloat(root, "printGammaGreen", t.PrintGammaGreen, SpektrafilmLimits.PrintGammaGreen);
            AddFloat(root, "printGammaBlue", t.PrintGammaBlue, SpektrafilmLimits.PrintGammaBlue);
            AddFloat(root, "printDeveloperExhaustion", t.PrintDeveloperExhaustion,
                SpektrafilmLimits.PrintDeveloperExhaustion);

            AddBool(root, "scanWhiteCorrection", t.ScanWhiteCorrection, false);
            AddFloat(root, "scanWhiteLevel", t.ScanWhiteLevel, SpektrafilmLimits.ScanWhiteLevel);
            AddBool(root, "scanBlackCorrection", t.ScanBlackCorrection, false);
            AddFloat(root, "scanBlackLevel", t.ScanBlackLevel, SpektrafilmLimits.ScanBlackLevel);
            AddInt(root, "outputGamutMethod", t.OutputGamutMethod, SpektrafilmLimits.OutputGamutMethod);
            AddKnee(root, "outputGamutKnee",
                t.OutputGamutKneeThreshold, t.OutputGamutKneeLimit, t.OutputGamutKneePower);

            if (t.FilmDyeOrder != 0) root["filmDyeOrder"] = DyeOrderName(t.FilmDyeOrder);
            if (t.PrintDyeOrder != 0) root["printDyeOrder"] = DyeOrderName(t.PrintDyeOrder);
            return root;
        }

        private static void AddKnee(
            JsonObject root, string name, float threshold, float limit, float power)
        {
            if (threshold == 0f && limit == 1f && power == 6f) return;
            var knee = new JsonObject();
            if (threshold != 0f) knee["threshold"] = JsonValue.Create(threshold);
            if (limit != 1f) knee["limit"] = JsonValue.Create(limit);
            if (power != 6f) knee["power"] = JsonValue.Create(power);
            root[name] = knee;
        }

        private static void AddFloat(JsonObject root, string name, float value, SpektrafilmBound bound)
        {
            if (value != bound.Default) root[name] = JsonValue.Create(value);
        }

        private static void AddInt(JsonObject root, string name, int value, SpektrafilmBound bound)
        {
            if (value != (int)bound.Default) root[name] = JsonValue.Create(value);
        }

        private static void AddBool(JsonObject root, string name, bool value, bool resting)
        {
            if (value != resting) root[name] = JsonValue.Create(value);
        }

        private static (float Threshold, float Limit, float Power) ReadKnee(
            JsonElement root, string name, float threshold, float limit, float power)
        {
            if (!root.TryGetProperty(name, out JsonElement knee) ||
                knee.ValueKind != JsonValueKind.Object)
            {
                return (threshold, limit, power);
            }
            threshold = ReadFloat(knee, "threshold", threshold);
            limit = ReadFloat(knee, "limit", limit);
            power = ReadFloat(knee, "power", power);
            return (threshold, limit, power);
        }

        private static float ReadFloat(JsonElement element, string name, float fallback)
        {
            if (!element.TryGetProperty(name, out JsonElement value) ||
                value.ValueKind != JsonValueKind.Number)
            {
                return fallback;
            }
            double number = value.GetDouble();
            if (!double.IsFinite(number) || number < -float.MaxValue || number > float.MaxValue)
            {
                return fallback;
            }
            return (float)number;
        }

        private static int ReadInt(JsonElement element, string name, int fallback)
        {
            if (!element.TryGetProperty(name, out JsonElement value) ||
                value.ValueKind != JsonValueKind.Number)
            {
                return fallback;
            }
            double number = value.GetDouble();
            if (!double.IsFinite(number) || number < int.MinValue || number > int.MaxValue)
            {
                return fallback;
            }
            return (int)number;
        }

        private static bool ReadBool(JsonElement element, string name, bool fallback)
        {
            if (!element.TryGetProperty(name, out JsonElement value)) return fallback;
            return value.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => fallback
            };
        }

        private static int ReadDyeOrder(JsonElement element, string name, int fallback)
        {
            if (!element.TryGetProperty(name, out JsonElement value)) return fallback;
            if (value.ValueKind == JsonValueKind.Number)
            {
                double number = value.GetDouble();
                // Out-of-range codes are clamped by Normalize; a non-integral or
                // non-finite value is simply ignored.
                if (double.IsFinite(number) && number >= int.MinValue && number <= int.MaxValue)
                {
                    return (int)number;
                }
                return fallback;
            }
            if (value.ValueKind == JsonValueKind.String)
            {
                string? text = value.GetString();
                for (int i = 0; i < DyeOrderNames.Length; i++)
                {
                    if (string.Equals(text, DyeOrderNames[i], StringComparison.Ordinal)) return i;
                }
            }
            return fallback;
        }

        /// <summary>Invariant formatting for the panel readout.</summary>
        public static string FormatNumber(double value, int decimals) =>
            value.ToString("F" + decimals.ToString(CultureInfo.InvariantCulture),
                CultureInfo.InvariantCulture);
    }
}

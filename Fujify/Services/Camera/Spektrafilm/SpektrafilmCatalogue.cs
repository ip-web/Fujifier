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
using Fujify.Localization;

namespace Fujify.Services.Camera.Spektrafilm
{
    public enum SpektrafilmControlKind
    {
        Number,
        Flag,
        Choice
    }

    /// <summary>When a control belongs in the panel, mirroring the upstream conditional sections.</summary>
    public enum SpektrafilmVisibility
    {
        Always,
        DirEnabled,
        SpectralHanatos,
        InputGamut,
        OutputGamutKnee,
        PreflashShifts,
        PrintChemistry,
        ScanWhiteLevel,
        ScanBlackLevel
    }

    /// <summary>How a numeric control's readout is formatted; units stay numeric, as upstream.</summary>
    public enum SpektrafilmValueFormat
    {
        Decimal2,
        Decimal3,
        Ev,
        Cc,
        Percent,
        Preflash
    }

    /// <summary>One pill of a choice control. Dye orders carry a literal three-letter code.</summary>
    public sealed record SpektrafilmChoice(
        string Id, int Code, string? LabelKey, string? LiteralLabel)
    {
        public string Label => LabelKey != null
            ? LocalizationManager.Tr(LabelKey)
            : LiteralLabel ?? Id;
    }

    /// <summary>One catalogue control: id matches a <see cref="SpektrafilmTuning"/> field.</summary>
    public sealed class SpektrafilmControl
    {
        private SpektrafilmControl(
            string id,
            string labelKey,
            string group,
            SpektrafilmControlKind kind,
            SpektrafilmBound bound,
            double step,
            SpektrafilmValueFormat format,
            bool defaultFlag,
            int defaultCode,
            IReadOnlyList<SpektrafilmChoice> choices,
            SpektrafilmVisibility visibility)
        {
            Id = id;
            LabelKey = labelKey;
            Group = group;
            Kind = kind;
            Bound = bound;
            Step = step;
            Format = format;
            DefaultFlag = defaultFlag;
            DefaultCode = defaultCode;
            Choices = choices;
            Visibility = visibility;
        }

        /// <summary>The tuning field id and the recipe document key.</summary>
        public string Id { get; }
        public string LabelKey { get; }
        public string Group { get; }
        public SpektrafilmControlKind Kind { get; }
        public SpektrafilmBound Bound { get; }
        public double Step { get; }
        public SpektrafilmValueFormat Format { get; }
        public bool DefaultFlag { get; }
        public int DefaultCode { get; }
        public IReadOnlyList<SpektrafilmChoice> Choices { get; }
        public SpektrafilmVisibility Visibility { get; }

        public string Label => LocalizationManager.Tr(LabelKey);

        internal static SpektrafilmControl Number(
            string id,
            string labelKey,
            string group,
            SpektrafilmBound bound,
            double step,
            SpektrafilmValueFormat format,
            SpektrafilmVisibility visibility = SpektrafilmVisibility.Always) =>
            new(id, labelKey, group, SpektrafilmControlKind.Number, bound, step, format,
                defaultFlag: false, defaultCode: 0, Array.Empty<SpektrafilmChoice>(), visibility);

        internal static SpektrafilmControl Flag(
            string id,
            string labelKey,
            string group,
            bool defaultOn,
            SpektrafilmVisibility visibility = SpektrafilmVisibility.Always) =>
            new(id, labelKey, group, SpektrafilmControlKind.Flag, default, step: 0,
                SpektrafilmValueFormat.Decimal2, defaultOn, defaultCode: 0,
                Array.Empty<SpektrafilmChoice>(), visibility);

        internal static SpektrafilmControl Choice(
            string id,
            string labelKey,
            string group,
            IReadOnlyList<SpektrafilmChoice> choices,
            SpektrafilmVisibility visibility = SpektrafilmVisibility.Always) =>
            new(id, labelKey, group, SpektrafilmControlKind.Choice, default, step: 0,
                SpektrafilmValueFormat.Decimal2, defaultFlag: false, defaultCode: 0,
                choices, visibility);
    }

    /// <summary>One titled block of Spektrafilm controls.</summary>
    public sealed record SpektrafilmCatalogueGroup(
        string Id, string TitleKey, IReadOnlyList<SpektrafilmControl> Controls)
    {
        public string Title => LocalizationManager.Tr(TitleKey);
    }

    /// <summary>
    /// The Spektrafilm engine's app-owned tuning catalogue: Film, Print and Scan
    /// controls with their upstream ranges, steps (SpektrafilmControls.kt pin
    /// v1.29.2.3) and section-visibility rules. Unlike <see cref="FotufilmCatalogue"/>
    /// this is static data, not a native query: every control maps directly to a
    /// <see cref="SpektrafilmTuning"/> field, and the labels are localized here
    /// because the engine owns no UI strings.
    /// </summary>
    public static class SpektrafilmCatalogue
    {
        public const string FilmGroup = "film";
        public const string PrintGroup = "print";
        public const string ScanGroup = "scan";

        public static IReadOnlyList<SpektrafilmCatalogueGroup> Groups { get; } = BuildGroups();

        /// <summary>Every control in panel order.</summary>
        public static IReadOnlyList<SpektrafilmControl> Controls { get; } = Flatten(Groups);

        public static SpektrafilmControl? Control(string id)
        {
            foreach (SpektrafilmControl control in Controls)
            {
                if (string.Equals(control.Id, id, StringComparison.Ordinal)) return control;
            }
            return null;
        }

        /// <summary>
        /// The print block only exists for a negative film printed on a paper; a
        /// positive film scans directly and never shows enlarger or chemistry controls.
        /// </summary>
        public static bool IsGroupVisible(string groupId, bool hasPrintPaper) =>
            !string.Equals(groupId, PrintGroup, StringComparison.Ordinal) || hasPrintPaper;

        /// <summary>Mirrors the upstream conditional rendering of a control.</summary>
        internal static bool IsControlVisible(
            SpektrafilmControl control, SpektrafilmTuning tuning, bool directScanAvailable)
        {
            ArgumentNullException.ThrowIfNull(control);
            ArgumentNullException.ThrowIfNull(tuning);
            return control.Visibility switch
            {
                SpektrafilmVisibility.Always => true,
                SpektrafilmVisibility.DirEnabled => tuning.DirEnabled,
                SpektrafilmVisibility.SpectralHanatos => tuning.SpectralMethod == 0,
                SpektrafilmVisibility.InputGamut =>
                    tuning.SpectralMethod == 0 && tuning.InputGamutCompression,
                SpektrafilmVisibility.OutputGamutKnee => tuning.OutputGamutMethod != 1,
                SpektrafilmVisibility.PreflashShifts => tuning.PreflashExposure > 0f,
                SpektrafilmVisibility.PrintChemistry => tuning.PrintChemistryEnabled,
                SpektrafilmVisibility.ScanWhiteLevel =>
                    directScanAvailable && tuning.ScanWhiteCorrection,
                SpektrafilmVisibility.ScanBlackLevel =>
                    directScanAvailable && tuning.ScanBlackCorrection,
                _ => true
            };
        }

        /// <summary>The slider lower bound; a knee limit follows its threshold.</summary>
        internal static double MinimumFor(SpektrafilmControl control, SpektrafilmTuning tuning) =>
            IsKneeLimit(control.Id)
                ? Math.Max(control.Bound.Min, KneeThreshold(control.Id, tuning) + 0.01f)
                : control.Bound.Min;

        public static string FormatValue(SpektrafilmControl control, double value)
        {
            switch (control.Format)
            {
                case SpektrafilmValueFormat.Ev:
                    return value.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture) + " EV";
                case SpektrafilmValueFormat.Cc:
                    return value.ToString("+0;-0;0", CultureInfo.InvariantCulture) + " CC";
                case SpektrafilmValueFormat.Percent:
                    return Math.Round(value * 100, MidpointRounding.AwayFromZero)
                        .ToString(CultureInfo.InvariantCulture) + "%";
                case SpektrafilmValueFormat.Preflash:
                    return value.ToString("0.000000", CultureInfo.InvariantCulture);
                case SpektrafilmValueFormat.Decimal3:
                    return value.ToString("0.000", CultureInfo.InvariantCulture);
                default:
                    return value.ToString("0.00", CultureInfo.InvariantCulture);
            }
        }

        private static bool IsKneeLimit(string id) =>
            id is "inputGamutKneeLimit" or "outputGamutKneeLimit";

        private static float KneeThreshold(string id, SpektrafilmTuning tuning) =>
            id == "inputGamutKneeLimit"
                ? tuning.InputGamutKneeThreshold
                : tuning.OutputGamutKneeThreshold;

        private static IReadOnlyList<SpektrafilmCatalogueGroup> BuildGroups()
        {
            var film = new List<SpektrafilmControl>
            {
                SpektrafilmControl.Number("cameraExposureEv", "CamSpektrafilmFilmExposure", FilmGroup,
                    SpektrafilmLimits.CameraExposureEv, 0.25, SpektrafilmValueFormat.Ev),
                SpektrafilmControl.Number("filmGamma", "CamSpektrafilmFilmGamma", FilmGroup,
                    SpektrafilmLimits.FilmGamma, 0.05, SpektrafilmValueFormat.Decimal2),
                SpektrafilmControl.Choice("filmDyeOrder", "CamSpektrafilmFilmDyeOrder", FilmGroup,
                    DyeOrders()),
                SpektrafilmControl.Flag("dirEnabled", "CamSpektrafilmDirEnabled", FilmGroup, defaultOn: true),
                SpektrafilmControl.Number("dirAmount", "CamSpektrafilmDirAmount", FilmGroup,
                    SpektrafilmLimits.DirAmount, 0.05, SpektrafilmValueFormat.Decimal2,
                    SpektrafilmVisibility.DirEnabled),
                SpektrafilmControl.Number("dirSameLayer", "CamSpektrafilmDirSameLayer", FilmGroup,
                    SpektrafilmLimits.DirSameLayer, 0.05, SpektrafilmValueFormat.Decimal2,
                    SpektrafilmVisibility.DirEnabled),
                SpektrafilmControl.Number("dirInterLayer", "CamSpektrafilmDirInterLayer", FilmGroup,
                    SpektrafilmLimits.DirInterLayer, 0.05, SpektrafilmValueFormat.Decimal2,
                    SpektrafilmVisibility.DirEnabled),
                SpektrafilmControl.Choice("spectralMethod", "CamSpektrafilmSpectralMethod", FilmGroup,
                    new[]
                    {
                        new SpektrafilmChoice("0", 0, "CamSpektrafilmChoiceHanatos", null),
                        new SpektrafilmChoice("1", 1, "CamSpektrafilmChoiceMallett", null)
                    }),
                SpektrafilmControl.Flag("spectralAdaptationWindow", "CamSpektrafilmSpectralWindow",
                    FilmGroup, defaultOn: true, SpektrafilmVisibility.SpectralHanatos),
                SpektrafilmControl.Flag("spectralAdaptationSurface", "CamSpektrafilmSpectralSurface",
                    FilmGroup, defaultOn: false, SpektrafilmVisibility.SpectralHanatos),
                SpektrafilmControl.Number("spectralBlur", "CamSpektrafilmSpectralBlur", FilmGroup,
                    SpektrafilmLimits.SpectralBlur, 0.1, SpektrafilmValueFormat.Decimal2,
                    SpektrafilmVisibility.SpectralHanatos),
                SpektrafilmControl.Flag("inputGamutCompression", "CamSpektrafilmInputGamut",
                    FilmGroup, defaultOn: true, SpektrafilmVisibility.SpectralHanatos),
                SpektrafilmControl.Choice("inputGamutMethod", "CamSpektrafilmGamutAlgorithm",
                    FilmGroup, new[]
                    {
                        new SpektrafilmChoice("0", 0, "CamSpektrafilmChoiceGamutXy", null),
                        new SpektrafilmChoice("1", 1, "CamSpektrafilmChoiceGamutOklch", null)
                    },
                    SpektrafilmVisibility.InputGamut),
                SpektrafilmControl.Number("inputGamutKneeThreshold", "CamSpektrafilmGamutThreshold",
                    FilmGroup, SpektrafilmLimits.GamutKneeThreshold, 0.01,
                    SpektrafilmValueFormat.Decimal2, SpektrafilmVisibility.InputGamut),
                SpektrafilmControl.Number("inputGamutKneeLimit", "CamSpektrafilmGamutLimit",
                    FilmGroup, SpektrafilmLimits.GamutKneeLimit, 0.01,
                    SpektrafilmValueFormat.Decimal2, SpektrafilmVisibility.InputGamut),
                SpektrafilmControl.Number("inputGamutKneePower", "CamSpektrafilmGamutPower",
                    FilmGroup, SpektrafilmLimits.GamutKneePower, 0.1,
                    SpektrafilmValueFormat.Decimal2, SpektrafilmVisibility.InputGamut)
            };

            var print = new List<SpektrafilmControl>
            {
                SpektrafilmControl.Flag("printExposureCompensation", "CamSpektrafilmPrintCompensation",
                    PrintGroup, defaultOn: true),
                SpektrafilmControl.Flag("printNormalizeExposure", "CamSpektrafilmPrintNormalize",
                    PrintGroup, defaultOn: true),
                SpektrafilmControl.Number("printExposure", "CamSpektrafilmPrintExposure", PrintGroup,
                    SpektrafilmLimits.PrintExposure, 0.02, SpektrafilmValueFormat.Decimal2),
                SpektrafilmControl.Number("printYellowShift", "CamSpektrafilmYellowShift", PrintGroup,
                    SpektrafilmLimits.PrintYellowShift, 1, SpektrafilmValueFormat.Cc),
                SpektrafilmControl.Number("printMagentaShift", "CamSpektrafilmMagentaShift", PrintGroup,
                    SpektrafilmLimits.PrintMagentaShift, 1, SpektrafilmValueFormat.Cc),
                SpektrafilmControl.Choice("printDyeOrder", "CamSpektrafilmPrintDyeOrder", PrintGroup,
                    DyeOrders()),
                SpektrafilmControl.Number("preflashExposure", "CamSpektrafilmPreflashExposure", PrintGroup,
                    SpektrafilmLimits.PreflashExposure, 0.0001, SpektrafilmValueFormat.Preflash),
                SpektrafilmControl.Number("preflashYellowShift", "CamSpektrafilmYellowShift", PrintGroup,
                    SpektrafilmLimits.PreflashYellowShift, 1, SpektrafilmValueFormat.Cc,
                    SpektrafilmVisibility.PreflashShifts),
                SpektrafilmControl.Number("preflashMagentaShift", "CamSpektrafilmMagentaShift", PrintGroup,
                    SpektrafilmLimits.PreflashMagentaShift, 1, SpektrafilmValueFormat.Cc,
                    SpektrafilmVisibility.PreflashShifts),
                SpektrafilmControl.Flag("printChemistryEnabled", "CamSpektrafilmPrintChemistry",
                    PrintGroup, defaultOn: false),
                SpektrafilmControl.Number("printGamma", "CamSpektrafilmPrintGamma", PrintGroup,
                    SpektrafilmLimits.PrintGamma, 0.05, SpektrafilmValueFormat.Decimal2,
                    SpektrafilmVisibility.PrintChemistry),
                SpektrafilmControl.Number("printGammaFast", "CamSpektrafilmPrintGammaFast", PrintGroup,
                    SpektrafilmLimits.PrintGammaFast, 0.05, SpektrafilmValueFormat.Decimal2,
                    SpektrafilmVisibility.PrintChemistry),
                SpektrafilmControl.Number("printGammaSlow", "CamSpektrafilmPrintGammaSlow", PrintGroup,
                    SpektrafilmLimits.PrintGammaSlow, 0.05, SpektrafilmValueFormat.Decimal2,
                    SpektrafilmVisibility.PrintChemistry),
                SpektrafilmControl.Number("printGammaRed", "CamSpektrafilmPrintGammaRed", PrintGroup,
                    SpektrafilmLimits.PrintGammaRed, 0.02, SpektrafilmValueFormat.Decimal2,
                    SpektrafilmVisibility.PrintChemistry),
                SpektrafilmControl.Number("printGammaGreen", "CamSpektrafilmPrintGammaGreen", PrintGroup,
                    SpektrafilmLimits.PrintGammaGreen, 0.02, SpektrafilmValueFormat.Decimal2,
                    SpektrafilmVisibility.PrintChemistry),
                SpektrafilmControl.Number("printGammaBlue", "CamSpektrafilmPrintGammaBlue", PrintGroup,
                    SpektrafilmLimits.PrintGammaBlue, 0.02, SpektrafilmValueFormat.Decimal2,
                    SpektrafilmVisibility.PrintChemistry),
                SpektrafilmControl.Number("printDeveloperExhaustion", "CamSpektrafilmDeveloperExhaustion",
                    PrintGroup, SpektrafilmLimits.PrintDeveloperExhaustion, 0.02,
                    SpektrafilmValueFormat.Percent, SpektrafilmVisibility.PrintChemistry)
            };

            var scan = new List<SpektrafilmControl>
            {
                SpektrafilmControl.Flag("scanWhiteCorrection", "CamSpektrafilmScanWhiteCorrection",
                    ScanGroup, defaultOn: false),
                SpektrafilmControl.Number("scanWhiteLevel", "CamSpektrafilmScanWhiteLevel", ScanGroup,
                    SpektrafilmLimits.ScanWhiteLevel, 0.005, SpektrafilmValueFormat.Decimal3,
                    SpektrafilmVisibility.ScanWhiteLevel),
                SpektrafilmControl.Flag("scanBlackCorrection", "CamSpektrafilmScanBlackCorrection",
                    ScanGroup, defaultOn: false),
                SpektrafilmControl.Number("scanBlackLevel", "CamSpektrafilmScanBlackLevel", ScanGroup,
                    SpektrafilmLimits.ScanBlackLevel, 0.005, SpektrafilmValueFormat.Decimal3,
                    SpektrafilmVisibility.ScanBlackLevel),
                SpektrafilmControl.Choice("outputGamutMethod", "CamSpektrafilmOutputGamut", ScanGroup,
                    new[]
                    {
                        new SpektrafilmChoice("0", 0, "CamSpektrafilmChoiceGamutCam16", null),
                        new SpektrafilmChoice("1", 1, "CamSpektrafilmChoiceGamutOff", null),
                        new SpektrafilmChoice("2", 2, "CamSpektrafilmChoiceGamutOklch", null),
                        new SpektrafilmChoice("3", 3, "CamSpektrafilmChoiceGamutAces", null),
                        new SpektrafilmChoice("4", 4, "CamSpektrafilmChoiceGamutOklrab", null),
                        new SpektrafilmChoice("5", 5, "CamSpektrafilmChoiceGamutJzazbz", null)
                    }),
                SpektrafilmControl.Number("outputGamutKneeThreshold", "CamSpektrafilmGamutThreshold",
                    ScanGroup, SpektrafilmLimits.GamutKneeThreshold, 0.01,
                    SpektrafilmValueFormat.Decimal2, SpektrafilmVisibility.OutputGamutKnee),
                SpektrafilmControl.Number("outputGamutKneeLimit", "CamSpektrafilmGamutLimit",
                    ScanGroup, SpektrafilmLimits.GamutKneeLimit, 0.01,
                    SpektrafilmValueFormat.Decimal2, SpektrafilmVisibility.OutputGamutKnee),
                SpektrafilmControl.Number("outputGamutKneePower", "CamSpektrafilmGamutPower",
                    ScanGroup, SpektrafilmLimits.GamutKneePower, 0.1,
                    SpektrafilmValueFormat.Decimal2, SpektrafilmVisibility.OutputGamutKnee)
            };

            return new[]
            {
                new SpektrafilmCatalogueGroup(FilmGroup, "CamSpektrafilmGroupFilm", film),
                new SpektrafilmCatalogueGroup(PrintGroup, "CamSpektrafilmGroupPrint", print),
                new SpektrafilmCatalogueGroup(ScanGroup, "CamSpektrafilmGroupScan", scan)
            };
        }

        private static IReadOnlyList<SpektrafilmChoice> DyeOrders()
        {
            var choices = new SpektrafilmChoice[6];
            for (int i = 0; i < choices.Length; i++)
            {
                string name = SpektrafilmTuning.DyeOrderName(i);
                choices[i] = new SpektrafilmChoice(name, i, null, name);
            }
            return choices;
        }

        private static IReadOnlyList<SpektrafilmControl> Flatten(
            IReadOnlyList<SpektrafilmCatalogueGroup> groups)
        {
            var controls = new List<SpektrafilmControl>();
            foreach (SpektrafilmCatalogueGroup group in groups) controls.AddRange(group.Controls);
            return controls;
        }
    }
}

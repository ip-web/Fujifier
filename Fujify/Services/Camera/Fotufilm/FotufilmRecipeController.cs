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
using Fujify.Localization;

namespace Fujify.Services.Camera.Fotufilm
{
    /// <summary>
    /// Owns one stock's catalogue and edit document. Applying a control value updates the
    /// sparse document, persists it through the caller's callback and, for choices that can
    /// change what the medium offers, reloads the catalogue.
    ///
    /// Independent C# reimplementation of Photon Camera's Apache-2.0 `FotufilmControls.kt`
    /// document-edit rules. Upstream shows the film controls plus the medium's adjustments and
    /// leaves light/exposure, metering and grain to the RAW pipeline; this controller mirrors
    /// that and additionally omits the grain section (grain is a spatial stage this camera
    /// does not apply yet).
    /// </summary>
    internal sealed class FotufilmRecipeController
    {
        public const string PushField = "push";
        public const string StockField = "stock";
        public const string CameraPreflashField = "cameraPreflash";

        /// <summary>
        /// The catalogue's film-gauge picker. The camera already owns the capture format (top-bar
        /// badge and the app-level format setting), so this duplicate is never shown in the camera
        /// panel; the engine document default is untouched.
        /// </summary>
        public const string FormatField = "gauge";

        /// <summary>Sections shown in the panel, in order; filmGrain and lightExposure are excluded.</summary>
        private static readonly string[] SectionOrder =
        {
            "filmStock", "filmLab", "filmEmulsion", "printPaper", "printLamp", "filmHalation"
        };

        private readonly Func<string, string?> _catalogueLoader;
        private readonly Action<string?>? _persist;

        public FotufilmRecipeController(
            string stockId,
            string? documentJson,
            Func<string, string?> catalogueLoader,
            Action<string?>? persist = null)
        {
            if (string.IsNullOrWhiteSpace(stockId)) throw new ArgumentException("A stock id is required.", nameof(stockId));
            StockId = stockId;
            _catalogueLoader = catalogueLoader ?? throw new ArgumentNullException(nameof(catalogueLoader));
            _persist = persist;
            Document = FotufilmEditDocument.TryParse(documentJson, stockId, out _)
                ?? new FotufilmEditDocument(stockId);
        }

        public string StockId { get; private set; }

        public FotufilmEditDocument Document { get; private set; }

        public FotufilmCatalogue? Catalogue { get; private set; }

        /// <summary>The document as persisted in the recipe, or null when it rests at the engine default.</summary>
        public string? PersistableDocumentJson => Document.IsEmpty ? null : Document.ToJson();

        /// <summary>Loads the catalogue for the current stock and document.</summary>
        public bool TryLoad(out string? error)
        {
            error = null;
            string? json = _catalogueLoader(Document.ToJson());
            FotufilmCatalogue? catalogue = FotufilmCatalogue.TryParse(json, out error);
            if (catalogue == null) return false;
            Catalogue = catalogue;
            return true;
        }

        /// <summary>Reloads the catalogue after an edit that can change availability or choices.</summary>
        public bool ReloadCatalogue() => TryLoad(out _);

        /// <summary>
        /// Applies a slider value. The value is clamped to the track; the resting value clears the
        /// field, as upstream stores it. Push/pull only selects one of its published development
        /// stops — the curves are discrete, never interpolated.
        /// </summary>
        public bool ApplyNumber(string field, double value)
        {
            FotufilmControl? control = Catalogue?.Control(field);
            if (control == null || control.Scale == null ||
                control.Kind is not (FotufilmControlKind.Slider or FotufilmControlKind.Chips))
            {
                return false;
            }
            if (!double.IsFinite(value)) return false;

            FotufilmScale scale = control.Scale;
            double bounded = Math.Clamp(value, scale.Min, scale.Max);
            if (field == PushField)
            {
                double? stop = scale.Stops
                    .Cast<double?>()
                    .FirstOrDefault(candidate => FotufilmControlFormatting.MatchesDevelopmentStop(candidate!.Value, bounded));
                if (stop == null) return false;
                bounded = stop.Value;
            }

            Document = bounded == scale.Neutral
                ? Document.Without(field)
                : Document.With(field, new FotufilmNumber(bounded));
            Persist();
            return true;
        }

        /// <summary>Applies a toggle. The resting state clears the field.</summary>
        public bool ApplyFlag(string field, bool on)
        {
            FotufilmControl? control = Catalogue?.Control(field);
            if (control == null || control.Kind != FotufilmControlKind.Toggle) return false;

            Document = on == control.RestingOn
                ? Document.Without(field)
                : Document.With(field, new FotufilmFlag(on));
            AfterDiscreteEdit();
            return true;
        }

        /// <summary>Applies a menu choice. The default choice clears the field.</summary>
        public bool ApplyChoice(string field, string? id)
        {
            FotufilmControl? control = Catalogue?.Control(field);
            if (control == null || control.Kind != FotufilmControlKind.Menu || string.IsNullOrEmpty(id))
            {
                return false;
            }
            if (!control.Choices.Any(choice => string.Equals(choice.Id, id, StringComparison.Ordinal)))
            {
                return false;
            }

            Document = string.Equals(id, control.DefaultChoice, StringComparison.Ordinal)
                ? Document.Without(field)
                : Document.With(field, new FotufilmChoice(id!));
            AfterDiscreteEdit();
            return true;
        }

        /// <summary>Clears the document back to the selected stock's engine defaults.</summary>
        public bool Reset()
        {
            if (Document.IsEmpty) return false;
            Document = new FotufilmEditDocument(StockId);
            ReloadCatalogue();
            Persist();
            return true;
        }

        /// <summary>
        /// Moves to another stock. A stock change loads that stock's default document, so values
        /// the new film cannot take never leak into the catalogue.
        /// </summary>
        public bool SetStock(string stockId)
        {
            if (string.IsNullOrWhiteSpace(stockId) || string.Equals(stockId, StockId, StringComparison.Ordinal))
            {
                return false;
            }
            StockId = stockId;
            Document = new FotufilmEditDocument(stockId);
            ReloadCatalogue();
            Persist();
            return true;
        }

        /// <summary>
        /// Whether a control belongs in the panel: it must be available, of a rendered kind, in a
        /// shown section (or the film preflash), not the camera-owned format picker, and its parent
        /// (if any) must have moved.
        /// </summary>
        public bool IsControlVisible(FotufilmControl control)
        {
            if (!control.Available || control.Kind == FotufilmControlKind.Other) return false;
            if (string.Equals(control.Field, StockField, StringComparison.Ordinal)) return false;
            if (string.Equals(control.Field, FormatField, StringComparison.Ordinal)) return false;
            bool shownSection = control.Field == CameraPreflashField ||
                                Array.IndexOf(SectionOrder, control.Section) >= 0;
            if (!shownSection) return false;
            if (control.FoldsUnder != null && !Document.Values.ContainsKey(control.FoldsUnder)) return false;
            return true;
        }

        /// <summary>The visible controls grouped by catalogue section, in panel order.</summary>
        public IReadOnlyList<FotufilmControlGroupData> VisibleGroups()
        {
            if (Catalogue == null) return Array.Empty<FotufilmControlGroupData>();

            var visible = Catalogue.Controls.Where(IsControlVisible).ToList();
            if (visible.Count == 0) return Array.Empty<FotufilmControlGroupData>();

            var groups = new List<FotufilmControlGroupData>(SectionOrder.Length);
            foreach (string section in SectionOrder)
            {
                var controls = visible
                    .Where(control => string.Equals(control.Section, section, StringComparison.Ordinal))
                    .ToList();
                if (section == "filmStock")
                {
                    // The film preflash exposes the stock itself; upstream shows it with the
                    // film/stock controls rather than in the light/exposure block.
                    foreach (FotufilmControl preflash in visible.Where(control =>
                                 control.Field == CameraPreflashField))
                    {
                        if (!controls.Contains(preflash)) controls.Add(preflash);
                    }
                }
                if (controls.Count == 0) continue;
                string title = controls[0].SectionTitle;
                if (string.IsNullOrWhiteSpace(title)) title = section;
                groups.Add(new FotufilmControlGroupData(section, title, controls));
            }
            return groups;
        }

        private void AfterDiscreteEdit()
        {
            ReloadCatalogue();
            Persist();
        }

        private void Persist() => _persist?.Invoke(PersistableDocumentJson);
    }

    /// <summary>One titled block of catalogue controls.</summary>
    internal sealed record FotufilmControlGroupData(
        string Section, string Title, IReadOnlyList<FotufilmControl> Controls);

    /// <summary>Formats a slider value in the unit its catalogue scale declares.</summary>
    public static class FotufilmControlFormatting
    {
        private const double OffTolerance = 1e-4;

        public static string FormatValue(FotufilmScale scale, double value)
        {
            switch (scale.Unit)
            {
                case "multiplier":
                    return "×" + value.ToString("0.00", CultureInfo.InvariantCulture);
                case "percent":
                    return Math.Round(value * 100, MidpointRounding.AwayFromZero)
                        .ToString(CultureInfo.InvariantCulture) + "%";
                case "stops":
                    return SignedStops(value);
                case "stopsFromOff":
                    return value <= scale.Min + OffTolerance
                        ? LocalizationManager.Tr("CamFotufilmValueOff")
                        : SignedStops(value);
                case "signed":
                    return value.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture);
                case "years":
                    return LocalizationManager.TrFormat(
                        "CamFotufilmValueYears", Number(value, "0.#"));
                case "micrometers":
                    return Math.Round(value, MidpointRounding.AwayFromZero)
                        .ToString(CultureInfo.InvariantCulture) + " µm";
                case "printerPoints":
                    return Math.Round(value, MidpointRounding.AwayFromZero)
                        .ToString(CultureInfo.InvariantCulture);
                default:
                    return value.ToString("0.00", CultureInfo.InvariantCulture);
            }
        }

        /// <summary>Matches FilmStock::supportsDevelopment / developmentCondition in PushPull.cpp.</summary>
        public static bool MatchesDevelopmentStop(double stop, double value) =>
            stop == 0 ? value == 0 : Math.Abs(stop - value) <= OffTolerance;

        private static string SignedStops(double value) =>
            value.ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture) + " EV";

        private static string Number(double value, string format) =>
            value.ToString(format, CultureInfo.InvariantCulture);
    }
}
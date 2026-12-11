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
using System.Text.Json;

namespace Fujify.Services.Camera.Fotufilm
{
    /// <summary>
    /// The Fotufilm engine's recipe controls for one stock under one document, as the vendored
    /// `ff_catalogue` reports them. This is an independent C# reimplementation of Photon
    /// Camera's Apache-2.0 `FotufilmCatalogue.kt` (the Android surface of upstream
    /// `EditorControlCatalogue`). Titles, labels and section names are upstream's English film
    /// terminology and are shown as-is; only labels owned by this app are localized.
    /// </summary>
    public sealed class FotufilmCatalogue
    {
        private FotufilmCatalogue(
            string stockId,
            string? formatId,
            string? paperId,
            string? digitalReference,
            string? documentError,
            IReadOnlyList<FotufilmControl> controls)
        {
            StockId = stockId;
            FormatId = formatId;
            PaperId = paperId;
            DigitalReference = digitalReference;
            DocumentError = documentError;
            Controls = controls;
        }

        public string StockId { get; }
        public string? FormatId { get; }
        public string? PaperId { get; }
        public string? DigitalReference { get; }

        /// <summary>Why the engine's options mapping rejects the document, or null when it accepts it.</summary>
        public string? DocumentError { get; }

        public IReadOnlyList<FotufilmControl> Controls { get; }

        public FotufilmControl? Control(string field)
        {
            foreach (FotufilmControl control in Controls)
            {
                if (string.Equals(control.Field, field, StringComparison.Ordinal)) return control;
            }
            return null;
        }

        /// <summary>Parses the native catalogue JSON; returns null with a reason on malformed input.</summary>
        public static FotufilmCatalogue? TryParse(string? json, out string? error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(json))
            {
                error = "The Fotufilm catalogue is empty.";
                return null;
            }
            try
            {
                using var document = JsonDocument.Parse(json);
                JsonElement root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object ||
                    !root.TryGetProperty("controls", out JsonElement controlsElement) ||
                    controlsElement.ValueKind != JsonValueKind.Array)
                {
                    error = "The Fotufilm catalogue has no controls array.";
                    return null;
                }

                var controls = new List<FotufilmControl>(controlsElement.GetArrayLength());
                foreach (JsonElement element in controlsElement.EnumerateArray())
                {
                    FotufilmControl? control = ParseControl(element, out string? controlError);
                    if (control == null)
                    {
                        error = controlError;
                        return null;
                    }
                    controls.Add(control);
                }

                return new FotufilmCatalogue(
                    ReadString(root, "stock") ?? string.Empty,
                    ReadString(root, "format"),
                    ReadString(root, "paper"),
                    ReadString(root, "digitalReference"),
                    ReadString(root, "documentError"),
                    controls);
            }
            catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException)
            {
                error = exception.Message;
                return null;
            }
        }

        private static FotufilmControl? ParseControl(JsonElement json, out string? error)
        {
            error = null;
            string field = ReadString(json, "field") ?? string.Empty;
            if (field.Length == 0)
            {
                error = "A Fotufilm catalogue control has no field id.";
                return null;
            }

            string kindName = ReadString(json, "kind") ?? string.Empty;
            FotufilmControlKind kind;
            FotufilmScale? scale = null;
            IReadOnlyList<FotufilmChip> chips = Array.Empty<FotufilmChip>();
            bool restingOn = false;
            string menu = string.Empty;
            IReadOnlyList<FotufilmMenuChoice> choices = Array.Empty<FotufilmMenuChoice>();
            string defaultChoice = string.Empty;
            switch (kindName)
            {
                case "slider":
                    kind = FotufilmControlKind.Slider;
                    scale = ParseScale(json, out error);
                    if (scale == null) return null;
                    break;
                case "chips":
                    kind = FotufilmControlKind.Chips;
                    scale = ParseScale(json, out error);
                    if (scale == null) return null;
                    chips = ParseChips(json);
                    break;
                case "toggle":
                    kind = FotufilmControlKind.Toggle;
                    restingOn = ReadBool(json, "restingOn");
                    break;
                case "menu":
                    kind = FotufilmControlKind.Menu;
                    menu = ReadString(json, "menu") ?? string.Empty;
                    choices = ParseChoices(json);
                    defaultChoice = ReadString(json, "defaultChoice") ?? string.Empty;
                    break;
                default:
                    // takeover / curve panels are drawn by the host UI, not the catalogue.
                    kind = FotufilmControlKind.Other;
                    break;
            }

            FotufilmEditValue? value = null;
            if (json.TryGetProperty("value", out JsonElement valueElement) &&
                valueElement.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
            {
                value = FotufilmEditValue.FromJson(valueElement, out string? valueError);
                if (value == null)
                {
                    error = $"Fotufilm catalogue control {field}: {valueError}";
                    return null;
                }
            }

            return new FotufilmControl(
                field,
                ReadString(json, "title") ?? field,
                ReadString(json, "detail") ?? string.Empty,
                ReadString(json, "section") ?? string.Empty,
                ReadString(json, "sectionTitle") ?? string.Empty,
                ReadString(json, "group") ?? string.Empty,
                kind,
                scale,
                chips,
                restingOn,
                menu,
                choices,
                defaultChoice,
                ReadString(json, "availability") ?? string.Empty,
                ReadString(json, "foldsUnder"),
                ReadString(json, "persistence") ?? string.Empty,
                value,
                ReadBool(json, "isSet"),
                ReadBool(json, "moved"),
                ReadBool(json, "admitted"),
                ReadBool(json, "offered"),
                ReadBool(json, "available"));
        }

        private static FotufilmScale? ParseScale(JsonElement json, out string? error)
        {
            error = null;
            if (!json.TryGetProperty("scale", out JsonElement scale) ||
                scale.ValueKind != JsonValueKind.Object)
            {
                error = "A Fotufilm catalogue slider has no scale.";
                return null;
            }
            var stops = new List<double>();
            if (scale.TryGetProperty("stops", out JsonElement stopsElement) &&
                stopsElement.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement stop in stopsElement.EnumerateArray())
                {
                    if (stop.ValueKind == JsonValueKind.Number) stops.Add(stop.GetDouble());
                }
            }
            return new FotufilmScale(
                ReadDouble(scale, "min"),
                ReadDouble(scale, "max"),
                ReadDouble(scale, "neutral"),
                ReadString(scale, "unit") ?? string.Empty,
                stops,
                ReadDouble(scale, "admittedMin", ReadDouble(scale, "min")),
                ReadDouble(scale, "admittedMax", ReadDouble(scale, "max")));
        }

        private static IReadOnlyList<FotufilmChip> ParseChips(JsonElement json)
        {
            if (!json.TryGetProperty("chips", out JsonElement chips) ||
                chips.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<FotufilmChip>();
            }
            var parsed = new List<FotufilmChip>(chips.GetArrayLength());
            foreach (JsonElement chip in chips.EnumerateArray())
            {
                parsed.Add(new FotufilmChip(
                    ReadDouble(chip, "value"),
                    ReadString(chip, "label") ?? string.Empty));
            }
            return parsed;
        }

        private static IReadOnlyList<FotufilmMenuChoice> ParseChoices(JsonElement json)
        {
            if (!json.TryGetProperty("choices", out JsonElement choices) ||
                choices.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<FotufilmMenuChoice>();
            }
            var parsed = new List<FotufilmMenuChoice>(choices.GetArrayLength());
            foreach (JsonElement choice in choices.EnumerateArray())
            {
                double? value = choice.TryGetProperty("value", out JsonElement valueElement) &&
                                valueElement.ValueKind == JsonValueKind.Number
                    ? valueElement.GetDouble()
                    : null;
                parsed.Add(new FotufilmMenuChoice(
                    ReadString(choice, "id") ?? string.Empty,
                    ReadString(choice, "label") ?? string.Empty,
                    ReadString(choice, "detail") ?? string.Empty,
                    value));
            }
            return parsed;
        }

        internal static string? ReadString(JsonElement element, string name) =>
            element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;

        internal static bool ReadBool(JsonElement element, string name) =>
            element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.True;

        internal static double ReadDouble(JsonElement element, string name, double fallback = 0) =>
            element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number
                ? value.GetDouble()
                : fallback;
    }

    public enum FotufilmControlKind
    {
        Slider,
        Chips,
        Toggle,
        Menu,
        Other
    }

    /// <summary>A slider/chips track: range, resting value, unit and the admitted sub-range.</summary>
    public sealed class FotufilmScale
    {
        public FotufilmScale(
            double min,
            double max,
            double neutral,
            string unit,
            IReadOnlyList<double> stops,
            double admittedMin,
            double admittedMax)
        {
            Min = min;
            Max = max;
            Neutral = neutral;
            Unit = unit;
            Stops = stops;
            AdmittedMin = admittedMin;
            AdmittedMax = admittedMax;
        }

        public double Min { get; }
        public double Max { get; }
        public double Neutral { get; }

        /// <summary>`EditorControlUnit` raw value: multiplier, stops, stopsFromOff, signed, percent, years, …</summary>
        public string Unit { get; }

        /// <summary>Suggested detents; empty for a continuous track.</summary>
        public IReadOnlyList<double> Stops { get; }

        public double AdmittedMin { get; }
        public double AdmittedMax { get; }
    }

    public sealed record FotufilmChip(double Value, string Label);

    public sealed record FotufilmMenuChoice(string Id, string Label, string Detail, double? Value);

    /// <summary>One catalogue control resolved for the current document and output medium.</summary>
    public sealed class FotufilmControl
    {
        public FotufilmControl(
            string field,
            string title,
            string detail,
            string section,
            string sectionTitle,
            string group,
            FotufilmControlKind kind,
            FotufilmScale? scale,
            IReadOnlyList<FotufilmChip> chips,
            bool restingOn,
            string menu,
            IReadOnlyList<FotufilmMenuChoice> choices,
            string defaultChoice,
            string availability,
            string? foldsUnder,
            string persistence,
            FotufilmEditValue? value,
            bool isSet,
            bool moved,
            bool admitted,
            bool offered,
            bool available)
        {
            Field = field;
            Title = title;
            Detail = detail;
            Section = section;
            SectionTitle = sectionTitle;
            Group = group;
            Kind = kind;
            Scale = scale;
            Chips = chips;
            RestingOn = restingOn;
            Menu = menu;
            Choices = choices;
            DefaultChoice = defaultChoice;
            Availability = availability;
            FoldsUnder = foldsUnder;
            Persistence = persistence;
            Value = value;
            IsSet = isSet;
            Moved = moved;
            Admitted = admitted;
            Offered = offered;
            Available = available;
        }

        public string Field { get; }
        public string Title { get; }
        public string Detail { get; }
        public string Section { get; }
        public string SectionTitle { get; }
        public string Group { get; }
        public FotufilmControlKind Kind { get; }
        public FotufilmScale? Scale { get; }
        public IReadOnlyList<FotufilmChip> Chips { get; }
        public bool RestingOn { get; }

        /// <summary>"fixed" or the dynamic menu name (stocks, gauges, papers, viewingLights, shutterTimes).</summary>
        public string Menu { get; }

        public IReadOnlyList<FotufilmMenuChoice> Choices { get; }
        public string DefaultChoice { get; }
        public string Availability { get; }

        /// <summary>The parent field this control only shows under once the parent has moved.</summary>
        public string? FoldsUnder { get; }

        public string Persistence { get; }
        public FotufilmEditValue? Value { get; }
        public bool IsSet { get; }
        public bool Moved { get; }
        public bool Admitted { get; }
        public bool Offered { get; }
        public bool Available { get; }
    }
}
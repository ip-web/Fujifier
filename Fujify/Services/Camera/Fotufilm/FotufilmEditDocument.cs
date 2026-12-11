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
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Fujify.Services.Camera.Fotufilm
{
    /// <summary>
    /// One Fotufilm edit: the film under `"stock"` plus a sparse map of control field ids
    /// (`EditorControlField` raw values) to the values the catalogue declares. A field that
    /// rests at its catalogue default is absent; an empty document is the engine default.
    ///
    /// Independent C# reimplementation of Photon Camera's Apache-2.0 `FotufilmDocument.kt`
    /// (itself the Codable form of upstream `EditDocument`). Keys are serialized sorted so
    /// equal edits produce equal JSON, which the preview-LUT cache keys on.
    /// </summary>
    public sealed class FotufilmEditDocument
    {
        public const string StockField = "stock";

        private readonly SortedDictionary<string, FotufilmEditValue> _values;

        public FotufilmEditDocument(string stockId, IEnumerable<KeyValuePair<string, FotufilmEditValue>>? values = null)
        {
            StockId = stockId;
            _values = new SortedDictionary<string, FotufilmEditValue>(StringComparer.Ordinal);
            if (values == null) return;
            foreach (var pair in values)
            {
                if (pair.Key == StockField) continue;
                _values[pair.Key] = pair.Value;
            }
        }

        public string StockId { get; }

        public IReadOnlyDictionary<string, FotufilmEditValue> Values => _values;

        public bool IsEmpty => _values.Count == 0;

        public FotufilmEditValue? this[string field] =>
            _values.TryGetValue(field, out FotufilmEditValue? value) ? value : null;

        public double? Number(string field) =>
            _values.TryGetValue(field, out FotufilmEditValue? value) && value is FotufilmNumber number
                ? number.Value
                : null;

        public bool? Flag(string field) =>
            _values.TryGetValue(field, out FotufilmEditValue? value) && value is FotufilmFlag flag
                ? flag.Value
                : null;

        public string? Choice(string field) =>
            _values.TryGetValue(field, out FotufilmEditValue? value) && value is FotufilmChoice choice
                ? choice.Id
                : null;

        public FotufilmEditDocument With(string field, FotufilmEditValue value)
        {
            if (field == StockField) throw new ArgumentException("Change the film with WithStock.", nameof(field));
            var copy = new SortedDictionary<string, FotufilmEditValue>(_values, StringComparer.Ordinal)
            {
                [field] = value
            };
            return new FotufilmEditDocument(StockId, copy);
        }

        public FotufilmEditDocument Without(string field)
        {
            if (!_values.ContainsKey(field)) return this;
            var copy = new SortedDictionary<string, FotufilmEditValue>(_values, StringComparer.Ordinal);
            copy.Remove(field);
            return new FotufilmEditDocument(StockId, copy);
        }

        public FotufilmEditDocument WithStock(string stockId) =>
            new(stockId, _values);

        /// <summary>Serializes the document; keys are sorted and the stock is always present.</summary>
        public string ToJson()
        {
            using var buffer = new MemoryStream();
            using (var writer = new Utf8JsonWriter(buffer))
            {
                writer.WriteStartObject();
                writer.WriteString(StockField, StockId);
                foreach (var pair in _values)
                {
                    writer.WritePropertyName(pair.Key);
                    pair.Value.Write(writer);
                }
                writer.WriteEndObject();
            }
            return Encoding.UTF8.GetString(buffer.ToArray());
        }

        /// <summary>
        /// Reads <see cref="ToJson"/>'s form, decoding each value as upstream `EditDocument`
        /// does: a flag, a number, a string, a list of strings, else a list of numbers.
        /// <paramref name="fallbackStockId"/> names the film when the JSON carries none.
        /// Returns null (with a reason) for malformed JSON instead of throwing.
        /// </summary>
        public static FotufilmEditDocument? TryParse(string? json, string? fallbackStockId, out string? error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(json))
            {
                if (string.IsNullOrWhiteSpace(fallbackStockId))
                {
                    error = "The Fotufilm document names no film.";
                    return null;
                }
                return new FotufilmEditDocument(fallbackStockId!);
            }

            try
            {
                using var document = JsonDocument.Parse(json);
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                {
                    error = "The Fotufilm document is not a JSON object.";
                    return null;
                }

                var root = document.RootElement;
                string? stock = root.TryGetProperty(StockField, out JsonElement stockElement) &&
                                 stockElement.ValueKind == JsonValueKind.String
                    ? stockElement.GetString()
                    : null;
                if (string.IsNullOrEmpty(stock)) stock = fallbackStockId;
                if (string.IsNullOrEmpty(stock))
                {
                    error = "The Fotufilm document names no film.";
                    return null;
                }

                var values = new List<KeyValuePair<string, FotufilmEditValue>>();
                foreach (JsonProperty property in root.EnumerateObject())
                {
                    if (property.Name == StockField) continue;
                    FotufilmEditValue? value = FotufilmEditValue.FromJson(property.Value, out string? valueError);
                    if (value == null)
                    {
                        error = $"Fotufilm field {property.Name}: {valueError}";
                        return null;
                    }
                    values.Add(new KeyValuePair<string, FotufilmEditValue>(property.Name, value));
                }
                return new FotufilmEditDocument(stock!, values);
            }
            catch (JsonException exception)
            {
                error = exception.Message;
                return null;
            }
        }

        public override string ToString() => ToJson();

        public bool SameAs(FotufilmEditDocument? other)
        {
            if (other == null || other.StockId != StockId || other._values.Count != _values.Count) return false;
            foreach (var pair in _values)
            {
                if (!other._values.TryGetValue(pair.Key, out FotufilmEditValue? value) || !value.Equals(pair.Value))
                {
                    return false;
                }
            }
            return true;
        }
    }

    /// <summary>One value in a <see cref="FotufilmEditDocument"/>.</summary>
    public abstract class FotufilmEditValue
    {
        internal abstract void Write(Utf8JsonWriter writer);

        internal static FotufilmEditValue? FromJson(JsonElement element, out string? error)
        {
            error = null;
            switch (element.ValueKind)
            {
                case JsonValueKind.True:
                case JsonValueKind.False:
                    return new FotufilmFlag(element.GetBoolean());
                case JsonValueKind.Number:
                    double number = element.GetDouble();
                    if (!double.IsFinite(number))
                    {
                        error = "is not finite.";
                        return null;
                    }
                    return new FotufilmNumber(number);
                case JsonValueKind.String:
                    return new FotufilmChoice(element.GetString()!);
                case JsonValueKind.Array:
                    var items = element.EnumerateArray().ToArray();
                    if (items.All(item => item.ValueKind == JsonValueKind.String))
                    {
                        return new FotufilmChoices(items.Select(item => item.GetString()!).ToArray());
                    }
                    var points = new List<double>(items.Length);
                    foreach (JsonElement item in items)
                    {
                        if (item.ValueKind != JsonValueKind.Number)
                        {
                            error = "holds a value that is neither choice nor number.";
                            return null;
                        }
                        points.Add(item.GetDouble());
                    }
                    return new FotufilmCurve(points);
                default:
                    error = "is not a flag, number, choice, choice list or curve.";
                    return null;
            }
        }

        protected static string FormatNumber(double value) =>
            value.ToString("R", CultureInfo.InvariantCulture);
    }

    public sealed class FotufilmNumber : FotufilmEditValue
    {
        public FotufilmNumber(double value) => Value = value;

        public double Value { get; }

        internal override void Write(Utf8JsonWriter writer) => writer.WriteNumberValue(Value);

        public override bool Equals(object? obj) => obj is FotufilmNumber other && other.Value.Equals(Value);

        public override int GetHashCode() => Value.GetHashCode();

        public override string ToString() => FormatNumber(Value);
    }

    public sealed class FotufilmFlag : FotufilmEditValue
    {
        public FotufilmFlag(bool value) => Value = value;

        public bool Value { get; }

        internal override void Write(Utf8JsonWriter writer) => writer.WriteBooleanValue(Value);

        public override bool Equals(object? obj) => obj is FotufilmFlag other && other.Value == Value;

        public override int GetHashCode() => Value.GetHashCode();

        public override string ToString() => Value ? "true" : "false";
    }

    public sealed class FotufilmChoice : FotufilmEditValue
    {
        public FotufilmChoice(string id) => Id = id;

        public string Id { get; }

        internal override void Write(Utf8JsonWriter writer) => writer.WriteStringValue(Id);

        public override bool Equals(object? obj) => obj is FotufilmChoice other && other.Id == Id;

        public override int GetHashCode() => Id.GetHashCode();

        public override string ToString() => Id;
    }

    public sealed class FotufilmChoices : FotufilmEditValue
    {
        public FotufilmChoices(IReadOnlyList<string> ids) => Ids = ids;

        public IReadOnlyList<string> Ids { get; }

        internal override void Write(Utf8JsonWriter writer)
        {
            writer.WriteStartArray();
            foreach (string id in Ids) writer.WriteStringValue(id);
            writer.WriteEndArray();
        }

        public override bool Equals(object? obj) =>
            obj is FotufilmChoices other && other.Ids.SequenceEqual(Ids);

        public override int GetHashCode()
        {
            int hash = 17;
            foreach (string id in Ids) hash = hash * 31 + id.GetHashCode();
            return hash;
        }
    }

    public sealed class FotufilmCurve : FotufilmEditValue
    {
        public FotufilmCurve(IReadOnlyList<double> points) => Points = points;

        public IReadOnlyList<double> Points { get; }

        internal override void Write(Utf8JsonWriter writer)
        {
            writer.WriteStartArray();
            foreach (double point in Points) writer.WriteNumberValue(point);
            writer.WriteEndArray();
        }

        public override bool Equals(object? obj) =>
            obj is FotufilmCurve other && other.Points.SequenceEqual(Points);

        public override int GetHashCode()
        {
            int hash = 19;
            foreach (double point in Points) hash = hash * 31 + point.GetHashCode();
            return hash;
        }
    }
}
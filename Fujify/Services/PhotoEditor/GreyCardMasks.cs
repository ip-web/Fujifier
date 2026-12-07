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
using System.Text.Json.Serialization;

namespace Fujify.Services.PhotoEditor
{
    /// <summary>M2: how a component joins what is before it.</summary>
    public enum GreyCardMaskMode
    {
        Add,
        Subtract,
        Intersect
    }

    /// <summary>M2: what a brush stroke does to the mask under it.</summary>
    public enum GreyCardMaskStrokeOp
    {
        Add,
        Subtract,
        Erase
    }

    /// <summary>
    /// M2: a position in the masks' units, u across and v down, both in
    /// units of the developed picture's width (so v runs 0..aspect).
    /// Serialized as the two-number array the Rust model reads.
    /// </summary>
    [JsonConverter(typeof(GreyCardMaskPointConverter))]
    public readonly record struct GreyCardMaskPoint(double U, double V)
    {
        public override string ToString() => FormattableString.Invariant($"[{U}, {V}]");
    }

    /// <summary>M2: <c>[u, v]</c>, exactly the array the Rust side writes.</summary>
    internal sealed class GreyCardMaskPointConverter : JsonConverter<GreyCardMaskPoint>
    {
        public GreyCardMaskPointConverter()
        {
        }

        public override GreyCardMaskPoint Read(
            ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.StartArray)
            {
                throw new JsonException("a mask point is a two-number array [u, v]");
            }
            reader.Read();
            if (reader.TokenType != JsonTokenType.Number)
            {
                throw new JsonException("a mask point starts with a number");
            }
            double u = reader.GetDouble();
            reader.Read();
            if (reader.TokenType != JsonTokenType.Number)
            {
                throw new JsonException("a mask point's second value is a number");
            }
            double v = reader.GetDouble();
            reader.Read();
            if (reader.TokenType != JsonTokenType.EndArray)
            {
                throw new JsonException("a mask point is a two-number array [u, v]");
            }
            return new GreyCardMaskPoint(u, v);
        }

        public override void Write(
            Utf8JsonWriter writer, GreyCardMaskPoint value, JsonSerializerOptions options)
        {
            writer.WriteStartArray();
            writer.WriteNumberValue(value.U);
            writer.WriteNumberValue(value.V);
            writer.WriteEndArray();
        }
    }

    /// <summary>
    /// M2: a shape's control points. The <c>kind</c> discriminator picks
    /// the class, and each derived type carries only its own fields.
    /// </summary>
    [JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
    [JsonDerivedType(typeof(GreyCardLinearMaskShape), "linear")]
    [JsonDerivedType(typeof(GreyCardRadialMaskShape), "radial")]
    [JsonDerivedType(typeof(GreyCardBrushMaskShape), "brush")]
    [JsonDerivedType(typeof(GreyCardLuminanceMaskShape), "luminance")]
    [JsonDerivedType(typeof(GreyCardColorMaskShape), "color")]
    public abstract class GreyCardMaskShape
    {
    }

    /// <summary>M2: whole on the <see cref="From"/> side of the line
    /// through it, nothing beyond the like line through
    /// <see cref="To"/>, eased between.</summary>
    public sealed class GreyCardLinearMaskShape : GreyCardMaskShape
    {
        public GreyCardLinearMaskShape()
        {
        }

        public GreyCardLinearMaskShape(GreyCardMaskPoint from, GreyCardMaskPoint to)
        {
            From = from;
            To = to;
        }

        public GreyCardLinearMaskShape(double fromU, double fromV, double toU, double toV)
            : this(new GreyCardMaskPoint(fromU, fromV), new GreyCardMaskPoint(toU, toV))
        {
        }

        [JsonPropertyName("from")]
        public GreyCardMaskPoint From { get; set; }

        [JsonPropertyName("to")]
        public GreyCardMaskPoint To { get; set; }
    }

    /// <summary>M2: one inside an ellipse at <see cref="Center"/> with
    /// <see cref="Radius"/> along its own axes, turned by
    /// <see cref="Angle"/> degrees, fading over the outer
    /// <see cref="Feather"/> fraction.</summary>
    public sealed class GreyCardRadialMaskShape : GreyCardMaskShape
    {
        public GreyCardRadialMaskShape()
        {
        }

        public GreyCardRadialMaskShape(
            GreyCardMaskPoint center, GreyCardMaskPoint radius, double angle = 0.0, double feather = 0.0)
        {
            Center = center;
            Radius = radius;
            Angle = angle;
            Feather = feather;
        }

        [JsonPropertyName("center")]
        public GreyCardMaskPoint Center { get; set; }

        /// <summary>Along the shape's own axes; both must stay
        /// positive, as the ABI refuses a radius of nothing.</summary>
        [JsonPropertyName("radius")]
        public GreyCardMaskPoint Radius { get; set; } = new(0.25, 0.25);

        [JsonPropertyName("angle")]
        public double Angle { get; set; }

        [JsonPropertyName("feather")]
        public double Feather { get; set; }
    }

    /// <summary>M2: painted, its strokes in order.</summary>
    public sealed class GreyCardBrushMaskShape : GreyCardMaskShape
    {
        [JsonPropertyName("strokes")]
        public List<GreyCardMaskStroke> Strokes { get; set; } = new();
    }

    /// <summary>M2: a window on the sample's lightness, in Oklab L.</summary>
    public sealed class GreyCardLuminanceMaskShape : GreyCardMaskShape
    {
        [JsonPropertyName("low")]
        public double Low { get; set; }

        [JsonPropertyName("high")]
        public double High { get; set; } = 1.0;

        [JsonPropertyName("low_feather")]
        public double LowFeather { get; set; }

        [JsonPropertyName("high_feather")]
        public double HighFeather { get; set; }
    }

    /// <summary>M2: a window on the sample's color in Oklch.</summary>
    public sealed class GreyCardColorMaskShape : GreyCardMaskShape
    {
        [JsonPropertyName("hue")]
        public double Hue { get; set; }

        [JsonPropertyName("width")]
        public double Width { get; set; } = 30.0;

        [JsonPropertyName("hue_feather")]
        public double HueFeather { get; set; }

        [JsonPropertyName("chroma")]
        public double Chroma { get; set; }

        [JsonPropertyName("chroma_feather")]
        public double ChromaFeather { get; set; }
    }

    /// <summary>M2: one brush stroke, points in units of the picture's
    /// width as the mask's own are.</summary>
    public sealed class GreyCardMaskStroke
    {
        public GreyCardMaskStroke()
        {
        }

        public GreyCardMaskStroke(
            GreyCardMaskStrokeOp op,
            IEnumerable<GreyCardMaskPoint> points,
            double radius,
            double feather = 0.5,
            double flow = 1.0)
        {
            Op = op;
            Points = new List<GreyCardMaskPoint>(points);
            Radius = radius;
            Feather = feather;
            Flow = flow;
        }

        [JsonPropertyName("op")]
        public GreyCardMaskStrokeOp Op { get; set; } = GreyCardMaskStrokeOp.Add;

        [JsonPropertyName("points")]
        public List<GreyCardMaskPoint> Points { get; set; } = new();

        /// <summary>The brush's radius, in units of the picture's width.</summary>
        [JsonPropertyName("radius")]
        public double Radius { get; set; } = 0.05;

        /// <summary>How much of the radius fades, 0 to 1.</summary>
        [JsonPropertyName("feather")]
        public double Feather { get; set; } = 0.5;

        /// <summary>How much the stroke lays down or takes away, 0 to 1.</summary>
        [JsonPropertyName("flow")]
        public double Flow { get; set; } = 1.0;

        /// <summary>S49: one pressure per point, 0.05 to 1, the old dab
        /// painter's. Null (or absent) is every point at full pressure,
        /// which keeps a stroke's JSON as it was before the port.</summary>
        [JsonPropertyName("pressures")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<double>? Pressures { get; set; }

        /// <summary>S49: the stroke's per-texel ceiling, 0 to 1. Null is
        /// no cap, the value a stroke before the port had.</summary>
        [JsonPropertyName("density")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double? Density { get; set; }
    }

    /// <summary>M2: one shape in a mask, and how it joins what is
    /// before it.</summary>
    public sealed class GreyCardMaskComponent
    {
        [JsonPropertyName("shape")]
        public GreyCardMaskShape Shape { get; set; } = new GreyCardLinearMaskShape(0.0, 0.0, 0.0, 1.0);

        [JsonPropertyName("mode")]
        public GreyCardMaskMode Mode { get; set; } = GreyCardMaskMode.Add;

        [JsonPropertyName("invert")]
        public bool Invert { get; set; }

        [JsonPropertyName("enabled")]
        public bool Enabled { get; set; } = true;
    }

    /// <summary>M2: a weight field: shapes in order, joined by their
    /// modes, the whole optionally inverted.</summary>
    public sealed class GreyCardMask
    {
        [JsonPropertyName("invert")]
        public bool Invert { get; set; }

        /// <summary>The edge snapped to the developed picture, 0 to 1,
        /// the native guided filter's amount. The absent field is zero,
        /// so a set written before it stays byte-identical.</summary>
        [JsonPropertyName("refine")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public double Refine { get; set; }

        [JsonPropertyName("components")]
        public List<GreyCardMaskComponent> Components { get; set; } = new();
    }

    /// <summary>
    /// M2: a mask's local look in GreyCard units, the same the global
    /// mapper writes. Every field's identity is zero but
    /// <see cref="Contrast"/>, whose identity is the slope 1.
    /// </summary>
    public sealed class GreyCardMaskLook
    {
        /// <summary>Stops.</summary>
        [JsonPropertyName("exposure")]
        public double Exposure { get; set; }

        /// <summary>Slope about mid grey; 1 is none.</summary>
        [JsonPropertyName("contrast")]
        public double Contrast { get; set; } = 1.0;

        /// <summary>Stops.</summary>
        [JsonPropertyName("highlights")]
        public double Highlights { get; set; }

        /// <summary>Stops.</summary>
        [JsonPropertyName("shadows")]
        public double Shadows { get; set; }

        /// <summary>Stops.</summary>
        [JsonPropertyName("whites")]
        public double Whites { get; set; }

        /// <summary>A fraction of mid grey, +-0.3.</summary>
        [JsonPropertyName("blacks")]
        public double Blacks { get; set; }

        /// <summary>A Kelvin light, or none for the develop's own; the
        /// absent field is how "none" travels.</summary>
        [JsonPropertyName("temperature")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double? Temperature { get; set; }

        /// <summary>Duv, added to the temperature's.</summary>
        [JsonPropertyName("tint")]
        public double Tint { get; set; }

        /// <summary>-1 to 1.</summary>
        [JsonPropertyName("saturation")]
        public double Saturation { get; set; }

        /// <summary>-1 to 1.</summary>
        [JsonPropertyName("vibrance")]
        public double Vibrance { get; set; }

        /// <summary>A uniform Oklab hue rotation, degrees, -180..180.
        /// The absent field is zero.</summary>
        [JsonPropertyName("hue_shift")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public double HueShift { get; set; }

        /// <summary>Colorize: an Oklab hue, degrees, 0..360.</summary>
        [JsonPropertyName("colorize_hue")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public double ColorizeHue { get; set; }

        /// <summary>How far toward the colorize hue, 0..1.</summary>
        [JsonPropertyName("colorize_amount")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public double ColorizeAmount { get; set; }

        /// <summary>-1 to 1.</summary>
        [JsonPropertyName("texture")]
        public double Texture { get; set; }

        /// <summary>-1 to 1.</summary>
        [JsonPropertyName("clarity")]
        public double Clarity { get; set; }

        /// <summary>-1 to 1.</summary>
        [JsonPropertyName("structure")]
        public double Structure { get; set; }

        /// <summary>-1 to 1.</summary>
        [JsonPropertyName("dehaze")]
        public double Dehaze { get; set; }

        /// <summary>0 to 1.</summary>
        [JsonPropertyName("defringe")]
        public double Defringe { get; set; }

        /// <summary>0 to 1; the native strength is 0.1 + 2.9 times this.</summary>
        [JsonPropertyName("noise")]
        public double Noise { get; set; }

        /// <summary>Fujify's Sharpness 0..100 maps to 0..2 here.</summary>
        [JsonPropertyName("sharpen")]
        public double Sharpen { get; set; }

        [JsonPropertyName("sharpen_radius")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double? SharpenRadius { get; set; }

        [JsonPropertyName("sharpen_threshold")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double? SharpenThreshold { get; set; }
    }

    /// <summary>M2: one mask and its look: a stable id for the panel,
    /// the weight field, and the local adjustment values.</summary>
    public sealed class GreyCardMaskEntry
    {
        [JsonPropertyName("id")]
        public ulong Id { get; set; }

        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("enabled")]
        public bool Enabled { get; set; } = true;

        /// <summary>The weight scale, 0 to 1.</summary>
        [JsonPropertyName("opacity")]
        public double Opacity { get; set; } = 1.0;

        [JsonPropertyName("mask")]
        public GreyCardMask Mask { get; set; } = new();

        [JsonPropertyName("look")]
        public GreyCardMaskLook Look { get; set; } = new();
    }

    /// <summary>
    /// M2: the serialized mask set, one JSON document. Positions are
    /// frame-relative and survive resolution changes and crops. The
    /// native ABI reads exactly this document; a version it does not
    /// speak is refused here before the FFI sees it.
    /// </summary>
    public sealed class GreyCardMaskSet
    {
        /// <summary>The only version this build speaks, matching the
        /// native <c>MASK_SET_VERSION</c>.</summary>
        public const int CurrentVersion = 1;

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNamingPolicy = null,
            WriteIndented = false,
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) }
        };

        [JsonPropertyName("version")]
        public int Version { get; set; } = CurrentVersion;

        [JsonPropertyName("masks")]
        public List<GreyCardMaskEntry> Masks { get; set; } = new();

        /// <summary>The one JSON document the ABI reads.</summary>
        public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

        /// <summary>
        /// Parse a serialized mask set. Invalid JSON, a version this
        /// build does not speak and an unknown shape kind are errors.
        /// </summary>
        public static GreyCardMaskSet FromJson(string json)
        {
            ArgumentNullException.ThrowIfNull(json);
            GreyCardMaskSet? set = JsonSerializer.Deserialize<GreyCardMaskSet>(json, JsonOptions);
            if (set == null)
            {
                throw new JsonException("The mask set document is empty.");
            }
            if (set.Version != CurrentVersion)
            {
                throw new JsonException(
                    $"Unsupported mask set version {set.Version}; this build speaks version {CurrentVersion}.");
            }
            return set;
        }
    }
}
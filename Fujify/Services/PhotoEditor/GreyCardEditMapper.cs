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
using System.Buffers;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// The one pure conversion from <see cref="RawEditParameters"/> to the
    /// GreyCard edit JSON both parsers read: GreyCard's own fields for the
    /// neutral subset (exposure, white balance, crop/rotate/flip) and the
    /// Fujifilm block the FFI reads beside them. Fujify's base lift is a
    /// separate value in the JSON, so the round trip keeps it apart from
    /// the exposure slider.
    ///
    /// The exposure's zero is pinned to the scene white (GreyCard
    /// <c>baseline: 0</c>); Fujify's absolute exposure, base lift included,
    /// is the light's exposure. That is the F-Log2 anchor.
    /// </summary>
    public static class GreyCardEditMapper
    {
        public const float TintDuvScale = 0.05f;

        /// <summary>GreyCard's Tone.contrast is a slope about mid grey:
        /// 1 leaves the base curve; Fujify's ±100 maps to ±0.20.</summary>
        public const float ContrastSlopeSpan = 0.20f;
        /// <summary>GreyCard's tone shifts are in stops; its slider
        /// range is ±2.</summary>
        public const float HighlightsStops = 2f;
        public const float ShadowsStops = 2f;
        public const float WhitesStops = 2f;
        /// <summary>GreyCard's black point is a fraction of mid grey,
        /// ±0.3.</summary>
        public const float BlacksFraction = 0.3f;
        /// <summary>Fujify's HSL hue slider ±100 is ±0.50 rad; GreyCard's
        /// mixer hue is in degrees.</summary>
        public const float MixerHueDegrees = 0.50f * (180f / MathF.PI);
        /// <summary>Fujify's HSL luminance ±100 is ±0.18 Oklab L; GreyCard
        /// takes luminance in stops. There is no single stop conversion;
        /// ±1 stop is the chosen monotonic map.</summary>
        public const float MixerLuminanceStops = 1f;

        public sealed record Mapped(RawEditParameters Edit, float BaseLiftEv);

        public static string ToJson(RawEditParameters edit, float baseLiftEv = 0f)
        {
            ArgumentNullException.ThrowIfNull(edit);

            var buffer = new ArrayBufferWriter<byte>(512);
            using (var writer = new Utf8JsonWriter(buffer))
            {
                writer.WriteStartObject();
                writer.WriteNumber("version", 10);

                writer.WriteStartObject("light");
                writer.WriteNumber("exposure", Clamp(edit.ExposureEv, -20f, 20f));
                writer.WriteNumber("baseline", 0);
                writer.WriteStartObject("tone");
                writer.WriteNumber("contrast", ContrastSlope(edit.Contrast));
                writer.WriteNumber("highlights", Stops(edit.Highlights, HighlightsStops));
                writer.WriteNumber("shadows", Stops(edit.Shadows, ShadowsStops));
                writer.WriteNumber("whites", Stops(edit.Whites, WhitesStops));
                writer.WriteNumber("blacks", Clamp(edit.Blacks, -100f, 100f) / 100f * BlacksFraction);
                writer.WriteEndObject();
                writer.WriteEndObject();

                WriteWhiteBalance(writer, edit);
                WriteColor(writer, edit);
                WriteMixer(writer, edit);

                writer.WriteStartObject("geometry");
                WriteGeometry(writer, edit);
                writer.WriteEndObject();

                WriteDetail(writer, edit);
                WriteNoise(writer, edit);
                WriteSharpen(writer, edit);
                WriteLens(writer, edit);

                writer.WriteStartObject("fujifilm");
                writer.WriteString("profile", edit.FilmProfile.ToString());
                writer.WriteNumber("lut_kind", (int)edit.FilmProfile);
                writer.WriteNumber("strength", Clamp(edit.LutStrength / 100f, 0f, 1f));
                writer.WriteBoolean("preserve_hue", PreservesHue(edit));
                writer.WriteEndObject();

                writer.WriteNumber("base_lift_ev", baseLiftEv);
                writer.WriteEndObject();
            }
            return Encoding.UTF8.GetString(buffer.WrittenSpan);
        }

        public static Mapped? FromJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                using var document = JsonDocument.Parse(json);
                JsonElement root = document.RootElement;
                var edit = new RawEditParameters();
                float baseLift = ReadFloat(root, "base_lift_ev", 0f);

                if (root.TryGetProperty("light", out JsonElement light) &&
                    light.ValueKind == JsonValueKind.Object)
                {
                    edit.ExposureEv = ReadFloat(light, "exposure", 0f);
                    if (light.TryGetProperty("tone", out JsonElement tone) &&
                        tone.ValueKind == JsonValueKind.Object)
                    {
                        edit.Contrast = Clamp(
                            (ReadFloat(tone, "contrast", 1f) - 1f) / ContrastSlopeSpan * 100f,
                            -100f, 100f);
                        edit.Highlights = StopsInverse(ReadFloat(tone, "highlights", 0f), HighlightsStops);
                        edit.Shadows = StopsInverse(ReadFloat(tone, "shadows", 0f), ShadowsStops);
                        edit.Whites = StopsInverse(ReadFloat(tone, "whites", 0f), WhitesStops);
                        edit.Blacks = Clamp(
                            ReadFloat(tone, "blacks", 0f) / BlacksFraction * 100f, -100f, 100f);
                    }
                }
                ReadWhiteBalance(root, edit);
                ReadColor(root, edit);
                ReadMixer(root, edit);
                ReadDetail(root, edit);
                ReadNoise(root, edit);
                ReadSharpen(root, edit);
                ReadLens(root, edit);
                if (root.TryGetProperty("geometry", out JsonElement geometry) &&
                    geometry.ValueKind == JsonValueKind.Object)
                {
                    ReadGeometry(geometry, edit);
                }
                if (root.TryGetProperty("fujifilm", out JsonElement film) &&
                    film.ValueKind == JsonValueKind.Object)
                {
                    if (film.TryGetProperty("profile", out JsonElement profile) &&
                        profile.ValueKind == JsonValueKind.String &&
                        Enum.TryParse(profile.GetString(), out FilmProfileId id))
                    {
                        edit.FilmProfile = id;
                    }
                    edit.LutStrength = Clamp(ReadFloat(film, "strength", 1f), 0f, 1f) * 100f;
                }
                return new Mapped(edit, baseLift);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static void WriteColor(Utf8JsonWriter writer, RawEditParameters edit)
        {
            writer.WriteStartObject("color");
            writer.WriteBoolean("enabled", true);
            writer.WriteNumber("saturation", Clamp(edit.Saturation, -100f, 100f) / 100f);
            writer.WriteNumber("vibrance", Clamp(edit.Vibrance, -100f, 100f) / 100f);
            writer.WriteEndObject();
        }

        private static void WriteMixer(Utf8JsonWriter writer, RawEditParameters edit)
        {
            writer.WriteStartObject("mixer");
            writer.WriteBoolean("enabled", !edit.ColorMixer.IsNeutral);
            WriteHslArray(writer, "hue", i => Clamp(edit.ColorMixer.GetBand(i).Hue, -100f, 100f)
                / 100f * MixerHueDegrees);
            WriteHslArray(writer, "saturation", i => Clamp(edit.ColorMixer.GetBand(i).Saturation, -100f, 100f)
                / 100f);
            WriteHslArray(writer, "luminance", i => Clamp(edit.ColorMixer.GetBand(i).Luminance, -100f, 100f)
                / 100f * MixerLuminanceStops);
            writer.WriteEndObject();
        }

        private static void WriteHslArray(Utf8JsonWriter writer, string name, Func<int, float> value)
        {
            writer.WriteStartArray(name);
            for (int i = 0; i < 8; i++)
            {
                writer.WriteNumberValue(value(i));
            }
            writer.WriteEndArray();
        }

        private static float ContrastSlope(float contrast) =>
            1f + Clamp(contrast, -100f, 100f) / 100f * ContrastSlopeSpan;

        private static float Stops(float value, float span) =>
            Clamp(value, -100f, 100f) / 100f * span;

        private static void WriteWhiteBalance(Utf8JsonWriter writer, RawEditParameters edit)
        {
            writer.WriteStartObject("white_balance");
            if (edit.WhiteBalance == WhiteBalancePreset.AsShot)
            {
                writer.WriteString("mode", "as_shot");
            }
            else
            {
                writer.WriteString("mode", "custom");
                writer.WriteString("preset", edit.WhiteBalance.ToString());
                writer.WriteNumber("temperature", Clamp(edit.TemperatureKelvin, 1000f, 40000f));
                // GreyCard's tint is Duv, positive toward green; Fujify's
                // slider is positive toward magenta.
                writer.WriteNumber("tint", -edit.Tint / 100f * TintDuvScale);
            }
            writer.WriteEndObject();
        }

        private static void ReadColor(JsonElement root, RawEditParameters edit)
        {
            if (!root.TryGetProperty("color", out JsonElement color) ||
                color.ValueKind != JsonValueKind.Object)
            {
                return;
            }
            edit.Saturation = Clamp(ReadFloat(color, "saturation", 0f) * 100f, -100f, 100f);
            edit.Vibrance = Clamp(ReadFloat(color, "vibrance", 0f) * 100f, -100f, 100f);
        }

        private static void ReadMixer(JsonElement root, RawEditParameters edit)
        {
            if (!root.TryGetProperty("mixer", out JsonElement mixer) ||
                mixer.ValueKind != JsonValueKind.Object)
            {
                return;
            }
            for (int i = 0; i < 8; i++)
            {
                float hue = Clamp(
                    ReadArrayFloat(mixer, "hue", i) / MixerHueDegrees * 100f, -100f, 100f);
                float sat = Clamp(ReadArrayFloat(mixer, "saturation", i) * 100f, -100f, 100f);
                float lum = Clamp(
                    ReadArrayFloat(mixer, "luminance", i) / MixerLuminanceStops * 100f, -100f, 100f);
                edit.ColorMixer.SetBand(i, new HslBandAdjustment(hue, sat, lum));
            }
        }

        private static float ReadArrayFloat(JsonElement parent, string name, int index)
        {
            if (!parent.TryGetProperty(name, out JsonElement array) ||
                array.ValueKind != JsonValueKind.Array)
            {
                return 0f;
            }
            int i = 0;
            foreach (JsonElement item in array.EnumerateArray())
            {
                if (i++ == index)
                {
                    return item.ValueKind == JsonValueKind.Number &&
                           item.TryGetDouble(out double value)
                        ? (float)value
                        : 0f;
                }
            }
            return 0f;
        }

        private static float StopsInverse(float stops, float span) =>
            Clamp(stops / span * 100f, -100f, 100f);

        private static void ReadWhiteBalance(JsonElement root, RawEditParameters edit)
        {
            if (!root.TryGetProperty("white_balance", out JsonElement wb) ||
                wb.ValueKind != JsonValueKind.Object)
            {
                return;
            }
            string? mode = wb.TryGetProperty("mode", out JsonElement m) && m.ValueKind == JsonValueKind.String
                ? m.GetString()
                : null;
            if (string.Equals(mode, "custom", StringComparison.Ordinal))
            {
                string? preset = wb.TryGetProperty("preset", out JsonElement p) && p.ValueKind == JsonValueKind.String
                    ? p.GetString()
                    : null;
                edit.WhiteBalance = preset != null &&
                    Enum.TryParse(preset, out WhiteBalancePreset parsed) &&
                    parsed != WhiteBalancePreset.AsShot
                        ? parsed
                        : WhiteBalancePreset.Custom;
                edit.TemperatureKelvin = ReadFloat(wb, "temperature", 5500f);
                float duv = ReadFloat(wb, "tint", 0f);
                edit.Tint = -duv / TintDuvScale * 100f;
            }
            else
            {
                edit.WhiteBalance = WhiteBalancePreset.AsShot;
            }
        }

        private static void WriteGeometry(Utf8JsonWriter writer, RawEditParameters edit)
        {
            int steps = ((edit.Rotation90Steps % 4) + 4) % 4;
            int turns = (4 - steps) % 4;
            bool flip = edit.FlipHorizontal;
            if (edit.FlipVertical)
            {
                // A vertical mirror is a horizontal one after a half turn.
                if (flip)
                {
                    flip = false;
                }
                else
                {
                    flip = true;
                }
                turns = (turns + 2) % 4;
            }
            writer.WriteNumber("turns", turns);
            writer.WriteBoolean("flip", flip);
            if (edit.HasCrop)
            {
                writer.WriteStartObject("crop");
                writer.WriteNumber("x", Clamp(edit.CropLeft, 0f, 1f));
                writer.WriteNumber("y", Clamp(edit.CropTop, 0f, 1f));
                writer.WriteNumber("w", Clamp(edit.CropWidth, 0f, 1f));
                writer.WriteNumber("h", Clamp(edit.CropHeight, 0f, 1f));
                writer.WriteEndObject();
            }
            else
            {
                writer.WriteNull("crop");
            }
        }

        /// <summary>
        /// Texture, Clarity and Structure are the same -1..1 scene-linear
        /// log bands. Dehaze stays out of S19 and is left at zero.
        /// </summary>
        private static void WriteDetail(Utf8JsonWriter writer, RawEditParameters edit)
        {
            writer.WriteStartObject("detail");
            writer.WriteBoolean("enabled", true);
            writer.WriteNumber("texture", Amount(edit.Texture));
            writer.WriteNumber("clarity", Amount(edit.Clarity));
            writer.WriteNumber("structure", Amount(edit.Structure));
            writer.WriteEndObject();
        }

        /// <summary>
        /// Fujify's luminance noise reduction is a 0..100 amount;
        /// GreyCard's profiled denoiser takes a 0.1..3 multiplier. The
        /// mapping is linear and monotonic. Colour noise reduction has no
        /// separate GreyCard control.
        /// </summary>
        private static void WriteNoise(Utf8JsonWriter writer, RawEditParameters edit)
        {
            float amount = Clamp(edit.NoiseReduction, 0f, 100f);
            bool on = amount > 0.5f;
            writer.WriteStartObject("noise");
            writer.WriteBoolean("enabled", on);
            writer.WriteBoolean("profiled", on);
            writer.WriteNumber("strength", on ? NoiseStrength(amount) : 0.1f);
            writer.WriteEndObject();
        }

        /// <summary>
        /// Fujify's Sharpness is an amount, radius and edge masking. They
        /// map to GreyCard's output unsharp mask: amount 0..100 to 0..2,
        /// radius unchanged, masking 0..100 to a 0..0.1 threshold.
        /// GreyCard's capture deconvolution is left at its engine default
        /// because Fujify has no separate capture-sharpen control; this
        /// keeps the preview baseline of the earlier steps. Sharpen Detail
        /// has no equivalent.
        /// </summary>
        private static void WriteSharpen(Utf8JsonWriter writer, RawEditParameters edit)
        {
            float amount = Clamp(edit.Sharpness, 0f, 100f);
            float radius = Clamp(edit.SharpenRadius, 0.5f, 3f);
            bool on = amount > 0.5f;

            writer.WriteStartObject("output_sharpen");
            writer.WriteBoolean("enabled", on);
            writer.WriteNumber("amount", amount / 50f);
            writer.WriteNumber("radius", radius);
            writer.WriteNumber("threshold", Clamp(edit.SharpenMasking, 0f, 100f) / 1000f);
            writer.WriteEndObject();
        }

        /// <summary>
        /// Fujify's Defringe 0..100 feeds both GreyCard hue windows
        /// (violet/magenta and green) as a 0..1 amount; radius, threshold
        /// and window widths keep GreyCard's defaults. The rest of the
        /// lens section keeps its defaults, so the file's profile still
        /// corrects as it did.
        /// </summary>
        private static void WriteLens(Utf8JsonWriter writer, RawEditParameters edit)
        {
            float amount = Clamp(edit.Defringe, 0f, 100f) / 100f;
            writer.WriteStartObject("lens");
            writer.WriteBoolean("defringe", amount > 0.005f);
            writer.WriteNumber("defringe_purple_amount", amount);
            writer.WriteNumber("defringe_green_amount", amount);
            writer.WriteEndObject();
        }

        private static void ReadDetail(JsonElement root, RawEditParameters edit)
        {
            if (!root.TryGetProperty("detail", out JsonElement detail) ||
                detail.ValueKind != JsonValueKind.Object)
            {
                return;
            }
            edit.Texture = Clamp(ReadFloat(detail, "texture", 0f) * 100f, -100f, 100f);
            edit.Clarity = Clamp(ReadFloat(detail, "clarity", 0f) * 100f, -100f, 100f);
            edit.Structure = Clamp(ReadFloat(detail, "structure", 0f) * 100f, -100f, 100f);
        }

        private static void ReadNoise(JsonElement root, RawEditParameters edit)
        {
            if (!root.TryGetProperty("noise", out JsonElement noise) ||
                noise.ValueKind != JsonValueKind.Object)
            {
                return;
            }
            bool enabled = noise.TryGetProperty("enabled", out JsonElement e) &&
                           e.ValueKind == JsonValueKind.True;
            if (!enabled)
            {
                edit.NoiseReduction = 0f;
                return;
            }
            float strength = Clamp(ReadFloat(noise, "strength", 1.5f), 0.1f, 3f);
            edit.NoiseReduction = Clamp((strength - 0.1f) / 2.9f * 100f, 0f, 100f);
        }

        private static void ReadSharpen(JsonElement root, RawEditParameters edit)
        {
            if (!root.TryGetProperty("output_sharpen", out JsonElement sharpen) ||
                sharpen.ValueKind != JsonValueKind.Object)
            {
                return;
            }
            bool enabled = sharpen.TryGetProperty("enabled", out JsonElement e) &&
                           e.ValueKind == JsonValueKind.True;
            edit.Sharpness = enabled
                ? Clamp(ReadFloat(sharpen, "amount", 0f) * 50f, 0f, 100f)
                : 0f;
            edit.SharpenRadius = Clamp(ReadFloat(sharpen, "radius", 1f), 0.5f, 3f);
            edit.SharpenMasking = Clamp(
                ReadFloat(sharpen, "threshold", 0f) * 1000f, 0f, 100f);
        }

        private static void ReadLens(JsonElement root, RawEditParameters edit)
        {
            if (!root.TryGetProperty("lens", out JsonElement lens) ||
                lens.ValueKind != JsonValueKind.Object)
            {
                return;
            }
            bool defringe = lens.TryGetProperty("defringe", out JsonElement d) &&
                            d.ValueKind == JsonValueKind.True;
            if (!defringe)
            {
                edit.Defringe = 0f;
                return;
            }
            float purple = ReadFloat(lens, "defringe_purple_amount", 0f);
            float green = ReadFloat(lens, "defringe_green_amount", 0f);
            edit.Defringe = Clamp(MathF.Max(purple, green) * 100f, 0f, 100f);
        }

        private static float Amount(float value) =>
            Clamp(value, -100f, 100f) / 100f;

        private static float NoiseStrength(float amount) =>
            0.1f + 2.9f * amount / 100f;

        private static void ReadGeometry(JsonElement geometry, RawEditParameters edit)
        {
            int turns = (int)ReadFloat(geometry, "turns", 0f);
            edit.Rotation90Steps = (4 - ((turns % 4) + 4) % 4) % 4;
            // The canonical decomposition: a horizontal mirror, then the
            // quarter turns. Every combination of Fujify's two flips has
            // one of these, and the JSON keeps the transform, not which
            // slider set it.
            edit.FlipHorizontal = geometry.TryGetProperty("flip", out JsonElement f) &&
                f.ValueKind == JsonValueKind.True;
            edit.FlipVertical = false;
            if (geometry.TryGetProperty("crop", out JsonElement crop) &&
                crop.ValueKind == JsonValueKind.Object)
            {
                edit.CropLeft = ReadFloat(crop, "x", 0f);
                edit.CropTop = ReadFloat(crop, "y", 0f);
                edit.CropWidth = ReadFloat(crop, "w", 1f);
                edit.CropHeight = ReadFloat(crop, "h", 1f);
            }
            else
            {
                edit.CropLeft = 0f;
                edit.CropTop = 0f;
                edit.CropWidth = 1f;
                edit.CropHeight = 1f;
            }
        }

        private static bool PreservesHue(RawEditParameters edit) =>
            edit.FilmProfile != FilmProfileId.Neutral &&
            edit.FilmProfile != FilmProfileId.FLog2Flat &&
            // Only mapped scene-tone controls. DynamicRange is in
            // HasToneModifications for the Fujify path, but GreyCard does
            // not receive it, so it must not change this JSON.
            (MathF.Abs(edit.Highlights) > 0.01f ||
             MathF.Abs(edit.Shadows) > 0.01f ||
             MathF.Abs(edit.Whites) > 0.01f ||
             MathF.Abs(edit.Blacks) > 0.01f);

        private static float ReadFloat(JsonElement element, string name, float fallback) =>
            element.TryGetProperty(name, out JsonElement value) &&
            value.ValueKind == JsonValueKind.Number &&
            value.TryGetDouble(out double number)
                ? (float)number
                : fallback;

        private static float Clamp(float value, float min, float max) =>
            float.IsFinite(value) ? Math.Clamp(value, min, max) : min;
    }
}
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
                writer.WriteEndObject();

                WriteWhiteBalance(writer, edit);

                writer.WriteStartObject("geometry");
                WriteGeometry(writer, edit);
                writer.WriteEndObject();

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
                }
                ReadWhiteBalance(root, edit);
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
            edit.HasToneModifications;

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
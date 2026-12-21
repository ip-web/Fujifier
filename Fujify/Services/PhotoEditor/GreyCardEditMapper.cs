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
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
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
        /// <summary>Fujify's grading wheels shift a and b by ±0.095 at
        /// saturation 100; GreyCard's shift by ±0.2 at saturation 1, so
        /// the wheel saturation is scaled to keep the shift the same.</summary>
        public const float GradingSaturationScale = 0.095f / 0.2f;
        /// <summary>Fujify's keystone is an out-of-plane rotation of up
        /// to 0.5 rad at the slider's end, through a focal length of
        /// 1.5 in centred coordinates normalised to half the long edge.</summary>
        public const float PerspectiveMaxRotationRad = 0.50f;
        /// <summary>Fujify's Color Chrome density at Strong: Weak is half
        /// of it. It is a display-encoded chroma op after the LUT.</summary>
        public const float ColorChromeScale = 0.437f;
        /// <summary>The frame aspect used when a caller does not pass the
        /// open frame's; 3:2 is the common camera frame and the three
        /// sample cameras' shape.</summary>
        public const float DefaultFrameAspect = 1.5f;

        public sealed record Mapped(RawEditParameters Edit, float BaseLiftEv);

        /// <summary>
        /// Fujify applies its quarter turns clockwise, then the two
        /// flips; GreyCard mirrors the source before its counter-clockwise
        /// quarter turns. Both produce six of the eight dihedral
        /// symmetries plus two half turns, so one canonical GreyCard
        /// facing covers every Fujify combination.
        /// </summary>
        internal static (int Turns, bool Flip) ToGreyCardFacing(
            int rotationSteps, bool flipHorizontal, bool flipVertical)
        {
            int steps = ((rotationSteps % 4) + 4) % 4;
            bool flip = flipHorizontal ^ flipVertical;
            int turns = flip
                ? (steps + (flipVertical ? 2 : 0)) % 4
                : ((4 - steps) % 4 + (flipVertical ? 2 : 0)) % 4;
            return (turns, flip);
        }

        /// <summary>The Fujify-facing canonical edit for GreyCard's
        /// turns and single mirror.</summary>
        internal static (int Rotation90Steps, bool FlipHorizontal) FromGreyCardFacing(
            int turns, bool flip)
        {
            int t = ((turns % 4) + 4) % 4;
            int steps = flip ? t : (4 - t) % 4;
            return (steps, flip);
        }

        public static string ToJson(
            RawEditParameters edit,
            float baseLiftEv = 0f,
            float frameAspect = DefaultFrameAspect,
            int? fujifilmKindOverride = null,
            bool? preserveHueOverride = null,
            float? asShotKelvin = null,
            float? asShotTint = null)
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
                // S5: the discrete DR step is the only source. DR100 is off and
                // is left out (the native level is Option<f32>: a present 100
                // still holds the feature); DR200/400 write the exact numbers
                // the old continuous slider wrote at those positions.
                if (DynamicRangeChoices.ToEngineValue(edit.EffectiveDynamicRange) is float dr)
                {
                    writer.WriteNumber("dynamic_range", dr);
                }
                writer.WriteEndObject();
                writer.WriteEndObject();

                WriteWhiteBalance(writer, edit, asShotKelvin, asShotTint);
                WriteColor(writer, edit);
                WriteMixer(writer, edit);

                writer.WriteStartObject("geometry");
                WriteGeometry(writer, edit, frameAspect);
                writer.WriteEndObject();

                WriteDetail(writer, edit);
                WriteNoise(writer, edit);
                WriteSharpen(writer, edit);
                WriteCaptureSharpen(writer, edit);
                WriteLens(writer, edit);
                WriteCurves(writer, edit);
                WriteGrading(writer, edit);
                WriteBlackWhite(writer, edit);
                WriteVignette(writer, edit);
                WriteGrain(writer, edit);
                WriteOptics(writer, edit);
                WriteFilm(writer, edit);
                WriteCalibration(writer, edit);
                WritePointColor(writer, edit);
                GreyCardRetouch.WriteJson(writer, edit, frameAspect);

                writer.WriteStartObject("fujifilm");
                writer.WriteString("profile", edit.FilmProfile.ToString());
                writer.WriteNumber("lut_kind", fujifilmKindOverride ?? (int)edit.FilmProfile);
                writer.WriteNumber("strength", Clamp(edit.LutStrength / 100f, 0f, 1f));
                writer.WriteBoolean("preserve_hue", preserveHueOverride ?? PreservesHue(edit));
                // The ACROS colour filter is Fujify's, applied only with the
                // ACROS LUT; every other profile ignores it, as Fujify does.
                // Omitting the field when no filter is chosen keeps every
                // earlier edit's JSON byte-identical.
                if (edit.FilmProfile == FilmProfileId.Acros &&
                    edit.MonoFilter != MonoColorFilter.None)
                {
                    writer.WriteNumber("mono_filter", MonoFilterCode(edit.MonoFilter));
                }
                float chrome = ColorChromeStrength(edit.ColorChrome);
                float fxBlue = FxBlueStrength(edit.ColorChromeBlue);
                if (chrome > 0f || fxBlue > 0f)
                {
                    writer.WriteStartObject("color_chrome");
                    writer.WriteNumber("strength", chrome);
                    writer.WriteNumber("fx_blue", fxBlue);
                    writer.WriteEndObject();
                }
                writer.WriteEndObject();

                writer.WriteNumber("base_lift_ev", baseLiftEv);
                writer.WriteEndObject();
            }
            return Encoding.UTF8.GetString(buffer.WrittenSpan);
        }

        public static Mapped? FromJson(string json, float frameAspect = DefaultFrameAspect)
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
                        if (tone.TryGetProperty("dynamic_range", out JsonElement dr) &&
                            dr.ValueKind == JsonValueKind.Number)
                        {
                            edit.DynamicRange =
                                DynamicRangeChoices.FromStoredValue(dr.GetSingle());
                        }
                    }
                }
                ReadWhiteBalance(root, edit);
                ReadColor(root, edit);
                ReadMixer(root, edit);
                ReadDetail(root, edit);
                ReadNoise(root, edit);
                ReadSharpen(root, edit);
                ReadCaptureSharpen(root, edit);
                ReadLens(root, edit);
                ReadCurves(root, edit);
                ReadGrading(root, edit);
                ReadBlackWhite(root, edit);
                ReadVignette(root, edit);
                ReadGrain(root, edit);
                ReadCalibration(root, edit);
                ReadPointColor(root, edit);
                ReadOptics(root, edit);
                ReadFilm(root, edit);
                if (root.TryGetProperty("geometry", out JsonElement geometry) &&
                    geometry.ValueKind == JsonValueKind.Object)
                {
                    ReadGeometry(geometry, edit, frameAspect);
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
                    edit.MonoFilter = edit.FilmProfile == FilmProfileId.Acros
                        ? MonoFilterFromCode((int)ReadFloat(film, "mono_filter", 0f))
                        : MonoColorFilter.None;
                    if (film.TryGetProperty("color_chrome", out JsonElement chrome) &&
                        chrome.ValueKind == JsonValueKind.Object)
                    {
                        edit.ColorChrome = ColorChromeFromStrength(
                            ReadFloat(chrome, "strength", 0f));
                        edit.ColorChromeBlue = FxBlueFromStrength(
                            ReadFloat(chrome, "fx_blue", 0f));
                    }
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

        private static void WriteWhiteBalance(
            Utf8JsonWriter writer, RawEditParameters edit,
            float? asShotKelvin, float? asShotTint)
        {
            bool shift = edit.WbShiftRed != 0 || edit.WbShiftBlue != 0;
            if (shift)
            {
                float baseK, baseT;
                bool known;
                if (edit.WhiteBalance == WhiteBalancePreset.AsShot)
                {
                    known = asShotKelvin.HasValue && asShotTint.HasValue;
                    baseK = asShotKelvin ?? 5500f;
                    baseT = asShotTint ?? 0f;
                }
                else
                {
                    known = true;
                    (baseK, baseT) = WhiteBalanceMath.PresetToTemperatureAndTint(
                        edit.WhiteBalance,
                        asShotKelvin ?? 5500f, asShotTint ?? 0f,
                        edit.TemperatureKelvin, edit.Tint);
                }
                if (known)
                {
                    float targetK = Clamp(
                        baseK - edit.WbShiftBlue * 150f + edit.WbShiftRed * 75f,
                        2000f, 10000f);
                    float targetTint = Clamp(
                        baseT + edit.WbShiftRed * 3.5f - edit.WbShiftBlue * 1.0f,
                        -100f, 100f);
                    writer.WriteStartObject("white_balance");
                    writer.WriteString("mode", "custom");
                    if (edit.WhiteBalance != WhiteBalancePreset.AsShot)
                    {
                        writer.WriteString("preset", edit.WhiteBalance.ToString());
                    }
                    writer.WriteNumber("temperature", targetK);
                    // GreyCard's tint is Duv, positive toward green.
                    writer.WriteNumber("tint", -targetTint / 100f * TintDuvScale);
                    writer.WriteEndObject();
                    return;
                }
            }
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

        private static void WriteGeometry(Utf8JsonWriter writer, RawEditParameters edit, float frameAspect)
        {
            int steps = ((edit.Rotation90Steps % 4) + 4) % 4;
            var (turns, flip) = ToGreyCardFacing(
                edit.Rotation90Steps, edit.FlipHorizontal, edit.FlipVertical);
            writer.WriteNumber("turns", turns);
            writer.WriteBoolean("flip", flip);

            // Fujify turns the picture clockwise by a positive straighten
            // angle; GreyCard's angle turns it counter-clockwise, so the
            // value is negated. The keystone tilt is the Fujify
            // homography's perspective row, expressed in GreyCard's
            // per-half-side tilt for the plane's actual shape.
            float planeAspect = steps % 2 == 1 ? 1f / SafeAspect(frameAspect) : SafeAspect(frameAspect);
            (float vertical, float horizontal) = PerspectiveTilt(
                edit.PerspectiveVertical, edit.PerspectiveHorizontal, planeAspect);
            writer.WriteNumber("angle", -Clamp(edit.StraightenAngleDeg, -45f, 45f));
            writer.WriteNumber("vertical", vertical);
            writer.WriteNumber("horizontal", horizontal);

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

        private static float SafeAspect(float frameAspect) =>
            float.IsFinite(frameAspect) && frameAspect > 0.01f
                ? Math.Clamp(frameAspect, 0.01f, 100f)
                : DefaultFrameAspect;

        /// <summary>
        /// Fujify's manual keystone as GreyCard's camera tilt, in degrees.
        /// Fujify rotates the camera by ax = −v/100·0.5 rad about the
        /// horizontal axis and ay = +h/100·0.5 about the vertical one,
        /// through a focal length of 1.5 half-long-edges. Its homography
        /// is then recentred and scaled to unit centre scale; the row the
        /// centre-scale normalisation leaves is
        /// <c>[−tan(ay)/(f·cos ax), tan(ax)/f]</c>, not
        /// <c>[−sin ay/f, cos ay·sin ax/f]</c>. GreyCard's perspective row
        /// is tan(tilt) per half side in plane pixels, so equating them
        /// gives <c>tan(vertical) = −tan(ax)·ph/(3L)</c> and
        /// <c>tan(horizontal) = −tan(ay)·pw/(3L)/cos(ax)</c>, with
        /// L = max(pw, ph)/2. This reproduces the recentred row exactly;
        /// the earlier sine forms were 3–12 % weak at the slider's ends.
        /// </summary>
        public static (float Vertical, float Horizontal) PerspectiveTilt(
            float perspectiveVertical, float perspectiveHorizontal, float planeAspect)
        {
            float aspect = SafeAspect(planeAspect);
            float pw = aspect >= 1f ? aspect : 1f;
            float ph = aspect >= 1f ? 1f : 1f / aspect;
            float halfLong = MathF.Max(pw, ph) / 2f;
            float ax = -Clamp(perspectiveVertical, -100f, 100f) / 100f * PerspectiveMaxRotationRad;
            float ay = Clamp(perspectiveHorizontal, -100f, 100f) / 100f * PerspectiveMaxRotationRad;
            float tanVertical = -MathF.Tan(ax) * ph / (3f * halfLong);
            float tanHorizontal = -MathF.Tan(ay) * pw / (3f * halfLong) / MathF.Cos(ax);
            return (RadiansToDegrees(MathF.Atan(tanVertical)),
                RadiansToDegrees(MathF.Atan(tanHorizontal)));
        }

        /// <summary>The inverse of <see cref="PerspectiveTilt"/>.</summary>
        public static (float Vertical, float Horizontal) PerspectiveSliders(
            float vertical, float horizontal, float planeAspect)
        {
            float aspect = SafeAspect(planeAspect);
            float pw = aspect >= 1f ? aspect : 1f;
            float ph = aspect >= 1f ? 1f : 1f / aspect;
            float halfLong = MathF.Max(pw, ph) / 2f;
            float tanAx = -MathF.Tan(DegreesToRadians(vertical)) * 3f * halfLong / ph;
            float ax = MathF.Atan(tanAx);
            float tanAy = -MathF.Tan(DegreesToRadians(horizontal)) * 3f * halfLong
                * MathF.Cos(ax) / pw;
            float ay = MathF.Atan(tanAy);
            return (Clamp(-ax / PerspectiveMaxRotationRad * 100f, -100f, 100f),
                Clamp(ay / PerspectiveMaxRotationRad * 100f, -100f, 100f));
        }

        private static float RadiansToDegrees(float radians) => radians * (180f / MathF.PI);

        private static float DegreesToRadians(float degrees) => degrees * (MathF.PI / 180f);

        /// <summary>
        /// Texture, Clarity and Structure are the same -1..1 scene-linear
        /// log bands. Dehaze is GreyCard's dark-channel stage in the same
        /// section, after the bands and before the sharpen.
        /// </summary>
        private static void WriteDetail(Utf8JsonWriter writer, RawEditParameters edit)
        {
            writer.WriteStartObject("detail");
            writer.WriteBoolean("enabled", true);
            writer.WriteNumber("texture", Amount(edit.Texture));
            writer.WriteNumber("clarity", Amount(edit.Clarity));
            writer.WriteNumber("structure", Amount(edit.Structure));
            writer.WriteNumber("dehaze", Amount(edit.Dehaze));
            writer.WriteEndObject();
        }

        /// <summary>
        /// GreyCard's profiled denoiser takes its own 0.5..3 strength. The
        /// Fujify luminance amount is kept in the edit but is not sent; the
        /// disabled state keeps the strength at the 0.1 sentinel earlier
        /// edits were written with. The learned tiers need an AI component
        /// that is not vendored, so only the profiled path is sent.
        /// </summary>
        private static void WriteNoise(Utf8JsonWriter writer, RawEditParameters edit)
        {
            bool on = edit.GreyCardNoiseEnabled;
            writer.WriteStartObject("noise");
            writer.WriteBoolean("enabled", on);
            writer.WriteBoolean("profiled", on);
            writer.WriteNumber("strength", on
                ? Clamp(edit.GreyCardNoiseStrength, 0.5f, 3f)
                : 0.1f);
            writer.WriteEndObject();
        }

        /// <summary>
        /// GreyCard's own output unsharp mask: amount 0..200 % to 0..2,
        /// radius kept in pixels, threshold 0..10 % to 0..0.1 with zero
        /// meaning no threshold. The Fujify amount, radius and masking are
        /// kept in the edit but are not sent. The capture deconvolution is
        /// written by <see cref="WriteCaptureSharpen"/>.
        /// </summary>
        private static void WriteSharpen(Utf8JsonWriter writer, RawEditParameters edit)
        {
            float amount = Clamp(edit.GreyCardSharpenAmount, 0f, 200f);
            bool on = amount > 0.01f;
            float threshold = Clamp(edit.GreyCardSharpenThreshold, 0f, 10f);

            writer.WriteStartObject("output_sharpen");
            writer.WriteBoolean("enabled", on);
            writer.WriteNumber("amount", on ? amount / 100f : 0f);
            writer.WriteNumber("radius", Clamp(edit.GreyCardSharpenRadius, 0.5f, 3f));
            writer.WriteNumber("threshold", threshold > 0f ? threshold / 100f : 0f);
            writer.WriteEndObject();
        }

        /// <summary>
        /// GreyCard's capture deconvolution, the develop stage that runs
        /// before the noise reduction and ahead of the detail stages: the
        /// engine's own defaults are enabled, auto radius, 0.75 px, 10
        /// iterations, auto threshold and no threshold. Radius, iterations
        /// and threshold only act when their auto switches are off.
        /// </summary>
        private static void WriteCaptureSharpen(Utf8JsonWriter writer, RawEditParameters edit)
        {
            float radius = Clamp(edit.GreyCardCaptureSharpenRadius, 0.4f, 2f);
            int iterations = Math.Clamp(edit.GreyCardCaptureSharpenIterations, 1, 20);
            float threshold = Clamp(edit.GreyCardCaptureSharpenThreshold, 0f, 100f) / 100f;

            writer.WriteStartObject("sharpen");
            writer.WriteBoolean("enabled", edit.GreyCardCaptureSharpenEnabled);
            writer.WriteBoolean("auto_radius", edit.GreyCardCaptureSharpenAutoRadius);
            writer.WriteNumber("radius", radius);
            writer.WriteNumber("iterations", iterations);
            writer.WriteBoolean("auto_threshold", edit.GreyCardCaptureSharpenAutoThreshold);
            writer.WriteNumber("threshold", threshold);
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
            bool enabled = edit.LensCorrectionMode != LensCorrectionMode.Off;
            float amount = Clamp(edit.Defringe, 0f, 100f) / 100f;
            writer.WriteStartObject("lens");
            writer.WriteBoolean("enabled", enabled);
            writer.WriteBoolean("profile", true);
            // Automatic is the file's own profile (the choice omitted);
            // a manual pick names a database lens or an Adobe profile.
            if (edit.LensCorrectionMode == LensCorrectionMode.Manual)
            {
                if (!string.IsNullOrWhiteSpace(edit.LensLcpFile))
                {
                    writer.WriteStartObject("chosen");
                    writer.WriteString("lcp", edit.LensLcpFile);
                    writer.WriteEndObject();
                }
                else if (!string.IsNullOrWhiteSpace(edit.LensProfileModel))
                {
                    writer.WriteStartObject("chosen");
                    writer.WriteString("database", edit.LensProfileModel);
                    writer.WriteEndObject();
                }
            }
            writer.WriteBoolean("distortion", enabled && edit.LensFixDistortion);
            writer.WriteBoolean("chromatic_aberration", enabled && edit.LensFixChromaticAberration);
            writer.WriteBoolean("vignetting", enabled && edit.LensFixVignetting);
            // Fujify's manual amount ±100 is GreyCard's poly3 k1 ±0.5; a
            // manual channel radius ±100 is its radius fraction ±0.01.
            writer.WriteNumber("manual", Clamp(edit.LensManualDistortion, -100f, 100f) / 200f);
            writer.WriteNumber("ca_red", Clamp(edit.LensManualCaRed, -100f, 100f) / 10000f);
            writer.WriteNumber("ca_blue", Clamp(edit.LensManualCaBlue, -100f, 100f) / 10000f);
            // GreyCard's auto scale is the framing we accept; Fujify's
            // constrain-crop switch has no separate GreyCard field.
            writer.WriteBoolean("auto_scale", true);
            writer.WriteBoolean("defringe", amount > 0.005f);
            writer.WriteNumber("defringe_purple_amount", amount);
            writer.WriteNumber("defringe_green_amount", amount);
            writer.WriteEndObject();
        }

        /// <summary>
        /// Point curves are the same 0..1 encoded axis in both editors.
        /// Fujify applies the parametric curve and the master together,
        /// then the channel curves; GreyCard applies the parametric, then
        /// each channel, then the master, so a master and a channel both
        /// set are ordered differently. Amounts are -1..1 and splits
        /// 0..1 on both sides.
        /// </summary>
        private static void WriteCurves(Utf8JsonWriter writer, RawEditParameters edit)
        {
            if (!edit.HasAnyCurveModifications) return;

            writer.WriteStartObject("curves");
            writer.WriteBoolean("enabled", true);

            writer.WriteStartObject("parametric");
            writer.WriteNumber("highlights", Clamp(edit.ParametricCurve.Highlights, -100f, 100f) / 100f);
            writer.WriteNumber("lights", Clamp(edit.ParametricCurve.Lights, -100f, 100f) / 100f);
            writer.WriteNumber("darks", Clamp(edit.ParametricCurve.Darks, -100f, 100f) / 100f);
            writer.WriteNumber("shadows", Clamp(edit.ParametricCurve.Shadows, -100f, 100f) / 100f);
            writer.WriteStartArray("splits");
            writer.WriteNumberValue(Clamp(edit.ParametricCurve.ShadowSplit, 0f, 100f) / 100f);
            writer.WriteNumberValue(Clamp(edit.ParametricCurve.MidtoneSplit, 0f, 100f) / 100f);
            writer.WriteNumberValue(Clamp(edit.ParametricCurve.HighlightSplit, 0f, 100f) / 100f);
            writer.WriteEndArray();
            writer.WriteEndObject();

            WriteCurve(writer, "rgb", edit.CurveRgb);
            WriteCurve(writer, "red", edit.CurveRed);
            WriteCurve(writer, "green", edit.CurveGreen);
            WriteCurve(writer, "blue", edit.CurveBlue);
            WriteFlatCurve(writer, "red_green");
            WriteFlatCurve(writer, "blue_yellow");
            writer.WriteEndObject();
        }

        private static void WriteCurve(
            Utf8JsonWriter writer, string name, IReadOnlyList<ToneCurvePoint>? points)
        {
            writer.WriteStartArray(name);
            if (points == null || points.Count < 2)
            {
                writer.WriteStartArray();
                writer.WriteNumberValue(0f);
                writer.WriteNumberValue(0f);
                writer.WriteEndArray();
                writer.WriteStartArray();
                writer.WriteNumberValue(1f);
                writer.WriteNumberValue(1f);
                writer.WriteEndArray();
                writer.WriteEndArray();
                return;
            }
            foreach (ToneCurvePoint p in points.OrderBy(p => p.X))
            {
                writer.WriteStartArray();
                writer.WriteNumberValue(Clamp(p.X, 0f, 1f));
                writer.WriteNumberValue(Clamp(p.Y, 0f, 1f));
                writer.WriteEndArray();
            }
            writer.WriteEndArray();
        }

        private static void WriteFlatCurve(Utf8JsonWriter writer, string name)
        {
            writer.WriteStartArray(name);
            writer.WriteStartArray();
            writer.WriteNumberValue(0f);
            writer.WriteNumberValue(0.5f);
            writer.WriteEndArray();
            writer.WriteStartArray();
            writer.WriteNumberValue(1f);
            writer.WriteNumberValue(0.5f);
            writer.WriteEndArray();
            writer.WriteEndArray();
        }

        /// <summary>
        /// Fujify's grading wheels store an sRGB hue and a saturation
        /// whose shift is ±0.095 in Oklab a and b; GreyCard's wheels take
        /// an Oklab hue and a 0..1 saturation whose shift is ±0.2. The
        /// hue is converted, the saturation scaled to keep the shift.
        /// There is no global wheel and no per-wheel luminance on
        /// GreyCard; neither is sent.
        /// </summary>
        private static void WriteGrading(Utf8JsonWriter writer, RawEditParameters edit)
        {
            ColorGradingSettings grading = edit.ColorGrading;
            if (grading.IsNeutral) return;

            writer.WriteStartObject("grading");
            writer.WriteBoolean("enabled", true);
            WriteGradingWheel(writer, "shadows", grading.Shadows);
            WriteGradingWheel(writer, "midtones", grading.Midtones);
            WriteGradingWheel(writer, "highlights", grading.Highlights);
            writer.WriteNumber("balance", Clamp(grading.Balance, -100f, 100f) / 100f);
            writer.WriteEndObject();
        }

        private static void WriteGradingWheel(Utf8JsonWriter writer, string name, GradingWheel wheel)
        {
            writer.WriteStartObject(name);
            writer.WriteNumber("hue", SrgbHueToOklabDegrees(wheel.Hue));
            writer.WriteNumber("saturation",
                Clamp(wheel.Saturation, 0f, 100f) / 100f * GradingSaturationScale);
            writer.WriteEndObject();
        }

        /// <summary>
        /// Fujify converts to grey with an eight-band mix whose sliders
        /// are ±100 Oklab L steps; GreyCard's black and white takes the
        /// same eight band weights as ±1 stops of grey gain. The
        /// conversion and the band order map exactly; the magnitude and
        /// the scene-vs-display domain are approximations.
        /// </summary>
        private static void WriteBlackWhite(Utf8JsonWriter writer, RawEditParameters edit)
        {
            if (!edit.ConvertToGrayscale && edit.GrayscaleMix.IsNeutral) return;

            GrayscaleMixSettings mix = edit.GrayscaleMix;
            writer.WriteStartObject("bw");
            writer.WriteBoolean("enabled", edit.ConvertToGrayscale);
            writer.WriteStartArray("weights");
            writer.WriteNumberValue(Clamp(mix.Red, -100f, 100f) / 100f);
            writer.WriteNumberValue(Clamp(mix.Orange, -100f, 100f) / 100f);
            writer.WriteNumberValue(Clamp(mix.Yellow, -100f, 100f) / 100f);
            writer.WriteNumberValue(Clamp(mix.Green, -100f, 100f) / 100f);
            writer.WriteNumberValue(Clamp(mix.Aqua, -100f, 100f) / 100f);
            writer.WriteNumberValue(Clamp(mix.Blue, -100f, 100f) / 100f);
            writer.WriteNumberValue(Clamp(mix.Purple, -100f, 100f) / 100f);
            writer.WriteNumberValue(Clamp(mix.Magenta, -100f, 100f) / 100f);
            writer.WriteEndArray();
            writer.WriteNumber("strength", 1f);
            writer.WriteEndObject();
        }

        /// <summary>An sRGB hue in degrees as GreyCard's Oklab hue
        /// degrees, the same conversion the grading wheels compile with.</summary>
        internal static float SrgbHueToOklabDegrees(float hue)
        {
            float radians = OkLabColorMath.SrgbHueDegToOklchHueRad(NormalizeHue(hue));
            return NormalizeHue(radians * (180f / MathF.PI));
        }

        /// <summary>The inverse of <see cref="SrgbHueToOklabDegrees"/>, by
        /// nearest search over the sRGB hue circle.</summary>
        internal static float OklabDegreesToSrgbHue(float oklabDegrees)
        {
            float target = NormalizeHue(oklabDegrees);
            float best = 0f;
            float bestDistance = float.MaxValue;
            for (int i = 0; i < 360; i++)
            {
                float distance = HueDistance(SrgbHueToOklabDegrees(i), target);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = i;
                }
            }
            // Refine on the degree's neighbourhood.
            for (int step = -99; step <= 99; step++)
            {
                float candidate = best + step * 0.01f;
                float distance = HueDistance(SrgbHueToOklabDegrees(candidate), target);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = candidate;
                }
            }
            return NormalizeHue(best);
        }

        private static float NormalizeHue(float degrees)
        {
            float wrapped = degrees % 360f;
            return wrapped < 0f ? wrapped + 360f : wrapped;
        }

        private static float HueDistance(float a, float b)
        {
            float d = MathF.Abs(NormalizeHue(a) - NormalizeHue(b));
            return MathF.Min(d, 360f - d);
        }

        /// <summary>
        /// Fujify's display vignette is a factor 1 + amount·t at the
        /// corner; GreyCard's is exposure stops. A negative amount maps
        /// to log2(1 + amount/100); a positive one, which lifts toward
        /// white rather than scaling, to log2(1 + 0.85·amount/100).
        /// GreyCard normalises the corner distance to one, Fujify's runs
        /// to √2, so the midpoint and feather are divided by √2. GreyCard
        /// has no style or highlight protection: every style is one
        /// exposure falloff.
        /// </summary>
        private static void WriteVignette(Utf8JsonWriter writer, RawEditParameters edit)
        {
            float amount = Clamp(edit.Vignette, -100f, 100f);
            if (MathF.Abs(amount) <= 0.01f) return;

            float stops = amount < 0f
                ? MathF.Log2(MathF.Max(1e-4f, 1f + amount / 100f))
                : MathF.Log2(1f + 0.85f * amount / 100f);
            float start = 0.15f + Clamp(edit.VignetteMidpoint, 0f, 100f) / 100f * 0.95f;
            float width = 0.05f + Clamp(edit.VignetteFeather, 0f, 100f) / 100f * 1.10f;
            const float corner = 1.41421356f;

            writer.WriteStartObject("vignette");
            writer.WriteBoolean("enabled", true);
            writer.WriteNumber("amount", stops);
            writer.WriteNumber("midpoint", Clamp(start / corner, 0f, 1f));
            writer.WriteNumber("feather", Clamp(width / corner, 0f, 1f));
            writer.WriteNumber("roundness", Clamp(edit.VignetteRoundness, -100f, 100f) / 100f);
            writer.WriteString("place", "display");
            writer.WriteEndObject();
        }

        /// <summary>
        /// GreyCard's grain fields as written: amount 0..2 (zero is off),
        /// size 0.5..2 thousandths of the frame width, roughness 0..1 and
        /// the cubic or tabular crystal kind. The Fujify grain sliders are
        /// kept in the edit but are not sent.
        /// </summary>
        private static void WriteGrain(Utf8JsonWriter writer, RawEditParameters edit)
        {
            float amount = Clamp(edit.GreyCardGrainAmount, 0f, 2f);
            if (amount <= 0f) return;

            writer.WriteStartObject("grain");
            writer.WriteBoolean("enabled", true);
            writer.WriteNumber("amount", amount);
            writer.WriteNumber("size", Clamp(edit.GreyCardGrainSize, 0.5f, 2f));
            writer.WriteNumber("roughness", Clamp(edit.GreyCardGrainRoughness, 0f, 1f));
            writer.WriteString("kind",
                edit.GreyCardGrainKind == GrainKind.Tabular ? "tabular" : "cubic");
            writer.WriteEndObject();
        }

        private static void WriteOptics(Utf8JsonWriter writer, RawEditParameters edit)
        {
            // The optical finish's four fields, each 0..100 scaled to the
            // native 0..1. Left out at zero so an edit that uses none keeps
            // the JSON it always wrote.
            float bleach = Clamp(edit.BleachBypass, 0f, 100f) / 100f;
            float fade = Clamp(edit.Fade, 0f, 100f) / 100f;
            float diffusion = Clamp(edit.HighlightDiffusion, 0f, 100f) / 100f;
            float halation = Clamp(edit.Halation, 0f, 100f) / 100f;
            if (bleach <= 0f && fade <= 0f && diffusion <= 0f && halation <= 0f)
            {
                return;
            }
            writer.WriteNumber("bleach_bypass", bleach);
            writer.WriteNumber("fade", fade);
            writer.WriteNumber("highlight_diffusion", diffusion);
            writer.WriteNumber("halation", halation);
        }

        /// <summary>
        /// Area 2: the linear-light film effects, a nested <c>film</c> object,
        /// written only when non-neutral (the native section is skipped at
        /// neutral too). The C# sliders are 0..100 (or -100..100, or hue
        /// degrees) and the native fields are fractions:
        /// halation_amount, halation_threshold, halation_radius,
        /// halation_core, diffusion_amount, diffusion_threshold,
        /// diffusion_radius, diffusion_rolloff, diffusion_mid_lift and
        /// wb_amount are divided by 100 (0..1); wb_shadow and wb_highlight
        /// are divided by 100 (-1..1); halation_tint is hue degrees on both
        /// sides; diffusion_reuse_halation is a bool.
        /// </summary>
        private static void WriteFilm(Utf8JsonWriter writer, RawEditParameters edit)
        {
            FilmEffectsSettings film = edit.Film;
            if (film.IsNeutral) return;
            writer.WriteStartObject("film");
            writer.WriteNumber("halation_amount", Clamp(film.HalationAmount, 0f, 100f) / 100f);
            writer.WriteNumber("halation_threshold", Clamp(film.HalationThreshold, 0f, 100f) / 100f);
            writer.WriteNumber("halation_radius", Clamp(film.HalationRadius, 0f, 100f) / 100f);
            writer.WriteNumber("halation_tint", Clamp(film.HalationTint, 0f, 360f));
            writer.WriteNumber("halation_core", Clamp(film.HalationCore, 0f, 100f) / 100f);
            writer.WriteNumber("diffusion_amount", Clamp(film.DiffusionAmount, 0f, 100f) / 100f);
            writer.WriteNumber("diffusion_threshold", Clamp(film.DiffusionThreshold, 0f, 100f) / 100f);
            writer.WriteNumber("diffusion_radius", Clamp(film.DiffusionRadius, 0f, 100f) / 100f);
            writer.WriteNumber("diffusion_rolloff", Clamp(film.DiffusionRolloff, 0f, 100f) / 100f);
            writer.WriteNumber("diffusion_mid_lift", Clamp(film.DiffusionMidLift, 0f, 100f) / 100f);
            writer.WriteBoolean("diffusion_reuse_halation", film.DiffusionReuseHalation);
            writer.WriteNumber("wb_amount", Clamp(film.WbAmount, 0f, 100f) / 100f);
            writer.WriteNumber("wb_shadow", Clamp(film.WbShadow, -100f, 100f) / 100f);
            writer.WriteNumber("wb_highlight", Clamp(film.WbHighlight, -100f, 100f) / 100f);
            writer.WriteEndObject();
        }

        private static void WriteCalibration(Utf8JsonWriter writer, RawEditParameters edit)
        {
            // S45: the seven Lightroom calibration sliders, -100..100, as
            // native snake_case. Neutral is left out so an edit that never
            // used the panel keeps the JSON it always wrote.
            CameraCalibrationSettings cal = edit.Calibration;
            if (cal.IsNeutral) return;
            writer.WriteStartObject("calibration");
            writer.WriteNumber("shadow_tint", Clamp(cal.ShadowTint, -100f, 100f));
            writer.WriteNumber("red_hue", Clamp(cal.RedHue, -100f, 100f));
            writer.WriteNumber("red_saturation", Clamp(cal.RedSaturation, -100f, 100f));
            writer.WriteNumber("green_hue", Clamp(cal.GreenHue, -100f, 100f));
            writer.WriteNumber("green_saturation", Clamp(cal.GreenSaturation, -100f, 100f));
            writer.WriteNumber("blue_hue", Clamp(cal.BlueHue, -100f, 100f));
            writer.WriteNumber("blue_saturation", Clamp(cal.BlueSaturation, -100f, 100f));
            writer.WriteEndObject();
        }

        /// <summary>S46: Fujify's Point Color, active swatches only, in list
        /// order. A neutral swatch changes no pixel, so it is left out;
        /// an edit with none active therefore keeps its JSON bytes.</summary>
        private static void WritePointColor(Utf8JsonWriter writer, RawEditParameters edit)
        {
            List<PointColorTarget> active = edit.PointColors
                .Where(p => !p.IsNeutral)
                .Take(8)
                .ToList();
            if (active.Count == 0) return;
            writer.WriteStartObject("point_color");
            writer.WriteStartArray("swatches");
            foreach (PointColorTarget p in active)
            {
                writer.WriteStartObject();
                writer.WriteNumber("lum", p.Lum);
                writer.WriteNumber("chroma", MathF.Max(0f, p.Chroma));
                writer.WriteNumber("hue", p.HueDeg);
                writer.WriteNumber("hue_shift", Clamp(p.HueShift, -100f, 100f));
                writer.WriteNumber("sat_shift", Clamp(p.SatShift, -100f, 100f));
                writer.WriteNumber("lum_shift", Clamp(p.LumShift, -100f, 100f));
                writer.WriteNumber("variance", Clamp(p.Variance, -100f, 100f));
                writer.WriteNumber("range", Clamp(p.Range, 0f, 100f));
                writer.WriteNumber("hue_range", Clamp(p.HueRange, 0f, 100f));
                writer.WriteNumber("sat_range", Clamp(p.SatRange, 0f, 100f));
                writer.WriteNumber("lum_range", Clamp(p.LumRange, 0f, 100f));
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        private static void ReadPointColor(JsonElement root, RawEditParameters edit)
        {
            if (!root.TryGetProperty("point_color", out JsonElement pc) ||
                pc.ValueKind != JsonValueKind.Object ||
                !pc.TryGetProperty("swatches", out JsonElement swatches) ||
                swatches.ValueKind != JsonValueKind.Array)
            {
                return;
            }
            edit.PointColors.Clear();
            foreach (JsonElement s in swatches.EnumerateArray())
            {
                if (edit.PointColors.Count >= 8) break;
                if (s.ValueKind != JsonValueKind.Object) continue;
                float lum = ReadFloat(s, "lum", 0.5f);
                float chroma = MathF.Max(0f, ReadFloat(s, "chroma", 0.1f));
                float hue = ReadFloat(s, "hue", 0f);
                edit.PointColors.Add(new PointColorTarget
                {
                    Lum = lum,
                    Chroma = chroma,
                    HueDeg = hue,
                    SwatchHex = SwatchHexFromOklch(lum, chroma, hue),
                    HueShift = Clamp(ReadFloat(s, "hue_shift", 0f), -100f, 100f),
                    SatShift = Clamp(ReadFloat(s, "sat_shift", 0f), -100f, 100f),
                    LumShift = Clamp(ReadFloat(s, "lum_shift", 0f), -100f, 100f),
                    Variance = Clamp(ReadFloat(s, "variance", 0f), -100f, 100f),
                    Range = Clamp(ReadFloat(s, "range", 50f), 0f, 100f),
                    HueRange = Clamp(ReadFloat(s, "hue_range", 50f), 0f, 100f),
                    SatRange = Clamp(ReadFloat(s, "sat_range", 50f), 0f, 100f),
                    LumRange = Clamp(ReadFloat(s, "lum_range", 50f), 0f, 100f)
                });
            }
        }

        /// <summary>Reads the four optical-finish fields <see cref="WriteOptics"/>
        /// writes at the root, 0..1 back to the slider's 0..100.</summary>
        private static void ReadOptics(JsonElement root, RawEditParameters edit)
        {
            edit.BleachBypass = Clamp(ReadFloat(root, "bleach_bypass", 0f) * 100f, 0f, 100f);
            edit.Fade = Clamp(ReadFloat(root, "fade", 0f) * 100f, 0f, 100f);
            edit.HighlightDiffusion = Clamp(
                ReadFloat(root, "highlight_diffusion", 0f) * 100f, 0f, 100f);
            edit.Halation = Clamp(ReadFloat(root, "halation", 0f) * 100f, 0f, 100f);
        }

        /// <summary>
        /// Area 2: reads the <c>film</c> section <see cref="WriteFilm"/>
        /// writes, each native fraction back to its slider. Absent, it
        /// leaves the neutral defaults, so an edit saved before the
        /// section loads unchanged.
        /// </summary>
        private static void ReadFilm(JsonElement root, RawEditParameters edit)
        {
            if (!root.TryGetProperty("film", out JsonElement film) ||
                film.ValueKind != JsonValueKind.Object)
            {
                return;
            }
            edit.Film.HalationAmount = Clamp(
                ReadFloat(film, "halation_amount", 0f) * 100f, 0f, 100f);
            edit.Film.HalationThreshold = Clamp(
                ReadFloat(film, "halation_threshold", 0.5f) * 100f, 0f, 100f);
            edit.Film.HalationRadius = Clamp(
                ReadFloat(film, "halation_radius", 0.5f) * 100f, 0f, 100f);
            edit.Film.HalationTint = Clamp(ReadFloat(film, "halation_tint", 20f), 0f, 360f);
            edit.Film.HalationCore = Clamp(
                ReadFloat(film, "halation_core", 0.35f) * 100f, 0f, 100f);
            edit.Film.DiffusionAmount = Clamp(
                ReadFloat(film, "diffusion_amount", 0f) * 100f, 0f, 100f);
            edit.Film.DiffusionThreshold = Clamp(
                ReadFloat(film, "diffusion_threshold", 0.5f) * 100f, 0f, 100f);
            edit.Film.DiffusionRadius = Clamp(
                ReadFloat(film, "diffusion_radius", 0.5f) * 100f, 0f, 100f);
            edit.Film.DiffusionRolloff = Clamp(
                ReadFloat(film, "diffusion_rolloff", 0.5f) * 100f, 0f, 100f);
            edit.Film.DiffusionMidLift = Clamp(
                ReadFloat(film, "diffusion_mid_lift", 0f) * 100f, 0f, 100f);
            if (film.TryGetProperty("diffusion_reuse_halation", out JsonElement reuse) &&
                reuse.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                edit.Film.DiffusionReuseHalation = reuse.GetBoolean();
            }
            edit.Film.WbAmount = Clamp(ReadFloat(film, "wb_amount", 0f) * 100f, 0f, 100f);
            edit.Film.WbShadow = Clamp(ReadFloat(film, "wb_shadow", 0f) * 100f, -100f, 100f);
            edit.Film.WbHighlight = Clamp(
                ReadFloat(film, "wb_highlight", 0f) * 100f, -100f, 100f);
        }

        /// <summary>The picked color a target names, for the swatch
        /// button: the Oklab target back in display sRGB. The native
        /// schema carries no label, only the color the stage reads.</summary>
        private static string SwatchHexFromOklch(float l, float chroma, float hueDeg)
        {
            float h = hueDeg * (MathF.PI / 180f);
            OkLabColorMath.OklabToLinearSrgb(
                l, chroma * MathF.Cos(h), chroma * MathF.Sin(h),
                out float lr, out float lg, out float lb);
            byte r = ChannelByte(FLog2ColorPipeline.LinearToSrgbChannel(Clamp(lr, 0f, 1f)));
            byte g = ChannelByte(FLog2ColorPipeline.LinearToSrgbChannel(Clamp(lg, 0f, 1f)));
            byte b = ChannelByte(FLog2ColorPipeline.LinearToSrgbChannel(Clamp(lb, 0f, 1f)));
            return $"#{r:X2}{g:X2}{b:X2}";
        }

        private static byte ChannelByte(float srgb) =>
            (byte)Math.Clamp((int)MathF.Round(srgb * 255f), 0, 255);

        private static void ReadCalibration(JsonElement root, RawEditParameters edit)
        {
            if (!root.TryGetProperty("calibration", out JsonElement cal) ||
                cal.ValueKind != JsonValueKind.Object)
            {
                return;
            }
            edit.Calibration.ShadowTint = Clamp(ReadFloat(cal, "shadow_tint", 0f), -100f, 100f);
            edit.Calibration.RedHue = Clamp(ReadFloat(cal, "red_hue", 0f), -100f, 100f);
            edit.Calibration.RedSaturation = Clamp(ReadFloat(cal, "red_saturation", 0f), -100f, 100f);
            edit.Calibration.GreenHue = Clamp(ReadFloat(cal, "green_hue", 0f), -100f, 100f);
            edit.Calibration.GreenSaturation = Clamp(ReadFloat(cal, "green_saturation", 0f), -100f, 100f);
            edit.Calibration.BlueHue = Clamp(ReadFloat(cal, "blue_hue", 0f), -100f, 100f);
            edit.Calibration.BlueSaturation = Clamp(ReadFloat(cal, "blue_saturation", 0f), -100f, 100f);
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
            edit.Dehaze = Clamp(ReadFloat(detail, "dehaze", 0f) * 100f, -100f, 100f);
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
            edit.GreyCardNoiseEnabled = enabled;
            if (!enabled)
            {
                return;
            }
            edit.GreyCardNoiseStrength = Clamp(
                ReadFloat(noise, "strength", 1.5f), 0.5f, 3f);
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
            edit.GreyCardSharpenAmount = enabled
                ? Clamp(ReadFloat(sharpen, "amount", 0f) * 100f, 0f, 200f)
                : 0f;
            edit.GreyCardSharpenRadius = Clamp(ReadFloat(sharpen, "radius", 1f), 0.5f, 3f);
            edit.GreyCardSharpenThreshold = Clamp(
                ReadFloat(sharpen, "threshold", 0f) * 100f, 0f, 10f);
        }

        private static void ReadCaptureSharpen(JsonElement root, RawEditParameters edit)
        {
            if (!root.TryGetProperty("sharpen", out JsonElement sharpen) ||
                sharpen.ValueKind != JsonValueKind.Object)
            {
                return;
            }
            edit.GreyCardCaptureSharpenEnabled =
                !sharpen.TryGetProperty("enabled", out JsonElement e) ||
                e.ValueKind != JsonValueKind.False;
            edit.GreyCardCaptureSharpenAutoRadius = !sharpen.TryGetProperty(
                "auto_radius", out JsonElement ar) || ar.ValueKind != JsonValueKind.False;
            edit.GreyCardCaptureSharpenRadius = Clamp(
                ReadFloat(sharpen, "radius", 0.75f), 0.4f, 2f);
            edit.GreyCardCaptureSharpenIterations = (int)Math.Clamp(
                ReadFloat(sharpen, "iterations", 10f), 1f, 20f);
            edit.GreyCardCaptureSharpenAutoThreshold = !sharpen.TryGetProperty(
                "auto_threshold", out JsonElement at_) || at_.ValueKind != JsonValueKind.False;
            edit.GreyCardCaptureSharpenThreshold = Clamp(
                ReadFloat(sharpen, "threshold", 0f) * 100f, 0f, 100f);
        }

        private static void ReadLens(JsonElement root, RawEditParameters edit)
        {
            if (!root.TryGetProperty("lens", out JsonElement lens) ||
                lens.ValueKind != JsonValueKind.Object)
            {
                return;
            }
            bool enabled = !lens.TryGetProperty("enabled", out JsonElement e) ||
                           e.ValueKind != JsonValueKind.False;
            edit.LensCorrectionMode = enabled ? LensCorrectionMode.Auto : LensCorrectionMode.Off;
            edit.LensLcpFile = null;
            if (lens.TryGetProperty("chosen", out JsonElement chosen) &&
                chosen.ValueKind == JsonValueKind.Object)
            {
                edit.LensCorrectionMode = LensCorrectionMode.Manual;
                if (chosen.TryGetProperty("database", out JsonElement db) &&
                    db.ValueKind == JsonValueKind.String)
                {
                    edit.LensProfileModel = db.GetString();
                }
                else if (chosen.TryGetProperty("lcp", out JsonElement lcp) &&
                         lcp.ValueKind == JsonValueKind.String)
                {
                    edit.LensLcpFile = lcp.GetString();
                    edit.LensProfileModel = null;
                }
            }
            if (lens.TryGetProperty("distortion", out JsonElement distortion))
                edit.LensFixDistortion = distortion.ValueKind == JsonValueKind.True;
            if (lens.TryGetProperty("chromatic_aberration", out JsonElement ca))
                edit.LensFixChromaticAberration = ca.ValueKind == JsonValueKind.True;
            if (lens.TryGetProperty("vignetting", out JsonElement vignette))
                edit.LensFixVignetting = vignette.ValueKind == JsonValueKind.True;
            edit.LensManualDistortion = Clamp(ReadFloat(lens, "manual", 0f) * 200f, -100f, 100f);
            edit.LensManualCaRed = Clamp(ReadFloat(lens, "ca_red", 0f) * 10000f, -100f, 100f);
            edit.LensManualCaBlue = Clamp(ReadFloat(lens, "ca_blue", 0f) * 10000f, -100f, 100f);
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

        private static void ReadCurves(JsonElement root, RawEditParameters edit)
        {
            if (!root.TryGetProperty("curves", out JsonElement curves) ||
                curves.ValueKind != JsonValueKind.Object)
            {
                return;
            }
            if (curves.TryGetProperty("parametric", out JsonElement parametric) &&
                parametric.ValueKind == JsonValueKind.Object)
            {
                edit.ParametricCurve.Highlights = Clamp(ReadFloat(parametric, "highlights", 0f) * 100f, -100f, 100f);
                edit.ParametricCurve.Lights = Clamp(ReadFloat(parametric, "lights", 0f) * 100f, -100f, 100f);
                edit.ParametricCurve.Darks = Clamp(ReadFloat(parametric, "darks", 0f) * 100f, -100f, 100f);
                edit.ParametricCurve.Shadows = Clamp(ReadFloat(parametric, "shadows", 0f) * 100f, -100f, 100f);
                if (parametric.TryGetProperty("splits", out JsonElement splits) &&
                    splits.ValueKind == JsonValueKind.Array && splits.GetArrayLength() >= 3)
                {
                    edit.ParametricCurve.ShadowSplit = Clamp(splits[0].GetSingle() * 100f, 0f, 100f);
                    edit.ParametricCurve.MidtoneSplit = Clamp(splits[1].GetSingle() * 100f, 0f, 100f);
                    edit.ParametricCurve.HighlightSplit = Clamp(splits[2].GetSingle() * 100f, 0f, 100f);
                }
            }
            ReadCurve(curves, "rgb", edit.CurveRgb);
            ReadCurve(curves, "red", edit.CurveRed);
            ReadCurve(curves, "green", edit.CurveGreen);
            ReadCurve(curves, "blue", edit.CurveBlue);
        }

        private static void ReadCurve(JsonElement curves, string name, List<ToneCurvePoint> target)
        {
            if (!curves.TryGetProperty(name, out JsonElement points) ||
                points.ValueKind != JsonValueKind.Array)
            {
                return;
            }
            var parsed = new List<ToneCurvePoint>(points.GetArrayLength());
            foreach (JsonElement p in points.EnumerateArray())
            {
                if (p.ValueKind != JsonValueKind.Array || p.GetArrayLength() < 2) continue;
                parsed.Add(new ToneCurvePoint(
                    Clamp(p[0].GetSingle(), 0f, 1f),
                    Clamp(p[1].GetSingle(), 0f, 1f)));
            }
            if (parsed.Count >= 2)
            {
                target.Clear();
                target.AddRange(parsed);
            }
        }

        private static void ReadGrading(JsonElement root, RawEditParameters edit)
        {
            if (!root.TryGetProperty("grading", out JsonElement grading) ||
                grading.ValueKind != JsonValueKind.Object)
            {
                return;
            }
            edit.ColorGrading.Shadows = ReadGradingWheel(grading, "shadows");
            edit.ColorGrading.Midtones = ReadGradingWheel(grading, "midtones");
            edit.ColorGrading.Highlights = ReadGradingWheel(grading, "highlights");
            edit.ColorGrading.Balance = Clamp(ReadFloat(grading, "balance", 0f) * 100f, -100f, 100f);
        }

        private static GradingWheel ReadGradingWheel(JsonElement grading, string name)
        {
            if (!grading.TryGetProperty(name, out JsonElement wheel) ||
                wheel.ValueKind != JsonValueKind.Object)
            {
                return default;
            }
            float hue = wheel.TryGetProperty("hue", out JsonElement h) &&
                        h.ValueKind == JsonValueKind.Number
                ? OklabDegreesToSrgbHue(h.GetSingle())
                : 0f;
            float saturation = Clamp(
                ReadFloat(wheel, "saturation", 0f) / GradingSaturationScale * 100f, 0f, 100f);
            return new GradingWheel(hue, saturation, 0f);
        }

        private static void ReadBlackWhite(JsonElement root, RawEditParameters edit)
        {
            if (!root.TryGetProperty("bw", out JsonElement bw) ||
                bw.ValueKind != JsonValueKind.Object)
            {
                return;
            }
            edit.ConvertToGrayscale = bw.TryGetProperty("enabled", out JsonElement e) &&
                                      e.ValueKind == JsonValueKind.True;
            if (!bw.TryGetProperty("weights", out JsonElement weights) ||
                weights.ValueKind != JsonValueKind.Array)
            {
                return;
            }
            var values = new float[8];
            int i = 0;
            foreach (JsonElement item in weights.EnumerateArray())
            {
                if (i >= 8) break;
                values[i++] = item.ValueKind == JsonValueKind.Number
                    ? Clamp(item.GetSingle() * 100f, -100f, 100f)
                    : 0f;
            }
            edit.GrayscaleMix.Red = values[0];
            edit.GrayscaleMix.Orange = values[1];
            edit.GrayscaleMix.Yellow = values[2];
            edit.GrayscaleMix.Green = values[3];
            edit.GrayscaleMix.Aqua = values[4];
            edit.GrayscaleMix.Blue = values[5];
            edit.GrayscaleMix.Purple = values[6];
            edit.GrayscaleMix.Magenta = values[7];
        }

        private static void ReadVignette(JsonElement root, RawEditParameters edit)
        {
            if (!root.TryGetProperty("vignette", out JsonElement vignette) ||
                vignette.ValueKind != JsonValueKind.Object)
            {
                return;
            }
            float stops = ReadFloat(vignette, "amount", 0f);
            float amount = stops < 0f
                ? (MathF.Pow(2f, stops) - 1f) * 100f
                : (MathF.Pow(2f, stops) - 1f) / 0.85f * 100f;
            edit.Vignette = Clamp(amount, -100f, 100f);
            edit.VignetteMidpoint = Clamp(
                (ReadFloat(vignette, "midpoint", 0.5f) * 1.41421356f - 0.15f) / 0.95f * 100f,
                0f, 100f);
            edit.VignetteFeather = Clamp(
                (ReadFloat(vignette, "feather", 0.5f) * 1.41421356f - 0.05f) / 1.10f * 100f,
                0f, 100f);
            edit.VignetteRoundness = Clamp(ReadFloat(vignette, "roundness", 0f) * 100f, -100f, 100f);
        }

        private static void ReadGrain(JsonElement root, RawEditParameters edit)
        {
            if (!root.TryGetProperty("grain", out JsonElement grain) ||
                grain.ValueKind != JsonValueKind.Object)
            {
                return;
            }
            float amount = Clamp(ReadFloat(grain, "amount", 0f), 0f, 2f);
            edit.GreyCardGrainAmount = amount;
            edit.GreyCardGrainSize = Clamp(
                ReadFloat(grain, "size", 0.5f), 0.5f, 2f);
            edit.GreyCardGrainRoughness = Clamp(
                ReadFloat(grain, "roughness", 0.5f), 0f, 1f);
            string? kind = grain.TryGetProperty("kind", out JsonElement k) &&
                           k.ValueKind == JsonValueKind.String
                ? k.GetString()
                : null;
            edit.GreyCardGrainKind =
                string.Equals(kind, "tabular", StringComparison.OrdinalIgnoreCase)
                    ? GrainKind.Tabular
                    : GrainKind.Cubic;
        }

        private static float Amount(float value) =>
            Clamp(value, -100f, 100f) / 100f;

        private static void ReadGeometry(JsonElement geometry, RawEditParameters edit, float frameAspect)
        {
            int turns = (int)ReadFloat(geometry, "turns", 0f);
            bool flip = geometry.TryGetProperty("flip", out JsonElement f) &&
                f.ValueKind == JsonValueKind.True;
            var (steps, flipHorizontal) = FromGreyCardFacing(turns, flip);
            edit.Rotation90Steps = steps;
            // The JSON keeps the transform, not which slider set it, so a
            // vertical mirror comes back as the canonical horizontal one.
            edit.FlipHorizontal = flipHorizontal;
            edit.FlipVertical = false;

            edit.StraightenAngleDeg = Clamp(
                -ReadFloat(geometry, "angle", 0f), -45f, 45f);
            float planeAspect = steps % 2 == 1
                ? 1f / SafeAspect(frameAspect)
                : SafeAspect(frameAspect);
            (float vertical, float horizontal) = PerspectiveSliders(
                ReadFloat(geometry, "vertical", 0f),
                ReadFloat(geometry, "horizontal", 0f),
                planeAspect);
            edit.PerspectiveVertical = vertical;
            edit.PerspectiveHorizontal = horizontal;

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

        /// <summary>
        /// The ACROS R/Ye/G colour filters' linear-sRGB gains (after white
        /// balance and exposure, before noise reduction and the LUT). The
        /// values are in linear sRGB; GreyCard's working space is linear
        /// Rec.2020, so the host applies
        /// <c>M(2020→sRGB) · diag(g) · M(sRGB→2020)</c>, not the same
        /// diagonal.
        /// </summary>
        public static (float R, float G, float B) AcrosFilterGains(MonoColorFilter filter) =>
            filter switch
            {
                MonoColorFilter.Red => (1.50f, 0.80f, 0.40f),
                MonoColorFilter.Yellow => (1.20f, 1.10f, 0.50f),
                MonoColorFilter.Green => (0.70f, 1.25f, 0.70f),
                _ => (1f, 1f, 1f)
            };

        /// <summary>The FFI's <c>mono_filter</c> code: 0 none, 1 red,
        /// 2 yellow, 3 green. It is not the enum's order.</summary>
        public static int MonoFilterCode(MonoColorFilter filter) => filter switch
        {
            MonoColorFilter.Red => 1,
            MonoColorFilter.Yellow => 2,
            MonoColorFilter.Green => 3,
            _ => 0
        };

        /// <summary>The inverse of <see cref="MonoFilterCode"/>.</summary>
        public static MonoColorFilter MonoFilterFromCode(int code) => code switch
        {
            1 => MonoColorFilter.Red,
            2 => MonoColorFilter.Yellow,
            3 => MonoColorFilter.Green,
            _ => MonoColorFilter.None
        };

        /// <summary>Fujify's Color Chrome strength: Weak 0.5 × 0.437,
        /// Strong 0.437, Off zero. It multiplies the density op's output,
        /// after the LUT and outside the LUT-strength blend.</summary>
        public static float ColorChromeStrength(EffectStrength strength) => strength switch
        {
            EffectStrength.Weak => 0.5f * ColorChromeScale,
            EffectStrength.Strong => ColorChromeScale,
            _ => 0f
        };

        /// <summary>Fujify's Color Chrome FX Blue strength: Weak 0.5,
        /// Strong 1.0, Off zero.</summary>
        public static float FxBlueStrength(EffectStrength strength) => strength switch
        {
            EffectStrength.Weak => 0.5f,
            EffectStrength.Strong => 1f,
            _ => 0f
        };

        public static EffectStrength ColorChromeFromStrength(float strength) =>
            strength <= 1e-4f
                ? EffectStrength.Off
                : strength >= ColorChromeScale * 0.75f
                    ? EffectStrength.Strong
                    : EffectStrength.Weak;

        public static EffectStrength FxBlueFromStrength(float strength) =>
            strength <= 1e-4f
                ? EffectStrength.Off
                : strength >= 0.75f
                    ? EffectStrength.Strong
                    : EffectStrength.Weak;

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

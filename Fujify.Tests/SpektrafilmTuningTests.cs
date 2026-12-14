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

using System.Text.Json;
using Fujify.Services.Camera.Spektrafilm;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// The Spektrafilm tuning document: the slot layout pinned against
    /// <see cref="SpektrafilmOptions.CreateDefault"/>, sparse JSON, clamping, the
    /// conditional slots (DIR, preflash, chemistry, scan correction) and dye-order
    /// codes. Pure managed; no native library.
    /// </summary>
    [Trait("Category", "Fast")]
    public sealed class SpektrafilmTuningTests
    {
        [Fact]
        public void DefaultDocumentMatchesTheEngineDefaultSlotForSlot()
        {
            SpektrafilmOptions expected = SpektrafilmOptions.CreateDefault();
            foreach (bool directScanAvailable in new[] { true, false })
            {
                SpektrafilmOptions actual = SpektrafilmTuning
                    .CreateDefault()
                    .ToOptions(directScanAvailable);
                AssertSlotForSlot(expected, actual);
            }
        }

        [Fact]
        public void DefaultDocumentEncodesToNull()
        {
            Assert.Null(SpektrafilmTuning.CreateDefault().Encode());
            Assert.Null(SpektrafilmTuning.Decode(null).Encode());
            Assert.Null(SpektrafilmTuning.Decode(string.Empty).Encode());
            Assert.Null(SpektrafilmTuning.Decode("{}").Encode());
        }

        [Fact]
        public void OnlyChangedFieldsAreEncoded()
        {
            string json = SpektrafilmTuning.Decode("{\"filmGamma\":1.75}").Encode()!;
            using var document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            Assert.Single(root.EnumerateObject());
            Assert.Equal(1.75f, root.GetProperty("filmGamma").GetSingle());

            // A knee edit writes the nested object with only the changed member.
            string knee = SpektrafilmTuning
                .Decode("{\"inputGamutKnee\":{\"threshold\":0.4}}")
                .Encode()!;
            using var kneeDocument = JsonDocument.Parse(knee);
            JsonElement kneeRoot = kneeDocument.RootElement;
            Assert.Single(kneeRoot.EnumerateObject());
            JsonElement kneeObject = kneeRoot.GetProperty("inputGamutKnee");
            Assert.Single(kneeObject.EnumerateObject());
            Assert.Equal(0.4f, kneeObject.GetProperty("threshold").GetSingle());
        }

        [Fact]
        public void SparseDocumentRoundTrips()
        {
            const string json = "{\"cameraExposureEv\":-1.25,\"filmGamma\":2.1,\"dirEnabled\":false," +
                                "\"dirAmount\":0.4,\"spectralAdaptationSurface\":true," +
                                "\"printExposure\":1.6,\"preflashExposure\":0.02," +
                                "\"preflashYellowShift\":12,\"printChemistryEnabled\":true," +
                                "\"printGammaRed\":1.3,\"scanWhiteCorrection\":true," +
                                "\"scanWhiteLevel\":0.9,\"outputGamutMethod\":3," +
                                "\"filmDyeOrder\":\"CYM\",\"printDyeOrder\":\"YMC\"}";
            SpektrafilmTuning decoded = SpektrafilmTuning.Decode(json);
            SpektrafilmTuning again = SpektrafilmTuning.Decode(decoded.Encode());

            Assert.Equal(decoded.Encode(), again.Encode());
            Assert.Equal(-1.25f, again.CameraExposureEv);
            Assert.Equal(2.1f, again.FilmGamma);
            Assert.False(again.DirEnabled);
            Assert.Equal(0.4f, again.DirAmount);
            Assert.True(again.SpectralAdaptationSurface);
            Assert.Equal(1.6f, again.PrintExposure);
            Assert.Equal(0.02f, again.PreflashExposure);
            Assert.Equal(12f, again.PreflashYellowShift);
            Assert.True(again.PrintChemistryEnabled);
            Assert.Equal(1.3f, again.PrintGammaRed);
            Assert.True(again.ScanWhiteCorrection);
            Assert.Equal(0.9f, again.ScanWhiteLevel);
            Assert.Equal(3, again.OutputGamutMethod);
            Assert.Equal(1, again.FilmDyeOrder);
            Assert.Equal(5, again.PrintDyeOrder);
        }

        [Fact]
        public void OutOfRangeValuesClamp()
        {
            SpektrafilmTuning tuning = SpektrafilmTuning.Decode(
                "{\"cameraExposureEv\":99,\"filmGamma\":0,\"dirAmount\":-1," +
                "\"spectralBlur\":40,\"printExposure\":-3,\"scanWhiteLevel\":5," +
                "\"spectralMethod\":9,\"outputGamutMethod\":12,\"filmDyeOrder\":99," +
                "\"printDyeOrder\":-4,\"inputGamutKnee\":{\"threshold\":5," +
                "\"limit\":0.2,\"power\":99}}");

            Assert.Equal(5f, tuning.CameraExposureEv);
            Assert.Equal(0.1f, tuning.FilmGamma);
            Assert.Equal(0f, tuning.DirAmount);
            Assert.Equal(5f, tuning.SpectralBlur);
            Assert.Equal(0f, tuning.PrintExposure);
            Assert.Equal(1f, tuning.ScanWhiteLevel);
            Assert.Equal(1, tuning.SpectralMethod);
            Assert.Equal(5, tuning.OutputGamutMethod);
            Assert.Equal(5, tuning.FilmDyeOrder);
            Assert.Equal(0, tuning.PrintDyeOrder);
            Assert.Equal(0.99f, tuning.InputGamutKneeThreshold);
            // threshold 0.99 lifts the limit's floor to 1.0, so 0.2 clamps to 1.0
            Assert.Equal(1f, tuning.InputGamutKneeLimit);
            Assert.Equal(16f, tuning.InputGamutKneePower);
        }

        [Fact]
        public void DirSlotsFollowTheHasDirRule()
        {
            SpektrafilmOptions disabled = SpektrafilmTuning
                .Decode("{\"dirEnabled\":false}").ToOptions(false);
            Assert.Equal(0f, disabled.FilmOptions[2]);
            Assert.Equal(0f, disabled.FilmOptions[3]);
            Assert.Equal(0f, disabled.FilmOptions[4]);
            Assert.Equal(0f, disabled.FilmOptions[5]);

            SpektrafilmOptions zeroAmount = SpektrafilmTuning
                .Decode("{\"dirAmount\":0}").ToOptions(false);
            Assert.Equal(0f, zeroAmount.FilmOptions[2]);

            SpektrafilmOptions noLayers = SpektrafilmTuning
                .Decode("{\"dirSameLayer\":0,\"dirInterLayer\":0}").ToOptions(false);
            Assert.Equal(0f, noLayers.FilmOptions[2]);

            SpektrafilmOptions tuned = SpektrafilmTuning.Decode(
                    "{\"dirAmount\":0.6,\"dirSameLayer\":0.5,\"dirInterLayer\":0.25}")
                .ToOptions(false);
            Assert.Equal(1f, tuned.FilmOptions[2]);
            Assert.Equal(0.6f, tuned.FilmOptions[3]);
            Assert.Equal(0.5f, tuned.FilmOptions[4]);
            Assert.Equal(0.25f, tuned.FilmOptions[5]);
        }

        [Fact]
        public void PreflashAndChemistrySlotsAreConditional()
        {
            SpektrafilmOptions noPreflash = SpektrafilmTuning.Decode(
                    "{\"preflashYellowShift\":20,\"preflashMagentaShift\":-10}")
                .ToOptions(false);
            Assert.Equal(0f, noPreflash.PrintOptions[5]);
            Assert.Equal(0f, noPreflash.PrintOptions[6]);
            Assert.Equal(0f, noPreflash.PrintOptions[7]);

            SpektrafilmOptions preflash = SpektrafilmTuning.Decode(
                    "{\"preflashExposure\":0.02,\"preflashYellowShift\":20," +
                    "\"preflashMagentaShift\":-10}")
                .ToOptions(false);
            Assert.Equal(0.02f, preflash.PrintOptions[5]);
            Assert.Equal(-10f, preflash.PrintOptions[6]);
            Assert.Equal(20f, preflash.PrintOptions[7]);

            SpektrafilmOptions noChemistry = SpektrafilmTuning
                .Decode("{\"printGamma\":1.4}").ToOptions(false);
            for (int i = 8; i <= 13; i++)
            {
                Assert.Equal(1f, noChemistry.PrintOptions[i]);
            }
            Assert.Equal(0f, noChemistry.PrintOptions[14]);

            SpektrafilmOptions chemistry = SpektrafilmTuning.Decode(
                    "{\"printChemistryEnabled\":true,\"printGamma\":1.4," +
                    "\"printGammaBlue\":1.2,\"printDeveloperExhaustion\":0.5}")
                .ToOptions(false);
            Assert.Equal(1.4f, chemistry.PrintOptions[8]);
            Assert.Equal(1f, chemistry.PrintOptions[9]);
            Assert.Equal(1.2f, chemistry.PrintOptions[13]);
            Assert.Equal(0.5f, chemistry.PrintOptions[14]);
        }

        [Fact]
        public void ScanCorrectionSlotsFollowAvailability()
        {
            const string document = "{\"scanWhiteCorrection\":true,\"scanWhiteLevel\":0.8," +
                                    "\"scanBlackCorrection\":true,\"scanBlackLevel\":0.2}";

            SpektrafilmOptions unavailable = SpektrafilmTuning.Decode(document).ToOptions(false);
            Assert.Equal(0f, unavailable.ScanOptions[0]);
            Assert.Equal(0.98f, unavailable.ScanOptions[1]);
            Assert.Equal(0f, unavailable.ScanOptions[2]);
            Assert.Equal(0.01f, unavailable.ScanOptions[3]);

            SpektrafilmOptions available = SpektrafilmTuning.Decode(document).ToOptions(true);
            Assert.Equal(1f, available.ScanOptions[0]);
            Assert.Equal(0.8f, available.ScanOptions[1]);
            Assert.Equal(1f, available.ScanOptions[2]);
            Assert.Equal(0.2f, available.ScanOptions[3]);

            SpektrafilmOptions off = SpektrafilmTuning.CreateDefault().ToOptions(true);
            Assert.Equal(0f, off.ScanOptions[0]);
            Assert.Equal(0.98f, off.ScanOptions[1]);
            Assert.Equal(0f, off.ScanOptions[2]);
            Assert.Equal(0.01f, off.ScanOptions[3]);

            // The grain slots stay at the upstream defaults and are never exposed.
            Assert.Equal(0.03f, available.ScanOptions[8]);
            Assert.Equal(0.03f, available.ScanOptions[9]);
            Assert.Equal(0.03f, available.ScanOptions[10]);
        }

        [Fact]
        public void DyeOrderCodesRoundTripFromZeroToFive()
        {
            for (int code = 0; code <= 5; code++)
            {
                string name = SpektrafilmTuning.DyeOrderName(code);
                SpektrafilmTuning byName = SpektrafilmTuning.Decode(
                    "{\"filmDyeOrder\":\"" + name + "\",\"printDyeOrder\":" + code + "}");
                SpektrafilmOptions options = byName.ToOptions(false);
                Assert.Equal(code, options.FilmDyeOrder);
                Assert.Equal(code, options.PaperDyeOrder);
                Assert.Equal(code, byName.FilmDyeOrder);
                Assert.Equal(code, byName.PrintDyeOrder);
            }

            Assert.Equal("CMY", SpektrafilmTuning.DyeOrderName(0));
            Assert.Equal("CYM", SpektrafilmTuning.DyeOrderName(1));
            Assert.Equal("MCY", SpektrafilmTuning.DyeOrderName(2));
            Assert.Equal("MYC", SpektrafilmTuning.DyeOrderName(3));
            Assert.Equal("YCM", SpektrafilmTuning.DyeOrderName(4));
            Assert.Equal("YMC", SpektrafilmTuning.DyeOrderName(5));
        }

        [Fact]
        public void UnknownAndMalformedFieldsAreIgnored()
        {
            SpektrafilmTuning tuning = SpektrafilmTuning.Decode(
                "{\"filmGamma\":2.0,\"unknown\":123,\"dirEnabled\":\"yes\"," +
                "\"preflashExposure\":null,\"inputGamutKnee\":\"bad\"," +
                "\"filmDyeOrder\":\"ZZZ\",\"printExposure\":[1,2]}");

            Assert.Equal(2.0f, tuning.FilmGamma);
            Assert.True(tuning.DirEnabled);
            Assert.Equal(0f, tuning.PreflashExposure);
            Assert.Equal(0, tuning.FilmDyeOrder);
            Assert.Equal(1f, tuning.PrintExposure);
            Assert.NotNull(tuning.Encode());

            Assert.Null(SpektrafilmTuning.Decode("{not json").Encode());
            Assert.Null(SpektrafilmTuning.Decode("[1,2,3]").Encode());
            Assert.Null(SpektrafilmTuning.Decode("\"text\"").Encode());
        }

        private static void AssertSlotForSlot(SpektrafilmOptions expected, SpektrafilmOptions actual)
        {
            Assert.Equal(expected.FilmOptions, actual.FilmOptions);
            Assert.Equal(expected.PrintOptions, actual.PrintOptions);
            Assert.Equal(expected.ScanOptions, actual.ScanOptions);
            Assert.Equal(expected.FilmDyeOrder, actual.FilmDyeOrder);
            Assert.Equal(expected.PaperDyeOrder, actual.PaperDyeOrder);
        }
    }
}

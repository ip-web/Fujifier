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
using System.Linq;
using Fujify.Localization;
using Fujify.Services.Camera.Spektrafilm;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// The app-owned Spektrafilm tuning catalogue: Film / Print / Scan groups,
    /// the presence and identity of every control, the upstream section-visibility
    /// rules, and complete localization of every label in all twelve languages.
    /// </summary>
    [Trait("Category", "Fast")]
    public sealed class SpektrafilmCatalogueTests
    {
        [Fact]
        public void GroupsAreFilmPrintAndScanInOrder()
        {
            Assert.Equal(
                new[] { "film", "print", "scan" },
                SpektrafilmCatalogue.Groups.Select(group => group.Id).ToArray());
            Assert.Equal(3, SpektrafilmCatalogue.Groups.Count);
            Assert.All(SpektrafilmCatalogue.Groups, group => Assert.NotEmpty(group.Controls));
        }

        [Fact]
        public void ControlsCoverEveryExposedTuningFieldExactlyOnce()
        {
            Assert.Equal(41, SpektrafilmCatalogue.Controls.Count);
            Assert.Equal(41, SpektrafilmCatalogue.Controls.Select(control => control.Id).Distinct().Count());

            string[] film = Ids("film");
            string[] print = Ids("print");
            string[] scan = Ids("scan");

            Assert.Contains("cameraExposureEv", film);
            Assert.Contains("filmGamma", film);
            Assert.Contains("filmDyeOrder", film);
            Assert.Contains("dirEnabled", film);
            Assert.Contains("spectralMethod", film);
            Assert.Contains("inputGamutKneeLimit", film);

            Assert.Contains("printExposure", print);
            Assert.Contains("printExposureCompensation", print);
            Assert.Contains("printDyeOrder", print);
            Assert.Contains("preflashExposure", print);
            Assert.Contains("printChemistryEnabled", print);
            Assert.Contains("printDeveloperExhaustion", print);
            Assert.DoesNotContain("cameraExposureEv", print);

            Assert.Contains("scanWhiteCorrection", scan);
            Assert.Contains("scanBlackLevel", scan);
            Assert.Contains("outputGamutMethod", scan);
            Assert.Contains("outputGamutKneePower", scan);
        }

        [Fact]
        public void EveryControlMapsToATuningField()
        {
            SpektrafilmTuning probe = SpektrafilmTuning.CreateDefault();
            foreach (SpektrafilmControl control in SpektrafilmCatalogue.Controls)
            {
                bool known = control.Kind switch
                {
                    SpektrafilmControlKind.Number =>
                        probe.TrySetNumber(control.Id, control.Bound.Default),
                    SpektrafilmControlKind.Flag =>
                        probe.TrySetFlag(control.Id, control.DefaultFlag),
                    SpektrafilmControlKind.Choice =>
                        probe.TrySetChoice(control.Id, control.DefaultCode),
                    _ => false
                };
                Assert.True(known, $"catalogue control '{control.Id}' has no tuning field");
            }
        }

        [Fact]
        public void PrintGroupOnlyShowsForANegativeWithAPaper()
        {
            Assert.False(SpektrafilmCatalogue.IsGroupVisible("print", hasPrintPaper: false));
            Assert.True(SpektrafilmCatalogue.IsGroupVisible("print", hasPrintPaper: true));
            Assert.True(SpektrafilmCatalogue.IsGroupVisible("film", hasPrintPaper: false));
            Assert.True(SpektrafilmCatalogue.IsGroupVisible("scan", hasPrintPaper: false));
        }

        [Fact]
        public void DirSlidersHideUntilDirIsEnabled()
        {
            SpektrafilmTuning tuning = SpektrafilmTuning.CreateDefault();
            Assert.True(Visible("dirAmount", tuning, true));
            Assert.True(Visible("dirSameLayer", tuning, true));
            Assert.True(Visible("dirInterLayer", tuning, true));

            tuning.DirEnabled = false;
            Assert.False(Visible("dirAmount", tuning, true));
            Assert.False(Visible("dirSameLayer", tuning, true));
            Assert.False(Visible("dirInterLayer", tuning, true));
            Assert.True(Visible("dirEnabled", tuning, true));
        }

        [Fact]
        public void PreflashShiftsHideAtZeroExposure()
        {
            SpektrafilmTuning tuning = SpektrafilmTuning.CreateDefault();
            Assert.False(Visible("preflashYellowShift", tuning, true));
            Assert.False(Visible("preflashMagentaShift", tuning, true));
            Assert.True(Visible("preflashExposure", tuning, true));

            tuning.PreflashExposure = 0.01f;
            Assert.True(Visible("preflashYellowShift", tuning, true));
            Assert.True(Visible("preflashMagentaShift", tuning, true));
        }

        [Fact]
        public void ChemistryGammasHideUntilEnabled()
        {
            SpektrafilmTuning tuning = SpektrafilmTuning.CreateDefault();
            Assert.True(Visible("printChemistryEnabled", tuning, true));
            Assert.False(Visible("printGamma", tuning, true));
            Assert.False(Visible("printGammaRed", tuning, true));
            Assert.False(Visible("printDeveloperExhaustion", tuning, true));

            tuning.PrintChemistryEnabled = true;
            Assert.True(Visible("printGamma", tuning, true));
            Assert.True(Visible("printGammaRed", tuning, true));
            Assert.True(Visible("printDeveloperExhaustion", tuning, true));
        }

        [Fact]
        public void ScanLevelsNeedTheirCorrectionAndDirectScan()
        {
            SpektrafilmTuning tuning = SpektrafilmTuning.CreateDefault();
            Assert.False(Visible("scanWhiteLevel", tuning, directScanAvailable: true));
            Assert.False(Visible("scanBlackLevel", tuning, directScanAvailable: true));

            tuning.ScanWhiteCorrection = true;
            tuning.ScanBlackCorrection = true;
            Assert.False(Visible("scanWhiteLevel", tuning, directScanAvailable: false));
            Assert.False(Visible("scanBlackLevel", tuning, directScanAvailable: false));

            Assert.True(Visible("scanWhiteLevel", tuning, directScanAvailable: true));
            Assert.True(Visible("scanBlackLevel", tuning, directScanAvailable: true));

            tuning.ScanWhiteCorrection = false;
            Assert.False(Visible("scanWhiteLevel", tuning, directScanAvailable: true));
            Assert.True(Visible("scanBlackLevel", tuning, directScanAvailable: true));
        }

        [Fact]
        public void SpectralAndGamutRowsFollowTheChosenMethod()
        {
            SpektrafilmTuning tuning = SpektrafilmTuning.CreateDefault();
            Assert.True(Visible("spectralAdaptationWindow", tuning, true));
            Assert.True(Visible("spectralBlur", tuning, true));
            Assert.True(Visible("inputGamutCompression", tuning, true));
            Assert.True(Visible("inputGamutKneeThreshold", tuning, true));

            tuning.SpectralMethod = 1;
            Assert.False(Visible("spectralAdaptationWindow", tuning, true));
            Assert.False(Visible("spectralBlur", tuning, true));
            Assert.False(Visible("inputGamutCompression", tuning, true));
            Assert.False(Visible("inputGamutKneeThreshold", tuning, true));

            tuning.SpectralMethod = 0;
            tuning.InputGamutCompression = false;
            Assert.False(Visible("inputGamutMethod", tuning, true));
            Assert.False(Visible("inputGamutKneeThreshold", tuning, true));
            Assert.True(Visible("inputGamutCompression", tuning, true));
        }

        [Fact]
        public void OutputKneeHidesOnlyForTheOffAlgorithm()
        {
            SpektrafilmTuning tuning = SpektrafilmTuning.CreateDefault();
            Assert.True(Visible("outputGamutKneeThreshold", tuning, true));
            Assert.True(Visible("outputGamutKneePower", tuning, true));

            tuning.OutputGamutMethod = 1;
            Assert.False(Visible("outputGamutKneeThreshold", tuning, true));
            Assert.False(Visible("outputGamutKneeLimit", tuning, true));

            tuning.OutputGamutMethod = 2;
            Assert.True(Visible("outputGamutKneeThreshold", tuning, true));
        }

        [Fact]
        public void EveryLabelKeyHasAllTwelveTranslations()
        {
            Assert.Equal(12, LocalizationManager.SpektrafilmLanguageOrder.Length);
            foreach (KeyValuePair<string, string[]> entry in LocalizationManager.SpektrafilmStrings)
            {
                Assert.Equal(12, entry.Value.Length);
                Assert.All(entry.Value, value => Assert.False(string.IsNullOrWhiteSpace(value)));
            }
        }

        [Fact]
        public void CatalogueLabelsAndLocalizedStringsAgree()
        {
            var expected = new HashSet<string>(StringComparer.Ordinal)
            {
                "CamSpektrafilmControlsHeader", "CamSpektrafilmReset"
            };
            foreach (SpektrafilmCatalogueGroup group in SpektrafilmCatalogue.Groups)
            {
                expected.Add(group.TitleKey);
                foreach (SpektrafilmControl control in group.Controls)
                {
                    expected.Add(control.LabelKey);
                    foreach (SpektrafilmChoice choice in control.Choices)
                    {
                        if (choice.LabelKey != null) expected.Add(choice.LabelKey);
                    }
                }
            }

            Assert.Equal(
                expected.OrderBy(key => key, StringComparer.Ordinal).ToArray(),
                LocalizationManager.SpektrafilmStrings.Keys
                    .OrderBy(key => key, StringComparer.Ordinal)
                    .ToArray());
        }

        [Fact]
        public void EveryPanelLabelResolvesInEveryLanguage()
        {
            try
            {
                foreach (string language in LocalizationManager.SpektrafilmLanguageOrder)
                {
                    LocalizationManager.Instance.SetLanguage(language);
                    Assert.NotEqual("CamSpektrafilmControlsHeader",
                        LocalizationManager.Tr("CamSpektrafilmControlsHeader"));
                    Assert.NotEqual("CamSpektrafilmReset", LocalizationManager.Tr("CamSpektrafilmReset"));
                    foreach (SpektrafilmCatalogueGroup group in SpektrafilmCatalogue.Groups)
                    {
                        Assert.False(string.IsNullOrWhiteSpace(group.Title));
                        Assert.NotEqual(group.TitleKey, group.Title);
                        foreach (SpektrafilmControl control in group.Controls)
                        {
                            Assert.False(string.IsNullOrWhiteSpace(control.Label));
                            Assert.NotEqual(control.LabelKey, control.Label);
                            foreach (SpektrafilmChoice choice in control.Choices)
                            {
                                Assert.False(string.IsNullOrWhiteSpace(choice.Label));
                            }
                        }
                    }
                }
            }
            finally
            {
                LocalizationManager.Instance.SetLanguage("en");
            }
        }

        private static string[] Ids(string groupId) =>
            SpektrafilmCatalogue.Groups
                .Single(group => group.Id == groupId)
                .Controls
                .Select(control => control.Id)
                .ToArray();

        private static bool Visible(
            string id, SpektrafilmTuning tuning, bool directScanAvailable) =>
            SpektrafilmCatalogue.IsControlVisible(
                SpektrafilmCatalogue.Control(id)!, tuning, directScanAvailable);
    }
}

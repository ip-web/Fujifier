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
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Stage 4: the editor section registry is the single source for the
    /// mobile tab/section hosting. These tests keep the registry, the AXAML
    /// CommandParameters and the view-model visibility in sync and prove that
    /// every setting stays reachable exactly once.
    /// </summary>
    [Trait("Category", "Fast")]
    public class EditorSectionRegistryTests
    {
        private static readonly XNamespace Ns = "https://github.com/avaloniaui";

        [Fact]
        public void SectionKeys_All_ShouldBeDescribedExactlyOnce()
        {
            Assert.Equal(
                PhotoEditorViewModel.SectionKeys.All.Count,
                PhotoEditorViewModel.SectionKeys.All.Distinct().Count());

            foreach (string key in PhotoEditorViewModel.SectionKeys.All)
            {
                Assert.Single(EditorSectionRegistry.All, d => d.Key == key);
            }

            // The registry may also describe the two saved-list panels, but
            // every other entry must be a SectionKeys member.
            foreach (var descriptor in EditorSectionRegistry.All)
            {
                if (descriptor.Key == EditorPanelKeys.SavedRecipes ||
                    descriptor.Key == EditorPanelKeys.SavedPresets)
                {
                    continue;
                }
                Assert.Contains(descriptor.Key, PhotoEditorViewModel.SectionKeys.All);
            }
        }

        [Fact]
        public void MobileTabRail_ShouldTakeEveryCommandParameterFromTheRegistry()
        {
            XDocument doc = LoadEditorAxaml();

            List<string> parameters = doc.Descendants()
                .Where(e => (string?)e.Attribute("Command") == "{Binding SelectMobileTabCommand}")
                .Select(e => (string?)e.Attribute("CommandParameter") ?? string.Empty)
                .ToList();

            // Ten rail buttons plus the top-bar film chip.
            Assert.Equal(11, parameters.Count);
            Assert.True(
                EditorMobileTabs.All.ToHashSet().SetEquals(
                    StaticReferences(parameters, "EditorMobileTabs")));
        }

        [Fact]
        public void SectionToggles_ShouldTakeEveryCommandParameterFromTheRegistry()
        {
            XDocument doc = LoadEditorAxaml();

            List<string> parameters = doc.Descendants()
                .Where(e => (string?)e.Attribute("Command") == "{Binding ToggleSectionCommand}")
                .Select(e => (string?)e.Attribute("CommandParameter") ?? string.Empty)
                .ToList();

            Assert.Equal(PhotoEditorViewModel.SectionKeys.All.Count, parameters.Count);
            Assert.True(
                PhotoEditorViewModel.SectionKeys.All.ToHashSet().SetEquals(
                    StaticReferences(parameters, "EditorSectionRegistry")));
        }

        [Fact]
        public void ModeAndToolSwitches_ShouldUseTheRegistryConstants()
        {
            XDocument doc = LoadEditorAxaml();

            List<string> modeParameters = CommandParameters(doc, "SetEditorModeCommand");
            Assert.Equal(4, modeParameters.Count);
            Assert.All(modeParameters, p => Assert.StartsWith("{x:Static vm:EditorModeKeys.", p));

            List<string> toolParameters = CommandParameters(doc, "ActivateEditorToolCommand");
            Assert.Equal(5, toolParameters.Count);
            Assert.All(toolParameters, p => Assert.StartsWith("{x:Static vm:EditorToolKeys.", p));
        }

        /// <summary>
        /// Every section the registry hosts on a mobile tab must belong to a
        /// tab that exists in that mode, and every content tab must have
        /// something to show (a hosted section) or be a tool / mode-switch tab.
        /// </summary>
        [Theory]
        [InlineData(EditorWorkMode.FilmRecipe)]
        [InlineData(EditorWorkMode.FullEditor)]
        public void MobileTabTable_ShouldAgreeWithTheSectionHosts(EditorWorkMode mode)
        {
            foreach (var descriptor in EditorSectionRegistry.All)
            {
                if (!descriptor.Supports(mode)) continue;
                foreach (string tab in descriptor.MobileTabsFor(mode))
                {
                    Assert.True(EditorMobileTabs.IsAvailable(tab, mode),
                        $"{descriptor.Key} is hosted on unavailable tab {tab} in {mode}.");
                }
            }

            foreach (string tab in EditorMobileTabs.ForMode(mode))
            {
                var tabDescriptor = EditorMobileTabs.Find(tab);
                Assert.NotNull(tabDescriptor);
                bool hasContent = EditorSectionRegistry.SectionsFor(mode, tab).Count > 0;
                Assert.True(
                    hasContent || tabDescriptor!.IsToolTab || tabDescriptor.OpensFullEditorFromRecipe,
                    $"Mobile tab {tab} is empty in {mode}.");
            }
        }

        [Fact]
        public void FilmRecipeMobile_ShouldShowOneFilmPanelAndOneTonePanel()
        {
            PhotoEditorViewModel vm = NewEditor();
            Dictionary<string, int> hosts = EditorReachability.CountHosts(vm, EditorWorkMode.FilmRecipe);

            Assert.Equal(1, hosts[EditorSectionRegistry.FilmSimulation]);
            Assert.Equal(1, hosts[EditorSectionRegistry.RecipeToneEffects]);

            // One film picker: the thumbnail browser replaces the compact
            // combo in this context, and it is open so the choice is visible.
            vm.SelectMobileTab(EditorMobileTabs.Film);
            Assert.False(vm.IsFilmComboVisible);
            Assert.True(vm.IsFilmBrowserExpanded);

            // The two tabs that used to re-host the tone panel are gone in
            // recipe mode; full editor still has them.
            Assert.False(vm.IsMobileTabEffectsAvailable);
            Assert.False(vm.IsMobileTabDetailAvailable);
            vm.WorkMode = EditorWorkMode.FullEditor;
            Assert.True(vm.IsMobileTabEffectsAvailable);
            Assert.True(vm.IsMobileTabDetailAvailable);
            Assert.True(vm.IsFilmComboVisible);

            // Switching back to recipe mode moves an Effects selection to the
            // tab that actually hosts the recipe tone panel.
            vm.SelectMobileTab(EditorMobileTabs.Effects);
            vm.WorkMode = EditorWorkMode.FilmRecipe;
            Assert.Equal(EditorMobileTabs.Light, vm.ActiveMobileTab);

            // Desktop keeps the compact combo; the recipe dedupe is mobile only.
            vm.IsMobileLayout = false;
            Assert.True(vm.IsFilmComboVisible);
        }

        [Theory]
        [InlineData(EditorWorkMode.FilmRecipe)]
        [InlineData(EditorWorkMode.FullEditor)]
        public void MobileSections_ShouldKeepEverySettingReachable(EditorWorkMode mode)
        {
            PhotoEditorViewModel vm = NewEditor();
            Dictionary<string, int> hosts = EditorReachability.CountHosts(vm, mode);

            foreach (var descriptor in EditorSectionRegistry.All)
            {
                int expected = EditorSectionRegistry.HostCount(descriptor.Key, mode);
                Assert.Equal(expected, hosts[descriptor.Key]);
                if (!descriptor.Supports(mode))
                {
                    Assert.Equal(0, hosts[descriptor.Key]);
                }
                else if (expected == 0)
                {
                    // Desktop-only panel: it must still be reachable on desktop.
                    vm.IsMobileLayout = false;
                    Assert.True(EditorReachability.IsVisible(vm, descriptor.Key), $"{descriptor.Key} is unreachable in {mode}.");
                    vm.IsMobileLayout = true;
                }
                else
                {
                    Assert.True(hosts[descriptor.Key] >= 1, $"{descriptor.Key} is unreachable in {mode}.");
                }
            }

            if (mode == EditorWorkMode.FilmRecipe)
            {
                // Recipe mode is single-host by construction: one tab per panel.
                foreach (string key in EditorSectionRegistry.KeysForMode(mode))
                {
                    Assert.Equal(1, hosts[key]);
                }
            }
            else
            {
                // Pre-existing full-editor sharing, unchanged by Stage 4: the
                // Color & Effects panel is reachable from Color and Effects.
                Assert.Equal(
                    new[] { EditorSectionRegistry.ColorEffects },
                    hosts.Where(pair => pair.Value > 1).Select(pair => pair.Key).ToArray());
            }
        }

        private static List<string> CommandParameters(XDocument doc, string commandName) =>
            doc.Descendants()
                .Where(e => (string?)e.Attribute("Command") == $"{{Binding {commandName}}}")
                .Select(e => (string?)e.Attribute("CommandParameter") ?? string.Empty)
                .ToList();

        private static HashSet<string> StaticReferences(IEnumerable<string> parameters, string type)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (string parameter in parameters)
            {
                string prefix = $"{{x:Static vm:{type}.";
                Assert.StartsWith(prefix, parameter);
                Assert.EndsWith("}", parameter);
                names.Add(parameter[prefix.Length..^1]);
            }
            return names;
        }

        private static XDocument LoadEditorAxaml()
        {
            string path = Path.Combine(AppContext.BaseDirectory, "TestContent", "PhotoEditorView.axaml");
            Assert.True(File.Exists(path), "TestContent/PhotoEditorView.axaml is missing from the test output.");
            return XDocument.Load(path);
        }

        internal static PhotoEditorViewModel NewEditor() =>
            new(
                new NoopDialogService(),
                new ThumbnailService(),
                new NoopMetadataService(),
                settingsService: new InMemorySettingsService(),
                catalogService: new PhotoCatalogService(
                    Path.Combine(Path.GetTempPath(), $"fujify_section_registry_{Guid.NewGuid():N}.json"),
                    persistToDisk: false));
    }

    /// <summary>
    /// Reusable reachability walk: for one editor mode it visits every mobile
    /// tab in the registry and counts how many tabs render each described
    /// panel. A panel is a contiguous block of controls, so a host count of
    /// one for the block is a host count of one for every setting inside it.
    /// </summary>
    internal static class EditorReachability
    {
        internal static Dictionary<string, int> CountHosts(PhotoEditorViewModel vm, EditorWorkMode mode)
        {
            var counts = EditorSectionRegistry.All.ToDictionary(d => d.Key, _ => 0, StringComparer.Ordinal);
            vm.IsMobileLayout = true;

            foreach (string tab in EditorMobileTabs.All)
            {
                if (!EditorMobileTabs.IsAvailable(tab, mode)) continue;
                // Grading and Optics in recipe mode switch the editor to Full
                // Editor; they are navigation, not recipe panel hosts.
                if (mode == EditorWorkMode.FilmRecipe &&
                    EditorMobileTabs.Find(tab)!.OpensFullEditorFromRecipe)
                {
                    continue;
                }

                vm.WorkMode = mode;
                vm.SelectMobileTab(tab);
                vm.IsMobileDrawerOpen = true;

                foreach (var descriptor in EditorSectionRegistry.All)
                {
                    if (IsVisible(vm, descriptor.Key))
                    {
                        counts[descriptor.Key]++;
                    }
                }
            }

            return counts;
        }

        internal static bool IsVisible(PhotoEditorViewModel vm, string key) => key switch
        {
            EditorSectionRegistry.FilmSimulation => vm.IsFilmOrRecipesBlockVisible,
            EditorSectionRegistry.SavedRecipes => vm.IsFilmRecipesPanelVisible,
            EditorSectionRegistry.SavedPresets => vm.IsEditorPresetsPanelVisible,
            EditorSectionRegistry.RecipeWhiteBalance => vm.IsRecipeWbBlockVisible,
            EditorSectionRegistry.RecipeToneEffects => vm.IsRecipeToneBlockVisible,
            EditorSectionRegistry.WhiteBalance => vm.IsFullEditorWbVisible,
            EditorSectionRegistry.Tone => vm.IsFullEditorToneVisible,
            EditorSectionRegistry.ToneCurve => vm.IsFullEditorToneCurveVisible,
            EditorSectionRegistry.ColorEffects => vm.IsFullEditorColorEffectsVisible,
            EditorSectionRegistry.HslMixer => vm.IsFullEditorHslMixerVisible,
            EditorSectionRegistry.PointColor => vm.IsFullEditorPointColorVisible,
            EditorSectionRegistry.ColorGrading => vm.IsFullEditorGradingVisible,
            EditorSectionRegistry.Calibration => vm.IsFullEditorCalibrationVisible,
            EditorSectionRegistry.Detail => vm.IsFullEditorDetailVisible,
            EditorSectionRegistry.CropQuick => vm.IsFullEditorCropQuickVisible,
            EditorSectionRegistry.LensCorrection => vm.IsFullEditorLensCorrectionVisible,
            EditorSectionRegistry.Transform => vm.IsFullEditorTransformVisible,
            _ => throw new ArgumentOutOfRangeException(nameof(key), key, "No visibility probe for this section.")
        };
    }
}

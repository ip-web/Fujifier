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
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// Independent Stage 4 checks for the film-recipe mobile dedupe. Where
    /// <see cref="EditorSectionRegistryTests"/> asks the implementer's own
    /// reachability helper whether a section is hosted, these tests walk the
    /// shipped AXAML: every inspector panel is mapped to its registry key and
    /// every setting binding is counted across the panels that can be visible
    /// together. Nothing here calls the registry's visibility helpers to
    /// decide what the view shows; the view is read from the XML.
    /// </summary>
    [Trait("Category", "Fast")]
    public class FilmRecipeMobileReachabilityTests
    {
        private const string BindingPrefix = "{Binding ";
        private const string MobileTabStaticPrefix = "{x:Static vm:EditorMobileTabs.";

        private static readonly XNamespace Ns = "https://github.com/avaloniaui";

        /// <summary>
        /// The IsVisible binding on each inspector panel root, mapped to the
        /// registry key that describes the panel. The property names are the
        /// public forwarding members of <see cref="PhotoEditorViewModel"/>.
        /// </summary>
        private static readonly IReadOnlyDictionary<string, string> PanelVisibilityToSection =
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["IsFilmOrRecipesBlockVisible"] = EditorSectionRegistry.FilmSimulation,
                ["IsFilmRecipesPanelVisible"] = EditorSectionRegistry.SavedRecipes,
                ["IsEditorPresetsPanelVisible"] = EditorSectionRegistry.SavedPresets,
                ["IsRecipeWbBlockVisible"] = EditorSectionRegistry.RecipeWhiteBalance,
                ["IsRecipeToneBlockVisible"] = EditorSectionRegistry.RecipeToneEffects,
                ["IsFullEditorWbVisible"] = EditorSectionRegistry.WhiteBalance,
                ["IsFullEditorToneVisible"] = EditorSectionRegistry.Tone,
                ["IsFullEditorToneCurveVisible"] = EditorSectionRegistry.ToneCurve,
                ["IsFullEditorColorEffectsVisible"] = EditorSectionRegistry.ColorEffects,
                ["IsFullEditorHslMixerVisible"] = EditorSectionRegistry.HslMixer,
                ["IsFullEditorPointColorVisible"] = EditorSectionRegistry.PointColor,
                ["IsFullEditorGradingVisible"] = EditorSectionRegistry.ColorGrading,
                ["IsFullEditorCalibrationVisible"] = EditorSectionRegistry.Calibration,
                ["IsFullEditorDetailVisible"] = EditorSectionRegistry.Detail,
                ["IsFullEditorCropQuickVisible"] = EditorSectionRegistry.CropQuick,
                ["IsFullEditorLensCorrectionVisible"] = EditorSectionRegistry.LensCorrection,
                ["IsFullEditorTransformVisible"] = EditorSectionRegistry.Transform
            };

        /// <summary>
        /// Attributes that carry an edited value. IsVisible, Command,
        /// CommandParameter, Classes.*, IsEnabled, Content and the brush
        /// attributes are UI wiring or capability flags, not settings.
        /// </summary>
        private static readonly HashSet<string> ValueBindingAttributes =
            new(StringComparer.Ordinal) { "Value", "IsChecked", "SelectedItem", "SelectedIndex", "Text" };

        /// <summary>
        /// Item templates bind item-context properties (Name, ShortTag, ...),
        /// not editor settings; two lists would otherwise look like a
        /// duplicated setting.
        /// </summary>
        private static readonly HashSet<string> TemplateElementNames =
            new(StringComparer.Ordinal) { "DataTemplate", "ItemsPanelTemplate", "ControlTemplate" };

        /// <summary>
        /// Which registry sections host each engine control group. The map is
        /// documented by hand because several groups are bound through
        /// derived properties (segmented buttons, curve points, color wheels);
        /// the test grounds it against <see cref="EditControlCatalog"/> by
        /// checking that every catalog field name found in a panel belongs to
        /// one of that group's documented hosts.
        /// </summary>
        private static readonly IReadOnlyDictionary<EditControlGroup, string[]> ControlGroupHosts =
            new Dictionary<EditControlGroup, string[]>
            {
                [EditControlGroup.FilmSimulation] = [EditorSectionRegistry.FilmSimulation],
                [EditControlGroup.CustomLut] = [EditorSectionRegistry.FilmSimulation],
                [EditControlGroup.MonoFilter] = [EditorSectionRegistry.FilmSimulation],
                [EditControlGroup.WhiteBalance] =
                    [EditorSectionRegistry.WhiteBalance, EditorSectionRegistry.RecipeWhiteBalance],
                [EditControlGroup.Light] =
                    [EditorSectionRegistry.Tone, EditorSectionRegistry.RecipeToneEffects],
                [EditControlGroup.DynamicRange] = [EditorSectionRegistry.RecipeToneEffects],
                [EditControlGroup.ColorGlobal] = [EditorSectionRegistry.ColorEffects],
                [EditControlGroup.ColorMixer] = [EditorSectionRegistry.HslMixer],
                [EditControlGroup.Detail] =
                    [EditorSectionRegistry.Detail, EditorSectionRegistry.ColorEffects, EditorSectionRegistry.RecipeToneEffects],
                [EditControlGroup.Defringe] = [EditorSectionRegistry.ColorEffects],
                [EditControlGroup.Sharpen] =
                    [EditorSectionRegistry.Detail, EditorSectionRegistry.RecipeToneEffects],
                [EditControlGroup.SharpenDetail] = [EditorSectionRegistry.Detail],
                [EditControlGroup.NoiseReduction] =
                    [EditorSectionRegistry.Detail, EditorSectionRegistry.RecipeToneEffects],
                [EditControlGroup.NoiseDetail] = [EditorSectionRegistry.Detail],
                [EditControlGroup.ColorNoise] = [EditorSectionRegistry.Detail],
                [EditControlGroup.HotPixels] = [EditorSectionRegistry.Detail],
                [EditControlGroup.Dehaze] = [EditorSectionRegistry.ColorEffects],
                [EditControlGroup.ColorChrome] =
                    [EditorSectionRegistry.ColorEffects, EditorSectionRegistry.RecipeToneEffects],
                [EditControlGroup.ToneCurve] = [EditorSectionRegistry.ToneCurve],
                [EditControlGroup.PointColor] = [EditorSectionRegistry.PointColor],
                [EditControlGroup.ColorGrading] = [EditorSectionRegistry.ColorGrading],
                [EditControlGroup.Calibration] = [EditorSectionRegistry.Calibration],
                [EditControlGroup.Grayscale] = [EditorSectionRegistry.HslMixer],
                [EditControlGroup.Vignette] = [EditorSectionRegistry.ColorEffects],
                [EditControlGroup.Grain] =
                    [EditorSectionRegistry.Detail, EditorSectionRegistry.ColorEffects, EditorSectionRegistry.RecipeToneEffects],
                [EditControlGroup.OpticalEffects] = [EditorSectionRegistry.ColorEffects],
                [EditControlGroup.FilmEffects] = [EditorSectionRegistry.ColorEffects],
                [EditControlGroup.Geometry] = [EditorSectionRegistry.CropQuick],
                [EditControlGroup.GeometryKeystone] = [EditorSectionRegistry.Transform],
                [EditControlGroup.LensCorrection] = [EditorSectionRegistry.LensCorrection]
            };

        /// <summary>
        /// Groups whose controls live outside the inspector section registry.
        /// The reason is asserted, not just recorded: the camera HUD still
        /// binds the WB shift, and the mask/heal cards still exist.
        /// </summary>
        private static readonly IReadOnlyDictionary<EditControlGroup, string> ControlGroupsOutsideTheRegistry =
            new Dictionary<EditControlGroup, string>
            {
                [EditControlGroup.WbFineShift] =
                    "retired from the editor inspector in 2bc2687; the camera HUD still hosts the sliders",
                [EditControlGroup.Masks] =
                    "the mask card is a tool card, not an inspector section",
                [EditControlGroup.Retouch] =
                    "the heal and red-eye cards are tool cards, not inspector sections"
            };

        private static readonly Lazy<IReadOnlyDictionary<string, HashSet<string>>> PanelSettings =
            new(ReadPanelSettings);

        private readonly ITestOutputHelper _output;

        public FilmRecipeMobileReachabilityTests(ITestOutputHelper output)
        {
            _output = output;
        }

        // ==================== 1. Registry shape ====================

        [Fact]
        public void Registry_ShouldDescribeEverySectionAndTabExactlyOnce()
        {
            Assert.Equal(EditorMobileTabs.All.Count, EditorMobileTabs.All.Distinct().Count());
            Assert.Equal(EditorMobileTabs.All.Count, EditorMobileTabs.Descriptors.Count);
            Assert.True(EditorMobileTabs.All.ToHashSet().SetEquals(
                EditorMobileTabs.Descriptors.Select(d => d.Key)));
            Assert.All(EditorMobileTabs.All, tab => Assert.NotNull(EditorMobileTabs.Find(tab)));

            Assert.Equal(
                EditorSectionRegistry.All.Count,
                EditorSectionRegistry.All.Select(d => d.Key).Distinct().Count());
            Assert.All(PhotoEditorViewModel.SectionKeys.All,
                key => Assert.Single(EditorSectionRegistry.All, d => d.Key == key));

            foreach (var descriptor in EditorSectionRegistry.All)
            {
                Assert.True(
                    PhotoEditorViewModel.SectionKeys.All.Contains(descriptor.Key) ||
                    descriptor.Key == EditorPanelKeys.SavedRecipes ||
                    descriptor.Key == EditorPanelKeys.SavedPresets,
                    $"{descriptor.Key} is neither a SectionKeys member nor a known saved-list panel.");
            }
        }

        [Theory]
        [InlineData(EditorWorkMode.FilmRecipe)]
        [InlineData(EditorWorkMode.FullEditor)]
        public void Registry_ShouldNeverHostASectionTwiceOnMobile(EditorWorkMode mode)
        {
            foreach (var descriptor in EditorSectionRegistry.All)
            {
                int hosts = EditorSectionRegistry.HostCount(descriptor.Key, mode);
                if (!descriptor.Supports(mode))
                {
                    Assert.Equal(0, hosts);
                    continue;
                }

                if (descriptor.Key == EditorSectionRegistry.CropQuick)
                {
                    // Desktop-only panel: on mobile the Crop tool tab shows the
                    // crop card instead of this quick launcher.
                    Assert.Equal(0, hosts);
                }
                else if (mode == EditorWorkMode.FilmRecipe)
                {
                    // Recipe hosting is single-tab by construction.
                    Assert.Equal(1, hosts);
                }
                else if (descriptor.Key == EditorSectionRegistry.ColorEffects)
                {
                    // Pre-existing full-editor sharing: Color and Effects.
                    Assert.Equal(2, hosts);
                }
                else
                {
                    Assert.Equal(1, hosts);
                }

                Assert.Equal(
                    descriptor.FullEditorMobileTabs.Count,
                    descriptor.FullEditorMobileTabs.Distinct().Count());
                foreach (string tab in descriptor.MobileTabsFor(mode))
                {
                    Assert.True(
                        EditorMobileTabs.IsAvailable(tab, mode),
                        $"{descriptor.Key} is hosted on {tab}, which {mode} does not show.");
                }
            }
        }

        [Fact]
        public void FilmRecipeMobile_ShouldHostTheFilmAndTonePanelsOnOneTabEach()
        {
            Assert.Equal(1, EditorSectionRegistry.HostCount(
                EditorSectionRegistry.FilmSimulation, EditorWorkMode.FilmRecipe));
            Assert.Equal(1, EditorSectionRegistry.HostCount(
                EditorSectionRegistry.RecipeToneEffects, EditorWorkMode.FilmRecipe));
            Assert.Equal(
                EditorMobileTabs.Film,
                EditorSectionRegistry.Find(EditorSectionRegistry.FilmSimulation)!.FilmRecipeMobileTab);
            Assert.Equal(
                EditorMobileTabs.Light,
                EditorSectionRegistry.Find(EditorSectionRegistry.RecipeToneEffects)!.FilmRecipeMobileTab);

            // Full-editor-only panels stay out of the recipe rail.
            Assert.Equal(0, EditorSectionRegistry.HostCount(
                EditorSectionRegistry.SavedPresets, EditorWorkMode.FilmRecipe));
            Assert.Equal(0, EditorSectionRegistry.HostCount(
                EditorSectionRegistry.Detail, EditorWorkMode.FilmRecipe));
        }

        // ==================== 2. AXAML panel mapping and setting reachability ====================

        [Fact]
        public void SectionPanels_ShouldMapOneToOneOntoTheRegistry()
        {
            XDocument doc = LoadEditorAxaml();
            Dictionary<string, XElement> roots = FindSectionPanelRoots(doc);

            Assert.Equal(PanelVisibilityToSection.Count, roots.Count);
            Assert.Equal(EditorSectionRegistry.All.Count, roots.Count);
            foreach (var descriptor in EditorSectionRegistry.All)
            {
                Assert.True(roots.TryGetValue(descriptor.Key, out XElement? root),
                    $"No AXAML panel maps to registry section {descriptor.Key}.");
                Assert.Equal("StackPanel", root!.Name.LocalName);
                string classes = (string?)root.Attribute("Classes") ?? string.Empty;
                Assert.Contains(
                    "editor-group",
                    classes.Split(' ', StringSplitOptions.RemoveEmptyEntries));
            }
        }

        [Fact]
        public void MobileTabContexts_ShouldNotBindASettingInTwoVisiblePanels()
        {
            var contexts = new List<(string Label, IReadOnlyList<string> Panels)>();
            foreach (EditorWorkMode mode in Enum.GetValues<EditorWorkMode>())
            {
                foreach (string tab in EditorMobileTabs.ForMode(mode))
                {
                    contexts.Add(($"{mode}/{tab}", EditorSectionRegistry.SectionsFor(mode, tab)));
                }
            }

            // Eight recipe tabs and ten full-editor tabs.
            Assert.Equal(
                EditorMobileTabs.ForMode(EditorWorkMode.FilmRecipe).Count +
                EditorMobileTabs.ForMode(EditorWorkMode.FullEditor).Count,
                contexts.Count);
            Assert.All(contexts, context => AssertNoDuplicateSetting(context.Label, context.Panels));
        }

        [Theory]
        [InlineData(EditorWorkMode.FilmRecipe)]
        [InlineData(EditorWorkMode.FullEditor)]
        public void DesktopContext_ShouldNotBindASettingInTwoVisiblePanels(EditorWorkMode mode)
        {
            AssertNoDuplicateSetting(
                $"desktop/{mode}", EditorSectionRegistry.KeysForMode(mode));
        }

        [Theory]
        [InlineData(EditorWorkMode.FilmRecipe)]
        [InlineData(EditorWorkMode.FullEditor)]
        public void ModeSettings_ShouldAppearOncePerRegistryHost(EditorWorkMode mode)
        {
            IReadOnlyDictionary<string, HashSet<string>> panels = PanelSettings.Value;
            var actual = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (string tab in EditorMobileTabs.ForMode(mode))
            {
                foreach (string panel in EditorSectionRegistry.SectionsFor(mode, tab))
                {
                    foreach (string setting in panels[panel])
                    {
                        actual[setting] = actual.GetValueOrDefault(setting) + 1;
                    }
                }
            }

            var expected = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var descriptor in EditorSectionRegistry.All.Where(d => d.Supports(mode)))
            {
                int hosts = EditorSectionRegistry.HostCount(descriptor.Key, mode);
                if (hosts == 0) continue;
                foreach (string setting in panels[descriptor.Key])
                {
                    expected[setting] = expected.GetValueOrDefault(setting) + hosts;
                }
            }

            Assert.Equal(
                expected.Keys.OrderBy(k => k, StringComparer.Ordinal),
                actual.Keys.OrderBy(k => k, StringComparer.Ordinal));
            foreach (var pair in expected)
            {
                int seen = actual.GetValueOrDefault(pair.Key);
                Assert.True(
                    seen == pair.Value,
                    $"{pair.Key}: hosted {seen} time(s) across the {mode} tabs, " +
                    $"the registry expects {pair.Value}.");
            }

            // Sanity: the walk really collected the inspector settings
            // (14 value-bound settings in recipe mode - dynamic range became the
            // command-bound DR100/200/400 segmented control in Stage 5 and is
            // covered by DynamicRangeChoiceContractTests - and 90+ in the full editor).
            Assert.True(actual.Count >= 14, $"Only {actual.Count} settings were found in {mode}.");

            if (mode == EditorWorkMode.FilmRecipe)
            {
                // The dedupe claim: no recipe setting is hosted twice.
                Assert.All(actual, pair => Assert.True(
                    pair.Value == 1,
                    $"{pair.Key} is still hosted {pair.Value} times in recipe mode."));
            }
            else
            {
                // The only documented multi-host in the full editor is
                // ColorEffects (Color and Effects tabs). Anything else
                // duplicated must be one of its settings.
                List<string> multiHosted = EditorSectionRegistry.All
                    .Where(d => d.Supports(mode) && EditorSectionRegistry.HostCount(d.Key, mode) > 1)
                    .Select(d => d.Key)
                    .ToList();
                Assert.Equal([EditorSectionRegistry.ColorEffects], multiHosted);
                foreach (var pair in actual.Where(p => p.Value > 1))
                {
                    Assert.True(
                        pair.Value == 2,
                        $"{pair.Key} is hosted {pair.Value} times in the full editor.");
                    Assert.Contains(pair.Key, panels[EditorSectionRegistry.ColorEffects]);
                }
            }
        }

        // ==================== 3. Source literals ====================

        [Fact]
        public void SourceFiles_ShouldContainNoRawMobileTabLiterals()
        {
            string? root = TestPaths.FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;

            string controllerPath = Path.Combine(
                root, "Fujify", "ViewModels", "EditorSectionsController.cs");
            Assert.True(File.Exists(controllerPath), $"{controllerPath} is missing.");
            string controller = File.ReadAllText(controllerPath);
            foreach (string tab in EditorMobileTabs.All)
            {
                Assert.False(
                    controller.Contains($"\"{tab}\"", StringComparison.Ordinal),
                    $"EditorSectionsController.cs still compares against the raw tab literal \"{tab}\"; " +
                    "use EditorMobileTabs instead.");
            }

            // The AXAML check is scoped to the mobile-tab command: other
            // commands legitimately reuse these words as sub-mode values
            // ("Heal" spot mode, "Color" vignette priority), and the bottom-rail
            // labels are display text, not keys.
            XDocument doc = LoadEditorAxaml();
            List<XElement> railButtons = doc.Descendants()
                .Where(e => (string?)e.Attribute("Command") == "{Binding SelectMobileTabCommand}")
                .ToList();
            Assert.Equal(11, railButtons.Count);
            foreach (XElement button in railButtons)
            {
                string parameter = (string?)button.Attribute("CommandParameter") ?? string.Empty;
                Assert.StartsWith(MobileTabStaticPrefix, parameter);
                Assert.EndsWith("}", parameter);
                Assert.Contains(parameter[MobileTabStaticPrefix.Length..^1], EditorMobileTabs.All);
            }
        }

        // ==================== 4. Tab normalization ====================

        [Theory]
        [InlineData(EditorMobileTabs.Effects)]
        [InlineData(EditorMobileTabs.Detail)]
        public void TabNormalization_ShouldMoveEffectsAndDetailToTheLightHost(string tab)
        {
            PhotoEditorViewModel vm = NewEditor();
            vm.IsMobileLayout = true;
            vm.WorkMode = EditorWorkMode.FullEditor;
            vm.SelectMobileTab(tab);
            Assert.Equal(tab, vm.ActiveMobileTab);
            Assert.True(vm.IsMobileDrawerOpen);

            vm.WorkMode = EditorWorkMode.FilmRecipe;

            // Effects and Detail disappear from the recipe rail; their only
            // recipe content (the tone panel) is hosted on Light.
            Assert.Equal(EditorMobileTabs.Light, vm.ActiveMobileTab);
            Assert.True(vm.IsRecipeToneBlockVisible);
            Assert.False(vm.IsMobileTabEffectsAvailable);
            Assert.False(vm.IsMobileTabDetailAvailable);
        }

        [Theory]
        [InlineData(EditorMobileTabs.Grading)]
        [InlineData(EditorMobileTabs.Optics)]
        public void GradingAndOptics_ShouldSwitchRecipeModeToTheFullEditor(string tab)
        {
            PhotoEditorViewModel vm = NewEditor();
            vm.IsMobileLayout = true;
            vm.WorkMode = EditorWorkMode.FilmRecipe;

            vm.SelectMobileTab(tab);

            // Observed and documented: the tab stays active because it exists
            // in both rails; selecting it switches the editor to Full Editor,
            // where the grading/optics panels are hosted.
            Assert.Equal(tab, vm.ActiveMobileTab);
            Assert.Equal(EditorWorkMode.FullEditor, vm.WorkMode);
            Assert.True(vm.IsFullEditorMode);
            if (tab == EditorMobileTabs.Grading)
            {
                Assert.True(vm.IsFullEditorGradingVisible);
                Assert.True(vm.IsFullEditorCalibrationVisible);
            }
            else
            {
                Assert.True(vm.IsFullEditorLensCorrectionVisible);
                Assert.True(vm.IsFullEditorTransformVisible);
            }
        }

        // ==================== 5. Desktop layout unchanged ====================

        [Theory]
        [InlineData(EditorWorkMode.FilmRecipe)]
        [InlineData(EditorWorkMode.FullEditor)]
        public void DesktopLayout_ShouldShowEverySectionOfTheMode(EditorWorkMode mode)
        {
            PhotoEditorViewModel vm = NewEditor();
            vm.IsMobileLayout = false;
            vm.WorkMode = mode;

            foreach (var descriptor in EditorSectionRegistry.All)
            {
                bool visible = IsPanelVisible(vm, descriptor.Key);
                Assert.True(
                    visible == descriptor.Supports(mode),
                    $"{descriptor.Key} visible={visible} on desktop {mode}, " +
                    $"expected {descriptor.Supports(mode)}.");
            }

            Assert.True(vm.IsFilmComboVisible);
        }

        [Fact]
        public void DesktopFilmRecipe_ShouldKeepTheFourRecipePanels()
        {
            PhotoEditorViewModel vm = NewEditor();
            vm.IsMobileLayout = false;
            vm.WorkMode = EditorWorkMode.FilmRecipe;

            foreach (string key in new[]
                     {
                         EditorSectionRegistry.FilmSimulation,
                         EditorSectionRegistry.SavedRecipes,
                         EditorSectionRegistry.RecipeWhiteBalance,
                         EditorSectionRegistry.RecipeToneEffects
                     })
            {
                Assert.True(IsPanelVisible(vm, key), $"{key} disappeared from the desktop recipe inspector.");
            }

            Assert.False(vm.IsEditorPresetsPanelVisible);
            Assert.False(vm.IsFullEditorDetailVisible);
        }

        // ==================== 6. Film picker ====================

        [Fact]
        public void MobileFilmTab_ShouldShowOnePickerThatKeepsEveryOption()
        {
            PhotoEditorViewModel vm = NewEditor();
            vm.IsMobileLayout = true;
            vm.WorkMode = EditorWorkMode.FilmRecipe;
            vm.SelectMobileTab(EditorMobileTabs.Film);

            Assert.False(vm.IsFilmComboVisible);
            Assert.True(vm.IsFilmBrowserExpanded);

            List<EditorFilmOption> official = vm.FilmOptions
                .Where(o => !o.IsCustomLut && o.RequiresOfficialLut)
                .ToList();
            Assert.NotEmpty(official);
            Assert.Equal(official, vm.VisibleOfficialFilmOptions.ToList());

            List<EditorFilmOption> custom = vm.FilmOptions.Where(o => o.IsCustomLut).ToList();
            Assert.Equal(
                custom.Select(o => o.CustomLutId),
                vm.CustomLutOptions.Select(o => o.CustomLutId));

            List<EditorFilmOption> offered = vm.VisibleFilmOptions.Where(o => o.IsSelectable).ToList();
            foreach (EditorFilmOption option in official)
            {
                Assert.Contains(offered, o => o.Id == option.Id && o.CustomLutId == option.CustomLutId);
            }
            foreach (EditorFilmOption option in custom)
            {
                Assert.Contains(offered, o => o.CustomLutId == option.CustomLutId);
            }

            // Full editor keeps the non-LUT reference options too.
            vm.WorkMode = EditorWorkMode.FullEditor;
            List<EditorFilmOption> fullOffered = vm.VisibleFilmOptions.Where(o => o.IsSelectable).ToList();
            foreach (EditorFilmOption option in vm.FilmOptions.Where(o => !o.IsCustomLut))
            {
                Assert.Contains(fullOffered, o => o.Id == option.Id);
            }

            // Desktop keeps the compact combo, independently of the browser.
            vm.IsMobileLayout = false;
            vm.WorkMode = EditorWorkMode.FilmRecipe;
            Assert.True(vm.IsFilmComboVisible);
            vm.IsFilmBrowserExpanded = false;
            Assert.True(vm.IsFilmComboVisible);
            vm.IsFilmBrowserExpanded = true;
            Assert.True(vm.IsFilmComboVisible);

            XDocument doc = LoadEditorAxaml();
            List<XElement> combos = doc.Descendants(Ns + "ComboBox")
                .Where(e => SimpleBindingPath((string?)e.Attribute("SelectedItem")) == "SelectedFilmOption")
                .ToList();
            Assert.Single(combos);
            Assert.Equal("{Binding IsFilmComboVisible}", (string?)combos[0].Attribute("IsVisible"));
            Assert.Single(
                doc.Descendants(Ns + "ToggleButton"),
                e => SimpleBindingPath((string?)e.Attribute("IsChecked")) == "IsFilmBrowserExpanded");
            Assert.Single(
                doc.Descendants(),
                e => e.Name.LocalName == "Border" &&
                     (string?)e.Attribute("IsVisible") == "{Binding IsFilmBrowserExpanded}");
            Assert.Single(
                doc.Descendants(Ns + "ItemsControl"),
                e => SimpleBindingPath((string?)e.Attribute("ItemsSource")) == "VisibleOfficialFilmOptions");
            Assert.Single(
                doc.Descendants(Ns + "ItemsControl"),
                e => SimpleBindingPath((string?)e.Attribute("ItemsSource")) == "CustomLutOptions");
        }

        // ==================== 7. Control groups ====================

        [Fact]
        public void ControlCatalog_ShouldDescribeEveryEditControlGroupOnce()
        {
            EditControlGroup[] groups = Enum.GetValues<EditControlGroup>();
            List<EditControlGroup> catalog = EditControlCatalog.All.Select(d => d.Group).ToList();
            Assert.Equal(groups.Length, catalog.Distinct().Count());
            Assert.True(groups.ToHashSet().SetEquals(catalog));
            foreach (EditControlGroup group in groups)
            {
                EditControlDefinition definition = EditControlCatalog.Get(group);
                Assert.NotEmpty(definition.Fields);
                Assert.False(string.IsNullOrWhiteSpace(definition.DisplayName));
            }
        }

        [Fact]
        public void EveryEditControlGroup_ShouldKeepAHostPanel()
        {
            EditControlGroup[] groups = Enum.GetValues<EditControlGroup>();
            Assert.True(groups.ToHashSet().SetEquals(
                ControlGroupHosts.Keys.Concat(ControlGroupsOutsideTheRegistry.Keys).ToHashSet()),
                "Every EditControlGroup must be either hosted by a registry section or documented as outside it.");
            Assert.All(ControlGroupsOutsideTheRegistry,
                pair => Assert.False(string.IsNullOrWhiteSpace(pair.Value)));

            IReadOnlyDictionary<string, HashSet<string>> panels = PanelSettings.Value;
            foreach (EditControlGroup group in groups)
            {
                List<string> fields = EditControlCatalog.Get(group).Fields.ToList();
                List<string> derived = panels
                    .Where(panel => fields.Any(field => panel.Value.Contains(field)))
                    .Select(panel => panel.Key)
                    .ToList();

                if (ControlGroupHosts.TryGetValue(group, out string[]? hosts))
                {
                    Assert.NotEmpty(hosts);
                    foreach (string derivedHost in derived)
                    {
                        Assert.Contains(derivedHost, hosts);
                    }

                    foreach (string host in hosts)
                    {
                        var descriptor = EditorSectionRegistry.Find(host);
                        Assert.NotNull(descriptor);
                        if (descriptor!.Supports(EditorWorkMode.FilmRecipe))
                        {
                            Assert.True(
                                EditorSectionRegistry.HostCount(host, EditorWorkMode.FilmRecipe) >= 1,
                                $"{group} host {host} is hidden in film recipe mode.");
                        }
                        if (descriptor.Supports(EditorWorkMode.FullEditor))
                        {
                            // CropQuick is the one desktop-only panel: on mobile
                            // the crop tool tab shows the crop card instead.
                            Assert.True(
                                EditorSectionRegistry.HostCount(host, EditorWorkMode.FullEditor) >= 1 ||
                                host == EditorSectionRegistry.CropQuick,
                                $"{group} host {host} is hidden in full editor mode.");
                        }
                    }
                }
                else
                {
                    Assert.Empty(derived);
                }
            }

            // The recipe tone panel is now the only recipe host of the groups
            // that used to be duplicated on Effects and Detail.
            foreach (EditControlGroup group in new[]
                     {
                         EditControlGroup.Light, EditControlGroup.Detail, EditControlGroup.Sharpen,
                         EditControlGroup.NoiseReduction, EditControlGroup.Grain,
                         EditControlGroup.ColorChrome
                     })
            {
                Assert.Contains(EditorSectionRegistry.RecipeToneEffects, ControlGroupHosts[group]);
            }

            // The documented "outside" groups still have a control somewhere.
            XDocument editor = LoadEditorAxaml();
            Assert.Contains(editor.Descendants(),
                e => (string?)e.Attribute("IsVisible") == "{Binding IsMaskMode}");
            Assert.Contains(editor.Descendants(),
                e => (string?)e.Attribute("IsVisible") == "{Binding IsSpotMode}");
            Assert.Contains(editor.Descendants(),
                e => (string?)e.Attribute("Classes.active") == "{Binding IsRedEyeMode}");

            string cameraPath = Path.Combine(AppContext.BaseDirectory, "TestContent", "PhotoCameraView.axaml");
            Assert.True(File.Exists(cameraPath), "TestContent/PhotoCameraView.axaml is missing from the test output.");
            XDocument camera = XDocument.Load(cameraPath);
            List<string> cameraBindings = camera.Descendants()
                .SelectMany(e => e.Attributes())
                .Select(a => SimpleBindingPath(a.Value))
                .Where(p => p != null)
                .Select(p => p!)
                .ToList();
            Assert.Contains("WbShiftRed", cameraBindings);
            Assert.Contains("WbShiftBlue", cameraBindings);
        }

        // ==================== Helpers ====================

        private static void AssertNoDuplicateSetting(string label, IReadOnlyList<string> visiblePanels)
        {
            IReadOnlyDictionary<string, HashSet<string>> panels = PanelSettings.Value;
            var owners = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (string panel in visiblePanels)
            {
                foreach (string setting in panels[panel])
                {
                    if (!owners.TryGetValue(setting, out List<string>? list))
                    {
                        owners[setting] = list = new List<string>();
                    }
                    list.Add(panel);
                }
            }

            foreach (var pair in owners)
            {
                Assert.True(
                    pair.Value.Count == 1,
                    $"{label}: {pair.Key} is bound by {string.Join(" + ", pair.Value)}.");
            }
        }

        private static IReadOnlyDictionary<string, HashSet<string>> ReadPanelSettings()
        {
            XDocument doc = LoadEditorAxaml();
            var result = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            CollectPanelSettings(doc.Root!, null, result);
            return result;
        }

        private static void CollectPanelSettings(
            XElement element, string? panel, Dictionary<string, HashSet<string>> result)
        {
            foreach (XElement child in element.Elements())
            {
                if (TemplateElementNames.Contains(child.Name.LocalName)) continue;

                string? childPanel = panel;
                string? visibility = SimpleBindingPath((string?)child.Attribute("IsVisible"));
                if (visibility != null &&
                    PanelVisibilityToSection.TryGetValue(visibility, out string? section))
                {
                    childPanel = section;
                    if (!result.ContainsKey(section))
                    {
                        result[section] = new HashSet<string>(StringComparer.Ordinal);
                    }
                }

                if (childPanel != null && result.TryGetValue(childPanel, out HashSet<string>? settings))
                {
                    foreach (XAttribute attribute in child.Attributes())
                    {
                        if (!ValueBindingAttributes.Contains(attribute.Name.LocalName)) continue;
                        string? path = SimpleBindingPath(attribute.Value);
                        if (path == null || path.StartsWith("Controls.", StringComparison.Ordinal)) continue;
                        settings.Add(path);
                    }
                }

                CollectPanelSettings(child, childPanel, result);
            }
        }

        private static Dictionary<string, XElement> FindSectionPanelRoots(XDocument doc)
        {
            var roots = new Dictionary<string, XElement>(StringComparer.Ordinal);
            foreach (XElement element in doc.Descendants())
            {
                string? path = SimpleBindingPath((string?)element.Attribute("IsVisible"));
                if (path == null || !PanelVisibilityToSection.TryGetValue(path, out string? key)) continue;
                Assert.True(roots.TryAdd(key, element), $"Section panel {key} is declared more than once.");
            }
            return roots;
        }

        /// <summary>
        /// The leading property path of a one-way binding, or null for
        /// multi-bindings, parent selectors and other binding forms.
        /// </summary>
        private static string? SimpleBindingPath(string? value)
        {
            if (string.IsNullOrEmpty(value)) return null;
            string text = value.Trim();
            if (!text.StartsWith(BindingPrefix, StringComparison.Ordinal) ||
                !text.EndsWith("}", StringComparison.Ordinal))
            {
                return null;
            }

            string expression = text[BindingPrefix.Length..^1];
            string head = expression.Split(',')[0].Trim();
            if (head.StartsWith("!", StringComparison.Ordinal)) head = head[1..];
            if (head.Length == 0 || (!char.IsLetter(head[0]) && head[0] != '_')) return null;
            foreach (char c in head)
            {
                if (!char.IsLetterOrDigit(c) && c != '_' && c != '.') return null;
            }
            return head;
        }

        private static XDocument LoadEditorAxaml()
        {
            string path = Path.Combine(AppContext.BaseDirectory, "TestContent", "PhotoEditorView.axaml");
            Assert.True(File.Exists(path), "TestContent/PhotoEditorView.axaml is missing from the test output.");
            return XDocument.Load(path);
        }

        private static PhotoEditorViewModel NewEditor() =>
            new(
                new NoopDialogService(),
                new ThumbnailService(),
                new NoopMetadataService(),
                settingsService: new InMemorySettingsService(),
                catalogService: new PhotoCatalogService(
                    Path.Combine(Path.GetTempPath(), $"fujify_film_recipe_reachability_{Guid.NewGuid():N}.json"),
                    persistToDisk: false));

        /// <summary>Reads the public inspector visibility state for one panel key.</summary>
        private static bool IsPanelVisible(PhotoEditorViewModel vm, string key) => key switch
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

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
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using Fujify.Localization;
using Fujify.Services;
using Fujify.ViewModels;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Stage 3 settings navigation: the desktop sidebar and the mobile
    /// list/detail panel render one shared descriptor list, and Back only
    /// closes settings once the list itself is shown. Written independently
    /// of the implementation's own tests.
    /// </summary>
    [Trait("Category", "Fast")]
    public sealed class PreferencesSectionNavigationTests
    {
        private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

        private static string TestContentPath(string fileName) =>
            Path.Combine(AppContext.BaseDirectory, "TestContent", fileName);

        private static XDocument LoadTestContent(string fileName)
        {
            string path = TestContentPath(fileName);
            Assert.True(File.Exists(path), $"TestContent/{fileName} not found at {path}");
            return XDocument.Load(path);
        }

        private static string SettingsFileOf(TempSettingsService settings) =>
            Path.Combine(settings.TempDirectory, "settings.json");

        private static bool IsTabSelected(PreferencesViewModel preferences, PreferencesTab tab)
        {
            PropertyInfo? property = typeof(PreferencesViewModel).GetProperty($"Is{tab}TabSelected");
            Assert.NotNull(property);
            return (bool)property!.GetValue(preferences)!;
        }

        [Fact]
        public void SettingsSections_ShouldMirrorThePreferencesTabRegistryExactlyOnce()
        {
            using var settings = new TempSettingsService();
            var preferences = new PreferencesViewModel(settings);
            PreferencesTab[] registry = Enum.GetValues<PreferencesTab>();

            // Count and order come from the enum, not a second hand-written list.
            Assert.Equal(registry.Length, preferences.SettingsSections.Count);
            Assert.Equal(registry, preferences.SettingsSections.Select(section => section.Tab).ToArray());
            Assert.Equal(registry.Length, preferences.SettingsSections.Select(section => section.Tab).Distinct().Count());

            // Stable ids are the enum names and stay unique.
            Assert.All(preferences.SettingsSections, section => Assert.Equal(section.Tab.ToString(), section.Id));
            Assert.Equal(registry.Length, preferences.SettingsSections.Select(section => section.Id).Distinct().Count());

            // Every tab owns exactly one descriptor, and no descriptor is outside the registry.
            Assert.All(registry, tab => Assert.Single(preferences.SettingsSections, section => section.Tab == tab));
        }

        [Fact]
        public void SectionList_ShouldDriveTheDesktopSelectionState()
        {
            using var settings = new TempSettingsService();
            var preferences = new PreferencesViewModel(settings);

            Assert.True(
                preferences.SettingsSections.Single(section => section.Tab == PreferencesTab.General).IsSelected,
                "General is the initial tab.");

            foreach (PreferencesTab tab in Enum.GetValues<PreferencesTab>())
            {
                PreferencesSection section = preferences.SettingsSections.Single(candidate => candidate.Tab == tab);
                section.SelectCommand.Execute(null);

                Assert.Equal(tab, preferences.SelectedTab);
                Assert.True(section.IsSelected);
                Assert.Single(preferences.SettingsSections, candidate => candidate.IsSelected);
                Assert.Equal(section.Title, preferences.CurrentSectionTitle);

                // The desktop sidebar selects only; it must not open the mobile detail.
                Assert.False(preferences.IsSectionDetailOpen);
            }
        }

        [Fact]
        public void SectionNavigator_ShouldSwapListAndDetailAndOnlyCloseFromTheList()
        {
            using var settings = new TempSettingsService();
            var preferences = new PreferencesViewModel(settings);
            string settingsFile = SettingsFileOf(settings);

            int closeCalls = 0;
            bool? closeResult = null;
            preferences.CloseAction = result =>
            {
                closeCalls++;
                closeResult = result;
            };
            preferences.Suffix = "-navigator-staged";

            Assert.True(preferences.IsSectionListVisible);
            Assert.False(preferences.IsSectionDetailVisible);

            PreferencesSection camera = preferences.SettingsSections.Single(section => section.Tab == PreferencesTab.Camera);
            camera.OpenCommand.Execute(null);

            Assert.True(preferences.IsSectionDetailOpen);
            Assert.True(preferences.IsSectionDetailVisible);
            Assert.False(preferences.IsSectionListVisible);
            Assert.Equal(PreferencesTab.Camera, preferences.SelectedTab);
            Assert.Equal(camera.Title, preferences.HeaderTitle);

            // First Back pops the detail only: nothing is closed or persisted.
            preferences.NavigateBackCommand.Execute(null);
            Assert.True(preferences.IsSectionListVisible);
            Assert.False(preferences.IsSectionDetailVisible);
            Assert.Equal(0, closeCalls);
            Assert.Equal("-fujified", new SettingsService(settingsFile).Settings.Suffix);

            // Second Back keeps Close semantics: persist the staged edit, then report not-saved.
            preferences.NavigateBackCommand.Execute(null);
            Assert.Equal(1, closeCalls);
            Assert.Equal(false, closeResult);
            Assert.Equal("-navigator-staged", new SettingsService(settingsFile).Settings.Suffix);
        }

        [Fact]
        public void SectionNavigator_ShouldReopenOnTheListAfterClosingFromADetail()
        {
            var main = new MainViewModel(settingsService: new InMemorySettingsService());
            main.ShowPreferencesModal();
            main.Preferences!.OpenSection(PreferencesTab.Updates);

            Assert.True(main.Preferences.IsSectionDetailOpen);

            Assert.True(main.HandleBackAction());
            Assert.True(main.IsPreferencesModal, "The first Back only returns to the section list.");
            Assert.True(main.Preferences.IsSectionListVisible);

            Assert.True(main.HandleBackAction());
            Assert.False(main.IsPreferencesModal);

            // A normal reopen always starts on the list, even after closing from a detail.
            main.ShowPreferencesModal();
            Assert.True(main.Preferences.IsSectionListVisible);
            Assert.False(main.Preferences.IsSectionDetailOpen);
        }

        [Fact]
        public void ResetSectionNavigation_ShouldReturnToTheListWithoutClosingOrPersisting()
        {
            using var settings = new TempSettingsService();
            var preferences = new PreferencesViewModel(settings);
            int closeCalls = 0;
            preferences.CloseAction = _ => closeCalls++;
            preferences.Suffix = "-reset-staged";
            preferences.OpenSection(PreferencesTab.Editor);

            Assert.True(preferences.IsSectionDetailOpen);

            preferences.ResetSectionNavigation();

            Assert.False(preferences.IsSectionDetailOpen);
            Assert.True(preferences.IsSectionListVisible);
            Assert.False(preferences.IsSectionDetailVisible);
            Assert.Equal(0, closeCalls);
            Assert.Equal("-fujified", new SettingsService(SettingsFileOf(settings)).Settings.Suffix);
        }

        [Theory]
        [InlineData("editor", PreferencesTab.Editor)]
        [InlineData("fIlEhAnDlInG", PreferencesTab.FileHandling)]
        [InlineData("LICENSE", PreferencesTab.License)]
        public void ShowPreferencesModal_WithASectionId_ShouldLandOnThatSectionsDetail(string sectionId, PreferencesTab expected)
        {
            var main = new MainViewModel(settingsService: new InMemorySettingsService());

            main.ShowPreferencesModal(sectionId);

            Assert.True(main.IsPreferencesModal);
            PreferencesViewModel preferences = main.Preferences!;
            Assert.True(preferences.IsSectionDetailOpen);
            Assert.False(preferences.IsSectionListVisible);
            Assert.Equal(expected, preferences.SelectedTab);
            Assert.Equal(
                preferences.SettingsSections.Single(section => section.Tab == expected).Title,
                preferences.HeaderTitle);
        }

        [Theory]
        [InlineData("not-a-section")]
        [InlineData("99")]
        public void ShowPreferencesModal_WithAnUnknownSectionId_ShouldFallBackToTheSectionList(string sectionId)
        {
            var main = new MainViewModel(settingsService: new InMemorySettingsService());

            main.ShowPreferencesModal(sectionId);

            Assert.True(main.IsPreferencesModal);
            Assert.True(main.Preferences!.IsSectionListVisible);
            Assert.False(main.Preferences.IsSectionDetailOpen);
            Assert.Equal(LocalizationManager.Tr("Settings"), main.Preferences.HeaderTitle);
        }

        [Fact]
        public void TryParseSectionId_ShouldAcceptNamesCaseInsensitivelyAndRejectUnknownIds()
        {
            Assert.True(PreferencesViewModel.TryParseSectionId(" Updates ", out PreferencesTab trimmed));
            Assert.Equal(PreferencesTab.Updates, trimmed);

            Assert.True(PreferencesViewModel.TryParseSectionId("cAmErA", out PreferencesTab mixedCase));
            Assert.Equal(PreferencesTab.Camera, mixedCase);

            Assert.False(PreferencesViewModel.TryParseSectionId(null, out _));
            Assert.False(PreferencesViewModel.TryParseSectionId("", out _));
            Assert.False(PreferencesViewModel.TryParseSectionId("   ", out _));
            Assert.False(PreferencesViewModel.TryParseSectionId("not-a-section", out _));

            // Enum.TryParse accepts numbers, so IsDefined must reject undefined ones.
            Assert.False(PreferencesViewModel.TryParseSectionId("99", out _));
            Assert.False(PreferencesViewModel.TryParseSectionId("-1", out _));
        }

        [Fact]
        public void EveryPreferencesTab_ShouldBeReachableFromTheSectionListAndShowOnlyItsOwnDetail()
        {
            using var settings = new TempSettingsService();
            var preferences = new PreferencesViewModel(settings);

            foreach (PreferencesTab tab in Enum.GetValues<PreferencesTab>())
            {
                preferences.ResetSectionNavigation();
                PreferencesSection section = preferences.SettingsSections.Single(candidate => candidate.Tab == tab);

                // The mobile row opens through the shared OpenSectionCommand.
                preferences.OpenSectionCommand.Execute(section);

                Assert.True(preferences.IsSectionDetailOpen);
                Assert.Equal(tab, preferences.SelectedTab);
                Assert.Equal(section.Title, preferences.CurrentSectionTitle);
                Assert.Equal(section.Title, preferences.HeaderTitle);

                // Exactly the selected section's desktop content flag is on.
                foreach (PreferencesTab candidate in Enum.GetValues<PreferencesTab>())
                {
                    Assert.Equal(candidate == tab, IsTabSelected(preferences, candidate));
                }
            }
        }

        [Fact]
        public void EverySectionDescriptor_ShouldHaveADesktopContentPanel()
        {
            XDocument document = LoadTestContent("PreferencesWindow.axaml");

            foreach (PreferencesTab tab in Enum.GetValues<PreferencesTab>())
            {
                string visibility = $"{{Binding Is{tab}TabSelected}}";
                Assert.Contains(document.Descendants(), element => (string?)element.Attribute("IsVisible") == visibility);
            }
        }

        [Fact]
        public void DesktopSidebar_ShouldTemplateTheSharedDescriptorsInsteadOfPerTabButtons()
        {
            string path = TestContentPath("PreferencesWindow.axaml");
            XDocument document = LoadTestContent("PreferencesWindow.axaml");

            // The eight hand-written sidebar buttons and their commands are gone.
            string markup = File.ReadAllText(path);
            Assert.All(Enum.GetValues<PreferencesTab>(), tab =>
                Assert.DoesNotContain($"Select{tab}TabCommand", markup, StringComparison.Ordinal));

            // One ItemsControl renders the shared list.
            var sharedLists = document.Descendants()
                .Where(element => (string?)element.Attribute("ItemsSource") == "{Binding SettingsSections}")
                .ToList();
            Assert.Single(sharedLists);
            Assert.Equal("ItemsControl", sharedLists[0].Name.LocalName);

            // Its single row template is descriptor-driven: command, active state, icon and title.
            XElement row = document.Descendants().Single(element =>
                element.Name.LocalName == "Button" && (string?)element.Attribute("Classes") == "settings-tab");
            Assert.Equal("{Binding SelectCommand}", (string?)row.Attribute("Command"));
            Assert.Equal("{Binding IsSelected}", (string?)row.Attribute("Classes.active"));
            Assert.Contains(row.Descendants(), element =>
                element.Name.LocalName == "PathIcon" && (string?)element.Attribute("Data") == "{Binding IconData}");
            Assert.Contains(row.Descendants(), element =>
                element.Name.LocalName == "TextBlock" && (string?)element.Attribute("Text") == "{Binding Title}");

            XElement? template = row.Ancestors().FirstOrDefault(element => element.Name.LocalName == "DataTemplate");
            Assert.NotNull(template);
            Assert.Equal("vm:PreferencesSection", (string?)template!.Attribute(Xaml + "DataType"));
        }
    }
}

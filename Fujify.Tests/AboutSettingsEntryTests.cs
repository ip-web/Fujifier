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
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Xml.Linq;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.Input;
using Fujify.Common;
using Fujify.Localization;
using Fujify.ViewModels;
using Fujify.Views;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Stage 6: the About entry moved out of the mobile top bar, the mobile Options
    /// header and the desktop left rail into Settings (mobile Updates card and the
    /// desktop Updates tab). These tests pin the new entry points, the removed ones,
    /// and the mobile Back behaviour that keeps the Settings instance alive.
    /// </summary>
    [Trait("Category", "Fast")]
    public sealed class AboutSettingsEntryTests : IClassFixture<GcAfterClassFixture>
    {
        private const string AboutCommandBinding = "{Binding OpenAboutCommand}";
        private const string VersionTextBinding = "{x:Static common:AppInfo.VersionText}";
        private const string PreferencesDataType = "vm:PreferencesViewModel";
        private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        private static readonly XNamespace Avalonia = "https://github.com/avaloniaui";

        private static XName Element(string localName) => Avalonia + localName;

        private static XDocument LoadMainViewAxaml() => LoadAxaml("MainView.axaml");

        private static XDocument LoadPreferencesAxaml() => LoadAxaml("PreferencesWindow.axaml");

        private static XDocument LoadAxaml(string fileName)
        {
            string path = Path.Combine(AppContext.BaseDirectory, "TestContent", fileName);
            Assert.True(File.Exists(path), $"Markup not found at {path}");
            return XDocument.Load(path);
        }

        private static XElement FindNamed(XDocument document, string name) =>
            document.Descendants().Single(e => (string?)e.Attribute(Xaml + "Name") == name);

        private static List<XElement> FindByCommand(XContainer root, string commandBinding) =>
            root.Descendants()
                .Where(e => (string?)e.Attribute("Command") == commandBinding)
                .ToList();

        /// <summary>The desktop left rail: first column of the 60,Auto,* studio shell.</summary>
        private static XElement FindDesktopRail(XDocument document)
        {
            XElement shell = document.Descendants()
                .Single(e => (string?)e.Attribute("ColumnDefinitions") == "60,Auto,*");
            return shell.Elements(Element("Border")).Single(e => (string?)e.Attribute("Grid.Column") == "0");
        }

        private static XElement FindAncestor(XElement element, Func<XElement, bool> predicate) =>
            element.Ancestors().First(predicate);

        private static bool HasClass(XElement element, string className) =>
            ((string?)element.Attribute("Classes"))?
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Contains(className, StringComparer.Ordinal) == true;

        private static bool HasAncestorWithDataType(XElement element, string dataType) =>
            element.Ancestors().Any(a => (string?)a.Attribute(Xaml + "DataType") == dataType);

        private static Task ExecuteAboutCommandAsync(PreferencesViewModel preferences) =>
            ((IAsyncRelayCommand)preferences.OpenAboutCommand).ExecuteAsync(null);

        [Fact]
        public async Task PreferencesViewModel_OpenAboutCommand_PassesTheOwnerWindowToTheDialogService()
        {
            var dialogs = new NoopDialogService();
            var preferences = new PreferencesViewModel(new InMemorySettingsService(), dialogService: dialogs);

            // The owner is only forwarded, so an uninitialized Window is enough as an
            // identity: constructing a real one would start Avalonia, which these tests avoid.
            var owner = (Window)RuntimeHelpers.GetUninitializedObject(typeof(Window));
            preferences.OwnerWindow = owner;

            Assert.True(preferences.OpenAboutCommand.CanExecute(null));
            await ExecuteAboutCommandAsync(preferences);

            Assert.Equal(1, dialogs.AboutShownCount);
            Assert.Same(owner, dialogs.LastAboutOwner);
        }

        [Fact]
        public async Task PreferencesViewModel_OpenAboutCommand_OnMobile_OpensTheAboutModal()
        {
            MainViewModel? main = null;
            var dialogs = new NoopDialogService
            {
                // Mirrors DialogService's single-view branch: a null owner shows the About modal.
                OnShowAbout = () => main!.ShowAboutModal()
            };
            main = new MainViewModel(settingsService: new InMemorySettingsService(), dialogService: dialogs);
            main.IsPhoneLayout = true;
            main.ShowPreferencesModal();

            PreferencesViewModel preferences = main.Preferences!;
            Assert.Null(preferences.OwnerWindow);

            await ExecuteAboutCommandAsync(preferences);

            Assert.True(main.IsAboutModal);
            Assert.Equal("About", main.ModalType);
        }

        [Fact]
        public void MainViewHeaders_NoLongerBindOpenAboutCommand()
        {
            XDocument document = LoadMainViewAxaml();
            XElement preferencesRoot = FindNamed(document, "PreferencesRootGrid");

            List<XElement> aboutBindings = FindByCommand(document, AboutCommandBinding);

            Assert.Single(aboutBindings);
            Assert.Contains(preferencesRoot, aboutBindings[0].Ancestors());

            Assert.Empty(FindByCommand(FindNamed(document, "PhoneTopBar"), AboutCommandBinding));
            Assert.Empty(FindByCommand(FindNamed(document, "MobileSidebarSheet"), AboutCommandBinding));
            Assert.Empty(FindByCommand(FindDesktopRail(document), AboutCommandBinding));
        }

        [Fact]
        public void DesktopLeftRail_NoLongerHasAnAboutRow()
        {
            XElement rail = FindDesktopRail(LoadMainViewAxaml());

            Assert.Empty(FindByCommand(rail, AboutCommandBinding));
            Assert.DoesNotContain(rail.Descendants(), e => (string?)e.Attribute("Text") == "{loc:Loc About}");
            Assert.DoesNotContain(rail.Descendants(), e => (string?)e.Attribute("ToolTip.Tip") == "{loc:Loc About}");

            XElement grid = rail.Elements(Element("Grid")).Single();
            int rowCount = ((string?)grid.Attribute("RowDefinitions"))!
                .Split(',', StringSplitOptions.RemoveEmptyEntries).Length;
            Assert.Equal(5, rowCount);

            XElement settingsButton = grid.Descendants(Element("Button"))
                .Single(b => (string?)b.Attribute("Command") == "{Binding OpenPreferencesCommand}");
            Assert.Equal((rowCount - 1).ToString(), (string?)settingsButton.Attribute("Grid.Row"));
        }

        [Fact]
        public void MobileSettingsUpdatesCard_HostsTheAboutEntry()
        {
            XDocument document = LoadMainViewAxaml();
            XElement preferencesRoot = FindNamed(document, "PreferencesRootGrid");
            XElement aboutButton = FindByCommand(preferencesRoot, AboutCommandBinding).Single();

            XElement updatesCard = FindAncestor(aboutButton, e => HasClass(e, "settings-card"));

            Assert.Contains(
                updatesCard.Descendants(Element("Button")),
                b => (string?)b.Attribute("Command") == "{Binding CheckForUpdatesCommand}");
            Assert.Contains(
                updatesCard.Descendants(Element("TextBlock")),
                t => (string?)t.Attribute("Text") == "{loc:Loc Updates}");
        }

        [Fact]
        public void DesktopSettingsUpdatesTab_HostsTheAboutEntry()
        {
            XElement aboutButton = FindByCommand(LoadPreferencesAxaml(), AboutCommandBinding).Single();

            XElement updatesTab = FindAncestor(
                aboutButton,
                e => (string?)e.Attribute("IsVisible") == "{Binding IsUpdatesTabSelected}");

            Assert.Contains(
                updatesTab.Descendants(Element("Button")),
                b => (string?)b.Attribute("Command") == "{Binding CheckForUpdatesCommand}");
        }

        [Fact]
        public void AboutCommand_HasNoOrphanedMainViewModelMembers()
        {
            Assert.Null(typeof(MainViewModel).GetProperty("OpenAboutCommand"));
            Assert.DoesNotContain(
                typeof(MainViewModel).GetMethods(
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static),
                m => m.Name == "ExecuteOpenAboutAsync");
            Assert.NotNull(typeof(PreferencesViewModel).GetProperty("OpenAboutCommand"));
        }

        [Fact]
        public void AboutCommandBindings_ResolveUnderThePreferencesViewModel()
        {
            XDocument mainView = LoadMainViewAxaml();
            List<XElement> mainBindings = FindByCommand(mainView, AboutCommandBinding);
            Assert.NotEmpty(mainBindings);
            Assert.All(mainBindings, element =>
                Assert.True(
                    HasAncestorWithDataType(element, PreferencesDataType),
                    "Every MainView About binding must be inside the Preferences surface."));

            XDocument preferencesWindow = LoadPreferencesAxaml();
            Assert.Equal(PreferencesDataType, (string?)preferencesWindow.Root!.Attribute(Xaml + "DataType"));
            List<XElement> desktopBindings = FindByCommand(preferencesWindow, AboutCommandBinding);
            Assert.NotEmpty(desktopBindings);
            Assert.All(desktopBindings, element =>
                Assert.True(
                    HasAncestorWithDataType(element, PreferencesDataType),
                    "Every PreferencesWindow About binding must resolve against PreferencesViewModel."));
        }

        [Fact]
        public void AboutContentHosts_StillExist()
        {
            XDocument document = LoadMainViewAxaml();

            Assert.NotNull(FindNamed(document, "AboutSlidePanel"));
            Assert.True(typeof(Window).IsAssignableFrom(typeof(AboutWindow)));
        }

        [Fact]
        public void MainViewModel_BackFromAbout_ReturnsToTheSameSettingsInstanceWithStagedEdits()
        {
            var vm = new MainViewModel(
                settingsService: new InMemorySettingsService(),
                dialogService: new NoopDialogService());
            vm.ShowPreferencesModal();
            PreferencesViewModel preferences = vm.Preferences!;
            preferences.Suffix = "_staged";

            vm.ShowAboutModal();
            Assert.True(vm.IsAboutModal);
            Assert.False(vm.IsPreferencesModal);

            vm.CloseModal();

            Assert.True(vm.IsPreferencesModal);
            Assert.Same(preferences, vm.Preferences);
            Assert.Equal("_staged", vm.Preferences!.Suffix);

            Assert.True(vm.HandleBackAction());
            Assert.False(vm.IsModalOpen);
            Assert.False(vm.IsPreferencesModal);
        }

        [Fact]
        public void MainViewModel_ExplicitSettingsCloseWhileAboutIsOpen_DoesNotResurrectSettings()
        {
            var vm = new MainViewModel(
                settingsService: new InMemorySettingsService(),
                dialogService: new NoopDialogService());
            vm.ShowPreferencesModal();
            vm.ShowAboutModal();
            Assert.True(vm.IsAboutModal);

            // The Settings close path runs while About covers it; it must clear the restore marker.
            vm.Preferences!.CloseCommand.Execute(null);

            Assert.False(vm.IsModalOpen);
            Assert.False(vm.IsAboutModal);
            Assert.False(vm.IsPreferencesModal);

            Assert.False(vm.HandleBackAction());
            Assert.False(vm.IsPreferencesModal);
        }

        [Fact]
        public void AboutVersionText_ComesFromAppInfoInBothSettingsEntries()
        {
            XDocument mainView = LoadMainViewAxaml();
            XElement mainButton = FindByCommand(FindNamed(mainView, "PreferencesRootGrid"), AboutCommandBinding).Single();
            XElement mainEntry = (XElement)mainButton.Parent!;
            Assert.Contains(mainEntry.Descendants(Element("TextBlock")), t => (string?)t.Attribute("Text") == VersionTextBinding);
            Assert.DoesNotContain(mainEntry.Descendants(Element("TextBlock")),
                t => (string?)t.Attribute("Text") == "{Binding CurrentAppVersionText}");

            XElement desktopButton = FindByCommand(LoadPreferencesAxaml(), AboutCommandBinding).Single();
            XElement desktopEntry = (XElement)desktopButton.Parent!;
            Assert.Contains(desktopEntry.Descendants(Element("TextBlock")), t => (string?)t.Attribute("Text") == VersionTextBinding);
            Assert.DoesNotContain(desktopEntry.Descendants(Element("TextBlock")),
                t => (string?)t.Attribute("Text") == "{Binding CurrentAppVersionText}");

            // The About panel the old header entry opened shows the same source.
            Assert.Contains(
                FindNamed(mainView, "AboutSlidePanel").Descendants(Element("TextBlock")),
                t => (string?)t.Attribute("Text") == VersionTextBinding);

            Assert.StartsWith("Version ", AppInfo.VersionText);
            Assert.Contains(AppInfo.VersionString, AppInfo.VersionText);
        }

        [Fact]
        public void PhoneTopBar_KeepsItsOtherControlsAfterAboutMoved()
        {
            XElement topBar = FindNamed(LoadMainViewAxaml(), "PhoneTopBar");

            Assert.NotEmpty(FindByCommand(topBar, "{Binding OpenPreferencesCommand}"));
            Assert.NotEmpty(FindByCommand(topBar, "{Binding Library.RefreshLibraryCommand}"));
            Assert.NotEmpty(FindByCommand(topBar, "{Binding ClearCommand}"));
            Assert.NotEmpty(FindByCommand(topBar, "{Binding ExitMultiSelectModeCommand}"));
            Assert.Empty(FindByCommand(topBar, AboutCommandBinding));
        }

        [Fact]
        public void OptionsHeader_KeepsPreferencesAndFoldDownAfterAboutMoved()
        {
            XElement sheet = FindNamed(LoadMainViewAxaml(), "MobileSidebarSheet");

            Assert.NotEmpty(FindByCommand(sheet, "{Binding OpenPreferencesCommand}"));
            Assert.NotEmpty(FindByCommand(sheet, "{Binding CloseMobileSidebarCommand}"));
            Assert.Empty(FindByCommand(sheet, AboutCommandBinding));
        }

        [Fact]
        public void AboutButtons_CarryAutomationNamesAndLocalizedLabels()
        {
            XElement mainButton = FindByCommand(FindNamed(LoadMainViewAxaml(), "PreferencesRootGrid"), AboutCommandBinding).Single();
            Assert.Equal("{loc:Loc About}", (string?)mainButton.Attribute("Content"));
            Assert.Equal("{loc:Loc AboutFujifier}", (string?)mainButton.Attribute("AutomationProperties.Name"));

            XElement desktopButton = FindByCommand(LoadPreferencesAxaml(), AboutCommandBinding).Single();
            Assert.Equal("{loc:Loc About}", (string?)desktopButton.Attribute("Content"));
            Assert.Equal("{loc:Loc AboutFujifier}", (string?)desktopButton.Attribute("AutomationProperties.Name"));
        }

        [Fact]
        public void AboutLocalizationKeys_ResolveInEveryShippedLanguage()
        {
            LocalizationManager localization = LocalizationManager.Instance;
            string previous = localization.CurrentLanguage;
            try
            {
                foreach (LanguageItem language in LocalizationManager.AvailableLanguages)
                {
                    localization.SetLanguage(language.Code);
                    Assert.False(
                        string.IsNullOrWhiteSpace(localization.Get("About")),
                        $"About has no text in {language.Code}.");
                    Assert.NotEqual("AboutFujifier", localization.Get("AboutFujifier"));
                }
            }
            finally
            {
                localization.SetLanguage(previous);
            }
        }
    }
}

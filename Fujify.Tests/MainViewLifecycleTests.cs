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

using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using Fujify.ViewModels;
using Fujify.Views;
using Xunit;

namespace Fujify.Tests
{
    [Trait("Category", "Fast")]
    public sealed class MainViewLifecycleTests
    {
        private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

        private static object? GetPrivateField(object target, string name)
        {
            FieldInfo? field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(field);
            return field!.GetValue(target);
        }

        private static XDocument LoadMainViewAxaml()
        {
            string path = Path.Combine(AppContext.BaseDirectory, "TestContent", "MainView.axaml");
            Assert.True(File.Exists(path), $"MainView markup not found at {path}");
            return XDocument.Load(path);
        }

        private static XDocument LoadPreferencesAxaml()
        {
            string path = Path.Combine(AppContext.BaseDirectory, "TestContent", "PreferencesWindow.axaml");
            Assert.True(File.Exists(path), $"Preferences markup not found at {path}");
            return XDocument.Load(path);
        }

        [Fact]
        public void PreferencesPanel_DoesNotBindTheLazyViewModelAtStartup()
        {
            XDocument doc = LoadMainViewAxaml();
            XElement root = doc.Descendants().Single(e =>
                (string?)e.Attribute(Xaml + "Name") == "PreferencesRootGrid");

            Assert.Equal("{x:Null}", (string?)root.Attribute("DataContext"));
            Assert.Equal("vm:PreferencesViewModel", (string?)root.Attribute(Xaml + "DataType"));
            Assert.DoesNotContain("Binding Preferences", (string?)root.Attribute("DataContext") ?? string.Empty);
        }

        [Fact]
        public void MainViewModel_PreferencesRemainLazyUntilSettingsOpens()
        {
            var vm = new MainViewModel(settingsService: new InMemorySettingsService());

            Assert.Null(GetPrivateField(vm, "_preferences"));

            vm.ShowPreferencesModal();

            Assert.NotNull(GetPrivateField(vm, "_preferences"));
        }

        [Fact]
        public void AboutEntryPoint_LivesInSettingsAndNotInTheHeaders()
        {
            XDocument doc = LoadMainViewAxaml();
            XElement prefsRoot = doc.Descendants().Single(e =>
                (string?)e.Attribute(Xaml + "Name") == "PreferencesRootGrid");

            var aboutButtons = doc.Descendants()
                .Where(e => (string?)e.Attribute("Command") == "{Binding OpenAboutCommand}")
                .ToList();

            Assert.Single(aboutButtons);
            Assert.Contains(prefsRoot, aboutButtons[0].Ancestors());
            Assert.Equal("{loc:Loc About}", (string?)aboutButtons[0].Attribute("Content"));
            Assert.Equal("{loc:Loc AboutFujifier}", (string?)aboutButtons[0].Attribute("AutomationProperties.Name"));
        }

        [Fact]
        public void AboutEntryPoint_IsOnTheDesktopSettingsUpdatesTab()
        {
            XDocument doc = LoadPreferencesAxaml();

            var aboutButtons = doc.Descendants()
                .Where(e => (string?)e.Attribute("Command") == "{Binding OpenAboutCommand}")
                .ToList();

            Assert.Single(aboutButtons);
            Assert.Equal("{loc:Loc About}", (string?)aboutButtons[0].Attribute("Content"));
        }

        [Fact]
        public void AboutCommand_IsOwnedByTheSettingsViewModelOnly()
        {
            Assert.Null(typeof(MainViewModel).GetProperty("OpenAboutCommand"));
            Assert.NotNull(typeof(PreferencesViewModel).GetProperty("OpenAboutCommand"));
        }

        [Fact]
        public void ModalSubscription_TracksOnlyModalFlagsAndDetaches()
        {
            var vm = new MainViewModel(settingsService: new InMemorySettingsService());
            int calls = 0;
            var subscription = new MainViewModelModalSubscription(() => calls++);

            subscription.Attach(vm);
            vm.IsMobileSidebarOpen = true;
            Assert.Equal(0, calls);

            vm.ModalType = "Preferences";
            int singleAttachCalls = calls;
            Assert.True(singleAttachCalls > 0);

            // Attaching the same source twice must not double-subscribe.
            subscription.Attach(vm);
            int beforeRepeat = calls;
            vm.ModalType = "None";
            int repeatCalls = calls - beforeRepeat;
            Assert.Equal(singleAttachCalls, repeatCalls);

            subscription.Detach();
            int detachedCalls = calls;
            vm.ModalType = "About";
            vm.IsModalOpen = true;
            Assert.Equal(detachedCalls, calls);

            // Reattaching after a visual-tree detach starts listening again.
            subscription.Attach(vm);
            vm.IsModalOpen = false;
            Assert.True(calls > detachedCalls);
        }
    }
}

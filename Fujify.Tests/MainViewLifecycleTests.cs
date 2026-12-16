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

using System.Reflection;
using Avalonia.Controls;
using Fujify.ViewModels;
using Fujify.Views;
using Xunit;

namespace Fujify.Tests
{
    [Trait("Category", "Fast")]
    public sealed class MainViewLifecycleTests
    {
        private static void SetPrivateField(object target, string name, object? value)
        {
            FieldInfo? field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(field);
            field!.SetValue(target, value);
        }

        private static object? GetPrivateField(object target, string name)
        {
            FieldInfo? field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(field);
            return field!.GetValue(target);
        }

        private static void InvokePrivate(object target, string name)
        {
            MethodInfo? method = target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(method);
            method!.Invoke(target, null);
        }

        [Fact]
        public void HiddenPreferencesDataContext_DoesNotBuildTheViewModelAtStartup()
        {
            AvaloniaTestHost.EnsureInitialized();
            var vm = new MainViewModel(settingsService: new InMemorySettingsService());
            var view = new MainView { DataContext = vm };

            Assert.Null(GetPrivateField(vm, "_preferences"));

            vm.ShowPreferencesModal();

            Assert.NotNull(GetPrivateField(vm, "_preferences"));
        }

        [Fact]
        public void PreferencesRoot_GetsItsDataContextBeforeThePanelBecomesVisible()
        {
            AvaloniaTestHost.EnsureInitialized();
            var vm = new MainViewModel(settingsService: new InMemorySettingsService());
            var view = new MainView();
            Grid panel = view.FindControl<Grid>("PreferencesSlidePanel")!;
            Grid root = view.FindControl<Grid>("PreferencesRootGrid")!;
            SetPrivateField(view, "_prefPanel", panel);
            view.DataContext = vm;

            // The hidden panel has no data context until Settings is opened.
            Assert.Null(root.DataContext);
            Assert.False(panel.IsVisible);
            Assert.Null(GetPrivateField(vm, "_preferences"));

            vm.ShowPreferencesModal();

            Assert.Same(vm.Preferences, root.DataContext);
            Assert.True(panel.IsVisible);
        }

        [Fact]
        public void MainView_DetachesTheViewModelPropertyChangedHandler_AndRestoresItOnReattach()
        {
            AvaloniaTestHost.EnsureInitialized();
            var vm = new MainViewModel(settingsService: new InMemorySettingsService());
            var view = new MainView();
            Grid panel = view.FindControl<Grid>("PreferencesSlidePanel")!;
            SetPrivateField(view, "_prefPanel", panel);
            view.DataContext = vm;

            vm.ShowPreferencesModal();
            Assert.True(panel.IsVisible);

            // Simulates the visual-tree detach path, which now drops the PropertyChanged handler.
            InvokePrivate(view, "DetachTrackedHandlers");
            panel.IsVisible = false;

            // With no handler the modal changes no longer reach the slide panel.
            vm.CloseModal();
            Assert.False(vm.IsPreferencesModal);
            vm.ShowPreferencesModal();
            Assert.False(panel.IsVisible);

            // A new DataContext attach restores the handler and catches up the open panel.
            view.DataContext = null;
            view.DataContext = vm;
            Assert.True(panel.IsVisible);
        }
    }
}

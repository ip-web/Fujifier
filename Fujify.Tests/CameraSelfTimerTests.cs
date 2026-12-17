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
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using Xunit;

namespace Fujify.Tests;

[Trait("Category", "Fast")]
public sealed class CameraSelfTimerTests
{
    private static PhotoCameraViewModel CreateViewModel(string tempDir) =>
        new(catalogService: new PhotoCatalogService(Path.Combine(tempDir, "catalog.json"), persistToDisk: false));

    private static string CreateTempDir() =>
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"selftimer_{Guid.NewGuid():N}")).FullName;

    [Fact]
    public async Task SecondShutterPress_CancelsSelfTimerCountdown()
    {
        string tempDir = CreateTempDir();
        try
        {
            using var vm = CreateViewModel(tempDir);
            vm.SelfTimerSeconds = 10;
            var shutter = (IAsyncRelayCommand)vm.PrimaryShutterCommand;

            Task firstPress = shutter.ExecuteAsync(null);
            Assert.True(vm.IsSelfTimerActive);
            Assert.True(shutter.CanExecute(null),
                "The shutter must stay enabled during the countdown so a second tap can cancel it.");

            Task secondPress = shutter.ExecuteAsync(null);
            await Task.WhenAll(firstPress, secondPress).WaitAsync(TimeSpan.FromSeconds(5));

            Assert.False(vm.IsSelfTimerActive);
            Assert.Equal(0, vm.SelfTimerRemainingSeconds);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task StoppingCameraSession_CancelsSelfTimerCountdown()
    {
        string tempDir = CreateTempDir();
        try
        {
            using var vm = CreateViewModel(tempDir);
            vm.SelfTimerSeconds = 10;
            Task pendingCapture = ((IAsyncRelayCommand)vm.PrimaryShutterCommand).ExecuteAsync(null);
            Assert.True(vm.IsSelfTimerActive);

            await vm.StopCameraSessionAsync().WaitAsync(TimeSpan.FromSeconds(5));

            Assert.False(vm.IsSelfTimerActive);
            Assert.Equal(0, vm.SelfTimerRemainingSeconds);

            // The cancelled countdown must not schedule a capture once the delay observes the token.
            await pendingCapture.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task AppPause_CancelsSelfTimerCountdown()
    {
        string tempDir = CreateTempDir();
        try
        {
            using var vm = CreateViewModel(tempDir);
            vm.SelfTimerSeconds = 10;
            Task pendingCapture = ((IAsyncRelayCommand)vm.PrimaryShutterCommand).ExecuteAsync(null);
            Assert.True(vm.IsSelfTimerActive);

            await vm.HandleAppPausedAsync().WaitAsync(TimeSpan.FromSeconds(5));

            Assert.False(vm.IsSelfTimerActive);
            await pendingCapture.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}

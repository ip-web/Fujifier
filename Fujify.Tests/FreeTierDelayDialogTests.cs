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
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Fujify.Models;
using Fujify.Services;
using Fujify.ViewModels;
using Fujify.Views;
using Xunit;

namespace Fujify.Tests;

[Trait("Category", "Fast")]
public sealed class FreeTierDelayDialogTests
{
    [Fact]
    public void Countdown_InitialisesFromLicenseServiceDelayAndFinishesOnTime()
    {
        AvaloniaTestHost.EnsureInitialized();
        var service = new MockLicenseService { DelaySeconds = 4 };
        var dialog = new FreeTierDelayDialog(service, isPostConversion: false);
        ProgressBar bar = dialog.FindControl<ProgressBar>("CountdownProgressBar")!;
        TextBlock status = dialog.FindControl<TextBlock>("CountdownStatusText")!;
        Button continueButton = dialog.FindControl<Button>("ContinueButton")!;
        FieldInfo? remaining = typeof(FreeTierDelayDialog).GetField(
            "_remainingSeconds", BindingFlags.Instance | BindingFlags.NonPublic);
        MethodInfo? tick = typeof(FreeTierDelayDialog).GetMethod(
            "Timer_Tick", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(remaining);
        Assert.NotNull(tick);

        Assert.Equal(4, bar.Maximum);
        Assert.Equal(4, remaining!.GetValue(dialog));
        Assert.Equal(
            Fujify.Localization.LocalizationManager.TrFormat("CooldownActive", 4),
            status.Text);
        Assert.False(continueButton.IsEnabled);

        for (int i = 0; i < 4; i++)
        {
            tick!.Invoke(dialog, new object?[] { null, EventArgs.Empty });
        }

        Assert.True(continueButton.IsEnabled);
        Assert.Equal(Fujify.Localization.LocalizationManager.Tr("CooldownFinished"), status.Text);
        Assert.Equal(4, bar.Value);
    }

    [Fact]
    public async Task BatchSummary_StaysModal_WhenFreeTierDelayIsRequested()
    {
        AvaloniaTestHost.EnsureInitialized();
        var vm = new MainViewModel(settingsService: new InMemorySettingsService());
        var license = new MockLicenseService { DelaySeconds = 15 };

        vm.ShowBatchSummaryModal(totalCount: 2, successCount: 2, duration: TimeSpan.FromSeconds(1),
            totalBytes: 1024, hasErrors: false);
        Assert.True(vm.IsBatchSummaryModal);
        Assert.Equal("BatchSummary", vm.ModalType);

        Task<bool> delayTask = vm.ShowFreeTierDelayModalAsync(license);

        Assert.True(vm.IsBatchSummaryModal, "The summary must stay modal while the cooldown waits in the queue.");
        Assert.Equal("BatchSummary", vm.ModalType);
        Assert.False(delayTask.IsCompleted);

        vm.CloseModal();
        Assert.True(vm.IsFreeTierDelayModal, "Dismissing the summary must reveal the queued cooldown.");
        Assert.Equal("FreeTierDelay", vm.ModalType);

        vm.DelayRemainingSeconds = 0;
        vm.CanDismissModal = true;
        vm.CloseModal();

        Assert.True(delayTask.IsCompleted);
        Assert.False(vm.IsModalOpen);
    }

    [Fact]
    public async Task FreeTierDelay_SecondRequest_QueuesBehindVisibleOne_AndCompletesBoth()
    {
        AvaloniaTestHost.EnsureInitialized();
        var vm = new MainViewModel(settingsService: new InMemorySettingsService());
        var license = new MockLicenseService { DelaySeconds = 15 };

        Task<bool> first = vm.ShowFreeTierDelayModalAsync(license);
        Assert.True(vm.IsFreeTierDelayModal);

        Task<bool> second = vm.ShowFreeTierDelayModalAsync(license);
        Assert.True(vm.IsFreeTierDelayModal);
        Assert.False(first.IsCompleted);
        Assert.False(second.IsCompleted);

        vm.DelayRemainingSeconds = 0;
        vm.CanDismissModal = true;
        vm.CloseModal();
        Assert.True(first.IsCompleted);

        vm.DelayRemainingSeconds = 0;
        vm.CanDismissModal = true;
        vm.CloseModal();
        Assert.True(second.IsCompleted);
    }

    private sealed class MockLicenseService : ILicenseService
    {
        public bool IsPro => false;
        public LicenseStatus CurrentStatus => new() { Tier = LicenseTier.Free };
        public int MaxFreeQueueSize => 10;
        public int DelaySeconds { get; set; } = 15;
        public string? AccountEmail => null;
        public bool IsAccountLoggedIn => false;
        public string? AccountLicenseKey => null;
        public bool HasAccountLicense => false;
        public string AccountDashboardUrl => "https://fujifier.cc/account";
        public int UsedActivations => 0;
        public int MaxActivations => 3;
        public string SlotInfoText => "0 of 3 devices";
        public IReadOnlyList<LicenseDeviceDto> RegisteredDevices => Array.Empty<LicenseDeviceDto>();
        public string CurrentDeviceId => "mock-device-id";

#pragma warning disable CS0067
        public event EventHandler<LicenseStatus>? LicenseChanged;
        public event EventHandler? DevicesChanged;
#pragma warning restore CS0067

        public void Initialize() { }
        public void SyncFromSettings() { }
        public Task<LicenseActivationResult> ActivateLicenseKeyAsync(string licenseKey) => Task.FromResult(new LicenseActivationResult(true));
        public Task<LicenseActivationResult> ActivateCurrentDeviceAsync() => Task.FromResult(new LicenseActivationResult(true));
        public Task<LicenseActivationResult> LoginWithAccountAsync(string email, string password) => Task.FromResult(new LicenseActivationResult(true));
        public Task<(bool Success, string Message)> RequestPasswordResetAsync(string email) => Task.FromResult((true, "Reset link sent"));
        public Task<LicenseActivationResult> LoginWithGoogleOAuthAsync(Action<string>? statusCallback = null, CancellationToken cancellationToken = default) => Task.FromResult(new LicenseActivationResult(true));
        public Task<LicenseActivationResult> LoginWithGoogleIdTokenAsync(string googleIdToken) => Task.FromResult(new LicenseActivationResult(true));
        public Task<LicenseActivationResult> RetrieveLicenseFromAccountAsync() => Task.FromResult(new LicenseActivationResult(true));
        public Task<LicenseActivationResult> CompleteOAuthCallbackAsync(string code, string? codeVerifier = null, string? state = null) => Task.FromResult(new LicenseActivationResult(true));
        public Task<bool> DeactivateLicenseAsync() => Task.FromResult(true);
        public Task<bool> DeactivateRemoteDeviceAsync(string deviceId) => Task.FromResult(true);
        public Task<IReadOnlyList<LicenseDeviceDto>> FetchRegisteredDevicesAsync() => Task.FromResult<IReadOnlyList<LicenseDeviceDto>>(Array.Empty<LicenseDeviceDto>());
        public Task<bool> LogoutAccountAsync() => Task.FromResult(true);
        public Task<LicenseActivationResult> VerifyCurrentLicenseAsync(bool forceNetwork = false) => Task.FromResult(new LicenseActivationResult(true));
        public bool IsLicenseKeyFormatValid(string licenseKey, out string? email, out string? error) { email = null; error = null; return true; }
    }
}

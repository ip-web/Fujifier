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
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 * GNU General Public License for more details.
 *
 * You should have received a copy of the GNU General Public License
 * along with this program.  If not, see <https://www.gnu.org/licenses/>.
 */

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.Input;
using Fujify.Models;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using Xunit;

namespace Fujify.Tests
{
    // S44: the header's segmented control switches the live seam. The fake
    // seams keep the native engines out of the test; the switch contract
    // (persist the setting, swap the seam, dispose the old engine, refresh
    // the control capabilities) is what is asserted.
    [Trait("Category", "Fast")]
    public class PhotoEditorEngineSwitchTests
    {
        [Fact]
        public async Task SwitchingToGreyCard_PersistsSetting_SwapsSeam_AndRefreshesControls()
        {
            string settingsPath = TempSettingsPath();
            try
            {
                var settings = new SettingsService(settingsPath);
                var fujify = new FakeSeam(RenderEngineKind.Fujify);
                var greyCard = new FakeSeam(RenderEngineKind.GreyCard);
                var vm = CreateVm(fujify, settings);
                int factoryCalls = 0;
                vm.RenderEngineFactoryOverride = kind =>
                {
                    factoryCalls++;
                    return kind == RenderEngineKind.GreyCard ? greyCard : fujify;
                };

                Assert.True(vm.IsRenderEngineFujifyActive);
                Assert.Equal(RenderEngineKind.Fujify, vm.ActiveEngineKind);
                Assert.False(vm.Controls.UsesNativeDetailControls);

                await ExecuteSwitchAsync(vm, "GreyCard");

                Assert.Equal(1, factoryCalls);
                Assert.Equal(RenderEngineKind.GreyCard, vm.ActiveEngineKind);
                Assert.True(vm.IsRenderEngineGreyCardActive);
                Assert.False(vm.IsRenderEngineFujifyActive);
                Assert.True(vm.Controls.MasksEnabled);
                Assert.True(vm.Controls.RetouchEnabled);
                Assert.True(vm.Controls.UsesNativeDetailControls);
                Assert.True(fujify.Disposed);
                Assert.False(greyCard.Disposed);
                Assert.Contains("GreyCard", vm.StatusMessage, StringComparison.Ordinal);

                Assert.Equal("GreyCard", settings.Settings.EditorRenderEngine);
                Assert.Equal("GreyCard", new SettingsService(settingsPath).Settings.EditorRenderEngine);
            }
            finally
            {
                DeleteSettings(settingsPath);
            }
        }

        [Fact]
        public async Task SwitchingToTheActiveEngine_IsANoOp()
        {
            var fujify = new FakeSeam(RenderEngineKind.Fujify);
            var vm = CreateVm(fujify, settingsService: null);
            int factoryCalls = 0;
            vm.RenderEngineFactoryOverride = _ =>
            {
                factoryCalls++;
                return new FakeSeam(RenderEngineKind.Fujify);
            };

            await ExecuteSwitchAsync(vm, "Fujify");

            Assert.Equal(0, factoryCalls);
            Assert.False(fujify.Disposed);
            Assert.Equal(RenderEngineKind.Fujify, vm.ActiveEngineKind);
        }

        [Fact]
        public async Task UnknownCommandParameter_LeavesTheEngineAlone()
        {
            var fujify = new FakeSeam(RenderEngineKind.Fujify);
            var vm = CreateVm(fujify, settingsService: null);
            int factoryCalls = 0;
            vm.RenderEngineFactoryOverride = _ =>
            {
                factoryCalls++;
                return new FakeSeam(RenderEngineKind.GreyCard);
            };

            await ExecuteSwitchAsync(vm, "Darktable");

            Assert.Equal(0, factoryCalls);
            Assert.Equal(RenderEngineKind.Fujify, vm.ActiveEngineKind);
        }

        [Fact]
        public async Task UnavailableTarget_ReportsTheFallback_AndKeepsFujifyActive()
        {
            var fujify = new FakeSeam(RenderEngineKind.Fujify);
            var unavailable = new FakeSeam(RenderEngineKind.GreyCard, available: false);
            var vm = CreateVm(fujify, settingsService: null);
            vm.RenderEngineFactoryOverride = _ => unavailable;

            await ExecuteSwitchAsync(vm, "GreyCard");

            Assert.Equal(RenderEngineKind.Fujify, vm.ActiveEngineKind);
            Assert.True(vm.IsRenderEngineFujifyActive);
            Assert.False(vm.IsRenderEngineGreyCardActive);
            Assert.True(vm.IsRenderEngineFallbackActive);
            Assert.Contains("unavailable", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public async Task SwitchRaisesThePlaybackGatingProperties()
        {
            var fujify = new FakeSeam(RenderEngineKind.Fujify);
            var greyCard = new FakeSeam(RenderEngineKind.GreyCard);
            var vm = CreateVm(fujify, settingsService: null);
            vm.RenderEngineFactoryOverride = _ => greyCard;
            var raised = new List<string?>();
            vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

            await ExecuteSwitchAsync(vm, "GreyCard");

            Assert.Contains(nameof(PhotoEditorViewModel.ActiveEngineKind), raised);
            Assert.Contains(nameof(PhotoEditorViewModel.IsRenderEngineFujifyActive), raised);
            Assert.Contains(nameof(PhotoEditorViewModel.IsRenderEngineGreyCardActive), raised);
            Assert.Contains(nameof(PhotoEditorViewModel.CanUseMasks), raised);
            Assert.Contains(nameof(PhotoEditorViewModel.CanUseRetouch), raised);
            Assert.Contains(nameof(PhotoEditorViewModel.SupportsLcpImport), raised);
        }

        private static async Task ExecuteSwitchAsync(PhotoEditorViewModel vm, string parameter)
        {
            var command = Assert.IsAssignableFrom<IAsyncRelayCommand>(vm.SwitchRenderEngineCommand);
            await command.ExecuteAsync(parameter);
        }

        private static PhotoEditorViewModel CreateVm(FakeSeam seam, ISettingsService? settingsService)
        {
            var thumb = new FakeSeam(seam.Kind);
            return new PhotoEditorViewModel(
                new NoopDialogService(),
                new ThumbnailService(),
                new MetadataService(),
                seam,
                thumb,
                settingsService: settingsService);
        }

        private static string TempSettingsPath() =>
            Path.Combine(Path.GetTempPath(), $"fujify_engine_switch_{Guid.NewGuid():N}", "settings.json");

        private static void DeleteSettings(string path)
        {
            try
            {
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                {
                    Directory.Delete(dir, recursive: true);
                }
            }
            catch { }
        }

        private sealed class FakeSeam : IRenderEngine
        {
            public FakeSeam(RenderEngineKind kind, bool available = true)
            {
                Kind = kind;
                Capabilities = new RenderEngineCapabilities(
                    kind,
                    IsAvailable: available,
                    SupportsRoi: true,
                    SupportsDraft: true,
                    SupportsCompare: available,
                    SupportsMaskOverlay: false,
                    SupportsScopes: false,
                    SupportsExport: false,
                    FallbackReason: available ? null : $"{kind} render engine is unavailable; using the Fujify fallback.",
                    SupportsPreview: available)
                {
                    Controls = kind == RenderEngineKind.GreyCard
                        ? GreyCardEditControls.Controls
                        : RenderEngineControls.AllSupported
                };
            }

            public RenderEngineKind Kind { get; }
            public RenderEngineCapabilities Capabilities { get; }
            public bool Disposed { get; private set; }

            public Task<IOpenImage> OpenAsync(
                string path, RenderOpenOptions? options = null, CancellationToken ct = default) =>
                throw new InvalidOperationException("The switch tests must not open a RAW.");

            public void SetEdit(RawEditParameters edit) { }

            public RawEditParameters GetEdit() => new();

            public Task<float> ComputeBaseLiftAsync(
                string rawPath, IOpenImage image, int fujiDevelopmentDr, CancellationToken ct = default) =>
                throw new InvalidOperationException("The switch tests must not compute a base lift.");

            public Task<PreviewFrame> RenderPreviewAsync(
                IOpenImage image, RawEditParameters edit, float baseLiftEv,
                float asShotKelvin, float asShotTint, RenderPreviewRequest request,
                CancellationToken ct = default) =>
                throw new InvalidOperationException("The switch tests must not render.");

            public Task<(int Width, int Height)> GetPreviewSizeAsync(
                IOpenImage image, RawEditParameters edit, bool useFullResolution, bool applyCrop,
                bool applyStraighten, CancellationToken ct = default) =>
                Task.FromResult((64, 64));

            public Task<LinearPreviewFrame?> RenderDisplayLinearAsync(
                IOpenImage image, RawEditParameters edit, float baseLiftEv, float asShotKelvin,
                float asShotTint, RenderPreviewRequest request, CancellationToken ct = default) =>
                Task.FromResult<LinearPreviewFrame?>(null);

            public Task ExportAsync(
                string rawPath, string outputPath, RawEditParameters edit, PhotoExportSettings settings,
                int fujiDevelopmentDr = 100, float? overrideBaseLiftEv = null,
                IProgress<RenderProgress>? progress = null, CancellationToken ct = default) =>
                Task.CompletedTask;

            public Task<ScopeData?> ComputeScopesAsync(
                byte[] bgra, int width, int height, ScopeKind kind, int outWidth, int outHeight,
                CancellationToken ct = default) =>
                Task.FromResult<ScopeData?>(null);

            public void Cancel() { }

            public ValueTask DisposeAsync()
            {
                Disposed = true;
                return ValueTask.CompletedTask;
            }
        }

        private sealed class NoopDialogService : IDialogService
        {
            public Task ShowMessageAsync(Window? owner, string title, string message, bool isSuccess = true) => Task.CompletedTask;
            public Task<bool> ShowConfirmationAsync(Window? owner, string title, string message, string? confirmText = null, string? cancelText = null) => Task.FromResult(false);
            public Task<FileConflictResolution> PromptFileConflictAsync(Window? owner, string destinationFilePath) => Task.FromResult(new FileConflictResolution(ConflictChoice.Skip));
            public Task<IReadOnlyList<string>> ShowOpenFileDialogAsync(Window? owner, string title, bool allowMultiple = true) => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
            public Task<IReadOnlyList<string>> ShowOpenFolderFilesDialogAsync(Window? owner, string title, IReadOnlyCollection<string>? supportedExtensions) => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
            public Task<string?> ShowFolderBrowserDialogAsync(Window? owner, string title) => Task.FromResult<string?>(null);
            public Task ShowPreferencesDialogAsync(Window? owner) => Task.CompletedTask;
            public Task ShowAboutDialogAsync(Window? owner) => Task.CompletedTask;
        }
    }
}
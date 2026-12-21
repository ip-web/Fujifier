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
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Fujify.Models;
using Fujify.Services;
using Fujify.Services.PhotoEditor;

namespace Fujify.Tests
{
    /// <summary>Sets the current culture for one test and restores it on dispose.</summary>
    internal sealed class CultureScope : IDisposable
    {
        private readonly CultureInfo _previousCulture;
        private readonly CultureInfo _previousUiCulture;

        public CultureScope(string cultureName)
        {
            _previousCulture = CultureInfo.CurrentCulture;
            _previousUiCulture = CultureInfo.CurrentUICulture;
            var culture = new CultureInfo(cultureName);
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;
        }

        public void Dispose()
        {
            CultureInfo.CurrentCulture = _previousCulture;
            CultureInfo.CurrentUICulture = _previousUiCulture;
        }
    }

    /// <summary>Settings double that never touches a file.</summary>
    internal sealed class InMemorySettingsService : ISettingsService
    {
        public AppSettings Settings { get; set; } = new();
        public int SaveCount { get; private set; }
        public void Save() => SaveCount++;
        public void Load() { }
    }

    /// <summary>Real SettingsService backed by a per-test temporary directory.</summary>
    internal sealed class TempSettingsService : SettingsService, IDisposable
    {
        public string TempDirectory { get; }

        public TempSettingsService() : this(CreateTempDirectory()) { }

        private TempSettingsService(string directory) : base(Path.Combine(directory, "settings.json"))
        {
            TempDirectory = directory;
        }

        private static string CreateTempDirectory()
        {
            string directory = Path.Combine(Path.GetTempPath(), $"fujify_settings_{Guid.NewGuid():N}");
            Directory.CreateDirectory(directory);
            return directory;
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(TempDirectory)) Directory.Delete(TempDirectory, recursive: true);
            }
            catch { }
        }
    }

    /// <summary>Shared no-op dialog surface for editor tests that never open UI.</summary>
    internal sealed class NoopDialogService : IDialogService
    {
        public Func<string, FileConflictResolution>? OnPromptFileConflict { get; set; }
        public Action? OnShowAbout { get; set; }
        public int AboutShownCount { get; private set; }
        public Window? LastAboutOwner { get; private set; }
        public Task ShowMessageAsync(Window? owner, string title, string message, bool isSuccess = true) => Task.CompletedTask;
        public Task<bool> ShowConfirmationAsync(Window? owner, string title, string message, string? confirmText = null, string? cancelText = null) => Task.FromResult(false);
        public Task<FileConflictResolution> PromptFileConflictAsync(Window? owner, string destinationFilePath) =>
            Task.FromResult(OnPromptFileConflict?.Invoke(destinationFilePath)
                            ?? new FileConflictResolution(ConflictChoice.Skip));
        public Task<IReadOnlyList<string>> ShowOpenFileDialogAsync(Window? owner, string title, bool allowMultiple = true) => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        public Task<IReadOnlyList<string>> ShowOpenFolderFilesDialogAsync(Window? owner, string title, IReadOnlyCollection<string>? supportedExtensions) => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        public Task<string?> ShowFolderBrowserDialogAsync(Window? owner, string title) => Task.FromResult<string?>(null);
        public Task ShowPreferencesDialogAsync(Window? owner) => Task.CompletedTask;
        public Task ShowAboutDialogAsync(Window? owner)
        {
            AboutShownCount++;
            LastAboutOwner = owner;
            OnShowAbout?.Invoke();
            return Task.CompletedTask;
        }
        public Task<string?> ShowSaveImageDialogAsync(Window? owner, string title, string suggestedFileName, string? initialDirectory, string extension) => Task.FromResult<string?>(null);
        public Task<string?> ShowOpenArchiveDialogAsync(Window? owner, string title) => Task.FromResult<string?>(null);
        public Task<IReadOnlyList<string>> ShowOpenCustomLutFilesDialogAsync(Window? owner, string title) => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        public Task<IReadOnlyList<string>> ShowOpenPresetFilesDialogAsync(Window? owner, string title) => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        public Task<IReadOnlyList<string>> ShowOpenLcpFilesDialogAsync(Window? owner, string title) => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
    }

    /// <summary>Shared metadata double that reports a fixed camera and no EXIF.</summary>
    internal sealed class NoopMetadataService : IMetadataService
    {
        private readonly string _camera;

        public NoopMetadataService(string camera = "Test Camera") => _camera = camera;

        public string GetCameraMakeAndModel(string filePath) => _camera;
        public int GetOrientation(string filePath) => 1;
        public ExifData? GetExifData(string filePath) => null;
        public MetadataResult InjectFujifilmMetadata(
            string dngFilePath, string? outputFolder, bool createBackup, bool isOriginallyDng,
            string? customOutputFilePath = null, string targetUniqueCameraModel = "Fujifilm X-T5",
            string? sourceRawFilePath = null) => throw new NotSupportedException();
        public Task<MetadataResult> InjectFujifilmMetadataAsync(
            string dngFilePath, string? outputFolder, bool createBackup, bool isOriginallyDng,
            string? customOutputFilePath = null, string targetUniqueCameraModel = "Fujifilm X-T5",
            string? sourceRawFilePath = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public void CleanupTemporaryFiles(string dngFilePath, bool useOutputPath, bool createBackup, bool isOriginallyDng) { }
    }

    internal sealed class FakeOpenImage : IOpenImage
    {
        public int Width => 64;
        public int Height => 64;
        public ImageMetadata Metadata => new(64, 64, 64, 64, false, 0, 0f, 5500f, 0f, false);
        public void Dispose() { }
    }

    internal sealed record PreviewRecord(RenderPreviewRequest Request, RawEditParameters Edit);

    /// <summary>
    /// Shared recording preview seam for the optical/retouch editor tests. It
    /// records the edit actually rendered (including the neutral mapping used
    /// for ForceNeutralCompare) and signals waiters.
    /// </summary>
    internal sealed class RecordingFakeSeam : IRenderEngine
    {
        private static readonly System.Reflection.MethodInfo NeutralOfMethod =
            typeof(GreyCardRenderEngine).GetMethod("NeutralOf", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)
            ?? throw new MissingMethodException(nameof(GreyCardRenderEngine), "NeutralOf");

        private readonly object _gate = new();
        private readonly List<PreviewRecord> _records = new();

        public const byte NeutralPixel = 17;
        public const byte GradedPixel = 221;

        /// <summary>Defaults to the GreyCard seam behaviour; a compare-cache
        /// test can set this to <see cref="RenderEngineKind.Fujify"/> so the
        /// compare-original toggle takes the render/JPEG-cache path instead of
        /// the GreyCard scheduled-render path.</summary>
        public RenderEngineKind KindOverride = RenderEngineKind.GreyCard;

        public RenderEngineKind Kind => KindOverride;

        public RenderEngineCapabilities Capabilities { get; } = new(
            RenderEngineKind.GreyCard,
            IsAvailable: true, SupportsRoi: true, SupportsDraft: true, SupportsCompare: true,
            SupportsMaskOverlay: false, SupportsScopes: false, SupportsExport: false,
            FallbackReason: null, SupportsPreview: true)
        {
            Controls = GreyCardEditControls.Controls
        };

        public PreviewRecord Last(Func<PreviewRecord, bool> predicate)
        {
            lock (_gate) { return _records.Last(predicate); }
        }

        public Task<bool> WaitForAsync(Func<PreviewRecord, bool> predicate, TimeSpan timeout)
        {
            DateTime deadline = DateTime.UtcNow + timeout;
            lock (_gate)
            {
                while (true)
                {
                    if (_records.Any(predicate)) return Task.FromResult(true);
                    TimeSpan remaining = deadline - DateTime.UtcNow;
                    if (remaining <= TimeSpan.Zero) return Task.FromResult(false);
                    Monitor.Wait(_gate, remaining);
                }
            }
        }

        /// <summary>Optional gate for <see cref="OpenAsync"/>: a photo-switch
        /// test that keeps its own viewport fixture can hold the decode pending
        /// until the view model cancels it, instead of letting a real open
        /// replace the active raw/image state.</summary>
        public Func<CancellationToken, Task<IOpenImage>>? OpenOverride;

        /// <summary>Optional gate for an interactive CPU draft render: the
        /// request signals <see cref="InteractiveRenderEntered"/> and waits for
        /// <see cref="InteractiveRenderGate"/> before producing a frame, so a
        /// test can change the presentation epoch while the draft is in flight.</summary>
        public ManualResetEventSlim? InteractiveRenderEntered;
        public ManualResetEventSlim? InteractiveRenderGate;

        public Task<IOpenImage> OpenAsync(
            string path, RenderOpenOptions? options = null, CancellationToken ct = default) =>
            OpenOverride != null
                ? OpenOverride(ct)
                : Task.FromResult<IOpenImage>(new FakeOpenImage());

        public void SetEdit(RawEditParameters edit) { }
        public RawEditParameters GetEdit() => new();

        public Task<float> ComputeBaseLiftAsync(string rawPath, IOpenImage image, int fujiDevelopmentDr, CancellationToken ct = default) => Task.FromResult(0f);

        public Task<PreviewFrame> RenderPreviewAsync(
            IOpenImage image, RawEditParameters edit, float baseLiftEv,
            float asShotKelvin, float asShotTint, RenderPreviewRequest request,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (request.IsInteractiveDraft && InteractiveRenderGate != null)
            {
                InteractiveRenderEntered?.Set();
                InteractiveRenderGate.Wait(TimeSpan.FromSeconds(20));
                ct.ThrowIfCancellationRequested();
            }
            RawEditParameters mapped = request.ForceNeutralCompare ? NeutralOf(edit) : edit.Clone();
            lock (_gate)
            {
                _records.Add(new PreviewRecord(request, mapped));
                Monitor.PulseAll(_gate);
            }

            int w = request.HasRoi ? Math.Max(1, request.RoiW) : 16;
            int h = request.HasRoi ? Math.Max(1, request.RoiH) : 16;
            byte[] bgra = new byte[w * h * 4];
            Array.Fill(bgra, request.ForceNeutralCompare ? NeutralPixel : GradedPixel);
            var hist = new HistogramData(new int[256], new int[256], new int[256], new int[256]);
            return Task.FromResult(new PreviewFrame(
                bgra, w, h, w * 4,
                request.HasRoi ? request.RoiX : 0, request.HasRoi ? request.RoiY : 0, w, h,
                1.0, hist, null, request.Generation));
        }

        private static RawEditParameters NeutralOf(RawEditParameters edit) =>
            (RawEditParameters)(NeutralOfMethod.Invoke(null, new object?[] { edit })
                ?? throw new InvalidOperationException("NeutralOf returned null."));

        public Task<(int Width, int Height)> GetPreviewSizeAsync(IOpenImage image, RawEditParameters edit, bool useFullResolution, bool applyCrop, CancellationToken ct = default) =>
            Task.FromResult((64, 64));

        /// <summary>Optional linear frame for the spot-detection path: a
        /// pending source keeps the render incomplete until the test (or a
        /// cancellation) completes it.</summary>
        public LinearPreviewFrame? LinearFrame;
        public TaskCompletionSource<LinearPreviewFrame?>? LinearPending;
        public ManualResetEventSlim? LinearEntered;
        public CancellationToken LastLinearToken;

        public Task<LinearPreviewFrame?> RenderDisplayLinearAsync(IOpenImage image, RawEditParameters edit, float baseLiftEv, float asShotKelvin, float asShotTint, RenderPreviewRequest request, CancellationToken ct = default)
        {
            LastLinearToken = ct;
            LinearEntered?.Set();
            if (LinearPending != null)
            {
                if (ct.CanBeCanceled)
                {
                    ct.Register(() => LinearPending.TrySetCanceled(ct));
                }
                return LinearPending.Task;
            }
            return Task.FromResult(LinearFrame);
        }

        public Task ExportAsync(
            string rawPath, string outputPath, RawEditParameters edit, PhotoExportSettings settings,
            int fujiDevelopmentDr = 100, float? overrideBaseLiftEv = null,
            IProgress<RenderProgress>? progress = null, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task<ScopeData?> ComputeScopesAsync(byte[] bgra, int width, int height, ScopeKind kind, int outWidth, int outHeight, CancellationToken ct = default) =>
            Task.FromResult<ScopeData?>(null);

        public void Cancel() { }

        public int DisposeCalls { get; private set; }
        public ValueTask DisposeAsync()
        {
            DisposeCalls++;
            return ValueTask.CompletedTask;
        }
    }
}

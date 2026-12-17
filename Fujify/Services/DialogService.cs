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
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Fujify.Models;
using Fujify.ViewModels;
using Fujify.Views;

namespace Fujify.Services
{
    public sealed record PlatformDirectoryEntry(string FullPath, string Name, bool IsDirectory, long SizeBytes);

    public class DialogService : IDialogService
    {
        private readonly ISettingsService _settingsService;
        private readonly ILicenseService? _licenseService;

        /// <summary>Exposes the resolved settings service so tests can assert in-process sharing.</summary>
        internal ISettingsService SettingsServiceForTests => _settingsService;

        /// <summary>Cap for a desktop folder import; the SAF/mobile path caps at 500.</summary>
        internal const int MaxDesktopFolderImportFiles = 5000;

        private static CancellationTokenSource? _folderEnumerationCts;

        public static Func<string>? PlatformStagingDirectoryResolver { get; set; }
        public static Func<string>? PlatformDefaultOutputDirectoryResolver { get; set; }
        public static Func<Uri, string?>? PlatformFolderResolver { get; set; }
        public static Action? PlatformEnsurePermissionsCallback { get; set; }
        public static Func<string, bool>? PlatformDirectoryExistsResolver { get; set; }
        public static Func<string, IReadOnlyList<PlatformDirectoryEntry>?>? PlatformDirectoryEnumerator { get; set; }
        public static Func<string, string?>? PlatformFileMaterializer { get; set; }

        public static string ResolveAndroidStoragePath(Uri uri)
        {
            if (uri == null) return string.Empty;
            return ResolveAndroidStoragePathString(uri.ToString());
        }

        public static string ResolveAndroidStoragePathString(string pathOrUri)
        {
            if (string.IsNullOrWhiteSpace(pathOrUri)) return string.Empty;

            // Only Android document ids and URIs need the SAF heuristics below. Applying them to
            // an ordinary desktop path rewrote a legal name containing ':' into /storage/<volume>
            // and percent-decoded every %xx in the folder name.
            if (!LooksLikeAndroidDocumentReference(pathOrUri))
            {
                return pathOrUri;
            }

            string unescaped = Uri.UnescapeDataString(pathOrUri).Trim();

            // 0. Raw POSIX document IDs (e.g. raw:/storage/emulated/0/Download/...)
            int rawIdx = unescaped.IndexOf("raw:", StringComparison.OrdinalIgnoreCase);
            if (rawIdx >= 0)
            {
                string rawPath = unescaped.Substring(rawIdx + "raw:".Length).Trim().Replace('\\', '/');
                if (rawPath.StartsWith('/')) return rawPath;
            }

            // 1. Primary external storage check (e.g. primary:Folder or /tree/primary:Folder)
            int primaryIdx = unescaped.IndexOf("primary:", StringComparison.OrdinalIgnoreCase);
            if (primaryIdx >= 0)
            {
                string relativePath = unescaped.Substring(primaryIdx + "primary:".Length).TrimStart('/', '\\').Replace('\\', '/');
                string baseDir = "/storage/emulated/0";
                return string.IsNullOrEmpty(relativePath) ? baseDir : $"{baseDir}/{relativePath}";
            }

            // 1b. Android Documents "home:" volume (e.g. home:MyFolder -> /storage/emulated/0/Documents/MyFolder)
            int homeIdx = unescaped.IndexOf("home:", StringComparison.OrdinalIgnoreCase);
            if (homeIdx >= 0)
            {
                string rel = unescaped.Substring(homeIdx + "home:".Length).TrimStart('/', '\\').Replace('\\', '/');
                string docsBase = "/storage/emulated/0/Documents";
                return string.IsNullOrEmpty(rel) ? docsBase : $"{docsBase}/{rel}";
            }

            // 2. Secondary volume / SD card (e.g. /tree/1234-5678:Folder)
            int treeIdx = unescaped.IndexOf("/tree/", StringComparison.OrdinalIgnoreCase);
            if (treeIdx < 0) treeIdx = unescaped.IndexOf("/document/", StringComparison.OrdinalIgnoreCase);
            if (treeIdx >= 0)
            {
                int prefixLen = unescaped.IndexOf("/tree/", StringComparison.OrdinalIgnoreCase) >= 0 ? "/tree/".Length : "/document/".Length;
                string sub = unescaped.Substring(treeIdx + prefixLen);
                int colonIdx = sub.IndexOf(':');
                if (colonIdx > 0)
                {
                    string volume = sub.Substring(0, colonIdx);
                    string rel = sub.Substring(colonIdx + 1).TrimStart('/', '\\').Replace('\\', '/');
                    if (volume.Equals("primary", StringComparison.OrdinalIgnoreCase))
                    {
                        return string.IsNullOrEmpty(rel) ? "/storage/emulated/0" : $"/storage/emulated/0/{rel}";
                    }
                    if (volume.Equals("home", StringComparison.OrdinalIgnoreCase))
                    {
                        return string.IsNullOrEmpty(rel) ? "/storage/emulated/0/Documents" : $"/storage/emulated/0/Documents/{rel}";
                    }
                    if (volume.Equals("raw", StringComparison.OrdinalIgnoreCase))
                    {
                        return rel.StartsWith('/') ? rel : $"/{rel}";
                    }
                    string baseVol = $"/storage/{volume}";
                    return string.IsNullOrEmpty(rel) ? baseVol : $"{baseVol}/{rel}";
                }
            }

            // 2b. Bare docId "<volume>:<rel>" (passed directly from DocumentsContract.GetTreeDocumentId; exclude Windows drive letters like C:\)
            // Only meaningful from an Android document provider.
            int bareColon = unescaped.IndexOf(':');
            if (bareColon > 1 && OperatingSystem.IsAndroid() && !unescaped.Contains("://", StringComparison.Ordinal))
            {
                string volume = unescaped.Substring(0, bareColon);
                string rel = unescaped.Substring(bareColon + 1).TrimStart('/', '\\').Replace('\\', '/');
                string baseVol = $"/storage/{volume}";
                return string.IsNullOrEmpty(rel) ? baseVol : $"{baseVol}/{rel}";
            }

            // 3. Raw /tree/ path without colon
            if (unescaped.StartsWith("/tree/", StringComparison.OrdinalIgnoreCase))
            {
                string stripped = unescaped.Substring("/tree/".Length);
                if (stripped.StartsWith("primary:", StringComparison.OrdinalIgnoreCase))
                {
                    string rel = stripped.Substring("primary:".Length).TrimStart('/', '\\').Replace('\\', '/');
                    return string.IsNullOrEmpty(rel) ? "/storage/emulated/0" : $"/storage/emulated/0/{rel}";
                }
            }

            return pathOrUri;
        }

        /// <summary>
        /// True when <paramref name="value"/> is shaped like an Android SAF document id, tree URI
        /// or content URI; false for an ordinary Linux/macOS/Windows filesystem path.
        /// </summary>
        internal static bool LooksLikeAndroidDocumentReference(string value)
        {
            if (string.IsNullOrEmpty(value)) return false;

            if (value.Contains("://", StringComparison.Ordinal)) return true;
            if (value.Contains("/tree/", StringComparison.OrdinalIgnoreCase)) return true;
            if (value.Contains("/document/", StringComparison.OrdinalIgnoreCase)) return true;
            if (value.Contains("primary:", StringComparison.OrdinalIgnoreCase)) return true;
            if (value.Contains("home:", StringComparison.OrdinalIgnoreCase)) return true;
            if (value.Contains("raw:", StringComparison.OrdinalIgnoreCase)) return true;

            // "<volume>:<rel>" with no separator before the colon, e.g. "1234-5678:DCIM".
            // A POSIX path with a colon in a file name has a separator first; a Windows drive
            // letter puts the colon at index 1.
            int colon = value.IndexOf(':');
            if (colon > 1)
            {
                int separator = value.IndexOfAny(new[] { '/', '\\' });
                if (separator < 0 || separator > colon) return true;
            }

            return false;
        }

        public static string GetStagingDirectory()
        {
            if (PlatformStagingDirectoryResolver != null)
            {
                try
                {
                    string dir = PlatformStagingDirectoryResolver();
                    if (!string.IsNullOrWhiteSpace(dir))
                    {
                        string staging = Path.Combine(dir, "Fujifier_Staging");
                        return EnsureStagingDirectory(staging);
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[Fujifier] Error resolving platform staging dir: {ex.Message}");
                }
            }

            try
            {
                string baseDir = OperatingSystem.IsIOS()
                    ? Path.GetTempPath()
                    : OperatingSystem.IsAndroid()
                        ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
                        : Path.GetTempPath();

                if (string.IsNullOrWhiteSpace(baseDir) || !Directory.Exists(baseDir))
                {
                    baseDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                }

                string stagingDir = Path.Combine(baseDir, "Fujifier_Staging");
                return EnsureStagingDirectory(stagingDir);
            }
            catch
            {
                string fallback = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Fujifier_Staging");
                return EnsureStagingDirectory(fallback);
            }
        }

        private static string EnsureStagingDirectory(string stagingDir)
        {
            Directory.CreateDirectory(stagingDir);
            RestrictStagingDirectoryPermissions(stagingDir);
            return stagingDir;
        }

        /// <summary>
        /// Staged RAW copies are private imports. On Unix the directory is created or
        /// tightened to 0700 so other local users cannot enumerate or read it.
        /// </summary>
        internal static void RestrictStagingDirectoryPermissions(string stagingDir)
        {
            if (OperatingSystem.IsWindows()) return;
            try
            {
                File.SetUnixFileMode(stagingDir,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Fujify] Could not restrict staging directory permissions: {ex.Message}");
            }
        }

        /// <summary>Staged RAW copies are owner-readable/writable only (0600 on Unix).</summary>
        internal static void RestrictStagedFilePermissions(string filePath)
        {
            if (OperatingSystem.IsWindows()) return;
            try
            {
                File.SetUnixFileMode(filePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Fujify] Could not restrict staged file permissions: {ex.Message}");
            }
        }

        public static string DetectRawExtension(string filePath)
        {
            try
            {
                using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (fs.Length < 16) return ".raw";
                byte[] header = new byte[16];
                int read = fs.Read(header, 0, 16);
                if (read < 16) return ".raw";

                // Fujifilm RAF: starts with FUJIFILM
                if (header[0] == 0x46 && header[1] == 0x55 && header[2] == 0x4A && header[3] == 0x49)
                    return ".raf";

                // TIFF based (Sony ARW, Canon CR2, Nikon NEF, Adobe DNG, etc.)
                if ((header[0] == 0x49 && header[1] == 0x49 && header[2] == 0x2A && header[3] == 0x00) ||
                    (header[0] == 0x4D && header[1] == 0x4D && header[2] == 0x00 && header[3] == 0x2A))
                {
                    string? camera = RawMetadataReader.TryGetCameraMakeAndModel(filePath);
                    if (!string.IsNullOrEmpty(camera))
                    {
                        if (camera.Contains("SONY", StringComparison.OrdinalIgnoreCase)) return ".arw";
                        if (camera.Contains("CANON", StringComparison.OrdinalIgnoreCase)) return ".cr2";
                        if (camera.Contains("NIKON", StringComparison.OrdinalIgnoreCase)) return ".nef";
                        if (camera.Contains("FUJIFILM", StringComparison.OrdinalIgnoreCase)) return ".raf";
                        if (camera.Contains("LEICA", StringComparison.OrdinalIgnoreCase)) return ".dng";
                        if (camera.Contains("OLYMPUS", StringComparison.OrdinalIgnoreCase) || camera.Contains("OM Digital", StringComparison.OrdinalIgnoreCase)) return ".orf";
                        if (camera.Contains("PANASONIC", StringComparison.OrdinalIgnoreCase)) return ".rw2";
                    }
                    return ".dng";
                }

                // Canon CR3 (ISO BMFF / ftypcrx)
                if (header.Length >= 8 && header[4] == 0x66 && header[5] == 0x74 && header[6] == 0x79 && header[7] == 0x70)
                    return ".cr3";
            }
            catch { }
            return ".arw";
        }

        /// <summary>Staged imports older than this are reclaimed at startup.</summary>
        internal const int StagingRetentionDays = 7;

        /// <summary>
        /// A staging path that never overwrites a file another import already staged under the
        /// same name. Selecting <c>a/IMG_0001.ARW</c> and <c>b/IMG_0001.ARW</c> used to stage both
        /// onto one path, so the first photo was silently never processed.
        /// </summary>
        internal static string GetUniqueStagingPath(string stagingDir, string fileName)
        {
            string candidate = Path.Combine(stagingDir, fileName);
            if (!File.Exists(candidate)) return candidate;

            string name = Path.GetFileNameWithoutExtension(fileName);
            string ext = Path.GetExtension(fileName);
            return Path.Combine(stagingDir, $"{name}_{Guid.NewGuid():N}{ext}");
        }

        /// <summary>
        /// Copies a stream into the staging directory under a sanitized, unique name. Shared by
        /// every import dialog so identical file names can no longer replace each other.
        /// </summary>
        internal static async Task<string> StageFileAsync(Stream source, string fileName, string stagingDir, CancellationToken ct = default)
        {
            string safeName = Path.GetFileName(fileName);
            if (string.IsNullOrWhiteSpace(safeName))
            {
                safeName = $"import_{Guid.NewGuid():N}.raw";
            }

            foreach (char c in Path.GetInvalidFileNameChars())
            {
                safeName = safeName.Replace(c, '_');
            }

            string destFilePath = GetUniqueStagingPath(stagingDir, safeName);
            var options = new FileStreamOptions
            {
                Mode = FileMode.Create,
                Access = FileAccess.Write,
                Share = FileShare.None,
                Options = FileOptions.Asynchronous
            };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            await using (var destStream = new FileStream(destFilePath, options))
            {
                // UnixCreateMode is umask-filtered; enforce 0600 even if the file already existed.
                RestrictStagedFilePermissions(destFilePath);
                await source.CopyToAsync(destStream, ct).ConfigureAwait(false);
            }
            return destFilePath;
        }

        /// <summary>
        /// Deletes staged imports older than <paramref name="maxAge"/>. Imported originals are
        /// copied here for SAF sources; without this the app kept every imported RAW forever.
        /// Age-bounded so a file still in this session's queue is never removed.
        /// </summary>
        internal static int CleanupStagingDirectory(string stagingDir, DateTime utcNow, TimeSpan maxAge)
        {
            if (!Directory.Exists(stagingDir)) return 0;

            int removed = 0;
            foreach (string file in Directory.EnumerateFiles(stagingDir))
            {
                try
                {
                    if (utcNow - File.GetLastWriteTimeUtc(file) < maxAge) continue;
                    File.Delete(file);
                    removed++;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[Fujify] Could not reclaim staged file '{file}': {ex.Message}");
                }
            }
            return removed;
        }

        /// <summary>Reclaims this platform's staging directory at startup.</summary>
        internal static int CleanupStagingDirectory()
        {
            try
            {
                return CleanupStagingDirectory(
                    GetStagingDirectory(),
                    DateTime.UtcNow,
                    TimeSpan.FromDays(StagingRetentionDays));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Fujify] Staging cleanup skipped: {ex.Message}");
                return 0;
            }
        }

        public DialogService(ISettingsService? settingsService = null, ILicenseService? licenseService = null)
        {
            _settingsService = settingsService ?? SettingsService.Shared ?? new SettingsService();
            _licenseService = licenseService ?? LicenseService.Instance;
        }

        private static bool IsMobileOrSingleView =>
            Application.Current?.ApplicationLifetime is ISingleViewApplicationLifetime
            || (MainViewModel.Instance != null && MainViewModel.Instance.IsPhoneLayout);

        private static IStorageProvider? GetStorageProvider(Window? owner)
        {
            if (owner != null)
            {
                return owner.StorageProvider;
            }

            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                return desktop.MainWindow?.StorageProvider;
            }

            if (Application.Current?.ApplicationLifetime is ISingleViewApplicationLifetime singleView && singleView.MainView != null)
            {
                return TopLevel.GetTopLevel(singleView.MainView)?.StorageProvider;
            }

            return null;
        }

        public async Task ShowMessageAsync(Window? owner, string title, string message, bool isSuccess = true)
        {
            if (Application.Current == null) return;
            if (!Dispatcher.UIThread.CheckAccess())
            {
                await Dispatcher.UIThread.InvokeAsync(() => ShowMessageAsync(owner, title, message, isSuccess));
                return;
            }

            if (IsMobileOrSingleView || (owner == null && (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow == null))
            {
                MainViewModel.Instance?.ShowMessageModal(title, message, isSuccess);
                return;
            }

            var dialog = new MessageDialog(title, message, isSuccess);
            var targetOwner = owner ?? (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
            if (targetOwner != null)
            {
                if (targetOwner.WindowState == WindowState.Minimized)
                {
                    targetOwner.WindowState = WindowState.Normal;
                }
                targetOwner.Activate();
                await dialog.ShowDialog(targetOwner);
            }
            else
            {
                dialog.Show();
            }
        }

        public async Task<bool> ShowConfirmationAsync(Window? owner, string title, string message, string? confirmText = null, string? cancelText = null)
        {
            // Without a UI there is nobody to consent. Destructive callers must not treat
            // a headless/quick-process context as "yes" (the conflict prompt already skips).
            if (Application.Current == null) return false;

            if (!Dispatcher.UIThread.CheckAccess())
            {
                return await Dispatcher.UIThread.InvokeAsync(() => ShowConfirmationAsync(owner, title, message, confirmText, cancelText));
            }

            var desktopLifetime = Application.Current.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
            var singleViewLifetime = Application.Current.ApplicationLifetime as ISingleViewApplicationLifetime;
            var targetOwner = owner ?? desktopLifetime?.MainWindow;

            if (targetOwner == null && singleViewLifetime?.MainView == null)
            {
                return false;
            }

            if (IsMobileOrSingleView || targetOwner == null)
            {
                if (MainViewModel.Instance != null)
                {
                    return await MainViewModel.Instance.ShowConfirmationModalAsync(title, message, confirmText, cancelText);
                }
                return false;
            }

            var dialog = new ConfirmationDialog(title, message, confirmText, cancelText);
            if (targetOwner != null)
            {
                if (targetOwner.WindowState == WindowState.Minimized)
                {
                    targetOwner.WindowState = WindowState.Normal;
                }
                targetOwner.Activate();
                return await dialog.ShowDialog<bool>(targetOwner);
            }
            else
            {
                var tcs = new TaskCompletionSource<bool>();
                dialog.Closed += (s, e) => tcs.TrySetResult(dialog.Result);
                dialog.Show();
                return await tcs.Task;
            }
        }

        private readonly SemaphoreSlim _conflictDialogLock = new(1, 1);

        public async Task<FileConflictResolution> PromptFileConflictAsync(Window? owner, string destinationFilePath)
        {
            if (Application.Current == null) return new FileConflictResolution(ConflictChoice.Skip, false);

            var desktopLifetime = Application.Current.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
            var singleViewLifetime = Application.Current.ApplicationLifetime as ISingleViewApplicationLifetime;
            var targetOwner = owner ?? desktopLifetime?.MainWindow;

            // In headless/test environments with no visible window or view, skip prompt to prevent deadlocks
            if (targetOwner == null && singleViewLifetime?.MainView == null)
            {
                return new FileConflictResolution(ConflictChoice.Skip, false);
            }

            await _conflictDialogLock.WaitAsync();
            try
            {
                if (!Dispatcher.UIThread.CheckAccess())
                {
                    return await Dispatcher.UIThread.InvokeAsync(() => PromptFileConflictCoreAsync(owner, destinationFilePath));
                }

                return await PromptFileConflictCoreAsync(owner, destinationFilePath);
            }
            finally
            {
                _conflictDialogLock.Release();
            }
        }

        private async Task<FileConflictResolution> PromptFileConflictCoreAsync(Window? owner, string destinationFilePath)
        {
            var desktopLifetime = Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
            var singleViewLifetime = Application.Current?.ApplicationLifetime as ISingleViewApplicationLifetime;
            var targetOwner = owner ?? desktopLifetime?.MainWindow;

            if (targetOwner == null && singleViewLifetime?.MainView == null)
            {
                return new FileConflictResolution(ConflictChoice.Skip, false);
            }

            if (IsMobileOrSingleView || targetOwner == null)
            {
                if (MainViewModel.Instance != null)
                {
                    return await MainViewModel.Instance.ShowConflictModalAsync(destinationFilePath);
                }
                return new FileConflictResolution(ConflictChoice.Skip, false);
            }

            var vm = new FileConflictDialogViewModel(destinationFilePath);
            var dialog = new FileConflictDialog(vm);

            if (targetOwner != null)
            {
                if (targetOwner.WindowState == WindowState.Minimized)
                {
                    targetOwner.WindowState = WindowState.Normal;
                }
                targetOwner.Activate();
                await dialog.ShowDialog(targetOwner);
            }
            else
            {
                var tcs = new TaskCompletionSource<FileConflictResolution>();
                vm.CloseAction = res =>
                {
                    dialog.Close(res);
                    tcs.TrySetResult(res);
                };
                dialog.Show();
                return await tcs.Task;
            }

            return dialog.Result ?? new FileConflictResolution(ConflictChoice.Skip, false);
        }

        public async Task<IReadOnlyList<string>> ShowOpenFileDialogAsync(Window? owner, string title, bool allowMultiple = true)
        {
            if (Application.Current == null) return Array.Empty<string>();
            if (!Dispatcher.UIThread.CheckAccess())
            {
                return await Dispatcher.UIThread.InvokeAsync(() => ShowOpenFileDialogAsync(owner, title, allowMultiple));
            }

            try
            {
                var storage = GetStorageProvider(owner);
                if (storage == null) return Array.Empty<string>();

                var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = title,
                    AllowMultiple = allowMultiple,
                    FileTypeFilter = new List<FilePickerFileType>
                    {
                        new("All Supported RAW & Photos")
                        {
                            Patterns = new[] { "*.dng", "*.cr2", "*.cr3", "*.crw", "*.erf", "*.raf", "*.3fr", "*.kdc", "*.dcs", "*.dcr", "*.iiq", "*.mos", "*.mef", "*.mrw", "*.nef", "*.nrw", "*.orf", "*.rw2", "*.pef", "*.srw", "*.arw", "*.srf", "*.sr2", "*.*" },
                            MimeTypes = new[] { "image/*", "application/octet-stream", "*/*" }
                        },
                        new("All Files (*.*)") { Patterns = new[] { "*.*" }, MimeTypes = new[] { "*/*" } }
                    }
                });

                if (files == null || files.Count == 0) return Array.Empty<string>();

                var resultPaths = new List<string>();
                string stagingDir = GetStagingDirectory();

                foreach (var file in files)
                {
                    if (file == null) continue;

                    // 1. Direct POSIX access check
                    try
                    {
                        string? localPath = file.TryGetLocalPath();
                        if (!string.IsNullOrEmpty(localPath) && File.Exists(localPath))
                        {
                            using var testStream = File.OpenRead(localPath);
                            if (testStream.Length > 0)
                            {
                                resultPaths.Add(localPath);
                                continue;
                            }
                        }
                    }
                    catch
                    {
                        // Direct read inaccessible on this platform (e.g. Scoped Storage on Android 11+) -> stream via SAF
                    }

                    // 2. Stream from SAF or document provider into private app staging directory
                    try
                    {
                        string fileName = file.Name;
                        if (string.IsNullOrWhiteSpace(fileName))
                        {
                            try { fileName = Path.GetFileName(file.Path.LocalPath); } catch { }
                        }
                        if (string.IsNullOrWhiteSpace(fileName))
                        {
                            fileName = $"import_{Guid.NewGuid():N}.raw";
                        }

                        string destFilePath;
                        await using (var sourceStream = await file.OpenReadAsync())
                        {
                            destFilePath = await StageFileAsync(sourceStream, fileName, stagingDir);
                        }

                        // If file has no extension (e.g. Android SAF content URI gave a name without extension),
                        // inspect the header bytes to detect RAW format and append correct extension:
                        if (string.IsNullOrEmpty(Path.GetExtension(destFilePath)))
                        {
                            string detectedExt = DetectRawExtension(destFilePath);
                            if (!string.IsNullOrEmpty(detectedExt))
                            {
                                string newDestPath = GetUniqueStagingPath(
                                    stagingDir,
                                    Path.ChangeExtension(Path.GetFileName(destFilePath), detectedExt));
                                File.Move(destFilePath, newDestPath);
                                destFilePath = newDestPath;
                            }
                        }

                        resultPaths.Add(destFilePath);
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[Fujify] Failed to stream storage file: {ex.Message}");
                    }
                }

                return resultPaths;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Fujify] Error in ShowOpenFileDialogAsync: {ex}");
                return Array.Empty<string>();
            }
        }

        public async Task<IReadOnlyList<string>> ShowOpenFolderFilesDialogAsync(
            Window? owner,
            string title,
            IReadOnlyCollection<string>? supportedExtensions)
        {
            if (Application.Current == null) return Array.Empty<string>();
            if (!Dispatcher.UIThread.CheckAccess())
            {
                return await Dispatcher.UIThread.InvokeAsync(() => ShowOpenFolderFilesDialogAsync(owner, title, supportedExtensions));
            }

            PlatformEnsurePermissionsCallback?.Invoke();

            var storage = GetStorageProvider(owner);
            if (storage == null) return Array.Empty<string>();

            var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = title,
                AllowMultiple = false
            });

            if (folders == null || folders.Count == 0) return Array.Empty<string>();
            var folder = folders[0];
            if (folder == null) return Array.Empty<string>();

            // On desktop platforms (Windows, macOS, Linux): if local path exists and is directly readable, enumerate directly
            if (!OperatingSystem.IsAndroid() && !OperatingSystem.IsIOS())
            {
                string? localPath = folder.TryGetLocalPath();
                if (!string.IsNullOrEmpty(localPath) && Directory.Exists(localPath))
                {
                    var previous = Interlocked.Exchange(ref _folderEnumerationCts, new CancellationTokenSource());
                    previous?.Cancel();
                    previous?.Dispose();
                    var cts = _folderEnumerationCts!;
                    try
                    {
                        // Never walk the tree on the UI thread: a photo archive can hold 100k
                        // files and a junction/symlink cycle can be unbounded.
                        return await Task.Run(
                            () => EnumerateFolderFiles(localPath, supportedExtensions, MaxDesktopFolderImportFiles, cts.Token),
                            cts.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        return Array.Empty<string>();
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[Fujify] Direct directory enumeration failed: {ex.Message}");
                    }
                }
            }

            // On mobile (Android / iOS) or when direct POSIX enumeration is blocked by Scoped Storage:
            // Use SAF IStorageFolder.GetItemsAsync() to recursively stream files into the app staging directory.
            var resultPaths = new List<string>();
            string stagingDir = GetStagingDirectory();

            try
            {
                await EnumerateStorageFolderRecursiveAsync(folder, resultPaths, stagingDir, supportedExtensions, maxDepth: 6, maxFiles: 500);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Fujify] Error during recursive storage folder scan: {ex}");
            }

            return resultPaths;
        }

        /// <summary>
        /// Recursively lists the supported files under <paramref name="root"/> without entering
        /// reparse-point directories (junction/symlink cycles), while still listing symlinked
        /// files, and stops at <paramref name="maxFiles"/>. Runs on a worker thread from the
        /// folder picker.
        /// </summary>
        internal static List<string> EnumerateFolderFiles(
            string root,
            IReadOnlyCollection<string>? supportedExtensions,
            int maxFiles,
            CancellationToken ct)
        {
            var results = new List<string>();
            if (maxFiles <= 0 || !Directory.Exists(root)) return results;

            var pending = new Stack<string>();
            pending.Push(root);

            while (pending.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                string dir = pending.Pop();

                string[] subDirectories;
                try
                {
                    foreach (string file in Directory.EnumerateFiles(dir))
                    {
                        ct.ThrowIfCancellationRequested();
                        if (supportedExtensions != null &&
                            !supportedExtensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        results.Add(file);
                        if (results.Count >= maxFiles)
                        {
                            AppLog.Warn("DialogService",
                                $"Folder import capped at {maxFiles} files under '{root}'; the rest was not listed.");
                            return results;
                        }
                    }

                    subDirectories = Directory.GetDirectories(dir);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    continue;
                }

                foreach (string sub in subDirectories)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        // Only directories: a symlinked RAW file must still be imported.
                        if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0) continue;
                    }
                    catch
                    {
                        continue;
                    }
                    pending.Push(sub);
                }
            }

            return results;
        }

        private async Task EnumerateStorageFolderRecursiveAsync(
            IStorageFolder folder,
            List<string> resultPaths,
            string stagingDir,
            IReadOnlyCollection<string>? supportedExtensions,
            int maxDepth,
            int maxFiles)
        {
            if (maxDepth <= 0 || resultPaths.Count >= maxFiles) return;

            await foreach (var item in folder.GetItemsAsync())
            {
                if (resultPaths.Count >= maxFiles) break;

                if (item is IStorageFile file)
                {
                    string ext = Path.GetExtension(file.Name);
                    bool isCandidate = string.IsNullOrEmpty(ext) ||
                                       supportedExtensions == null ||
                                       supportedExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase);

                    if (!isCandidate) continue;

                    try
                    {
                        string fileName = file.Name;
                        if (string.IsNullOrWhiteSpace(fileName))
                        {
                            try { fileName = Path.GetFileName(file.Path.LocalPath); } catch { }
                        }
                        if (string.IsNullOrWhiteSpace(fileName))
                        {
                            fileName = $"folder_import_{Guid.NewGuid():N}.raw";
                        }

                        string destFilePath;
                        await using (var sourceStream = await file.OpenReadAsync())
                        {
                            destFilePath = await StageFileAsync(sourceStream, fileName, stagingDir);
                        }

                        if (string.IsNullOrEmpty(Path.GetExtension(destFilePath)))
                        {
                            string detectedExt = DetectRawExtension(destFilePath);
                            if (!string.IsNullOrEmpty(detectedExt))
                            {
                                string newDestPath = GetUniqueStagingPath(
                                    stagingDir,
                                    Path.ChangeExtension(Path.GetFileName(destFilePath), detectedExt));
                                File.Move(destFilePath, newDestPath);
                                destFilePath = newDestPath;
                            }
                        }

                        string finalExt = Path.GetExtension(destFilePath);
                        if (supportedExtensions == null || supportedExtensions.Contains(finalExt, StringComparer.OrdinalIgnoreCase))
                        {
                            resultPaths.Add(destFilePath);
                        }
                        else
                        {
                            try { File.Delete(destFilePath); } catch { }
                        }
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[Fujify] Failed to stream file from folder: {ex.Message}");
                    }
                }
                else if (item is IStorageFolder subFolder)
                {
                    await EnumerateStorageFolderRecursiveAsync(subFolder, resultPaths, stagingDir, supportedExtensions, maxDepth - 1, maxFiles);
                }
            }
        }

        public async Task<string?> ShowFolderBrowserDialogAsync(Window? owner, string title)
        {
            if (Application.Current == null) return null;
            if (!Dispatcher.UIThread.CheckAccess())
            {
                return await Dispatcher.UIThread.InvokeAsync(() => ShowFolderBrowserDialogAsync(owner, title));
            }

            PlatformEnsurePermissionsCallback?.Invoke();

            var storage = GetStorageProvider(owner);
            if (storage == null) return null;

            var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = title,
                AllowMultiple = false
            });

            if (folders.Count == 0) return null;
            var folder = folders[0];

            if (PlatformFolderResolver != null)
            {
                try
                {
                    string? resolved = PlatformFolderResolver(folder.Path);
                    if (!string.IsNullOrEmpty(resolved))
                    {
                        return resolved;
                    }
                }
                catch { }
            }

            string? localPath = folder.TryGetLocalPath();
            if (!string.IsNullOrEmpty(localPath) && Directory.Exists(localPath))
            {
                return localPath;
            }

            string resolvedAndroid = ResolveAndroidStoragePath(folder.Path);
            if (!string.IsNullOrEmpty(resolvedAndroid) && (Directory.Exists(resolvedAndroid) || OperatingSystem.IsAndroid()))
            {
                return resolvedAndroid;
            }

            return folder.Path.LocalPath;
        }

        public async Task ShowPreferencesDialogAsync(Window? owner)
        {
            if (Application.Current == null) return;
            if (!Dispatcher.UIThread.CheckAccess())
            {
                await Dispatcher.UIThread.InvokeAsync(() => ShowPreferencesDialogAsync(owner));
                return;
            }

            if (IsMobileOrSingleView || (owner == null && (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow == null))
            {
                MainViewModel.Instance?.ShowPreferencesModal();
                return;
            }

            var vm = new PreferencesViewModel(_settingsService, _licenseService ?? LicenseService.Instance, dialogService: this);
            var dialog = new PreferencesWindow(vm);

            var targetOwner = owner ?? (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
            if (targetOwner != null)
            {
                if (targetOwner.WindowState == WindowState.Minimized)
                {
                    targetOwner.WindowState = WindowState.Normal;
                }
                targetOwner.Activate();
                try
                {
                    await dialog.ShowDialog(targetOwner);
                }
                finally
                {
                    vm.Dispose();
                }
            }
            else
            {
                dialog.Closed += (_, _) => vm.Dispose();
                dialog.Show();
            }
        }

        public async Task ShowAboutDialogAsync(Window? owner)
        {
            if (Application.Current == null) return;
            if (!Dispatcher.UIThread.CheckAccess())
            {
                await Dispatcher.UIThread.InvokeAsync(() => ShowAboutDialogAsync(owner));
                return;
            }

            if (IsMobileOrSingleView || (owner == null && (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow == null))
            {
                MainViewModel.Instance?.ShowAboutModal();
                return;
            }

            var dialog = new AboutWindow();
            var targetOwner = owner ?? (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
            if (targetOwner != null)
            {
                if (targetOwner.WindowState == WindowState.Minimized)
                {
                    targetOwner.WindowState = WindowState.Normal;
                }
                targetOwner.Activate();
                await dialog.ShowDialog(targetOwner);
            }
            else
            {
                dialog.Show();
            }
        }

        public async Task<string?> ShowSaveImageDialogAsync(
            Window? owner,
            string title,
            string suggestedFileName,
            string? initialDirectory,
            string extension)
        {
            if (Application.Current == null) return null;
            if (!Dispatcher.UIThread.CheckAccess())
            {
                return await Dispatcher.UIThread.InvokeAsync(() =>
                    ShowSaveImageDialogAsync(owner, title, suggestedFileName, initialDirectory, extension));
            }

            var storage = GetStorageProvider(owner);
            if (storage == null) return null;

            IStorageFolder? startFolder = null;
            if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
            {
                try { startFolder = await storage.TryGetFolderFromPathAsync(initialDirectory); } catch { }
            }

            var fileTypes = extension.ToLowerInvariant() switch
            {
                "png" => new[] { new FilePickerFileType("PNG Image") { Patterns = new[] { "*.png" } } },
                "tif" or "tiff" => new[] { new FilePickerFileType("TIFF Image") { Patterns = new[] { "*.tif", "*.tiff" } } },
                "heic" or "heif" => new[] { new FilePickerFileType("HEIC Image") { Patterns = new[] { "*.heic", "*.heif" } } },
                "dng" => new[] { new FilePickerFileType("DNG Image") { Patterns = new[] { "*.dng" } } },
                _ => new[] { new FilePickerFileType("JPEG Image") { Patterns = new[] { "*.jpg", "*.jpeg" } } }
            };

            var result = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = title,
                SuggestedFileName = suggestedFileName,
                DefaultExtension = extension,
                SuggestedStartLocation = startFolder,
                FileTypeChoices = fileTypes,
                ShowOverwritePrompt = true
            });

            if (result == null) return null;
            return result.TryGetLocalPath() ?? result.Path.LocalPath;
        }

        public async Task<string?> ShowOpenArchiveDialogAsync(Window? owner, string title)
        {
            if (Application.Current == null) return null;
            if (!Dispatcher.UIThread.CheckAccess())
            {
                return await Dispatcher.UIThread.InvokeAsync(() => ShowOpenArchiveDialogAsync(owner, title));
            }

            var storage = GetStorageProvider(owner);
            if (storage == null) return null;

            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = title,
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("ZIP Archive") { Patterns = new[] { "*.zip" } },
                    FilePickerFileTypes.All
                }
            });

            if (files == null || files.Count == 0) return null;
            var file = files[0];
            string? local = file.TryGetLocalPath();
            if (!string.IsNullOrEmpty(local) && File.Exists(local)) return local;

            // Stream to staging if mobile/SAF
            string stagingDir = GetStagingDirectory();
            string dest;
            await using var src = await file.OpenReadAsync();
            dest = await StageFileAsync(src, file.Name ?? "lut_archive.zip", stagingDir);
            return dest;
        }

        public async Task<IReadOnlyList<string>> ShowOpenCustomLutFilesDialogAsync(Window? owner, string title)
        {
            if (Application.Current == null) return Array.Empty<string>();
            if (!Dispatcher.UIThread.CheckAccess())
            {
                return await Dispatcher.UIThread.InvokeAsync(() => ShowOpenCustomLutFilesDialogAsync(owner, title));
            }

            var storage = GetStorageProvider(owner);
            if (storage == null) return Array.Empty<string>();

            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = title,
                AllowMultiple = true,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("3D LUT (.cube, .png, .xmp)") { Patterns = new[] { "*.cube", "*.CUBE", "*.png", "*.PNG", "*.xmp", "*.XMP" } },
                    FilePickerFileTypes.All
                }
            });

            if (files == null || files.Count == 0) return Array.Empty<string>();

            var result = new List<string>(files.Count);
            string stagingDir = GetStagingDirectory();
            foreach (var file in files)
            {
                string? local = file.TryGetLocalPath();
                if (!string.IsNullOrEmpty(local) && File.Exists(local))
                {
                    result.Add(local);
                    continue;
                }

                string dest;
                await using var src = await file.OpenReadAsync();
                dest = await StageFileAsync(src, file.Name ?? $"custom_{Guid.NewGuid():N}.cube", stagingDir);
                result.Add(dest);
            }

            return result;
        }

        public async Task<IReadOnlyList<string>> ShowOpenLcpFilesDialogAsync(Window? owner, string title)
        {
            if (Application.Current == null) return Array.Empty<string>();
            if (!Dispatcher.UIThread.CheckAccess())
            {
                return await Dispatcher.UIThread.InvokeAsync(() => ShowOpenLcpFilesDialogAsync(owner, title));
            }

            var storage = GetStorageProvider(owner);
            if (storage == null) return Array.Empty<string>();

            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = title,
                AllowMultiple = true,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("Adobe lens profile (.lcp)") { Patterns = new[] { "*.lcp", "*.LCP" } },
                    FilePickerFileTypes.All
                }
            });

            if (files == null || files.Count == 0) return Array.Empty<string>();

            var result = new List<string>(files.Count);
            string stagingDir = GetStagingDirectory();
            foreach (var file in files)
            {
                string? local = file.TryGetLocalPath();
                if (!string.IsNullOrEmpty(local) && File.Exists(local))
                {
                    result.Add(local);
                    continue;
                }

                string dest;
                await using var src = await file.OpenReadAsync();
                dest = await StageFileAsync(src, file.Name ?? $"lens_{Guid.NewGuid():N}.lcp", stagingDir);
                result.Add(dest);
            }

            return result;
        }

        public async Task<IReadOnlyList<string>> ShowOpenPresetFilesDialogAsync(Window? owner, string title)
        {
            if (Application.Current == null) return Array.Empty<string>();
            if (!Dispatcher.UIThread.CheckAccess())
            {
                return await Dispatcher.UIThread.InvokeAsync(() => ShowOpenPresetFilesDialogAsync(owner, title));
            }

            var storage = GetStorageProvider(owner);
            if (storage == null) return Array.Empty<string>();

            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = title,
                AllowMultiple = true,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("Presets (.xmp, .lrtemplate, .zip)") { Patterns = new[] { "*.xmp", "*.XMP", "*.lrtemplate", "*.zip", "*.ZIP" } },
                    FilePickerFileTypes.All
                }
            });

            if (files == null || files.Count == 0) return Array.Empty<string>();

            var result = new List<string>(files.Count);
            string stagingDir = GetStagingDirectory();
            foreach (var file in files)
            {
                string? local = file.TryGetLocalPath();
                if (!string.IsNullOrEmpty(local) && File.Exists(local))
                {
                    result.Add(local);
                    continue;
                }

                string dest;
                await using var src = await file.OpenReadAsync();
                dest = await StageFileAsync(src, file.Name ?? $"preset_{Guid.NewGuid():N}.xmp", stagingDir);
                result.Add(dest);
            }

            return result;
        }
    }
}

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
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Fujify.Services.PhotoEditor
{
    public sealed class CatalogPhotoEntry
    {
        public string PortablePath { get; set; } = string.Empty;
        public string VolumeRelativePath { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
        public long FileSizeBytes { get; set; }
        public string LastPlatform { get; set; } = string.Empty;
        public RawEditParameters EditParameters { get; set; } = new();
        public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
    }

    public sealed class PhotoCatalogDocument
    {
        public int FormatVersion { get; set; } = 1;
        public string LastPlatform { get; set; } = PhotoCatalogService.GetCurrentPlatformName();
        public List<CatalogPhotoEntry> Entries { get; set; } = new();
    }

    /// <summary>
    /// Persistent cross-platform catalog storing per-photo non-destructive edits.
    /// Adapts file storage locations and normalizes file paths across Windows, macOS, Linux, Android, and iOS.
    /// </summary>
    public sealed class PhotoCatalogService
    {
        /// <summary>
        /// Background save debounce. Edit controls update the catalog on every tick, so the
        /// document is written once after the user pauses; close/suspend call <see cref="FlushSave"/>.
        /// </summary>
        public static readonly TimeSpan DefaultSaveDebounceDelay = TimeSpan.FromMilliseconds(1500);

        private static readonly JsonSerializerOptions SerializerOptions = new()
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true,
            AllowTrailingCommas = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            NumberHandling = JsonNumberHandling.AllowReadingFromString
        };

        /// <summary>
        /// Lookup tables over <see cref="PhotoCatalogDocument.Entries"/> so a per-file catalog
        /// query is O(1) instead of up to four full list scans. Each bucket keeps the entries in
        /// document order, which preserves the original first-match / unique-match semantics.
        /// </summary>
        private sealed class CatalogIndex
        {
            public Dictionary<string, List<CatalogPhotoEntry>> ByPortablePath { get; } = new(StringComparer.Ordinal);
            public Dictionary<string, List<CatalogPhotoEntry>> ByPortablePathIgnoreCase { get; } = new(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, List<CatalogPhotoEntry>> ByVolumeRelativePath { get; } = new(StringComparer.OrdinalIgnoreCase);
            public Dictionary<FileNameSizeKey, List<CatalogPhotoEntry>> ByFileNameAndSize { get; } = new(FileNameSizeKeyComparer.Instance);

            public void Add(CatalogPhotoEntry entry)
            {
                AddTo(ByPortablePath, entry.PortablePath, entry);
                AddTo(ByPortablePathIgnoreCase, entry.PortablePath, entry);
                AddTo(ByVolumeRelativePath, entry.VolumeRelativePath, entry);
                if (!string.IsNullOrEmpty(entry.FileName))
                {
                    AddTo(ByFileNameAndSize, new FileNameSizeKey(entry.FileName, entry.FileSizeBytes), entry);
                }
            }

            public void Remove(CatalogPhotoEntry entry)
            {
                RemoveFrom(ByPortablePath, entry.PortablePath, entry);
                RemoveFrom(ByPortablePathIgnoreCase, entry.PortablePath, entry);
                RemoveFrom(ByVolumeRelativePath, entry.VolumeRelativePath, entry);
                if (!string.IsNullOrEmpty(entry.FileName))
                {
                    RemoveFrom(ByFileNameAndSize, new FileNameSizeKey(entry.FileName, entry.FileSizeBytes), entry);
                }
            }

            private static void AddTo<TKey>(Dictionary<TKey, List<CatalogPhotoEntry>> map, TKey key, CatalogPhotoEntry entry)
                where TKey : notnull
            {
                if (EqualityComparer<TKey>.Default.Equals(key, default!)) return;
                if (!map.TryGetValue(key, out var list))
                {
                    list = new List<CatalogPhotoEntry>(1);
                    map[key] = list;
                }
                list.Add(entry);
            }

            private static void RemoveFrom<TKey>(Dictionary<TKey, List<CatalogPhotoEntry>> map, TKey key, CatalogPhotoEntry entry)
                where TKey : notnull
            {
                if (EqualityComparer<TKey>.Default.Equals(key, default!)) return;
                if (!map.TryGetValue(key, out var list)) return;
                list.Remove(entry);
                if (list.Count == 0) map.Remove(key);
            }
        }

        private readonly record struct FileNameSizeKey(string FileName, long Size);

        private sealed class FileNameSizeKeyComparer : IEqualityComparer<FileNameSizeKey>
        {
            public static readonly FileNameSizeKeyComparer Instance = new();

            public bool Equals(FileNameSizeKey x, FileNameSizeKey y) =>
                x.Size == y.Size && string.Equals(x.FileName, y.FileName, StringComparison.OrdinalIgnoreCase);

            public int GetHashCode(FileNameSizeKey obj) =>
                HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(obj.FileName), obj.Size);
        }

        private readonly object _sync = new();
        private readonly string? _catalogFilePath;
        private readonly bool _persistToDisk;
        private readonly bool _isCustomPath;
        private readonly TimeSpan _saveDebounceDelay;
        private PhotoCatalogDocument _document = new();
        private CatalogIndex _index = new();
        private CancellationTokenSource? _saveDebounceCts;

        public string? CatalogFilePath => _catalogFilePath;

        /// <summary>Raised when the catalog could not be written; the in-memory edits are kept.</summary>
        public event Action? SaveFailed;

        /// <summary>
        /// Test seam for the debounce wait. Production uses <see cref="Task.Delay(TimeSpan, CancellationToken)"/>;
        /// tests replace it with a wait they control so no test sleeps.
        /// </summary>
        internal Func<TimeSpan, CancellationToken, Task> SaveDelay { get; set; } =
            static (delay, ct) => Task.Delay(delay, ct);

        public PhotoCatalogService(
            string? customCatalogPath = null,
            bool persistToDisk = true,
            TimeSpan? saveDebounceDelay = null)
        {
            _saveDebounceDelay = saveDebounceDelay ?? DefaultSaveDebounceDelay;
            _persistToDisk = persistToDisk;
            if (!persistToDisk)
            {
                _catalogFilePath = null;
                return;
            }

            if (!string.IsNullOrWhiteSpace(customCatalogPath))
            {
                _catalogFilePath = customCatalogPath;
                _isCustomPath = true;
            }
            else
            {
                _catalogFilePath = GetDefaultCatalogFilePath();
                _isCustomPath = false;
            }

            Load();
        }

        public static string GetCurrentPlatformName()
        {
            if (OperatingSystem.IsWindows()) return "Windows";
            if (OperatingSystem.IsMacOS()) return "macOS";
            if (OperatingSystem.IsAndroid()) return "Android";
            if (OperatingSystem.IsIOS()) return "iOS";
            if (OperatingSystem.IsLinux()) return "Linux";
            return Environment.OSVersion.Platform.ToString();
        }

        public static string GetDefaultCatalogDirectory()
        {
            if (OperatingSystem.IsAndroid() || OperatingSystem.IsIOS())
            {
                string mobileAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrWhiteSpace(mobileAppData))
                    mobileAppData = AppDomain.CurrentDomain.BaseDirectory;
                return Path.Combine(mobileAppData, "Fujifier");
            }

            if (OperatingSystem.IsMacOS())
            {
                string macAppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                if (string.IsNullOrWhiteSpace(macAppData))
                {
                    string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                    macAppData = !string.IsNullOrWhiteSpace(home)
                        ? Path.Combine(home, "Library", "Application Support")
                        : AppDomain.CurrentDomain.BaseDirectory;
                }
                return Path.Combine(macAppData, "Fujifier");
            }

            if (OperatingSystem.IsLinux())
            {
                string? xdgData = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
                if (string.IsNullOrWhiteSpace(xdgData))
                {
                    string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                    xdgData = !string.IsNullOrWhiteSpace(home)
                        ? Path.Combine(home, ".local", "share")
                        : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                }
                if (string.IsNullOrWhiteSpace(xdgData))
                    xdgData = AppDomain.CurrentDomain.BaseDirectory;
                return Path.Combine(xdgData, "Fujifier");
            }

            string winAppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrWhiteSpace(winAppData))
                winAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(winAppData))
                winAppData = AppDomain.CurrentDomain.BaseDirectory;
            return Path.Combine(winAppData, "Fujifier");
        }

        public static string GetDefaultCatalogFilePath()
        {
            string? envOverride = Environment.GetEnvironmentVariable("FUJIFIER_CATALOG_PATH");
            if (!string.IsNullOrWhiteSpace(envOverride))
            {
                return envOverride.Trim();
            }
            return Path.Combine(GetDefaultCatalogDirectory(), "editor-catalog.json");
        }

        public static string NormalizePortablePath(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return string.Empty;

            string forward = filePath.Trim().Replace('\\', '/');
            while (forward.Contains("//", StringComparison.Ordinal) && !forward.StartsWith("//", StringComparison.Ordinal))
            {
                forward = forward.Replace("//", "/", StringComparison.Ordinal);
            }

            try
            {
                string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (!string.IsNullOrWhiteSpace(userProfile))
                {
                    string homeForward = userProfile.Trim().TrimEnd('/', '\\').Replace('\\', '/');
                    if (homeForward.Length > 1 &&
                        forward.StartsWith(homeForward + "/", StringComparison.OrdinalIgnoreCase))
                    {
                        return "~/" + forward[(homeForward.Length + 1)..];
                    }
                }
            }
            catch { }

            return forward;
        }

        public static string ExtractVolumeRelativePath(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return string.Empty;
            string p = NormalizePortablePath(filePath);

            if (p.StartsWith("~/", StringComparison.Ordinal))
            {
                return p[2..].TrimStart('/');
            }

            // Windows drive root: C:/folder/file.raw -> folder/file.raw
            if (p.Length >= 3 && char.IsLetter(p[0]) && p[1] == ':' && p[2] == '/')
            {
                return p[3..].TrimStart('/');
            }

            // UNC network root: //server/share/folder/file.raw -> folder/file.raw
            if (p.StartsWith("//", StringComparison.Ordinal))
            {
                string rest = p[2..];
                int slash1 = rest.IndexOf('/');
                int slash2 = slash1 >= 0 ? rest.IndexOf('/', slash1 + 1) : -1;
                if (slash2 >= 0) return rest[(slash2 + 1)..].TrimStart('/');
            }

            // macOS external volume: /Volumes/<Drive>/folder/file.raw
            if (p.StartsWith("/Volumes/", StringComparison.OrdinalIgnoreCase))
            {
                string rest = p[9..];
                int idx = rest.IndexOf('/');
                if (idx >= 0) return rest[(idx + 1)..].TrimStart('/');
            }

            // Linux mounts: /media/<user>/<vol>/..., /run/media/<user>/<vol>/..., /mnt/<vol>/...
            string[] twoSegRoots = ["/media/", "/run/media/"];
            foreach (var root in twoSegRoots)
            {
                if (p.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                {
                    string rest = p[root.Length..];
                    int s1 = rest.IndexOf('/');
                    int s2 = s1 >= 0 ? rest.IndexOf('/', s1 + 1) : -1;
                    if (s2 >= 0) return rest[(s2 + 1)..].TrimStart('/');
                }
            }
            if (p.StartsWith("/mnt/", StringComparison.OrdinalIgnoreCase))
            {
                string rest = p[5..];
                int idx = rest.IndexOf('/');
                if (idx >= 0) return rest[(idx + 1)..].TrimStart('/');
            }

            // Android external/primary storage: /storage/emulated/0/... or /storage/<UUID>/...
            if (p.StartsWith("/storage/emulated/0/", StringComparison.OrdinalIgnoreCase))
            {
                return p["/storage/emulated/0/".Length..].TrimStart('/');
            }
            if (p.StartsWith("/storage/", StringComparison.OrdinalIgnoreCase))
            {
                string rest = p[9..];
                int idx = rest.IndexOf('/');
                if (idx >= 0) return rest[(idx + 1)..].TrimStart('/');
            }

            return p.TrimStart('/');
        }

        private static long TryGetFileSize(string filePath)
        {
            try
            {
                var info = new FileInfo(filePath);
                return info.Exists ? info.Length : 0L;
            }
            catch
            {
                return 0L;
            }
        }

        public bool TryGetParameters(string filePath, out RawEditParameters? restored, long? knownFileSize = null)
        {
            restored = null;
            if (string.IsNullOrWhiteSpace(filePath)) return false;

            string portable = NormalizePortablePath(filePath);
            string volRel = ExtractVolumeRelativePath(filePath);
            string fileName = Path.GetFileName(filePath);
            long fileSize = knownFileSize is > 0 ? knownFileSize.Value : TryGetFileSize(filePath);

            lock (_sync)
            {
                CatalogPhotoEntry? match = null;
                var index = _index;

                // 1. Exact portable path match (works identically across ~/User dirs and matching roots)
                if (index.ByPortablePath.TryGetValue(portable, out var exactMatches) && exactMatches.Count > 0)
                {
                    match = exactMatches[0];
                }
                else if (index.ByPortablePathIgnoreCase.TryGetValue(portable, out var caseInsensitiveMatches) && caseInsensitiveMatches.Count > 0)
                {
                    match = caseInsensitiveMatches[0];
                }

                // 2. Volume-relative path match (handles Windows D:\ ↔ macOS /Volumes/Drive ↔ Linux /mnt/Drive)
                if (match == null && volRel.Contains('/') &&
                    index.ByVolumeRelativePath.TryGetValue(volRel, out var volMatches))
                {
                    if (volMatches.Count == 1)
                    {
                        match = volMatches[0];
                    }
                    else if (volMatches.Count > 1 && fileSize > 0)
                    {
                        match = volMatches.FirstOrDefault(e => e.FileSizeBytes == fileSize);
                    }
                }

                // 3. Sandboxed mobile/import match by unique filename + exact byte size
                if (match == null && !string.IsNullOrEmpty(fileName) && fileSize > 0 &&
                    index.ByFileNameAndSize.TryGetValue(new FileNameSizeKey(fileName, fileSize), out var sizeMatches) &&
                    sizeMatches.Count == 1)
                {
                    match = sizeMatches[0];
                }

                if (match?.EditParameters == null) return false;

                restored = match.EditParameters.Clone();
                return true;
            }
        }

        public void UpsertEntry(string filePath, RawEditParameters parameters, bool persistImmediately = false)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return;

            string portable = NormalizePortablePath(filePath);
            string volRel = ExtractVolumeRelativePath(filePath);
            string fileName = Path.GetFileName(filePath);
            long fileSize = TryGetFileSize(filePath);
            string platform = GetCurrentPlatformName();

            lock (_sync)
            {
                var index = _index;
                CatalogPhotoEntry? existing = null;

                if (index.ByPortablePathIgnoreCase.TryGetValue(portable, out var portableMatches) && portableMatches.Count > 0)
                {
                    existing = portableMatches[0];
                }

                if (existing == null && volRel.Contains('/') &&
                    index.ByVolumeRelativePath.TryGetValue(volRel, out var volMatches))
                {
                    existing = volMatches.FirstOrDefault(e =>
                        fileSize == 0 || e.FileSizeBytes == 0 || e.FileSizeBytes == fileSize);
                }

                if (existing == null)
                {
                    existing = new CatalogPhotoEntry();
                    _document.Entries.Add(existing);
                }
                else
                {
                    // Key fields change below, so drop the stale index buckets first.
                    index.Remove(existing);
                }

                existing.PortablePath = portable;
                existing.VolumeRelativePath = volRel;
                existing.FileName = fileName;
                if (fileSize > 0) existing.FileSizeBytes = fileSize;
                existing.LastPlatform = platform;
                existing.EditParameters = parameters.Clone();
                existing.UpdatedUtc = DateTime.UtcNow;
                index.Add(existing);

                _document.LastPlatform = platform;
            }

            if (persistImmediately)
            {
                FlushSave();
            }
            else
            {
                ScheduleDebouncedSave();
            }
        }

        private void ScheduleDebouncedSave()
        {
            if (!_persistToDisk || string.IsNullOrEmpty(_catalogFilePath)) return;

            CancellationTokenSource cts;
            lock (_sync)
            {
                _saveDebounceCts?.Cancel();
                _saveDebounceCts?.Dispose();
                cts = new CancellationTokenSource();
                _saveDebounceCts = cts;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    await SaveDelay(_saveDebounceDelay, cts.Token).ConfigureAwait(false);
                    if (!cts.Token.IsCancellationRequested)
                    {
                        SaveInternal();
                    }
                }
                catch (OperationCanceledException) { }
            }, cts.Token);
        }

        public void FlushSave()
        {
            if (!_persistToDisk || string.IsNullOrEmpty(_catalogFilePath)) return;
            lock (_sync)
            {
                _saveDebounceCts?.Cancel();
                _saveDebounceCts?.Dispose();
                _saveDebounceCts = null;
            }
            SaveInternal();
        }

        public void Load()
        {
            if (!_persistToDisk || string.IsNullOrEmpty(_catalogFilePath)) return;

            var candidates = new List<string> { _catalogFilePath, _catalogFilePath + ".bak", _catalogFilePath + ".tmp" };
            if (!_isCustomPath)
            {
                try
                {
                    string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                    if (!string.IsNullOrWhiteSpace(localApp))
                    {
                        candidates.Add(Path.Combine(localApp, "Fujifier", "editor-catalog.json"));
                    }
                }
                catch { }
            }

            foreach (var path in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    if (!File.Exists(path)) continue;
                    string json = File.ReadAllText(path);
                    if (string.IsNullOrWhiteSpace(json)) continue;

                    var doc = JsonSerializer.Deserialize<PhotoCatalogDocument>(json, SerializerOptions);
                    if (doc != null)
                    {
                        doc.Entries ??= new List<CatalogPhotoEntry>();
                        // Re-adapt portable fields cleanly on load if imported from another OS
                        foreach (var entry in doc.Entries)
                        {
                            if (string.IsNullOrWhiteSpace(entry.PortablePath) && !string.IsNullOrWhiteSpace(entry.VolumeRelativePath))
                            {
                                entry.PortablePath = entry.VolumeRelativePath;
                            }
                            if (!string.IsNullOrWhiteSpace(entry.PortablePath))
                            {
                                entry.PortablePath = entry.PortablePath.Replace('\\', '/');
                            }
                            if (string.IsNullOrWhiteSpace(entry.VolumeRelativePath) && !string.IsNullOrWhiteSpace(entry.PortablePath))
                            {
                                entry.VolumeRelativePath = ExtractVolumeRelativePath(entry.PortablePath);
                            }
                            if (string.IsNullOrWhiteSpace(entry.FileName) && !string.IsNullOrWhiteSpace(entry.PortablePath))
                            {
                                entry.FileName = Path.GetFileName(entry.PortablePath);
                            }
                        }

                        lock (_sync)
                        {
                            _document = doc;
                            RebuildIndexLocked();
                        }
                        return;
                    }
                }
                catch (Exception ex)
                {
                    AppLog.Warn("PhotoCatalog", $"Failed loading '{path}'", ex);
                }
            }
        }

        private void RebuildIndexLocked()
        {
            var index = new CatalogIndex();
            foreach (var entry in _document.Entries)
            {
                index.Add(entry);
            }
            _index = index;
        }

        private void SaveInternal()
        {
            if (!_persistToDisk || string.IsNullOrEmpty(_catalogFilePath)) return;

            string json;
            lock (_sync)
            {
                json = JsonSerializer.Serialize(_document, SerializerOptions);
            }

            string tempPath = _catalogFilePath + ".tmp";
            try
            {
                string? dir = Path.GetDirectoryName(_catalogFilePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                File.WriteAllText(tempPath, json);
                if (File.Exists(_catalogFilePath))
                {
                    try
                    {
                        var info = new FileInfo(_catalogFilePath);
                        if (info.Length > 0)
                        {
                            File.Copy(_catalogFilePath, _catalogFilePath + ".bak", overwrite: true);
                        }
                    }
                    catch (Exception ex)
                    {
                        AppLog.Warn("PhotoCatalog", $"Could not refresh the catalog backup '{_catalogFilePath}.bak'", ex);
                    }
                }

                File.Move(tempPath, _catalogFilePath, overwrite: true);
                if (!OperatingSystem.IsWindows())
                {
                    try
                    {
                        File.SetUnixFileMode(_catalogFilePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                    }
                    catch (Exception ex)
                    {
                        AppLog.Warn("PhotoCatalog", $"Could not restrict permissions on '{_catalogFilePath}'", ex);
                    }
                }
            }
            catch (Exception ex)
            {
                AppLog.Error("PhotoCatalog", "Failed saving the editor catalog", ex);
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                try { SaveFailed?.Invoke(); } catch { }
                UserAlerts.WarnOnce("AlertCatalogSaveFailed");
            }
        }
    }
}

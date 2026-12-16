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
        private static readonly JsonSerializerOptions SerializerOptions = new()
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true,
            AllowTrailingCommas = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            NumberHandling = JsonNumberHandling.AllowReadingFromString
        };

        private readonly object _sync = new();
        private readonly string? _catalogFilePath;
        private readonly bool _persistToDisk;
        private readonly bool _isCustomPath;
        private PhotoCatalogDocument _document = new();
        private CancellationTokenSource? _saveDebounceCts;

        public string? CatalogFilePath => _catalogFilePath;

        public PhotoCatalogService(string? customCatalogPath = null, bool persistToDisk = true)
        {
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

        public bool TryGetParameters(string filePath, out RawEditParameters? restored)
        {
            restored = null;
            if (string.IsNullOrWhiteSpace(filePath)) return false;

            string portable = NormalizePortablePath(filePath);
            string volRel = ExtractVolumeRelativePath(filePath);
            string fileName = Path.GetFileName(filePath);
            long fileSize = TryGetFileSize(filePath);

            lock (_sync)
            {
                CatalogPhotoEntry? match = null;

                // 1. Exact portable path match (works identically across ~/User dirs and matching roots)
                match = _document.Entries.FirstOrDefault(e =>
                    string.Equals(e.PortablePath, portable, StringComparison.Ordinal));
                match ??= _document.Entries.FirstOrDefault(e =>
                    string.Equals(e.PortablePath, portable, StringComparison.OrdinalIgnoreCase));

                // 2. Volume-relative path match (handles Windows D:\ ↔ macOS /Volumes/Drive ↔ Linux /mnt/Drive)
                if (match == null && volRel.Contains('/'))
                {
                    var volMatches = _document.Entries.Where(e =>
                        string.Equals(e.VolumeRelativePath, volRel, StringComparison.OrdinalIgnoreCase)).ToList();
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
                if (match == null && !string.IsNullOrEmpty(fileName) && fileSize > 0)
                {
                    var sizeMatches = _document.Entries.Where(e =>
                        e.FileSizeBytes == fileSize &&
                        string.Equals(e.FileName, fileName, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (sizeMatches.Count == 1)
                    {
                        match = sizeMatches[0];
                    }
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
                var existing = _document.Entries.FirstOrDefault(e =>
                    string.Equals(e.PortablePath, portable, StringComparison.OrdinalIgnoreCase));

                if (existing == null && volRel.Contains('/'))
                {
                    existing = _document.Entries.FirstOrDefault(e =>
                        string.Equals(e.VolumeRelativePath, volRel, StringComparison.OrdinalIgnoreCase) &&
                        (fileSize == 0 || e.FileSizeBytes == 0 || e.FileSizeBytes == fileSize));
                }

                if (existing == null)
                {
                    existing = new CatalogPhotoEntry();
                    _document.Entries.Add(existing);
                }

                existing.PortablePath = portable;
                existing.VolumeRelativePath = volRel;
                existing.FileName = fileName;
                if (fileSize > 0) existing.FileSizeBytes = fileSize;
                existing.LastPlatform = platform;
                existing.EditParameters = parameters.Clone();
                existing.UpdatedUtc = DateTime.UtcNow;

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
                    await Task.Delay(350, cts.Token).ConfigureAwait(false);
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
            }
        }
    }
}

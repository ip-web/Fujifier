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
using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Fujify.Services.PhotoEditor
{
    public enum FilmProfileId
    {
        Neutral,
        FLog2Flat,
        Provia,
        Velvia,
        Astia,
        ClassicChrome,
        ClassicNegative,
        ProNegStd,
        Eterna,
        EternaBleachBypass,
        RealaAce,
        Acros,
        CustomLut
    }

    public enum CustomLutInputSpace
    {
        Rec709Srgb = 0,
        FLog2 = 1,
        StandardLog = 2
    }

    public sealed class CustomLutSpec
    {
        public string Id { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
        public CustomLutInputSpace InputSpace { get; set; } = CustomLutInputSpace.Rec709Srgb;
        public int GridSize { get; set; } = 33;
    }

    public sealed record OfficialLutSpec(
        FilmProfileId Id,
        string DisplayName,
        string ShortTag,
        string FileName,
        string ArchiveEntryPath,
        string Sha256Hex,
        string Description);

    public sealed class LutCube3D
    {
        public int Size { get; }
        public float[] Data { get; } // Size^3 * 3 floats, R fastest, then G, then B: index = ((b * Size + g) * Size + r) * 3

        public LutCube3D(int size, float[] data)
        {
            Size = size;
            Data = data;
        }
    }

    /// <summary>
    /// Manages verification, installation, discovery, and caching of the official
    /// FUJIFILM GFX ETERNA 55 v1.10 (F-Log2 / 65-Grid) 3D LUTs.
    /// Does not bundle or redistribute Fujifilm's proprietary .cube files.
    /// </summary>
    public sealed class OfficialLutService
    {
        public const string OfficialDownloadPageUrl = "https://www.fujifilm-x.com/global/support/download/lut/";

        public static readonly IReadOnlyList<OfficialLutSpec> OfficialSpecs = new List<OfficialLutSpec>
        {
            new(FilmProfileId.Provia, "PROVIA / Standard", "STD", "provia.cube",
                "gfx-eterna-55-3d-lut-v110/65Grid/F-Log2/FLog2_to_PROVIA_65grid_V.1.00.cube",
                "322d1fc83072ebd4ba73287f32b88bf7fc71582ea03da459fa976a3eb6cdc68f",
                "Balanced, faithful everyday color and natural contrast."),
            new(FilmProfileId.Velvia, "Velvia / Vivid", "V", "velvia.cube",
                "gfx-eterna-55-3d-lut-v110/65Grid/F-Log2/FLog2_to_Velvia_65grid_V.1.00.cube",
                "80a9ac219c30e9d1c230bd157d96ab25c2e6052de3bad7dc650823de65a0ac77",
                "High saturation and punchy contrast for landscapes and nature."),
            new(FilmProfileId.Astia, "ASTIA / Soft", "S", "astia.cube",
                "gfx-eterna-55-3d-lut-v110/65Grid/F-Log2/FLog2_to_ASTIA_65grid_V.1.00.cube",
                "164871904f39c581e5ad51bd69f254cd268b7e3d77bad6a17a54c7b22f5bcc27",
                "Soft tonal roll-off with flattering skin tones and vibrant blues/greens."),
            new(FilmProfileId.ClassicChrome, "CLASSIC CHROME", "CC", "classic_chrome.cube",
                "gfx-eterna-55-3d-lut-v110/65Grid/F-Log2/FLog2_to_CLASSIC-CHROME_65grid_V.1.00.cube",
                "43f7fc5f262eaa2525c0de805ad7fa50f5b77d85873840ae48ab2a07a6b36ff9",
                "Documentary look with muted saturation and deep, rich shadow contrast."),
            new(FilmProfileId.ClassicNegative, "CLASSIC Neg.", "NC", "classic_negative.cube",
                "gfx-eterna-55-3d-lut-v110/65Grid/F-Log2/FLog2_to_CLASSIC-Neg._65grid_V.1.00.cube",
                "f890a58d2ae278703aa09e73d6037a32cb925a6d90414292da7675e12b7dd3c9",
                "Color negative film aesthetic with distinctive tonal shifts and high contrast."),
            new(FilmProfileId.ProNegStd, "PRO Neg. Std", "NS", "pro_neg_std.cube",
                "gfx-eterna-55-3d-lut-v110/65Grid/F-Log2/FLog2_to_PRO-Neg.Std_65grid_V.1.00.cube",
                "3cf531162720aa31ac09609f3dec5aca7680a4c07887cbc8502468533b434cdc",
                "Neutral, smooth gradation tailored for studio portraits and flexible grading."),
            new(FilmProfileId.Eterna, "ETERNA / Cinema", "E", "eterna.cube",
                "gfx-eterna-55-3d-lut-v110/65Grid/F-Log2/FLog2_to_ETERNA_65grid_V.1.00.cube",
                "5c0a909c021e114adc1d1c9c8d085264db303f235d2a285f8543019062edc944",
                "Motion-picture film emulation with soft highlights and understated saturation."),
            new(FilmProfileId.EternaBleachBypass, "ETERNA Bleach Bypass", "EB", "eterna_bleach.cube",
                "gfx-eterna-55-3d-lut-v110/65Grid/F-Log2/FLog2_to_ETERNA-BB_65grid_V.1.00.cube",
                "367024b32ca0f263e2122febd1b83a024d2ffc232a1770f8e061432468ffd5a6",
                "High-contrast, low-saturation silver-retention cinema print look."),
            new(FilmProfileId.RealaAce, "REALA ACE", "RA", "reala_ace.cube",
                "gfx-eterna-55-3d-lut-v110/65Grid/F-Log2/FLog2_to_REALA-ACE_65grid_V.1.00.cube",
                "a57a8473d666eda294ca3c32886af7708d7097d185c20240a290e3c2a0cb7c2b",
                "True-to-life color reproduction paired with crisp, modern tonal punch."),
            new(FilmProfileId.Acros, "ACROS", "A", "acros.cube",
                "gfx-eterna-55-3d-lut-v110/65Grid/F-Log2/FLog2_to_ACROS_65grid_V.1.00.cube",
                "1e7b6c1b05924c5bdb9f2e922e962dcb608f2df15f38e628a9aac3a646293da4",
                "Rich monochrome with smooth midtones, deep blacks, and fine shadow texture.")
        };

        private static readonly Dictionary<FilmProfileId, OfficialLutSpec> _specsById =
            OfficialSpecs.ToDictionary(s => s.Id);

        private readonly ConcurrentDictionary<FilmProfileId, LutCube3D> _lutCache = new();
        private readonly ConcurrentDictionary<string, LutCube3D> _customLutCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly object _customIndexLock = new();
        private readonly string? _customDirectoryOverride;

        public OfficialLutService(string? customDirectoryOverride = null)
        {
            _customDirectoryOverride = customDirectoryOverride;
        }

        public static string GetPrimaryLutDirectory()
        {
            string? envDir = Environment.GetEnvironmentVariable("FUJIFIER_LUT_DIR");
            if (!string.IsNullOrWhiteSpace(envDir))
            {
                return envDir.Trim();
            }

            string baseAppData = OperatingSystem.IsIOS() || OperatingSystem.IsAndroid()
                ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
                : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

            if (string.IsNullOrWhiteSpace(baseAppData))
            {
                baseAppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            }
            if (string.IsNullOrWhiteSpace(baseAppData))
            {
                baseAppData = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            }

            return Path.Combine(baseAppData, "Fujifier", "luts");
        }

        public IEnumerable<string> GetCandidateLutDirectories()
        {
            if (!string.IsNullOrWhiteSpace(_customDirectoryOverride))
            {
                yield return _customDirectoryOverride!;
                yield break;
            }

            yield return GetPrimaryLutDirectory();

            // Also detect user's existing Kora LUT directory if already installed locally
            string? koraEnv = Environment.GetEnvironmentVariable("KORA_LUT_DIR");
            if (!string.IsNullOrWhiteSpace(koraEnv))
            {
                yield return koraEnv.Trim();
            }

            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(localAppData))
            {
                yield return Path.Combine(localAppData, "Kora", "luts");
                yield return Path.Combine(localAppData, "kora", "luts");
            }

            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(userProfile))
            {
                yield return Path.Combine(userProfile, ".local", "share", "fujifier", "luts");
                yield return Path.Combine(userProfile, ".local", "share", "kora", "luts");
            }
        }

        public static OfficialLutSpec? GetSpec(FilmProfileId id) =>
            _specsById.TryGetValue(id, out var spec) ? spec : null;

        public string? ResolveLutFilePath(FilmProfileId id)
        {
            if (!_specsById.TryGetValue(id, out var spec))
            {
                return null;
            }

            foreach (var dir in GetCandidateLutDirectories())
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;

                    string direct = Path.Combine(dir, spec.FileName);
                    if (File.Exists(direct)) return direct;

                    string origName = Path.Combine(dir, Path.GetFileName(spec.ArchiveEntryPath));
                    if (File.Exists(origName)) return origName;
                }
                catch { }
            }

            return null;
        }

        public IReadOnlyList<OfficialLutSpec> GetMissingLuts()
        {
            return OfficialSpecs.Where(s => ResolveLutFilePath(s.Id) == null).ToList();
        }

        public bool AreAllOfficialLutsInstalled() => GetMissingLuts().Count == 0;

        public bool TryGetCachedLut(FilmProfileId id, out LutCube3D? lut) =>
            _lutCache.TryGetValue(id, out lut);

        public bool TryGetCachedCustomLut(string customLutId, out LutCube3D? lut, out bool isFLog2)
        {
            bool ok = TryGetCachedCustomLut(customLutId, out lut, out CustomLutInputSpace space);
            isFLog2 = space == CustomLutInputSpace.FLog2;
            return ok;
        }

        public bool TryGetCachedCustomLut(string customLutId, out LutCube3D? lut, out CustomLutInputSpace inputSpace)
        {
            lut = null;
            inputSpace = CustomLutInputSpace.StandardLog;
            if (string.IsNullOrWhiteSpace(customLutId)) return false;
            if (_customLutCache.TryGetValue(customLutId, out lut) &&
                _customInputSpaceCache.TryGetValue(customLutId, out inputSpace))
            {
                return true;
            }
            return false;
        }

        private readonly ConcurrentDictionary<string, CustomLutInputSpace> _customInputSpaceCache = new(StringComparer.OrdinalIgnoreCase);

        public LutCube3D LoadLut(FilmProfileId id)
        {
            if (!_specsById.TryGetValue(id, out var spec))
            {
                throw new ArgumentException($"Profile {id} is not a 3D LUT film simulation.", nameof(id));
            }

            if (_lutCache.TryGetValue(id, out var cached))
            {
                return cached;
            }

            string? path = ResolveLutFilePath(id);
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                throw new FileNotFoundException(
                    $"Official Fujifilm LUT '{spec.DisplayName}' is not installed. Please install GFX ETERNA 55 v1.10 LUTs in Setup.");
            }

            byte[] rawBytes = File.ReadAllBytes(path);
            string actualHash = ComputeSha256Hex(rawBytes);
            if (!string.Equals(actualHash, spec.Sha256Hex, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    $"Official LUT '{spec.FileName}' failed SHA-256 integrity verification.");
            }

            var cube = ParseCube(rawBytes);
            _lutCache[id] = cube;
            return cube;
        }

        public void ClearCache()
        {
            _lutCache.Clear();
            _customLutCache.Clear();
        }

        public string GetCustomLutDirectory()
        {
            string baseDir = !string.IsNullOrWhiteSpace(_customDirectoryOverride)
                ? _customDirectoryOverride!
                : GetPrimaryLutDirectory();
            return Path.Combine(baseDir, "custom");
        }

        private string GetCustomIndexPath() => Path.Combine(GetCustomLutDirectory(), "custom_luts.json");

        public IReadOnlyList<CustomLutSpec> GetCustomLuts()
        {
            lock (_customIndexLock)
            {
                string dir = GetCustomLutDirectory();
                if (!Directory.Exists(dir)) return Array.Empty<CustomLutSpec>();

                var list = ReadCustomIndexLocked();
                var valid = new List<CustomLutSpec>();
                bool changed = false;

                foreach (var item in list)
                {
                    if (string.IsNullOrWhiteSpace(item.Id) || string.IsNullOrWhiteSpace(item.FileName)) continue;
                    if (File.Exists(Path.Combine(dir, item.FileName)))
                    {
                        valid.Add(item);
                    }
                    else
                    {
                        changed = true;
                    }
                }

                // Pick up any manually dropped .cube files in custom dir
                var knownFiles = new HashSet<string>(valid.Select(v => v.FileName), StringComparer.OrdinalIgnoreCase);
                foreach (var file in Directory.EnumerateFiles(dir, "*.cube", SearchOption.TopDirectoryOnly))
                {
                    string fn = Path.GetFileName(file);
                    if (knownFiles.Contains(fn)) continue;
                    try
                    {
                        byte[] bytes = File.ReadAllBytes(file);
                        var cube = ParseAnyCube(bytes, out string? title);
                        string id = Path.GetFileNameWithoutExtension(fn);
                        var detectedSpace = DetectInputSpace(fn, title);
                        valid.Add(new CustomLutSpec
                        {
                            Id = id,
                            DisplayName = string.IsNullOrWhiteSpace(title) ? id : title,
                            FileName = fn,
                            InputSpace = detectedSpace,
                            GridSize = cube.Size
                        });
                        knownFiles.Add(fn);
                        changed = true;
                    }
                    catch { }
                }

                if (changed)
                {
                    WriteCustomIndexLocked(valid);
                }
                return valid.OrderBy(v => v.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
            }
        }

        public CustomLutSpec? TryGetCustomLutSpec(string? customLutId)
        {
            if (string.IsNullOrWhiteSpace(customLutId)) return null;
            return GetCustomLuts().FirstOrDefault(c => string.Equals(c.Id, customLutId, StringComparison.OrdinalIgnoreCase));
        }

        public async Task<IReadOnlyList<CustomLutSpec>> ImportCustomLutFilesAsync(IEnumerable<string> sourceFiles, CustomLutInputSpace? spaceOverride = null, CancellationToken ct = default)
        {
            var files = sourceFiles.Where(f => !string.IsNullOrWhiteSpace(f)).ToList();
            return await Task.Run(() =>
            {
                var imported = new List<CustomLutSpec>();
                foreach (var f in files)
                {
                    ct.ThrowIfCancellationRequested();
                    imported.Add(ImportCustomLutFile(f, spaceOverride));
                }
                return (IReadOnlyList<CustomLutSpec>)imported;
            }, ct);
        }

        public CustomLutSpec ImportCustomLutFile(string sourceFilePath, CustomLutInputSpace? spaceOverride = null)
        {
            if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
            {
                throw new FileNotFoundException("Selected LUT file was not found.", sourceFilePath);
            }

            var info = new FileInfo(sourceFilePath);
            if (info.Length > 32 * 1024 * 1024)
            {
                throw new InvalidDataException($"LUT file '{info.Name}' exceeds 32 MB limit.");
            }

            byte[] rawBytes = File.ReadAllBytes(sourceFilePath);
            LutCube3D cube;
            string? title = null;
            if (sourceFilePath.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || PngLutParser.LooksLikePng(rawBytes))
            {
                cube = PngLutParser.ParsePngLut(rawBytes);
                rawBytes = PngLutParser.SerializeCube(cube);
            }
            else if (sourceFilePath.EndsWith(".xmp", StringComparison.OrdinalIgnoreCase) || XmpLutParser.LooksLikeXmp(rawBytes))
            {
                cube = XmpLutParser.ParseXmpLut(rawBytes, out title);
                rawBytes = PngLutParser.SerializeCube(cube);
            }
            else
            {
                cube = ParseAnyCube(rawBytes, out title);
            }
            string baseName = Path.GetFileNameWithoutExtension(sourceFilePath);
            if (string.IsNullOrWhiteSpace(baseName)) baseName = "CustomLUT";
            string safeBase = SanitizeFileStem(baseName);
            var inputSpace = spaceOverride ?? DetectInputSpace(baseName, title);
            string displayName = !string.IsNullOrWhiteSpace(title) && !title.Equals("LUT", StringComparison.OrdinalIgnoreCase)
                ? title.Trim()
                : baseName.Replace('_', ' ').Replace('-', ' ').Trim();

            lock (_customIndexLock)
            {
                string dir = GetCustomLutDirectory();
                Directory.CreateDirectory(dir);
                var existing = ReadCustomIndexLocked();

                string id = safeBase;
                string fileName = $"{safeBase}.cube";
                int suffix = 2;
                while (existing.Any(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase) ||
                                         string.Equals(e.FileName, fileName, StringComparison.OrdinalIgnoreCase)))
                {
                    id = $"{safeBase}_{suffix}";
                    fileName = $"{safeBase}_{suffix}.cube";
                    suffix++;
                }

                string dest = Path.Combine(dir, fileName);
                File.WriteAllBytes(dest, rawBytes);

                var spec = new CustomLutSpec
                {
                    Id = id,
                    DisplayName = displayName,
                    FileName = fileName,
                    InputSpace = inputSpace,
                    GridSize = cube.Size
                };
                existing.Add(spec);
                WriteCustomIndexLocked(existing);
                _customLutCache[id] = cube;
                return spec;
            }
        }

        public void SetCustomLutInputSpace(string customLutId, CustomLutInputSpace inputSpace)
        {
            lock (_customIndexLock)
            {
                var list = ReadCustomIndexLocked();
                var item = list.FirstOrDefault(c => string.Equals(c.Id, customLutId, StringComparison.OrdinalIgnoreCase));
                if (item != null && item.InputSpace != inputSpace)
                {
                    item.InputSpace = inputSpace;
                    WriteCustomIndexLocked(list);
                }
            }
        }

        public bool DeleteCustomLut(string customLutId)
        {
            if (string.IsNullOrWhiteSpace(customLutId)) return false;
            lock (_customIndexLock)
            {
                var list = ReadCustomIndexLocked();
                var item = list.FirstOrDefault(c => string.Equals(c.Id, customLutId, StringComparison.OrdinalIgnoreCase));
                if (item == null) return false;

                list.Remove(item);
                WriteCustomIndexLocked(list);
                _customLutCache.TryRemove(customLutId, out _);

                string full = Path.Combine(GetCustomLutDirectory(), item.FileName);
                if (File.Exists(full))
                {
                    try { File.Delete(full); } catch { }
                }
                return true;
            }
        }

        public LutCube3D LoadCustomLut(string customLutId)
        {
            if (string.IsNullOrWhiteSpace(customLutId))
            {
                throw new ArgumentException("Custom LUT id cannot be empty.", nameof(customLutId));
            }
            if (_customLutCache.TryGetValue(customLutId, out var cached))
            {
                return cached;
            }

            var spec = TryGetCustomLutSpec(customLutId);
            if (spec == null)
            {
                throw new FileNotFoundException($"Custom LUT '{customLutId}' was not found.");
            }

            string path = Path.Combine(GetCustomLutDirectory(), spec.FileName);
            if (!File.Exists(path))
            {
                throw new FileNotFoundException($"Custom LUT file '{spec.FileName}' was not found.", path);
            }

            byte[] rawBytes = File.ReadAllBytes(path);
            var cube = ParseAnyCube(rawBytes, out _);
            _customLutCache[customLutId] = cube;
            _customInputSpaceCache[customLutId] = spec.InputSpace;
            return cube;
        }

        private List<CustomLutSpec> ReadCustomIndexLocked()
        {
            string idxPath = GetCustomIndexPath();
            if (!File.Exists(idxPath)) return new List<CustomLutSpec>();
            try
            {
                string json = File.ReadAllText(idxPath);
                return JsonSerializer.Deserialize<List<CustomLutSpec>>(json) ?? new List<CustomLutSpec>();
            }
            catch
            {
                return new List<CustomLutSpec>();
            }
        }

        private void WriteCustomIndexLocked(List<CustomLutSpec> list)
        {
            string dir = GetCustomLutDirectory();
            Directory.CreateDirectory(dir);
            string json = JsonSerializer.Serialize(list, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(GetCustomIndexPath(), json);
        }

        private static CustomLutInputSpace DetectInputSpace(string? fileName, string? title)
        {
            string combined = $"{fileName} {title}".ToLowerInvariant();
            if (combined.Contains("flog2") || combined.Contains("f-log2") || combined.Contains("f_log2") ||
                combined.Contains("fgamut") || combined.Contains("f-gamut") || combined.Contains("fujifilm") ||
                combined.Contains("flog") || combined.Contains("f-log"))
            {
                return CustomLutInputSpace.FLog2;
            }
            if (combined.Contains("log") || combined.Contains("cineon"))
            {
                return CustomLutInputSpace.StandardLog;
            }
            return CustomLutInputSpace.Rec709Srgb;
        }

        private static string SanitizeFileStem(string raw)
        {
            var chars = raw.Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_').ToArray();
            string cleaned = new string(chars).Trim('_');
            return string.IsNullOrWhiteSpace(cleaned) ? "CustomLUT" : cleaned;
        }

        public Task PrewarmAllInstalledLutsAsync(CancellationToken ct = default)
        {
            return Task.Run(() =>
            {
                foreach (var spec in OfficialSpecs)
                {
                    if (ct.IsCancellationRequested) return;
                    if (_lutCache.ContainsKey(spec.Id)) continue;
                    try
                    {
                        if (ResolveLutFilePath(spec.Id) != null)
                        {
                            LoadLut(spec.Id);
                        }
                    }
                    catch { }
                }
            }, ct);
        }

        public async Task<string> InstallFromZipOrFolderAsync(string sourcePath, CancellationToken ct = default)
        {
            return await Task.Run(() => InstallFromZipOrFolder(sourcePath, ct), ct);
        }

        public string InstallFromZipOrFolder(string sourcePath, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(sourcePath))
            {
                throw new ArgumentException("Source path cannot be empty.", nameof(sourcePath));
            }

            var verified = new Dictionary<string, byte[]>();

            if (Directory.Exists(sourcePath))
            {
                string rootFull = Path.GetFullPath(sourcePath);
                foreach (var spec in OfficialSpecs)
                {
                    ct.ThrowIfCancellationRequested();
                    string origFileName = Path.GetFileName(spec.ArchiveEntryPath);
                    var candidates = Directory.EnumerateFiles(rootFull, "*", SearchOption.AllDirectories)
                        .Where(p =>
                        {
                            string fn = Path.GetFileName(p);
                            return fn.Equals(origFileName, StringComparison.OrdinalIgnoreCase) ||
                                   fn.Equals(spec.FileName, StringComparison.OrdinalIgnoreCase);
                        })
                        .ToList();

                    byte[]? matchedBytes = null;
                    foreach (var cand in candidates)
                    {
                        var info = new FileInfo(cand);
                        if (info.Length > 16 * 1024 * 1024) continue;
                        byte[] data = File.ReadAllBytes(cand);
                        if (ComputeSha256Hex(data).Equals(spec.Sha256Hex, StringComparison.OrdinalIgnoreCase))
                        {
                            matchedBytes = data;
                            break;
                        }
                    }

                    if (matchedBytes == null)
                    {
                        throw new InvalidDataException(
                            $"Missing or modified official LUT for {spec.DisplayName}. Please select the unmodified GFX ETERNA 55 v1.10 archive or folder.");
                    }

                    verified[spec.FileName] = matchedBytes;
                }
            }
            else if (File.Exists(sourcePath))
            {
                using var archive = ZipFile.OpenRead(sourcePath);
                foreach (var spec in OfficialSpecs)
                {
                    ct.ThrowIfCancellationRequested();
                    string origFileName = Path.GetFileName(spec.ArchiveEntryPath);
                    var entry = archive.Entries.FirstOrDefault(e =>
                        e.FullName.Replace('\\', '/').Equals(spec.ArchiveEntryPath, StringComparison.OrdinalIgnoreCase))
                        ?? archive.Entries.FirstOrDefault(e =>
                            Path.GetFileName(e.FullName).Equals(origFileName, StringComparison.OrdinalIgnoreCase) ||
                            Path.GetFileName(e.FullName).Equals(spec.FileName, StringComparison.OrdinalIgnoreCase));

                    if (entry == null)
                    {
                        throw new InvalidDataException(
                            $"Incompatible archive: missing LUT for {spec.DisplayName}.");
                    }

                    if (entry.Length > 16 * 1024 * 1024)
                    {
                        throw new InvalidDataException($"LUT entry '{entry.Name}' exceeds maximum allowed size.");
                    }

                    using var stream = entry.Open();
                    using var ms = new MemoryStream();
                    stream.CopyTo(ms);
                    byte[] data = ms.ToArray();

                    if (!ComputeSha256Hex(data).Equals(spec.Sha256Hex, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException(
                            $"LUT '{entry.Name}' failed SHA-256 verification. Only unmodified GFX ETERNA 55 v1.10 LUTs are accepted.");
                    }

                    verified[spec.FileName] = data;
                }
            }
            else
            {
                throw new FileNotFoundException("Selected LUT archive or folder was not found.", sourcePath);
            }

            string targetDir = string.IsNullOrWhiteSpace(_customDirectoryOverride)
                ? GetPrimaryLutDirectory()
                : _customDirectoryOverride!;

            Directory.CreateDirectory(targetDir);

            foreach (var (fileName, bytes) in verified)
            {
                string destPath = Path.Combine(targetDir, fileName);
                string tempPath = destPath + $".tmp_{Guid.NewGuid():N}";
                try
                {
                    File.WriteAllBytes(tempPath, bytes);
                    File.Move(tempPath, destPath, overwrite: true);
                }
                finally
                {
                    if (File.Exists(tempPath))
                    {
                        try { File.Delete(tempPath); } catch { }
                    }
                }
            }

            _lutCache.Clear();
            return targetDir;
        }

        public static LutCube3D ParseCube(byte[] rawBytes)
        {
            var cube = ParseAnyCube(rawBytes, out _, requiredSize: 65);
            return cube;
        }

        public static LutCube3D ParseAnyCube(byte[] rawBytes, out string? title, int? requiredSize = null)
        {
            int size = 0;
            title = null;
            float domMinR = 0f, domMinG = 0f, domMinB = 0f;
            float domMaxR = 1f, domMaxG = 1f, domMaxB = 1f;
            var valuesList = new List<float>(33 * 33 * 33 * 3);

            ReadOnlySpan<byte> span = rawBytes;
            int pos = 0;

            while (pos < span.Length)
            {
                int nl = span.Slice(pos).IndexOf((byte)'\n');
                ReadOnlySpan<byte> line = nl >= 0 ? span.Slice(pos, nl) : span.Slice(pos);
                pos = nl >= 0 ? pos + nl + 1 : span.Length;

                int start = 0;
                int end = line.Length;
                while (start < end && line[start] <= (byte)' ') start++;
                while (end > start && line[end - 1] <= (byte)' ') end--;
                if (start >= end) continue;

                line = line.Slice(start, end - start);
                byte first = line[0];
                if (first == (byte)'#') continue;

                if ((first >= (byte)'0' && first <= (byte)'9') || first == (byte)'-' || first == (byte)'.' || first == (byte)'+')
                {
                    if (Utf8Parser.TryParse(line, out float r, out int c1))
                    {
                        var rest = line.Slice(c1);
                        int k = 0;
                        while (k < rest.Length && rest[k] <= (byte)' ') k++;
                        rest = rest.Slice(k);
                        if (Utf8Parser.TryParse(rest, out float g, out int c2))
                        {
                            rest = rest.Slice(c2);
                            k = 0;
                            while (k < rest.Length && rest[k] <= (byte)' ') k++;
                            rest = rest.Slice(k);
                            if (Utf8Parser.TryParse(rest, out float b, out _))
                            {
                                if (!float.IsFinite(r) || !float.IsFinite(g) || !float.IsFinite(b))
                                {
                                    throw new InvalidDataException("LUT contains non-finite values.");
                                }
                                valuesList.Add(r);
                                valuesList.Add(g);
                                valuesList.Add(b);
                            }
                        }
                    }
                    continue;
                }

                string header = System.Text.Encoding.UTF8.GetString(line);
                if (header.StartsWith("LUT_3D_SIZE", StringComparison.OrdinalIgnoreCase))
                {
                    var rest = header.AsSpan("LUT_3D_SIZE".Length).Trim();
                    if (int.TryParse(rest, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedSize))
                    {
                        size = parsedSize;
                    }
                }
                else if (header.StartsWith("TITLE", StringComparison.OrdinalIgnoreCase))
                {
                    string t = header.Substring("TITLE".Length).Trim().Trim('"');
                    if (!string.IsNullOrWhiteSpace(t)) title = t;
                }
                else if (header.StartsWith("DOMAIN_MIN", StringComparison.OrdinalIgnoreCase))
                {
                    ParseDomainTriple(header.Substring("DOMAIN_MIN".Length), ref domMinR, ref domMinG, ref domMinB);
                }
                else if (header.StartsWith("DOMAIN_MAX", StringComparison.OrdinalIgnoreCase))
                {
                    ParseDomainTriple(header.Substring("DOMAIN_MAX".Length), ref domMaxR, ref domMaxG, ref domMaxB);
                }
            }

            if (size < 2 || size > 256)
            {
                throw new InvalidDataException($"Unsupported LUT_3D_SIZE={size}.");
            }
            if (requiredSize.HasValue && size != requiredSize.Value)
            {
                throw new InvalidDataException($"Expected {requiredSize.Value}x{requiredSize.Value}x{requiredSize.Value} 3D LUT, got size={size}.");
            }

            int expectedFloats = size * size * size * 3;
            if (valuesList.Count != expectedFloats)
            {
                throw new InvalidDataException($"Expected {size}^3 ({expectedFloats / 3}) LUT entries, got {valuesList.Count / 3}.");
            }

            float[] values = valuesList.ToArray();
            float rangeR = domMaxR - domMinR;
            float rangeG = domMaxG - domMinG;
            float rangeB = domMaxB - domMinB;
            if (MathF.Abs(domMinR) > 1e-4f || MathF.Abs(domMinG) > 1e-4f || MathF.Abs(domMinB) > 1e-4f ||
                MathF.Abs(rangeR - 1f) > 1e-4f || MathF.Abs(rangeG - 1f) > 1e-4f || MathF.Abs(rangeB - 1f) > 1e-4f)
            {
                float invR = MathF.Abs(rangeR) > 1e-5f ? 1f / rangeR : 1f;
                float invG = MathF.Abs(rangeG) > 1e-5f ? 1f / rangeG : 1f;
                float invB = MathF.Abs(rangeB) > 1e-5f ? 1f / rangeB : 1f;
                for (int i = 0; i < values.Length; i += 3)
                {
                    values[i] = Math.Clamp((values[i] - domMinR) * invR, 0f, 1f);
                    values[i + 1] = Math.Clamp((values[i + 1] - domMinG) * invG, 0f, 1f);
                    values[i + 2] = Math.Clamp((values[i + 2] - domMinB) * invB, 0f, 1f);
                }
            }

            return new LutCube3D(size, values);
        }

        private static void ParseDomainTriple(string raw, ref float r, ref float g, ref float b)
        {
            var parts = raw.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 3 &&
                float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float pr) &&
                float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float pg) &&
                float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float pb))
            {
                r = pr; g = pg; b = pb;
            }
        }

        private static string ComputeSha256Hex(byte[] data)
        {
            byte[] hash = SHA256.HashData(data);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }
    }
}

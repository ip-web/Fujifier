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
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// S-L3: the bundled lensfun database. The app ships one deflate ZIP
    /// of the snapshot's XML plus its manifest and licence; this service
    /// verifies the ZIP's SHA-256 against the manifest, extracts it once
    /// to an application-data directory versioned by upstream commit, and
    /// hands that directory to the native lens database. There is no
    /// download path: the database refresh is a build-time script.
    /// </summary>
    public static class LensfunDataService
    {
                private const string ReadyName = ".ready";

        private static readonly object Gate = new();
        private static string? _directory;

        public sealed record Snapshot(
            string Commit,
            string CommitDate,
            string AssetSha256,
            int Files,
            int Cameras,
            int Lenses,
            int Mounts);

        public static string? Directory
        {
            get
            {
                lock (Gate) return _directory;
            }
        }

        /// <summary>The folder Adobe `.lcp` profiles are listed from, or
        /// null when the snapshot is not installed.</summary>
        public static string? ProfileDirectory
        {
            get
            {
                string? root = Directory;
                return root == null ? null : Path.Combine(Path.GetDirectoryName(root)!, "profiles");
            }
        }

        public static Snapshot? ReadManifest()
        {
            try
            {
                using Stream stream = OpenEmbedded("Fujifier.Lensfun.LENSFUN_SNAPSHOT.json");
                using var document = JsonDocument.Parse(stream);
                JsonElement root = document.RootElement;
                return new Snapshot(
                    root.GetProperty("commit").GetString() ?? string.Empty,
                    root.GetProperty("commit_date").GetString() ?? string.Empty,
                    root.GetProperty("asset_sha256").GetString() ?? string.Empty,
                    root.GetProperty("files").GetInt32(),
                    root.GetProperty("cameras").GetInt32(),
                    root.GetProperty("lenses").GetInt32(),
                    root.GetProperty("mounts").GetInt32());
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[LensfunData] manifest: {ex.Message}");
                return null;
            }
        }

        /// <summary>Extracts and verifies the snapshot on first use, or
        /// when its hash differs from the installed copy. Returns the
        /// XML directory, or null when no verified snapshot is available.</summary>
        public static string? EnsureInstalled()
        {
            lock (Gate)
            {
                if (_directory != null) return _directory;
                try
                {
                    Snapshot? manifest = ReadManifest();
                    if (manifest == null || manifest.Files <= 0) return null;
                    byte[] zip = ReadAsset("version_2.zip");
                    string hash = Convert.ToHexString(SHA256.HashData(zip)).ToLowerInvariant();
                    if (!string.Equals(hash, manifest.AssetSha256, StringComparison.OrdinalIgnoreCase))
                    {
                        Debug.WriteLine(
                            $"[LensfunData] version_2.zip is {hash}, manifest says {manifest.AssetSha256}");
                        return null;
                    }

                    string root = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "Fujifier", "lensfun");
                    string target = Path.Combine(root, $"version_2-{manifest.Commit[..12]}");
                    if (IsInstalled(target, hash))
                    {
                        _directory = target;
                        return target;
                    }

                    string part = target + ".part";
                    DeleteTree(part);
                    System.IO.Directory.CreateDirectory(part);
                    int files = 0;
                    using (var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read))
                    {
                        foreach (ZipArchiveEntry entry in archive.Entries)
                        {
                            if (!entry.Name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)) continue;
                            string name = Path.GetFileName(entry.FullName);
                            string destination = Path.Combine(part, name);
                            if (!destination.StartsWith(part + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                                throw new InvalidDataException($"lensfun entry escapes the folder: {entry.FullName}");
                            entry.ExtractToFile(destination, overwrite: true);
                            files++;
                        }
                    }
                    if (files != manifest.Files)
                        throw new InvalidDataException(
                            $"lensfun snapshot has {files} files, manifest says {manifest.Files}");

                    File.WriteAllBytes(Path.Combine(part, "CC-BY-SA-3.0.txt"), ReadAsset("CC-BY-SA-3.0.txt"));
                    File.WriteAllBytes(Path.Combine(part, "LENSFUN_SNAPSHOT.json"), ReadAsset("LENSFUN_SNAPSHOT.json"));
                    File.WriteAllText(Path.Combine(part, ReadyName), hash);

                    DeleteTree(target);
                    System.IO.Directory.Move(part, target);
                    _directory = target;
                    Debug.WriteLine($"[LensfunData] installed {files} files at {target}");
                    return target;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[LensfunData] install failed: {ex.Message}");
                    return null;
                }
            }
        }

        private static bool IsInstalled(string directory, string hash)
        {
            try
            {
                string ready = Path.Combine(directory, ReadyName);
                if (!File.Exists(ready)) return false;
                return string.Equals(File.ReadAllText(ready).Trim(), hash, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static byte[] ReadAsset(string name)
        {
            using Stream stream = OpenEmbedded("Fujifier.Lensfun." + name);
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            return memory.ToArray();
        }

        private static Stream OpenEmbedded(string name)
        {
            return typeof(LensfunDataService).Assembly.GetManifestResourceStream(name)
                ?? throw new FileNotFoundException("missing embedded lensfun asset", name);
        }

        private static void DeleteTree(string directory)
        {
            try
            {
                if (System.IO.Directory.Exists(directory))
                    System.IO.Directory.Delete(directory, recursive: true);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[LensfunData] delete {directory}: {ex.Message}");
            }
        }
    }
}
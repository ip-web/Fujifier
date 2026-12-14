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
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace Fujify.Services.Camera.Spektrafilm
{
    /// <summary>
    /// Loads the Spektrafilm manifest and gzip-compressed spectral models from the
    /// embedded assembly resources, so every device head installs the engine from
    /// the assembly without a repository checkout. The repository path under
    /// native/vendor/spektrafilm/assets is only a source-checkout fallback.
    /// Mirrors the upstream runtime's integrity checks (compressed SHA-256 and
    /// exact uncompressed length, SpektrafilmRuntime.kt).
    /// </summary>
    internal static class SpektrafilmAssets
    {
        private const string ManifestResource = "Fujifier.Spektrafilm.manifest.json";
        private const string ModelPrefix = "Fujifier.Spektrafilm.model.";
        private const int MaxModelBytes = 64 * 1024 * 1024;

        private static readonly Lazy<string?> RepoAssetsDirectory = new(FindRepoAssetsDirectory);

        public static bool TryLoadManifest(out SpektrafilmManifest? manifest, out string? error)
        {
            manifest = null;
            try
            {
                using Stream? stream = OpenAsset("manifest.json");
                if (stream == null)
                {
                    error = "The Spektrafilm manifest was not found (embedded resource or vendored assets).";
                    return false;
                }
                using var reader = new StreamReader(stream);
                manifest = JsonSerializer.Deserialize<SpektrafilmManifest>(reader.ReadToEnd());
                if (manifest == null || manifest.LutSize <= 0 || manifest.Shared.Path.Length == 0)
                {
                    manifest = null;
                    error = "The Spektrafilm manifest is empty or malformed.";
                    return false;
                }
                error = null;
                return true;
            }
            catch (Exception exception)
            {
                error = $"The Spektrafilm manifest could not be read: {exception.Message}";
                return false;
            }
        }

        /// <summary>
        /// Reads, verifies and decompresses one model to its raw .spkm bytes.
        /// The manifest hash covers the gzip payload, not the inflated bytes.
        /// </summary>
        public static bool TryLoadModel(SpektrafilmModelEntry entry, out byte[]? data, out string? error)
        {
            data = null;
            if (entry.CompressedBytes is <= 0 or > MaxModelBytes ||
                entry.UncompressedBytes is <= 0 or > MaxModelBytes)
            {
                error = $"The Spektrafilm model '{entry.Path}' declares an invalid byte count.";
                return false;
            }
            try
            {
                using Stream? stream = OpenModel(entry.Path);
                if (stream == null)
                {
                    error = $"The Spektrafilm model '{entry.Path}' was not found.";
                    return false;
                }
                using var compressed = new MemoryStream();
                stream.CopyTo(compressed);
                byte[] payload = compressed.ToArray();
                if (payload.Length != entry.CompressedBytes)
                {
                    error = $"The Spektrafilm model '{entry.Path}' is {payload.Length} bytes, expected {entry.CompressedBytes}.";
                    return false;
                }
                string hash = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
                if (!string.Equals(hash, entry.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    error = $"The Spektrafilm model '{entry.Path}' failed its checksum.";
                    return false;
                }

                using var gzip = new GZipStream(new MemoryStream(payload), CompressionMode.Decompress);
                var output = new byte[entry.UncompressedBytes];
                int offset = 0;
                while (offset < output.Length)
                {
                    int read = gzip.Read(output, offset, output.Length - offset);
                    if (read <= 0)
                    {
                        error = $"The Spektrafilm model '{entry.Path}' is truncated.";
                        return false;
                    }
                    offset += read;
                }
                if (gzip.ReadByte() != -1)
                {
                    error = $"The Spektrafilm model '{entry.Path}' exceeds its declared length.";
                    return false;
                }
                data = output;
                error = null;
                return true;
            }
            catch (Exception exception)
            {
                error = $"The Spektrafilm model '{entry.Path}' could not be read: {exception.Message}";
                return false;
            }
        }

        private static Stream? OpenAsset(string relativePath)
        {
            Assembly assembly = typeof(SpektrafilmAssets).Assembly;
            if (relativePath == "manifest.json")
            {
                Stream? embedded = assembly.GetManifestResourceStream(ManifestResource);
                if (embedded != null) return embedded;
            }
            string? directory = RepoAssetsDirectory.Value;
            if (directory == null) return null;
            string file = System.IO.Path.Combine(directory, relativePath);
            return File.Exists(file) ? File.OpenRead(file) : null;
        }

        private static Stream? OpenModel(string relativePath)
        {
            Assembly assembly = typeof(SpektrafilmAssets).Assembly;
            string name = ModelPrefix + System.IO.Path.GetFileName(relativePath);
            Stream? embedded = assembly.GetManifestResourceStream(name);
            if (embedded != null) return embedded;
            string? directory = RepoAssetsDirectory.Value;
            if (directory == null) return null;
            string file = System.IO.Path.Combine(directory, relativePath);
            return File.Exists(file) ? File.OpenRead(file) : null;
        }

        private static string? FindRepoAssetsDirectory()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null)
            {
                string candidate = System.IO.Path.Combine(
                    directory.FullName, "native", "vendor", "spektrafilm", "assets");
                if (File.Exists(System.IO.Path.Combine(candidate, "manifest.json")))
                {
                    return candidate;
                }
                directory = directory.Parent;
            }
            return null;
        }

        /// <summary>The vendored film and print ids, sorted for stable enumeration.</summary>
        public static string[] FilmIds(SpektrafilmManifest manifest) =>
            manifest.Films.Keys.OrderBy(id => id, StringComparer.Ordinal).ToArray();

        public static string[] PrintIds(SpektrafilmManifest manifest) =>
            manifest.Prints.Keys.OrderBy(id => id, StringComparer.Ordinal).ToArray();
    }
}

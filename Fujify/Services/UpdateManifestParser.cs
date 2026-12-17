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
using System.Text.Json;
using Fujify.Models;

namespace Fujify.Services
{
    /// <summary>
    /// Strict parser for the own-domain update manifest. Anything ambiguous or
    /// incomplete is rejected instead of being filled in with a default: a
    /// manifest that cannot be fully trusted must not produce an installable
    /// asset.
    /// </summary>
    public static class UpdateManifestParser
    {
        public const int MaxTitleLength = 256;
        public const int MaxReleaseNotesLength = 16 * 1024;

        public static UpdateManifest Parse(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                throw new UpdateTrustException("The update manifest is empty.");
            }

            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(json);
            }
            catch (JsonException ex)
            {
                throw new UpdateTrustException("The update manifest is not valid JSON.", ex);
            }

            using (document)
            {
                JsonElement root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    throw new UpdateTrustException("The update manifest root must be a JSON object.");
                }

                int schema = GetRequiredInt32(root, "schema");
                if (schema != UpdateManifest.CurrentSchema)
                {
                    throw new UpdateTrustException($"Unsupported update manifest schema '{schema}'.");
                }

                string tag = GetRequiredString(root, "tag", 128);
                string versionText = GetRequiredString(root, "version", 64);
                Version? tagVersion = UpdateService.ParseVersion(tag);
                Version? declaredVersion = UpdateService.ParseVersion(versionText);
                if (tagVersion == null || declaredVersion == null || tagVersion != declaredVersion)
                {
                    throw new UpdateTrustException(
                        $"The update manifest version '{versionText}' does not match its tag '{tag}'.");
                }

                string releaseUrl = GetRequiredString(root, "release_url", 2048);
                if (!Uri.TryCreate(releaseUrl, UriKind.Absolute, out Uri? releaseUri) ||
                    !UpdateTrustPolicy.IsAllowedReleasePageUri(releaseUri))
                {
                    throw new UpdateTrustException(
                        "The update manifest release_url must be an HTTPS URL on an allowed host.");
                }

                string title = GetOptionalString(root, "title", MaxTitleLength) ?? tag;
                string notes = GetOptionalString(root, "release_notes", MaxReleaseNotesLength) ?? string.Empty;

                DateTime? publishedAt = null;
                if (root.TryGetProperty("published_at", out JsonElement publishedProp) &&
                    publishedProp.ValueKind != JsonValueKind.Null)
                {
                    if (publishedProp.ValueKind != JsonValueKind.String ||
                        !publishedProp.TryGetDateTime(out DateTime published))
                    {
                        throw new UpdateTrustException("The update manifest published_at is not a valid timestamp.");
                    }
                    publishedAt = published;
                }

                if (!root.TryGetProperty("assets", out JsonElement assetsProp) ||
                    assetsProp.ValueKind != JsonValueKind.Array)
                {
                    throw new UpdateTrustException("The update manifest has no assets array.");
                }

                var manifest = new UpdateManifest
                {
                    Schema = schema,
                    TagName = tag,
                    Version = declaredVersion,
                    Title = title,
                    ReleaseNotes = notes,
                    ReleaseUrl = releaseUrl,
                    PublishedAt = publishedAt
                };

                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (JsonElement assetElement in assetsProp.EnumerateArray())
                {
                    if (assetElement.ValueKind != JsonValueKind.Object)
                    {
                        throw new UpdateTrustException("Every update manifest asset must be a JSON object.");
                    }

                    string name = GetRequiredString(assetElement, "name", 255);
                    if (!IsSafeFileName(name))
                    {
                        throw new UpdateTrustException(
                            $"The update manifest asset name '{name}' is not a safe file name.");
                    }
                    if (!names.Add(name))
                    {
                        throw new UpdateTrustException(
                            $"The update manifest contains duplicate asset name '{name}'.");
                    }

                    string url = GetRequiredString(assetElement, "url", 2048);
                    if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? assetUri) ||
                        !UpdateTrustPolicy.IsAllowedDownloadUri(assetUri))
                    {
                        throw new UpdateTrustException(
                            $"The update manifest asset '{name}' must use an HTTPS URL on an allowed host.");
                    }

                    long size = GetRequiredInt64(assetElement, "size");
                    if (size <= 0 || size > UpdateTrustPolicy.MaxDownloadBytes)
                    {
                        throw new UpdateTrustException(
                            $"The update manifest asset '{name}' has an invalid size.");
                    }

                    string digestText = GetRequiredString(assetElement, "sha256", 80);
                    string? digest = NormalizeSha256(digestText);
                    if (digest == null)
                    {
                        throw new UpdateTrustException(
                            $"The update manifest asset '{name}' has a malformed SHA-256 digest.");
                    }

                    manifest.Assets.Add(new UpdateAsset
                    {
                        Name = name,
                        DownloadUrl = url,
                        Size = size,
                        ContentType = GetOptionalString(assetElement, "content_type", 128) ?? string.Empty,
                        Sha256Digest = digest
                    });
                }

                if (manifest.Assets.Count == 0)
                {
                    throw new UpdateTrustException("The update manifest contains no assets.");
                }

                return manifest;
            }
        }

        /// <summary>
        /// Accepts a bare 64-character hex digest or the <c>sha256:</c>-prefixed
        /// form used by package registries, and returns lowercase hex.
        /// </summary>
        public static string? NormalizeSha256(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;

            string clean = raw.Trim();
            if (clean.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            {
                clean = clean.Substring("sha256:".Length);
            }
            if (clean.Length != 64) return null;

            foreach (char c in clean)
            {
                if (!Uri.IsHexDigit(c)) return null;
            }
            return clean.ToLowerInvariant();
        }

        /// <summary>
        /// A download file name must be a single path segment that is legal on
        /// every supported platform, so the manifest cannot escape the
        /// per-download staging directory.
        /// </summary>
        public static bool IsSafeFileName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > 255) return false;
            if (name == "." || name == "..") return false;
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
            if (name.IndexOf('/') >= 0 || name.IndexOf('\\') >= 0) return false;

            foreach (char c in name)
            {
                if (char.IsControl(c)) return false;
            }

            if (name.EndsWith('.') || name.EndsWith(' ')) return false;

            // Windows reserves device names before the first dot ("CON.txt" is
            // as invalid as "CON"), so check the leading segment.
            string stem = name.Split('.')[0];
            switch (stem.ToUpperInvariant())
            {
                case "CON":
                case "PRN":
                case "AUX":
                case "NUL":
                case "COM1":
                case "COM2":
                case "COM3":
                case "COM4":
                case "COM5":
                case "COM6":
                case "COM7":
                case "COM8":
                case "COM9":
                case "LPT1":
                case "LPT2":
                case "LPT3":
                case "LPT4":
                case "LPT5":
                case "LPT6":
                case "LPT7":
                case "LPT8":
                case "LPT9":
                    return false;
                default:
                    return true;
            }
        }

        private static string GetRequiredString(JsonElement element, string propertyName, int maxLength)
        {
            if (!element.TryGetProperty(propertyName, out JsonElement property) ||
                property.ValueKind != JsonValueKind.String)
            {
                throw new UpdateTrustException($"The update manifest is missing string '{propertyName}'.");
            }

            string? value = property.GetString();
            if (string.IsNullOrWhiteSpace(value) || value.Length > maxLength)
            {
                throw new UpdateTrustException($"The update manifest field '{propertyName}' is invalid.");
            }
            return value;
        }

        private static string? GetOptionalString(JsonElement element, string propertyName, int maxLength)
        {
            if (!element.TryGetProperty(propertyName, out JsonElement property) ||
                property.ValueKind == JsonValueKind.Null)
            {
                return null;
            }
            if (property.ValueKind != JsonValueKind.String)
            {
                throw new UpdateTrustException($"The update manifest field '{propertyName}' must be a string.");
            }

            string? value = property.GetString();
            if (value != null && value.Length > maxLength)
            {
                throw new UpdateTrustException($"The update manifest field '{propertyName}' is too long.");
            }
            return value;
        }

        private static int GetRequiredInt32(JsonElement element, string propertyName)
        {
            if (!element.TryGetProperty(propertyName, out JsonElement property) ||
                property.ValueKind != JsonValueKind.Number ||
                !property.TryGetInt32(out int value))
            {
                throw new UpdateTrustException($"The update manifest is missing integer '{propertyName}'.");
            }
            return value;
        }

        private static long GetRequiredInt64(JsonElement element, string propertyName)
        {
            if (!element.TryGetProperty(propertyName, out JsonElement property) ||
                property.ValueKind != JsonValueKind.Number ||
                !property.TryGetInt64(out long value))
            {
                throw new UpdateTrustException($"The update manifest is missing integer '{propertyName}'.");
            }
            return value;
        }
    }
}

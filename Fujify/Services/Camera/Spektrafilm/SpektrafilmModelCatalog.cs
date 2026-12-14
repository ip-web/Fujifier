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

using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Fujify.Services.Camera.Spektrafilm
{
    /// <summary>
    /// The vendored Spektrafilm asset manifest (assets/manifest.json, schema 4).
    /// Only the fields the generate path needs are mapped; the upstream commit,
    /// colour space and input scale feed the native cache keys. The spectral
    /// profiles are CC BY-SA 4.0 (see native/vendor/spektrafilm/assets/license).
    /// </summary>
    internal sealed class SpektrafilmManifest
    {
        [JsonPropertyName("schemaVersion")] public int SchemaVersion { get; set; }
        [JsonPropertyName("upstreamCommit")] public string UpstreamCommit { get; set; } = string.Empty;
        [JsonPropertyName("runtimeAlgorithm")] public string RuntimeAlgorithm { get; set; } = string.Empty;
        [JsonPropertyName("inputColorSpace")] public string InputColorSpace { get; set; } = string.Empty;
        [JsonPropertyName("outputColorSpace")] public string OutputColorSpace { get; set; } = string.Empty;
        [JsonPropertyName("inputScale")] public double InputScale { get; set; }
        [JsonPropertyName("printInputScale")] public double PrintInputScale { get; set; }
        [JsonPropertyName("lutSize")] public int LutSize { get; set; }
        [JsonPropertyName("shared")] public SpektrafilmModelEntry Shared { get; set; } = new();
        [JsonPropertyName("films")] public Dictionary<string, SpektrafilmFilmEntry> Films { get; set; } = new();
        [JsonPropertyName("prints")] public Dictionary<string, SpektrafilmPrintEntry> Prints { get; set; } = new();
    }

    /// <summary>One gzip-compressed, named-packed little-endian spectral model.</summary>
    internal class SpektrafilmModelEntry
    {
        [JsonPropertyName("path")] public string Path { get; set; } = string.Empty;
        [JsonPropertyName("sha256")] public string Sha256 { get; set; } = string.Empty;
        [JsonPropertyName("bytes")] public int CompressedBytes { get; set; }
        [JsonPropertyName("uncompressedBytes")] public int UncompressedBytes { get; set; }
    }

    internal sealed class SpektrafilmFilmEntry
    {
        [JsonPropertyName("type")] public string Type { get; set; } = string.Empty;
        [JsonPropertyName("model")] public SpektrafilmModelEntry Model { get; set; } = new();
    }

    internal sealed class SpektrafilmPrintEntry
    {
        [JsonPropertyName("viewingIlluminant")] public string ViewingIlluminant { get; set; } = string.Empty;
        [JsonPropertyName("model")] public SpektrafilmModelEntry Model { get; set; } = new();
    }
}

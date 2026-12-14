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
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Fujify.Services.Camera.Spektrafilm
{
    /// <summary>
    /// SHA-256 keys for the native model cache and the local table cache, derived
    /// from the upstream handshake (SpektrafilmRuntime.kt, schema4: algorithm,
    /// upstream commit, colour space, lattice size, input scales). The keys only
    /// need to be stable and unique locally; no cache file is shared upstream.
    /// </summary>
    internal static class SpektrafilmModelKeys
    {
        public static string Shared(SpektrafilmManifest manifest)
        {
            string context = string.Format(
                CultureInfo.InvariantCulture,
                "schema4:{0}:{1}:{2}:{3}:{4}:{5}",
                manifest.RuntimeAlgorithm,
                manifest.UpstreamCommit,
                string.IsNullOrEmpty(manifest.InputColorSpace) ? "ProPhoto RGB" : manifest.InputColorSpace,
                manifest.LutSize,
                manifest.InputScale,
                manifest.PrintInputScale);
            return Digest($"{context}:shared:{manifest.Shared.Sha256}");
        }

        public static string ModelFilm(string sharedKey, SpektrafilmModelEntry film, bool positive) =>
            Digest($"{sharedKey}:film:{film.Sha256}:positive={(positive ? "true" : "false")}");

        public static string FilmStage(string modelFilmKey, bool directScan) =>
            Digest($"{modelFilmKey}:film-stage{(directScan ? ":direct-scan" : string.Empty)}");

        public static string PrintStage(string modelFilmKey, string paperId, SpektrafilmModelEntry paper) =>
            Digest($"{modelFilmKey}:print-stage:{paperId}:{paper.Sha256}");

        private static string Digest(string value) =>
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    }
}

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

using System.Globalization;
using System.Linq;

namespace Fujify.Services.Camera.Spektrafilm
{
    /// <summary>
    /// The three flat option arrays spektra_generate consumes. The defaults
    /// reproduce the upstream Photon Camera tuning defaults
    /// (SpektrafilmRuntime.kt / SpectralFilmTuning.kt, Apache-2.0 tree
    /// pin v1.29.2.3): stock DIR development, Cam16 output gamut, CMY dye
    /// orders, no scan correction, no print chemistry.
    /// </summary>
    internal sealed record SpektrafilmOptions(
        float[] FilmOptions,
        float[] PrintOptions,
        float[] ScanOptions,
        int FilmDyeOrder,
        int PaperDyeOrder)
    {
        public const int FilmOptionCount = 25;
        public const int PrintOptionCount = 15;
        public const int ScanOptionCount = 11;

        /// <summary>A fresh default instance; the arrays are never shared.</summary>
        public static SpektrafilmOptions CreateDefault() => new(
            new[]
            {
                0f, 1f, 1f, 1f, 1f, 1f, 1f, 0f, 0f, 1f, 0f, 0f, 0f, 1f, 6f,
                0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f
            },
            new[]
            {
                1f, 0f, 1f, 0f, 0f, 0f, 0f, 0f, 1f, 1f, 1f, 1f, 1f, 1f, 0f
            },
            new[]
            {
                0f, 0.98f, 0f, 0.01f, 0f, 0f, 1f, 6f, 0.03f, 0.03f, 0.03f
            },
            FilmDyeOrder: 0,
            PaperDyeOrder: 0);

        /// <summary>Stable cache identity of the option arrays (local to this app).</summary>
        public string CacheKey()
        {
            static string Join(float[] values) =>
                string.Join(",", values.Select(v => v.ToString("R", CultureInfo.InvariantCulture)));
            return Join(FilmOptions) + "|" + Join(PrintOptions) + "|" + Join(ScanOptions) +
                   "|" + FilmDyeOrder.ToString(CultureInfo.InvariantCulture) +
                   "|" + PaperDyeOrder.ToString(CultureInfo.InvariantCulture);
        }
    }
}

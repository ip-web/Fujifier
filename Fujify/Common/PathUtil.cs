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

namespace Fujify.Common
{
    /// <summary>
    /// Filesystem path identity. Windows and the default APFS volumes are
    /// case-insensitive; Linux is case-sensitive, where <c>/Photos/IMG.DNG</c>
    /// and <c>/photos/IMG.DNG</c> are two different files. Comparing every
    /// path with <see cref="StringComparison.OrdinalIgnoreCase"/> made the
    /// pipeline move or trash the wrong file on those systems.
    /// </summary>
    public static class PathUtil
    {
        /// <summary>Test-only override; null means "derive from the OS".</summary>
        internal static bool? CaseSensitivityOverride { get; set; }

        public static bool IsCaseSensitiveFileSystem =>
            CaseSensitivityOverride ?? OperatingSystem.IsLinux();

        public static StringComparison PathComparison =>
            IsCaseSensitiveFileSystem ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

        /// <summary>The same identity for sets and dictionaries of paths.</summary>
        public static StringComparer PathComparer =>
            IsCaseSensitiveFileSystem ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

        /// <summary>
        /// True when both paths name the same file on this platform. Empty and
        /// relative inputs fall back to a plain comparison so a missing output
        /// directory never throws.
        /// </summary>
        public static bool PathEquals(string? a, string? b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b))
            {
                return string.Equals(a, b, StringComparison.Ordinal);
            }

            return string.Equals(Normalize(a), Normalize(b), PathComparison);
        }

        private static string Normalize(string path)
        {
            try
            {
                return Path.GetFullPath(path);
            }
            catch
            {
                return path;
            }
        }
    }
}

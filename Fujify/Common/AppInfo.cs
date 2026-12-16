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

namespace Fujify.Common
{
    /// <summary>
    /// The application version shown by the About views. It comes from the
    /// assembly, which <c>Fujify.csproj</c> (the release source of truth)
    /// stamps, so a version bump needs no second edit in AXAML.
    /// </summary>
    public static class AppInfo
    {
        private static readonly Version FallbackVersion = new(0, 0, 0);

        public static Version Version { get; } = ResolveVersion();

        public static string VersionString => $"{Version.Major}.{Version.Minor}.{Version.Build}";

        public static string VersionText => $"Version {VersionString} (Cross-Platform)";

        private static Version ResolveVersion()
        {
            var asmVersion = typeof(AppInfo).Assembly.GetName().Version;
            return asmVersion != null
                ? new Version(asmVersion.Major, asmVersion.Minor, Math.Max(0, asmVersion.Build))
                : FallbackVersion;
        }
    }
}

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
using Fujify.Common;
using Xunit;

namespace Fujify.Tests
{
    [Trait("Category", "Fast")]
    public class AppInfoTests
    {
        [Fact]
        public void AppInfo_VersionMatchesTheAssemblyVersion()
        {
            var asmVersion = typeof(AppInfo).Assembly.GetName().Version;
            Assert.NotNull(asmVersion);
            int build = Math.Max(0, asmVersion!.Build);
            Assert.Equal(new Version(asmVersion.Major, asmVersion.Minor, build), AppInfo.Version);
            Assert.Equal($"{asmVersion.Major}.{asmVersion.Minor}.{build}", AppInfo.VersionString);
        }

        [Fact]
        public void AppInfo_VersionTextIsTheAboutLine()
        {
            Assert.Matches(@"^Version \d+\.\d+\.\d+ \(Cross-Platform\)$", AppInfo.VersionText);
        }
    }
}

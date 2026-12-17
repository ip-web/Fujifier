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

using System.IO;
using Fujify.Common;
using Xunit;

namespace Fujify.Tests
{
    [Trait("Category", "Fast")]
    public class DrivePerformanceHelperTests
    {
        [Fact]
        public void FindMountDeviceForPath_UsesTheLongestMatchingMountPoint()
        {
            string[] mountInfo =
            [
                "23 1 8:0 / / rw,relatime - ext4 /dev/sda2 rw",
                "24 23 0:44 / /home rw,relatime - fuse.sshfs host:/ rw",
                "25 23 8:17 / /mnt/photos rw,relatime - xfs /dev/sdb1 rw"
            ];

            Assert.Equal("8:17", DrivePerformanceHelper.FindMountDeviceForPath("/mnt/photos/2026/a.raw", mountInfo));
            Assert.Equal("0:44", DrivePerformanceHelper.FindMountDeviceForPath("/home/user/a.raw", mountInfo));
            Assert.Equal("8:0", DrivePerformanceHelper.FindMountDeviceForPath("/var/tmp/a.raw", mountInfo));

            // A sibling directory sharing the prefix must not be treated as inside the mount.
            Assert.Equal("8:0", DrivePerformanceHelper.FindMountDeviceForPath("/mnt/photos2/a.raw", mountInfo));
        }

        [Fact]
        public void FindMountDeviceForPath_UnescapesSpacesInMountPoints()
        {
            string[] mountInfo =
            [
                "30 1 8:33 / /media/My\\040Disk rw,relatime - ext4 /dev/sdc1 rw"
            ];

            Assert.Equal("8:33", DrivePerformanceHelper.FindMountDeviceForPath("/media/My Disk/DCIM/a.raw", mountInfo));
        }

        [Fact]
        public void IsRemovableOrSlowDrive_OnLinux_UsesTheDiskBackingTheFilePath_NotTheVolumeRoot()
        {
            string[] mountInfo =
            [
                "23 1 8:0 / / rw,relatime - ext4 /dev/root rw",
                "25 23 8:17 / /mnt/hdd rw,relatime - xfs /dev/sdb1 rw"
            ];

            // The HDD is the only rotational disk.
            bool Probe(string path) =>
                DrivePerformanceHelper.FindMountDeviceForPath(path, mountInfo) == "8:17";

            string fullPath = "/mnt/hdd/photos/a.raw";
            const string root = "/"; // what Path.GetPathRoot returns on Linux, for every path

            Assert.True(DrivePerformanceHelper.IsRemovableOrSlowDrive(
                DriveType.Fixed, isWindows: false, isLinux: true, fullPath, root,
                hasSeekPenalty: _ => false, isRotational: Probe));

            // Passing the volume root instead of the file would silently report the SSD system disk.
            Assert.False(DrivePerformanceHelper.IsRemovableOrSlowDrive(
                DriveType.Fixed, isWindows: false, isLinux: true, root, root,
                hasSeekPenalty: _ => false, isRotational: Probe));
        }

        [Fact]
        public void FindMountDeviceForPath_ReturnsNullWhenNothingMatches()
        {
            Assert.Null(DrivePerformanceHelper.FindMountDeviceForPath("/data/a.raw", []));
            Assert.Null(DrivePerformanceHelper.FindMountDeviceForPath("/data/a.raw", ["malformed line"]));
        }
    }
}

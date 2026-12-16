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
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Fujify.Common
{
    /// <summary>
    /// Utility to detect storage media characteristics (SD Card / Removable media,
    /// mechanical HDD, network share vs NVMe/SSD) and compute optimal I/O concurrency.
    /// </summary>
    public static class DrivePerformanceHelper
    {
        private const uint FILE_SHARE_READ = 1;
        private const uint FILE_SHARE_WRITE = 2;
        private const uint FILE_SHARE_DELETE = 4;
        private const uint OPEN_EXISTING = 3;
        private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;

        [StructLayout(LayoutKind.Sequential)]
        private struct STORAGE_PROPERTY_QUERY
        {
            public uint PropertyId;
            public uint QueryType;
            public byte AdditionalParameters;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DEVICE_SEEK_PENALTY_DESCRIPTOR
        {
            public uint Version;
            public uint Size;
            [MarshalAs(UnmanagedType.I1)]
            public bool IncursSeekPenalty;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern IntPtr CreateFile(
            string lpFileName,
            uint dwDesiredAccess,
            uint dwShareMode,
            IntPtr lpSecurityAttributes,
            uint dwCreationDisposition,
            uint dwFlagsAndAttributes,
            IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(
            IntPtr hDevice,
            uint dwIoControlCode,
            ref STORAGE_PROPERTY_QUERY lpInBuffer,
            uint nInBufferSize,
            out DEVICE_SEEK_PENALTY_DESCRIPTOR lpOutBuffer,
            uint nOutBufferSize,
            out uint lpBytesReturned,
            IntPtr lpOverlapped);

        /// <summary>
        /// Returns true if the path resides on an SD card, USB flash drive, external rotational HDD,
        /// or network volume where high concurrency causes head thrashing or bus saturation.
        /// </summary>
        public static bool IsRemovableOrSlowDrive(string? filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return false;

            try
            {
                string fullPath = Path.GetFullPath(filePath);
                string? root = Path.GetPathRoot(fullPath);
                if (string.IsNullOrEmpty(root)) return false;

                var drive = new DriveInfo(root);

                return IsRemovableOrSlowDrive(
                    drive.DriveType,
                    isWindows: OperatingSystem.IsWindows(),
                    isLinux: OperatingSystem.IsLinux(),
                    fullPath,
                    root,
                    hasSeekPenalty: HasSeekPenaltyWindows,
                    isRotational: IsRotationalLinux);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[DrivePerformanceHelper] Error evaluating drive speed for '{filePath}': {ex.Message}");
            }

            return false;
        }

        /// <summary>
        /// Platform-independent decision behind <see cref="IsRemovableOrSlowDrive"/>, with the
        /// probes injected. The rotational probe must receive the file path, never the volume
        /// root: on Linux <see cref="Path.GetPathRoot(string)"/> always returns "/" and would
        /// report the system disk instead of the disk that actually holds the photo.
        /// </summary>
        internal static bool IsRemovableOrSlowDrive(
            DriveType driveType,
            bool isWindows,
            bool isLinux,
            string fullPath,
            string root,
            Func<string, bool> hasSeekPenalty,
            Func<string, bool> isRotational)
        {
            // Removable media (SD Card, USB flash, CFexpress adapter, Camera mass storage)
            if (driveType == DriveType.Removable || driveType == DriveType.Network)
            {
                return true;
            }

            // Windows seek penalty detection (mechanical HDD vs solid state SSD)
            if (isWindows && hasSeekPenalty(root))
            {
                return true;
            }

            // Linux rotational device detection: resolve the mount backing the file.
            if (isLinux && isRotational(fullPath))
            {
                return true;
            }

            return false;
        }

        /// <summary>
        /// Gets optimal concurrency for ingestion (metadata reading and thumbnail generation).
        /// </summary>
        public static int GetOptimalIngestionConcurrency(string? sampleFilePath)
        {
            if (IsRemovableOrSlowDrive(sampleFilePath))
            {
                // Pipelined double-buffering without random head thrashing
                return 2;
            }

            return Math.Clamp(Environment.ProcessorCount, 2, 8);
        }

        /// <summary>
        /// Gets optimal concurrency for heavy RAW to DNG / RAF conversion.
        /// </summary>
        public static int GetOptimalConversionConcurrency(string? sampleFilePath, int configuredConcurrency, bool isPro)
        {
            if (!isPro) return 1;

            if (configuredConcurrency > 0 && configuredConcurrency <= Environment.ProcessorCount)
            {
                return configuredConcurrency;
            }

            if (IsRemovableOrSlowDrive(sampleFilePath))
            {
                // Throttled to 2 concurrent files for SD card / HDD to sustain linear sequential write/read speeds
                return Math.Clamp(Environment.ProcessorCount / 4, 1, 2);
            }

            // For high-speed solid-state drives:
            // Since each RAW conversion internally engages multi-core acceleration (via Rayon parallel
            // tile compression in dnglab_ffi), running too many concurrent 100MB+ images causes L3 cache
            // line thrashing and memory bus contention.
            // Optimal batch throughput is sustained with 2 to 3 concurrent files (at most 4 on high core-count CPUs).
            return Math.Clamp(Environment.ProcessorCount / 8, 2, 4);
        }

        /// <summary>
        /// Returns human-readable storage type description for logging and diagnostics.
        /// </summary>
        public static string GetStorageDescription(string? filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return "Standard Storage";

            try
            {
                string fullPath = Path.GetFullPath(filePath);
                string? root = Path.GetPathRoot(fullPath);
                if (!string.IsNullOrEmpty(root))
                {
                    var drive = new DriveInfo(root);
                    if (drive.DriveType == DriveType.Removable) return "SD Card / Removable Media";
                    if (drive.DriveType == DriveType.Network) return "Network Share (NAS)";
                    if (OperatingSystem.IsWindows() && HasSeekPenaltyWindows(root)) return "Mechanical Hard Drive (HDD)";
                    if (OperatingSystem.IsLinux() && IsRotationalLinux(fullPath)) return "Rotational Hard Drive (HDD)";
                }
            }
            catch { }

            return "High-Speed SSD / NVMe";
        }

        private static bool HasSeekPenaltyWindows(string rootPath)
        {
            if (!OperatingSystem.IsWindows()) return false;

            try
            {
                string driveLetter = rootPath.TrimEnd('\\', '/');
                if (driveLetter.EndsWith(':'))
                {
                    string volumeDevice = @"\\.\" + driveLetter;
                    IntPtr handle = CreateFile(
                        volumeDevice,
                        0,
                        FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                        IntPtr.Zero,
                        OPEN_EXISTING,
                        0,
                        IntPtr.Zero);

                    if (handle != IntPtr.Zero && handle != new IntPtr(-1))
                    {
                        try
                        {
                            var query = new STORAGE_PROPERTY_QUERY
                            {
                                PropertyId = 7, // StorageDeviceSeekPenaltyProperty
                                QueryType = 0  // PropertyStandardQuery
                            };

                            if (DeviceIoControl(
                                handle,
                                IOCTL_STORAGE_QUERY_PROPERTY,
                                ref query,
                                (uint)Marshal.SizeOf(query),
                                out DEVICE_SEEK_PENALTY_DESCRIPTOR desc,
                                (uint)Marshal.SizeOf(typeof(DEVICE_SEEK_PENALTY_DESCRIPTOR)),
                                out _,
                                IntPtr.Zero))
                            {
                                return desc.IncursSeekPenalty;
                            }
                        }
                        finally
                        {
                            CloseHandle(handle);
                        }
                    }
                }
            }
            catch { }

            return false;
        }

        private static bool IsRotationalLinux(string path)
        {
            if (!OperatingSystem.IsLinux()) return false;

            try
            {
                if (Directory.Exists("/sys/block"))
                {
                    // Ask which block device actually backs this path instead of checking
                    // every disk: an SSD system disk next to an HDD data disk used to
                    // throttle conversions for photos that live on the SSD.
                    string? device = ResolveLinuxMountDevice(path);
                    if (device != null)
                    {
                        bool? rotational = ReadLinuxRotational(device);
                        if (rotational.HasValue) return rotational.Value;
                    }

                    // Unknown mount/device: keep the conservative any-rotational answer.
                    foreach (var dir in Directory.GetDirectories("/sys/block"))
                    {
                        string rotationalFile = Path.Combine(dir, "queue", "rotational");
                        if (File.Exists(rotationalFile))
                        {
                            string val = File.ReadAllText(rotationalFile).Trim();
                            if (val == "1") return true;
                        }
                    }
                }
            }
            catch { }

            return false;
        }

        /// <summary>
        /// Resolves the block device ("major:minor") backing a path from /proc/self/mountinfo,
        /// choosing the longest mount point that contains it.
        /// </summary>
        internal static string? ResolveLinuxMountDevice(string path)
        {
            try
            {
                string fullPath = Path.GetFullPath(path);
                // A backslash is a legal filename character on Unix: only Windows uses it as a separator.
                if (OperatingSystem.IsWindows()) fullPath = fullPath.Replace('\\', '/');
                return FindMountDeviceForPath(fullPath, File.ReadLines("/proc/self/mountinfo"));
            }
            catch
            {
                return null;
            }
        }

        internal static string? FindMountDeviceForPath(string fullPath, IEnumerable<string> mountInfoLines)
        {
            string? bestMount = null;
            string? bestDevice = null;

            foreach (var line in mountInfoLines)
            {
                var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (fields.Length < 5) continue;

                string mountPoint = UnescapeMountInfoField(fields[4]);
                if (!IsPathUnderMount(fullPath, mountPoint)) continue;

                if (bestMount == null || mountPoint.Length > bestMount.Length)
                {
                    bestMount = mountPoint;
                    bestDevice = fields[2];
                }
            }

            return bestDevice;
        }

        private static bool IsPathUnderMount(string path, string mountPoint)
        {
            if (string.IsNullOrEmpty(mountPoint)) return false;
            if (mountPoint == "/") return path.StartsWith('/');
            string mount = mountPoint.Length > 1 ? mountPoint.TrimEnd('/') : mountPoint;
            return path.Equals(mount, StringComparison.Ordinal) ||
                   path.StartsWith(mount + "/", StringComparison.Ordinal);
        }

        /// <summary>mountinfo escapes space, tab, newline and backslash as octal (\040, \011, \012, \134).</summary>
        private static string UnescapeMountInfoField(string field)
        {
            if (!field.Contains('\\', StringComparison.Ordinal)) return field;

            var sb = new System.Text.StringBuilder(field.Length);
            for (int i = 0; i < field.Length; i++)
            {
                if (field[i] == '\\' && i + 3 < field.Length &&
                    field[i + 1] >= '0' && field[i + 1] <= '7' &&
                    field[i + 2] >= '0' && field[i + 2] <= '7' &&
                    field[i + 3] >= '0' && field[i + 3] <= '7')
                {
                    sb.Append((char)((field[i + 1] - '0') * 64 + (field[i + 2] - '0') * 8 + (field[i + 3] - '0')));
                    i += 3;
                }
                else
                {
                    sb.Append(field[i]);
                }
            }
            return sb.ToString();
        }

        /// <summary>
        /// Reads /sys/dev/block/&lt;major:minor&gt;/queue/rotational. Partition nodes have no queue
        /// directory of their own, so walk up the resolved device tree until one is found.
        /// </summary>
        private static bool? ReadLinuxRotational(string majorMinor)
        {
            if (string.IsNullOrWhiteSpace(majorMinor)) return null;

            try
            {
                string linkPath = $"/sys/dev/block/{majorMinor}";
                string? dir = null;
                if (Directory.Exists(linkPath))
                {
                    var target = new DirectoryInfo(linkPath).ResolveLinkTarget(returnFinalTarget: true);
                    dir = target?.FullName ?? linkPath;
                }

                for (int depth = 0; depth < 8 && !string.IsNullOrEmpty(dir); depth++)
                {
                    string rotationalFile = Path.Combine(dir, "queue", "rotational");
                    if (File.Exists(rotationalFile))
                    {
                        return File.ReadAllText(rotationalFile).Trim() == "1";
                    }
                    if (!dir.StartsWith("/sys/devices", StringComparison.Ordinal)) break;
                    dir = Path.GetDirectoryName(dir);
                }
            }
            catch { }

            return null;
        }
    }
}


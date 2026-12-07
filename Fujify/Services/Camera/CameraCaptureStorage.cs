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
using System.Diagnostics;
using System.IO;

namespace Fujify.Services.Camera
{
    /// <summary>
    /// Outcome of <see cref="CameraCaptureStorage.MigrateLegacyCaptures"/>. <see cref="Moved"/> counts camera
    /// outputs relocated into the target directory; <see cref="Skipped"/> counts candidates that vanished or
    /// could not be moved (already logged).
    /// </summary>
    public sealed record CameraCaptureMigrationResult(int Moved, int Skipped)
    {
        public static CameraCaptureMigrationResult Empty { get; } = new(0, 0);

        public int Total => Moved + Skipped;
    }

    /// <summary>
    /// Headless, platform-neutral storage helper for the in-app camera capture directory.
    /// The camera writes flat <c>FUJI_*.jpg/.dng/.mp4</c> files into one directory resolved by
    /// <see cref="DialogService.PlatformStagingDirectoryResolver"/>; this type only moves previously
    /// written captures between two such directories (for example cache -> app Documents).
    /// </summary>
    public static class CameraCaptureStorage
    {
        private const int MaxUniqueSuffixAttempts = 1000;

        /// <summary>
        /// True when the file name is a camera output the in-app gallery lists: <c>FUJI_</c> prefix plus a
        /// supported photo/video extension.
        /// </summary>
        public static bool IsCameraCaptureName(string? fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName))
            {
                return false;
            }

            if (!fileName.StartsWith(CameraCaptureGalleryService.FileNamePrefix, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return CameraCaptureGalleryService.ClassifyKind(fileName) != null;
        }

        /// <summary>
        /// Moves camera outputs from <paramref name="legacyDirectory"/> into <paramref name="targetDirectory"/>.
        /// Only flat <c>FUJI_*</c> photo/video files are moved; every other file is left untouched. Existing
        /// target files are never overwritten (a numeric suffix is appended instead). Missing or unreadable
        /// entries are skipped and logged. The operation is idempotent: a second call on the same directories
        /// returns no moves.
        /// </summary>
        public static CameraCaptureMigrationResult MigrateLegacyCaptures(string? legacyDirectory, string? targetDirectory)
        {
            if (string.IsNullOrWhiteSpace(legacyDirectory) || string.IsNullOrWhiteSpace(targetDirectory))
            {
                return CameraCaptureMigrationResult.Empty;
            }

            try
            {
                string source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(legacyDirectory));
                string target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetDirectory));
                if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase))
                {
                    return CameraCaptureMigrationResult.Empty;
                }

                if (!Directory.Exists(source))
                {
                    return CameraCaptureMigrationResult.Empty;
                }

                FileInfo[] candidates;
                try
                {
                    candidates = new DirectoryInfo(source).GetFiles("*", SearchOption.TopDirectoryOnly);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[CameraStorage] Failed to enumerate legacy captures in '{source}': {ex.Message}");
                    return CameraCaptureMigrationResult.Empty;
                }

                int moved = 0;
                int skipped = 0;
                bool targetReady = false;

                foreach (FileInfo? file in candidates)
                {
                    if (file == null || !IsCameraCaptureName(file.Name))
                    {
                        continue;
                    }

                    try
                    {
                        file.Refresh();
                        if (!file.Exists)
                        {
                            Debug.WriteLine($"[CameraStorage] Skipping vanished capture '{file.FullName}'.");
                            skipped++;
                            continue;
                        }

                        if (!targetReady)
                        {
                            Directory.CreateDirectory(target);
                            targetReady = true;
                        }

                        string destination = BuildUniqueDestination(target, file.Name);
                        File.Move(file.FullName, destination);
                        moved++;
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[CameraStorage] Failed to migrate '{file.FullName}': {ex.Message}");
                        skipped++;
                    }
                }

                if (moved > 0 || skipped > 0)
                {
                    Debug.WriteLine($"[CameraStorage] Camera capture migration {source} -> {target}: moved={moved}, skipped={skipped}.");
                }

                return new CameraCaptureMigrationResult(moved, skipped);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[CameraStorage] Camera capture migration failed: {ex.Message}");
                return CameraCaptureMigrationResult.Empty;
            }
        }

        private static string BuildUniqueDestination(string directory, string fileName)
        {
            string candidate = Path.Combine(directory, fileName);
            if (!File.Exists(candidate))
            {
                return candidate;
            }

            string stem = Path.GetFileNameWithoutExtension(fileName);
            string extension = Path.GetExtension(fileName);
            for (int attempt = 1; attempt <= MaxUniqueSuffixAttempts; attempt++)
            {
                candidate = Path.Combine(directory, $"{stem}_{attempt}{extension}");
                if (!File.Exists(candidate))
                {
                    return candidate;
                }
            }

            return Path.Combine(directory, $"{stem}_{Guid.NewGuid():N}{extension}");
        }
    }
}
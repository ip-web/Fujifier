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

namespace Fujify.Services.Camera
{
    /// <summary>Kind of file produced by the in-app camera.</summary>
    public enum CameraCaptureKind
    {
        Jpeg,
        Dng,
        Video
    }

    /// <summary>One camera output discovered in the staging directory, newest first when returned by the service.</summary>
    public sealed record CameraCaptureEntry(
        string FilePath,
        CameraCaptureKind Kind,
        DateTime TimestampUtc,
        long FileSizeBytes,
        string DisplayName);

    /// <summary>
    /// Lists the JPEG / DNG / MP4 files written by <c>PhotoCameraViewModel</c> into the platform staging
    /// directory. The camera writes flat files there (no subdirectories), so enumeration is non-recursive
    /// and only names starting with <see cref="FileNamePrefix"/> are considered.
    /// </summary>
    public sealed class CameraCaptureGalleryService
    {
        public const string FileNamePrefix = "FUJI_";

        private readonly string? _directory;

        public CameraCaptureGalleryService(string? directory = null)
        {
            _directory = string.IsNullOrWhiteSpace(directory) ? null : directory;
        }

        /// <summary>
        /// Resolves the directory to scan. An explicit constructor directory wins (used by tests); otherwise the
        /// platform staging resolver is used, matching the camera capture path.
        /// </summary>
        public string ResolveDirectory()
        {
            if (!string.IsNullOrWhiteSpace(_directory))
            {
                return _directory;
            }

            try
            {
                return DialogService.PlatformStagingDirectoryResolver?.Invoke()
                    ?? Path.Combine(Path.GetTempPath(), "Fujifier_Staging");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[CameraGallery] Failed to resolve staging directory: {ex.Message}");
                return Path.Combine(Path.GetTempPath(), "Fujifier_Staging");
            }
        }

        /// <summary>Returns the capture entries newest-first. Missing directories and unreadable files are skipped.</summary>
        public IReadOnlyList<CameraCaptureEntry> GetCaptures()
        {
            try
            {
                string directory = ResolveDirectory();
                if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
                {
                    return Array.Empty<CameraCaptureEntry>();
                }

                var info = new DirectoryInfo(directory);
                return FilterAndSort(info.EnumerateFiles("*", SearchOption.TopDirectoryOnly));
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[CameraGallery] Failed to enumerate captures: {ex.Message}");
                return Array.Empty<CameraCaptureEntry>();
            }
        }

        /// <summary>
        /// Prunes files that are not camera outputs (prefix, extension, missing/unreadable) and sorts the
        /// remaining entries newest-first. Pure and file-system read-only, so it is safe to unit test.
        /// </summary>
        public static IReadOnlyList<CameraCaptureEntry> FilterAndSort(IEnumerable<FileInfo>? files)
        {
            if (files == null)
            {
                return Array.Empty<CameraCaptureEntry>();
            }

            var results = new List<CameraCaptureEntry>();
            foreach (FileInfo? file in files)
            {
                if (file == null)
                {
                    continue;
                }

                try
                {
                    if (!file.Name.StartsWith(FileNamePrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    CameraCaptureKind? kind = ClassifyKind(file.Name);
                    if (kind == null)
                    {
                        continue;
                    }

                    file.Refresh();
                    if (!file.Exists)
                    {
                        Debug.WriteLine($"[CameraGallery] Skipping missing capture '{file.FullName}'.");
                        continue;
                    }

                    results.Add(new CameraCaptureEntry(
                        file.FullName,
                        kind.Value,
                        file.LastWriteTimeUtc,
                        file.Length,
                        Path.GetFileNameWithoutExtension(file.Name)));
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[CameraGallery] Skipping unreadable capture '{file.FullName}': {ex.Message}");
                }
            }

            results.Sort((a, b) =>
            {
                int byTimestamp = b.TimestampUtc.CompareTo(a.TimestampUtc);
                return byTimestamp != 0
                    ? byTimestamp
                    : string.Compare(b.FilePath, a.FilePath, StringComparison.OrdinalIgnoreCase);
            });

            return results;
        }

        /// <summary>Maps a file name to its capture kind, or <c>null</c> when the extension is not a camera output.</summary>
        public static CameraCaptureKind? ClassifyKind(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName))
            {
                return null;
            }

            switch (Path.GetExtension(fileName).ToLowerInvariant())
            {
                case ".jpg":
                case ".jpeg":
                    return CameraCaptureKind.Jpeg;
                case ".dng":
                    return CameraCaptureKind.Dng;
                case ".mp4":
                case ".mov":
                case ".m4v":
                    return CameraCaptureKind.Video;
                default:
                    return null;
            }
        }

        public static string GetMimeType(CameraCaptureKind kind) => kind switch
        {
            CameraCaptureKind.Jpeg => "image/jpeg",
            CameraCaptureKind.Dng => "image/x-adobe-dng",
            CameraCaptureKind.Video => "video/mp4",
            _ => "application/octet-stream"
        };
    }
}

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
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using SkiaSharp;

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
        string DisplayName,
        int? PixelWidth = null,
        int? PixelHeight = null);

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

            return TryResolveCaptureDirectory() ?? Path.Combine(Path.GetTempPath(), "Fujifier_Staging");
        }

        /// <summary>
        /// Resolves the platform capture directory through the single staging seam.
        /// Returns <c>null</c> when the platform has a resolver but cannot provide a usable
        /// directory (permission denied); an unconfigured desktop falls back to the temp folder.
        /// </summary>
        public static string? TryResolveCaptureDirectory()
        {
            try
            {
                string? directory = DialogService.PlatformStagingDirectoryResolver?.Invoke();
                if (!string.IsNullOrWhiteSpace(directory))
                {
                    return directory;
                }

                return DialogService.PlatformStagingDirectoryResolver == null
                    ? Path.Combine(Path.GetTempPath(), "Fujifier_Staging")
                    : null;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[CameraGallery] Failed to resolve staging directory: {ex.Message}");
                return null;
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

                    int? pixelWidth = null;
                    int? pixelHeight = null;
                    if (TryReadPixelDimensions(file.FullName, kind.Value, out int width, out int height))
                    {
                        pixelWidth = width;
                        pixelHeight = height;
                    }

                    results.Add(new CameraCaptureEntry(
                        file.FullName,
                        kind.Value,
                        file.LastWriteTimeUtc,
                        file.Length,
                        Path.GetFileNameWithoutExtension(file.Name),
                        pixelWidth,
                        pixelHeight));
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

        /// <summary>
        /// Cheap header-only pixel dimensions: JPEG via Skia's codec header, DNG via the TIFF
        /// IFD chain (largest image, including SubIFDs). Videos and unreadable files report false.
        /// </summary>
        public static bool TryReadPixelDimensions(string filePath, CameraCaptureKind kind, out int width, out int height)
        {
            width = 0;
            height = 0;
            try
            {
                if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                {
                    return false;
                }

                if (kind == CameraCaptureKind.Jpeg)
                {
                    using var stream = File.OpenRead(filePath);
                    using var codec = SKCodec.Create(stream);
                    if (codec == null)
                    {
                        return false;
                    }

                    int w = codec.Info.Width;
                    int h = codec.Info.Height;
                    if (w <= 0 || h <= 0)
                    {
                        return false;
                    }

                    // EXIF orientations 5..8 swap the displayed width and height.
                    int origin = (int)codec.EncodedOrigin;
                    if (origin is >= 5 and <= 8)
                    {
                        (w, h) = (h, w);
                    }

                    width = w;
                    height = h;
                    return true;
                }

                if (kind == CameraCaptureKind.Dng)
                {
                    using var stream = File.OpenRead(filePath);
                    return TryReadTiffDimensions(stream, out width, out height);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[CameraGallery] Could not read pixel dimensions for '{filePath}': {ex.Message}");
            }

            width = 0;
            height = 0;
            return false;
        }

        private static bool TryReadTiffDimensions(Stream stream, out int width, out int height)
        {
            width = 0;
            height = 0;
            Span<byte> header = stackalloc byte[8];
            if (!TryReadBytes(stream, header))
            {
                return false;
            }

            bool littleEndian;
            if (header[0] == (byte)'I' && header[1] == (byte)'I')
            {
                littleEndian = true;
            }
            else if (header[0] == (byte)'M' && header[1] == (byte)'M')
            {
                littleEndian = false;
            }
            else
            {
                return false;
            }

            if (ReadUInt16(header.Slice(2, 2), littleEndian) != 42)
            {
                return false;
            }

            uint firstIfdOffset = ReadUInt32(header.Slice(4, 4), littleEndian);
            int bestWidth = 0;
            int bestHeight = 0;
            TryReadLargestIfdDimensions(stream, firstIfdOffset, littleEndian, 0, ref bestWidth, ref bestHeight);
            width = bestWidth;
            height = bestHeight;
            return bestWidth > 0 && bestHeight > 0;
        }

        private static bool TryReadLargestIfdDimensions(
            Stream stream,
            uint ifdOffset,
            bool littleEndian,
            int depth,
            ref int bestWidth,
            ref int bestHeight)
        {
            if (ifdOffset < 8 || ifdOffset >= (ulong)stream.Length)
            {
                return false;
            }

            stream.Position = ifdOffset;
            Span<byte> countBytes = stackalloc byte[2];
            if (!TryReadBytes(stream, countBytes))
            {
                return false;
            }

            ushort entryCount = ReadUInt16(countBytes, littleEndian);
            Span<byte> entry = stackalloc byte[12];
            int width = 0;
            int height = 0;
            var subIfdOffsets = new List<uint>();
            uint subIfdArrayOffset = 0;
            uint subIfdCount = 0;

            for (int i = 0; i < entryCount; i++)
            {
                if (!TryReadBytes(stream, entry))
                {
                    break;
                }

                ushort tag = ReadUInt16(entry.Slice(0, 2), littleEndian);
                ushort type = ReadUInt16(entry.Slice(2, 2), littleEndian);
                uint count = ReadUInt32(entry.Slice(4, 4), littleEndian);

                if (tag == 330)
                {
                    // SubIFDs (DNG full-resolution images live here on many cameras).
                    if ((type == 4 || type == 13) && count > 0)
                    {
                        if (count == 1)
                        {
                            subIfdOffsets.Add(ReadUInt32(entry.Slice(8, 4), littleEndian));
                        }
                        else
                        {
                            subIfdArrayOffset = ReadUInt32(entry.Slice(8, 4), littleEndian);
                            subIfdCount = Math.Min(count, 16u);
                        }
                    }

                    continue;
                }

                if (tag != 256 && tag != 257)
                {
                    continue;
                }

                if (count != 1 || (type != 3 && type != 4))
                {
                    continue;
                }

                long value = type == 3
                    ? ReadUInt16(entry.Slice(8, 2), littleEndian)
                    : ReadUInt32(entry.Slice(8, 4), littleEndian);
                if (value <= 0 || value > int.MaxValue)
                {
                    continue;
                }

                if (tag == 256)
                {
                    width = (int)value;
                }
                else
                {
                    height = (int)value;
                }
            }

            if (width > 0 && height > 0 && (long)width * height > (long)bestWidth * bestHeight)
            {
                bestWidth = width;
                bestHeight = height;
            }

            if (depth < 1)
            {
                if (subIfdCount > 0 && subIfdArrayOffset > 0 && subIfdArrayOffset < (ulong)stream.Length)
                {
                    stream.Position = subIfdArrayOffset;
                    Span<byte> offsetBytes = stackalloc byte[4];
                    for (uint i = 0; i < subIfdCount; i++)
                    {
                        if (!TryReadBytes(stream, offsetBytes))
                        {
                            break;
                        }

                        subIfdOffsets.Add(ReadUInt32(offsetBytes, littleEndian));
                    }
                }

                foreach (uint offset in subIfdOffsets)
                {
                    TryReadLargestIfdDimensions(stream, offset, littleEndian, depth + 1, ref bestWidth, ref bestHeight);
                }
            }

            return bestWidth > 0 && bestHeight > 0;
        }

        private static bool TryReadBytes(Stream stream, Span<byte> buffer)
        {
            int read = 0;
            while (read < buffer.Length)
            {
                int count = stream.Read(buffer.Slice(read));
                if (count <= 0)
                {
                    return false;
                }

                read += count;
            }

            return true;
        }

        private static ushort ReadUInt16(ReadOnlySpan<byte> buffer, bool littleEndian) =>
            littleEndian
                ? BinaryPrimitives.ReadUInt16LittleEndian(buffer)
                : BinaryPrimitives.ReadUInt16BigEndian(buffer);

        private static uint ReadUInt32(ReadOnlySpan<byte> buffer, bool littleEndian) =>
            littleEndian
                ? BinaryPrimitives.ReadUInt32LittleEndian(buffer)
                : BinaryPrimitives.ReadUInt32BigEndian(buffer);
    }
}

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
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace Fujify.Services
{
    /// <summary>
    /// Prepares app-private files for sharing through a deliberately narrow Android FileProvider
    /// root set. A path already inside one of the served roots is shared in place; every other path
    /// is copied into a bounded share directory the provider serves, so the manifest never has to
    /// expose an arbitrary storage root again. The copy keeps the original name and extension and
    /// never moves or deletes the source, so a failed share cannot lose the user's photo.
    /// </summary>
    public static class FileSharePreparation
    {
        /// <summary>Share copies older than this are reclaimed by <see cref="CleanupShareDirectory"/>.</summary>
        public static readonly TimeSpan DefaultShareRetention = TimeSpan.FromDays(1);

        /// <summary>Upper bound for the share directory; the oldest copies are evicted first.</summary>
        public const long DefaultShareMaxBytes = 512L * 1024 * 1024;

        /// <summary>
        /// Copies younger than this are never evicted for disk pressure. A share URI can still be
        /// in flight (Lightroom importing, a share sheet open) while the next cleanup runs, so
        /// recently written copies must survive even when they push the directory over its cap.
        /// </summary>
        public static readonly TimeSpan DefaultMinimumAgeBeforeSizeEviction = TimeSpan.FromMinutes(10);

        private const int CopyBufferSize = 81920;
        private const int MaxUniqueSuffixAttempts = 1000;

        /// <summary>
        /// True when <paramref name="filePath"/> resolves to a path inside one of
        /// <paramref name="servedRoots"/>. The comparison is ordinal because Android's FileProvider
        /// matches canonical POSIX paths exactly; callers pass canonical roots.
        /// </summary>
        /// <remarks>
        /// This predicate is lexical: paths are normalized with <see cref="Path.GetFullPath(string)"/>,
        /// but symbolic links and other filesystem aliases are not resolved. A provider that compares
        /// canonical paths (Android's FileProvider does) must therefore pass canonicalized roots and
        /// file paths, otherwise a file can be classified as outside and copied unnecessarily.
        /// </remarks>
        public static bool IsUnderServedRoot(string? filePath, IEnumerable<string?>? servedRoots)
        {
            if (string.IsNullOrWhiteSpace(filePath) || servedRoots == null)
            {
                return false;
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(filePath);
            }
            catch
            {
                return false;
            }

            foreach (string? root in servedRoots)
            {
                if (string.IsNullOrWhiteSpace(root))
                {
                    continue;
                }

                string fullRoot;
                try
                {
                    fullRoot = Path.GetFullPath(root!);
                }
                catch
                {
                    continue;
                }

                if (IsPathInside(fullPath, fullRoot))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// True when <paramref name="path"/> is <paramref name="root"/> itself or a descendant.
        /// A shared name prefix (<c>Documents2</c> next to <c>Documents</c>) is not a descendant.
        /// </summary>
        public static bool IsPathInside(string? path, string? root)
        {
            if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(root))
            {
                return false;
            }

            string normalizedPath = Path.TrimEndingDirectorySeparator(path!);
            string normalizedRoot = Path.TrimEndingDirectorySeparator(root!);
            if (normalizedRoot.Length == 0)
            {
                return false;
            }

            if (string.Equals(normalizedPath, normalizedRoot, StringComparison.Ordinal))
            {
                return true;
            }

            if (normalizedPath.Length <= normalizedRoot.Length ||
                !normalizedPath.StartsWith(normalizedRoot, StringComparison.Ordinal))
            {
                return false;
            }

            char next = normalizedPath[normalizedRoot.Length];
            return next == Path.DirectorySeparatorChar || next == Path.AltDirectorySeparatorChar;
        }

        /// <summary>
        /// Returns a path the FileProvider can serve: the source itself when it is inside a served
        /// root, otherwise a copy in <paramref name="shareDirectory"/>. Blocking file IO; mobile heads
        /// call it from a background task.
        /// </summary>
        public static string PrepareFileForShare(
            string sourceFilePath,
            IReadOnlyCollection<string?> servedRoots,
            string shareDirectory,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(sourceFilePath))
            {
                throw new ArgumentException("A source file is required.", nameof(sourceFilePath));
            }

            ArgumentNullException.ThrowIfNull(servedRoots);
            if (string.IsNullOrWhiteSpace(shareDirectory))
            {
                throw new ArgumentException("A share directory is required.", nameof(shareDirectory));
            }

            string source = Path.GetFullPath(sourceFilePath);
            if (!File.Exists(source))
            {
                throw new FileNotFoundException("The file to share no longer exists.", source);
            }

            if (IsUnderServedRoot(source, servedRoots))
            {
                return source;
            }

            return CopyToShareDirectory(source, shareDirectory, cancellationToken);
        }

        /// <summary>
        /// Copies <paramref name="sourceFilePath"/> into <paramref name="shareDirectory"/> under its
        /// original name (a numeric suffix on collision) and returns the copy path. A canceled or
        /// failed copy leaves no partial file behind.
        /// </summary>
        public static string CopyToShareDirectory(
            string sourceFilePath,
            string shareDirectory,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(sourceFilePath))
            {
                throw new ArgumentException("A source file is required.", nameof(sourceFilePath));
            }

            if (string.IsNullOrWhiteSpace(shareDirectory))
            {
                throw new ArgumentException("A share directory is required.", nameof(shareDirectory));
            }

            string source = Path.GetFullPath(sourceFilePath);
            using var sourceStream = new FileStream(
                source,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                CopyBufferSize,
                FileOptions.SequentialScan);
            return CopyStreamToShareDirectory(sourceStream, shareDirectory, Path.GetFileName(source), cancellationToken);
        }

        /// <summary>
        /// Stream-based core of <see cref="CopyToShareDirectory"/>. Exposed internally so tests can
        /// observe cancellation in the middle of a copy. The destination is deleted when the copy
        /// fails or is canceled.
        /// </summary>
        internal static string CopyStreamToShareDirectory(
            Stream sourceStream,
            string shareDirectory,
            string? fileName,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(sourceStream);
            if (string.IsNullOrWhiteSpace(shareDirectory))
            {
                throw new ArgumentException("A share directory is required.", nameof(shareDirectory));
            }

            string directory = Path.GetFullPath(shareDirectory);
            Directory.CreateDirectory(directory);

            if (string.IsNullOrWhiteSpace(fileName))
            {
                fileName = $"shared_{Guid.NewGuid():N}";
            }

            string stem = Path.GetFileNameWithoutExtension(fileName);
            string extension = Path.GetExtension(fileName);

            for (int attempt = 0; attempt <= MaxUniqueSuffixAttempts; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                string candidate = attempt == 0
                    ? Path.Combine(directory, fileName)
                    : Path.Combine(directory, $"{stem}_{attempt}{extension}");

                FileStream destination;
                try
                {
                    destination = new FileStream(
                        candidate,
                        FileMode.CreateNew,
                        FileAccess.Write,
                        FileShare.None,
                        CopyBufferSize,
                        FileOptions.SequentialScan);
                }
                catch (IOException) when (File.Exists(candidate))
                {
                    // Another share copy already owns this name; try the next suffix.
                    continue;
                }

                try
                {
                    using (destination)
                    {
                        CopyStream(sourceStream, destination, cancellationToken);
                    }

                    return candidate;
                }
                catch
                {
                    TryDelete(candidate);
                    throw;
                }
            }

            throw new IOException($"Could not allocate a unique share copy name for '{fileName}'.");
        }

        /// <summary>
        /// Reclaims share copies older than <paramref name="maxAge"/>, then evicts the oldest copies
        /// until the directory holds at most <paramref name="maxTotalBytes"/>. Bounded retention keeps
        /// the cache share directory from growing without limit. Returns the number of files removed.
        /// </summary>
        /// <param name="minimumAgeBeforeSizeEviction">
        /// Copies younger than this are skipped by the size pass, so a cleanup triggered by the next
        /// share cannot delete a URI that is still being read. Defaults to
        /// <see cref="DefaultMinimumAgeBeforeSizeEviction"/>. The cap can therefore be exceeded
        /// temporarily by freshly written copies.
        /// </param>
        public static int CleanupShareDirectory(
            string shareDirectory,
            DateTime utcNow,
            TimeSpan maxAge,
            long maxTotalBytes,
            TimeSpan? minimumAgeBeforeSizeEviction = null)
        {
            if (string.IsNullOrWhiteSpace(shareDirectory) || !Directory.Exists(shareDirectory))
            {
                return 0;
            }

            if (maxAge <= TimeSpan.Zero)
            {
                maxAge = DefaultShareRetention;
            }

            TimeSpan minimumAge = minimumAgeBeforeSizeEviction ?? DefaultMinimumAgeBeforeSizeEviction;

            int removed = 0;
            var retained = new List<FileInfo>();
            foreach (string file in Directory.EnumerateFiles(shareDirectory))
            {
                try
                {
                    var info = new FileInfo(file);
                    if (!info.Exists)
                    {
                        continue;
                    }

                    if (utcNow - info.LastWriteTimeUtc >= maxAge)
                    {
                        info.Delete();
                        removed++;
                        continue;
                    }

                    retained.Add(info);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[FileSharePreparation] Could not inspect share copy '{file}': {ex.Message}");
                }
            }

            if (maxTotalBytes <= 0)
            {
                return removed;
            }

            long totalBytes = 0;
            foreach (FileInfo info in retained)
            {
                totalBytes += info.Length;
            }

            if (totalBytes <= maxTotalBytes)
            {
                return removed;
            }

            retained.Sort((a, b) => a.LastWriteTimeUtc.CompareTo(b.LastWriteTimeUtc));
            foreach (FileInfo info in retained)
            {
                if (totalBytes <= maxTotalBytes)
                {
                    break;
                }

                if (utcNow - info.LastWriteTimeUtc < minimumAge)
                {
                    continue;
                }

                try
                {
                    long length = info.Length;
                    info.Delete();
                    totalBytes -= length;
                    removed++;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[FileSharePreparation] Could not reclaim share copy '{info.FullName}': {ex.Message}");
                }
            }

            return removed;
        }

        private static void CopyStream(Stream source, Stream destination, CancellationToken cancellationToken)
        {
            byte[] buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
            try
            {
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int read = source.Read(buffer, 0, buffer.Length);
                    if (read <= 0)
                    {
                        return;
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    destination.Write(buffer, 0, read);
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
                // Best effort: a leftover partial copy is reclaimed by the bounded cleanup.
            }
        }
    }
}

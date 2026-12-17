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
using System.Linq;
using System.Threading;
using Fujify.Services;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Sharing through the narrow Android FileProvider roots: a path the provider serves is shared
    /// in place, and anything else (a converted DNG next to an arbitrary source, a legacy cache-root
    /// camera capture, the old bare filesDir fallback) is copied under a served root first. The
    /// manifest must never be widened to make a share work.
    /// </summary>
    [Trait("Category", "Fast")]
    public class FileSharePreparationTests : IDisposable
    {
        private readonly string _root;

        public FileSharePreparationTests()
        {
            _root = Path.Combine(Path.GetTempPath(), $"FujifySharePrep_{Guid.NewGuid():N}");
            Directory.CreateDirectory(_root);
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(_root))
                {
                    Directory.Delete(_root, recursive: true);
                }
            }
            catch
            {
                // Temp cleanup is best effort.
            }
        }

        private string NewDir(string relative)
        {
            string dir = Path.Combine(_root, relative);
            Directory.CreateDirectory(dir);
            return dir;
        }

        private string NewFile(string relative, string content = "PHOTO")
        {
            string path = Path.Combine(_root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
            return path;
        }

        // ---- served-root predicate ----

        [Fact]
        public void IsUnderServedRoot_AcceptsFilesInsideEachDocumentsRoot()
        {
            string externalDocuments = NewDir("android/data/files/Documents");
            string filesDocuments = NewDir("data/files/Documents");
            string cacheDocuments = NewDir("cache/Documents");
            var roots = new[] { externalDocuments, filesDocuments, cacheDocuments };

            string externalFile = NewFile("android/data/files/Documents/Fujifier_Staging/IMG_0001.DNG");
            string filesFile = NewFile("data/files/Documents/FUJI_0002.DNG");
            string cacheFile = NewFile("cache/Documents/Fujifier_Share/FUJI_0003.DNG");

            Assert.True(FileSharePreparation.IsUnderServedRoot(externalFile, roots));
            Assert.True(FileSharePreparation.IsUnderServedRoot(filesFile, roots));
            Assert.True(FileSharePreparation.IsUnderServedRoot(cacheFile, roots));
        }

        [Fact]
        public void IsUnderServedRoot_RejectsSiblingWithSharedNamePrefix()
        {
            string documents = NewDir("cache/Documents");
            string sibling = NewFile("cache/DocumentsBackup/IMG_0001.DNG");

            Assert.False(FileSharePreparation.IsUnderServedRoot(sibling, new[] { documents }));
        }

        [Fact]
        public void IsUnderServedRoot_AcceptsRootWithTrailingSeparator()
        {
            string documents = NewDir("cache/Documents");
            string source = NewFile("cache/Documents/FUJI_0001.DNG");

            Assert.True(FileSharePreparation.IsUnderServedRoot(
                source,
                new[] { documents + Path.DirectorySeparatorChar }));
        }

        [Fact]
        public void IsUnderServedRoot_RejectsPathsOutsideEveryRoot()
        {
            string documents = NewDir("cache/Documents");
            string dcim = NewFile("storage/DCIM/IMG_0001.DNG");

            Assert.False(FileSharePreparation.IsUnderServedRoot(dcim, new[] { documents }));
        }

        [Fact]
        public void IsUnderServedRoot_RejectsMissingInputs()
        {
            string documents = NewDir("cache/Documents");

            Assert.False(FileSharePreparation.IsUnderServedRoot(null, new[] { documents }));
            Assert.False(FileSharePreparation.IsUnderServedRoot("", new[] { documents }));
            Assert.False(FileSharePreparation.IsUnderServedRoot(Path.Combine(documents, "x.DNG"), null));
            Assert.False(FileSharePreparation.IsUnderServedRoot(Path.Combine(documents, "x.DNG"), new string?[] { null, "" }));
        }

        // ---- copy-to-share ----

        [Fact]
        public void PrepareFileForShare_InsideServedRoot_ReturnsSourceWithoutCopying()
        {
            string documents = NewDir("cache/Documents");
            string shareDirectory = Path.Combine(documents, "Fujifier_Share");
            string source = NewFile("cache/Documents/FUJI_0001.DNG");

            string prepared = FileSharePreparation.PrepareFileForShare(source, new[] { documents }, shareDirectory);

            Assert.Equal(Path.GetFullPath(source), prepared);
            Assert.False(Directory.Exists(shareDirectory));
        }

        [Fact]
        public void PrepareFileForShare_OutsideServedRoots_CopiesIntoTheServedShareDirectory()
        {
            string documents = NewDir("cache/Documents");
            string shareDirectory = Path.Combine(documents, "Fujifier_Share");
            string source = NewFile("storage/DCIM/IMG_0001.DNG", "RAW-DATA");

            string prepared = FileSharePreparation.PrepareFileForShare(source, new[] { documents }, shareDirectory);

            Assert.NotEqual(Path.GetFullPath(source), prepared);
            Assert.True(FileSharePreparation.IsUnderServedRoot(prepared, new[] { documents }));
            Assert.Equal("IMG_0001.DNG", Path.GetFileName(prepared));
            Assert.Equal("RAW-DATA", File.ReadAllText(prepared));
            Assert.Equal("RAW-DATA", File.ReadAllText(source));
        }

        [Fact]
        public void PrepareFileForShare_LegacyCacheRootCapture_IsCopiedUnderTheServedCacheDocumentsRoot()
        {
            NewDir("cache");
            string cacheDocuments = NewDir("cache/Documents");
            string legacyCapture = NewFile("cache/FUJI_0001.DNG");
            string shareDirectory = Path.Combine(cacheDocuments, "Fujifier_Share");

            Assert.False(FileSharePreparation.IsUnderServedRoot(legacyCapture, new[] { cacheDocuments }));

            string prepared = FileSharePreparation.PrepareFileForShare(legacyCapture, new[] { cacheDocuments }, shareDirectory);

            Assert.True(FileSharePreparation.IsUnderServedRoot(prepared, new[] { cacheDocuments }));
            Assert.Equal("FUJI_0001.DNG", Path.GetFileName(prepared));
            Assert.True(File.Exists(legacyCapture), "The legacy capture must remain in place.");
        }

        [Fact]
        public void PrepareFileForShare_LegacyFilesDirRootCapture_IsCopiedUnderTheServedFilesDocumentsRoot()
        {
            NewDir("data/files");
            string filesDocuments = NewDir("data/files/Documents");
            string legacyCapture = NewFile("data/files/FUJI_0002.DNG");
            string shareDirectory = Path.Combine(filesDocuments, "Fujifier_Share");

            Assert.False(FileSharePreparation.IsUnderServedRoot(legacyCapture, new[] { filesDocuments }));

            string prepared = FileSharePreparation.PrepareFileForShare(legacyCapture, new[] { filesDocuments }, shareDirectory);

            Assert.True(FileSharePreparation.IsUnderServedRoot(prepared, new[] { filesDocuments }));
            Assert.Equal("FUJI_0002.DNG", Path.GetFileName(prepared));
            Assert.True(File.Exists(legacyCapture), "The legacy capture must remain in place.");
        }

        [Fact]
        public void PrepareFileForShare_NameCollision_KeepsBothCopiesDistinct()
        {
            string documents = NewDir("cache/Documents");
            string shareDirectory = Path.Combine(documents, "Fujifier_Share");
            string first = NewFile("one/IMG_0001.DNG", "FIRST");
            string second = NewFile("two/IMG_0001.DNG", "SECOND");

            string firstCopy = FileSharePreparation.PrepareFileForShare(first, new[] { documents }, shareDirectory);
            string secondCopy = FileSharePreparation.PrepareFileForShare(second, new[] { documents }, shareDirectory);

            Assert.NotEqual(firstCopy, secondCopy);
            Assert.Equal("FIRST", File.ReadAllText(firstCopy));
            Assert.Equal("SECOND", File.ReadAllText(secondCopy));
            Assert.Equal("IMG_0001.DNG", Path.GetFileName(firstCopy));
            Assert.EndsWith(".DNG", secondCopy, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void PrepareFileForShare_MissingSource_ThrowsWithoutCreatingCopy()
        {
            string documents = NewDir("cache/Documents");
            string shareDirectory = Path.Combine(documents, "Fujifier_Share");

            Assert.Throws<FileNotFoundException>(() => FileSharePreparation.PrepareFileForShare(
                Path.Combine(_root, "storage", "missing.DNG"),
                new[] { documents },
                shareDirectory));
            Assert.False(Directory.Exists(shareDirectory));
        }

        [Fact]
        public void CopyToShareDirectory_Canceled_LeavesNoPartialCopy()
        {
            string documents = NewDir("cache/Documents");
            string shareDirectory = Path.Combine(documents, "Fujifier_Share");
            string source = NewFile("storage/DCIM/IMG_0001.DNG", new string('x', 4096));
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            Assert.ThrowsAny<OperationCanceledException>(() =>
                FileSharePreparation.CopyToShareDirectory(source, shareDirectory, cts.Token));

            Assert.False(
                Directory.Exists(shareDirectory) && Directory.EnumerateFiles(shareDirectory).Any(),
                "A canceled copy must not leave a partial file behind.");
        }

        // ---- bounded retention ----

        [Fact]
        public void CleanupShareDirectory_RemovesOnlyExpiredCopies()
        {
            string shareDirectory = NewDir("cache/Documents/Fujifier_Share");
            string oldCopy = NewFile("cache/Documents/Fujifier_Share/old.DNG", "OLD");
            string freshCopy = NewFile("cache/Documents/Fujifier_Share/fresh.DNG", "FRESH");

            var now = new DateTime(2026, 12, 17, 0, 0, 0, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(oldCopy, now.AddDays(-2));
            File.SetLastWriteTimeUtc(freshCopy, now.AddHours(-1));

            int removed = FileSharePreparation.CleanupShareDirectory(
                shareDirectory, now, TimeSpan.FromDays(1), long.MaxValue);

            Assert.Equal(1, removed);
            Assert.False(File.Exists(oldCopy));
            Assert.True(File.Exists(freshCopy));
        }

        [Fact]
        public void CleanupShareDirectory_EnforcesSizeCapOldestFirst()
        {
            string shareDirectory = NewDir("cache/Documents/Fujifier_Share");
            string oldest = NewFile("cache/Documents/Fujifier_Share/a.DNG", new string('a', 10));
            string middle = NewFile("cache/Documents/Fujifier_Share/b.DNG", new string('b', 20));
            string newest = NewFile("cache/Documents/Fujifier_Share/c.DNG", new string('c', 30));

            var now = new DateTime(2026, 12, 17, 0, 0, 0, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(oldest, now.AddHours(-3));
            File.SetLastWriteTimeUtc(middle, now.AddHours(-2));
            File.SetLastWriteTimeUtc(newest, now.AddHours(-1));

            int removed = FileSharePreparation.CleanupShareDirectory(
                shareDirectory, now, TimeSpan.FromDays(1), maxTotalBytes: 35);

            Assert.Equal(2, removed);
            Assert.False(File.Exists(oldest));
            Assert.False(File.Exists(middle));
            Assert.True(File.Exists(newest));
        }

        [Fact]
        public void CleanupShareDirectory_MissingDirectory_IsANoOp()
        {
            int removed = FileSharePreparation.CleanupShareDirectory(
                Path.Combine(_root, "does-not-exist"), DateTime.UtcNow, TimeSpan.FromDays(1), 1024);

            Assert.Equal(0, removed);
        }
    }
}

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
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Fujify.Common;
using Fujify.Models;
using Fujify.Services;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Path identity, output-folder resolution and import staging: none of these may move a
    /// file to, or read it from, a path other than the one the user picked.
    /// </summary>
    [Trait("Category", "Fast")]
    public class PathAndStagingSafetyTests : IDisposable
    {
        private readonly string _root;

        public PathAndStagingSafetyTests()
        {
            _root = Path.Combine(Path.GetTempPath(), $"FujifyPathSafety_{Guid.NewGuid():N}");
            Directory.CreateDirectory(_root);
        }

        public void Dispose()
        {
            PathUtil.CaseSensitivityOverride = null;
            try
            {
                if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
            }
            catch { }
        }

        private string NewDir(string name)
        {
            string dir = Path.Combine(_root, name);
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static byte[] Bytes(string text) => Encoding.ASCII.GetBytes(text);

        // ---- E1-003: path identity follows the filesystem's case rules ----

        [Fact]
        public void IsCaseSensitiveFileSystem_FollowsThePlatform()
        {
            Assert.Equal(OperatingSystem.IsLinux(), PathUtil.IsCaseSensitiveFileSystem);
        }

        [Fact]
        public void PathEquals_OnCaseSensitiveFileSystem_TreatsCaseDifferingPathsAsDifferentFiles()
        {
            PathUtil.CaseSensitivityOverride = true;
            try
            {
                Assert.False(PathUtil.PathEquals("/home/u/Photos/IMG_0001.DNG", "/home/u/photos/IMG_0001.DNG"));
                Assert.True(PathUtil.PathEquals("/home/u/photos/IMG_0001.DNG", "/home/u/photos/IMG_0001.DNG"));
            }
            finally
            {
                PathUtil.CaseSensitivityOverride = null;
            }
        }

        [Fact]
        public void PathEquals_OnCaseInsensitiveFileSystem_IgnoresCase()
        {
            PathUtil.CaseSensitivityOverride = false;
            try
            {
                Assert.True(PathUtil.PathEquals("/photos/IMG_0001.DNG", "/Photos/img_0001.dng"));
                Assert.False(PathUtil.PathEquals("/photos/IMG_0001.DNG", "/photos/IMG_0002.DNG"));
            }
            finally
            {
                PathUtil.CaseSensitivityOverride = null;
            }
        }

        [Fact]
        public void PathComparer_FollowsTheSameCaseSensitivity()
        {
            PathUtil.CaseSensitivityOverride = true;
            try
            {
                var seen = new HashSet<string>(PathUtil.PathComparer)
                {
                    "/home/u/Photos/X.DNG"
                };
                Assert.True(seen.Add("/home/u/photos/X.DNG"));
                Assert.False(seen.Add("/home/u/Photos/X.DNG"));
            }
            finally
            {
                PathUtil.CaseSensitivityOverride = null;
            }

            PathUtil.CaseSensitivityOverride = false;
            try
            {
                var seen = new HashSet<string>(PathUtil.PathComparer)
                {
                    "/home/u/Photos/X.DNG"
                };
                Assert.False(seen.Add("/home/u/photos/X.DNG"));
            }
            finally
            {
                PathUtil.CaseSensitivityOverride = null;
            }
        }

        [Fact]
        public void CliCollectFiles_OnCaseSensitiveFileSystem_KeepsCaseDifferingInputs()
        {
            string dir = NewDir("cli");
            string photos = Path.Combine(dir, "Photos");
            Directory.CreateDirectory(photos);
            string file = Path.Combine(photos, "X.DNG");
            File.WriteAllBytes(file, Bytes("DNG"));
            string caseDiffering = Path.Combine(dir, "photos", "X.DNG");
            Assert.True(File.Exists(caseDiffering));

            PathUtil.CaseSensitivityOverride = true;
            try
            {
                List<string> collected = CliRunner.CollectFiles(new[] { file, caseDiffering });
                Assert.Equal(2, collected.Count);
                Assert.Equal(2, collected
                    .Select(Path.GetFullPath)
                    .Distinct(StringComparer.Ordinal)
                    .Count());
            }
            finally
            {
                PathUtil.CaseSensitivityOverride = null;
            }

            PathUtil.CaseSensitivityOverride = false;
            try
            {
                Assert.Single(CliRunner.CollectFiles(new[] { file, caseDiffering }));
            }
            finally
            {
                PathUtil.CaseSensitivityOverride = null;
            }
        }

        [Fact]
        public async Task RafPatchModel_OnCaseSensitiveFileSystem_TreatsCaseDifferingOutputAsADifferentFile()
        {
            string dir = NewDir("raf");
            string photos = Path.Combine(dir, "Photos");
            Directory.CreateDirectory(photos);
            string source = Path.Combine(photos, "X.RAF");
            byte[] original = Bytes("FAKE-RAF");
            File.WriteAllBytes(source, original);
            string output = Path.Combine(dir, "photos", "X.RAF");

            PathUtil.CaseSensitivityOverride = true;
            try
            {
                var service = new RafConverterService();
                var result = await service.PatchModelAsync(source, output, "X-T5");

                // The copy is attempted (the two paths are different files),
                // and on this Windows host the case alias is the same file,
                // so the copy fails before anything is patched.
                Assert.False(result.Success);
                Assert.StartsWith("Failed patching RAF model:", result.ErrorMessage);
                Assert.Equal(original, File.ReadAllBytes(source));
            }
            finally
            {
                PathUtil.CaseSensitivityOverride = null;
            }
        }

        [Fact]
        public void DngMetadataEditor_OnCaseSensitiveFileSystem_DoesNotEditTheSourceInsteadOfTheOutput()
        {
            string dir = NewDir("dng");
            string photos = Path.Combine(dir, "Photos");
            Directory.CreateDirectory(photos);
            string source = Path.Combine(photos, "X.DNG");
            byte[] original = MinimalTiff();
            File.WriteAllBytes(source, original);
            string outputFolder = Path.Combine(dir, "photos");

            PathUtil.CaseSensitivityOverride = true;
            try
            {
                var result = DngMetadataEditor.InjectFujifilmMetadata(
                    source,
                    outputFolder,
                    createBackup: false,
                    isOriginallyDng: true,
                    targetUniqueCameraModel: "Fujifilm X-T5");

                Assert.False(result.Success);
                Assert.Contains("Failed to prepare output file", result.ErrorMessage);
                Assert.Equal(original, File.ReadAllBytes(source));
            }
            finally
            {
                PathUtil.CaseSensitivityOverride = null;
            }
        }

        [Fact]
        public void MetadataService_OnCaseSensitiveFileSystem_TreatsCaseDifferingOutputAsSeparate()
        {
            PathUtil.CaseSensitivityOverride = true;
            try
            {
                Assert.True(MetadataService.UsesSeparateOutputPath(
                    outputFolder: null,
                    customOutputFilePath: "/home/u/photos/X.DNG",
                    dngFilePath: "/home/u/Photos/X.DNG"));
            }
            finally
            {
                PathUtil.CaseSensitivityOverride = null;
            }

            PathUtil.CaseSensitivityOverride = false;
            try
            {
                Assert.False(MetadataService.UsesSeparateOutputPath(
                    outputFolder: null,
                    customOutputFilePath: "/home/u/photos/X.DNG",
                    dngFilePath: "/home/u/Photos/X.DNG"));
            }
            finally
            {
                PathUtil.CaseSensitivityOverride = null;
            }
        }

        private static byte[] MinimalTiff()
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            writer.Write((byte)'I');
            writer.Write((byte)'I');
            writer.Write((ushort)42);
            writer.Write((uint)8);
            writer.Write((ushort)0);
            writer.Write((uint)0);
            writer.Flush();
            return stream.ToArray();
        }

        // ---- E1-004: the Android SAF heuristics stay off ordinary desktop paths ----

        [Fact]
        public void AndroidResolver_LeavesDesktopPathsVerbatim()
        {
            Assert.Equal("/home/u/Shoot:2024", DialogService.ResolveAndroidStoragePathString("/home/u/Shoot:2024"));
            Assert.Equal("/home/u/a%20b", DialogService.ResolveAndroidStoragePathString("/home/u/a%20b"));
            Assert.Equal(@"C:\Photos", DialogService.ResolveAndroidStoragePathString(@"C:\Photos"));
            Assert.Equal(@"C:\Shoot:2024", DialogService.ResolveAndroidStoragePathString(@"C:\Shoot:2024"));
            Assert.Equal("2024:Shoot", DialogService.ResolveAndroidStoragePathString("2024:Shoot"));
        }

        [Fact]
        public void AndroidResolver_StillResolvesSafReferences()
        {
            Assert.Equal("/storage/emulated/0/DCIM/Camera", DialogService.ResolveAndroidStoragePathString("primary:DCIM/Camera"));
            Assert.Equal("/storage/emulated/0/Documents/DNGs", DialogService.ResolveAndroidStoragePathString("home:DNGs"));
            Assert.Equal("/storage/emulated/0/MyFolder", DialogService.ResolveAndroidStoragePathString("/tree/primary:MyFolder"));
            Assert.Equal(
                "/storage/emulated/0/MyFolder",
                DialogService.ResolveAndroidStoragePathString("content://com.android.externalstorage.documents/tree/primary%3AMyFolder"));
            Assert.Equal(
                "/storage/1234-5678/RAW",
                DialogService.ResolveAndroidStoragePathString("content://com.android.externalstorage.documents/tree/1234-5678%3ARAW"));
            Assert.Equal("/storage/emulated/0", DialogService.ResolveAndroidStoragePathString("primary:"));
        }

        [Fact]
        public void ComputeTargetDirectory_DoesNotRewriteADesktopFolderContainingAColon()
        {
            string dir = NewDir("photos");
            string source = Path.Combine(dir, "IMG_0001.NEF");
            File.WriteAllBytes(source, Bytes("RAW"));

            string target = OutputLocationHelper.ComputeTargetDirectory(
                source, "/home/u/Shoot:2024", createSubfolder: false,
                subfolderUseOriginalName: false, subfolderSuffix: null, subfolderCustomName: null);

            Assert.Equal("/home/u/Shoot:2024", target);
        }

        // ---- E1-005: same-named imports stage onto distinct paths ----

        [Fact]
        public async Task StageFileAsync_TwoImportsWithTheSameName_KeepBothCopies()
        {
            string staging = NewDir("staging");

            string first;
            await using (var source = new MemoryStream(Bytes("FIRST-PHOTO")))
            {
                first = await DialogService.StageFileAsync(source, "IMG_0001.ARW", staging);
            }

            string second;
            await using (var source = new MemoryStream(Bytes("SECOND-PHOTO")))
            {
                second = await DialogService.StageFileAsync(source, "IMG_0001.ARW", staging);
            }

            Assert.NotEqual(first, second);
            Assert.Equal("FIRST-PHOTO", File.ReadAllText(first));
            Assert.Equal("SECOND-PHOTO", File.ReadAllText(second));
            Assert.Equal(2, Directory.GetFiles(staging).Length);
        }

        [Fact]
        public async Task StageFileAsync_SanitizesTraversalInTheFileName()
        {
            string staging = NewDir("staging2");

            string staged;
            await using (var source = new MemoryStream(Bytes("PHOTO")))
            {
                staged = await DialogService.StageFileAsync(source, "../../escape.ARW", staging);
            }

            Assert.Equal(staging, Path.GetDirectoryName(staged));
            Assert.Equal("PHOTO", File.ReadAllText(staged));
        }

        [Fact]
        public void GetUniqueStagingPath_ForExtensionRename_AvoidsAnExistingStagedFile()
        {
            string staging = NewDir("staging_rename");
            string existing = Path.Combine(staging, "IMG_0001.NEF");
            File.WriteAllText(existing, "EXISTING");

            string unique = DialogService.GetUniqueStagingPath(staging, "IMG_0001.NEF");

            Assert.NotEqual(existing, unique);
            Assert.Equal(staging, Path.GetDirectoryName(unique));
            Assert.EndsWith(".NEF", unique, StringComparison.OrdinalIgnoreCase);
            Assert.False(File.Exists(unique));
            Assert.Equal("EXISTING", File.ReadAllText(existing));
        }

        [Fact]
        public async Task StagingDirectoryAndStagedFile_AreOwnerOnlyOnUnix()
        {
            if (OperatingSystem.IsWindows())
            {
                TestRequirements.Platform(null, "Unix file permissions", supported: false);
                return;
            }

            string baseDir = NewDir("staging_perms");
            var previous = DialogService.PlatformStagingDirectoryResolver;
            try
            {
                DialogService.PlatformStagingDirectoryResolver = () => baseDir;
                string staging = DialogService.GetStagingDirectory();
                Assert.Equal(
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                    File.GetUnixFileMode(staging));

                string staged;
                await using (var source = new MemoryStream(Bytes("PHOTO")))
                {
                    staged = await DialogService.StageFileAsync(source, "IMG_0001.NEF", staging);
                }

                Assert.Equal(
                    UnixFileMode.UserRead | UnixFileMode.UserWrite,
                    File.GetUnixFileMode(staged));
            }
            finally
            {
                DialogService.PlatformStagingDirectoryResolver = previous;
            }
        }

        // ---- E1-006: staged copies are reclaimed ----

        [Fact]
        public void CleanupStagingDirectory_RemovesOnlyExpiredFiles()
        {
            string staging = NewDir("staging3");
            string old = Path.Combine(staging, "old.ARW");
            string fresh = Path.Combine(staging, "fresh.ARW");
            File.WriteAllBytes(old, Bytes("OLD"));
            File.WriteAllBytes(fresh, Bytes("FRESH"));

            var now = new DateTime(2026, 12, 16, 0, 0, 0, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(old, now.AddDays(-30));
            File.SetLastWriteTimeUtc(fresh, now.AddHours(-1));

            int removed = DialogService.CleanupStagingDirectory(staging, now, TimeSpan.FromDays(DialogService.StagingRetentionDays));

            Assert.Equal(1, removed);
            Assert.False(File.Exists(old));
            Assert.True(File.Exists(fresh));
        }

        [Fact]
        public void CleanupStagingDirectory_RetentionCoversASessionThatIsStillQueued()
        {
            Assert.True(DialogService.StagingRetentionDays >= 1);
        }
    }
}

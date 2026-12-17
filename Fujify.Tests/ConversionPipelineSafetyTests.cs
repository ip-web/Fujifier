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
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Fujify.Common;
using Fujify.Localization;
using Fujify.Services;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Data-loss guards for the shared conversion pipeline: an existing ORIG
    /// backup is never deleted to make room for a new one, and a failure never
    /// removes a destination file this operation did not create.
    /// </summary>
    [Trait("Category", "Fast")]
    public class ConversionPipelineSafetyTests : IDisposable
    {
        private readonly string _root;

        public ConversionPipelineSafetyTests()
        {
            _root = Path.Combine(Path.GetTempPath(), $"FujifyPipelineSafety_{Guid.NewGuid():N}");
            Directory.CreateDirectory(_root);
        }

        public void Dispose()
        {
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

        [Fact]
        public async Task ReconvertInPlaceWithBackup_KeepsExistingOrigByteIdentical_AndAddsAnotherBackup()
        {
            string dir = NewDir("reconvert");
            string dngPath = Path.Combine(dir, "IMG_0001.DNG");
            string origPath = Path.Combine(dir, "IMG_0001ORIG.DNG");

            byte[] trueOriginal = Bytes("TRUE-ORIGINAL-THAT-MUST-SURVIVE");
            byte[] alreadyConverted = Bytes("ALREADY-CONVERTED-INPUT");
            File.WriteAllBytes(origPath, trueOriginal);
            File.WriteAllBytes(dngPath, alreadyConverted);

            var request = new SingleConversionRequest(
                SourceFilePath: dngPath,
                FinalDestFilePath: dngPath,
                OutputFolder: dir,
                CreateBackup: true,
                EmbedOriginalRaw: false,
                LosslessCompression: true,
                VerifyFileIntegrity: false,
                IsCaptureOneMode: false,
                RafContainerPath: null,
                TargetUniqueCameraModel: "Fujifilm X-T5");

            string result = await ConversionPipelineHelper.ExecuteSingleConversionAsync(
                request, new StubRawConverter(), new StubRafConverter(), new StubMetadataService(), new StubIntegrityService());

            Assert.Equal(dngPath, result);

            // The one true original is byte-identical and still present.
            Assert.True(File.Exists(origPath), "the existing ORIG backup was destroyed");
            Assert.Equal(trueOriginal, File.ReadAllBytes(origPath));

            // A second, uniquely named backup preserves what the second pass consumed.
            string[] backups = Directory.GetFiles(dir, "IMG_0001ORIG*");
            Assert.True(backups.Length >= 2, $"expected the existing backup plus a new one, found {backups.Length}");
            string? extra = Array.Find(backups, b => !string.Equals(b, origPath, StringComparison.OrdinalIgnoreCase));
            Assert.NotNull(extra);
            Assert.Equal(alreadyConverted, File.ReadAllBytes(extra!));

            // The user is still left with a converted file at the requested path.
            Assert.True(File.Exists(dngPath));
            Assert.Equal(alreadyConverted, File.ReadAllBytes(dngPath));
            Assert.NotEmpty(File.ReadAllBytes(origPath));
        }

        [Fact]
        public async Task ConversionFailure_WhenDestinationAlreadyExisted_LeavesDestinationUntouched()
        {
            string srcDir = NewDir("src");
            string outDir = NewDir("out");
            string source = Path.Combine(srcDir, "RAW_0001.NEF");
            string destination = Path.Combine(outDir, "RAW_0001.dng");
            File.WriteAllBytes(source, Bytes("RAW"));
            File.WriteAllBytes(destination, Bytes("PRE-EXISTING-DESTINATION"));

            var request = new SingleConversionRequest(
                SourceFilePath: source,
                FinalDestFilePath: destination,
                OutputFolder: outDir,
                CreateBackup: false,
                EmbedOriginalRaw: false,
                LosslessCompression: true,
                VerifyFileIntegrity: false,
                IsCaptureOneMode: false,
                RafContainerPath: null,
                TargetUniqueCameraModel: "Fujifilm X-T5");

            var converter = new StubRawConverter { Succeeds = false };

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ConversionPipelineHelper.ExecuteSingleConversionAsync(
                    request, converter, new StubRafConverter(), new StubMetadataService(), new StubIntegrityService()));

            Assert.True(File.Exists(destination), "a pre-existing destination this operation never created was deleted");
            Assert.Equal(Bytes("PRE-EXISTING-DESTINATION"), File.ReadAllBytes(destination));
            Assert.True(File.Exists(source));
        }

        [Fact]
        public async Task ConversionFailure_WhenDestinationWasCreatedHere_RollsBackThePartialOutput()
        {
            string srcDir = NewDir("src2");
            string outDir = NewDir("out2");
            string source = Path.Combine(srcDir, "RAW_0002.NEF");
            string destination = Path.Combine(outDir, "RAW_0002.dng");
            File.WriteAllBytes(source, Bytes("RAW"));

            var request = new SingleConversionRequest(
                SourceFilePath: source,
                FinalDestFilePath: destination,
                OutputFolder: outDir,
                CreateBackup: false,
                EmbedOriginalRaw: false,
                LosslessCompression: true,
                VerifyFileIntegrity: false,
                IsCaptureOneMode: false,
                RafContainerPath: null,
                TargetUniqueCameraModel: "Fujifilm X-T5");

            var converter = new StubRawConverter { Succeeds = false, WritesPartialOutput = true };

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ConversionPipelineHelper.ExecuteSingleConversionAsync(
                    request, converter, new StubRafConverter(), new StubMetadataService(), new StubIntegrityService()));

            Assert.False(File.Exists(destination), "the partial output this operation created should be rolled back");
            Assert.True(File.Exists(source));
        }

        [Fact]
        public async Task TrashUnavailable_FailsTheFileWithLocalizedMessage_AndKeepsTheOriginal()
        {
            string srcDir = NewDir("src3");
            string outDir = NewDir("out3");
            string source = Path.Combine(srcDir, "RAW_0003.NEF");
            string destination = Path.Combine(outDir, "RAW_0003.dng");
            File.WriteAllBytes(source, Bytes("RAW"));

            var request = new SingleConversionRequest(
                SourceFilePath: source,
                FinalDestFilePath: destination,
                OutputFolder: outDir,
                CreateBackup: false,
                EmbedOriginalRaw: false,
                LosslessCompression: true,
                VerifyFileIntegrity: false,
                IsCaptureOneMode: false,
                RafContainerPath: null,
                TargetUniqueCameraModel: "Fujifilm X-T5");

            FileTrashHelper.TrashOperationOverride = _ => false;
            try
            {
                var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    ConversionPipelineHelper.ExecuteSingleConversionAsync(
                        request, new StubRawConverter(), new StubRafConverter(), new StubMetadataService(), new StubIntegrityService()));

                Assert.Equal(LocalizationManager.TrFormat("TrashFailedOriginalKept", source), ex.Message);
                Assert.True(File.Exists(source), "the original must stay where it is when the trash is unavailable");
                Assert.False(File.Exists(destination), "the output this operation created is rolled back");
            }
            finally
            {
                FileTrashHelper.TrashOperationOverride = null;
            }
        }

        [Fact]
        public async Task InPlaceDngWithoutBackup_WhenTrashUnavailable_KeepsTheOnlyOriginal()
        {
            string dir = NewDir("inplace");
            string dngPath = Path.Combine(dir, "IMG_0009.DNG");
            byte[] original = Bytes("ONLY-COPY");
            File.WriteAllBytes(dngPath, original);

            var request = new SingleConversionRequest(
                SourceFilePath: dngPath,
                FinalDestFilePath: dngPath,
                OutputFolder: dir,
                CreateBackup: false,
                EmbedOriginalRaw: false,
                LosslessCompression: true,
                VerifyFileIntegrity: false,
                IsCaptureOneMode: false,
                RafContainerPath: null,
                TargetUniqueCameraModel: "Fujifilm X-T5");

            FileTrashHelper.TrashOperationOverride = _ => false;
            try
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    ConversionPipelineHelper.ExecuteSingleConversionAsync(
                        request, new StubRawConverter(), new StubRafConverter(), new StubMetadataService(), new StubIntegrityService()));

                Assert.True(File.Exists(dngPath));
                Assert.Equal(original, File.ReadAllBytes(dngPath));
                Assert.Empty(Directory.GetFiles(dir, "*_tmp_*.dng"));
            }
            finally
            {
                FileTrashHelper.TrashOperationOverride = null;
            }
        }

        [Fact]
        public void SendToTrash_WhenPlatformTrashFails_KeepsTheFileAndReportsFailure()
        {
            string file = Path.Combine(NewDir("trash"), "original.DNG");
            File.WriteAllBytes(file, Bytes("ORIGINAL"));

            FileTrashHelper.TrashOperationOverride = _ => false;
            try
            {
                Assert.False(FileTrashHelper.SendToTrash(file));
                Assert.True(File.Exists(file), "a failed trash must never fall back to a permanent delete");
                Assert.Equal(Bytes("ORIGINAL"), File.ReadAllBytes(file));
            }
            finally
            {
                FileTrashHelper.TrashOperationOverride = null;
            }
        }

        [Fact]
        public void PortableTrash_WhenDescriptorPublishFails_RestoresOriginalAndLeavesNoOrphan()
        {
            string root = NewDir("portable-fail");
            string trashRoot = Path.Combine(root, "Trash");
            string sourceDir = NewDir("portable-fail-src");
            string source = Path.Combine(sourceDir, "original.DNG");
            File.WriteAllBytes(source, Bytes("ORIGINAL"));

            bool result = FileTrashHelper.SendToTrashPortable(
                source, trashRoot, (_, _) => throw new IOException("forced descriptor publish failure"));

            Assert.False(result);
            Assert.True(File.Exists(source),
                "the original must be restored to its source after a failed descriptor publish");
            Assert.Equal(Bytes("ORIGINAL"), File.ReadAllBytes(source));
            Assert.Empty(Directory.GetFiles(trashRoot, "*", SearchOption.AllDirectories));
        }

        [Fact]
        public void PortableTrash_WhenDescriptorPublishes_MovesFileAndWritesValidDescriptor()
        {
            string root = NewDir("portable-ok");
            string trashRoot = Path.Combine(root, "Trash");
            string sourceDir = NewDir("portable-ok-src");
            string source = Path.Combine(sourceDir, "original.DNG");
            byte[] content = Bytes("ORIGINAL");
            File.WriteAllBytes(source, content);
            string fullSource = Path.GetFullPath(source);

            bool result = FileTrashHelper.SendToTrashPortable(source, trashRoot, File.Move);

            Assert.True(result);
            Assert.False(File.Exists(source));
            string target = Path.Combine(trashRoot, "files", "original.DNG");
            string infoPath = Path.Combine(trashRoot, "info", "original.DNG.trashinfo");
            Assert.True(File.Exists(target));
            Assert.Equal(content, File.ReadAllBytes(target));
            Assert.True(File.Exists(infoPath));
            string[] lines = File.ReadAllLines(infoPath);
            Assert.Equal(3, lines.Length);
            Assert.Equal("[Trash Info]", lines[0]);
            Assert.Equal("Path=" + Uri.EscapeDataString(fullSource), lines[1]);
            Assert.Matches(@"^DeletionDate=\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}$", lines[2]);
            Assert.Single(Directory.GetFiles(Path.Combine(trashRoot, "info")));
            Assert.Single(Directory.GetFiles(Path.Combine(trashRoot, "files")));
        }

        [Fact]
        public void PortableTrash_WhenSourceIsGone_ReturnsFalseWithoutTouchingTheTrashRoot()
        {
            string root = NewDir("portable-gone");
            string trashRoot = Path.Combine(root, "Trash");
            string source = Path.Combine(NewDir("portable-gone-src"), "gone.DNG");

            Assert.False(FileTrashHelper.SendToTrashPortable(source, trashRoot, File.Move));
            Assert.False(Directory.Exists(trashRoot));
        }

        private sealed class StubRawConverter : IRawConverterService
        {
            public bool Succeeds { get; init; } = true;
            public bool WritesPartialOutput { get; init; }
            public List<string> ConvertedPaths { get; } = new();

            public ConversionResult ConvertToDng(string filePath, bool embedOriginalRaw, string? targetDngPath = null, bool losslessCompression = true)
            {
                ConvertedPaths.Add(targetDngPath ?? string.Empty);
                if (WritesPartialOutput && !string.IsNullOrEmpty(targetDngPath))
                {
                    File.WriteAllBytes(targetDngPath, Bytes("PARTIAL"));
                }
                return Succeeds
                    ? new ConversionResult(true, targetDngPath, null)
                    : new ConversionResult(false, null, "converter exploded");
            }

            public Task<ConversionResult> ConvertToDngAsync(string filePath, bool embedOriginalRaw, string? targetDngPath = null, bool losslessCompression = true, CancellationToken cancellationToken = default)
                => Task.FromResult(ConvertToDng(filePath, embedOriginalRaw, targetDngPath, losslessCompression));
        }

        private sealed class StubRafConverter : IRafConverterService
        {
            public bool IsAvailable => false;
            public string? GetRaw2RafPath() => null;
            public RafConversionResult ConvertToRaf(string inputRawPath, string outputRafPath, string containerArg, string? exiftoolPath = null)
                => new(false, null, "raf unavailable");
            public Task<RafConversionResult> ConvertToRafAsync(string inputRawPath, string outputRafPath, string containerArg, string? exiftoolPath = null, CancellationToken cancellationToken = default)
                => Task.FromResult(ConvertToRaf(inputRawPath, outputRafPath, containerArg, exiftoolPath));
            public bool IsBayerSensor(string rafFilePath) => false;
            public RafContainerInspection InspectContainer(string rafFilePath) => new(false, RafSensorType.Invalid, null, 0, 0, "unavailable");
            public Task<RafConversionResult> PatchModelAsync(string inputRafPath, string outputRafPath, string targetModel, CancellationToken cancellationToken = default)
                => Task.FromResult(new RafConversionResult(false, null, "unavailable"));
            public bool HasValidContainer(string? containerArg) => false;
            public string ResolveContainerArgument(string? containerArg) => string.Empty;
        }

        private sealed class StubMetadataService : IMetadataService
        {
            public string GetCameraMakeAndModel(string filePath) => "FUJIFILM";
            public int GetOrientation(string filePath) => 1;
            public ExifData? GetExifData(string filePath) => null;

            public MetadataResult InjectFujifilmMetadata(
                string dngFilePath,
                string? outputFolder,
                bool createBackup,
                bool isOriginallyDng,
                string? customOutputFilePath = null,
                string targetUniqueCameraModel = "Fujifilm X-T5",
                string? sourceRawFilePath = null)
            {
                if (!string.IsNullOrEmpty(customOutputFilePath)
                    && !string.Equals(dngFilePath, customOutputFilePath, StringComparison.OrdinalIgnoreCase))
                {
                    File.Copy(dngFilePath, customOutputFilePath, overwrite: true);
                }
                return new MetadataResult(true, null);
            }

            public Task<MetadataResult> InjectFujifilmMetadataAsync(
                string dngFilePath,
                string? outputFolder,
                bool createBackup,
                bool isOriginallyDng,
                string? customOutputFilePath = null,
                string targetUniqueCameraModel = "Fujifilm X-T5",
                string? sourceRawFilePath = null,
                CancellationToken cancellationToken = default)
                => Task.FromResult(InjectFujifilmMetadata(dngFilePath, outputFolder, createBackup, isOriginallyDng, customOutputFilePath, targetUniqueCameraModel, sourceRawFilePath));

            public void CleanupTemporaryFiles(string dngFilePath, bool useOutputPath, bool createBackup, bool isOriginallyDng) { }
        }

        private sealed class StubIntegrityService : IFileIntegrityService
        {
            public FileIntegrityResult VerifyIntegrity(string filePath) => FileIntegrityResult.Success();
            public Task<FileIntegrityResult> VerifyIntegrityAsync(string filePath, CancellationToken cancellationToken = default)
                => Task.FromResult(FileIntegrityResult.Success());
        }
    }
}

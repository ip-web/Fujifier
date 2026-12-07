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
using Fujify.Services.Camera;
using Xunit;

namespace Fujify.Tests;

[Trait("Category", "Fast")]
public sealed class CameraCaptureStorageTests : IDisposable
{
    private readonly string _tempDirectory;

    public CameraCaptureStorageTests()
    {
        _tempDirectory = Path.Combine(Path.GetTempPath(), "FujifierCaptureStorageTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDirectory);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDirectory))
            {
                Directory.Delete(_tempDirectory, recursive: true);
            }
        }
        catch
        {
            // Best-effort temp cleanup; a locked file must not fail the test run.
        }
    }

    [Fact]
    public void MigrateLegacyCaptures_MovesOnlyCameraOutputs()
    {
        string legacy = Path.Combine(_tempDirectory, "cache");
        string target = Path.Combine(_tempDirectory, "documents");
        Directory.CreateDirectory(legacy);
        WriteFile(legacy, "FUJI_20240101_120000_000_classic_chrome.jpg", "jpeg-bytes");
        WriteFile(legacy, "FUJI_20240102_120000_000_acros.dng", "dng-bytes");
        WriteFile(legacy, "FUJI_VID_20240103_120000_classic_chrome.mp4", "mp4-bytes");
        WriteFile(legacy, "FUJI_notes.txt", "sidecar");
        WriteFile(legacy, "FUJI_archive.zip", "zip");
        WriteFile(legacy, "cam_cap_20240101_120000.jpg", "transient");
        WriteFile(legacy, "IMG_0001.jpg", "foreign");

        var result = CameraCaptureStorage.MigrateLegacyCaptures(legacy, target);

        Assert.Equal(3, result.Moved);
        Assert.Equal(0, result.Skipped);
        Assert.Equal("jpeg-bytes", File.ReadAllText(Path.Combine(target, "FUJI_20240101_120000_000_classic_chrome.jpg")));
        Assert.Equal("dng-bytes", File.ReadAllText(Path.Combine(target, "FUJI_20240102_120000_000_acros.dng")));
        Assert.Equal("mp4-bytes", File.ReadAllText(Path.Combine(target, "FUJI_VID_20240103_120000_classic_chrome.mp4")));

        // Non camera outputs stay behind untouched.
        Assert.False(File.Exists(Path.Combine(target, "FUJI_notes.txt")));
        Assert.False(File.Exists(Path.Combine(target, "FUJI_archive.zip")));
        Assert.False(File.Exists(Path.Combine(target, "cam_cap_20240101_120000.jpg")));
        Assert.False(File.Exists(Path.Combine(target, "IMG_0001.jpg")));
        Assert.True(File.Exists(Path.Combine(legacy, "FUJI_notes.txt")));
        Assert.True(File.Exists(Path.Combine(legacy, "FUJI_archive.zip")));
        Assert.True(File.Exists(Path.Combine(legacy, "cam_cap_20240101_120000.jpg")));
        Assert.True(File.Exists(Path.Combine(legacy, "IMG_0001.jpg")));
        Assert.False(File.Exists(Path.Combine(legacy, "FUJI_20240101_120000_000_classic_chrome.jpg")));
    }

    [Fact]
    public void MigrateLegacyCaptures_KeepsExistingTargetFileAndSuffixesCollision()
    {
        string legacy = Path.Combine(_tempDirectory, "cache");
        string target = Path.Combine(_tempDirectory, "documents");
        Directory.CreateDirectory(legacy);
        Directory.CreateDirectory(target);
        const string name = "FUJI_20240101_120000_000_classic_chrome.jpg";
        WriteFile(legacy, name, "legacy");
        WriteFile(target, name, "existing");
        WriteFile(target, "FUJI_20240101_120000_000_classic_chrome_1.jpg", "existing-suffix");

        var result = CameraCaptureStorage.MigrateLegacyCaptures(legacy, target);

        Assert.Equal(1, result.Moved);
        Assert.Equal("existing", File.ReadAllText(Path.Combine(target, name)));
        Assert.Equal("existing-suffix", File.ReadAllText(Path.Combine(target, "FUJI_20240101_120000_000_classic_chrome_1.jpg")));
        Assert.Equal("legacy", File.ReadAllText(Path.Combine(target, "FUJI_20240101_120000_000_classic_chrome_2.jpg")));
        Assert.False(File.Exists(Path.Combine(legacy, name)));
    }

    [Fact]
    public void MigrateLegacyCaptures_MissingLegacyDirectoryIsNoOp()
    {
        string missing = Path.Combine(_tempDirectory, "missing-cache");
        string target = Path.Combine(_tempDirectory, "documents");

        var result = CameraCaptureStorage.MigrateLegacyCaptures(missing, target);

        Assert.Equal(0, result.Moved);
        Assert.Equal(0, result.Skipped);
        Assert.Equal(0, result.Total);
        Assert.False(Directory.Exists(target));
    }

    [Fact]
    public void MigrateLegacyCaptures_IsIdempotent()
    {
        string legacy = Path.Combine(_tempDirectory, "cache");
        string target = Path.Combine(_tempDirectory, "documents");
        Directory.CreateDirectory(legacy);
        WriteFile(legacy, "FUJI_20240101_120000_000_classic_chrome.jpg", "jpeg-bytes");

        var first = CameraCaptureStorage.MigrateLegacyCaptures(legacy, target);
        var second = CameraCaptureStorage.MigrateLegacyCaptures(legacy, target);

        Assert.Equal(1, first.Moved);
        Assert.Equal(0, second.Moved);
        Assert.Equal(0, second.Skipped);
    }

    [Fact]
    public void MigrateLegacyCaptures_SameDirectoryIsNoOp()
    {
        string directory = Path.Combine(_tempDirectory, "documents");
        Directory.CreateDirectory(directory);
        WriteFile(directory, "FUJI_20240101_120000_000_classic_chrome.jpg", "jpeg-bytes");

        var result = CameraCaptureStorage.MigrateLegacyCaptures(directory, directory);

        Assert.Equal(0, result.Total);
        Assert.True(File.Exists(Path.Combine(directory, "FUJI_20240101_120000_000_classic_chrome.jpg")));
    }

    [Theory]
    [InlineData("FUJI_20240101_120000_000_x.jpg")]
    [InlineData("fuji_20240101_120000_000_x.dng")]
    [InlineData("FUJI_VID_20240101_120000_x.mov")]
    [InlineData("FUJI_VID_20240101_120000_x.m4v")]
    public void IsCameraCaptureName_AcceptsSupportedOutputs(string fileName)
    {
        Assert.True(CameraCaptureStorage.IsCameraCaptureName(fileName));
    }

    [Theory]
    [InlineData("cam_cap_20240101_120000.jpg")]
    [InlineData("FUJI_notes.txt")]
    [InlineData("IMG_0001.jpg")]
    [InlineData("")]
    public void IsCameraCaptureName_RejectsForeignFiles(string fileName)
    {
        Assert.False(CameraCaptureStorage.IsCameraCaptureName(fileName));
    }

    private static void WriteFile(string directory, string name, string content)
    {
        File.WriteAllText(Path.Combine(directory, name), content);
    }
}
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
using Fujify.Services;
using Fujify.Services.Camera;
using Xunit;

namespace Fujify.Tests;

[Trait("Category", "Fast")]
public sealed class CameraCaptureGalleryServiceTests : IDisposable
{
    private readonly string _tempDirectory;

    public CameraCaptureGalleryServiceTests()
    {
        _tempDirectory = Path.Combine(Path.GetTempPath(), "FujifierGalleryTests_" + Guid.NewGuid().ToString("N"));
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
    public void FilterAndSort_PrunesNonMatchingUnsupportedAndMissingFiles()
    {
        string jpegPath = CreateCapture("FUJI_20240101_120000_000_classic_chrome.jpg", new DateTime(2024, 1, 1, 12, 0, 0, DateTimeKind.Utc));
        CreateCapture("IMG_0001.jpg", new DateTime(2024, 1, 2, 12, 0, 0, DateTimeKind.Utc), content: "not a camera output");
        CreateCapture("FUJI_notes.txt", new DateTime(2024, 1, 3, 12, 0, 0, DateTimeKind.Utc), content: "sidecar");
        var ghost = new FileInfo(Path.Combine(_tempDirectory, "FUJI_20990101_000000_000_ghost.dng"));

        var entries = CameraCaptureGalleryService.FilterAndSort(new[]
        {
            new FileInfo(jpegPath),
            new FileInfo(Path.Combine(_tempDirectory, "IMG_0001.jpg")),
            new FileInfo(Path.Combine(_tempDirectory, "FUJI_notes.txt")),
            ghost
        });

        var entry = Assert.Single(entries);
        Assert.Equal(jpegPath, entry.FilePath);
        Assert.Equal(CameraCaptureKind.Jpeg, entry.Kind);
        Assert.Equal("FUJI_20240101_120000_000_classic_chrome", entry.DisplayName);
    }

    [Fact]
    public void FilterAndSort_OrdersNewestFirstAcrossKinds()
    {
        string jpeg = CreateCapture("FUJI_20240101_120000_000_classic_chrome.jpg", new DateTime(2024, 1, 1, 12, 0, 0, DateTimeKind.Utc), 100);
        string dng = CreateCapture("FUJI_20240102_120000_000_acros.dng", new DateTime(2024, 1, 2, 12, 0, 0, DateTimeKind.Utc), 200);
        string video = CreateCapture("FUJI_VID_20240103_120000_classic_chrome.mp4", new DateTime(2024, 1, 3, 12, 0, 0, DateTimeKind.Utc), 300);

        var entries = CameraCaptureGalleryService.FilterAndSort(new[]
        {
            new FileInfo(jpeg),
            new FileInfo(dng),
            new FileInfo(video)
        });

        Assert.Equal(3, entries.Count);
        Assert.Equal(video, entries[0].FilePath);
        Assert.Equal(dng, entries[1].FilePath);
        Assert.Equal(jpeg, entries[2].FilePath);
        Assert.Equal(CameraCaptureKind.Video, entries[0].Kind);
        Assert.Equal(CameraCaptureKind.Dng, entries[1].Kind);
        Assert.Equal(CameraCaptureKind.Jpeg, entries[2].Kind);
        Assert.Equal(300, entries[0].FileSizeBytes);
        Assert.Equal(200, entries[1].FileSizeBytes);
        Assert.Equal(100, entries[2].FileSizeBytes);
    }

    [Fact]
    public void GetCaptures_MissingDirectory_ReturnsEmpty()
    {
        string missing = Path.Combine(_tempDirectory, "does-not-exist");
        var service = new CameraCaptureGalleryService(missing);

        var entries = service.GetCaptures();

        Assert.Empty(entries);
    }

    [Fact]
    public void GetCaptures_EnumeratesOnlyTopLevelFujiOutputs()
    {
        CreateCapture("FUJI_20240101_120000_000_classic_chrome.jpg", new DateTime(2024, 1, 1, 12, 0, 0, DateTimeKind.Utc));
        CreateCapture("FUJI_20240102_120000_000_classic_chrome_stack.dng", new DateTime(2024, 1, 2, 12, 0, 0, DateTimeKind.Utc));

        string nestedFolder = Path.Combine(_tempDirectory, "nested");
        Directory.CreateDirectory(nestedFolder);
        CreateCapture(Path.Combine("nested", "FUJI_20240103_120000_000_nested.jpg"), new DateTime(2024, 1, 3, 12, 0, 0, DateTimeKind.Utc));

        var service = new CameraCaptureGalleryService(_tempDirectory);

        var entries = service.GetCaptures();

        Assert.Equal(2, entries.Count);
        Assert.Equal("FUJI_20240102_120000_000_classic_chrome_stack", entries[0].DisplayName);
        Assert.Equal("FUJI_20240101_120000_000_classic_chrome", entries[1].DisplayName);
    }

    [Fact]
    public void GetCaptures_DefaultServiceReadsResolverDocumentsDirectoryNotCache()
    {
        string documents = Path.Combine(_tempDirectory, "documents");
        string cache = Path.Combine(_tempDirectory, "cache");
        Directory.CreateDirectory(documents);
        Directory.CreateDirectory(cache);
        File.WriteAllText(Path.Combine(documents, "FUJI_20240101_120000_000_classic_chrome.jpg"), "documents");
        File.WriteAllText(Path.Combine(cache, "FUJI_20240102_120000_000_acros.dng"), "cache");

        Func<string>? previous = DialogService.PlatformStagingDirectoryResolver;
        try
        {
            DialogService.PlatformStagingDirectoryResolver = () => documents;

            var entries = new CameraCaptureGalleryService().GetCaptures();

            var entry = Assert.Single(entries);
            Assert.Equal(Path.Combine(documents, "FUJI_20240101_120000_000_classic_chrome.jpg"), entry.FilePath);
            Assert.Equal(CameraCaptureKind.Jpeg, entry.Kind);
            Assert.True(File.Exists(Path.Combine(cache, "FUJI_20240102_120000_000_acros.dng")));
        }
        finally
        {
            DialogService.PlatformStagingDirectoryResolver = previous;
        }
    }

    [Theory]
    [InlineData("FUJI_20240101_120000_000_x.jpg", CameraCaptureKind.Jpeg)]
    [InlineData("FUJI_20240101_120000_000_x.jpeg", CameraCaptureKind.Jpeg)]
    [InlineData("FUJI_20240101_120000_000_x.dng", CameraCaptureKind.Dng)]
    [InlineData("FUJI_VID_20240101_120000_x.mp4", CameraCaptureKind.Video)]
    [InlineData("FUJI_VID_20240101_120000_x.mov", CameraCaptureKind.Video)]
    public void ClassifyKind_MapsSupportedExtensions(string fileName, CameraCaptureKind expected)
    {
        Assert.Equal(expected, CameraCaptureGalleryService.ClassifyKind(fileName));
    }

    [Theory]
    [InlineData("FUJI_notes.txt")]
    [InlineData("FUJI_archive.zip")]
    [InlineData("")]
    public void ClassifyKind_RejectsUnsupportedNames(string fileName)
    {
        Assert.Null(CameraCaptureGalleryService.ClassifyKind(fileName));
    }

    [Fact]
    public void TryReadPixelDimensions_ReadsLargestTiffImageIncludingSubIfd()
    {
        string path = Path.Combine(_tempDirectory, "FUJI_20240101_120000_000_tiff.dng");
        using (var stream = new MemoryStream())
        using (var writer = new BinaryWriter(stream, new UTF8Encoding(false), leaveOpen: true))
        {
            // Little-endian TIFF header, IFD0 at byte 8.
            writer.Write((byte)'I');
            writer.Write((byte)'I');
            writer.Write((ushort)42);
            writer.Write((uint)8);

            // IFD0: a 160x120 thumbnail plus one SubIFD at byte 50.
            writer.Write((ushort)3);
            WriteIfdEntry(writer, 256, 3, 1, 160);
            WriteIfdEntry(writer, 257, 3, 1, 120);
            WriteIfdEntry(writer, 330, 4, 1, 50);
            writer.Write((uint)0);

            // SubIFD: the full-resolution 640x480 image.
            writer.Write((ushort)2);
            WriteIfdEntry(writer, 256, 3, 1, 640);
            WriteIfdEntry(writer, 257, 3, 1, 480);
            writer.Write((uint)0);

            File.WriteAllBytes(path, stream.ToArray());
        }

        Assert.True(CameraCaptureGalleryService.TryReadPixelDimensions(path, CameraCaptureKind.Dng,
            out int width, out int height));
        Assert.Equal(640, width);
        Assert.Equal(480, height);

        var entry = Assert.Single(CameraCaptureGalleryService.FilterAndSort(new[] { new FileInfo(path) }));
        Assert.Equal(640, entry.PixelWidth);
        Assert.Equal(480, entry.PixelHeight);
    }

    private static void WriteIfdEntry(BinaryWriter writer, ushort tag, ushort type, uint count, uint value)
    {
        writer.Write(tag);
        writer.Write(type);
        writer.Write(count);
        writer.Write(value);
    }

    private string CreateCapture(string relativeName, DateTime writeTimeUtc, int sizeBytes = 64, string content = "capture")
    {
        string path = Path.Combine(_tempDirectory, relativeName);
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? _tempDirectory);

        var bytes = new byte[sizeBytes];
        for (int i = 0; i < bytes.Length; i++)
        {
            bytes[i] = (byte)(i % 251);
        }
        File.WriteAllBytes(path, sizeBytes == 64 ? System.Text.Encoding.ASCII.GetBytes(content.PadRight(sizeBytes, ' ')) : bytes);
        File.SetLastWriteTimeUtc(path, writeTimeUtc);
        return path;
    }
}

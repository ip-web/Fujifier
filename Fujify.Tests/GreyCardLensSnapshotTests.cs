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
using System.Runtime.InteropServices;
using Fujify.Services.PhotoEditor;
using Xunit.Abstractions;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// S-L3: the shipped lensfun snapshot is the manifest's snapshot,
    /// and the FFI parses it to the same camera, lens and mount counts.
    /// </summary>
    [Trait("Category", "Native")]
    public class GreyCardLensSnapshotTests
    {
        private readonly ITestOutputHelper _output;

        public GreyCardLensSnapshotTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public void ManifestAndShippedAssetsAgree()
        {
            LensfunDataService.Snapshot? manifest = LensfunDataService.ReadManifest();
            Assert.NotNull(manifest);
            Assert.Equal(56, manifest!.Files);
            Assert.Equal(1062, manifest.Cameras);
            Assert.Equal(1580, manifest.Lenses);
            Assert.Equal(52, manifest.Mounts);
            Assert.False(string.IsNullOrWhiteSpace(manifest.Commit));
            Assert.Equal(64, manifest.AssetSha256.Length);
        }

        [Fact]
        public void ExtractionIsVerifiedAndComplete()
        {
            string? directory = LensfunDataService.EnsureInstalled();
            Assert.NotNull(directory);
            Assert.True(Directory.Exists(directory));
            Assert.Equal(56, Directory.GetFiles(directory!, "*.xml").Length);
            Assert.True(File.Exists(Path.Combine(directory!, ".ready")));
            Assert.True(File.Exists(Path.Combine(directory!, "CC-BY-SA-3.0.txt")));
            Assert.True(File.Exists(Path.Combine(directory!, "LENSFUN_SNAPSHOT.json")));
            Assert.True(new FileInfo(Path.Combine(directory!, "CC-BY-SA-3.0.txt")).Length > 20000);
        }

        [Fact]
        public void NativeDatabaseLoadsTheSnapshot()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? directory = LensfunDataService.EnsureInstalled();
            Assert.NotNull(directory);
            LensfunDataService.Snapshot? manifest = LensfunDataService.ReadManifest();
            Assert.NotNull(manifest);

            var options = new GreyCardNative.GcEngineOptions
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcEngineOptions>(),
                AbiVersion = GreyCardNative.AbiVersion
            };
            byte[] error = new byte[1024];
            Assert.Equal(
                GreyCardNative.Ok,
                GreyCardNative.gc_engine_create(
                    ref options, out IntPtr engine, error, (UIntPtr)error.Length));
            try
            {
                int code = GreyCardNative.gc_lens_database_set(
                    engine, directory!, out GreyCardNative.GcLensDbInfo info,
                    error, (UIntPtr)error.Length);
                Assert.True(
                    code == GreyCardNative.Ok,
                    GreyCardNative.ErrorText(error));
                Assert.Equal(manifest.Cameras, (int)info.Cameras);
                Assert.Equal(manifest.Lenses, (int)info.Lenses);
                Assert.Equal(manifest.Mounts, (int)info.Mounts);
            }
            finally
            {
                GreyCardNative.gc_engine_destroy(engine);
            }
        }

        [Fact]
        public void AnIncompleteDirectoryIsRejected()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string empty = Path.Combine(Path.GetTempPath(), "fujify-empty-lensfun-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(empty);
            try
            {
                var options = new GreyCardNative.GcEngineOptions
                {
                    StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcEngineOptions>(),
                    AbiVersion = GreyCardNative.AbiVersion
                };
                byte[] error = new byte[1024];
                Assert.Equal(
                    GreyCardNative.Ok,
                    GreyCardNative.gc_engine_create(
                        ref options, out IntPtr engine, error, (UIntPtr)error.Length));
                try
                {
                    int code = GreyCardNative.gc_lens_database_set(
                        engine, empty, out _, error, (UIntPtr)error.Length);
                    Assert.NotEqual(GreyCardNative.Ok, code);
                    Assert.False(string.IsNullOrWhiteSpace(GreyCardNative.ErrorText(error)));
                }
                finally
                {
                    GreyCardNative.gc_engine_destroy(engine);
                }
            }
            finally
            {
                try { Directory.Delete(empty, recursive: true); } catch { }
            }
        }
    }
}

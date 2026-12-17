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
using System.Runtime.InteropServices;
using Fujify.Services.PhotoEditor;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// S-L3: the snapshot's parse cost and retained memory, measured in
    /// Release on a quiet machine. The numbers are reported, not gated;
    /// the research snapshot measured 42–50 ms and about 4 MB.
    /// </summary>
    [Trait("Category", "Study")]
    public class GreyCardLensStudyTests
    {
        private readonly ITestOutputHelper _output;

        public GreyCardLensStudyTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public void DatabaseLoadTimeAndMemory()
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
            var process = Process.GetCurrentProcess();
            for (int run = 0; run < 3; run++)
            {
                process.Refresh();
                long before = process.WorkingSet64;
                Assert.Equal(
                    GreyCardNative.Ok,
                    GreyCardNative.gc_engine_create(
                        ref options, out IntPtr engine, error, (UIntPtr)error.Length));
                try
                {
                    var watch = Stopwatch.StartNew();
                    int code = GreyCardNative.gc_lens_database_set(
                        engine, directory!, out GreyCardNative.GcLensDbInfo info,
                        error, (UIntPtr)error.Length);
                    watch.Stop();
                    Assert.Equal(GreyCardNative.Ok, code);
                    process.Refresh();
                    long after = process.WorkingSet64;
                    _output.WriteLine(
                        $"run {run + 1}: {watch.Elapsed.TotalMilliseconds:F1} ms, " +
                        $"working set +{(after - before) / (1024.0 * 1024.0):F1} MB, " +
                        $"{info.Cameras}/{info.Lenses}/{info.Mounts}");
                }
                finally
                {
                    GreyCardNative.gc_engine_destroy(engine);
                }
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
            _output.WriteLine(
                $"manifest: {manifest.Cameras} cameras, {manifest.Lenses} lenses, " +
                $"{manifest.Mounts} mounts, {manifest.Files} files");
        }
    }
}

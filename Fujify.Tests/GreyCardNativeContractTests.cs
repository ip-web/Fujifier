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
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    [Trait("Category", "Slow")]
    public class GreyCardNativeContractTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public GreyCardNativeContractTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public void AbiVersionAndPing()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            Assert.Equal(GreyCardNative.AbiVersion, GreyCardNative.gc_abi_version());
            Assert.Equal(GreyCardNative.PingValue, GreyCardNative.gc_ping());
        }

        [Fact]
        public void FilmEffectsCapabilityReportsTheThreeEffects()
        {
            // Asking for no effect is always supported, library or not.
            Assert.True(GreyCardNative.SupportsFilmEffects(0));
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;

            uint bits = GreyCardNative.gc_film_effects_capability();
            Assert.Equal(GreyCardNative.FilmEffectsCapability, bits);
            Assert.True(GreyCardNative.SupportsFilmEffects(GreyCardNative.FilmHalation));
            Assert.True(GreyCardNative.SupportsFilmEffects(GreyCardNative.FilmDiffusion));
            Assert.True(GreyCardNative.SupportsFilmEffects(GreyCardNative.FilmWbCrossover));
            Assert.True(GreyCardNative.SupportsFilmEffects(GreyCardNative.FilmEffects));
            // Exactly the three bits: no other effect is claimed.
            Assert.Equal(
                GreyCardNative.FilmHalation |
                GreyCardNative.FilmDiffusion |
                GreyCardNative.FilmWbCrossover,
                bits);
        }

        [Fact]
        public void BuildFingerprintMatchesTheCheckedInSource()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            Assert.NotNull(GreyCardNative.ExpectedBuildFingerprint);
            Assert.True(
                GreyCardNative.VerifyBuildFingerprint(out string? expected, out string? actual),
                $"stale greycard_ffi.dll: library '{actual}', source '{expected}'");
            Assert.Equal(expected, actual);
        }

        [Fact]
        public async Task ErrorBufferOnMissingFile()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            await using var engine = new GreyCardRenderEngine();
            Assert.True(engine.Capabilities.IsAvailable);
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(
                () => engine.OpenAsync("missing-greycard.raw"));
            Assert.False(string.IsNullOrWhiteSpace(ex.Message));
        }

        [Fact]
        public async Task PreviewBufferTooSmallReportsRequiredSize()
        {
            string? root = FindRepoRoot();
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            await using var engine = new GreyCardRenderEngine();
            using var opened = await engine.OpenAsync(raw, new RenderOpenOptions(DecodeFullResolution: true));
            var image = Assert.IsType<GreyCardOpenImage>(opened);

            var desc = new GreyCardNative.GcPreviewDesc
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcPreviewDesc>(),
                AbiVersion = GreyCardNative.AbiVersion,
                TargetWidth = 64,
                TargetHeight = 48,
                Format = 1
            };
            var info = new GreyCardNative.GcPreviewInfo
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcPreviewInfo>(),
                AbiVersion = GreyCardNative.AbiVersion
            };
            byte[] error = new byte[512];
            IntPtr dst = Marshal.AllocHGlobal(16);
            try
            {
                int code = GreyCardNative.gc_preview(
                    engine.HandleForTests, image.Handle, ref desc, dst, (UIntPtr)16,
                    ref info, error, (UIntPtr)error.Length);
                Assert.Equal(GreyCardNative.ErrBufferTooSmall, code);
                Assert.Equal(64UL * 48 * 4, info.RequiredSize);
                Assert.False(string.IsNullOrWhiteSpace(GreyCardNative.ErrorText(error)));
            }
            finally
            {
                Marshal.FreeHGlobal(dst);
            }
        }

        [Fact]
        public async Task OpenMetadataMatchesFujifyDecode()
        {
            string? root = FindRepoRoot();
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            if (!TestRequirements.RepoRoot(_output, root)) return;

            foreach (string name in new[] { "Canon-EOS-D60.CRW", "Fujifilm-X-T4.RAF" })
            {
                string raw = Path.Combine(root, "test_files", name);
                if (!File.Exists(raw)) continue;

                var (ok, fujify, error) = await DngLabNative.DecodeLinearRgbAsync(raw, maxEdge: 0);
                Assert.True(ok && fujify != null, error);

                await using var engine = new GreyCardRenderEngine();
                using var opened = await engine.OpenAsync(raw, new RenderOpenOptions(DecodeFullResolution: true));
                var metadata = opened.Metadata;
                Assert.Equal(fujify!.Width, metadata.Width);
                Assert.Equal(fujify.Height, metadata.Height);
                Assert.Equal(fujify.Orientation, metadata.Orientation);
                Assert.False(string.IsNullOrWhiteSpace(metadata.CameraMake));
                Assert.False(string.IsNullOrWhiteSpace(metadata.CameraModel));

                string fujiName = RawMetadataReader.TryGetCameraMakeAndModel(raw) ?? string.Empty;
                string greyName = (metadata.CameraMake + " " + metadata.CameraModel).Trim();
                Assert.Contains(Normalize(metadata.CameraModel), Normalize(fujiName), StringComparison.Ordinal);
                Assert.False(string.IsNullOrWhiteSpace(greyName));
            }
        }

        [Theory]
        [InlineData("Canon-EOS-D60.CRW")]
        [InlineData("Fujifilm-X-T4.RAF")]
        public async Task ReducedOpenHoldsLessThanFullAndMetadataHoldsNothing(string name)
        {
            string? root = FindRepoRoot();
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", name);
            if (!TestRequirements.Fixture(_output, raw)) return;

            await using var engine = new GreyCardRenderEngine();
            using var full = await engine.OpenAsync(raw, new RenderOpenOptions(DecodeFullResolution: true));
            ulong fullBytes = GreyCardNative.gc_image_memory(((GreyCardOpenImage)full).Handle);

            using var reduced = await engine.OpenAsync(raw, new RenderOpenOptions(MaxEdge: 1600));
            var reducedImage = Assert.IsType<GreyCardOpenImage>(reduced);
            ulong reducedBytes = GreyCardNative.gc_image_memory(reducedImage.Handle);

            using var metadata = await engine.OpenAsync(raw, new RenderOpenOptions(MaxEdge: 0));
            var metadataImage = Assert.IsType<GreyCardOpenImage>(metadata);
            ulong metadataBytes = GreyCardNative.gc_image_memory(metadataImage.Handle);

            _output.WriteLine(
                "{0}: full {1:N0} B ({2}x{3}), reduced {4:N0} B ({5}x{6}), metadata {7:N0} B",
                name, fullBytes, full.Metadata.DisplayWidth, full.Metadata.DisplayHeight,
                reducedBytes, reducedImage.Metadata.DisplayWidth, reducedImage.Metadata.DisplayHeight,
                metadataBytes);

            Assert.True(full.Metadata.HasFullResolution);
            Assert.False(reducedImage.Metadata.HasFullResolution);
            Assert.Equal(full.Metadata.Width, reducedImage.Metadata.Width);
            Assert.True(Math.Max(reducedImage.Metadata.DisplayWidth, reducedImage.Metadata.DisplayHeight) <= 1600);
            Assert.True(reducedBytes > 0);
            Assert.True(reducedBytes < fullBytes);
            Assert.Equal(0UL, metadataBytes);
        }

        [Fact]
        public async Task FactoryUsesGreyCardPreviewWhenNativeIsPresent()
        {
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;

            await using var engine = RenderEngineFactory.Create();
            Assert.True(engine.Capabilities.IsAvailable);
            Assert.True(engine.Capabilities.SupportsPreview);
            Assert.Null(engine.Capabilities.FallbackReason);

            using var image = await engine.OpenAsync(raw, new RenderOpenOptions(MaxEdge: 256));
            var frame = await engine.RenderPreviewAsync(
                image, new RawEditParameters { FilmProfile = FilmProfileId.FLog2Flat },
                0f, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint,
                new RenderPreviewRequest());
            Assert.True(frame.BgraBytes.Length > 0);
        }

        [Fact]
        public async Task ImageDisposeWaitsForTheNativeGate()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            await using var engine = new GreyCardRenderEngine();
            var opened = await engine.OpenAsync(raw, new RenderOpenOptions(MaxEdge: 256));
            var image = Assert.IsType<GreyCardOpenImage>(opened);
            object gate = engine.NativeGateForTests;

            var finished = new ManualResetEventSlim();
            var thread = new Thread(() =>
            {
                image.Dispose();
                finished.Set();
            })
            {
                IsBackground = true
            };

            lock (gate)
            {
                thread.Start();
                // Wait until the dispose thread is actually blocked on the
                // gate (a thread waiting on a Monitor reports WaitSleepJoin).
                var watch = Stopwatch.StartNew();
                while ((thread.ThreadState & System.Threading.ThreadState.WaitSleepJoin) == 0 &&
                       watch.ElapsedMilliseconds < 10_000)
                {
                    Thread.Yield();
                }
                Assert.True(
                    (thread.ThreadState & System.Threading.ThreadState.WaitSleepJoin) != 0,
                    $"Dispose thread is {thread.ThreadState}, not blocked on the gate.");
                Assert.False(finished.IsSet,
                    "Dispose released the image while a native pass held the gate.");
            }

            Assert.True(finished.Wait(TimeSpan.FromSeconds(30)));
            thread.Join();
        }

        private static string Normalize(string text)
        {
            Span<char> buffer = stackalloc char[text.Length];
            int n = 0;
            foreach (char c in text)
            {
                if (char.IsLetterOrDigit(c)) buffer[n++] = char.ToLowerInvariant(c);
            }
            return new string(buffer[..n]);
        }

        private static string? FindRepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                if (Directory.Exists(Path.Combine(dir.FullName, "test_files")) &&
                    File.Exists(Path.Combine(dir.FullName, "FujifyNET.sln")))
                {
                    return dir.FullName;
                }
                dir = dir.Parent;
            }
            return null;
        }
    }
}

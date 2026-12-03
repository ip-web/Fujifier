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
using System.Threading.Tasks;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Xunit;

namespace Fujify.Tests
{
    public class GreyCardNativeContractTests : IClassFixture<GcAfterClassFixture>
    {
        [Fact]
        public void AbiVersionAndPing()
        {
            if (!GreyCardNative.IsAvailable) return;
            Assert.Equal(1u, GreyCardNative.gc_abi_version());
            Assert.Equal(GreyCardNative.PingValue, GreyCardNative.gc_ping());
        }

        [Fact]
        public async Task ErrorBufferOnMissingFile()
        {
            if (!GreyCardNative.IsAvailable) return;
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
            if (root == null || !GreyCardNative.IsAvailable) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!File.Exists(raw)) return;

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
            if (root == null || !GreyCardNative.IsAvailable) return;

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

        [Fact]
        public async Task FactoryFallbackCoversOpenOnlyGreyCard()
        {
            string? root = FindRepoRoot();
            if (root == null) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!File.Exists(raw)) return;

            string? old = Environment.GetEnvironmentVariable(RenderEngineFactory.EnvironmentVariable);
            try
            {
                Environment.SetEnvironmentVariable(RenderEngineFactory.EnvironmentVariable, "GreyCard");
                await using var engine = RenderEngineFactory.Create();
                Assert.True(engine.Capabilities.IsAvailable);
                Assert.NotNull(engine.Capabilities.FallbackReason);
                using var image = await engine.OpenAsync(raw, new RenderOpenOptions(MaxEdge: 256));
                var frame = await engine.RenderPreviewAsync(
                    image, new RawEditParameters { FilmProfile = FilmProfileId.FLog2Flat },
                    0f, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint,
                    new RenderPreviewRequest());
                Assert.True(frame.BgraBytes.Length > 0);
            }
            finally
            {
                Environment.SetEnvironmentVariable(RenderEngineFactory.EnvironmentVariable, old);
            }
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

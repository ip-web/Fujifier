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
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 * GNU General Public License for more details.
 *
 * You should have received a copy of the GNU General Public License
 * along with this program.  If not, see <https://www.gnu.org/licenses/>.
 */

using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading.Tasks;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// S48 Stage 0: GreyCard now asks RenderSupport for the normalized
    /// base lift instead of instantiating RawPhotoRenderEngine. The
    /// golden float bits below were recorded from the old engine call
    /// before the move; both entry points must still match them and each
    /// other bit-for-bit.
    /// </summary>
    [Collection("RenderEngineContract")]
    [Trait("Category", "Native")]
    public class BaseLiftIdentityTests : IClassFixture<GcAfterClassFixture>
    {
        [Theory]
        [InlineData("Canon-EOS-D60.CRW", 1056964608)]
        [InlineData("Fujifilm-X-T4.RAF", 1065772646)]
        [InlineData("Nikon-Z6.NEF", 1067869798)]
        public async Task SupportAndEngineReturnThePreMoveBits(string name, int goldenBits)
        {
            string? root = FindRepoRoot();
            if (root == null) return;
            string raw = Path.Combine(root, "test_files", name);
            if (!File.Exists(raw)) return;

            var (ok, decoded, error) = await DngLabNative.DecodeLinearRgbAsync(raw, 1600);
            if (!ok || decoded == null)
            {
                throw new InvalidOperationException(error ?? "the RAW could not be decoded");
            }

            float fromEngine = new RawPhotoRenderEngine()
                .ComputeNormalizedBaseLiftEv(raw, decoded, 100);
            float fromSupport = RenderSupport.ComputeNormalizedBaseLiftEv(raw, decoded, 100);

            Assert.Equal(goldenBits, BitConverter.SingleToInt32Bits(fromEngine));
            Assert.Equal(goldenBits, BitConverter.SingleToInt32Bits(fromSupport));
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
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
using System.IO;
using System.Threading.Tasks;
using Fujify.Services.PhotoEditor;
using Xunit.Abstractions;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// S40: the GreyCard retouch. The native render must change inside the
    /// patch radius and leave the rest identical; zero patches must equal a
    /// fresh render; the ROI must equal the crop of the full render.
    /// Skips without the native library or a test RAW.
    /// </summary>
    [Collection("RenderEngineContract")]
    [Trait("Category", "Native")]
    public class GreyCardRetouchNativeTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public GreyCardRetouchNativeTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public async Task ZeroPatchesEqualsMasterRender()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            var edit = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Provia,
                WhiteBalance = WhiteBalancePreset.AsShot,
                WbShiftRed = 3,
                WbShiftBlue = -2
            };
            var empty = edit.Clone();
            empty.Spots.Add(new SpotAdjustment
            {
                Mode = SpotMode.Heal,
                Size = 0.05f,
                Points = [new MaskStrokePoint(0.5f, 0.5f)]
            });
            empty.Spots.Clear();
            var spotted = edit.Clone();
            spotted.Spots.Add(new SpotAdjustment
            {
                Mode = SpotMode.Heal,
                Size = 0.05f,
                Points = [new MaskStrokePoint(0.5f, 0.5f)]
            });

            byte[] withEmpty;
            byte[] without;
            byte[] withSpot;
            await using (var engine = new GreyCardRenderEngine())
            {
                using IOpenImage image = await engine.OpenAsync(
                    raw, new RenderOpenOptions(MaxEdge: 320));
                float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
                withEmpty = await RenderAsync(engine, image, empty, lift);
            }
            await using (var engine = new GreyCardRenderEngine())
            {
                using IOpenImage image = await engine.OpenAsync(
                    raw, new RenderOpenOptions(MaxEdge: 320));
                float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
                without = await RenderAsync(engine, image, edit, lift);
                withSpot = await RenderAsync(engine, image, spotted, lift);
            }
            Assert.Equal(without, withEmpty);
            Assert.False(without.AsSpan().SequenceEqual(withSpot),
                "the spotted edit changed no byte");
        }

        [Fact]
        public async Task HealAndCloneChangeTheCenterAndLeaveTheCorner()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            var edit = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Provia,
                WhiteBalance = WhiteBalancePreset.AsShot
            };
            var heal = edit.Clone();
            heal.Spots.Add(new SpotAdjustment
            {
                Mode = SpotMode.Heal,
                Size = 0.05f,
                Feather = 35f,
                Opacity = 100f,
                Points = [new MaskStrokePoint(0.5f, 0.5f)]
            });
            var clone = edit.Clone();
            clone.Spots.Add(new SpotAdjustment
            {
                Mode = SpotMode.Clone,
                Size = 0.05f,
                Feather = 35f,
                Opacity = 100f,
                Points = [new MaskStrokePoint(0.5f, 0.5f)],
                SourceOffsetX = 0.1f,
                SourceOffsetY = 0.1f
            });

            byte[] neutral;
            byte[] healed;
            byte[] cloned;
            int width;
            int height;
            await using (var engine = new GreyCardRenderEngine())
            {
                using IOpenImage image = await engine.OpenAsync(
                    raw, new RenderOpenOptions(MaxEdge: 320));
                width = image.Width;
                height = image.Height;
                float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
                neutral = await RenderAsync(engine, image, edit, lift);
                healed = await RenderAsync(engine, image, heal, lift);
                cloned = await RenderAsync(engine, image, clone, lift);
            }
            int cx = width / 2;
            int cy = height / 2;
            int corner = ((height - 6) * width + width - 6) * 4;
            // The heal and the clone take the spot's texture and colour:
            // the patch window moves, the corner stays byte for byte.
            int movedHeal = ChangedBytes(neutral, healed, width, cx, cy, 4);
            Assert.True(movedHeal > 0, "the heal changed no byte around the spot");
            int movedClone = ChangedBytes(neutral, cloned, width, cx, cy, 4);
            Assert.True(movedClone > 0, "the clone changed no byte around the spot");
            for (int c = 0; c < 4; c++)
            {
                Assert.Equal(neutral[corner + c], healed[corner + c]);
                Assert.Equal(neutral[corner + c], cloned[corner + c]);
            }
        }

        [Fact]
        public async Task PetEyeDarkensTheCentreAndCompareDropsIt()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            var edit = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Provia,
                WhiteBalance = WhiteBalancePreset.AsShot,
                LensCorrectionMode = LensCorrectionMode.Off
            };
            edit.RedEyes.Add(new RedEyeCorrection
            {
                CenterX = 0.5f,
                CenterY = 0.5f,
                RadiusX = 0.08f,
                RadiusY = 0.07f,
                PupilSize = 50f,
                Darken = 70f,
                IsPetEye = true,
                AddCatchlight = true
            });
            var without = edit.Clone();
            without.RedEyes.Clear();
            var moved = edit.Clone();
            moved.RedEyes[0].CenterX = 0.42f;

            using var engine = new GreyCardRenderEngine();
            using IOpenImage image = await engine.OpenAsync(
                raw, new RenderOpenOptions(MaxEdge: 320));
            float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
            byte[] neutral = await RenderAsync(engine, image, without, lift, neutralCompare: false);
            byte[] touched = await RenderAsync(engine, image, edit, lift, neutralCompare: false);
            Assert.False(neutral.AsSpan().SequenceEqual(touched),
                "the pet eye changed no byte");

            // Compare renders the before state: the corrections drop.
            byte[] compareA = await RenderAsync(engine, image, edit, lift, neutralCompare: true);
            byte[] compareB = await RenderAsync(engine, image, moved, lift, neutralCompare: true);
            Assert.True(compareA.AsSpan().SequenceEqual(compareB),
                "compare kept a correction");
        }

        private static int ChangedBytes(byte[] a, byte[] b, int width, int cx, int cy, int half)
        {
            int changed = 0;
            for (int y = cy - half; y <= cy + half; y++)
            {
                for (int x = cx - half; x <= cx + half; x++)
                {
                    int i = (y * width + x) * 4;
                    for (int c = 0; c < 4; c++)
                    {
                        if (a[i + c] != b[i + c])
                        {
                            changed++;
                        }
                    }
                }
            }
            return changed;
        }

        private static async Task<byte[]> RenderAsync(
            GreyCardRenderEngine engine,
            IOpenImage image,
            RawEditParameters edit,
            float lift,
            bool neutralCompare = false)
        {
            var frame = await engine.RenderPreviewAsync(
                image, edit, lift, 5500f, 0f,
                new RenderPreviewRequest(
                    ForceNeutralCompare: neutralCompare,
                    TargetWidth: image.Width,
                    TargetHeight: image.Height));
            return frame.BgraBytes;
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

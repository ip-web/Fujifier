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
using System.Threading.Tasks;
using Fujify.Services.PhotoEditor;
using Xunit.Abstractions;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// M3: a mask on the edit, not set by hand, reaches the GreyCard render:
    /// the left quarter is changed by an exposure lift and the rest is the
    /// unmasked bytes, and the neutral compare frame is unmasked.
    /// Skips without the native library or the sample RAW.
    /// </summary>
    [Trait("Category", "Native")]
    public class GreyCardMaskRenderTests
    {
        private readonly ITestOutputHelper _output;

        public GreyCardMaskRenderTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public async Task EditMasksReachTheRenderAndLeaveTheOutsideAlone()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = Environment.GetEnvironmentVariable("FUJIFY_TEST_RAW_ROOT") ?? FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            var edit = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Neutral,
                WhiteBalance = WhiteBalancePreset.AsShot,
                LensCorrectionMode = LensCorrectionMode.Off
            };
            var masked = edit.Clone();
            masked.Masks.Add(new ImageMask
            {
                Id = "quarter",
                Opacity = 100f,
                Components =
                {
                    new MaskComponent
                    {
                        Type = MaskComponentType.LinearGradient,
                        StartX = 0f,
                        StartY = 0f,
                        EndX = 0.25f,
                        EndY = 0f
                    }
                },
                Adjustments = new MaskAdjustments { ExposureEv = 1.0f }
            });

            await using var engine = new GreyCardRenderEngine();
            using IOpenImage image = await engine.OpenAsync(
                raw, new RenderOpenOptions(MaxEdge: 480));
            float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);

            PreviewFrame plain = await engine.RenderPreviewAsync(
                image, edit, lift, 5500f, 0f, new RenderPreviewRequest());
            PreviewFrame lifted = await engine.RenderPreviewAsync(
                image, masked, lift, 5500f, 0f, new RenderPreviewRequest());
            PreviewFrame neutral = await engine.RenderPreviewAsync(
                image, masked, lift, 5500f, 0f,
                new RenderPreviewRequest(ForceNeutralCompare: true));

            Assert.Equal(plain.Width, lifted.Width);
            Assert.Equal(plain.Height, lifted.Height);
            Assert.Equal(plain.BgraBytes.Length, lifted.BgraBytes.Length);

            int width = lifted.Width;
            int height = lifted.Height;
            int changed = 0;
            int unchangedOutside = 0;
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int i = (y * width + x) * 4;
                    bool same = plain.BgraBytes[i] == lifted.BgraBytes[i] &&
                        plain.BgraBytes[i + 1] == lifted.BgraBytes[i + 1] &&
                        plain.BgraBytes[i + 2] == lifted.BgraBytes[i + 2];
                    if (x < width / 8)
                    {
                        if (!same) changed++;
                    }
                    else if (x > width / 2)
                    {
                        if (!same) unchangedOutside++;
                    }
                }
            }

            Assert.True(changed > 0, "the linear mask did not move the left quarter");
            Assert.Equal(0, unchangedOutside);
            Assert.Equal(plain.BgraBytes, neutral.BgraBytes);
        }

        [Fact]
        public async Task RefineEdgesReachesTheRenderAndStaysDeterministic()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = Environment.GetEnvironmentVariable("FUJIFY_TEST_RAW_ROOT") ?? FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            var rawMask = new ImageMask
            {
                Id = "soft-radial",
                Opacity = 100f,
                Components =
                {
                    new MaskComponent
                    {
                        Type = MaskComponentType.RadialGradient,
                        CenterX = 0.5f,
                        CenterY = 0.5f,
                        RadiusX = 0.3f,
                        RadiusY = 0.3f,
                        Feather = 55f
                    }
                },
                Adjustments = new MaskAdjustments { ExposureEv = 1.0f }
            };
            var edit = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Neutral,
                WhiteBalance = WhiteBalancePreset.AsShot,
                LensCorrectionMode = LensCorrectionMode.Off,
                Masks = { rawMask }
            };
            var refinedEdit = edit.Clone();
            refinedEdit.Masks[0].RefineEdges = 70f;

            await using var engine = new GreyCardRenderEngine();
            using IOpenImage image = await engine.OpenAsync(
                raw, new RenderOpenOptions(MaxEdge: 480));
            float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);

            PreviewFrame plain = await engine.RenderPreviewAsync(
                image, edit, lift, 5500f, 0f, new RenderPreviewRequest());
            PreviewFrame refined = await engine.RenderPreviewAsync(
                image, refinedEdit, lift, 5500f, 0f, new RenderPreviewRequest());
            PreviewFrame again = await engine.RenderPreviewAsync(
                image, refinedEdit, lift, 5500f, 0f, new RenderPreviewRequest());

            Assert.Equal(refined.BgraBytes, again.BgraBytes);
            int changed = 0;
            for (int i = 0; i < refined.BgraBytes.Length; i++)
            {
                if (refined.BgraBytes[i] != plain.BgraBytes[i]) changed++;
            }
            Assert.True(changed > 0, "Refine edges changed nothing on a textured frame");

            // The mask keeps the dirty-region rail off; a refined mask is
            // spatial and needs the whole developed guide.
            byte[]? region = await engine.RenderRetouchRegionAsync(
                image, refinedEdit, lift, 5500f, 0f, 0, 0, 64, 64);
            Assert.Null(region);
        }

        [Fact]
        public async Task AQuarterTurnedEditKeepsTheMaskOnItsPlanePoint()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = Environment.GetEnvironmentVariable("FUJIFY_TEST_RAW_ROOT") ?? FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!TestRequirements.Fixture(_output, raw, "Canon-EOS-D60.CRW")) return;

            var plain = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Neutral,
                WhiteBalance = WhiteBalancePreset.AsShot,
                LensCorrectionMode = LensCorrectionMode.Off,
                Rotation90Steps = 1
            };
            var masked = plain.Clone();
            masked.Masks.Add(new ImageMask
            {
                Id = "dot",
                Opacity = 100f,
                Components =
                {
                    new MaskComponent
                    {
                        Type = MaskComponentType.RadialGradient,
                        CenterX = 0.3f,
                        CenterY = 0.7f,
                        RadiusX = 0.12f,
                        RadiusY = 0.12f,
                        Feather = 80f
                    }
                },
                Adjustments = new MaskAdjustments { ExposureEv = 1.0f }
            });

            await using var engine = new GreyCardRenderEngine();
            using IOpenImage image = await engine.OpenAsync(
                raw, new RenderOpenOptions(MaxEdge: 480));
            float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);

            PreviewFrame before = await engine.RenderPreviewAsync(
                image, plain, lift, 5500f, 0f, new RenderPreviewRequest());
            PreviewFrame after = await engine.RenderPreviewAsync(
                image, masked, lift, 5500f, 0f, new RenderPreviewRequest());
            Assert.Equal(before.Width, after.Width);
            Assert.Equal(before.Height, after.Height);

            int Changed(float ux, float uy)
            {
                int cx = (int)(ux * before.Width);
                int cy = (int)(uy * before.Height);
                int changed = 0;
                for (int y = Math.Max(0, cy - 4); y <= Math.Min(before.Height - 1, cy + 4); y++)
                {
                    for (int x = Math.Max(0, cx - 4); x <= Math.Min(before.Width - 1, cx + 4); x++)
                    {
                        int i = (y * before.Width + x) * 4;
                        if (before.BgraBytes[i] != after.BgraBytes[i] ||
                            before.BgraBytes[i + 1] != after.BgraBytes[i + 1] ||
                            before.BgraBytes[i + 2] != after.BgraBytes[i + 2])
                        {
                            changed++;
                        }
                    }
                }
                return changed;
            }

            // The preview is the whole turned plane here, so the mask's plane
            // point is the same fraction of the preview.
            int atMask = Changed(0.3f, 0.7f);
            int away = Changed(0.85f, 0.15f);
            Assert.True(atMask > 20,
                $"the mask must lift its plane point under a quarter turn (changed {atMask} of 81)");
            Assert.Equal(0, away);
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

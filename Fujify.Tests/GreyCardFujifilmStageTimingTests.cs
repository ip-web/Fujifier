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
using Fujify.Services.PhotoEditor;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// S33 desktop measurement of the ACROS filter and the Color Chrome
    /// pass. Gated by FUJIFY_S33_TIMING=1 because the 45 MP buffers are
    /// large; both stage exports are diagnostic only. The ACROS stage
    /// includes the clone the real develop makes; Color Chrome works in
    /// place, and the diagnostic runs both on one thread.
    /// </summary>
    [Collection("RenderEngineContract")]
    [Trait("Category", "Study")]
    public class GreyCardFujifilmStageTimingTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public GreyCardFujifilmStageTimingTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public void AcrosAndColorChrome_At12And24And45Megapixels()
        {
            if (Environment.GetEnvironmentVariable("FUJIFY_S33_TIMING") != "1") return;
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;

            (string Label, uint Stage, float Amount)[] stages =
            {
                ("copy baseline", GreyCardNative.DebugStageCopy, 0f),
                ("ACROS red", GreyCardNative.DebugStageMonoFilter, 1f),
                ("color chrome 1.0", GreyCardNative.DebugStageColorChrome, 1f)
            };

            foreach (var (name, width, height) in GreyCardStageTimingSupport.Sizes)
            {
                foreach (var (label, stage, amount) in stages)
                {
                    var buffer = new float[width * height * 3];
                    Fill(buffer, width, height);
                    GreyCardStageTimingSupport.WarmUp(stage, amount, 0f, Fill);
                    var (ms, peak) = GreyCardStageTimingSupport.RunStage(
                        buffer, width, height, stage, amount);
                    _output.WriteLine(
                        "S33 timing {0} ({1}x{2}) {3}: {4:F1} ms, peak working set +{5:F1} MB",
                        name, width, height, label, ms, peak);
                    GreyCardStageTimingSupport.Collect();
                }
            }
        }

        private static void Fill(float[] buffer, int width, int height)
        {
            uint seed = 0x0BAD_F00D;
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int i = (y * width + x) * 3;
                    seed = seed * 1_664_525 + 1_013_904_223;
                    float noise = ((seed >> 8) / 16_777_215f - 0.5f) * 0.06f;
                    float gradient = 0.55f * (y / (float)height) + 0.15f * (x / (float)width);
                    float r = Math.Clamp(gradient + noise, 0.01f, 0.95f);
                    float g = Math.Clamp(0.65f * gradient + noise, 0.01f, 0.95f);
                    float b = Math.Clamp(0.45f * gradient + noise, 0.01f, 0.95f);
                    buffer[i] = r;
                    buffer[i + 1] = g;
                    buffer[i + 2] = b;
                }
            }
        }

    }
}

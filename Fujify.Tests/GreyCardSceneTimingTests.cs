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
    /// S32 desktop measurement of dehaze, black and white and grading.
    /// Gated by FUJIFY_S32_TIMING=1 because the 45 MP buffers are large;
    /// the stage export is diagnostic only and the app never calls it.
    /// </summary>
    [Collection("RenderEngineContract")]
    [Trait("Category", "Study")]
    public class GreyCardSceneTimingTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public GreyCardSceneTimingTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public void SceneStages_At12And24And45Megapixels()
        {
            if (Environment.GetEnvironmentVariable("FUJIFY_S32_TIMING") != "1") return;
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;

            (string Name, uint Stage, float Amount)[] stages =
            {
                ("copy baseline", GreyCardNative.DebugStageCopy, 0f),
                ("dehaze +80", GreyCardNative.DebugStageDehaze, 0.8f),
                ("black and white", GreyCardNative.DebugStageOklabBw, 1f),
                ("grading", GreyCardNative.DebugStageGrading, 1f)
            };

            foreach (var (name, width, height) in GreyCardStageTimingSupport.Sizes)
            {
                var buffer = new float[width * height * 3];
                _output.WriteLine(
                    "S32 timing {0} ({1}x{2}), buffer {3:F1} MB",
                    name, width, height, buffer.Length * sizeof(float) / 1048576.0);
                foreach (var (stageName, stage, amount) in stages)
                {
                    FillWorking(buffer, width, height);
                    GreyCardStageTimingSupport.WarmUp(stage, 1f, 0f, FillWorking);
                    var (ms, peak) = GreyCardStageTimingSupport.RunStage(
                        buffer, width, height, stage, amount);
                    _output.WriteLine(
                        "S32 timing {0} {1}: {2:F1} ms, peak working set +{3:F1} MB",
                        name, stageName, ms, peak);
                }
                GreyCardStageTimingSupport.Collect();
            }
        }

        /// <summary>
        /// A hazy landscape: a broad sky-to-ground gradient, a fine
        /// grating and deterministic noise, in linear working values.
        /// </summary>
        private static void FillWorking(float[] buffer, int width, int height)
        {
            uint seed = 0x51ED_270B;
            for (int y = 0; y < height; y++)
            {
                float horizon = y / (float)Math.Max(1, height - 1);
                for (int x = 0; x < width; x++)
                {
                    int i = (y * width + x) * 3;
                    seed = seed * 1_664_525 + 1_013_904_223;
                    float noise = ((seed >> 8) / 16_777_215f - 0.5f) * 0.03f;
                    float grating = 0.03f * MathF.Sin(2f * MathF.PI * x / 9f);
                    float baseValue = 0.22f + 0.20f * horizon;
                    float v = Math.Clamp(baseValue + noise + grating, 0.01f, 0.9f);
                    buffer[i] = v * 1.02f;
                    buffer[i + 1] = v;
                    buffer[i + 2] = v * 0.98f;
                }
            }
        }

    }
}

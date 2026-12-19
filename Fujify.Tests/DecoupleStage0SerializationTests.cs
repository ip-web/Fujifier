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
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Fujify.Services.PhotoEditor;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// S48 Stage 0: moving the retouch, lens-blur and export models to
    /// their own files must not change the saved edit JSON or any
    /// persisted enum number. The JSON golden below was recorded before
    /// the move; the enums are persisted as numbers.
    /// </summary>
    [Trait("Category", "Fast")]
    public class DecoupleStage0SerializationTests
    {
        [Fact]
        public void MovedModelsKeepTheirSavedJsonAndEnumNumbers()
        {
            string json = JsonSerializer.Serialize(Representative());
            string hash = Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();

            // The film-effects block is always serialized now, neutral too.
            Assert.Equal(
                "7136420f772c9c826d27a39869e9320b3d27103d0ad5b7bdd402fdfa80654ade",
                hash);
            Assert.Contains("\"Spots\":[{\"Id\":\"spot-1\",\"Mode\":2", json, StringComparison.Ordinal);
            Assert.Contains("\"Points\":[{\"X\":0.25,\"Y\":0.5}]", json, StringComparison.Ordinal);
            Assert.Contains("\"LensBlur\":{\"Enabled\":true,\"Amount\":70,\"Boost\":30,\"Transition\":40,\"Shape\":3", json, StringComparison.Ordinal);

            // Persisted enum numbers: never reorder or renumber these.
            Assert.Equal(0, (int)SpotMode.Remove);
            Assert.Equal(1, (int)SpotMode.Heal);
            Assert.Equal(2, (int)SpotMode.Clone);
            Assert.Equal(3, (int)SpotMode.Fill);
            Assert.Equal(0, (int)FocusShape.Auto);
            Assert.Equal(1, (int)FocusShape.Round);
            Assert.Equal(2, (int)FocusShape.Wide);
            Assert.Equal(3, (int)FocusShape.Tall);
            Assert.Equal(0, (int)PhotoExportFormat.Jpeg);
            Assert.Equal(1, (int)PhotoExportFormat.Heic);
            Assert.Equal(2, (int)PhotoExportFormat.Tiff);
            Assert.Equal(3, (int)PhotoExportFormat.Dng);
            Assert.Equal(4, (int)PhotoExportFormat.Png);
            Assert.Equal(0, (int)EditorPostExportAction.DoNothing);
            Assert.Equal(1, (int)EditorPostExportAction.OpenFolder);
            Assert.Equal(2, (int)EditorPostExportAction.OpenImage);
        }

        private static RawEditParameters Representative()
        {
            var edit = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Provia,
                LutStrength = 100f,
                WhiteBalance = WhiteBalancePreset.AsShot
            };
            edit.Spots.Add(new SpotAdjustment
            {
                Id = "spot-1",
                Mode = SpotMode.Clone,
                Points = [new MaskStrokePoint(0.25f, 0.5f)],
                Size = 0.03f,
                Feather = 40f,
                Opacity = 90f,
                SourceOffsetX = 0.1f,
                SourceOffsetY = -0.2f
            });
            edit.RedEyes.Add(new RedEyeCorrection
            {
                Id = "eye-1",
                CenterX = 0.2f,
                CenterY = 0.3f,
                RadiusX = 0.02f,
                RadiusY = 0.03f,
                PupilSize = 60f,
                Darken = 50f,
                IsPetEye = true,
                AddCatchlight = false,
                CatchlightOffsetX = -0.1f,
                CatchlightOffsetY = -0.2f
            });
            edit.LensBlur.Enabled = true;
            edit.LensBlur.Amount = 70f;
            edit.LensBlur.Boost = 30f;
            edit.LensBlur.Transition = 40f;
            edit.LensBlur.Shape = FocusShape.Tall;
            edit.LensBlur.FocusX = 0.4f;
            edit.LensBlur.FocusY = 0.6f;
            edit.LensBlur.FocusRadius = 0.3f;
            edit.LensBlur.FocusMaskId = "mask-1";
            return edit;
        }
    }
}

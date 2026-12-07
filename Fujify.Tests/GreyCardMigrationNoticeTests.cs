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

using System.Collections.Generic;
using Fujify.Services.PhotoEditor;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Step 5: the migration notice lists the Fujify-only fields the edit
    /// still carries. These tests prove the field list is complete and
    /// that a neutral edit produces no notice.
    /// </summary>
    [Trait("Category", "Fast")]
    public class GreyCardMigrationNoticeTests
    {
        [Fact]
        public void InertFieldNamesListsRetiredAndOldOnlyFields()
        {
            var edit = new RawEditParameters
            {
                SharpenDetail = 70f,
                Sharpness = 50f,
                NoiseReduction = 30f,
                Grain = EffectStrength.Strong,
                GrainAmount = 40f,
                GrainSizeNumeric = 60f,
                GrainRoughness = 80f,
                RemoveHotPixels = false,
                WbShiftRed = 4
            };

            IReadOnlyList<string> names = GreyCardMigrationNotice.InertFieldNames(
                edit, GreyCardEditControls.Controls);

            Assert.Contains("SharpenDetail", names);
            Assert.Contains("Sharpness", names);
            Assert.Contains("NoiseReduction", names);
            Assert.Contains("Grain", names);
            Assert.Contains("GrainAmount", names);
            Assert.Contains("GrainSizeNumeric", names);
            Assert.Contains("GrainRoughness", names);
            Assert.Contains("RemoveHotPixels", names);
            Assert.Contains("WbShiftRed", names);
        }

        [Fact]
        public void NeutralEditHasNoInertFields()
        {
            var edit = new RawEditParameters();
            IReadOnlyList<string> names = GreyCardMigrationNotice.InertFieldNames(
                edit, GreyCardEditControls.Controls);
            Assert.Empty(names);
        }
    }
}
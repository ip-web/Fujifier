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
using System.Linq;
using Fujify.Services.PhotoEditor;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Regression coverage for overnight batch 2 (N4-untrusted-input): malformed
    /// preset/XMP/process input must fail normally instead of crashing or
    /// injecting arguments.
    /// </summary>
    [Trait("Category", "Fast")]
    public class UntrustedInputSafetyTests
    {
        [Fact]
        public void LightroomPresetImporter_DeeplyNestedLrTemplate_FailsWithoutStackOverflow()
        {
            string text = "return " + new string('{', 60000) + new string('}', 60000);

            var result = LightroomPresetImporter.ImportFromText(text, "Deep", ".lrtemplate");

            Assert.False(result.Success);
            Assert.Null(result.Recipe);
            Assert.Contains(result.Warnings,
                warning => warning.Contains("nesting", StringComparison.OrdinalIgnoreCase));
        }
    }
}

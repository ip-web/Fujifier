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
using Fujify.ViewModels;
using Xunit;

namespace Fujify.Tests
{
    [Trait("Category", "Fast")]
    public class BatchExportFailureSummaryTests
    {
        [Fact]
        public void FormatBatchExportFailureDetails_NoFailures_IsEmpty()
        {
            Assert.Equal(
                string.Empty,
                PhotoEditorViewModel.FormatBatchExportFailureDetails(
                    Array.Empty<(string FileName, string Error)>()));
        }

        [Fact]
        public void FormatBatchExportFailureDetails_ShowsFirstFewAndCountsTheRest()
        {
            var failures = new List<(string FileName, string Error)>
            {
                ("a.nef", "corrupt RAW"),
                ("b.nef", "disk full"),
                ("c.nef", "unsupported"),
                ("d.nef", "access denied"),
                ("e.nef", "timeout")
            };

            string text = PhotoEditorViewModel.FormatBatchExportFailureDetails(failures);

            Assert.Contains("Failed photos:", text);
            Assert.Contains("a.nef: corrupt RAW", text);
            Assert.Contains("b.nef: disk full", text);
            Assert.Contains("c.nef: unsupported", text);
            Assert.DoesNotContain("d.nef", text);
            Assert.Contains("2 more", text);
        }

        [Fact]
        public void FormatBatchExportFailureDetails_HonoursMaxShown()
        {
            var failures = new List<(string FileName, string Error)>
            {
                ("a.nef", "one"),
                ("b.nef", "two")
            };

            string text = PhotoEditorViewModel.FormatBatchExportFailureDetails(failures, maxShown: 1);

            Assert.Contains("a.nef: one", text);
            Assert.DoesNotContain("b.nef", text);
            Assert.Contains("1 more", text);
        }
    }
}

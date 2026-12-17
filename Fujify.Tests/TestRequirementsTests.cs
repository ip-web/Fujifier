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
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace Fujify.Tests
{
    [Collection("TestRequirements")]
    [Trait("Category", "Fast")]
    public class TestRequirementsTests
    {
        private sealed class CapturingOutput : ITestOutputHelper
        {
            public List<string> Lines { get; } = new();

            public void WriteLine(string message) => Lines.Add(message);

            public void WriteLine(string format, params object[] args) =>
                Lines.Add(string.Format(format, args));
        }

        private static void WithEnvironmentVariable(string name, string? value, Action action)
        {
            string? previous = Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name, value);
            try
            {
                action();
            }
            finally
            {
                Environment.SetEnvironmentVariable(name, previous);
            }
        }

        private static T WithEnvironmentVariable<T>(string name, string? value, Func<T> func)
        {
            string? previous = Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name, value);
            try
            {
                return func();
            }
            finally
            {
                Environment.SetEnvironmentVariable(name, previous);
            }
        }

        private static int CountOf(string key)
        {
            return TestRequirements.RecordedSkips.TryGetValue(key, out int count) ? count : 0;
        }

        [Fact]
        public void Native_Available_ReturnsTrue_AndRecordsNothing()
        {
            var output = new CapturingOutput();
            int before = TestRequirements.RecordedSkipCount;

            bool usable = TestRequirements.Native(output, "GreyCard", available: true);

            Assert.True(usable);
            Assert.Equal(before, TestRequirements.RecordedSkipCount);
            Assert.Empty(output.Lines);
        }

        [Fact]
        public void Native_Unavailable_RecordsSkip_AndWritesOutput()
        {
            WithEnvironmentVariable(TestRequirements.RequireNativeVariable, null, () =>
            {
                var output = new CapturingOutput();
                int before = CountOf("native:GreyCard (test detail)");

                // Deliberate negative probe: keep it out of the runner's ledger
                // so strict mode only reports real skipped dependencies.
                bool usable = WithEnvironmentVariable(TestRequirements.LedgerPathVariable, null, () =>
                    TestRequirements.Native(
                        output, "GreyCard", available: false, detail: "test detail"));

                Assert.False(usable);
                Assert.Equal(before + 1, CountOf("native:GreyCard (test detail)"));
                Assert.Contains(output.Lines, line =>
                    line.Contains("SKIP: native GreyCard (test detail)", StringComparison.Ordinal));
            });
        }

        [Fact]
        public void Native_Unavailable_WithRequireNative_ThrowsInsteadOfSkipping()
        {
            WithEnvironmentVariable(TestRequirements.RequireNativeVariable, "1", () =>
            {
                var output = new CapturingOutput();
                int before = CountOf("native:DngLab");

                var error = Assert.Throws<XunitException>(() =>
                    TestRequirements.Native(output, "DngLab", available: false));

                Assert.Contains("FUJIFY_REQUIRE_NATIVE=1", error.Message, StringComparison.Ordinal);
                Assert.Contains("DngLab", error.Message, StringComparison.Ordinal);
                // A strict failure is a failure, not a skip: it must not be
                // counted in the ledger or the runner's skip summary.
                Assert.Equal(before, CountOf("native:DngLab"));
                Assert.DoesNotContain(output.Lines, line =>
                    line.StartsWith("SKIP:", StringComparison.Ordinal));
            });
        }

        [Fact]
        public void Native_RequireNative_DoesNotAffectAvailableNative()
        {
            WithEnvironmentVariable(TestRequirements.RequireNativeVariable, "1", () =>
            {
                Assert.True(TestRequirements.Native(null, "GreyCard", available: true));
            });
        }

        [Fact]
        public void Fixture_MissingFile_RecordsSkip_EvenWhenNativeIsRequired()
        {
            WithEnvironmentVariable(TestRequirements.RequireNativeVariable, "1", () =>
            {
                string missing = Path.Combine(Path.GetTempPath(),
                    "fujify-missing-" + Guid.NewGuid().ToString("N") + ".arw");
                var output = new CapturingOutput();
                int before = CountOf($"fixture:{Path.GetFileName(missing)} ({missing})");

                bool present = TestRequirements.Fixture(output, missing);

                Assert.False(present);
                Assert.Equal(before + 1,
                    CountOf($"fixture:{Path.GetFileName(missing)} ({missing})"));
                Assert.Contains(output.Lines, line =>
                    line.Contains("SKIP: fixture", StringComparison.Ordinal));
            });
        }

        [Fact]
        public void Fixture_ExistingFile_ReturnsTrue()
        {
            string path = Path.GetTempFileName();
            try
            {
                Assert.True(TestRequirements.Fixture(null, path));
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public void Fixture_NullPath_RecordsSkip()
        {
            int before = CountOf("fixture:unknown fixture");
            Assert.False(TestRequirements.Fixture(null, null));
            Assert.Equal(before + 1, CountOf("fixture:unknown fixture"));
        }

        [Fact]
        public void RepoRoot_Null_RecordsSkip()
        {
            int before = CountOf(
                "fixture:repository test_files root (set FUJIFY_TEST_RAW_ROOT or run from the repository)");
            Assert.False(TestRequirements.RepoRoot(null, null));
            Assert.Equal(before + 1, CountOf(
                "fixture:repository test_files root (set FUJIFY_TEST_RAW_ROOT or run from the repository)"));
        }

        [Fact]
        public void Platform_And_Gpu_Unavailable_AreCountedAsTheirOwnKinds()
        {
            int platformBefore = CountOf("platform:test platform");
            int gpuBefore = CountOf("gpu:test adapter");

            Assert.False(TestRequirements.Platform(null, "test platform", supported: false));
            Assert.False(TestRequirements.Gpu(null, "test adapter", available: false));

            Assert.Equal(platformBefore + 1, CountOf("platform:test platform"));
            Assert.Equal(gpuBefore + 1, CountOf("gpu:test adapter"));
        }

        [Fact]
        public void LedgerFile_ReceivesOneLinePerRecordedSkip()
        {
            string ledger = Path.Combine(Path.GetTempPath(),
                "fujify-ledger-" + Guid.NewGuid().ToString("N") + ".txt");
            try
            {
                WithEnvironmentVariable(TestRequirements.LedgerPathVariable, ledger, () =>
                {
                    WithEnvironmentVariable(TestRequirements.RequireNativeVariable, null, () =>
                    {
                        TestRequirements.Native(null, "LedgerProbe", available: false);
                    });
                });

                string[] lines = File.ReadAllLines(ledger);
                Assert.Contains(lines, line =>
                    line == "SKIP\tnative\tLedgerProbe");
            }
            finally
            {
                File.Delete(ledger);
            }
        }

        [Fact]
        public void DumpSummary_WritesTheAggregatedCounts()
        {
            TextWriter originalOut = Console.Out;
            var captured = new StringWriter();
            Console.SetOut(captured);
            try
            {
                // Deliberate negative probe: keep it out of the runner's ledger
                // so strict mode only reports real skipped dependencies.
                WithEnvironmentVariable(TestRequirements.LedgerPathVariable, null, () =>
                {
                    WithEnvironmentVariable(TestRequirements.RequireNativeVariable, null, () =>
                    {
                        TestRequirements.Native(new CapturingOutput(), "SummaryProbe", available: false);
                    });
                    TestRequirements.DumpSummary();
                });
            }
            finally
            {
                Console.SetOut(originalOut);
            }

            Assert.Contains("[skip-ledger]", captured.ToString(), StringComparison.Ordinal);
            Assert.Contains("native:SummaryProbe", captured.ToString(), StringComparison.Ordinal);
        }
    }
}

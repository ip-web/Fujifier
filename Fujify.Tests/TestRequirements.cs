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
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Text;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace Fujify.Tests
{
    /// <summary>
    /// Skip accounting for tests that cannot run without an optional
    /// dependency: a native library, a RAW fixture, a GPU viewport or a
    /// platform feature.
    ///
    /// xUnit 2 has no dynamic skip, so these tests used to return silently and
    /// a green run could not tell "passed" from "never ran". Every guard now
    /// goes through this class: the reason is counted in a process-wide
    /// ledger, written to <see cref="ITestOutputHelper"/> when the test class
    /// has one, and appended to the file named by FUJIFY_SKIP_LEDGER so
    /// scripts/run-tests-batched.ps1 can aggregate it. A summary is dumped on
    /// process exit, which is the only visible output of a fully skipped run.
    ///
    /// FUJIFY_REQUIRE_NATIVE=1 turns a missing native library (or engine
    /// capability) into an <see cref="XunitException"/>: the test fails
    /// instead of skipping, so CI cannot go green with the native path
    /// untested. Fixture/platform/GPU skips stay skips in that mode; they are
    /// still counted.
    /// </summary>
    internal static class TestRequirements
    {
        internal const string RequireNativeVariable = "FUJIFY_REQUIRE_NATIVE";
        internal const string LedgerPathVariable = "FUJIFY_SKIP_LEDGER";

        private static readonly object Sync = new();
        private static readonly Dictionary<string, int> Counts = new(StringComparer.Ordinal);
        private static int _total;
        private static bool _exitHookInstalled;

        /// <summary>True when the process must fail instead of skipping a native dependency.</summary>
        internal static bool RequireNative =>
            string.Equals(
                Environment.GetEnvironmentVariable(RequireNativeVariable),
                "1",
                StringComparison.Ordinal);

        /// <summary>
        /// Guards a native library, engine or engine capability. Returns true
        /// when it is usable; otherwise records the skip and returns false, or
        /// throws when FUJIFY_REQUIRE_NATIVE=1.
        /// </summary>
        internal static bool Native(
            ITestOutputHelper? output, string component, bool available, string? detail = null)
        {
            if (available)
            {
                return true;
            }

            string reason = WithDetail(component, detail);
            if (RequireNative)
            {
                Record("native", reason);
                output?.WriteLine($"REQUIRED: native {reason} is unavailable.");
                throw new XunitException(
                    $"{RequireNativeVariable}=1 requires the {reason} native dependency, " +
                    "but it is unavailable in this environment. Build/install it or unset the variable.");
            }

            return Unavailable(output, "native", reason);
        }

        /// <summary>
        /// Guards an optional file fixture (a real RAW, LUT or container).
        /// A null path is reported as a missing fixture too.
        /// </summary>
        internal static bool Fixture(
            ITestOutputHelper? output, [NotNullWhen(true)] string? path, string? name = null)
        {
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
            {
                return true;
            }

            string label = name
                ?? (string.IsNullOrEmpty(path) ? "unknown fixture" : Path.GetFileName(path));
            return Unavailable(
                output, "fixture", path == null ? label : $"{label} ({path})");
        }

        /// <summary>Guards the repository root that holds the optional test_files directory.</summary>
        internal static bool RepoRoot(
            ITestOutputHelper? output, [NotNullWhen(true)] string? root)
        {
            if (!string.IsNullOrEmpty(root))
            {
                return true;
            }

            return Unavailable(
                output, "fixture",
                "repository test_files root (set FUJIFY_TEST_RAW_ROOT or run from the repository)");
        }

        /// <summary>Guards a directory fixture.</summary>
        internal static bool DirectoryExists(
            ITestOutputHelper? output, [NotNullWhen(true)] string? path, string? name = null)
        {
            if (!string.IsNullOrEmpty(path) && Directory.Exists(path))
            {
                return true;
            }

            string label = name
                ?? (string.IsNullOrEmpty(path) ? "unknown directory" : path);
            return Unavailable(output, "fixture", $"directory {label}");
        }

        /// <summary>Guards a platform capability (OS, architecture, desktop session).</summary>
        internal static bool Platform(ITestOutputHelper? output, string name, bool supported)
        {
            if (supported)
            {
                return true;
            }

            return Unavailable(output, "platform", name);
        }

        /// <summary>Guards a GPU/Skia viewport capability.</summary>
        internal static bool Gpu(
            ITestOutputHelper? output, string name, bool available, string? detail = null)
        {
            if (available)
            {
                return true;
            }

            return Unavailable(output, "gpu", WithDetail(name, detail));
        }

        /// <summary>Guards a decode that is expected to work once its native guard passed.</summary>
        internal static bool Decoded(
            ITestOutputHelper? output, bool ok, string name, string? error = null)
        {
            if (ok)
            {
                return true;
            }

            return Unavailable(output, "native", WithDetail(name + " decode", error));
        }

        private static bool Unavailable(
            ITestOutputHelper? output, string kind, string reason)
        {
            Record(kind, reason);
            output?.WriteLine($"SKIP: {kind} {reason} is unavailable.");
            return false;
        }

        private static string WithDetail(string name, string? detail) =>
            string.IsNullOrWhiteSpace(detail) ? name : $"{name} ({detail})";

        private static void Record(string kind, string reason)
        {
            string key = kind + ":" + reason;
            lock (Sync)
            {
                _total++;
                Counts.TryGetValue(key, out int count);
                Counts[key] = count + 1;
                InstallExitHook();
            }

            AppendLedgerLine($"SKIP\t{Sanitize(kind)}\t{Sanitize(reason)}");
        }

        private static void InstallExitHook()
        {
            if (_exitHookInstalled)
            {
                return;
            }

            _exitHookInstalled = true;
            AppDomain.CurrentDomain.ProcessExit += (_, _) => DumpSummary();
        }

        /// <summary>
        /// Writes the ledger summary to stdout/stderr and the ledger file. Also
        /// callable from tests; the ProcessExit hook invokes it once.
        /// </summary>
        internal static void DumpSummary()
        {
            string? summary;
            lock (Sync)
            {
                if (_total == 0)
                {
                    return;
                }

                var text = new StringBuilder();
                text.Append("[skip-ledger] ").Append(_total).Append(" skipped test check(s):");
                foreach (KeyValuePair<string, int> pair in
                         Counts.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    text.Append(' ').Append(pair.Key).Append('=').Append(pair.Value);
                }
                summary = text.ToString();
            }

            try
            {
                Console.Out.WriteLine(summary);
                Console.Out.Flush();
            }
            catch
            {
            }
            try
            {
                Console.Error.WriteLine(summary);
                Console.Error.Flush();
            }
            catch
            {
            }

            AppendLedgerLine("SUMMARY\t" + Sanitize(summary));
        }

        private static void AppendLedgerLine(string line)
        {
            string? path = Environment.GetEnvironmentVariable(LedgerPathVariable);
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            try
            {
                File.AppendAllText(path, line + Environment.NewLine);
            }
            catch
            {
                // A broken ledger must never fail a test; the summary still
                // reaches stdout/stderr.
            }
        }

        private static string Sanitize(string value) =>
            value.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');

        /// <summary>Test-only: number of recorded skips in this process.</summary>
        internal static int RecordedSkipCount
        {
            get { lock (Sync) { return _total; } }
        }

        /// <summary>Test-only: snapshot of the recorded skip counts.</summary>
        internal static IReadOnlyDictionary<string, int> RecordedSkips
        {
            get
            {
                lock (Sync)
                {
                    return new Dictionary<string, int>(Counts, StringComparer.Ordinal);
                }
            }
        }

        /// <summary>Test-only: clears the ledger so helper tests stay isolated.</summary>
        internal static void ResetLedgerForTests()
        {
            lock (Sync)
            {
                Counts.Clear();
                _total = 0;
            }
        }
    }
}

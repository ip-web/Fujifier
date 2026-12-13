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
using System.IO;
using System.Text;
using Fujify.Services.PhotoEditor;

namespace Fujify.Services
{
    /// <summary>
    /// CI-only runtime proof that a head can load greycard_ffi and answer a
    /// call. Runs before any UI and exits; the flag keeps it out of normal
    /// launches.
    /// </summary>
    public static class NativeSelfTest
    {
        public const string EnvironmentVariable = "FUJIFY_NATIVE_SELFTEST";
        public const string CommandLineFlag = "--native-selftest";
        public const string OutputPathVariable = "FUJIFY_NATIVE_SELFTEST_OUT";
        public const string IosOutputFileName = "fujify-selftest.txt";
        public const string LinePrefix = "FUJIFY_SELFTEST";
        public const string EngineName = "GreyCard";
        public const uint ExpectedAbiVersion = GreyCardNative.AbiVersion;

        public interface IProbe
        {
            bool IsAvailable { get; }
            string? LoadError { get; }
            uint AbiVersion { get; }
            string? Fingerprint { get; }
            string? ExpectedFingerprint { get; }
        }

        public sealed record Outcome(bool Ok, uint AbiVersion, string? Fingerprint, string? Reason);

        public static bool IsRequested(string? value = null) =>
            string.Equals(value ?? Environment.GetEnvironmentVariable(EnvironmentVariable), "1", StringComparison.Ordinal);

        // The environment flag is the primary trigger; the launch argument is
        // a fallback for hosts that cannot forward the variable (simulators).
        public static bool IsRequested(string[]? args) =>
            IsRequested() || (args is not null && Array.IndexOf(args, CommandLineFlag) >= 0);

        public static Outcome Evaluate(IProbe probe)
        {
            if (!probe.IsAvailable)
            {
                string detail = string.IsNullOrWhiteSpace(probe.LoadError)
                    ? "the native library is not available"
                    : probe.LoadError!;
                return new(false, 0, null, $"native library failed to load: {detail}");
            }

            uint abi;
            string? fingerprint;
            try
            {
                abi = probe.AbiVersion;
                fingerprint = probe.Fingerprint;
            }
            catch (Exception ex)
            {
                return new(false, 0, null, $"native call failed: {ex.Message}");
            }

            if (abi != ExpectedAbiVersion)
            {
                return new(false, abi, fingerprint, $"abi={abi} expected={ExpectedAbiVersion}");
            }

            if (string.IsNullOrWhiteSpace(fingerprint))
            {
                return new(false, abi, null, "the build fingerprint is empty");
            }

            string expected = probe.ExpectedFingerprint ?? string.Empty;
            if (!string.Equals(expected.Trim(), fingerprint.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return new(false, abi, fingerprint, $"fingerprint '{fingerprint.Trim()}' does not match '{expected.Trim()}'");
            }

            return new(true, abi, fingerprint.Trim().ToLowerInvariant(), null);
        }

        public static string Format(Outcome outcome)
        {
            if (outcome.Ok)
            {
                return $"{LinePrefix} abi={outcome.AbiVersion} fingerprint={outcome.Fingerprint} engine={EngineName}";
            }

            string reason = (outcome.Reason ?? "unknown failure")
                .Replace("\r\n", " ")
                .Replace('\r', ' ')
                .Replace('\n', ' ');
            return $"{LinePrefix} FAIL reason={reason}";
        }

        public static int Run(TextWriter output) => Run(new GreyCardProbe(), output);

        public static int Run(IProbe probe, TextWriter output)
        {
            Outcome outcome = Evaluate(probe);
            string line = Format(outcome);
            output.WriteLine(line);
            output.Flush();
            WriteResult(line, ResolveOutputPath());
            return outcome.Ok ? 0 : 1;
        }

        private static string? ResolveOutputPath()
        {
            string? path = Environment.GetEnvironmentVariable(OutputPathVariable);
            if (!string.IsNullOrWhiteSpace(path))
            {
                return path;
            }

            if (!OperatingSystem.IsIOS())
            {
                return null;
            }

            string baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(baseDir))
            {
                baseDir = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            }
            if (string.IsNullOrEmpty(baseDir))
            {
                baseDir = Path.GetTempPath();
            }
            return Path.Combine(baseDir, "Caches", IosOutputFileName);
        }

        /// <summary>Writes the same line to disk and flushes it so a CI
        /// harness can read it from the app container when stdout is not
        /// observable. Returns the path written, or null on failure.</summary>
        internal static string? WriteResult(string line, string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return null;
            }

            try
            {
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
                using var writer = new StreamWriter(stream, new UTF8Encoding(false));
                writer.WriteLine(line);
                writer.Flush();
                stream.Flush(flushToDisk: true);
                return path;
            }
            catch
            {
                return null;
            }
        }

        private sealed class GreyCardProbe : IProbe
        {
            public bool IsAvailable => GreyCardNative.IsAvailable;
            public string? LoadError => GreyCardNative.LoadError;
            public uint AbiVersion => GreyCardNative.gc_abi_version();
            public string? Fingerprint => GreyCardNative.ActualBuildFingerprint;
            public string? ExpectedFingerprint => GreyCardNative.ExpectedBuildFingerprint;
        }
    }
}
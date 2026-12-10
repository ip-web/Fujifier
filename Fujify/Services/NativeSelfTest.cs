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
            output.WriteLine(Format(outcome));
            output.Flush();
            return outcome.Ok ? 0 : 1;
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
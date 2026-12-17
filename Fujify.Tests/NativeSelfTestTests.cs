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
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Xunit;

namespace Fujify.Tests
{
    [Trait("Category", "Fast")]
    public class NativeSelfTestTests
    {
        // Synthetic on purpose: this test passes it through a fake probe, so it
        // must not have to change whenever the native library is rebuilt. The
        // real library fingerprint is asserted by GreyCardNativeContractTests.
        private const string Fingerprint =
            "00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff";

        private sealed record FakeProbe(
            bool IsAvailable,
            string? LoadError,
            uint AbiVersion,
            string? Fingerprint,
            string? ExpectedFingerprint) : NativeSelfTest.IProbe;

        [Fact]
        public void AvailableLibraryPrintsTheMachineLine()
        {
            var probe = new FakeProbe(true, null, 10, Fingerprint, Fingerprint);
            var output = new StringWriter();

            int exitCode = NativeSelfTest.Run(probe, output);

            Assert.Equal(0, exitCode);
            Assert.Equal(
                "FUJIFY_SELFTEST abi=10 fingerprint=" + Fingerprint + " engine=GreyCard",
                output.ToString().Trim());
        }

        [Fact]
        public void UnavailableLibraryPrintsTheLoaderErrorAndFails()
        {
            var probe = new FakeProbe(
                false,
                "libgreycard_ffi.so: cannot open shared object file: No such file or directory",
                AbiVersion: 0, Fingerprint: null, ExpectedFingerprint: Fingerprint);
            var output = new StringWriter();

            int exitCode = NativeSelfTest.Run(probe, output);

            Assert.Equal(1, exitCode);
            string line = output.ToString().Trim();
            Assert.StartsWith("FUJIFY_SELFTEST FAIL reason=", line);
            Assert.Contains("libgreycard_ffi.so: cannot open shared object file", line);
        }

        [Fact]
        public void AbiMismatchFailsAndNamesBothVersions()
        {
            var probe = new FakeProbe(true, null, 9, Fingerprint, Fingerprint);
            var output = new StringWriter();

            int exitCode = NativeSelfTest.Run(probe, output);

            Assert.Equal(1, exitCode);
            string line = output.ToString().Trim();
            Assert.Contains("abi=9", line);
            Assert.Contains("expected=10", line);
        }

        [Fact]
        public void FingerprintMismatchFailsAndNamesBothValues()
        {
            var probe = new FakeProbe(true, null, 10, "aaaa", Fingerprint);
            var output = new StringWriter();

            int exitCode = NativeSelfTest.Run(probe, output);

            Assert.Equal(1, exitCode);
            string line = output.ToString().Trim();
            Assert.Contains("'aaaa'", line);
            Assert.Contains(Fingerprint, line);
        }

        [Fact]
        public void MissingFingerprintFails()
        {
            var probe = new FakeProbe(true, null, 10, null, Fingerprint);
            var outcome = NativeSelfTest.Evaluate(probe);

            Assert.False(outcome.Ok);
            Assert.Contains("fingerprint", outcome.Reason!);
        }

        [Fact]
        public void IsRequestedOnlyAcceptsOne()
        {
            Assert.True(NativeSelfTest.IsRequested("1"));
            Assert.False(NativeSelfTest.IsRequested("0"));
            Assert.False(NativeSelfTest.IsRequested(""));
        }

        [Fact]
        public void WritesTheResultLineToTheGivenFile()
        {
            string dir = Path.Combine(Path.GetTempPath(), "fujify-selftest-" + Guid.NewGuid().ToString("N"));
            string path = Path.Combine(dir, "Caches", "fujify-selftest.txt");
            try
            {
                string? written = NativeSelfTest.WriteResult("FUJIFY_SELFTEST FAIL reason=x", path);

                Assert.Equal(path, written);
                Assert.Equal("FUJIFY_SELFTEST FAIL reason=x", File.ReadAllText(path).Trim());
            }
            finally
            {
                if (Directory.Exists(dir))
                {
                    Directory.Delete(dir, recursive: true);
                }
            }
        }

        [Fact]
        public void WriteResultIsANoopWithoutAPath()
        {
            Assert.Null(NativeSelfTest.WriteResult("line", null));
            Assert.Null(NativeSelfTest.WriteResult("line", " "));
        }

    }
}

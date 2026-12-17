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
using System.Security.Cryptography;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// Guards the three CC0 RAW samples committed under test_files/ (see
    /// test_files/README.md): they must be present with their documented length
    /// and SHA-256, reachable through the default fixture layout, and described
    /// by the provenance README. Without them the native and RAW-pipeline tests
    /// silently lose their real-RAW coverage.
    /// </summary>
    [Trait("Category", "Fast")]
    public class TestFixtureProvenanceTests
    {
        internal sealed record CommittedFixture(string Name, long Length, string Sha256);

        internal static readonly IReadOnlyList<CommittedFixture> CommittedFixtures = new[]
        {
            new CommittedFixture(
                "Canon-EOS-D60.CRW", 8591234,
                "2b98659ecff170af1dfe44f89b493139e75e995b2979686f6ff0847cfb56b97f"),
            new CommittedFixture(
                "Fujifilm-X-T4.RAF", 26971008,
                "871836938ffa695f4c41765ddb107c2703ce755f7f3ced7e10f9e04746f1734e"),
            new CommittedFixture(
                "Nikon-Z6.NEF", 25994889,
                "8ca94584578b35a422744c1a610174ce37df0691588edfdecaec3111b3fbbb02"),
        };

        private readonly ITestOutputHelper _output;

        public TestFixtureProvenanceTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public void CommittedFixturesHaveTheirDocumentedLengthAndHash()
        {
            string? root = TestPaths.FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;

            foreach (CommittedFixture fixture in CommittedFixtures)
            {
                string path = Path.Combine(root!, "test_files", fixture.Name);
                Assert.True(File.Exists(path), $"missing committed fixture: {path}");
                Assert.Equal(fixture.Length, new FileInfo(path).Length);
                Assert.Equal(fixture.Sha256, Sha256(path));
                _output.WriteLine($"{fixture.Name}: {fixture.Length} bytes, sha256 {fixture.Sha256}");
            }
        }

        [Fact]
        public void CommittedFixturesAreReachableThroughTheDefaultTestLayout()
        {
            foreach (CommittedFixture fixture in CommittedFixtures)
            {
                string? path = TestPaths.TestFile(fixture.Name);
                if (!TestRequirements.Fixture(_output, path, fixture.Name)) return;

                Assert.Equal(fixture.Name, Path.GetFileName(path));
            }
        }

        [Fact]
        public void TestFilesReadmeDocumentsEveryCommittedFixture()
        {
            string? root = TestPaths.FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;

            string readmePath = Path.Combine(root!, "test_files", "README.md");
            Assert.True(File.Exists(readmePath), $"missing provenance README: {readmePath}");
            string readme = File.ReadAllText(readmePath);

            Assert.Contains("CC0 1.0", readme);
            Assert.Contains("raw.pixls.us", readme);
            Assert.Contains("unmodified", readme, StringComparison.OrdinalIgnoreCase);
            foreach (CommittedFixture fixture in CommittedFixtures)
            {
                Assert.Contains(fixture.Name, readme);
                Assert.Contains(fixture.Sha256, readme);
                Assert.Contains(fixture.Length.ToString("N0", System.Globalization.CultureInfo.InvariantCulture), readme);
            }
        }

        private static string Sha256(string path)
        {
            using FileStream stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        }
    }
}

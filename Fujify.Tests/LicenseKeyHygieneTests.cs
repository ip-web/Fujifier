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
using System.Text;
using System.Text.Json;
using Fujify.Services;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// A throwaway signing authority for the license tests. The keypair is generated in memory
    /// on first use; no signing key material is stored in the repository.
    /// </summary>
    internal static class TestLicenseAuthority
    {
        private static readonly Lazy<RSA> SigningKey = new(() => RSA.Create(2048), isThreadSafe: true);

        /// <summary>Public key XML matching the generated keypair (installed through the test seam).</summary>
        internal static string PublicKeyXml
        {
            get
            {
                RSAParameters publicParameters = SigningKey.Value.ExportParameters(includePrivateParameters: false);
                return "<RSAKeyValue><Modulus>"
                    + Convert.ToBase64String(publicParameters.Modulus!)
                    + "</Modulus><Exponent>"
                    + Convert.ToBase64String(publicParameters.Exponent!)
                    + "</Exponent></RSAKeyValue>";
            }
        }

        /// <summary>Signs a Pro payload exactly like the license server does.</summary>
        internal static string Sign(string email)
        {
            var payload = new LicensePayload
            {
                Product = "fujifier",
                Tier = "pro",
                Email = email,
                Issued = DateTime.UtcNow.ToString("yyyy-MM-dd")
            };

            string json = JsonSerializer.Serialize(payload);
            string payloadB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
            byte[] dataBytes = Encoding.UTF8.GetBytes(payloadB64);
            byte[] signature = SigningKey.Value.SignData(dataBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

            return $"FUJIFIER-PRO.{payloadB64}.{Convert.ToBase64String(signature)}";
        }
    }

    /// <summary>
    /// Guard: no private signing key may ever be committed. The production public key in
    /// <see cref="LicenseService"/> is allowed; anything carrying private components is not.
    /// </summary>
    [Trait("Category", "Fast")]
    public class LicenseKeyHygieneTests
    {
        private static readonly string[] PrivateKeyMarkers =
        {
            "BEGIN RSA PRIVATE KEY",
            "BEGIN PRIVATE KEY",
            "BEGIN ENCRYPTED PRIVATE KEY",
            "<D>",
            "<InverseQ>"
        };

        private static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
        {
            "bin", "obj", "target", ".git", "TestResults", "test_files", "fuji_samples",
            "dist", "publish", "vendor"
        };

        [Fact]
        public void NoPrivateSigningKeyIsCommitted()
        {
            string? root = FindRepoRoot();
            Assert.NotNull(root);

            var offences = new List<string>();
            foreach (string file in EnumerateScannedFiles(root!))
            {
                string text;
                try
                {
                    text = File.ReadAllText(file);
                }
                catch
                {
                    continue;
                }

                foreach (string marker in PrivateKeyMarkers)
                {
                    if (text.Contains(marker, StringComparison.OrdinalIgnoreCase))
                    {
                        // The path only: never echo the matching content into a log or report.
                        offences.Add(Path.GetRelativePath(root!, file) + " contains a private-key marker");
                        break;
                    }
                }
            }

            Assert.True(
                offences.Count == 0,
                "Private signing key material must not be committed:" + Environment.NewLine + string.Join(Environment.NewLine, offences));
        }

        private static IEnumerable<string> EnumerateScannedFiles(string root)
        {
            foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                string extension = Path.GetExtension(file);
                if (extension is not (".cs" or ".md" or ".ps1" or ".sh" or ".json" or ".txt"))
                {
                    continue;
                }

                // This guard necessarily spells the markers it looks for.
                if (string.Equals(Path.GetFileName(file), "LicenseKeyHygieneTests.cs", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string relative = Path.GetRelativePath(root, file);
                bool skip = false;
                foreach (string segment in relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                {
                    if (SkippedDirectories.Contains(segment))
                    {
                        skip = true;
                        break;
                    }
                }

                if (!skip) yield return file;
            }
        }

        private static string? FindRepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "FujifyNET.sln")) &&
                    Directory.Exists(Path.Combine(dir.FullName, "Fujify.Tests")))
                {
                    return dir.FullName;
                }
                dir = dir.Parent;
            }
            return null;
        }
    }
}

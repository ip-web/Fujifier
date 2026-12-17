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
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Release signing policy (F-005 Android, F-007 macOS): artifacts that are
    /// debug-signed, ad-hoc signed or unsigned must never be named like a
    /// release, and a tag build must fail closed when the owner-supplied
    /// signing credentials are absent. These are text/AST guards: they never
    /// sign anything and never read a keystore or certificate.
    /// </summary>
    [Trait("Category", "Fast")]
    public class SigningPolicyTests
    {
        [Fact]
        public void WorkflowYamlJobsAreWellFormed()
        {
            string yaml = Read(".github", "workflows", "multiplatform.yml");
            Assert.DoesNotContain("\t", yaml);

            Match jobsHeader = Regex.Match(yaml, @"(?m)^jobs:\s*$");
            Assert.True(jobsHeader.Success, "workflow has no top-level jobs mapping");
            string jobsSection = yaml.Substring(jobsHeader.Index + jobsHeader.Length);
            List<string> jobs = Regex.Matches(jobsSection, @"(?m)^  (?<job>[A-Za-z0-9_-]+):\s*$")
                .Select(match => match.Groups["job"].Value)
                .ToList();
            Assert.Equal(jobs.Count, jobs.Distinct().Count());
            foreach (string expected in new[] { "build-android", "build-macos", "build-ios" })
            {
                Assert.Contains(expected, jobs);
            }

            foreach (string job in jobs)
            {
                string block = JobBlock(jobsSection, job);
                Assert.Matches(@"(?m)^    name:", block);
                Assert.Matches(@"(?m)^    runs-on:", block);
            }

            int opened = Regex.Matches(yaml, @"\$\{\{").Count;
            int closed = Regex.Matches(yaml, @"\}\}").Count;
            Assert.Equal(opened, closed);
        }

        [Fact]
        public void AndroidWorkflowSignsFromSecretsAndFailsClosedOnTags()
        {
            string job = JobBlock(Read(".github", "workflows", "multiplatform.yml"), "build-android");

            foreach (string secret in new[]
                     {
                         "ANDROID_KEYSTORE_BASE64",
                         "ANDROID_KEYSTORE_PASSWORD",
                         "ANDROID_KEY_ALIAS",
                         "ANDROID_KEY_PASSWORD"
                     })
            {
                Assert.Contains($"secrets.{secret}", job);
            }

            // Standard .NET Android signing properties, passed through the environment.
            foreach (string property in new[]
                     {
                         "AndroidKeyStore",
                         "AndroidSigningKeyStore",
                         "AndroidSigningStorePass",
                         "AndroidSigningKeyAlias",
                         "AndroidSigningKeyPass"
                     })
            {
                Assert.Contains(property, job);
            }

            // Tag builds must fail closed, and unsigned builds must not look like releases.
            Assert.Contains("refs/tags/v*", job);
            Assert.Contains("exit 1", job);
            Assert.Contains("debug-signed", job);
            Assert.Contains("apksigner", job);
            Assert.Contains("verify --print-certs", job);
            Assert.Contains("CN=Android Debug", job);

            // No secret values may be echoed.
            Assert.DoesNotMatch(@"(?m)^\s*echo[^\r\n]*\$(ANDROID_KEYSTORE_BASE64|ANDROID_KEYSTORE_PASSWORD|ANDROID_KEY_PASSWORD)\b", job);
        }

        [Fact]
        public void MacOsWorkflowPassesAppleSecretsThroughTheEnvironment()
        {
            string job = JobBlock(Read(".github", "workflows", "multiplatform.yml"), "build-macos");
            Assert.Contains("APPLE_SIGNING_IDENTITY: ${{ secrets.APPLE_SIGNING_IDENTITY }}", job);
            Assert.Contains("APPLE_NOTARY_PROFILE: ${{ secrets.APPLE_NOTARY_PROFILE }}", job);
            Assert.Contains("APPLE_TEAM_ID: ${{ secrets.APPLE_TEAM_ID }}", job);

            // The signing decision lives in package_macos.sh; the workflow only
            // reads the resulting mode to name the uploaded artifact.
            Assert.Contains("macos-signing-mode.txt", job);
            Assert.Contains("steps.mac_signing.outputs.suffix", job);
            Assert.DoesNotContain("codesign", job);
            Assert.DoesNotContain("notarytool", job);
        }

        [Fact]
        public void MacOsReleasePackagingRequiresDeveloperIdSigningAndNotarization()
        {
            string script = Read("package_macos.sh");
            Assert.Contains("APPLE_SIGNING_IDENTITY", script);
            Assert.Contains("APPLE_NOTARY_PROFILE", script);
            Assert.Contains("refs/tags/v*", script);

            // A tag build without credentials exits before packaging anything.
            int guard = script.IndexOf(
                "if [ \"$IS_RELEASE\" = \"true\" ] && [ \"$SIGNING_MODE\" != \"developer-id\" ]; then",
                StringComparison.Ordinal);
            Assert.True(guard >= 0, "missing the release fail-closed guard");
            int guardEnd = script.IndexOf("\nfi", guard, StringComparison.Ordinal);
            Assert.True(guardEnd > guard);
            Assert.Contains("exit 1", script.Substring(guard, guardEnd - guard));

            string signed = FunctionBody(script, "sign_and_notarize");
            Assert.Contains("--options runtime", signed);
            Assert.Contains("--timestamp", signed);
            Assert.Contains("notarytool submit", signed);
            Assert.Contains("--wait", signed);
            Assert.Contains("stapler staple", signed);
            Assert.Contains("stapler validate", signed);
            Assert.Contains("codesign --verify", signed);
            Assert.Contains("spctl --assess", signed);
            Assert.DoesNotContain("--sign -", signed);

            // Hardened runtime needs the .NET JIT entitlement, and it must be
            // applied to both the main executable and the bundle.
            string entitlements = Read("scripts", "macos", "Fujifier.entitlements");
            Assert.Contains("com.apple.security.cs.allow-jit", entitlements);
            Assert.Contains("ENTITLEMENTS_FILE=\"$REPO_ROOT/scripts/macos/Fujifier.entitlements\"", script);
            Assert.True(
                Regex.Matches(script, @"--entitlements ""\$ENTITLEMENTS_FILE""").Count >= 2,
                "the main executable and the app bundle must both be signed with entitlements");
            Assert.Contains("codesign -d --entitlements :-", signed);

            // Hardened-runtime signing is inside-out: nested code first, bundle last.
            int nested = signed.IndexOf("sign_nested_code", StringComparison.Ordinal);
            int bundle = signed.IndexOf("--sign \"$SIGNING_IDENTITY\" \"$APP_DIR\"", StringComparison.Ordinal);
            Assert.True(nested >= 0 && bundle > nested, "nested code must be signed before the app bundle");

            // No failure may be hidden, and --deep must not be used.
            foreach (string line in CodeLines(script))
            {
                if (Regex.IsMatch(line, @"codesign|notarytool|stapler|spctl"))
                {
                    Assert.DoesNotContain("|| true", line);
                }
                Assert.DoesNotContain("--deep", line);
            }
        }

        [Fact]
        public void MacOsAdHocSigningIsOnlyOnTheNonReleasePath()
        {
            string script = Read("package_macos.sh");
            string adhoc = FunctionBody(script, "sign_adhoc");
            Assert.Contains("--sign -", adhoc);
            Assert.Matches(@"(?ms)else\s*\r?\n\s*sign_adhoc\s+""\$APP_DIR""", script);
            Assert.Contains("-adhoc", script);
        }

        [Fact]
        public void MacOsVersionComesFromTheSharedVersionSource()
        {
            string script = Read("package_macos.sh");
            Assert.Contains("get-version.ps1", script);
            Assert.DoesNotContain("dotnet msbuild", script);
        }

        [Fact]
        public void WorkflowArtifactUploadsFailWhenNoFilesAreFound()
        {
            string yaml = Read(".github", "workflows", "multiplatform.yml");
            foreach (string jobName in new[] { "build-macos", "build-android", "build-ios" })
            {
                string job = JobBlock(yaml, jobName);
                int uploads = Regex.Matches(job, @"uses:\s*actions/upload-artifact@").Count;
                int guards = Regex.Matches(job, @"(?m)^\s*if-no-files-found:\s*error\s*$").Count;
                Assert.True(uploads > 0, $"no artifact upload in {jobName}");
                Assert.Equal(uploads, guards);
            }
        }

        [Fact]
        public void UnsignedPackagingScriptsDoNotUseReleaseNames()
        {
            foreach (string file in new[] { "build_macos.ps1", "package_multiplatform.ps1" })
            {
                string script = Read(file);
                Assert.Contains("-unsigned", script);
                Assert.DoesNotContain("Fujifier-v$version-macOS-AppleSilicon.zip", script);
                Assert.DoesNotContain("Fujifier-v$version-macOS-Intel.zip", script);
            }
        }

        [Fact]
        public void AndroidSignatureGuardCanPinTheUploadCertificate()
        {
            string job = JobBlock(Read(".github", "workflows", "multiplatform.yml"), "build-android");
            Assert.Contains("ANDROID_SIGNING_CERT_SHA256", job);
            Assert.Contains("Signer #1 certificate SHA-256 digest", job);

            string mobile = Read("build_mobile.ps1");
            Assert.Contains("ANDROID_SIGNING_CERT_SHA256", mobile);
            Assert.Contains("Signer #1 certificate SHA-256 digest", mobile);
            Assert.Contains("LOCALAPPDATA", mobile);
            Assert.Contains("Sort-Object Version -Descending", mobile);
        }

        [Fact]
        public void ReleaseDetectionUsesTheTagRefRegardlessOfEvent()
        {
            string job = JobBlock(Read(".github", "workflows", "multiplatform.yml"), "build-android");
            Assert.DoesNotContain("github.event_name", job);
            Assert.Contains("refs/tags/v*", job);
        }

        [Fact]
        public void GitIgnoreCoversSigningMaterial()
        {
            string ignore = Read(".gitignore");
            foreach (string pattern in new[] { "*.keystore", "*.jks", "*.p12", "*.mobileprovision" })
            {
                Assert.Contains(pattern, ignore);
            }
        }

        [Fact]
        public void AndroidPackagingScriptsNeverPassTheKeystorePasswordOnTheCommandLine()
        {
            foreach (string file in new[] { "build_mobile.ps1", Path.Combine("scripts", "build_universal_bundle.ps1") })
            {
                string script = Read(file);
                Assert.DoesNotMatch(@"-storepass\s+\$", script);
                Assert.DoesNotMatch(@"-keypass\s+\$", script);
                Assert.Contains("-storepass:env", script);
            }

            string mobile = Read("build_mobile.ps1");
            Assert.Contains("apksigner verify --print-certs", mobile);
            Assert.Contains("CN=Android Debug", mobile);
            Assert.Contains("-debug-signed", mobile);
            Assert.DoesNotMatch(@"(?m)Write-(Host|Output|Warning)[^\r\n]*\$KeystorePass", mobile);
        }

        [Fact]
        public void IosArtifactsNeverClaimToBeSignedReleases()
        {
            string job = JobBlock(Read(".github", "workflows", "multiplatform.yml"), "build-ios");
            Assert.Contains("-iOS-unsigned.ipa", job);
            Assert.Contains("fujify-ios-ipa-unsigned", job);
            Assert.DoesNotContain("Fujifier-v${{ needs.version.outputs.version }}-iOS.ipa", job);

            string mobile = Read("build_mobile.ps1");
            Assert.Contains("-iOS-unsigned.ipa", mobile);
        }

        private static IEnumerable<string> CodeLines(string text)
        {
            return text
                .Split('\n')
                .Select(line => line.TrimEnd('\r'))
                .Where(line => !line.TrimStart().StartsWith("#", StringComparison.Ordinal));
        }

        /// <summary>Extracts one top-level job mapping from the workflow YAML.</summary>
        private static string JobBlock(string yaml, string jobName)
        {
            Match start = Regex.Match(yaml, $@"^  {Regex.Escape(jobName)}:\s*$", RegexOptions.Multiline);
            Assert.True(start.Success, $"job '{jobName}' not found in the workflow");
            int contentStart = start.Index + start.Length;
            Match next = Regex.Match(yaml.Substring(contentStart), @"^  [A-Za-z0-9_-]+:\s*$", RegexOptions.Multiline);
            int end = next.Success ? contentStart + next.Index : yaml.Length;
            return yaml.Substring(start.Index, end - start.Index);
        }

        /// <summary>Extracts a bash function body declared as <c>name() { ... }</c>.</summary>
        private static string FunctionBody(string script, string functionName)
        {
            Match match = Regex.Match(
                script,
                $@"(?ms)^{Regex.Escape(functionName)}\(\)\s*\{{(?<body>.*?)^\}}");
            Assert.True(match.Success, $"function '{functionName}' not found");
            return match.Groups["body"].Value;
        }

        private static string Read(params string[] relativePath)
        {
            return File.ReadAllText(Path.Combine(new[] { FindRepoRoot() }.Concat(relativePath).ToArray()));
        }

        private static string FindRepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "FujifyNET.sln")) &&
                    Directory.Exists(Path.Combine(dir.FullName, ".github", "workflows")))
                {
                    return dir.FullName;
                }
                dir = dir.Parent;
            }
            throw new InvalidOperationException("Repository root (FujifyNET.sln) not found above " + AppContext.BaseDirectory);
        }
    }
}

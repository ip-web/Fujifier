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
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Fujify.Common;
using Fujify.Services;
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

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task ProcessRunner_ArgumentList_RoundTripsQuoteBackslashAndNewlineArguments(bool useAsync)
        {
            string dir = Path.Combine(Path.GetTempPath(), "fujify_argv_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string scriptPath = Path.Combine(dir, "echo-args.ps1");
                File.WriteAllText(scriptPath, string.Join("\n", new[]
                {
                    "param([string]$OutFile)",
                    "$lines = [System.Collections.Generic.List[string]]::new()",
                    "foreach ($a in $args) { $lines.Add([Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes([string]$a))) }",
                    "[System.IO.File]::WriteAllLines($OutFile, $lines, [System.Text.UTF8Encoding]::new($false))"
                }));

                string outputFile = Path.Combine(dir, "argv.txt");
                string hostileName = "photo\" -if \"system('id')\\\\tail\nnext.NEF";
                string hostilePath = Path.Combine(dir, hostileName);
                string trailingBackslash = Path.Combine(dir, "trailing\\");
                if (!OperatingSystem.IsWindows())
                {
                    // On Unix this is a real file name; Windows forbids quotes in file names
                    // but the argv transport still has to preserve the exact string.
                    File.WriteAllText(hostilePath, "x");
                }

                string[] expected = { hostilePath, trailingBackslash, "plain value" };
                var arguments = new List<string>
                {
                    "-NoProfile", "-NonInteractive", "-File", scriptPath, outputFile
                };
                arguments.AddRange(expected);

                var runner = new ProcessRunner();
                var result = useAsync
                    ? await runner.RunAsync("pwsh", arguments)
                    : runner.Run("pwsh", arguments);

                Assert.Equal(0, result.ExitCode);
                Assert.True(File.Exists(outputFile), result.Error);
                string[] actual = File.ReadAllLines(outputFile)
                    .Select(line => Encoding.UTF8.GetString(Convert.FromBase64String(line)))
                    .ToArray();
                Assert.Equal(expected, actual);
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }

        [Fact]
        public void RawConverter_ArgumentList_KeepsHostilePathsAsSingleTokens()
        {
            const string hostileInput = "photo\" -if \"system('id')\\\\tail.NEF";
            const string hostileOutput = "output\" -o \"elsewhere\\\\tail.dng";

            List<string> arguments = RawConverterService.BuildConvertArguments(
                hostileInput, hostileOutput, embedOriginalRaw: true, losslessCompression: true);

            Assert.Equal(new[]
            {
                "convert", "--override", "--compression", "lossless", hostileInput, hostileOutput
            }, arguments);
        }

        [Fact]
        public void QuoteWindowsArgument_EscapesEmbeddedQuoteAndTrailingBackslashes()
        {
            // CommandLineToArgvW rules: a quote is escaped by an odd number of preceding
            // backslashes, and backslashes before the closing quote must be doubled.
            Assert.Equal(
                new[] { '"', 'a', '\\', '\\', '\\', '"', 'b', '"' },
                CrossPlatformLauncher.QuoteWindowsArgument("a\\\"b").ToCharArray());
            Assert.Equal(
                new[] { '"', 'a', '\\', '\\', '"' },
                CrossPlatformLauncher.QuoteWindowsArgument("a\\").ToCharArray());
        }

        [Fact]
        public async Task ProcessRunner_SyncRun_TimeoutKillsTheProcessTreeAndReturnsFailure()
        {
            string dir = Path.Combine(Path.GetTempPath(), "fujify_timeout_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            int[] pids = Array.Empty<int>();
            try
            {
                string childScript = Path.Combine(dir, "wait-child.ps1");
                File.WriteAllText(childScript, string.Join("\n", new[]
                {
                    "$neverSet = [System.Threading.ManualResetEventSlim]::new($false)",
                    "$neverSet.Wait()"
                }));

                string parentScript = Path.Combine(dir, "wait-parent.ps1");
                File.WriteAllText(parentScript, string.Join("\n", new[]
                {
                    "param([string]$PidFile, [string]$ChildScript)",
                    "$child = Start-Process -FilePath (Get-Process -Id $PID).Path -ArgumentList @('-NoProfile','-NonInteractive','-File',$ChildScript) -PassThru",
                    "[System.IO.File]::WriteAllText($PidFile, \"$PID`n$($child.Id)\")",
                    "$neverSet = [System.Threading.ManualResetEventSlim]::new($false)",
                    "$neverSet.Wait()"
                }));

                string pidFile = Path.Combine(dir, "pids.txt");
                var runner = new ProcessRunner(TimeSpan.FromSeconds(5));
                Task<(int ExitCode, string Output, string Error)> runTask = Task.Run(() => runner.Run(
                    "pwsh",
                    new[] { "-NoProfile", "-NonInteractive", "-File", parentScript, pidFile, childScript }));

                Assert.True(SpinWait.SpinUntil(() => File.Exists(pidFile), 15000),
                    "The long-lived child handshake file was not written.");
                pids = File.ReadAllLines(pidFile).Select(int.Parse).ToArray();
                Assert.Equal(2, pids.Length);
                Assert.All(pids, pid => Assert.True(IsProcessAlive(pid), $"PID {pid} should be alive before the timeout."));

                var result = await runTask;

                Assert.Equal(-1, result.ExitCode);
                Assert.Contains("timed out", result.Error, StringComparison.OrdinalIgnoreCase);
                Assert.All(pids, pid => Assert.True(
                    SpinWait.SpinUntil(() => !IsProcessAlive(pid), 5000),
                    $"PID {pid} was still alive after the timeout kill."));
            }
            finally
            {
                foreach (int pid in pids)
                {
                    try
                    {
                        using var leftover = Process.GetProcessById(pid);
                        if (!leftover.HasExited) leftover.Kill(entireProcessTree: true);
                    }
                    catch { }
                }
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }

        [Fact]
        public void ProcessRunner_Timeout_IsFiniteAndConfigurable()
        {
            Assert.True(ProcessRunner.DefaultTimeout > TimeSpan.Zero);
            Assert.Equal(ProcessRunner.DefaultTimeout, new ProcessRunner().Timeout);
            Assert.Throws<ArgumentOutOfRangeException>(() => new ProcessRunner(TimeSpan.Zero));
            Assert.Throws<ArgumentOutOfRangeException>(() => new ProcessRunner(TimeSpan.FromSeconds(-1)));

            var configured = new ProcessRunner(TimeSpan.FromMilliseconds(250));
            Assert.Equal(TimeSpan.FromMilliseconds(250), configured.Timeout);
        }

        [Fact]
        public void AndroidBackupRules_ExcludeSettingsAndAreReferencedByTheManifest()
        {
            string repoRoot = FindRepoRoot();
            string xmlDir = Path.Combine(repoRoot, "Fujify.Android", "Resources", "xml");

            XNamespace android = "http://schemas.android.com/apk/res/android";
            XDocument manifest = XDocument.Load(
                Path.Combine(repoRoot, "Fujify.Android", "Properties", "AndroidManifest.xml"));
            XElement application = manifest.Root!.Element("application")!;
            Assert.Equal("true", (string?)application.Attribute(android + "allowBackup"));
            Assert.Equal("@xml/backup_rules", (string?)application.Attribute(android + "fullBackupContent"));
            Assert.Equal("@xml/data_extraction_rules", (string?)application.Attribute(android + "dataExtractionRules"));

            XDocument backup = XDocument.Load(Path.Combine(xmlDir, "backup_rules.xml"));
            XDocument extraction = XDocument.Load(Path.Combine(xmlDir, "data_extraction_rules.xml"));
            XElement[] backupSections = { backup.Root! };
            XElement[] transferSections = extraction.Root!.Elements().ToArray();
            Assert.Equal(2, transferSections.Length);

            foreach (XElement section in backupSections.Concat(transferSections))
            {
                Assert.Contains(section.Elements("exclude"),
                    e => (string?)e.Attribute("path") == "Fujifier/settings.json");
                Assert.Contains(section.Elements("include"),
                    e => (string?)e.Attribute("path") == "Fujifier/editor-catalog.json");
                Assert.DoesNotContain(section.Elements("include"),
                    e => ((string?)e.Attribute("path") ?? string.Empty).Contains("settings.json", StringComparison.Ordinal));
            }
        }

        [Fact]
        public void DngMetadataEditor_DeepExistingXmp_FallsBackToTheDefaultXmp()
        {
            string deepXmp = BuildDeepXmp(4000);
            Assert.False(DngMetadataEditor.IsXmlWithinNestingLimit(deepXmp, 256));

            string result = DngMetadataEditor.MergeCameraProfilesIntoXmp(
                deepXmp, "FUJIFILM", "X-T5", "Fujifilm X-T5");

            Assert.Contains("UniqueCameraModel>Fujifilm X-T5</", result);
            Assert.Contains("CameraProfiles", result);
            Assert.DoesNotContain("DeepLook", result);
        }

        [Fact]
        public void DngMetadataEditor_DeepSidecarXmp_IsIgnoredWithoutSerializingTheDeepTree()
        {
            string deepSidecar = BuildDeepXmp(4000);

            string result = DngMetadataEditor.MergeCameraProfilesIntoXmp(
                existingXmp: null,
                make: "FUJIFILM",
                model: "X-T5",
                uniqueModel: "Fujifilm X-T5",
                sidecarXmp: deepSidecar);

            Assert.Contains("UniqueCameraModel>Fujifilm X-T5</", result);
            Assert.Contains("CameraProfiles", result);
            Assert.DoesNotContain("DeepLook", result);
        }

        [Fact]
        public void AndroidFileProviderPaths_OnlyExposeTheCameraCaptureRoots()
        {
            string repoRoot = FindRepoRoot();
            XDocument paths = XDocument.Load(
                Path.Combine(repoRoot, "Fujify.Android", "Resources", "xml", "file_paths.xml"));

            Assert.DoesNotContain(paths.Descendants(), e => e.Name.LocalName == "root-path");
            Assert.DoesNotContain(paths.Descendants(), e => e.Name.LocalName == "external-path");
            Assert.DoesNotContain(paths.Descendants(),
                e => (string?)e.Attribute("path") == ".");
            foreach (string root in new[] { "external-files-path", "files-path", "cache-path" })
            {
                XElement element = Assert.Single(paths.Descendants(), e => e.Name.LocalName == root);
                Assert.Equal("Documents", (string?)element.Attribute("path"));
            }
        }

        private static string BuildDeepXmp(int nestingDepth)
        {
            var sb = new StringBuilder();
            sb.Append("<x:xmpmeta xmlns:x='adobe:ns:meta/'>");
            sb.Append("<rdf:RDF xmlns:rdf='http://www.w3.org/1999/02/22-rdf-syntax-ns#'>");
            sb.Append("<rdf:Description rdf:about='' xmlns:crs='http://ns.adobe.com/camera-raw-settings/1.0/' crs:LookName='DeepLook'>");
            for (int i = 0; i < nestingDepth; i++) sb.Append("<n>");
            sb.Append("deep");
            for (int i = 0; i < nestingDepth; i++) sb.Append("</n>");
            sb.Append("</rdf:Description></rdf:RDF></x:xmpmeta>");
            return sb.ToString();
        }

        private static string FindRepoRoot()
        {
            string? dir = AppContext.BaseDirectory;
            while (!string.IsNullOrEmpty(dir))
            {
                if (Directory.Exists(Path.Combine(dir, "Fujify.Android")))
                {
                    return dir;
                }
                dir = Path.GetDirectoryName(dir);
            }

            throw new DirectoryNotFoundException("Could not locate the FujifyNET repository root from the test output directory.");
        }

        private static bool IsProcessAlive(int pid)
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                return !process.HasExited;
            }
            catch (ArgumentException)
            {
                return false;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }
    }
}

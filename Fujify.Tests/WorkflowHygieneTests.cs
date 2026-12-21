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
using System.Xml.Linq;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Workflow supply-chain hygiene: a mutable action tag can change under the
    /// repository, so every action is pinned to a commit SHA, every workflow
    /// declares least-privilege permissions, and Dependabot maintains the pins.
    /// </summary>
    [Trait("Category", "Fast")]
    public class WorkflowHygieneTests
    {
        private static readonly Regex UsesLine = new(@"^\s*(?:-\s*)?uses:\s*(?<target>\S+)", RegexOptions.Multiline);
        private static readonly Regex PinnedAction = new(@"^[^/\s]+/[^@\s]+@[0-9a-f]{40}$");
        private static readonly Regex JobKey = new(@"^  [A-Za-z0-9_-]+:[ \t]*$", RegexOptions.Multiline);
        private static readonly Regex LineContinuation = new(@"\\[ \t]*\r?\n[ \t]*");
        private static readonly Regex DotnetBuildOrPublish = new(@"\bdotnet\s+(?:build|publish)\b(?<arguments>[^\r\n&|;]*)", RegexOptions.Multiline);
        private static readonly Regex TargetFrameworkArgument = new(@"(?:--framework|-f)\s+(?<tfm>[A-Za-z0-9][A-Za-z0-9._-]*)");

        [Fact]
        public void WorkflowActionsArePinnedToCommitShas()
        {
            string root = FindRepoRoot();
            var offenders = new List<string>();
            foreach (string workflow in WorkflowFiles(root))
            {
                string text = File.ReadAllText(workflow);
                foreach (Match match in UsesLine.Matches(text))
                {
                    string target = match.Groups["target"].Value;
                    if (target.StartsWith("./", StringComparison.Ordinal)) continue;
                    if (!PinnedAction.IsMatch(target))
                    {
                        offenders.Add($"{Path.GetFileName(workflow)}: {target}");
                    }
                }
            }

            Assert.True(offenders.Count == 0, "Actions must be pinned to a 40-hex commit SHA: " + string.Join(", ", offenders));
        }

        [Fact]
        public void EveryWorkflowDeclaresLeastPrivilegePermissions()
        {
            string root = FindRepoRoot();
            var offenders = new List<string>();
            foreach (string workflow in WorkflowFiles(root))
            {
                string text = File.ReadAllText(workflow);
                if (!Regex.IsMatch(text, @"^permissions:", RegexOptions.Multiline))
                {
                    offenders.Add(Path.GetFileName(workflow));
                }
            }

            Assert.True(offenders.Count == 0, "Workflows without a top-level permissions block: " + string.Join(", ", offenders));
        }

        [Fact]
        public void DependabotTracksGithubActions()
        {
            string root = FindRepoRoot();
            string dependabot = Path.Combine(root, ".github", "dependabot.yml");
            Assert.True(File.Exists(dependabot), "missing .github/dependabot.yml");
            string text = File.ReadAllText(dependabot);
            Assert.Contains("package-ecosystem: \"github-actions\"", text);
        }

        [Fact]
        public void WindowsHeadSelfTestsWaitForTheGuiProcess()
        {
            string root = FindRepoRoot();
            foreach (string workflow in WorkflowFiles(root))
            {
                string text = File.ReadAllText(workflow);
                // Fujifier.exe is a GUI-subsystem WinExe: the PowerShell call
                // operator returns immediately and leaves $LASTEXITCODE unset,
                // so a self-test must use Start-Process -Wait -PassThru.
                Assert.DoesNotMatch(@"(?m)^\s*&\s+[^\r\n]*\.exe\s*$", text);
            }

            string multiplatform = File.ReadAllText(Path.Combine(root, ".github", "workflows", "multiplatform.yml"));
            Assert.Contains("Start-Process -FilePath \"./publish/win-x64/Fujifier.exe\" -Wait -PassThru", multiplatform);
        }

        [Fact]
        public void AppleHeadsBuildWithTheProjectTargetFrameworks()
        {
            string root = FindRepoRoot();
            string desktopTfm = ReadTargetFramework(Path.Combine(root, "Fujify", "Fujify.csproj"));
            string iosTfm = ReadTargetFramework(Path.Combine(root, "Fujify.iOS", "Fujify.iOS.csproj"));

            // The heads job must build both Apple heads with the TFMs their
            // projects declare: a stale -f net10.0 cannot restore at all.
            string heads = JobSection(ReadWorkflow(root, "greycard-ffi-platforms.yml"), "heads");
            Assert.Contains($"-f {desktopTfm}", heads);
            Assert.Contains($"-f {iosTfm}", heads);
            Assert.DoesNotContain("net10.0", heads);

            string buildIos = JobSection(ReadWorkflow(root, "multiplatform.yml"), "build-ios");
            Assert.Contains($"-f {iosTfm}", buildIos);
            Assert.DoesNotContain("net10.0-ios", buildIos);
        }

        [Fact]
        public void IosSimulatorArchiveIsBuiltAndUploaded()
        {
            string root = FindRepoRoot();
            string apple = JobSection(ReadWorkflow(root, "greycard-ffi-platforms.yml"), "apple");

            // Universal simulator archive: both Rust targets, staged per RID,
            // lipo'd, verified, and uploaded for the Apple heads.
            Assert.Contains("aarch64-apple-ios-sim", apple);
            Assert.Contains("x86_64-apple-ios", apple);
            Assert.Contains("--target aarch64-apple-ios-sim --rid iossim-arm64", apple);
            Assert.Contains("--target x86_64-apple-ios --rid iossim-x64", apple);
            Assert.Contains("lipo -create stage/iossim-arm64/libgreycard_ffi.a stage/iossim-x64/libgreycard_ffi.a", apple);
            Assert.Contains("-output stage/iossim-universal/libgreycard_ffi.a", apple);
            Assert.Contains("verify-greycard-library.py stage/iossim-universal/libgreycard_ffi.a", apple);
            Assert.Contains("name: greycard-ffi-iossim-universal", apple);

            // The heads job hands the artifact to the iOS project under the
            // simulator file name it links for iossimulator RIDs.
            string heads = JobSection(ReadWorkflow(root, "greycard-ffi-platforms.yml"), "heads");
            Assert.Contains("cp artifacts/iossim-universal/libgreycard_ffi.a Fujify.iOS/Frameworks/libgreycard_ffi_sim.a", heads);

            string iosProject = File.ReadAllText(Path.Combine(root, "Fujify.iOS", "Fujify.iOS.csproj"));
            Assert.Contains(@"Frameworks\libgreycard_ffi_sim.a", iosProject);
            Assert.Contains("StartsWith('iossimulator')", iosProject);
        }

        [Fact]
        public void WorkflowIndentationUsesSpaces()
        {
            string root = FindRepoRoot();
            var offenders = new List<string>();
            foreach (string workflow in WorkflowFiles(root))
            {
                // YAML forbids tabs in indentation: one tab invalidates the file.
                if (Regex.IsMatch(File.ReadAllText(workflow), @"(?m)^ *\t"))
                {
                    offenders.Add(Path.GetFileName(workflow));
                }
            }

            Assert.True(offenders.Count == 0, "Tabs in YAML indentation: " + string.Join(", ", offenders));
        }

        [Fact]
        public void WorkflowDotnetTargetFrameworksAreDeclaredByProjects()
        {
            string root = FindRepoRoot();
            SortedSet<string> declared = DeclaredTargetFrameworks(root);
            var occurrences = DotnetTargetFrameworks(root).ToList();

            // Regression: six publish commands kept asking for net10.0 after
            // the projects moved to net11.0, so those heads could not restore.
            Assert.NotEmpty(occurrences);
            var offenders = occurrences
                .Where(occurrence => !declared.Contains(occurrence.Tfm))
                .Select(occurrence => $"{occurrence.File}: -f {occurrence.Tfm}")
                .ToList();
            Assert.True(offenders.Count == 0,
                "Workflow TFMs must match a project TargetFramework (" + string.Join(", ", declared) + "): " + string.Join(", ", offenders));
        }

        [Fact]
        public void IosXcframeworkIsNotProducedOrFetched()
        {
            string root = FindRepoRoot();
            foreach (string workflow in WorkflowFiles(root))
            {
                // Fujify.iOS links the device and simulator .a files as
                // NativeReference; nothing consumes an xcframework.
                Assert.DoesNotContain("xcframework", File.ReadAllText(workflow), StringComparison.OrdinalIgnoreCase);
            }

            string fetch = File.ReadAllText(Path.Combine(root, "scripts", "fetch-greycard-ci-artifacts.ps1"));
            Assert.DoesNotContain("xcframework", fetch, StringComparison.OrdinalIgnoreCase);
        }

        private static string ReadWorkflow(string root, string fileName)
        {
            return File.ReadAllText(Path.Combine(root, ".github", "workflows", fileName));
        }

        private static string JobSection(string workflowText, string jobName)
        {
            string text = workflowText.Replace("\r\n", "\n");
            Match start = Regex.Match(text, "^  " + Regex.Escape(jobName) + @":[ \t]*$", RegexOptions.Multiline);
            Assert.True(start.Success, $"Job '{jobName}' not found in workflow");
            Match next = JobKey.Match(text, start.Index + start.Length);
            int end = next.Success ? next.Index : text.Length;
            return text.Substring(start.Index, end - start.Index);
        }

        private static string ReadTargetFramework(string projectPath)
        {
            XDocument document = XDocument.Load(projectPath);
            XElement? node = document.Descendants("TargetFramework").FirstOrDefault();
            Assert.True(node != null, $"{Path.GetFileName(projectPath)} does not set TargetFramework");
            return node!.Value.Trim();
        }

        private static IEnumerable<(string File, string Tfm)> DotnetTargetFrameworks(string root)
        {
            foreach (string workflow in WorkflowFiles(root))
            {
                // Join bash line continuations so a -f on a wrapped line still
                // belongs to its dotnet command.
                string text = LineContinuation.Replace(File.ReadAllText(workflow), " ");
                foreach (Match command in DotnetBuildOrPublish.Matches(text))
                {
                    foreach (Match flag in TargetFrameworkArgument.Matches(command.Groups["arguments"].Value))
                    {
                        yield return (Path.GetFileName(workflow), flag.Groups["tfm"].Value);
                    }
                }
            }
        }

        private static SortedSet<string> DeclaredTargetFrameworks(string root)
        {
            var declared = new SortedSet<string>(StringComparer.Ordinal);
            foreach (string project in Directory.EnumerateFiles(root, "*.csproj", SearchOption.AllDirectories))
            {
                XDocument document = XDocument.Load(project);
                IEnumerable<XElement> nodes = document.Descendants()
                    .Where(element => element.Name.LocalName is "TargetFramework" or "TargetFrameworks");
                foreach (string tfm in nodes.SelectMany(node => node.Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)))
                {
                    // Skip MSBuild expressions like $(Foo): only literal TFMs can match a workflow flag.
                    if (!tfm.Contains("$(", StringComparison.Ordinal))
                    {
                        declared.Add(tfm);
                    }
                }
            }

            Assert.NotEmpty(declared);
            return declared;
        }

        private static IEnumerable<string> WorkflowFiles(string root)
        {
            string directory = Path.Combine(root, ".github", "workflows");
            return Directory
                .EnumerateFiles(directory)
                .Where(path => path.EndsWith(".yml", StringComparison.OrdinalIgnoreCase) ||
                               path.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase))
                .OrderBy(path => path, StringComparer.Ordinal);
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

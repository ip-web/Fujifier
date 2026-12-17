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
    /// Workflow supply-chain hygiene: a mutable action tag can change under the
    /// repository, so every action is pinned to a commit SHA, every workflow
    /// declares least-privilege permissions, and Dependabot maintains the pins.
    /// </summary>
    [Trait("Category", "Fast")]
    public class WorkflowHygieneTests
    {
        private static readonly Regex UsesLine = new(@"^\s*(?:-\s*)?uses:\s*(?<target>\S+)", RegexOptions.Multiline);
        private static readonly Regex PinnedAction = new(@"^[^/\s]+/[^@\s]+@[0-9a-f]{40}$");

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

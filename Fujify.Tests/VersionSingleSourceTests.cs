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
using System.Xml.Linq;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// The release version lives in Directory.Build.props only. Projects,
    /// heads, scripts and workflows derive it from there, so a repeated
    /// literal is a bug: a bump would silently leave one of them behind.
    /// </summary>
    [Trait("Category", "Fast")]
    public class VersionSingleSourceTests
    {
        private static readonly HashSet<string> ScannedExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".axaml", ".cs", ".csproj", ".iss", ".plist", ".props", ".ps1", ".py", ".sh", ".yml", ".yaml"
        };

        private static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
        {
            ".git", "bin", "dist", "node_modules", "obj", "release", "target", "TestResults"
        };

        // NuGet package versions are unrelated to the release version and may
        // legitimately coincide with it.
        private static readonly HashSet<string> SkippedFileNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "Directory.Packages.props"
        };

        [Fact]
        public void ReleaseVersionAppearsOnlyInDirectoryBuildProps()
        {
            string root = FindRepoRoot();
            string propsPath = Path.Combine(root, "Directory.Build.props");
            string version = ReadProperty(propsPath, "Version");

            Assert.Matches(@"^\d+\.\d+\.\d+$", version);
            Assert.True(int.TryParse(ReadProperty(propsPath, "AndroidVersionCode"), out int androidVersionCode) && androidVersionCode > 0);
            Assert.True(int.TryParse(ReadProperty(propsPath, "IosBuildNumber"), out int iosBuildNumber) && iosBuildNumber > 0);

            var offenders = new List<string>();
            foreach (string file in ScannedFiles(root))
            {
                if (string.Equals(file, propsPath, StringComparison.OrdinalIgnoreCase)) continue;

                int lineNumber = 0;
                foreach (string line in File.ReadLines(file))
                {
                    lineNumber++;
                    if (line.Contains(version, StringComparison.Ordinal))
                    {
                        offenders.Add($"{Path.GetRelativePath(root, file)}:{lineNumber}");
                    }
                }
            }

            Assert.True(
                offenders.Count == 0,
                $"'{version}' must live only in Directory.Build.props, but it also appears in: {string.Join(", ", offenders)}");
        }

        [Fact]
        public void HeadsDeriveStoreVersionsFromDirectoryBuildProps()
        {
            string root = FindRepoRoot();

            string android = File.ReadAllText(Path.Combine(root, "Fujify.Android", "Fujify.Android.csproj"));
            Assert.Contains("<ApplicationVersion>$(AndroidVersionCode)</ApplicationVersion>", android);
            Assert.Contains("<ApplicationDisplayVersion>$(Version)</ApplicationDisplayVersion>", android);

            string ios = File.ReadAllText(Path.Combine(root, "Fujify.iOS", "Fujify.iOS.csproj"));
            Assert.Contains("<ApplicationVersion>$(IosBuildNumber)</ApplicationVersion>", ios);
            Assert.Contains("<ApplicationDisplayVersion>$(Version)</ApplicationDisplayVersion>", ios);

            string iosPlist = File.ReadAllText(Path.Combine(root, "Fujify.iOS", "Info.plist"));
            Assert.DoesNotContain("<key>CFBundleShortVersionString</key>", iosPlist);
            Assert.DoesNotContain("<key>CFBundleVersion</key>", iosPlist);

            string core = File.ReadAllText(Path.Combine(root, "Fujify", "Fujify.csproj"));
            Assert.DoesNotContain("<Version>", core);
            Assert.DoesNotContain("<AssemblyVersion>", core);
            Assert.DoesNotContain("<FileVersion>", core);
        }

        private static string ReadProperty(string propsPath, string name)
        {
            XDocument document = XDocument.Load(propsPath);
            XElement? node = document
                .Descendants(name)
                .FirstOrDefault(element => !string.IsNullOrWhiteSpace(element.Value));
            Assert.True(node != null, $"Directory.Build.props does not set {name}");
            return node!.Value.Trim();
        }

        private static IEnumerable<string> ScannedFiles(string root)
        {
            foreach (string file in Directory.EnumerateFiles(root))
            {
                if (SkippedFileNames.Contains(Path.GetFileName(file))) continue;
                if (ScannedExtensions.Contains(Path.GetExtension(file))) yield return file;
            }

            foreach (string directory in new[] { "Fujify", "Fujify.Android", "Fujify.iOS", "Fujify.Tests", "scripts", Path.Combine(".github", "workflows") })
            {
                string start = Path.Combine(root, directory);
                if (!Directory.Exists(start)) continue;

                foreach (string file in Directory.EnumerateFiles(start, "*", SearchOption.AllDirectories))
                {
                    if (!ScannedExtensions.Contains(Path.GetExtension(file))) continue;
                    if (SkippedFileNames.Contains(Path.GetFileName(file))) continue;
                    if (IsSkipped(root, file)) continue;
                    yield return file;
                }
            }
        }

        private static bool IsSkipped(string root, string file)
        {
            string relative = Path.GetRelativePath(root, file);
            foreach (string segment in relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            {
                if (SkippedDirectories.Contains(segment)) return true;
                if (segment.StartsWith("publish", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private static string FindRepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "FujifyNET.sln")) &&
                    File.Exists(Path.Combine(dir.FullName, "Directory.Build.props")))
                {
                    return dir.FullName;
                }
                dir = dir.Parent;
            }
            throw new InvalidOperationException("Repository root (FujifyNET.sln) not found above " + AppContext.BaseDirectory);
        }
    }
}

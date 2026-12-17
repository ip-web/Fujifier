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
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// Ratchet on process-wide static singletons (<c>MainViewModel.Instance</c>,
    /// <c>LocalizationManager.Instance</c>, <c>LicenseService.Instance</c>, ...).
    /// The project deliberately has no DI container, so the references may only
    /// shrink: pass the dependency explicitly instead of adding a new one, and
    /// lower the baseline when one is removed.
    /// </summary>
    [Trait("Category", "Fast")]
    public class StaticInstanceRatchetTests
    {
        private const string BaselineRelativePath = "Fujify.Tests/Baselines/static-instance-baseline.json";
        private const string UpdateBaselineVariable = "FUJIFY_UPDATE_BASELINE";

        private static readonly string[] ProductionProjects = { "Fujify", "Fujify.Android", "Fujify.iOS" };
        private static readonly string[] IgnoredDirectoryNames = { "bin", "obj" };
        private static readonly string[] GeneratedSuffixes = { ".g.cs", ".g.i.cs", ".designer.cs", ".generated.cs" };

        private static readonly Regex InstanceReference = new(
            @"(?<![A-Za-z0-9_])(?<type>[A-Z][A-Za-z0-9_]*)\.Instance\b",
            RegexOptions.Compiled);

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true,
        };

        private readonly ITestOutputHelper _output;

        public StaticInstanceRatchetTests(ITestOutputHelper output) => _output = output;

        [Fact]
        public void StaticInstanceReferences_DoNotGrow()
        {
            string? root = TestPaths.FindRepoRoot();
            if (root == null)
            {
                Assert.Fail(
                    "The repository root was not found (test_files/ and FujifyNET.sln must be above the test output directory), " +
                    "so the static .Instance ratchet cannot scan the sources.");
                return;
            }

            Dictionary<string, Dictionary<string, int>> actual = CountReferences(root);
            string baselinePath = Path.Combine(root, BaselineRelativePath);

            if (Environment.GetEnvironmentVariable(UpdateBaselineVariable) == "1")
            {
                WriteBaseline(baselinePath, actual);
                _output.WriteLine(
                    $"Rewrote {BaselineRelativePath}: {actual.Count} types, {Total(actual)} references.");
                return;
            }

            (Dictionary<string, Dictionary<string, int>>? baseline, string? error) = ReadBaseline(baselinePath);
            if (baseline == null)
            {
                Assert.Fail(error);
                return;
            }

            var failures = new List<string>();
            foreach ((string type, Dictionary<string, int> files) in actual.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                int newTotal = files.Values.Sum();
                if (!baseline.TryGetValue(type, out Dictionary<string, int>? oldFiles))
                {
                    failures.Add($"new type {type}: 0 -> {newTotal}\n{FormatFiles(files, null)}");
                    continue;
                }

                int oldTotal = oldFiles.Values.Sum();
                if (newTotal > oldTotal)
                {
                    failures.Add($"{type}: {oldTotal} -> {newTotal} (+{newTotal - oldTotal})\n{FormatFiles(files, oldFiles)}");
                }
                else if (newTotal < oldTotal)
                {
                    _output.WriteLine(
                        $"NOTE {type}: {oldTotal} -> {newTotal}; lower the baseline with {UpdateBaselineVariable}=1.");
                }
            }

            foreach ((string type, Dictionary<string, int> oldFiles) in baseline.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                if (!actual.ContainsKey(type))
                {
                    _output.WriteLine(
                        $"NOTE {type}: {oldFiles.Values.Sum()} -> 0; lower the baseline with {UpdateBaselineVariable}=1.");
                }
            }

            Assert.True(
                failures.Count == 0,
                "Static .Instance references grew. Pass the dependency explicitly instead; only if the growth is " +
                $"intentional regenerate the baseline with {UpdateBaselineVariable}=1.\n\n" +
                string.Join("\n\n", failures));
        }

        private static int Total(Dictionary<string, Dictionary<string, int>> counts) =>
            counts.Values.Sum(files => files.Values.Sum());

        private static string FormatFiles(Dictionary<string, int> files, Dictionary<string, int>? baselineFiles)
        {
            var lines = new List<string>();
            foreach ((string file, int count) in files.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                int oldCount = baselineFiles != null && baselineFiles.TryGetValue(file, out int old) ? old : 0;
                if (baselineFiles == null || count > oldCount)
                {
                    lines.Add(baselineFiles == null
                        ? $"  {file}: {count}"
                        : $"  {file}: {oldCount} -> {count}");
                }
            }
            return string.Join("\n", lines);
        }

        private static Dictionary<string, Dictionary<string, int>> CountReferences(string root)
        {
            var counts = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
            foreach (string file in EnumerateSources(root))
            {
                string text = File.ReadAllText(file);
                if (IsGenerated(text))
                {
                    continue;
                }

                string code = StripCommentsAndStrings(text);
                string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                foreach (Match match in InstanceReference.Matches(code))
                {
                    string type = match.Groups["type"].Value;
                    if (!counts.TryGetValue(type, out Dictionary<string, int>? files))
                    {
                        files = new Dictionary<string, int>(StringComparer.Ordinal);
                        counts[type] = files;
                    }
                    files[relative] = files.TryGetValue(relative, out int current) ? current + 1 : 1;
                }
            }
            return counts;
        }

        private static IEnumerable<string> EnumerateSources(string root)
        {
            var files = new List<string>();
            foreach (string project in ProductionProjects)
            {
                string directory = Path.Combine(root, project);
                if (!Directory.Exists(directory))
                {
                    throw new DirectoryNotFoundException(
                        $"Production source directory '{project}' is missing under {root}.");
                }

                foreach (string file in Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories))
                {
                    string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                    bool ignored = relative
                        .Split('/')
                        .Any(segment => IgnoredDirectoryNames.Contains(segment, StringComparer.OrdinalIgnoreCase));
                    if (ignored || GeneratedSuffixes.Any(suffix => file.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }
                    files.Add(file);
                }
            }
            files.Sort(StringComparer.Ordinal);
            return files;
        }

        private static bool IsGenerated(string text)
        {
            int limit = Math.Min(text.Length, 400);
            return text[..limit].Contains("<auto-generated", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Replaces comments, string literals and character literals with nothing
        /// while keeping code (including the expressions inside interpolated
        /// string holes) and line breaks. Raw strings are dropped whole.
        /// </summary>
        private static string StripCommentsAndStrings(string text)
        {
            var output = new StringBuilder(text.Length);
            var stack = new Stack<LexFrame>();
            stack.Push(new LexFrame { Kind = LexFrameKind.Code });
            int i = 0;
            while (i < text.Length)
            {
                char c = text[i];
                LexFrame top = stack.Peek();
                switch (top.Kind)
                {
                    case LexFrameKind.InterpolatedText:
                        i = SkipInterpolatedText(text, i, stack, top, output);
                        continue;
                    case LexFrameKind.String:
                        if (c == '\\')
                        {
                            i += Math.Min(2, text.Length - i);
                            continue;
                        }
                        if (c == '"')
                        {
                            stack.Pop();
                        }
                        AppendNewline(c, output);
                        i++;
                        continue;
                    case LexFrameKind.VerbatimString:
                        if (c == '"')
                        {
                            if (i + 1 < text.Length && text[i + 1] == '"')
                            {
                                i += 2;
                                continue;
                            }
                            stack.Pop();
                        }
                        AppendNewline(c, output);
                        i++;
                        continue;
                    case LexFrameKind.RawString:
                        if (c == '"')
                        {
                            int run = RunLength(text, i, '"');
                            if (run >= top.QuoteCount)
                            {
                                stack.Pop();
                            }
                            i += run;
                            continue;
                        }
                        if (top.Interpolated && c == '{')
                        {
                            int run = RunLength(text, i, '{');
                            if (run >= top.DollarCount)
                            {
                                stack.Push(new LexFrame { Kind = LexFrameKind.Hole, BraceDepth = 1 });
                                i += top.DollarCount;
                                continue;
                            }
                            i += run;
                            continue;
                        }
                        AppendNewline(c, output);
                        i++;
                        continue;
                    case LexFrameKind.Character:
                        if (c == '\\')
                        {
                            i += Math.Min(2, text.Length - i);
                            continue;
                        }
                        if (c == '\'')
                        {
                            stack.Pop();
                        }
                        i++;
                        continue;
                }

                // Code or an interpolation hole: real code characters are kept.
                if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
                {
                    while (i < text.Length && text[i] != '\n')
                    {
                        i++;
                    }
                    continue;
                }
                if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
                {
                    i += 2;
                    while (i + 1 < text.Length && !(text[i] == '*' && text[i + 1] == '/'))
                    {
                        AppendNewline(text[i], output);
                        i++;
                    }
                    i = Math.Min(i + 2, text.Length);
                    continue;
                }
                if (top.Kind == LexFrameKind.Hole)
                {
                    if (c == '{')
                    {
                        top.BraceDepth++;
                    }
                    else if (c == '}')
                    {
                        top.BraceDepth--;
                        i++;
                        if (top.BraceDepth == 0)
                        {
                            stack.Pop();
                        }
                        continue;
                    }
                }
                if (c == '\'')
                {
                    stack.Push(new LexFrame { Kind = LexFrameKind.Character });
                    i++;
                    continue;
                }
                if (c == '"')
                {
                    bool verbatim = false, interpolated = false;
                    int dollars = 0;
                    int prefix = i - 1;
                    while (prefix >= 0 && (text[prefix] == '@' || text[prefix] == '$'))
                    {
                        if (text[prefix] == '@')
                        {
                            verbatim = true;
                        }
                        else
                        {
                            interpolated = true;
                            dollars++;
                        }
                        prefix--;
                    }

                    int quotes = RunLength(text, i, '"');
                    if (quotes >= 3)
                    {
                        stack.Push(new LexFrame
                        {
                            Kind = LexFrameKind.RawString,
                            QuoteCount = quotes,
                            Interpolated = interpolated,
                            DollarCount = Math.Max(1, dollars),
                        });
                        i += quotes;
                        continue;
                    }
                    if (interpolated)
                    {
                        stack.Push(new LexFrame { Kind = LexFrameKind.InterpolatedText, Verbatim = verbatim });
                        i++;
                        continue;
                    }
                    stack.Push(new LexFrame
                    {
                        Kind = verbatim ? LexFrameKind.VerbatimString : LexFrameKind.String,
                    });
                    i++;
                    continue;
                }

                output.Append(c);
                i++;
            }
            return output.ToString();
        }

        private static int SkipInterpolatedText(
            string text, int i, Stack<LexFrame> stack, LexFrame frame, StringBuilder output)
        {
            char c = text[i];
            if (frame.Verbatim)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        return i + 2;
                    }
                    stack.Pop();
                    return i + 1;
                }
                if (c == '{')
                {
                    if (i + 1 < text.Length && text[i + 1] == '{')
                    {
                        return i + 2;
                    }
                    stack.Push(new LexFrame { Kind = LexFrameKind.Hole, BraceDepth = 1 });
                    return i + 1;
                }
                AppendNewline(c, output);
                return i + 1;
            }

            if (c == '\\')
            {
                return Math.Min(i + 2, text.Length);
            }
            if (c == '"')
            {
                stack.Pop();
                return i + 1;
            }
            if (c == '{')
            {
                if (i + 1 < text.Length && text[i + 1] == '{')
                {
                    return i + 2;
                }
                stack.Push(new LexFrame { Kind = LexFrameKind.Hole, BraceDepth = 1 });
                return i + 1;
            }
            AppendNewline(c, output);
            return i + 1;
        }

        private static void AppendNewline(char c, StringBuilder output)
        {
            if (c == '\n')
            {
                output.Append('\n');
            }
        }

        private static int RunLength(string text, int start, char runChar)
        {
            int length = 0;
            while (start + length < text.Length && text[start + length] == runChar)
            {
                length++;
            }
            return length;
        }

        private static void WriteBaseline(
            string path, Dictionary<string, Dictionary<string, int>> counts)
        {
            var document = new BaselineDocument();
            foreach ((string type, Dictionary<string, int> files) in counts.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                var entry = new BaselineEntry { Total = files.Values.Sum() };
                foreach ((string file, int count) in files.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    entry.Files[file] = count;
                }
                document.Types[type] = entry;
            }

            string json = JsonSerializer.Serialize(document, JsonOptions).Replace("\r\n", "\n");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(
                path,
                json.EndsWith('\n') ? json : json + "\n",
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }

        private static (Dictionary<string, Dictionary<string, int>>? Counts, string? Error) ReadBaseline(
            string path)
        {
            if (!File.Exists(path))
            {
                return (null, $"Baseline {BaselineRelativePath} is missing; regenerate it with {UpdateBaselineVariable}=1.");
            }
            try
            {
                BaselineDocument? document =
                    JsonSerializer.Deserialize<BaselineDocument>(File.ReadAllText(path), JsonOptions);
                if (document?.Types == null)
                {
                    return (null, $"Baseline {BaselineRelativePath} has no types; regenerate it with {UpdateBaselineVariable}=1.");
                }

                var counts = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
                foreach ((string type, BaselineEntry entry) in document.Types)
                {
                    int sum = entry.Files.Values.Sum();
                    if (entry.Total != sum)
                    {
                        return (null, $"Baseline entry {type} says {entry.Total} but its files sum to {sum}.");
                    }
                    counts[type] = new Dictionary<string, int>(entry.Files, StringComparer.Ordinal);
                }
                return (counts, null);
            }
            catch (JsonException error)
            {
                return (null, $"Baseline {BaselineRelativePath} is not valid JSON: {error.Message}");
            }
        }

        private enum LexFrameKind
        {
            Code,
            Hole,
            InterpolatedText,
            String,
            VerbatimString,
            RawString,
            Character,
        }

        private sealed class LexFrame
        {
            public LexFrameKind Kind;
            public int BraceDepth;
            public int QuoteCount;
            public bool Verbatim;
            public bool Interpolated;
            public int DollarCount;
        }

        private sealed class BaselineDocument
        {
            [JsonPropertyName("schema")]
            public int Schema { get; set; } = 1;

            [JsonPropertyName("types")]
            public SortedDictionary<string, BaselineEntry> Types { get; set; } = new(StringComparer.Ordinal);
        }

        private sealed class BaselineEntry
        {
            [JsonPropertyName("total")]
            public int Total { get; set; }

            [JsonPropertyName("files")]
            public SortedDictionary<string, int> Files { get; set; } = new(StringComparer.Ordinal);
        }
    }
}

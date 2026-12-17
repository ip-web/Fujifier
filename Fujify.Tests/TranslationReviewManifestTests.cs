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
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Fujify.Localization;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Audits the translation review manifest against the runtime dictionaries:
    /// every English key must resolve in every language, placeholders must be
    /// preserved, and each key must be marked exactly once as reviewed or
    /// machine translated. Machine translations are never treated as reviewed.
    /// </summary>
    [Trait("Category", "Fast")]
    public class TranslationReviewManifestTests
    {
        private static readonly Regex Placeholder = new(@"\{\d+\}", RegexOptions.Compiled);

        private const string ManifestRelativePath = "Fujify/Localization/translation-review.json";

        [Fact]
        public void EveryLanguageDictionaryContainsEveryEnglishKey()
        {
            var translations = RuntimeTranslations();
            var english = translations["en"];

            foreach (string language in NonEnglishLanguageCodes())
            {
                Assert.True(translations.TryGetValue(language, out var dictionary),
                    $"Language '{language}' has no translation dictionary.");
                var missing = english.Keys
                    .Where(key => !dictionary!.TryGetValue(key, out string? value) || string.IsNullOrWhiteSpace(value))
                    .ToList();
                Assert.True(missing.Count == 0,
                    $"Language '{language}' is missing {missing.Count} keys: {string.Join(", ", missing.Take(10))}");
            }
        }

        [Fact]
        public void EveryTranslationKeepsTheEnglishPlaceholders()
        {
            var translations = RuntimeTranslations();
            var english = translations["en"];
            var mismatches = new List<string>();

            foreach (string language in NonEnglishLanguageCodes())
            {
                var dictionary = translations[language];
                foreach (var entry in english)
                {
                    if (!dictionary.TryGetValue(entry.Key, out string? translated)) continue;
                    var expected = Placeholder.Matches(entry.Value).Select(m => m.Value).OrderBy(v => v, StringComparer.Ordinal);
                    var actual = Placeholder.Matches(translated).Select(m => m.Value).OrderBy(v => v, StringComparer.Ordinal);
                    if (!expected.SequenceEqual(actual))
                    {
                        mismatches.Add($"{language}:{entry.Key} expected [{string.Join(", ", expected)}] got [{string.Join(", ", actual)}]");
                    }
                }
            }

            Assert.True(mismatches.Count == 0,
                $"{mismatches.Count} translations changed placeholders: {string.Join("; ", mismatches.Take(10))}");
        }

        [Fact]
        public void ManifestPartitionsEveryKeyExactlyOnce()
        {
            var translations = RuntimeTranslations();
            var englishKeys = new HashSet<string>(translations["en"].Keys, StringComparer.Ordinal);

            using var manifest = LoadManifest();
            JsonElement root = manifest.RootElement;
            Assert.Equal("en", root.GetProperty("sourceLanguage").GetString());

            JsonElement languages = root.GetProperty("languages");
            string[] manifestLanguages = languages.EnumerateObject()
                .Select(entry => entry.Name)
                .OrderBy(code => code, StringComparer.Ordinal)
                .ToArray();
            Assert.Equal(NonEnglishLanguageCodes().OrderBy(code => code, StringComparer.Ordinal).ToArray(), manifestLanguages);

            foreach (string language in manifestLanguages)
            {
                JsonElement entry = languages.GetProperty(language);
                List<string> reviewed = ReadKeyList(entry, "reviewed");
                List<string> machine = ReadKeyList(entry, "machine");

                Assert.Equal(reviewed.Count, reviewed.Distinct(StringComparer.Ordinal).Count());
                Assert.Equal(machine.Count, machine.Distinct(StringComparer.Ordinal).Count());
                Assert.DoesNotContain(reviewed, key => machine.Contains(key, StringComparer.Ordinal));

                var union = new HashSet<string>(reviewed, StringComparer.Ordinal);
                union.UnionWith(machine);
                Assert.Equal(englishKeys.Count, union.Count);
                Assert.True(union.SetEquals(englishKeys),
                    $"Language '{language}' manifest does not cover the English keys exactly once.");

                // The UI badge must agree with the manifest: a language is marked
                // machine translated exactly while it still has machine entries.
                int machineCount = LocalizationManager.MachineTranslatedKeyCounts
                    .TryGetValue(language, out int declared) ? declared : 0;
                Assert.Equal(machine.Count, machineCount);
                Assert.Equal(machine.Count > 0, LocalizationManager.IsMachineTranslatedLanguage(language));
            }

            Assert.False(LocalizationManager.IsMachineTranslatedLanguage("en"));
        }

        [Fact]
        public void LanguagePickerMarksExactlyTheLanguagesWithMachineEntries()
        {
            using var manifest = LoadManifest();
            JsonElement languages = manifest.RootElement.GetProperty("languages");
            foreach (var language in LocalizationManager.AvailableLanguages)
            {
                int machineCount = languages.TryGetProperty(language.Code, out JsonElement entry)
                    ? entry.GetProperty("machine").GetArrayLength()
                    : 0;
                Assert.Equal(machineCount > 0, language.IsMachineTranslated);
                Assert.Equal(machineCount > 0, LocalizationManager.IsMachineTranslatedLanguage(language.Code));
            }
        }

        [Fact]
        public void EmbeddedManifestMatchesTheCheckedInFile()
        {
            using Stream? stream = typeof(LocalizationManager).Assembly
                .GetManifestResourceStream(LocalizationManager.TranslationReviewManifestResource);
            Assert.NotNull(stream);
            using var reader = new StreamReader(stream!);
            string embedded = Normalize(reader.ReadToEnd());
            string checkedIn = Normalize(File.ReadAllText(Path.Combine(FindRepoRoot(), ManifestRelativePath)));

            Assert.Equal(checkedIn, embedded);
        }

        [Fact]
        public void ManifestRecordsProviderDateGlossaryAndConsistentReviewStatus()
        {
            using var manifest = LoadManifest();
            JsonElement root = manifest.RootElement;

            JsonElement machineTranslation = root.GetProperty("machineTranslation");
            Assert.False(string.IsNullOrWhiteSpace(machineTranslation.GetProperty("provider").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(machineTranslation.GetProperty("translatedAt").GetString()));
            string reviewStatus = machineTranslation.GetProperty("reviewStatus").GetString()!;
            Assert.Contains(reviewStatus, new[] { "pending", "complete" });
            int machineEntries = root.GetProperty("languages").EnumerateObject()
                .Sum(language => language.Value.GetProperty("machine").GetArrayLength());
            Assert.Equal(reviewStatus == "pending", machineEntries > 0);

            JsonElement glossary = root.GetProperty("glossary");
            Assert.NotEmpty(glossary.GetProperty("preservedTerms").EnumerateArray());
            Assert.False(string.IsNullOrWhiteSpace(glossary.GetProperty("notes").GetString()));
        }

        private static List<string> ReadKeyList(JsonElement entry, string property) =>
            entry.GetProperty(property).EnumerateArray()
                .Select(item => item.GetString()!)
                .ToList();

        private static string[] NonEnglishLanguageCodes() =>
            LocalizationManager.AvailableLanguages
                .Where(language => !language.Code.Equals("en", StringComparison.OrdinalIgnoreCase))
                .Select(language => language.Code)
                .ToArray();

        private static Dictionary<string, Dictionary<string, string>> RuntimeTranslations()
        {
            FieldInfo? field = typeof(LocalizationManager).GetField(
                "_translations",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(field);
            return (Dictionary<string, Dictionary<string, string>>)field!.GetValue(LocalizationManager.Instance)!;
        }

        private static JsonDocument LoadManifest() =>
            JsonDocument.Parse(File.ReadAllText(Path.Combine(FindRepoRoot(), ManifestRelativePath)));

        private static string Normalize(string text) => text.Replace("\r\n", "\n").TrimEnd('\n');

        private static string FindRepoRoot()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null)
            {
                if (File.Exists(Path.Combine(directory.FullName, "FujifyNET.sln")))
                {
                    return directory.FullName;
                }
                directory = directory.Parent;
            }
            throw new InvalidOperationException("Repository root (FujifyNET.sln) not found above " + AppContext.BaseDirectory);
        }
    }
}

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
using System.Text.Json;

namespace Fujify.Localization
{
    /// <summary>
    /// Reads the checked-in translation review manifest so the UI can show
    /// which languages are still machine translated. The manifest is embedded
    /// in the assembly; the JSON file in the repository remains the editable
    /// single source of truth.
    /// </summary>
    public partial class LocalizationManager
    {
        internal const string TranslationReviewManifestResource =
            "Fujifier.Localization.translation-review.json";

        private static readonly Lazy<IReadOnlyDictionary<string, int>> _machineTranslatedKeyCounts =
            new(LoadMachineTranslatedKeyCounts);

        /// <summary>
        /// Number of machine-translated, not yet human-reviewed strings per
        /// language. Languages with no pending machine entries are absent.
        /// </summary>
        internal static IReadOnlyDictionary<string, int> MachineTranslatedKeyCounts =>
            _machineTranslatedKeyCounts.Value;

        /// <summary>
        /// True when the given language still has machine translations pending
        /// human review. English is the source language and never does.
        /// </summary>
        public static bool IsMachineTranslatedLanguage(string? languageCode)
        {
            string code = NormalizeLanguageCode(languageCode);
            return MachineTranslatedKeyCounts.ContainsKey(code);
        }

        private static IReadOnlyDictionary<string, int> LoadMachineTranslatedKeyCounts()
        {
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using var stream = typeof(LocalizationManager).Assembly
                    .GetManifestResourceStream(TranslationReviewManifestResource);
                if (stream is null) return counts;

                using var document = JsonDocument.Parse(stream);
                if (!document.RootElement.TryGetProperty("languages", out var languages) ||
                    languages.ValueKind != JsonValueKind.Object)
                {
                    return counts;
                }

                foreach (var language in languages.EnumerateObject())
                {
                    if (language.Value.TryGetProperty("machine", out var machine) &&
                        machine.ValueKind == JsonValueKind.Array &&
                        machine.GetArrayLength() > 0)
                    {
                        counts[language.Name] = machine.GetArrayLength();
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[LocalizationManager] Could not read the translation review manifest: {ex.Message}");
            }
            return counts;
        }
    }
}

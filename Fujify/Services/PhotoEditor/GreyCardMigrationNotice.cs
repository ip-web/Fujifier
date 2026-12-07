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
using System.Linq;

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// The GreyCard engine's one-time migration notice. It lists the
    /// Fujify-only fields the edit still carries, so the user knows which
    /// stored values the GreyCard engine does not render.
    /// </summary>
    public static class GreyCardMigrationNotice
    {
        public static IReadOnlyList<string> InertFieldNames(
            RawEditParameters edit, RenderEngineControls controls)
        {
            ArgumentNullException.ThrowIfNull(edit);
            ArgumentNullException.ThrowIfNull(controls);

            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var definition in EditControlCatalog.Unapplied(edit, controls))
            {
                foreach (string field in definition.Fields)
                {
                    names.Add(field);
                }
            }

            AddIf(names, MathF.Abs(edit.Sharpness) > 0.01f, "Sharpness");
            AddIf(names, MathF.Abs(edit.SharpenRadius - 1f) > 0.001f, "SharpenRadius");
            AddIf(names, MathF.Abs(edit.SharpenMasking) > 0.01f, "SharpenMasking");
            AddIf(names, MathF.Abs(edit.NoiseReduction) > 0.01f, "NoiseReduction");
            AddIf(names, edit.Grain != EffectStrength.Off, "Grain");
            AddIf(names, MathF.Abs(edit.GrainAmount) > 0.01f, "GrainAmount");
            AddIf(names, MathF.Abs(edit.GrainSizeNumeric - 25f) > 0.01f, "GrainSizeNumeric");
            AddIf(names, MathF.Abs(edit.GrainRoughness - 50f) > 0.01f, "GrainRoughness");
            AddIf(names, edit.GrainSize != GrainSizeOption.Small, "GrainSize");

            return names.OrderBy(n => n, StringComparer.Ordinal).ToList();
        }

        private static void AddIf(HashSet<string> names, bool condition, string name)
        {
            if (condition)
            {
                names.Add(name);
            }
        }
    }
}
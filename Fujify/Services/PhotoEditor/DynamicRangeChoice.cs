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

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// The three dynamic-range steps the editor exposes. The numeric values are
    /// the persisted values: <c>DynamicRange</c> has always stored 100/200/400,
    /// so the JSON key and its numbers stay unchanged for existing recipes and
    /// catalog entries.
    /// </summary>
    public enum DynamicRangeChoice
    {
        Dr100 = 100,
        Dr200 = 200,
        Dr400 = 400
    }

    /// <summary>
    /// Parsing and migration for <see cref="DynamicRangeChoice"/>. Before S5 the
    /// editor also stored a continuous 100..400 shoulder in
    /// <c>RawEditParameters.GreyCardDynamicRange</c>; that number is now folded
    /// into the nearest step on load. The tie-break is ROUND DOWN: a value
    /// exactly between two steps belongs to the lower one (150 -> DR100,
    /// 300 -> DR200), so 250 -> DR200, 300 -> DR200, 137 -> DR100 and
    /// 999 -> DR400.
    /// </summary>
    public static class DynamicRangeChoices
    {
        /// <summary>The steps in display order.</summary>
        public static IReadOnlyList<DynamicRangeChoice> All { get; } =
            [DynamicRangeChoice.Dr100, DynamicRangeChoice.Dr200, DynamicRangeChoice.Dr400];

        /// <summary>
        /// Nearest step for a stored numeric value, with ties rounded down.
        /// Non-finite values (NaN, infinities) fall back to DR100, which is what
        /// the old clamp did.
        /// </summary>
        public static DynamicRangeChoice FromStoredValue(double value)
        {
            if (!double.IsFinite(value)) return DynamicRangeChoice.Dr100;
            if (value <= 150d) return DynamicRangeChoice.Dr100;
            if (value <= 300d) return DynamicRangeChoice.Dr200;
            return DynamicRangeChoice.Dr400;
        }

        public static DynamicRangeChoice FromStoredValue(int value) =>
            FromStoredValue((double)value);

        /// <summary>Maps an arbitrary enum value (for example 250 read from an
        /// old JSON number before migration) onto a defined step.</summary>
        public static DynamicRangeChoice Normalize(this DynamicRangeChoice value) =>
            Enum.IsDefined(value) ? value : FromStoredValue((int)value);

        /// <summary>
        /// The value the GreyCard engine receives for a step: DR100 is omitted
        /// (null) because the native sparse-feature level treats any present
        /// <c>light.tone.dynamic_range</c> as "feature held", even 100. DR200 and
        /// DR400 are the exact numbers the old slider wrote at those positions.
        /// </summary>
        public static float? ToEngineValue(this DynamicRangeChoice choice) =>
            Normalize(choice) switch
            {
                DynamicRangeChoice.Dr200 => 200f,
                DynamicRangeChoice.Dr400 => 400f,
                _ => null
            };

        /// <summary>The persisted step as an integer (100, 200 or 400).</summary>
        public static int ToStoredStep(this DynamicRangeChoice choice) => (int)Normalize(choice);
    }
}

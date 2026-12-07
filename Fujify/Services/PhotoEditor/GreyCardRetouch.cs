/*
 * This file is part of Fujifier.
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
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 * GNU General Public License for more details.
 *
 * You should have received a copy of the GNU General Public License
 * along with this program.  If not, see <https://www.gnu.org/licenses/>.
 */

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// M4: the GreyCard retouch patch writer. Converts the edit's spot list
    /// into the native patch JSON: points in width units of the full frame,
    /// radius as a fraction of width, feather and opacity in 0..1.
    /// </summary>
    public static class GreyCardRetouch
    {
        public const string Heal = "heal";
        public const string Clone = "clone";

        public static readonly IReadOnlyList<UnsupportedMask> Unsupported = new UnsupportedMask[]
        {
            new("retouch", "Fill", "Fill is not supported on this engine"),
            new("retouch", "RedEye", "Red-eye correction is not supported on this engine"),
            new("retouch", "LensBlur", "Lens blur is not supported on this engine"),
        };

        public static string UnsupportedNotice =>
            string.Join(", ", Unsupported.Select(u => u.Field));

        public static void WriteJson(Utf8JsonWriter writer, RawEditParameters edit, float frameAspect)
        {
            if (edit.Spots.Count == 0)
            {
                return;
            }
            if (frameAspect <= 0)
            {
                frameAspect = 1f;
            }
            writer.WriteStartObject("retouch");
            writer.WriteBoolean("enabled", true);
            writer.WriteStartArray("patches");
            var usedIds = new HashSet<long>();
            foreach (SpotAdjustment spot in edit.Spots)
            {
                if (!TryPatch(spot, edit, frameAspect, out Patch patch))
                {
                    continue;
                }
                // The native patch id is a u64. The hash's sign bit is
                // cleared, and a value already taken by an earlier patch
                // (a masked sign bit or a hash collision) takes the next
                // free one, in list order, so ids stay non-negative and
                // unique within the edit.
                long id = patch.Id;
                while (!usedIds.Add(id))
                {
                    id = id == long.MaxValue ? 1 : id + 1;
                }
                uint seed = (uint)(id ^ (id >> 32));
                writer.WriteStartObject();
                writer.WriteNumber("id", id);
                writer.WriteString("method", patch.Method);
                writer.WriteStartArray("points");
                foreach ((float X, float Y) p in patch.Points)
                {
                    writer.WriteStartArray();
                    writer.WriteNumberValue(p.X);
                    writer.WriteNumberValue(p.Y);
                    writer.WriteEndArray();
                }
                writer.WriteEndArray();
                writer.WriteNumber("radius", patch.Radius);
                writer.WriteNumber("feather", patch.Feather);
                writer.WriteNumber("opacity", patch.Opacity);
                if (patch.Source is { } source)
                {
                    writer.WriteStartArray("source");
                    writer.WriteNumberValue(source.X);
                    writer.WriteNumberValue(source.Y);
                    writer.WriteEndArray();
                }
                writer.WriteNumber("seed", seed);
                writer.WriteBoolean("remove", false);
                writer.WriteBoolean("fast", false);
                writer.WriteStartArray("more");
                writer.WriteEndArray();
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        private static bool TryPatch(
            SpotAdjustment spot, RawEditParameters edit, float frameAspect, out Patch patch)
        {
            patch = default;
            if (spot.Points.Count == 0)
            {
                return false;
            }
            string? method = spot.Mode switch
            {
                SpotMode.Remove => Heal,
                SpotMode.Heal => Heal,
                SpotMode.Clone => Clone,
                _ => null
            };
            if (method == null)
            {
                return false;
            }
            var points = new (float X, float Y)[spot.Points.Count];
            for (int i = 0; i < spot.Points.Count; i++)
            {
                // Saved points are normalized in the display-oriented plane
                // (crop excluded); the native patch runs before geometry and
                // measures both coordinates over the source width. The one
                // helper owns the turn, mirror, straighten and keystone.
                points[i] = SpotCoordinateMapper.PlaneToNative(
                    edit, spot.Points[i].X, spot.Points[i].Y, frameAspect);
            }
            (float X, float Y)? source = null;
            if (spot.SourceOffsetX.HasValue && spot.SourceOffsetY.HasValue)
            {
                source = SpotCoordinateMapper.PlaneOffsetToNative(
                    edit,
                    spot.Points[0].X, spot.Points[0].Y,
                    spot.SourceOffsetX.Value, spot.SourceOffsetY.Value,
                    frameAspect);
            }
            long id = StableId(spot.Id);
            patch = new Patch(
                id,
                method,
                SpotCoordinateMapper.NativeRadius(spot.Size, frameAspect),
                spot.Feather / 100f,
                spot.Opacity / 100f,
                points,
                source);
            return true;
        }

        private static long StableId(string id)
        {
            ulong hash = 14695981039346656037UL;
            foreach (char c in id)
            {
                hash ^= c;
                hash *= 1099511628211UL;
            }
            // The native id is a u64; clear the sign bit so the JSON
            // integer is never negative. A hash already under 2^63 is
            // unchanged, so every spot that mapped cleanly before maps
            // to the same value.
            return (long)(hash & 0x7FFF_FFFF_FFFF_FFFFUL);
        }

        private readonly record struct Patch(
            long Id,
            string Method,
            float Radius,
            float Feather,
            float Opacity,
            (float X, float Y)[] Points,
            (float X, float Y)? Source);
    }
}
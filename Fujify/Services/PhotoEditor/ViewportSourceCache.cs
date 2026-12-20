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
using System.Globalization;

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// Stage 4c: the developed sources the editor keeps across image switches.
    /// A developed source is the expensive part of a viewport warm (a 60 MP
    /// float RGB picture is ~722 MB and takes the native develop), while the
    /// uploaded GPU texture is cheap to reproduce from it. The cache is
    /// owned by the editor (not by a host, which dies with its image), so
    /// the next and previous filmstrip images' sources stay resident while
    /// the user moves through the strip; the LRU order makes the neighbours
    /// the first thing evicted under memory pressure.
    ///
    /// Entries are immutable float arrays: a warm that hits the cache hands
    /// the array to the native upload, which only reads it.
    /// </summary>
    internal sealed class ViewportSourceCache
    {
        internal readonly record struct Entry(
            string ImageKey,
            float[] Rgb,
            int Width,
            int Height,
            long Bytes,
            long LastUsed,
            // The exact whole factor the stored array was reduced by to fit
            // the adapter that stored it (1 when it was not). The texture the
            // warm uploads it to holds that reduction, so the view remap needs
            // it even though the array itself already fits a later adapter.
            int ReductionFactor = 1);

        private readonly object _gate = new();
        private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
        private long _bytes;
        private long _budgetBytes;
        private long _lastUsed;
        private long _hits;
        private long _misses;
        private long _stores;
        private long _evictions;
        private long _rejected;

        public ViewportSourceCache(long budgetBytes = 0) =>
            _budgetBytes = Math.Max(0, budgetBytes);

        /// <summary>The CPU-side share of the viewport budget. Set from the
        /// host's live memory query; 0 disables storing.</summary>
        internal long BudgetBytes
        {
            get
            {
                lock (_gate) return _budgetBytes;
            }
            set
            {
                long budget = Math.Max(0, value);
                lock (_gate)
                {
                    _budgetBytes = budget;
                    EvictToFitLocked(budget);
                }
            }
        }

        internal long Bytes
        {
            get
            {
                lock (_gate) return _bytes;
            }
        }

        internal int Count
        {
            get
            {
                lock (_gate) return _entries.Count;
            }
        }

        internal long Hits
        {
            get
            {
                lock (_gate) return _hits;
            }
        }

        internal long Misses
        {
            get
            {
                lock (_gate) return _misses;
            }
        }

        internal long Stores
        {
            get
            {
                lock (_gate) return _stores;
            }
        }

        internal long Evictions
        {
            get
            {
                lock (_gate) return _evictions;
            }
        }

        /// <summary>Sources a store refused because one alone is larger than
        /// the whole budget.</summary>
        internal long Rejected
        {
            get
            {
                lock (_gate) return _rejected;
            }
        }

        /// <summary>The identity of one developed source: the image path,
        /// the requested source size, the base exposure and the development
        /// key (all develop-affecting edit fields). The open image's native
        /// handle is deliberately not part of it: the same file reopened is
        /// the same source.</summary>
        internal static string KeyFor(
            string imageKey,
            int width,
            int height,
            float baseLiftEv,
            string developKey) =>
            string.Create(
                CultureInfo.InvariantCulture,
                $"{imageKey}|{Math.Max(0, width)}x{Math.Max(0, height)}|{baseLiftEv:F3}|{developKey}");

        /// <summary>Looks a source up and marks it as just used. The entry
        /// stays cached: the array is read-only for its consumers.</summary>
        internal bool TryGet(
            string key, out float[] rgb, out int width, out int height)
            => TryGet(key, out rgb, out width, out height, out _);

        /// <summary>As <see cref="TryGet(string, out float[], out int, out int)"/>,
        /// also reporting the factor the stored source was reduced by.</summary>
        internal bool TryGet(
            string key, out float[] rgb, out int width, out int height,
            out int reductionFactor)
        {
            lock (_gate)
            {
                if (_entries.TryGetValue(key, out Entry entry))
                {
                    _hits++;
                    entry = entry with { LastUsed = ++_lastUsed };
                    _entries[key] = entry;
                    rgb = entry.Rgb;
                    width = entry.Width;
                    height = entry.Height;
                    reductionFactor = Math.Max(1, entry.ReductionFactor);
                    return true;
                }
                _misses++;
                rgb = Array.Empty<float>();
                width = 0;
                height = 0;
                reductionFactor = 1;
                return false;
            }
        }

        /// <summary>Stores a developed source, evicting the least recently
        /// used entries until it fits. A source larger than the whole budget
        /// is not stored (it would evict everything and then itself).</summary>
        internal bool Store(
            string key, string imageKey, float[] rgb, int width, int height,
            int reductionFactor = 1)
        {
            ArgumentNullException.ThrowIfNull(rgb);
            long bytes = (long)rgb.LongLength * sizeof(float);
            lock (_gate)
            {
                if (bytes <= 0 || bytes > _budgetBytes)
                {
                    _rejected++;
                    return false;
                }
                if (_entries.TryGetValue(key, out Entry existing))
                {
                    _bytes -= existing.Bytes;
                    _entries.Remove(key);
                }
                EvictToFitLocked(_budgetBytes - bytes);
                _entries[key] = new Entry(
                    imageKey, rgb, width, height, bytes, ++_lastUsed,
                    Math.Max(1, reductionFactor));
                _bytes += bytes;
                _stores++;
                return true;
            }
        }

        /// <summary>Marks every entry of these images as recently used: the
        /// neighbour retention of the idle warm. Returns how many entries
        /// were touched.</summary>
        internal int TouchImages(IReadOnlyList<string> imageKeys)
        {
            if (imageKeys.Count == 0) return 0;
            lock (_gate)
            {
                List<string>? keys = null;
                foreach (KeyValuePair<string, Entry> pair in _entries)
                {
                    if (!Contains(pair.Value.ImageKey, imageKeys)) continue;
                    (keys ??= new List<string>()).Add(pair.Key);
                }
                if (keys == null) return 0;
                foreach (string key in keys)
                {
                    _entries[key] = _entries[key] with { LastUsed = ++_lastUsed };
                }
                return keys.Count;
            }
        }

        private static bool Contains(string value, IReadOnlyList<string> list)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(value, list[i], StringComparison.Ordinal)) return true;
            }
            return false;
        }

        /// <summary>Drops the least recently used entry. Returns the bytes
        /// freed (0 when empty).</summary>
        internal long EvictOldest()
        {
            lock (_gate)
            {
                string? oldestKey = null;
                long oldest = long.MaxValue;
                foreach (KeyValuePair<string, Entry> pair in _entries)
                {
                    if (pair.Value.LastUsed < oldest)
                    {
                        oldest = pair.Value.LastUsed;
                        oldestKey = pair.Key;
                    }
                }
                if (oldestKey == null) return 0;
                return RemoveLocked(oldestKey);
            }
        }

        /// <summary>Drops everything for one image (removed from the
        /// filmstrip, or a failed image).</summary>
        internal long RemoveImage(string imageKey)
        {
            lock (_gate)
            {
                List<string>? keys = null;
                foreach (KeyValuePair<string, Entry> pair in _entries)
                {
                    if (!string.Equals(pair.Value.ImageKey, imageKey, StringComparison.Ordinal))
                    {
                        continue;
                    }
                    (keys ??= new List<string>()).Add(pair.Key);
                }
                long freed = 0;
                if (keys != null)
                {
                    foreach (string key in keys) freed += RemoveLocked(key);
                }
                return freed;
            }
        }

        internal void Clear()
        {
            lock (_gate)
            {
                _entries.Clear();
                _bytes = 0;
            }
        }

        /// <summary>Diagnostics for tests: key, image, bytes and LRU stamp,
        /// most recently used first.</summary>
        internal IReadOnlyList<(string Key, string ImageKey, long Bytes, long LastUsed)>
            SnapshotForTests()
        {
            lock (_gate)
            {
                var list = new List<(string, string, long, long)>(_entries.Count);
                foreach (KeyValuePair<string, Entry> pair in _entries)
                {
                    list.Add((pair.Key, pair.Value.ImageKey, pair.Value.Bytes, pair.Value.LastUsed));
                }
                list.Sort((a, b) => b.Item4.CompareTo(a.Item4));
                return list;
            }
        }

        /// <summary>Drops the least recently used entries until the cache fits
        /// <paramref name="budget"/>. Returns the bytes freed.</summary>
        internal long EvictToFit(long budget)
        {
            lock (_gate) return EvictToFitLocked(Math.Max(0, budget));
        }

        private long EvictToFitLocked(long budget)
        {
            long freed = 0;
            while (_bytes > budget && _entries.Count > 0)
            {
                string? oldestKey = null;
                long oldest = long.MaxValue;
                foreach (KeyValuePair<string, Entry> pair in _entries)
                {
                    if (pair.Value.LastUsed < oldest)
                    {
                        oldest = pair.Value.LastUsed;
                        oldestKey = pair.Key;
                    }
                }
                if (oldestKey == null) break;
                freed += RemoveLocked(oldestKey);
            }
            return freed;
        }

        private long RemoveLocked(string key)
        {
            if (!_entries.TryGetValue(key, out Entry entry)) return 0;
            _entries.Remove(key);
            _bytes -= entry.Bytes;
            _evictions++;
            return entry.Bytes;
        }
    }

    /// <summary>
    /// Stage 4c: the idle-warm rules for neighbour retention. The editor can
    /// only keep what it already developed: a filmstrip neighbour is not
    /// open, and developing it would mean decoding it (blocking the native
    /// gate the slider frames also need). So the idle warm marks the
    /// previous/next images' cached sources as recently used, which keeps
    /// them resident until the next budget pressure, and drops that intent
    /// the moment the user interacts.
    /// </summary>
    internal static class ViewportPrefetchPolicy
    {
        /// <summary>How many neighbours on each side are kept.</summary>
        internal const int NeighborRadius = 1;

        /// <summary>The image keys around the selection, nearest first
        /// (previous then next at each distance). Empty when the selection
        /// is not in the list.</summary>
        internal static IReadOnlyList<string> NeighborImageKeys(
            IReadOnlyList<string> imageKeys, int selectedIndex, int radius = NeighborRadius)
        {
            if (selectedIndex < 0 || selectedIndex >= imageKeys.Count || radius <= 0)
            {
                return Array.Empty<string>();
            }
            var result = new List<string>(radius * 2);
            for (int distance = 1; distance <= radius; distance++)
            {
                int previous = selectedIndex - distance;
                if (previous >= 0) result.Add(imageKeys[previous]);
                int next = selectedIndex + distance;
                if (next < imageKeys.Count) result.Add(imageKeys[next]);
            }
            return result;
        }

        /// <summary>Whether the idle warm may touch the neighbours now.
        /// Every interaction the warm already yields to is an explicit
        /// refusal, so the retention never competes with a frame.</summary>
        internal static bool ShouldRetainNeighbors(
            bool hostAvailable,
            bool suspended,
            bool hasSelection,
            bool decoding,
            bool dragging,
            bool cropMode,
            bool comparing,
            bool beforeAfter,
            bool disposed) =>
            hostAvailable && !suspended && hasSelection && !decoding && !dragging &&
            !cropMode && !comparing && !beforeAfter && !disposed;
    }
}

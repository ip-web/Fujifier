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
using Avalonia.Media.Imaging;

namespace Fujify.Services
{
    /// <summary>
    /// Bounded LRU cache of decoded grid thumbnails, sized in estimated bitmap bytes rather
    /// than item count. A mobile catalog of thousands of RAWs would otherwise keep every
    /// decoded tile alive; here the least recently shown tiles are dropped (and disposed) once
    /// the budget is exceeded. Items still realized by the grid are pinned so the bitmap the
    /// UI is currently showing is never the eviction victim.
    /// </summary>
    public sealed class ThumbnailCache : IDisposable
    {
        /// <summary>Default budget: ~210 320px RGBA thumbnails, chosen to stay within a mobile process budget.</summary>
        public const long DefaultBudgetBytes = 64L * 1024 * 1024;

        private sealed class Entry
        {
            public Entry(string key, Bitmap bitmap)
            {
                Key = key;
                Bitmap = bitmap;
                Bytes = EstimateBytes(bitmap);
            }

            public string Key { get; }
            public Bitmap Bitmap { get; }
            public long Bytes { get; }
            public bool Pinned { get; set; }
        }

        private readonly object _gate = new();
        private readonly long _budgetBytes;
        private readonly Dictionary<string, LinkedListNode<Entry>> _entries = new(StringComparer.OrdinalIgnoreCase);
        private readonly LinkedList<Entry> _lru = new();
        private long _currentBytes;
        private bool _disposed;

        public ThumbnailCache(long budgetBytes = DefaultBudgetBytes)
        {
            _budgetBytes = budgetBytes > 0 ? budgetBytes : DefaultBudgetBytes;
        }

        /// <summary>
        /// Raised after an entry left the cache: the owner must clear any item still bound to
        /// the bitmap and dispose it. Never raised while the cache lock is held.
        /// </summary>
        public event Action<string, Bitmap>? EntryEvicted;

        public long BudgetBytes => _budgetBytes;

        public long CurrentBytes
        {
            get
            {
                lock (_gate)
                {
                    return _currentBytes;
                }
            }
        }

        public int Count
        {
            get
            {
                lock (_gate)
                {
                    return _entries.Count;
                }
            }
        }

        /// <summary>Returns the cached bitmap and marks it most recently used.</summary>
        public Bitmap? TryGet(string key)
        {
            if (string.IsNullOrEmpty(key))
            {
                return null;
            }

            lock (_gate)
            {
                if (!_entries.TryGetValue(key, out var node))
                {
                    return null;
                }

                _lru.Remove(node);
                _lru.AddFirst(node);
                return node.Value.Bitmap;
            }
        }

        /// <summary>
        /// Adds a bitmap and evicts least-recently used entries until the budget holds.
        /// Returns the evicted entries so the caller can dispose them outside the cache.
        /// </summary>
        public IReadOnlyList<(string Key, Bitmap Bitmap)> Add(string key, Bitmap bitmap)
        {
            if (string.IsNullOrEmpty(key) || bitmap == null)
            {
                return Array.Empty<(string, Bitmap)>();
            }

            List<(string, Bitmap)>? evicted = null;

            lock (_gate)
            {
                if (_disposed)
                {
                    return Array.Empty<(string, Bitmap)>();
                }

                if (_entries.TryGetValue(key, out var existing))
                {
                    if (ReferenceEquals(existing.Value.Bitmap, bitmap))
                    {
                        _lru.Remove(existing);
                        _lru.AddFirst(existing);
                        return Array.Empty<(string, Bitmap)>();
                    }

                    RemoveEntry(existing, ref evicted);
                }

                var node = new LinkedListNode<Entry>(new Entry(key, bitmap));
                _lru.AddFirst(node);
                _entries[key] = node;
                _currentBytes += node.Value.Bytes;

                while (_currentBytes > _budgetBytes)
                {
                    var victim = FindEvictionCandidate();
                    if (victim == null)
                    {
                        break;
                    }

                    RemoveEntry(victim, ref evicted);
                }
            }

            RaiseEvicted(evicted);
            return evicted ?? (IReadOnlyList<(string, Bitmap)>)Array.Empty<(string, Bitmap)>();
        }

        /// <summary>Marks a key as currently realized/visible so eviction skips it.</summary>
        public void Pin(string key)
        {
            if (string.IsNullOrEmpty(key)) return;
            lock (_gate)
            {
                if (_entries.TryGetValue(key, out var node))
                {
                    node.Value.Pinned = true;
                }
            }
        }

        public void Unpin(string key)
        {
            if (string.IsNullOrEmpty(key)) return;
            lock (_gate)
            {
                if (_entries.TryGetValue(key, out var node))
                {
                    node.Value.Pinned = false;
                }
            }
        }

        /// <summary>Drops one entry and returns its bitmap so the caller can dispose it.</summary>
        public Bitmap? Remove(string key)
        {
            if (string.IsNullOrEmpty(key))
            {
                return null;
            }

            lock (_gate)
            {
                if (!_entries.TryGetValue(key, out var node))
                {
                    return null;
                }

                var bitmap = node.Value.Bitmap;
                _entries.Remove(key);
                _lru.Remove(node);
                _currentBytes -= node.Value.Bytes;
                return bitmap;
            }
        }

        /// <summary>Drops every entry and returns the bitmaps the caller must dispose.</summary>
        public IReadOnlyList<Bitmap> Clear()
        {
            List<Bitmap> bitmaps;
            lock (_gate)
            {
                bitmaps = new List<Bitmap>(_entries.Count);
                foreach (var node in _entries.Values)
                {
                    bitmaps.Add(node.Value.Bitmap);
                }

                _entries.Clear();
                _lru.Clear();
                _currentBytes = 0;
            }

            return bitmaps;
        }

        public void Dispose()
        {
            IReadOnlyList<Bitmap> bitmaps;
            lock (_gate)
            {
                _disposed = true;
            }

            bitmaps = Clear();
            foreach (var bitmap in bitmaps)
            {
                bitmap.Dispose();
            }
        }

        private LinkedListNode<Entry>? FindEvictionCandidate()
        {
            // Prefer the oldest unpinned entry; fall back to the oldest entry when everything
            // visible already exceeds the budget (a hard memory cap beats on-screen blanking).
            for (var node = _lru.Last; node != null; node = node.Previous)
            {
                if (!node.Value.Pinned)
                {
                    return node;
                }
            }

            return _lru.Last;
        }

        private void RemoveEntry(LinkedListNode<Entry> node, ref List<(string, Bitmap)>? evicted)
        {
            _entries.Remove(node.Value.Key);
            _lru.Remove(node);
            _currentBytes -= node.Value.Bytes;
            (evicted ??= new List<(string, Bitmap)>()).Add((node.Value.Key, node.Value.Bitmap));
        }

        private void RaiseEvicted(List<(string Key, Bitmap Bitmap)>? evicted)
        {
            if (evicted == null)
            {
                return;
            }

            var handler = EntryEvicted;
            if (handler == null)
            {
                return;
            }

            foreach (var (key, bitmap) in evicted)
            {
                handler(key, bitmap);
            }
        }

        private static long EstimateBytes(Bitmap bitmap)
        {
            var size = bitmap.PixelSize;
            return Math.Max(1, (long)size.Width * size.Height * 4L);
        }
    }
}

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
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 * GNU General Public License for more details.
 *
 * You should have received a copy of the GNU General Public License
 * along with this program.  If not, see <https://www.gnu.org/licenses/>.
 */

using System;
using System.Collections.Generic;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace Fujify.ViewModels
{
    /// <summary>
    /// IR-003/IR-004: releases a replaced editor bitmap only after the next UI
    /// turn, so the binding has rebound to the new bitmap and the frame that
    /// still showed the old one has been presented. A bitmap that another
    /// live owner still references (a cache, an alias, a pane, a pool slot)
    /// is never released: that owner retires it when it lets go. The check
    /// runs when the bitmap is queued and again when it is drained, because a
    /// rebind scheduled after the queueing may still be pending.
    /// </summary>
    internal sealed class BitmapRetiree
    {
        private readonly Func<WriteableBitmap?, bool> _isReferenced;
        private readonly object _gate = new();
        private readonly List<WriteableBitmap> _pending = new();
        private readonly HashSet<WriteableBitmap> _queued = new();
        private bool _drainScheduled;

        public BitmapRetiree(Func<WriteableBitmap?, bool> isReferenced)
        {
            _isReferenced = isReferenced;
        }

        /// <summary>The actual release. Tests replace it to observe the
        /// decision without tearing down a real bitmap.</summary>
        internal Action<WriteableBitmap> Release { get; set; } = static bitmap => bitmap.Dispose();

        internal int PendingCount
        {
            get
            {
                lock (_gate)
                {
                    return _pending.Count;
                }
            }
        }

        /// <summary>Queues a bitmap the caller no longer owns. It is still
        /// skipped at drain time if a live owner references it.</summary>
        public void Retire(WriteableBitmap? bitmap) => Enqueue(bitmap, requireUnreferenced: false);

        /// <summary>Queues a bitmap only when no live owner references it.
        /// Used by setters that replace one owner while aliases may remain.</summary>
        public void RetireIfUnreferenced(WriteableBitmap? bitmap) => Enqueue(bitmap, requireUnreferenced: true);

        /// <summary>Releases every queued bitmap now, for view-model teardown:
        /// call after the owners have been cleared.</summary>
        public void DisposeAll()
        {
            if (!Dispatcher.UIThread.CheckAccess())
            {
                Dispatcher.UIThread.Post(DisposeAll);
                return;
            }
            List<WriteableBitmap> batch;
            lock (_gate)
            {
                batch = new List<WriteableBitmap>(_pending);
                _pending.Clear();
                _queued.Clear();
                _drainScheduled = false;
            }
            foreach (WriteableBitmap bitmap in batch)
            {
                Release(bitmap);
            }
        }

        private void Enqueue(WriteableBitmap? bitmap, bool requireUnreferenced)
        {
            if (bitmap == null)
            {
                return;
            }
            if (!Dispatcher.UIThread.CheckAccess())
            {
                Dispatcher.UIThread.Post(() => Enqueue(bitmap, requireUnreferenced));
                return;
            }
            if (requireUnreferenced && _isReferenced(bitmap))
            {
                return;
            }

            lock (_gate)
            {
                if (!_queued.Add(bitmap))
                {
                    return;
                }
                _pending.Add(bitmap);
                if (_drainScheduled)
                {
                    return;
                }
                _drainScheduled = true;
            }
            // Background is below Render: the new bitmap has been bound and
            // its frame presented before the old one is released.
            Dispatcher.UIThread.Post(Drain, DispatcherPriority.Background);
        }

        private void Drain()
        {
            List<WriteableBitmap> batch;
            lock (_gate)
            {
                _drainScheduled = false;
                if (_pending.Count == 0)
                {
                    return;
                }
                batch = new List<WriteableBitmap>(_pending);
                _pending.Clear();
                _queued.Clear();
            }
            foreach (WriteableBitmap bitmap in batch)
            {
                // An owner may have rebound to it after it was queued.
                if (_isReferenced(bitmap))
                {
                    continue;
                }
                Release(bitmap);
            }
        }
    }
}

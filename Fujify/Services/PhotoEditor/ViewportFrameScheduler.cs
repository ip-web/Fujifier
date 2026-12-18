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
using System.Threading;
using System.Threading.Tasks;

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// Accepts frames in presentation order. A frame may lag the current
    /// target (an older ROI is still a correct image-space anchored shift and
    /// a slider frame is still the latest completed value), but once a newer
    /// request has been presented an older completion must never replace it.
    /// Epochs reject frames that belong to a previous photo/mode.
    /// </summary>
    internal sealed class ViewportPresentationGate
    {
        private readonly object _lock = new();
        private long _epoch;
        private long _lastPresentedSeq;

        public long Epoch
        {
            get { lock (_lock) return _epoch; }
        }

        public long LastPresentedSeq
        {
            get { lock (_lock) return _lastPresentedSeq; }
        }

        public void Reset(long epoch = 0)
        {
            lock (_lock)
            {
                _epoch = epoch;
                _lastPresentedSeq = 0;
            }
        }

        public void BeginEpoch(long epoch)
        {
            lock (_lock)
            {
                if (epoch == _epoch) return;
                _epoch = epoch;
                _lastPresentedSeq = 0;
            }
        }

        /// <summary>Claims a presentation slot for a completed frame. Rejects
        /// frames from another epoch and anything not newer than the last
        /// presented request sequence.</summary>
        public bool TryAccept(long epoch, long requestSeq)
        {
            lock (_lock)
            {
                if (epoch != _epoch) return false;
                if (requestSeq <= _lastPresentedSeq) return false;
                _lastPresentedSeq = requestSeq;
                return true;
            }
        }

        /// <summary>Records a frame that was accepted through another path
        /// (a settle or a cached fit frame) so older in-flight frames cannot
        /// replace it afterwards.</summary>
        public void MarkPresented(long epoch, long requestSeq)
        {
            lock (_lock)
            {
                if (epoch == _epoch && requestSeq > _lastPresentedSeq)
                {
                    _lastPresentedSeq = requestSeq;
                }
            }
        }
    }

    /// <summary>
    /// One in-flight plus one pending, latest-wins request scheduler for a
    /// viewport lane (pan/zoom ROI or an interactive slider drag).
    ///
    /// In tick-gated mode a request starts only from <see cref="OnTick"/>; a
    /// completion waits for the next display-refresh tick before starting the
    /// pending target. Without a tick requester (headless tests) the scheduler
    /// pumps inline: SetTarget starts immediately and a completion starts the
    /// pending target immediately.
    /// </summary>
    internal sealed class ViewportFrameScheduler
    {
        private readonly object _lock = new();
        private readonly Action<ViewportViewTag, bool>? _start;
        private ViewportViewTag? _inFlight;
        private ViewportViewTag? _pending;
        private bool _inFlightExact;
        private bool _pendingExact;
        private bool _tickGated;
        private TaskCompletionSource<bool>? _idle;

        public ViewportFrameScheduler(
            Action<ViewportViewTag, bool>? start = null, bool tickGated = false)
        {
            _start = start;
            _tickGated = tickGated;
        }

        public bool TickGated
        {
            get { lock (_lock) return _tickGated; }
            set { lock (_lock) _tickGated = value; }
        }

        public bool HasInFlight
        {
            get { lock (_lock) return _inFlight.HasValue; }
        }

        public bool HasPending
        {
            get { lock (_lock) return _pending.HasValue; }
        }

        public bool HasWork
        {
            get { lock (_lock) return _inFlight.HasValue || _pending.HasValue; }
        }

        public bool HasPendingExact
        {
            get { lock (_lock) return _pendingExact || _inFlightExact; }
        }

        public ViewportViewTag? InFlight
        {
            get { lock (_lock) return _inFlight; }
        }

        public ViewportViewTag? Pending
        {
            get { lock (_lock) return _pending; }
        }

        /// <summary>Records the latest target. While a request is in flight
        /// this overwrites any previous pending target (latest wins).</summary>
        public void SetTarget(ViewportViewTag target, bool exact = false)
        {
            ViewportViewTag? start = null;
            bool startExact = false;
            lock (_lock)
            {
                _pending = target;
                _pendingExact = exact;
                if (!_tickGated && !_inFlight.HasValue)
                {
                    start = _pending.Value;
                    startExact = _pendingExact;
                    _inFlight = start;
                    _inFlightExact = startExact;
                    _pending = null;
                    _pendingExact = false;
                }
            }
            if (start.HasValue) _start?.Invoke(start.Value, startExact);
        }

        /// <summary>Display-refresh tick: starts the latest pending target when
        /// the lane is idle. Never starts a second concurrent request.</summary>
        public bool OnTick()
        {
            ViewportViewTag? start = null;
            bool startExact = false;
            lock (_lock)
            {
                if (_inFlight.HasValue || !_pending.HasValue) return false;
                start = _pending.Value;
                startExact = _pendingExact;
                _inFlight = start;
                _inFlightExact = startExact;
                _pending = null;
                _pendingExact = false;
            }
            _start?.Invoke(start.Value, startExact);
            return true;
        }

        /// <summary>Marks the in-flight request complete. In inline mode the
        /// pending latest target starts immediately; in tick-gated mode it
        /// waits for <see cref="OnTick"/>.</summary>
        public bool OnRequestCompleted()
        {
            ViewportViewTag? start = null;
            bool startExact = false;
            TaskCompletionSource<bool>? idle = null;
            lock (_lock)
            {
                _inFlight = null;
                _inFlightExact = false;
                if (!_pending.HasValue)
                {
                    if (_idle != null)
                    {
                        idle = _idle;
                        _idle = null;
                    }
                }
                else if (!_tickGated)
                {
                    start = _pending.Value;
                    startExact = _pendingExact;
                    _inFlight = start;
                    _inFlightExact = startExact;
                    _pending = null;
                    _pendingExact = false;
                }
            }
            idle?.TrySetResult(true);
            if (start.HasValue) _start?.Invoke(start.Value, startExact);
            return start.HasValue;
        }

        /// <summary>Clears both lanes and bumps the epoch. In-flight work from
        /// the old epoch can still complete; calling OnRequestCompleted is
        /// harmless and will not start anything from the cleared queue.</summary>
        public void Reset()
        {
            TaskCompletionSource<bool>? idle = null;
            lock (_lock)
            {
                _inFlight = null;
                _inFlightExact = false;
                _pending = null;
                _pendingExact = false;
                if (_idle != null)
                {
                    idle = _idle;
                    _idle = null;
                }
            }
            idle?.TrySetResult(true);
        }

        /// <summary>Completes when the lane has neither an in-flight request
        /// nor a pending target. Used by tests and by the drag-await seam.</summary>
        public Task WaitForIdleAsync()
        {
            Task task;
            lock (_lock)
            {
                if (!_inFlight.HasValue && !_pending.HasValue) return Task.CompletedTask;
                _idle ??= new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                task = _idle.Task;
            }
            return task.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }
}

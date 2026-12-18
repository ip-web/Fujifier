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

}

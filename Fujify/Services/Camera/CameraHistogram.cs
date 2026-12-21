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

namespace Fujify.Services.Camera
{
    /// <summary>
    /// Caller-owned 256-bin RGBA histogram target for the camera preview
    /// renderers. The renderers fill it from the finished (graded) preview and
    /// never allocate: the buffers live with the owner and are reused per frame.
    /// </summary>
    public sealed class PreviewHistogram
    {
        public int[] Luma { get; } = new int[HistogramMath.BinCount];
        public int[] R { get; } = new int[HistogramMath.BinCount];
        public int[] G { get; } = new int[HistogramMath.BinCount];
        public int[] B { get; } = new int[HistogramMath.BinCount];

        /// <summary>Zeroes every channel (the next fill clears them anyway).</summary>
        public void Clear() => HistogramMath.Clear(Luma, R, G, B);
    }

    /// <summary>
    /// Latest-wins, rate-limited handoff of camera histogram bins from the frame
    /// worker to the UI thread. Pure: the caller supplies the clock and performs
    /// the UI post, so the throttle is headless-testable. At most one post is in
    /// flight and the pending slot always carries the newest frame, so a slow
    /// device cannot build a backlog.
    /// </summary>
    public sealed class CameraHistogramPublisher
    {
        /// <summary>
        /// Minimum gap between UI updates: 80 ms = 12.5 Hz, inside the 10-15 Hz
        /// cap and well under a 30/60 fps preview.
        /// </summary>
        public const int MinIntervalMs = 80;

        private readonly object _lock = new();
        private readonly PreviewHistogram _pending = new();
        private bool _hasPending;
        private bool _postInFlight;
        private long _lastPostMs = long.MinValue;

        /// <summary>
        /// Copies the newest bins into the pending slot. Returns true when the
        /// caller should schedule exactly one UI post (rate limit elapsed and no
        /// post is in flight); a skipped frame is superseded by the next store.
        /// </summary>
        public bool TryStore(PreviewHistogram source, long nowMs)
        {
            if (source == null) return false;
            lock (_lock)
            {
                Array.Copy(source.Luma, _pending.Luma, HistogramMath.BinCount);
                Array.Copy(source.R, _pending.R, HistogramMath.BinCount);
                Array.Copy(source.G, _pending.G, HistogramMath.BinCount);
                Array.Copy(source.B, _pending.B, HistogramMath.BinCount);
                _hasPending = true;

                if (_postInFlight) return false;
                if (_lastPostMs != long.MinValue && nowMs - _lastPostMs < MinIntervalMs) return false;

                _postInFlight = true;
                _lastPostMs = nowMs;
                return true;
            }
        }

        /// <summary>
        /// UI side: copies the latest pending bins into <paramref name="target"/> and
        /// releases the in-flight slot. Returns false when nothing is pending.
        /// </summary>
        public bool TryTake(PreviewHistogram target)
        {
            if (target == null) return false;
            lock (_lock)
            {
                if (!_hasPending)
                {
                    _postInFlight = false;
                    return false;
                }

                Array.Copy(_pending.Luma, target.Luma, HistogramMath.BinCount);
                Array.Copy(_pending.R, target.R, HistogramMath.BinCount);
                Array.Copy(_pending.G, target.G, HistogramMath.BinCount);
                Array.Copy(_pending.B, target.B, HistogramMath.BinCount);
                _hasPending = false;
                _postInFlight = false;
                return true;
            }
        }
    }
}

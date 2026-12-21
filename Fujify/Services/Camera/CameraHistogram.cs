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
using Avalonia;

namespace Fujify.Services.Camera
{
    /// <summary>
    /// Caller-owned 256-bin histogram target (R, G, B and Rec.709 luma) for the
    /// camera preview renderers. The renderers fill it from the finished
    /// (graded) preview and never allocate: the buffers live with the owner and
    /// are reused per frame.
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
        /// Whether a UI post could be scheduled at <paramref name="nowMs"/>: none is
        /// in flight and the rate limit has elapsed. The frame worker checks this
        /// before binning, so a frame that could not be displayed skips the pass;
        /// the pending slot then stays at most one interval old.
        /// </summary>
        public bool IsUpdateDue(long nowMs)
        {
            lock (_lock)
            {
                return !_postInFlight &&
                    (_lastPostMs == long.MinValue || nowMs - _lastPostMs >= MinIntervalMs);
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

    /// <summary>
    /// UI-side presentation of the camera histogram: the four channel polygons
    /// rebuilt in place and double-buffered, so an update always hands the
    /// binding a different collection reference without allocating one (a
    /// same-reference mutation would not invalidate the Polygon's geometry).
    /// One bucket buffer is reused for every channel.
    /// </summary>
    public sealed class CameraHistogramDisplay
    {
        private const int Buckets = 44;
        private const double Width = 88.0;
        private const double Height = 28.0;
        private const int PointCount = Buckets + 2;

        private readonly Points[] _luma = { new(), new() };
        private readonly Points[] _red = { new(), new() };
        private readonly Points[] _green = { new(), new() };
        private readonly Points[] _blue = { new(), new() };
        private readonly double[] _heights = new double[Buckets];
        private int _buffer;

        public Points Luma => _luma[_buffer];
        public Points Red => _red[_buffer];
        public Points Green => _green[_buffer];
        public Points Blue => _blue[_buffer];

        /// <summary>
        /// Rebuilds the hidden buffer from <paramref name="bins"/> and swaps it in.
        /// After the first update each collection keeps its capacity, so an update
        /// allocates nothing.
        /// </summary>
        public void Update(PreviewHistogram bins)
        {
            if (bins == null) return;
            int next = _buffer ^ 1;
            Fill(_luma[next], bins.Luma);
            Fill(_red[next], bins.R);
            Fill(_green[next], bins.G);
            Fill(_blue[next], bins.B);
            _buffer = next;
        }

        private void Fill(Points points, int[] bins)
        {
            CameraHistogramMath.BucketedHeights(bins, _heights.AsSpan());
            if (points.Count != PointCount)
            {
                points.Clear();
                points.Add(new Point(0, Height));
                for (int i = 0; i < Buckets; i++) points.Add(default);
                points.Add(new Point(Width, Height));
            }

            for (int i = 0; i < Buckets; i++)
            {
                double x = i * Width / (Buckets - 1);
                points[i + 1] = new Point(x, Height - _heights[i] * (Height - 2.0));
            }
        }
    }
}

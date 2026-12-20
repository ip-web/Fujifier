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

namespace Fujify.Views
{
    /// <summary>
    /// What the view knows when a touchpad magnify gesture starts. Pure data,
    /// so the begin decision is testable without a UI.
    /// </summary>
    internal readonly record struct TouchPadPinchBeginInput(
        bool IsMousePointer,
        bool TouchPinchActive,
        bool ToolGestureActive,
        bool PointerOverViewport,
        bool ViewportReady);

    /// <summary>
    /// Normalises a touchpad magnify gesture into the cumulative scale units of
    /// Avalonia's <c>PinchEventArgs.Scale</c>, so the viewport focal pinch
    /// session can consume both.
    /// <para>
    /// On macOS a two-finger trackpad pinch is reported by Avalonia as
    /// <c>PointerTouchPadGestureMagnifyStarted</c> -> <c>...Magnify</c> ->
    /// <c>...MagnifyEnded</c> on a mouse pointer, where each Magnify event
    /// carries <c>NSEvent.magnification</c> as an <b>incremental</b> delta
    /// (<c>Delta.X == Delta.Y</c>), not as a cumulative scale. This adapter
    /// multiplies <c>(1 + delta)</c> into a cumulative scale, drops jitter,
    /// and tracks the gesture so the view can mark the events handled and
    /// suppress the wheel handler while it owns them.
    /// </para>
    /// <para>
    /// It refuses to start while a touch/pen pinch is active or a modal tool
    /// owns the gesture, and it has no static state: the view owns one
    /// instance and resets it with the pinch session.
    /// </para>
    /// </summary>
    internal sealed class ViewportTouchPadPinch
    {
        /// <summary>Magnification below this is treated as trackpad jitter:
        /// it is carried in a residual and only applied once the running sum
        /// reaches the threshold, so a slow pinch still moves the view.</summary>
        public const double JitterThreshold = 0.001;

        /// <summary>Lower bound of the accumulated scale. Only numeric
        /// hygiene: the focal math clamps the actual user zoom itself.</summary>
        public const double MinCumulativeScale = 1.0 / 128.0;

        /// <summary>Upper bound of the accumulated scale, for the same
        /// reason as <see cref="MinCumulativeScale"/>.</summary>
        public const double MaxCumulativeScale = 128.0;

        private bool _active;
        private bool _ended;
        private double _cumulativeScale = 1.0;
        private double _residual;

        public bool IsActive => _active;

        /// <summary>True after <see cref="End"/> until the next
        /// <see cref="Begin"/>: a late delta must not resurrect a finished
        /// gesture.</summary>
        public bool HasEnded => _ended;

        /// <summary>The wheel handler must not zoom or pan while a magnify
        /// gesture is in flight, or one pinch could act twice.</summary>
        public bool ShouldSuppressWheel => _active;

        public double CumulativeScale => _cumulativeScale;

        /// <summary>Arms the gesture. False (and nothing changes) while one is
        /// already active, for a non-mouse pointer, while a touch pinch or a
        /// modal tool owns the gesture, or when the pointer is not over a
        /// ready viewport.</summary>
        public bool Begin(in TouchPadPinchBeginInput input)
        {
            if (_active) return false;
            if (!input.IsMousePointer) return false;
            if (input.TouchPinchActive || input.ToolGestureActive) return false;
            if (!input.PointerOverViewport || !input.ViewportReady) return false;
            _active = true;
            _ended = false;
            _cumulativeScale = 1.0;
            _residual = 0.0;
            return true;
        }

        /// <summary>Folds one incremental magnification delta into the
        /// cumulative scale. False when inactive, when the delta is
        /// non-finite, or while the carried residual is still below
        /// <see cref="JitterThreshold"/>; the gesture stays active in that
        /// case, and <paramref name="cumulativeScale"/> keeps its previous
        /// value.</summary>
        public bool Accumulate(double magnification, out double cumulativeScale)
        {
            cumulativeScale = _cumulativeScale;
            if (!_active) return false;
            if (!double.IsFinite(magnification)) return false;
            // Sub-threshold deltas are carried, not dropped: many tiny
            // increments must add up to the same pinch as one big one.
            _residual += magnification;
            if (Math.Abs(_residual) < JitterThreshold) return false;
            double applied = _residual;
            _residual = 0.0;
            double factor = 1.0 + applied;
            if (!double.IsFinite(factor) || factor <= 0) return false;
            _cumulativeScale = Math.Clamp(
                _cumulativeScale * factor, MinCumulativeScale, MaxCumulativeScale);
            cumulativeScale = _cumulativeScale;
            return true;
        }

        /// <summary>True when an active gesture must stop without applying
        /// more deltas: a modal tool took it, or the pointer left the
        /// viewport. A gesture is never aborted by facts that arrived before
        /// it began (those are <see cref="Begin"/>'s refusals).</summary>
        public bool ShouldAbort(bool toolGestureActive, bool pointerOverViewport) =>
            _active && (toolGestureActive || !pointerOverViewport);

        /// <summary>Ends the gesture. True the first time only; every later
        /// call (and a call with no active gesture) returns false.</summary>
        public bool End()
        {
            if (!_active) return false;
            _active = false;
            _ended = true;
            _residual = 0.0;
            return true;
        }

        /// <summary>Drops all state, active or not, for a photo close or a
        /// detach. Unlike <see cref="End"/> it does not latch the ended state:
        /// the next gesture may begin normally.</summary>
        public void Reset()
        {
            _active = false;
            _ended = false;
            _cumulativeScale = 1.0;
            _residual = 0.0;
        }
    }
}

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

using Fujify.Services.PhotoEditor;

namespace Fujify.Views
{
    /// <summary>The view a pinch asks the stage to show, in the same terms the
    /// viewport pump applies: user zoom, DIP matrix scale and pan.</summary>
    internal readonly record struct ViewportPinchTarget(
        double Zoom,
        double DipScale,
        double PanX,
        double PanY,
        bool AtMinZoom,
        bool AtMaxZoom);

    /// <summary>
    /// Stage 2: one pinch gesture, from the applied transform the gesture was
    /// latched from to its forced final flush. The session is a pure state
    /// machine: <see cref="TryBegin"/> captures the start view, every
    /// <see cref="TryApply"/> recomputes the target from that start (Avalonia's
    /// pinch scale is cumulative, so a dropped event cannot drift), and
    /// <see cref="TryEnd"/> is idempotent so the spurious PinchEnded raised
    /// during capture transfer cannot request a second exact frame.
    /// </summary>
    internal sealed class ViewportPinchSession
    {
        private bool _active;
        private bool _ended;
        private bool _hasTarget;
        private double _startZoom;
        private double _startPanX;
        private double _startPanY;
        private double _dpiScale;
        private double _viewportWidthDip;
        private double _viewportHeightDip;
        private int _referenceWidth;
        private int _referenceHeight;
        private ViewportPinchTarget _target;

        public bool IsActive => _active;
        public bool HasEnded => _ended;
        public bool HasTarget => _hasTarget;
        public ViewportPinchTarget Target => _target;

        /// <summary>Latches the view the gesture starts from. Call with the
        /// applied stage scale/pan and the current DPI, viewport and reference
        /// size; never with the view model's fit state.</summary>
        public bool TryBegin(
            double startZoom, double startPanX, double startPanY,
            double dpiScale,
            double viewportWidthDip, double viewportHeightDip,
            int referenceWidth, int referenceHeight)
        {
            if (_active || _ended) return false;
            if (!double.IsFinite(startZoom) || startZoom <= 0) return false;
            if (!double.IsFinite(startPanX) || !double.IsFinite(startPanY)) return false;
            if (!double.IsFinite(viewportWidthDip) || viewportWidthDip <= 0 ||
                !double.IsFinite(viewportHeightDip) || viewportHeightDip <= 0)
            {
                return false;
            }
            if (referenceWidth <= 0 || referenceHeight <= 0) return false;

            _startZoom = startZoom;
            _startPanX = startPanX;
            _startPanY = startPanY;
            _dpiScale = ViewportFrameMath.NormalizeDpiScale(dpiScale);
            _viewportWidthDip = viewportWidthDip;
            _viewportHeightDip = viewportHeightDip;
            _referenceWidth = referenceWidth;
            _referenceHeight = referenceHeight;
            _hasTarget = false;
            _active = true;
            return true;
        }

        /// <summary>Computes the target for one cumulative pinch update. False
        /// when the session is not active, has ended, or the update is
        /// degenerate (the previous target is left untouched).</summary>
        public bool TryApply(
            double cumulativeScale, double originX, double originY,
            out ViewportPinchTarget target)
        {
            target = _target;
            if (!_active) return false;

            var input = new FocalPinchInput(
                _startZoom, _startPanX, _startPanY,
                cumulativeScale, originX, originY,
                _viewportWidthDip, _viewportHeightDip,
                _referenceWidth, _referenceHeight, _dpiScale);
            if (!ViewportFrameMath.TryComputeFocalPinch(input, out FocalPinchResult result))
            {
                return false;
            }

            _target = new ViewportPinchTarget(
                result.Zoom, result.DipScale, result.PanX, result.PanY,
                result.AtMinZoom, result.AtMaxZoom);
            _hasTarget = true;
            target = _target;
            return true;
        }

        /// <summary>Ends the session. True the first time only, with
        /// <paramref name="needsFinalFlush"/> telling the view whether a target
        /// was ever computed (the final apply is forced even when the pump is
        /// no longer dirty). Every later call returns false.</summary>
        public bool TryEnd(out bool needsFinalFlush)
        {
            needsFinalFlush = false;
            if (!_active) return false;
            _active = false;
            _ended = true;
            needsFinalFlush = _hasTarget;
            return true;
        }
    }

    /// <summary>The pointer kinds a pinch can be built from: Avalonia's
    /// PinchGestureRecognizer accepts touch and pen contacts.</summary>
    internal enum ViewportContactKind
    {
        None,
        Touch,
        Pen,
        Mouse
    }

    /// <summary>What the next pointer move carries once a pinch handed its
    /// remaining contact back.</summary>
    internal readonly record struct ViewportPanHandoffInput(
        int RemainingContacts,
        ViewportContactKind PointerKind,
        bool GestureOwned,
        bool PanActive,
        bool PinchActive);

    internal readonly record struct ViewportPanHandoffDecision(
        bool StartPan,
        bool ClearHandoff);

    /// <summary>
    /// Stage 2: the pure decision behind resuming a one-finger pan after a
    /// pinch. The remaining contact's capture was handed back, so its next
    /// move starts a pan at the current point and the current pan: the view
    /// never jumps back to the pre-pinch transform.
    /// </summary>
    internal static class ViewportPanHandoff
    {
        public static bool IsPinchContact(ViewportContactKind kind) =>
            kind is ViewportContactKind.Touch or ViewportContactKind.Pen;

        public static ViewportPanHandoffDecision Decide(in ViewportPanHandoffInput input)
        {
            if (input.RemainingContacts <= 0) return default;
            // A pinch still owns the contacts: wait for its end.
            if (input.PinchActive) return new(StartPan: false, ClearHandoff: false);
            // Another gesture took over, or pan already resumed.
            if (input.GestureOwned || input.PanActive) return new(StartPan: false, ClearHandoff: true);
            // Only a pinch-eligible contact can continue the pan.
            if (!IsPinchContact(input.PointerKind)) return new(StartPan: false, ClearHandoff: true);
            return new(StartPan: true, ClearHandoff: true);
        }
    }
}

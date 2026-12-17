using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Fujify.Controls
{
    /// <summary>
    /// Prevents accidental Slider value changes when touch-scrolling vertically inside a ScrollViewer.
    /// On touch: vertical movement scrolls the parent ScrollViewer, deliberate horizontal drag scrubs the slider
    /// relative to its current value (no tap-jump), and mouse/pen input retains native instant behavior.
    /// </summary>
    internal sealed class TouchSliderScrollGuard
    {
        private enum GestureMode
        {
            None,
            Pending,
            Scroll,
            Slide
        }

        private readonly Control _owner;
        private readonly Action? _onBeginSlide;
        private readonly Action? _onEndSlide;

        private GestureMode _mode;
        private int _pointerId = -1;
        private IPointer? _activePointer;
        private Slider? _activeSlider;
        private ScrollViewer? _activeScrollViewer;
        private Point _startSvPos;
        private Vector _startOffset;
        private double _slideAnchorX;
        private double _slideAnchorValue;

        public Slider? ActiveSlider => _activeSlider;

        private TouchSliderScrollGuard(Control owner, Action? onBeginSlide, Action? onEndSlide)
        {
            _owner = owner;
            _onBeginSlide = onBeginSlide;
            _onEndSlide = onEndSlide;
        }

        public static TouchSliderScrollGuard Attach(Control owner, Action? onBeginSlide = null, Action? onEndSlide = null)
        {
            var guard = new TouchSliderScrollGuard(owner, onBeginSlide, onEndSlide);
            owner.AddHandler(InputElement.PointerPressedEvent, guard.OnPointerPressed, RoutingStrategies.Tunnel);
            owner.AddHandler(InputElement.PointerMovedEvent, guard.OnPointerMoved, RoutingStrategies.Tunnel);
            owner.AddHandler(InputElement.PointerReleasedEvent, guard.OnPointerReleased, RoutingStrategies.Tunnel);
            owner.AddHandler(InputElement.PointerCaptureLostEvent, guard.OnPointerCaptureLost, RoutingStrategies.Tunnel);
            return guard;
        }

        private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (e.Pointer.Type != PointerType.Touch || e.ClickCount == 2)
            {
                return;
            }

            if (e.Source is not Visual srcVisual)
            {
                return;
            }

            var slider = srcVisual.FindAncestorOfType<Slider>(includeSelf: true);
            if (slider == null || !slider.IsEffectivelyEnabled)
            {
                return;
            }

            var sv = slider.FindAncestorOfType<ScrollViewer>();
            if (sv == null || sv.VerticalScrollBarVisibility == ScrollBarVisibility.Disabled)
            {
                return;
            }

            // A new touch on a slider must end the previous gesture first. If the
            // second contact only taps, its release would otherwise finish a
            // non-slide gesture and the first slide's EndInteractiveEdit is lost.
            if (_mode != GestureMode.None)
            {
                FinishGesture(_activePointer);
            }

            _activeSlider = slider;
            _activeScrollViewer = sv;
            _pointerId = e.Pointer.Id;
            _activePointer = e.Pointer;
            _startSvPos = e.GetPosition(sv);
            _startOffset = sv.Offset;
            _mode = GestureMode.Pending;

            e.Pointer.Capture(_owner);
            e.Handled = true;
        }

        private void OnPointerMoved(object? sender, PointerEventArgs e)
        {
            if (_mode == GestureMode.None || _activeSlider == null || _activeScrollViewer == null || e.Pointer.Id != _pointerId)
            {
                return;
            }

            Point pos = e.GetPosition(_activeScrollViewer);
            double dx = pos.X - _startSvPos.X;
            double dy = pos.Y - _startSvPos.Y;

            if (_mode == GestureMode.Pending)
            {
                if (Math.Abs(dy) >= 8.0 && Math.Abs(dy) >= Math.Abs(dx))
                {
                    _mode = GestureMode.Scroll;
                }
                else if (Math.Abs(dx) >= 10.0 && Math.Abs(dx) > Math.Abs(dy) * 1.25)
                {
                    _mode = GestureMode.Slide;
                    _slideAnchorX = pos.X;
                    _slideAnchorValue = _activeSlider.Value;
                    _onBeginSlide?.Invoke();
                }
            }

            if (_mode == GestureMode.Scroll)
            {
                double maxY = Math.Max(0.0, _activeScrollViewer.Extent.Height - _activeScrollViewer.Viewport.Height);
                double nextY = Math.Clamp(_startOffset.Y - dy, 0.0, maxY);
                _activeScrollViewer.Offset = new Vector(_startOffset.X, nextY);
                e.Handled = true;
            }
            else if (_mode == GestureMode.Slide)
            {
                double trackW = Math.Max(48.0, _activeSlider.Bounds.Width - 16.0);
                double range = _activeSlider.Maximum - _activeSlider.Minimum;
                if (range > 0.0)
                {
                    double rawVal = _slideAnchorValue + ((pos.X - _slideAnchorX) / trackW) * range;
                    if (_activeSlider.IsSnapToTickEnabled && _activeSlider.TickFrequency > 0.0)
                    {
                        double tick = _activeSlider.TickFrequency;
                        rawVal = _activeSlider.Minimum + Math.Round((rawVal - _activeSlider.Minimum) / tick) * tick;
                    }
                    _activeSlider.Value = Math.Clamp(rawVal, _activeSlider.Minimum, _activeSlider.Maximum);
                }
                e.Handled = true;
            }
        }

        private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
        {
            if (_mode == GestureMode.None || e.Pointer.Id != _pointerId)
            {
                return;
            }

            FinishGesture(e.Pointer);
            e.Handled = true;
        }

        private void OnPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
        {
            if (_mode == GestureMode.None || e.Pointer.Id != _pointerId)
            {
                return;
            }

            FinishGesture(e.Pointer);
        }

        private void FinishGesture(IPointer? pointer)
        {
            if (_mode == GestureMode.Slide)
            {
                _onEndSlide?.Invoke();
            }

            IPointer? capturedPointer = pointer ?? _activePointer;
            _mode = GestureMode.None;
            _pointerId = -1;
            _activePointer = null;
            _activeSlider = null;
            _activeScrollViewer = null;

            if (capturedPointer != null && ReferenceEquals(capturedPointer.Captured, _owner))
            {
                capturedPointer.Capture(null);
            }
        }
    }
}

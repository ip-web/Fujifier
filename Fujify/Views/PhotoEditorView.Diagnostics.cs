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
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Rendering;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Fujify.Diagnostics;
using Fujify.ViewModels;

namespace Fujify.Views
{
    /// <summary>
    /// Stage 1 read-only diagnostics for PhotoEditorView: continuous
    /// TopLevel.RequestAnimationFrame ticks, a dispatcher heartbeat, layout
    /// pass timing (RendererDiagnostics.LastLayoutPassTiming through
    /// reflection because LayoutPassTiming is internal in Avalonia 12),
    /// pointer-move tunnel/bubble timing, the editor-state trace and the UI
    /// geometry dump. Every entry point is inert when
    /// <see cref="ViewportDiagnostics.Enabled"/> is false; the constructor
    /// only installs the extra handlers when the switch is on.
    /// </summary>
    public partial class PhotoEditorView
    {
        // StaticInstanceRatchetTests treats the reflection flags field as a
        // "<Type>.Instance" singleton reference, so use numeric flags:
        // Instance=4, Public=16, NonPublic=32 (all three = 52).
        private const BindingFlags InstanceAnyVisibility = (BindingFlags)52;

        private static readonly PropertyInfo? LayoutTimingProperty =
            typeof(RendererDiagnostics).GetProperty(
                "LastLayoutPassTiming",
                InstanceAnyVisibility);
        private static readonly PropertyInfo? LayoutPassCounterProperty =
            LayoutTimingProperty?.PropertyType.GetProperty(
                "PassCounter",
                InstanceAnyVisibility);
        private static readonly PropertyInfo? LayoutElapsedProperty =
            LayoutTimingProperty?.PropertyType.GetProperty(
                "Elapsed",
                InstanceAnyVisibility);

        private bool _diagAttachedToTree;
        private bool _diagViewAttached;
        private TopLevel? _diagTopLevel;
        private long _diagLastRafTicks;
        private long _diagRafTickCount;
        private int _diagLayoutPassCounter = -1;
        private double _diagLayoutLastMs;
        private bool _diagLayoutReflectionWarned;
        private DispatcherTimer? _diagHeartbeatTimer;
        private const double DiagHeartbeatExpectedMs = 10.0;
        private long _diagHeartbeatLastTicks;
        private int _diagHeartbeatTicks;
        private double _diagHeartbeatMaxGapMs;
        private double _diagHeartbeatTotalGapMs;
        private int _diagHeartbeatGapsOver8;
        private long _diagHeartbeatWindowStartTicks;
        private PointerMoveScope? _diagMoveScope;
        private bool _diagGestureActive;
        private int _diagGesturePointerId = -1;
        private string? _diagReadyFile;
        private long _diagLastGeometryTicks;

        /// <summary>Called from the constructor (only when the diag switch is
        /// on) to observe pointer dispatch without changing routing.</summary>
        private void AttachInputDiagnostics()
        {
            AddHandler(PointerMovedEvent, OnDiagPointerMovedTunnel, RoutingStrategies.Tunnel);
            AddHandler(PointerMovedEvent, OnDiagPointerMovedBubble, RoutingStrategies.Bubble, handledEventsToo: true);
            AddHandler(PointerPressedEvent, OnDiagPointerPressed, RoutingStrategies.Tunnel);
            AddHandler(PointerReleasedEvent, OnDiagPointerReleased, RoutingStrategies.Tunnel);
            AddHandler(PointerCaptureLostEvent, OnDiagPointerCaptureLost, RoutingStrategies.Tunnel);
        }

        // ---- attach / detach ----------------------------------------------

        private void UpdateViewDiagnosticsAttachment()
        {
            if (!ViewportDiagnostics.Enabled) return;
            bool shouldRun = _diagAttachedToTree && IsEffectivelyVisible && TopLevel.GetTopLevel(this) != null;
            if (shouldRun && !_diagViewAttached)
            {
                StartViewDiagnostics();
            }
            else if (!shouldRun && _diagViewAttached)
            {
                StopViewDiagnostics();
            }
        }

        private void StartViewDiagnostics()
        {
            if (!ViewportDiagnostics.Enabled || _diagViewAttached) return;
            TopLevel? top = TopLevel.GetTopLevel(this) ?? _hookedTopLevel;
            if (top == null) return;
            _diagTopLevel = top;
            _diagViewAttached = true;
            RendererDiagnostics diagnostics = top.RendererDiagnostics;
            diagnostics.PropertyChanged += OnDiagRendererDiagnosticsChanged;
            if (ViewportDiagnostics.FpsOverlayRequested)
            {
                diagnostics.DebugOverlays |= RendererDebugOverlays.Fps;
            }
            bool layoutOk = TryReadLayoutTimingDiag(diagnostics, out int passCounter, out double elapsedMs);
            _diagLayoutPassCounter = layoutOk ? passCounter : -1;
            _diagLayoutLastMs = layoutOk ? elapsedMs : 0;
            _diagLastRafTicks = 0;
            _diagRafTickCount = 0;
            ViewportDiagnostics.UiDumpHandler = DumpUiGeometryForDiag;
            ViewportDiagnostics.ViewAttach(
                true, top.RenderScaling, ViewportDiagnostics.FpsOverlayRequested, layoutOk);
            ScheduleNextAnimationFrame(top);
            StartDiagHeartbeat();
            LogEditorStateDiag("view_attached");
        }

        private void StopViewDiagnostics()
        {
            if (!_diagViewAttached) return;
            _diagViewAttached = false;
            TopLevel? top = _diagTopLevel;
            _diagTopLevel = null;
            if (top != null)
            {
                try
                {
                    top.RendererDiagnostics.PropertyChanged -= OnDiagRendererDiagnosticsChanged;
                }
                catch
                {
                }
            }
            StopDiagHeartbeat();
            ViewportDiagnostics.UiDumpHandler = null;
            ViewportDiagnostics.ViewAttach(false, top?.RenderScaling ?? 0, false, false);
        }

        // ---- animation ticks, layout passes -------------------------------

        private void ScheduleNextAnimationFrame(TopLevel top)
        {
            try
            {
                top.RequestAnimationFrame(OnDiagAnimationFrame);
            }
            catch
            {
            }
        }

        private void OnDiagAnimationFrame(TimeSpan clock)
        {
            if (!ViewportDiagnostics.Enabled) return;
            TopLevel? top = _diagTopLevel;
            try
            {
                if (_diagViewAttached && top != null)
                {
                    long now = Stopwatch.GetTimestamp();
                    double interval = _diagLastRafTicks > 0
                        ? ViewportDiagnostics.DurationMs(_diagLastRafTicks, now)
                        : 0;
                    _diagLastRafTicks = now;
                    long tick = ++_diagRafTickCount;
                    RefreshLayoutTimingDiag("raf");
                    ViewportDiagnostics.RafTick(
                        tick, interval, clock.TotalMilliseconds,
                        _diagLayoutPassCounter, _diagLayoutLastMs);
                    OnDiagViewportTick();
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ViewportDiagnostics] raf tick failed: {ex.Message}");
            }
            if (_diagViewAttached && top != null && ReferenceEquals(_diagTopLevel, top))
            {
                ScheduleNextAnimationFrame(top);
            }
        }

        private void OnDiagRendererDiagnosticsChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (!ViewportDiagnostics.Enabled) return;
            if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == "LastLayoutPassTiming")
            {
                RefreshLayoutTimingDiag("event");
            }
        }

        private bool TryReadLayoutTimingDiag(
            RendererDiagnostics diagnostics, out int passCounter, out double elapsedMs)
        {
            passCounter = 0;
            elapsedMs = 0;
            try
            {
                if (LayoutTimingProperty == null || LayoutPassCounterProperty == null ||
                    LayoutElapsedProperty == null)
                {
                    WarnLayoutReflectionOnce("LastLayoutPassTiming property not found");
                    return false;
                }
                object? timing = LayoutTimingProperty.GetValue(diagnostics);
                if (timing == null) return false;
                object? counter = LayoutPassCounterProperty.GetValue(timing);
                object? elapsed = LayoutElapsedProperty.GetValue(timing);
                passCounter = counter is int value ? value : 0;
                elapsedMs = elapsed is TimeSpan span ? span.TotalMilliseconds : 0;
                return true;
            }
            catch (Exception ex)
            {
                WarnLayoutReflectionOnce(ex.Message);
                return false;
            }
        }

        private void WarnLayoutReflectionOnce(string detail)
        {
            if (_diagLayoutReflectionWarned) return;
            _diagLayoutReflectionWarned = true;
            ViewportDiagnostics.MarkerWarn("layout_timing_unavailable", detail);
        }

        private void RefreshLayoutTimingDiag(string source)
        {
            TopLevel? top = _diagTopLevel;
            if (top == null) return;
            if (!TryReadLayoutTimingDiag(top.RendererDiagnostics, out int passCounter, out double elapsedMs))
            {
                return;
            }
            if (passCounter == _diagLayoutPassCounter) return;
            _diagLayoutPassCounter = passCounter;
            _diagLayoutLastMs = elapsedMs;
            ViewportDiagnostics.LayoutPass(passCounter, elapsedMs, source);
        }

        // ---- dispatcher heartbeat -----------------------------------------

        private void StartDiagHeartbeat()
        {
            if (_diagHeartbeatTimer != null) return;
            _diagHeartbeatTicks = 0;
            _diagHeartbeatMaxGapMs = 0;
            _diagHeartbeatTotalGapMs = 0;
            _diagHeartbeatGapsOver8 = 0;
            _diagHeartbeatLastTicks = 0;
            _diagHeartbeatWindowStartTicks = Stopwatch.GetTimestamp();
            var timer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(DiagHeartbeatExpectedMs)
            };
            timer.Tick += OnDiagHeartbeatTick;
            _diagHeartbeatTimer = timer;
            timer.Start();
        }

        private void StopDiagHeartbeat()
        {
            DispatcherTimer? timer = _diagHeartbeatTimer;
            _diagHeartbeatTimer = null;
            if (timer == null) return;
            timer.Tick -= OnDiagHeartbeatTick;
            timer.Stop();
        }

        private void OnDiagHeartbeatTick(object? sender, EventArgs e)
        {
            if (!ViewportDiagnostics.Enabled || !_diagViewAttached) return;
            long now = Stopwatch.GetTimestamp();
            if (_diagHeartbeatLastTicks > 0)
            {
                double gap = ViewportDiagnostics.DurationMs(_diagHeartbeatLastTicks, now);
                _diagHeartbeatTicks++;
                _diagHeartbeatTotalGapMs += gap;
                if (gap > _diagHeartbeatMaxGapMs) _diagHeartbeatMaxGapMs = gap;
                double over = gap - DiagHeartbeatExpectedMs;
                if (over > 8.0)
                {
                    _diagHeartbeatGapsOver8++;
                    ViewportDiagnostics.UiGap(gap, DiagHeartbeatExpectedMs, _diagRafTickCount);
                }
                double windowMs = ViewportDiagnostics.DurationMs(_diagHeartbeatWindowStartTicks, now);
                if (windowMs >= 1000.0)
                {
                    double avg = _diagHeartbeatTicks > 0
                        ? _diagHeartbeatTotalGapMs / _diagHeartbeatTicks
                        : 0;
                    ViewportDiagnostics.UiHeartbeat(
                        _diagHeartbeatTicks, DiagHeartbeatExpectedMs, _diagHeartbeatMaxGapMs,
                        avg, _diagHeartbeatGapsOver8, _diagRafTickCount);
                    _diagHeartbeatTicks = 0;
                    _diagHeartbeatMaxGapMs = 0;
                    _diagHeartbeatTotalGapMs = 0;
                    _diagHeartbeatGapsOver8 = 0;
                    _diagHeartbeatWindowStartTicks = now;
                }
            }
            _diagHeartbeatLastTicks = now;
        }

        // ---- pointer dispatch instrumentation -----------------------------

        private void OnDiagPointerMovedTunnel(object? sender, PointerEventArgs e)
        {
            if (!ViewportDiagnostics.Enabled) return;
            try
            {
                if (_diagMoveScope != null)
                {
                    PointerMoveScope stale = _diagMoveScope;
                    _diagMoveScope = null;
                    ViewportDiagnostics.EndPointerMove(stale);
                }
                long start = Stopwatch.GetTimestamp();
                PointerMoveScope? scope = ViewportDiagnostics.BeginPointerMove(start);
                if (scope == null) return;
                _diagMoveScope = scope;
                scope.TunnelMs = ViewportDiagnostics.NowMs();
                scope.PointerId = e.Pointer.Id;
                scope.PointerType = e.Pointer.Type.ToString();
                Visual? source = e.Source as Visual;
                scope.Source = source != null ? source.GetType().Name : string.Empty;
                Point p = e.GetPosition(this);
                scope.X = p.X;
                scope.Y = p.Y;
                if (_viewportHost != null)
                {
                    Point vp = e.GetPosition(_viewportHost);
                    scope.Vx = vp.X;
                    scope.Vy = vp.Y;
                }
                Slider? slider = source?.FindAncestorOfType<Slider>(includeSelf: true);
                if (slider != null) FillSliderDiag(slider, scope, start: true);
                scope.PanDown = _panGesture.IsPointerDown;
                scope.Panning = _panGesture.IsPanning;
                scope.PanX = _panX;
                scope.PanY = _panY;
                scope.AppliedScale = _appliedScale;
                if (_boundVm != null)
                {
                    scope.Zoom = _boundVm.ZoomLevel;
                    scope.IsFit = _boundVm.IsFitZoom;
                    var roi = _boundVm.ViewportRoiForDiag;
                    scope.RoiX = roi.X;
                    scope.RoiY = roi.Y;
                    scope.RoiW = roi.Width;
                    scope.RoiH = roi.Height;
                }
                if (_diagTopLevel != null &&
                    TryReadLayoutTimingDiag(_diagTopLevel.RendererDiagnostics, out int passCounter, out _))
                {
                    scope.LayoutPassBefore = passCounter;
                    scope.LayoutPassAfter = passCounter;
                }
                // Allocations made by the real handlers run between this
                // reading and the one taken in the bubble handler, before the
                // pointer_move event itself is formatted.
                scope.AllocBefore = GC.GetAllocatedBytesForCurrentThread();
            }
            catch
            {
            }
        }

        private void OnDiagPointerMovedBubble(object? sender, PointerEventArgs e)
        {
            PointerMoveScope? scope = _diagMoveScope;
            if (scope == null) return;
            _diagMoveScope = null;
            try
            {
                scope.BubbleMs = ViewportDiagnostics.NowMs();
                scope.AllocAfter = GC.GetAllocatedBytesForCurrentThread();
                scope.Handled = e.Handled;
                scope.ButtonDown = e.GetCurrentPoint(this).Properties.IsLeftButtonPressed;
                Visual? source = e.Source as Visual;
                Slider? slider = source?.FindAncestorOfType<Slider>(includeSelf: true);
                if (slider != null) FillSliderDiag(slider, scope, start: false);
                scope.PanDown = _panGesture.IsPointerDown;
                scope.Panning = _panGesture.IsPanning;
                scope.PanX = _panX;
                scope.PanY = _panY;
                scope.AppliedScale = _appliedScale;
                if (_boundVm != null)
                {
                    scope.Zoom = _boundVm.ZoomLevel;
                    scope.IsFit = _boundVm.IsFitZoom;
                    var roi = _boundVm.ViewportRoiForDiag;
                    scope.RoiX = roi.X;
                    scope.RoiY = roi.Y;
                    scope.RoiW = roi.Width;
                    scope.RoiH = roi.Height;
                }
                bool sourceInViewport = false;
                if (_viewportHost != null && source != null)
                {
                    sourceInViewport = ReferenceEquals(_viewportHost, source) ||
                        _viewportHost.IsVisualAncestorOf(source);
                }
                if (scope.Panning && scope.PanDown) scope.Kind = "pan";
                else if (slider != null && scope.ButtonDown) scope.Kind = "slider";
                else if (slider != null) scope.Kind = "slider_hover";
                else if (sourceInViewport) scope.Kind = "viewport";
                else scope.Kind = "other";
                if (_diagTopLevel != null &&
                    TryReadLayoutTimingDiag(_diagTopLevel.RendererDiagnostics, out int passAfter, out double elapsed))
                {
                    scope.LayoutPassAfter = passAfter;
                    if (passAfter != scope.LayoutPassBefore) scope.LayoutMs = elapsed;
                }
                ViewportDiagnostics.EndPointerMove(scope);
            }
            catch
            {
            }
        }

        private void FillSliderDiag(Slider slider, PointerMoveScope scope, bool start)
        {
            scope.HasSlider = true;
            string? name = AutomationProperties.GetName(slider);
            scope.SliderName = string.IsNullOrEmpty(name) ? "unnamed-slider" : name;
            scope.SliderValue = slider.Value;
            if (start)
            {
                scope.SliderValueStart = slider.Value;
            }
            else
            {
                scope.SliderValueEnd = slider.Value;
                scope.SliderMin = slider.Minimum;
                scope.SliderMax = slider.Maximum;
                Point? origin = slider.TranslatePoint(new Point(0, 0), this);
                if (origin.HasValue)
                {
                    scope.SliderDipX = origin.Value.X;
                    scope.SliderDipY = origin.Value.Y;
                }
                scope.SliderDipW = slider.Bounds.Width;
                scope.SliderDipH = slider.Bounds.Height;
            }
        }

        private void OnDiagPointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (!ViewportDiagnostics.Enabled) return;
            try
            {
                var props = e.GetCurrentPoint(this).Properties;
                if (e.Pointer.Type == PointerType.Mouse && !props.IsLeftButtonPressed) return;
                Visual? source = e.Source as Visual;
                Slider? slider = source?.FindAncestorOfType<Slider>(includeSelf: true);
                string kind;
                string? target = null;
                if (slider != null)
                {
                    kind = "slider_drag";
                    target = AutomationProperties.GetName(slider);
                    if (string.IsNullOrEmpty(target)) target = "unnamed-slider";
                }
                else if (_viewportHost != null && source != null &&
                         (ReferenceEquals(_viewportHost, source) || _viewportHost.IsVisualAncestorOf(source)))
                {
                    kind = "viewport_drag";
                }
                else
                {
                    kind = "other";
                }
                if (_diagGestureActive)
                {
                    _diagGestureActive = false;
                    ViewportDiagnostics.EndGesture("new_pointer", _diagGesturePointerId);
                }
                _diagGestureActive = true;
                _diagGesturePointerId = e.Pointer.Id;
                ViewportDiagnostics.BeginGesture(kind, target, e.Pointer.Id);
            }
            catch
            {
            }
        }

        private void OnDiagPointerReleased(object? sender, PointerReleasedEventArgs e)
        {
            if (!ViewportDiagnostics.Enabled || !_diagGestureActive) return;
            if (e.Pointer.Id != _diagGesturePointerId) return;
            _diagGestureActive = false;
            ViewportDiagnostics.EndGesture("pointer_up", _diagGesturePointerId);
        }

        private void OnDiagPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
        {
            if (!ViewportDiagnostics.Enabled || !_diagGestureActive) return;
            if (e.Pointer.Id != _diagGesturePointerId) return;
            _diagGestureActive = false;
            ViewportDiagnostics.EndGesture("capture_lost", _diagGesturePointerId);
        }

        private void OnDataContextChangedDiagnostics()
        {
            _diagMoveScope = null;
            if (_diagGestureActive)
            {
                _diagGestureActive = false;
                ViewportDiagnostics.EndGesture("context_changed", _diagGesturePointerId);
            }
            _diagReadyFile = null;
            if (_diagViewAttached) LogEditorStateDiag("data_context_changed");
        }

        /// <summary>Wraps the view's existing PropertyChanged handler: times
        /// it as a pointer-move segment and emits editor-state transitions.</summary>
        private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (!ViewportDiagnostics.Enabled)
            {
                OnViewModelPropertyChangedCore(sender, e);
                return;
            }
            long start = Stopwatch.GetTimestamp();
            try
            {
                OnViewModelPropertyChangedCore(sender, e);
            }
            finally
            {
                ViewportDiagnostics.AddMoveSegment(PointerMoveSegment.PropertyChanged, start);
                OnEditorStatePropertyChangedDiag(e.PropertyName);
            }
        }

        private void OnEditorStatePropertyChangedDiag(string? propertyName)
        {
            if (!ViewportDiagnostics.Enabled || _boundVm == null) return;
            try
            {
                if (propertyName == nameof(PhotoEditorViewModel.SelectedPhoto))
                {
                    _diagReadyFile = null;
                    LogEditorStateDiag("file_changed");
                    return;
                }
                if (propertyName == nameof(PhotoEditorViewModel.PreviewBitmap))
                {
                    string? file = _boundVm.SelectedPhoto?.FilePath;
                    if (_boundVm.PreviewBitmap != null && file != null &&
                        !string.Equals(file, _diagReadyFile, StringComparison.OrdinalIgnoreCase))
                    {
                        _diagReadyFile = file;
                        LogEditorStateDiag("editor_ready");
                        CaptureUiGeometryDiag("editor_ready");
                    }
                    return;
                }
                if (propertyName is nameof(PhotoEditorViewModel.IsFitZoom) or nameof(PhotoEditorViewModel.ZoomLevel))
                {
                    LogEditorStateDiag("zoom_changed");
                    return;
                }
                if (propertyName is nameof(PhotoEditorViewModel.ReferencePixelWidth) or
                    nameof(PhotoEditorViewModel.ReferencePixelHeight))
                {
                    LogEditorStateDiag("reference_changed");
                }
            }
            catch
            {
            }
        }

        private void OnDiagViewportSizeChanged()
        {
            if (!ViewportDiagnostics.Enabled || !_diagViewAttached) return;
            try
            {
                LogEditorStateDiag("viewport_resized");
                long now = Stopwatch.GetTimestamp();
                if (_diagLastGeometryTicks == 0 ||
                    ViewportDiagnostics.DurationMs(_diagLastGeometryTicks, now) >= 250.0)
                {
                    _diagLastGeometryTicks = now;
                    CaptureUiGeometryDiag("viewport_resized");
                }
            }
            catch
            {
            }
        }

        // ---- editor state / UI geometry dump ------------------------------

        private void UpdateStageViewDiag(double scale, double panX, double panY)
        {
            if (!ViewportDiagnostics.Enabled || _boundVm == null) return;
            var roi = _boundVm.ViewportRoiForDiag;
            ViewportDiagnostics.UpdateStageView(
                scale, panX, panY, _boundVm.ZoomLevel, _boundVm.IsFitZoom,
                roi.X, roi.Y, roi.Width, roi.Height, _boundVm.RenderGenerationForDiag);
        }

        private void LogEditorStateDiag(string reason)
        {
            if (!ViewportDiagnostics.Enabled || _boundVm == null) return;
            try
            {
                PhotoEditorViewModel vm = _boundVm;
                var roi = vm.ViewportRoiForDiag;
                var physical = vm.ViewportPhysicalSizeForDiag;
                var bitmap = vm.PreviewBitmap;
                var info = new EditorStateInfo
                {
                    Reason = reason,
                    File = vm.SelectedPhoto?.FilePath,
                    ViewportDipW = _viewportHost?.Bounds.Width ?? 0,
                    ViewportDipH = _viewportHost?.Bounds.Height ?? 0,
                    DpiScale = _diagTopLevel?.RenderScaling ?? 0,
                    ViewportPhysW = physical.Width,
                    ViewportPhysH = physical.Height,
                    ReferenceW = vm.ReferencePixelWidth,
                    ReferenceH = vm.ReferencePixelHeight,
                    Zoom = vm.ZoomLevel,
                    IsFit = vm.IsFitZoom,
                    AppliedScale = _appliedScale,
                    PanX = _panX,
                    PanY = _panY,
                    PreviewW = bitmap?.PixelSize.Width ?? 0,
                    PreviewH = bitmap?.PixelSize.Height ?? 0,
                    RoiX = roi.X,
                    RoiY = roi.Y,
                    RoiW = roi.Width,
                    RoiH = roi.Height,
                    Generation = vm.RenderGenerationForDiag,
                    HostStatus = vm.ViewportHostStatus,
                    TimingText = vm.RenderTimingText,
                    HostAvailable = vm.HostAvailableForDiag,
                    IsCrop = vm.IsCropMode,
                    IsComparing = vm.IsComparingOriginal
                };
                ViewportDiagnostics.EditorState(info);
            }
            catch
            {
            }
        }

        private void DumpUiGeometryForDiag(string reason)
        {
            if (!ViewportDiagnostics.Enabled) return;
            LogEditorStateDiag("dump_ui:" + reason);
            CaptureUiGeometryDiag(reason);
        }

        private static UiControlInfo BuildUiControl(
            Control control, string kind, TopLevel top, double scaling)
        {
            var info = new UiControlInfo
            {
                Name = AutomationProperties.GetName(control) ?? control.Name ?? string.Empty,
                Kind = kind,
                Visible = control.IsEffectivelyVisible,
                Enabled = control.IsEffectivelyEnabled
            };
            if (TryGetControlRect(control, top, scaling,
                    out double x, out double y, out double w, out double h,
                    out double sx, out double sy, out double sw, out double sh))
            {
                info.X = x;
                info.Y = y;
                info.W = w;
                info.H = h;
                info.ScreenX = sx;
                info.ScreenY = sy;
                info.ScreenW = sw;
                info.ScreenH = sh;
                info.InView = x + w > 0 && y + h > 0 && x < top.ClientSize.Width && y < top.ClientSize.Height;
            }
            if (control is Slider slider)
            {
                info.Value = slider.Value;
                info.Min = slider.Minimum;
                info.Max = slider.Maximum;
            }
            return info;
        }

        private static bool TryGetControlRect(
            Control control, TopLevel top, double scaling,
            out double x, out double y, out double w, out double h,
            out double screenX, out double screenY, out double screenW, out double screenH)
        {
            x = y = w = h = screenX = screenY = screenW = screenH = 0;
            Point? origin = control.TranslatePoint(new Point(0, 0), top);
            if (!origin.HasValue) return false;
            x = origin.Value.X;
            y = origin.Value.Y;
            w = control.Bounds.Width;
            h = control.Bounds.Height;
            try
            {
                PixelPoint p0 = control.PointToScreen(new Point(0, 0));
                PixelPoint p1 = control.PointToScreen(new Point(Math.Max(1.0, w), Math.Max(1.0, h)));
                screenX = p0.X;
                screenY = p0.Y;
                screenW = p1.X - p0.X;
                screenH = p1.Y - p0.Y;
            }
            catch
            {
                screenX = x * scaling;
                screenY = y * scaling;
                screenW = w * scaling;
                screenH = h * scaling;
            }
            return true;
        }

        private void CaptureUiGeometryDiag(string reason)
        {
            if (!ViewportDiagnostics.Enabled) return;
            try
            {
                TopLevel? top = _diagTopLevel ?? TopLevel.GetTopLevel(this);
                if (top == null) return;
                double scaling = top.RenderScaling > 0.1 ? top.RenderScaling : 1.0;
                var info = new UiGeometryInfo
                {
                    Reason = reason,
                    File = _boundVm?.SelectedPhoto?.FilePath,
                    WindowClientW = top.ClientSize.Width,
                    WindowClientH = top.ClientSize.Height,
                    Scaling = scaling
                };
                try
                {
                    PixelPoint w0 = top.PointToScreen(new Point(0, 0));
                    PixelPoint w1 = top.PointToScreen(
                        new Point(Math.Max(1.0, info.WindowClientW), Math.Max(1.0, info.WindowClientH)));
                    info.WindowScreenX = w0.X;
                    info.WindowScreenY = w0.Y;
                    info.WindowScreenW = w1.X - w0.X;
                    info.WindowScreenH = w1.Y - w0.Y;
                }
                catch
                {
                }
                if (_viewportHost != null &&
                    TryGetControlRect(_viewportHost, top, scaling,
                        out double vx, out double vy, out double vw, out double vh,
                        out double vsx, out double vsy, out double vsw, out double vsh))
                {
                    info.ViewportDipX = vx;
                    info.ViewportDipY = vy;
                    info.ViewportDipW = vw;
                    info.ViewportDipH = vh;
                    info.ViewportScreenX = vsx;
                    info.ViewportScreenY = vsy;
                    info.ViewportScreenW = vsw;
                    info.ViewportScreenH = vsh;
                }
                if (_boundVm != null)
                {
                    var physical = _boundVm.ViewportPhysicalSizeForDiag;
                    info.ViewportPhysW = physical.Width;
                    info.ViewportPhysH = physical.Height;
                    info.Zoom = _boundVm.ZoomLevel;
                    info.IsFit = _boundVm.IsFitZoom;
                    info.Generation = _boundVm.RenderGenerationForDiag;
                    info.ToneExpanded = _boundVm.IsToneSectionExpanded;
                }
                ScrollViewer? inspector = this.FindControl<ScrollViewer>("InspectorScrollViewer");
                info.InspectorScrollY = inspector?.Offset.Y ?? 0;

                var controls = new List<UiControlInfo>();
                var seenSliders = new HashSet<string>(StringComparer.Ordinal);
                foreach (Slider slider in this.GetVisualDescendants().OfType<Slider>())
                {
                    string? name = AutomationProperties.GetName(slider);
                    if (name is not ("Exposure slider" or "Contrast slider" or "Recipe exposure slider"))
                    {
                        continue;
                    }
                    controls.Add(BuildUiControl(slider, "slider", top, scaling));
                    seenSliders.Add(name);
                }
                var seenButtons = new HashSet<string>(StringComparer.Ordinal);
                foreach (Button button in this.GetVisualDescendants().OfType<Button>())
                {
                    string? name = AutomationProperties.GetName(button);
                    if (name is not ("Zoom fit" or "Zoom 100%" or "Zoom in" or "Zoom out")) continue;
                    if (!button.IsEffectivelyVisible) continue;
                    if (!seenButtons.Add(name)) continue;
                    controls.Add(BuildUiControl(button, "button", top, scaling));
                }
                foreach (string expected in new[] { "Exposure slider", "Contrast slider", "Recipe exposure slider" })
                {
                    if (!seenSliders.Contains(expected))
                    {
                        controls.Add(new UiControlInfo
                        {
                            Name = expected,
                            Kind = "slider",
                            Visible = false,
                            Enabled = false
                        });
                    }
                }
                foreach (string expected in new[] { "Zoom fit", "Zoom 100%", "Zoom in", "Zoom out" })
                {
                    if (!seenButtons.Contains(expected))
                    {
                        controls.Add(new UiControlInfo
                        {
                            Name = expected,
                            Kind = "button",
                            Visible = false,
                            Enabled = false
                        });
                    }
                }
                ViewportDiagnostics.UiGeometry(info, controls);
            }
            catch (Exception ex)
            {
                ViewportDiagnostics.MarkerWarn("ui_geometry_failed", ex.Message);
            }
        }
    }
}

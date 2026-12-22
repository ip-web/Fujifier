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
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Fujify.Diagnostics;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;

namespace Fujify.Views
{
    public partial class PhotoEditorView : UserControl
    {
        private PhotoEditorViewModel? _boundVm;
        private Canvas? _viewportHost;
        private Canvas? _imageStageCanvas;
        private Panel? _imageClipHost;
        private Image? _previewImage;
        private ScrollViewer? _filmstripScrollViewer;
        private Canvas? _cropOverlayCanvas;
        private Avalonia.Controls.Shapes.Rectangle? _cropMaskTop;
        private Avalonia.Controls.Shapes.Rectangle? _cropMaskBottom;
        private Avalonia.Controls.Shapes.Rectangle? _cropMaskLeft;
        private Avalonia.Controls.Shapes.Rectangle? _cropMaskRight;
        private Border? _cropFrameBorder;
        private Avalonia.Controls.Shapes.Line? _cropRuleV1;
        private Avalonia.Controls.Shapes.Line? _cropRuleV2;
        private Avalonia.Controls.Shapes.Line? _cropRuleH1;
        private Avalonia.Controls.Shapes.Line? _cropRuleH2;
        private Avalonia.Controls.Shapes.Line? _cropDiag1;
        private Avalonia.Controls.Shapes.Line? _cropDiag2;
        private Avalonia.Controls.Shapes.Line? _cropStraightenLine;
        private Border? _splitWipeHost;
        private Border? _splitBeforeClip;
        private Border? _splitDividerLine;
        private Image? _splitBeforeImage;
        private bool _isDraggingSplitWipe;
        private bool _isDrawingStraightenLine;
        private Point _drawLineStartImg;
        private Border? _cropHandleTL, _cropHandleTR, _cropHandleBL, _cropHandleBR;
        private Border? _cropHandleT, _cropHandleB, _cropHandleL, _cropHandleR;

        private TopLevel? _hookedTopLevel;
        private readonly ViewportPanGesture _panGesture = new();
        private BrushSizeDrag? _brushResize;
        private bool _brushResizeIsMask;

        private double _panX;
        private double _panY;
        private double _appliedScale = 1.0;
        private int _lastRefWidth;
        private int _lastRefHeight;
        private readonly ViewportGestureOwner _gestureOwner = new();
        private readonly Dictionary<int, IPointer> _pinchContacts = new();
        private ViewportPinchSession? _pinchSession;
        private readonly ViewportTouchPadPinch _touchPadPinch = new();
        // Trackpad magnify has no ScaleOrigin: the focal point is latched
        // where the gesture started.
        private Point? _touchPadPinchOrigin;
        private bool _touchPadPinchOwnsSession;
        // True from the magnify Started we own until its MagnifyEnded: the
        // wheel stays suppressed even when the adapter aborts early (a tool
        // took the gesture or the pointer left), because the physical
        // magnify keeps sending events until it ends.
        private bool _touchPadMagnifyInFlight;
        private bool _suppressZoomSync;
        private bool _releasingPinchCaptures;
        private int _remainingContactsAfterPinch;

        private Fujify.Controls.TouchSliderScrollGuard? _sliderScrollGuard;
        private readonly System.Collections.Generic.List<(Control Control, double Opacity, bool IsHitTestVisible)> _soloHiddenVisuals = new();
        private Border? _soloInspectorBorder;
        private IBrush? _soloSavedInspectorBg;
        private IBrush? _soloSavedInspectorBorderBrush;
        private Border? _soloHostRowBacker;
        private IBrush? _soloSavedHostRowBg;

        private enum CropDragHandle
        {
            None,
            Move,
            Rotate,
            TopLeft,
            Top,
            TopRight,
            Right,
            BottomRight,
            Bottom,
            BottomLeft,
            Left
        }

        /// <summary>
        /// Tracks the single pointer that owns the viewport pan gesture. A second
        /// contact is ignored until the first one ends, so another finger cannot
        /// overwrite the pan origin or start a second pan.
        /// </summary>
        internal sealed class ViewportPanGesture
        {
            public bool IsPointerDown { get; private set; }
            public bool IsPanning { get; private set; }
            public int PointerId { get; private set; } = -1;
            public Point StartPoint { get; private set; }
            public double StartPanX { get; private set; }
            public double StartPanY { get; private set; }

            public bool TryBegin(int pointerId, Point startPoint, double panX, double panY)
            {
                if (IsPointerDown) return false;
                IsPointerDown = true;
                IsPanning = false;
                PointerId = pointerId;
                StartPoint = startPoint;
                StartPanX = panX;
                StartPanY = panY;
                return true;
            }

            public bool IsActivePointer(int pointerId) => IsPointerDown && PointerId == pointerId;

            public bool TryUpdate(int pointerId, Point currentPoint, double threshold, out double panX, out double panY)
            {
                panX = StartPanX;
                panY = StartPanY;
                if (!IsActivePointer(pointerId)) return false;
                double dx = currentPoint.X - StartPoint.X;
                double dy = currentPoint.Y - StartPoint.Y;
                if (!IsPanning)
                {
                    if (Math.Abs(dx) < threshold && Math.Abs(dy) < threshold) return false;
                    IsPanning = true;
                }
                panX = StartPanX + dx;
                panY = StartPanY + dy;
                return true;
            }

            public bool End(int pointerId)
            {
                if (!IsActivePointer(pointerId)) return false;
                Reset();
                return true;
            }

            public void Reset()
            {
                IsPointerDown = false;
                IsPanning = false;
                PointerId = -1;
            }
        }

        private CropDragHandle _activeCropHandle = CropDragHandle.None;
        private Point _cropDragStartImg;
        private float _cropStartL, _cropStartT, _cropStartW, _cropStartH;
        private float _rotateStartAngleDeg;
        private double _rotatePrevPointerAngleRad;
        private double _rotateAccumDeltaDeg;
        private bool _rotateAngleChanged;
        private static Cursor? _cachedRotateCursor;

        public PhotoEditorView()
        {
            InitializeComponent();
            var toneCurve = this.FindControl<PhotoEditorInspectorPanel>("InspectorPanel")?.EditorToneCurve;
            if (toneCurve != null)
            {
                toneCurve.CurveChanged += pts => _boundVm?.UpdateActiveCurvePoints(pts);
            }
            var mobileToneCurve = this.FindControl<ToneCurveControl>("MobileToneCurve");
            if (mobileToneCurve != null)
            {
                mobileToneCurve.CurveChanged += pts => _boundVm?.UpdateActiveCurvePoints(pts);
            }
            _sliderScrollGuard = Fujify.Controls.TouchSliderScrollGuard.Attach(
                this,
                onBeginSlide: () =>
                {
                    _boundVm?.BeginInteractiveEdit();
                    EnterSliderSoloMode(_sliderScrollGuard?.ActiveSlider);
                },
                onEndSlide: () =>
                {
                    ExitSliderSoloMode();
                    _boundVm?.EndInteractiveEdit();
                });
            AddHandler(PointerPressedEvent, InspectorSlider_PointerPressed, RoutingStrategies.Tunnel);
            AddHandler(PointerReleasedEvent, InspectorSlider_PointerReleased, RoutingStrategies.Tunnel);
            AddHandler(PointerCaptureLostEvent, InspectorSlider_PointerCaptureLost, RoutingStrategies.Tunnel);
            // A modal tool owns the contacts while it drags: the pinch
            // recognizer must not steal them when a second finger lands.
            AddHandler(PointerPressedEvent, Viewport_PointerPressedTunnel, RoutingStrategies.Tunnel);
            if (ViewportDiagnostics.Enabled)
            {
                AttachInputDiagnostics();
            }
            _filmstripScrollViewer = this.FindControl<ScrollViewer>("FilmstripScrollViewer");
            _filmstripScrollViewer?.AddHandler(PointerWheelChangedEvent, Filmstrip_PointerWheelChanged, RoutingStrategies.Tunnel);
            AddHandler(DragDrop.DragOverEvent, OnDragOver);
            AddHandler(DragDrop.DropEvent, OnDrop);
            SizeChanged += OnViewSizeChanged;
            DataContextChanged += OnDataContextChanged;

            _viewportHost = this.FindControl<Canvas>("ViewportHost");
            _imageStageCanvas = this.FindControl<Canvas>("ImageStageCanvas");
            _imageClipHost = this.FindControl<Canvas>("ImageClipHost");
            _previewImage = this.FindControl<Image>("PreviewImage");
            _cropOverlayCanvas = this.FindControl<Canvas>("CropOverlayCanvas");
            _cropMaskTop = this.FindControl<Avalonia.Controls.Shapes.Rectangle>("CropMaskTop");
            _cropMaskBottom = this.FindControl<Avalonia.Controls.Shapes.Rectangle>("CropMaskBottom");
            _cropMaskLeft = this.FindControl<Avalonia.Controls.Shapes.Rectangle>("CropMaskLeft");
            _cropMaskRight = this.FindControl<Avalonia.Controls.Shapes.Rectangle>("CropMaskRight");
            _cropFrameBorder = this.FindControl<Border>("CropFrameBorder");
            _cropRuleV1 = this.FindControl<Avalonia.Controls.Shapes.Line>("CropRuleV1");
            _cropRuleV2 = this.FindControl<Avalonia.Controls.Shapes.Line>("CropRuleV2");
            _cropRuleH1 = this.FindControl<Avalonia.Controls.Shapes.Line>("CropRuleH1");
            _cropRuleH2 = this.FindControl<Avalonia.Controls.Shapes.Line>("CropRuleH2");
            _cropDiag1 = this.FindControl<Avalonia.Controls.Shapes.Line>("CropDiag1");
            _cropDiag2 = this.FindControl<Avalonia.Controls.Shapes.Line>("CropDiag2");
            _cropStraightenLine = this.FindControl<Avalonia.Controls.Shapes.Line>("CropStraightenLine");
            _splitWipeHost = this.FindControl<Border>("SplitWipeHost");
            _splitBeforeClip = this.FindControl<Border>("SplitBeforeClip");
            _splitDividerLine = this.FindControl<Border>("SplitDividerLine");
            _splitBeforeImage = this.FindControl<Image>("SplitBeforeImage");
            _cropHandleTL = this.FindControl<Border>("CropHandleTL");
            _cropHandleTR = this.FindControl<Border>("CropHandleTR");
            _cropHandleBL = this.FindControl<Border>("CropHandleBL");
            _cropHandleBR = this.FindControl<Border>("CropHandleBR");
            _cropHandleT = this.FindControl<Border>("CropHandleT");
            _cropHandleB = this.FindControl<Border>("CropHandleB");
            _cropHandleL = this.FindControl<Border>("CropHandleL");
            _cropHandleR = this.FindControl<Border>("CropHandleR");
            if (_viewportHost != null)
            {
                // B1-005: pinch-to-zoom on touch devices. Scale is cumulative for
                // the gesture, so the scale captured at its first event is the base.
                _viewportHost.GestureRecognizers.Add(new PinchGestureRecognizer());
                _viewportHost.Pinch += Viewport_Pinch;
                _viewportHost.PinchEnded += Viewport_PinchEnded;
                // A macOS trackpad pinch is a mouse-pointer magnify gesture,
                // not a touch/pen Pinch: the adapter feeds it into the same
                // focal session (see ViewportTouchPadPinch).
                _viewportHost.PointerTouchPadGestureMagnifyStarted += Viewport_TouchPadMagnifyStarted;
                _viewportHost.PointerTouchPadGestureMagnify += Viewport_TouchPadMagnify;
                _viewportHost.PointerTouchPadGestureMagnifyEnded += Viewport_TouchPadMagnifyEnded;
                _viewportHost.SizeChanged += (_, _) =>
                {
                    SyncViewportTransform(anchorToCenterOnZoomChange: false);
                    UpdateSplitWipeOverlay();
                    if (ViewportDiagnostics.Enabled) OnDiagViewportSizeChanged();
                };
                _viewportHost.AddHandler(PointerWheelChangedEvent, Viewport_PointerWheelChanged, RoutingStrategies.Tunnel);
                _viewportHost.PointerExited += Viewport_PointerExited;
            }
            InitializeMaskOverlayControls();
            InitializeHealOverlayControls();

            AttachedToVisualTree += OnAttachedToVisualTree;
            DetachedFromVisualTree += OnDetachedFromVisualTree;
            PropertyChanged += OnControlPropertyChanged;
        }

        private void OnControlPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property != IsVisibleProperty && e.Property != Visual.BoundsProperty) return;
            if (ViewportDiagnostics.Enabled && e.Property == IsVisibleProperty)
            {
                UpdateViewDiagnosticsAttachment();
            }

            // Size changes are handled by OnViewSizeChanged (responsive layout)
            // and the viewport's own SizeChanged (transform sync). Only visibility
            // changes can alter the viewport without a SizeChanged event.
            if (e.Property == IsVisibleProperty && IsEffectivelyVisible && Bounds.Width > 1)
            {
                ApplyResponsiveLayout(Bounds.Width);
                SyncViewportTransform(anchorToCenterOnZoomChange: false);
            }
            UpdateViewportHostSuspension();
        }

        internal static double ResolveSliderDefaultValue(object? tag, double asShotKelvin, double asShotTint)
        {
            if (tag is string s)
            {
                if (string.Equals(s, "AsShotK", StringComparison.Ordinal)) return asShotKelvin;
                if (string.Equals(s, "AsShotTint", StringComparison.Ordinal)) return asShotTint;
                if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
                {
                    return parsed;
                }
            }
            return 0.0;
        }

        internal static bool ShouldHandleUndoRedo(bool isTextInputSource, bool isEditorModalOpen)
            => !isTextInputSource && !isEditorModalOpen;

        internal static bool IsTextInputSource(object? source)
        {
            if (source is TextBox or NumericUpDown) return true;
            if (source is Visual visual)
            {
                return visual.FindAncestorOfType<TextBox>(includeSelf: true) != null
                    || visual.FindAncestorOfType<NumericUpDown>(includeSelf: true) != null;
            }
            return false;
        }

        private bool IsEditorModalOpen =>
            _boundVm != null && (
                _boundVm.IsExportModalOpen ||
                _boundVm.IsLutSetupOpen ||
                _boundVm.IsCopySettingsModalOpen ||
                _boundVm.IsImportTextRecipeModalOpen ||
                _boundVm.IsSaveRecipePromptOpen);

        private void InspectorSlider_PointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                return;
            }

            var srcVisual = e.Source as Visual;
            if (srcVisual?.FindAncestorOfType<ColorWheelControl>(includeSelf: true) != null ||
                srcVisual?.FindAncestorOfType<ToneCurveControl>(includeSelf: true) != null)
            {
                _boundVm?.BeginInteractiveEdit();
                return;
            }

            if (srcVisual?.FindAncestorOfType<Slider>(includeSelf: true) is not { } slider ||
                !slider.Classes.Contains("editor-slider"))
            {
                return;
            }

            if (e.ClickCount != 2)
            {
                _boundVm?.BeginInteractiveEdit();
                if (e.Pointer.Type != PointerType.Touch)
                {
                    EnterSliderSoloMode(slider);
                }
                return;
            }

            double asShotK = _boundVm?.SelectedPhoto?.AsShotKelvin ?? 5500.0;
            double asShotTint = _boundVm?.SelectedPhoto?.AsShotTint ?? 0.0;
            double defaultValue = ResolveSliderDefaultValue(slider.Tag, asShotK, asShotTint);

            slider.Value = Math.Clamp(defaultValue, slider.Minimum, slider.Maximum);
            e.Pointer.Capture(null);
            e.Handled = true;
        }

        private void InspectorSlider_PointerReleased(object? sender, PointerReleasedEventArgs e)
        {
            ExitSliderSoloMode();
            _boundVm?.EndInteractiveEdit();
        }

        private void InspectorSlider_PointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
        {
            ExitSliderSoloMode();
            _boundVm?.EndInteractiveEdit();
        }

        private void EnterSliderSoloMode(Slider? slider)
        {
            if (_boundVm == null || !_boundVm.IsMobileLayout || slider == null) return;
            var inspector = this.FindControl<Border>("InspectorColumn");
            if (inspector == null || !inspector.IsVisualAncestorOf(slider)) return;

            ExitSliderSoloMode();

            void HideControl(Control? c)
            {
                if (c == null) return;
                _soloHiddenVisuals.Add((c, c.Opacity, c.IsHitTestVisible));
                c.Opacity = 0;
                c.IsHitTestVisible = false;
            }

            // Hide blurred sheet surface, drawer header, bottom toolbar, and filmstrip so full image stays visible
            _soloInspectorBorder = inspector;
            _soloSavedInspectorBg = inspector.Background;
            _soloSavedInspectorBorderBrush = inspector.BorderBrush;
            inspector.Background = Brushes.Transparent;
            inspector.BorderBrush = Brushes.Transparent;

            HideControl(this.FindControl<Control>("InspectorGlassBackdrop"));
            HideControl(this.FindControl<Control>("InspectorHeaderBorder"));
            HideControl(this.FindControl<Control>("FilmstripBorder"));
            HideControl(this.FindControl<Control>("MobileBottomToolBar"));

            // Find immediate label/value row paired right above this slider inside its StackPanel
            Control? pairedHeader = null;
            if (slider.Parent is Panel immediatePanel)
            {
                int idx = immediatePanel.Children.IndexOf(slider);
                if (idx > 0 && immediatePanel.Children[idx - 1] is Control prevCtrl && prevCtrl is not Slider)
                {
                    pairedHeader = prevCtrl;
                }
            }

            // Walk upward from slider to InspectorColumn, hiding all sibling controls except ancestor chain + pairedHeader
            Control? current = slider;
            while (current != null && !ReferenceEquals(current, inspector))
            {
                if (current.Parent is Panel parentPanel)
                {
                    foreach (var sibling in parentPanel.Children)
                    {
                        if (ReferenceEquals(sibling, current) || ReferenceEquals(sibling, pairedHeader))
                        {
                            continue;
                        }
                        HideControl(sibling);
                    }
                }
                current = current.Parent as Control;
            }
        }

        private void ExitSliderSoloMode()
        {
            if (_soloInspectorBorder != null)
            {
                _soloInspectorBorder.Background = _soloSavedInspectorBg;
                _soloInspectorBorder.BorderBrush = _soloSavedInspectorBorderBrush;
                _soloInspectorBorder = null;
                _soloSavedInspectorBg = null;
                _soloSavedInspectorBorderBrush = null;
            }

            if (_soloHostRowBacker != null)
            {
                _soloHostRowBacker.Background = _soloSavedHostRowBg;
                _soloHostRowBacker = null;
                _soloSavedHostRowBg = null;
            }

            for (int i = _soloHiddenVisuals.Count - 1; i >= 0; i--)
            {
                var (ctrl, op, hit) = _soloHiddenVisuals[i];
                ctrl.Opacity = op;
                ctrl.IsHitTestVisible = hit;
            }
            _soloHiddenVisuals.Clear();
        }

        private void Filmstrip_PointerWheelChanged(object? sender, PointerWheelEventArgs e)
        {
            if (_filmstripScrollViewer == null) return;
            double maxX = Math.Max(0.0, _filmstripScrollViewer.Extent.Width - _filmstripScrollViewer.Viewport.Width);
            if (maxX <= 0.5) return;

            double delta = Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y) ? e.Delta.X : e.Delta.Y;
            if (Math.Abs(delta) < 1e-4) return;

            double nextX = Math.Clamp(_filmstripScrollViewer.Offset.X - delta * 72.0, 0.0, maxX);
            _filmstripScrollViewer.Offset = new Vector(nextX, _filmstripScrollViewer.Offset.Y);
            e.Handled = true;
        }

        private void FilmstripItem_PointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (_boundVm == null) return;
            if (e.Source is Visual src && src.FindAncestorOfType<Button>(includeSelf: true) != null) return;
            if (sender is not Control ctrlControl || ctrlControl.DataContext is not EditorPhotoItem item) return;

            var props = e.GetCurrentPoint(this).Properties;
            if (props.IsRightButtonPressed)
            {
                // Preserve multi-selection if right-clicking inside it; otherwise switch single selection before ContextMenu opens
                if (!item.IsSelected)
                {
                    _boundVm.SelectPhotoFromFilmstrip(item, ctrlPressed: false, shiftPressed: false);
                }
                return;
            }
            if (!props.IsLeftButtonPressed) return;

            bool ctrl = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
            bool shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;
            _boundVm.SelectPhotoFromFilmstrip(item, ctrl, shift);
            e.Handled = true;
        }

        private void OnAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
        {
            var top = TopLevel.GetTopLevel(this);
            if (top != null && !ReferenceEquals(_hookedTopLevel, top))
            {
                if (_hookedTopLevel != null)
                {
                    _hookedTopLevel.RemoveHandler(KeyDownEvent, TopLevel_KeyDown);
                    _hookedTopLevel.RemoveHandler(KeyUpEvent, TopLevel_KeyUp);
                    if (_hookedTopLevel is Window oldWin)
                    {
                        oldWin.Deactivated -= TopLevel_Deactivated;
                        oldWin.PropertyChanged -= TopLevel_WindowPropertyChanged;
                    }
                    _hookedTopLevel.ScalingChanged -= TopLevel_ScalingChanged;
                }
                _hookedTopLevel = top;
                _hookedTopLevel.AddHandler(KeyDownEvent, TopLevel_KeyDown, RoutingStrategies.Tunnel);
                _hookedTopLevel.AddHandler(KeyUpEvent, TopLevel_KeyUp, RoutingStrategies.Tunnel);
                _hookedTopLevel.ScalingChanged += TopLevel_ScalingChanged;
                if (top is Window win)
                {
                    win.Deactivated += TopLevel_Deactivated;
                    win.PropertyChanged += TopLevel_WindowPropertyChanged;
                }
            }
            if (ViewportDiagnostics.Enabled)
            {
                _diagAttachedToTree = true;
                UpdateViewDiagnosticsAttachment();
            }
            UpdateViewportHostSuspension();
        }

        private void OnDetachedFromVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
        {
            if (_hookedTopLevel != null)
            {
                _hookedTopLevel.RemoveHandler(KeyDownEvent, TopLevel_KeyDown);
                _hookedTopLevel.RemoveHandler(KeyUpEvent, TopLevel_KeyUp);
                if (_hookedTopLevel is Window win)
                {
                    win.Deactivated -= TopLevel_Deactivated;
                    win.PropertyChanged -= TopLevel_WindowPropertyChanged;
                }
                _hookedTopLevel.ScalingChanged -= TopLevel_ScalingChanged;
                _hookedTopLevel = null;
            }
            if (ViewportDiagnostics.Enabled)
            {
                _diagAttachedToTree = false;
                StopViewDiagnostics();
            }
            _isAltEraseHeld = false;
            // No contact survives leaving the tree: a stale entry would block
            // the next gesture.
            _pinchContacts.Clear();
            DiscardPinchState();
            _gestureOwner.Reset();
            _remainingContactsAfterPinch = 0;
            _boundVm?.SuspendViewportHost("view hidden");
            // V3: the editor is leaving the tree; destroy the viewport
            // device now rather than with the process.
            _boundVm?.DisposeViewportHost();
        }

        private void TopLevel_ScalingChanged(object? sender, EventArgs e)
        {
            SyncViewportTransform(anchorToCenterOnZoomChange: false);
        }

        private void TopLevel_WindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == Window.WindowStateProperty)
            {
                UpdateViewportHostSuspension();
            }
        }

        private void UpdateViewportHostSuspension()
        {
            if (_boundVm == null) return;
            if (_hookedTopLevel is Window { WindowState: WindowState.Minimized })
            {
                _boundVm.SuspendViewportHost("window minimized");
            }
            else if (!IsEffectivelyVisible)
            {
                _boundVm.SuspendViewportHost("view hidden");
            }
            else
            {
                _boundVm.ResumeViewportHost();
            }
        }

        private void TopLevel_Deactivated(object? sender, EventArgs e)
        {
            if (_isAltEraseHeld)
            {
                _isAltEraseHeld = false;
                UpdateBrushCursorVisual();
            }
        }

        private void TopLevel_KeyUp(object? sender, KeyEventArgs e)
        {
            bool altNow = (e.KeyModifiers & KeyModifiers.Alt) != 0 && e.Key is not (Key.LeftAlt or Key.RightAlt);
            if (_isAltEraseHeld != altNow)
            {
                _isAltEraseHeld = altNow;
                UpdateBrushCursorVisual();
            }
        }

        private void TopLevel_KeyDown(object? sender, KeyEventArgs e)
        {
            bool altNow = (e.KeyModifiers & KeyModifiers.Alt) != 0 || e.Key is Key.LeftAlt or Key.RightAlt;
            if (_isAltEraseHeld != altNow)
            {
                _isAltEraseHeld = altNow;
                UpdateBrushCursorVisual();
            }

            if (!IsEffectivelyVisible || !IsHitTestVisible || Opacity < 0.5 || _boundVm == null || !_boundVm.HasSelectedPhoto) return;

            bool ctrlOrCmd = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
            bool isTextInput = IsTextInputSource(e.Source);
            bool isModalOpen = IsEditorModalOpen;
            if (!ctrlOrCmd)
            {
                if (_boundVm.IsMaskMode && !isTextInput && !isModalOpen)
                {
                    if (e.Key == Key.O)
                    {
                        _boundVm.ShowMaskOverlay = !_boundVm.ShowMaskOverlay;
                        e.Handled = true;
                    }
                    else if (e.Key == Key.OemOpenBrackets && _boundVm.ActiveMaskTool == Fujify.Services.PhotoEditor.MaskComponentType.Brush)
                    {
                        _boundVm.BrushSize -= 6f;
                        e.Handled = true;
                    }
                    else if (e.Key == Key.OemCloseBrackets && _boundVm.ActiveMaskTool == Fujify.Services.PhotoEditor.MaskComponentType.Brush)
                    {
                        _boundVm.BrushSize += 6f;
                        e.Handled = true;
                    }
                }
                return;
            }

            if (!ShouldHandleUndoRedo(isTextInput, isModalOpen)) return;

            bool shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;
            if (e.Key == Key.Z && !shift)
            {
                if (_boundVm.UndoCommand.CanExecute(null))
                {
                    _boundVm.UndoCommand.Execute(null);
                    e.Handled = true;
                }
            }
            else if ((e.Key == Key.Y && !shift) || (e.Key == Key.Z && shift))
            {
                if (_boundVm.RedoCommand.CanExecute(null))
                {
                    _boundVm.RedoCommand.Execute(null);
                    e.Handled = true;
                }
            }
        }

        private void OnDataContextChanged(object? sender, EventArgs e)
        {
            if (_boundVm != null)
            {
                _boundVm.PropertyChanged -= OnViewModelPropertyChanged;
                _boundVm.MaskOverlayInvalidated -= UpdateMaskOverlay;
            }
            _boundVm = DataContext as PhotoEditorViewModel;
            if (_boundVm != null)
            {
                _boundVm.PropertyChanged += OnViewModelPropertyChanged;
                _boundVm.MaskOverlayInvalidated += UpdateMaskOverlay;
            }
            _lastRefWidth = 0;
            _lastRefHeight = 0;
            _lastLayoutCompact = null;
            _pendingSpotSourcePt = null;
            DiscardPinchState();
            if (_previewImage != null)
            {
                _previewImage.RenderTransform = null;
            }
            ApplyResponsiveLayout(Bounds.Width);
            SyncViewportTransform(anchorToCenterOnZoomChange: false);
            UpdateMaskOverlay();
            UpdateViewportHostSuspension();
            if (ViewportDiagnostics.Enabled) OnDataContextChangedDiagnostics();
        }

        private void OnViewModelPropertyChangedCore(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(PhotoEditorViewModel.SelectedPhoto))
            {
                _pendingSpotSourcePt = null;
                // A pending pinch belongs to the previous photo: drop it
                // without flushing its stale start zoom/reference dims.
                DiscardPinchState();
                if (_previewImage != null)
                {
                    _previewImage.RenderTransform = null;
                }
                UpdateCropOverlay();
                UpdateMaskOverlay();
            }
            else if (e.PropertyName is nameof(PhotoEditorViewModel.PreviewBitmap))
            {
                if (IsEffectivelyVisible && (_boundVm == null || !_boundVm.IsInteractiveViewportActive))
                {
                    SyncViewportTransform(anchorToCenterOnZoomChange: false);
                }
                UpdateCropPreviewRotationTransform();
                _previewImage?.InvalidateVisual();
                if (_maskLiveStrokePreview != null && _activeMaskDrag != MaskDragMode.BrushStroke)
                {
                    _maskLiveStrokePreview.IsVisible = false;
                }
            }
            else if (e.PropertyName is nameof(PhotoEditorViewModel.StraightenAngleDeg))
            {
                UpdateCropPreviewRotationTransform();
            }
            else if (e.PropertyName is nameof(PhotoEditorViewModel.ReferencePixelWidth)
                or nameof(PhotoEditorViewModel.ReferencePixelHeight))
            {
                SyncViewportTransform(anchorToCenterOnZoomChange: false);
                UpdateCropOverlay();
                UpdateMaskOverlay();
            }
            else if (e.PropertyName is nameof(PhotoEditorViewModel.ZoomLevel)
                or nameof(PhotoEditorViewModel.IsFitZoom))
            {
                // The pinch pump applies its own target matrix; the view model
                // zoom it mirrors must not re-apply the matrix here.
                if (_suppressZoomSync) return;
                SyncViewportTransform(anchorToCenterOnZoomChange: true);
                UpdateCropOverlay();
                UpdateMaskOverlay();
            }
            else if (e.PropertyName is nameof(PhotoEditorViewModel.IsCropMode))
            {
                if (_boundVm?.IsCropMode == true)
                {
                    var sv = this.FindControl<ScrollViewer>("InspectorScrollViewer");
                    if (sv != null) sv.Offset = new Vector(0, 0);
                }
                SyncViewportTransform(anchorToCenterOnZoomChange: false);
                UpdateCropOverlay();
                UpdateMaskOverlay();
            }
            else if (e.PropertyName is nameof(PhotoEditorViewModel.IsMaskMode))
            {
                if (_boundVm?.IsMaskMode == true)
                {
                    var sv = this.FindControl<ScrollViewer>("InspectorScrollViewer");
                    if (sv != null) sv.Offset = new Vector(0, 0);
                }
                UpdateMaskOverlay();
            }
            else if (e.PropertyName is nameof(PhotoEditorViewModel.IsSpotMode)
                or nameof(PhotoEditorViewModel.IsRedEyeMode)
                or nameof(PhotoEditorViewModel.ActiveSpotMode))
            {
                _pendingSpotSourcePt = null;
                if (_boundVm?.IsSpotMode == true || _boundVm?.IsRedEyeMode == true)
                {
                    var sv = this.FindControl<ScrollViewer>("InspectorScrollViewer");
                    if (sv != null) sv.Offset = new Vector(0, 0);
                }
                if (_boundVm?.IsSpotMode != true)
                {
                    HideHealLiveStroke();
                }
                UpdateSpotOverlay();
                UpdateHealCursorVisual();
            }
            else if (e.PropertyName is nameof(PhotoEditorViewModel.SpotSizeSlider)
                or nameof(PhotoEditorViewModel.SpotSize)
                or nameof(PhotoEditorViewModel.SpotFeather)
                or nameof(PhotoEditorViewModel.SpotOpacity))
            {
                UpdateHealCursorVisual();
            }
            else if (e.PropertyName is nameof(PhotoEditorViewModel.SpotsCount))
            {
                UpdateSpotOverlay();
            }
            else if (e.PropertyName is nameof(PhotoEditorViewModel.SplitWipePosition)
                or nameof(PhotoEditorViewModel.BeforeAfterMode)
                or nameof(PhotoEditorViewModel.BeforePreviewBitmap))
            {
                UpdateSplitWipeOverlay();
            }
            else if (e.PropertyName is nameof(PhotoEditorViewModel.IsRetouchRefining))
            {
                UpdateSpotOverlay();
            }
            else if (e.PropertyName is nameof(PhotoEditorViewModel.CropHeight)
                or nameof(PhotoEditorViewModel.CropOverlay)
                or nameof(PhotoEditorViewModel.IsStraightenLineToolActive)
                or nameof(PhotoEditorViewModel.FlipHorizontal)
                or nameof(PhotoEditorViewModel.FlipVertical)
                || string.IsNullOrEmpty(e.PropertyName))
            {
                UpdateCropOverlay();
                UpdateMaskOverlay();
                UpdateSplitWipeOverlay();
            }
        }

        internal static double ComputeFitScale(double vpW, double vpH, int refW, int refH, bool isCropMode)
        {
            if (refW <= 0 || refH <= 0) return 1.0;
            double pad = isCropMode ? 56.0 : 20.0;
            return Math.Clamp(Math.Min((vpW - pad) / refW, (vpH - pad) / refH), 0.05, 6.0);
        }

        internal static (double PanX, double PanY) ComputeAnchoredZoomPan(
            double anchorX, double anchorY, double panX, double panY, double oldScale, double newScale)
        {
            if (oldScale <= 0) return (panX, panY);
            double imgX = (anchorX - panX) / oldScale;
            double imgY = (anchorY - panY) / oldScale;
            return (anchorX - imgX * newScale, anchorY - imgY * newScale);
        }

        /// <summary>
        /// B1-003: 100% zoom means one image pixel per device pixel, so the DIP
        /// transform scale is the user-facing zoom divided by the render scaling.
        /// The implementation lives in <see cref="ViewportFrameMath"/>; this
        /// wrapper keeps the existing view-level test oracle.
        /// </summary>
        internal static double ComputeDipScale(double zoomLevel, double dpiScale) =>
            ViewportFrameMath.ComputeDipScale(zoomLevel, dpiScale);

        /// <summary>Inverse of <see cref="ComputeDipScale"/>: DIP scale to user-facing zoom.</summary>
        internal static double ComputeZoomLevel(double dipScale, double dpiScale) =>
            ViewportFrameMath.ComputeZoomLevel(dipScale, dpiScale);

        /// <summary>
        /// B1-005: PinchEventArgs.Scale is cumulative since the gesture started, so
        /// the DIP scale to apply is the gesture-start scale times that cumulative value.
        /// </summary>
        internal static double ComputePinchDipScale(double startDipScale, double cumulativeScale)
        {
            if (!double.IsFinite(cumulativeScale) || cumulativeScale <= 0) return startDipScale;
            return startDipScale * cumulativeScale;
        }

        private double GetRenderScaling()
        {
            double dpiScale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
            return double.IsFinite(dpiScale) && dpiScale > 0.1 ? dpiScale : 1.0;
        }

        private void SyncViewportTransform(bool anchorToCenterOnZoomChange)
        {
            if (_boundVm == null || _viewportHost == null || _previewImage == null || _imageStageCanvas == null) return;
            // While a pinch runs the pump owns the stage matrix: re-deriving it
            // from the view model zoom would fight the focal target.
            if (_pinchSession is { IsActive: true }) return;
            if (!IsEffectivelyVisible || _viewportHost.Bounds.Width <= 1 || _viewportHost.Bounds.Height <= 1) return;

            int refW = _boundVm.ReferencePixelWidth;
            int refH = _boundVm.ReferencePixelHeight;
            if (refW <= 0 || refH <= 0)
            {
                var bmp = _boundVm.PreviewBitmap;
                if (bmp == null) return;
                refW = bmp.PixelSize.Width;
                refH = bmp.PixelSize.Height;
                if (refW <= 0 || refH <= 0) return;
            }

            double vpW = Math.Max(100.0, _viewportHost.Bounds.Width);
            double vpH = Math.Max(100.0, _viewportHost.Bounds.Height);
            double dpiScale = GetRenderScaling();
            _boundVm.SetDevicePixelScale(dpiScale);
            _boundVm.SetViewportPhysicalSize(
                Math.Max(100, (int)Math.Ceiling(vpW * dpiScale)),
                Math.Max(100, (int)Math.Ceiling(vpH * dpiScale)));
            double fitScale = ComputeFitScale(vpW, vpH, refW, refH, _boundVm.IsCropMode);
            _boundVm.SetMeasuredFitScale(fitScale);

            // Set fixed layout container size ONCE per reference sensor dimensions
            if (_lastRefWidth != refW || _lastRefHeight != refH)
            {
                if (_lastRefWidth > 0 && _lastRefWidth != refW && !_boundVm.IsFitZoom)
                {
                    double ratio = (double)_lastRefWidth / refW;
                    _appliedScale *= ratio;
                    _boundVm.ScaleZoomWithoutJump(ratio);
                }
                _lastRefWidth = refW;
                _lastRefHeight = refH;
                _imageStageCanvas.Width = refW;
                _imageStageCanvas.Height = refH;
                if (_imageClipHost != null)
                {
                    _imageClipHost.Width = refW;
                    _imageClipHost.Height = refH;
                }
                _previewImage.Width = refW;
                _previewImage.Height = refH;
            }

            if (_boundVm.IsFitZoom)
            {
                _appliedScale = fitScale;
                _panX = (vpW - refW * fitScale) * 0.5;
                _panY = (vpH - refH * fitScale) * 0.5;
                ApplyMatrix(fitScale, _panX, _panY);
                NotifyViewportRoi(vpW, vpH, refW, refH, fitScale);
                return;
            }

            // B1-003: ZoomLevel is user-facing (100% = one image pixel per device
            // pixel); the matrix transform works in DIPs.
            double targetScale = ComputeDipScale(_boundVm.ZoomLevel, dpiScale);
            if (anchorToCenterOnZoomChange && Math.Abs(targetScale - _appliedScale) > 1e-6 && _appliedScale > 0)
            {
                var anchored = ComputeAnchoredZoomPan(
                    vpW * 0.5, vpH * 0.5, _panX, _panY, _appliedScale, targetScale);
                _panX = anchored.PanX;
                _panY = anchored.PanY;
            }

            _appliedScale = targetScale;
            ClampPan(vpW, vpH, refW, refH, targetScale);
            ApplyMatrix(targetScale, _panX, _panY);
            NotifyViewportRoi(vpW, vpH, refW, refH, targetScale);
        }

        private void NotifyViewportRoi(double vpW, double vpH, int refW, int refH, double scale)
        {
            if (_boundVm == null || refW <= 0 || refH <= 0 || scale <= 0) return;
            long diagStart = ViewportDiagnostics.Enabled ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            var roi = ComputeViewportRoi(vpW, vpH, refW, refH, _panX, _panY, scale);
            if (ViewportDiagnostics.Enabled)
            {
                ViewportDiagnostics.UpdateStageView(
                    scale, _panX, _panY, _boundVm.ZoomLevel, _boundVm.IsFitZoom,
                    roi.X, roi.Y, roi.Width, roi.Height, _boundVm.RenderGenerationForDiag);
            }
            _boundVm.SetViewportRoi(roi.X, roi.Y, roi.Width, roi.Height);
            if (ViewportDiagnostics.Enabled)
            {
                ViewportDiagnostics.AddMoveSegment(PointerMoveSegment.SetViewportRoi, diagStart);
            }
        }

        internal static (int X, int Y, int Width, int Height) ComputeViewportRoi(
            double vpW, double vpH, int refW, int refH, double panX, double panY, double scale)
        {
            if (refW <= 0 || refH <= 0 || scale <= 0) return (0, 0, 0, 0);

            int x0 = Math.Clamp((int)Math.Floor((0.0 - panX) / scale), 0, Math.Max(0, refW - 1));
            int y0 = Math.Clamp((int)Math.Floor((0.0 - panY) / scale), 0, Math.Max(0, refH - 1));
            int x1 = Math.Clamp((int)Math.Ceiling((vpW - panX) / scale), x0 + 1, refW);
            int y1 = Math.Clamp((int)Math.Ceiling((vpH - panY) / scale), y0 + 1, refH);
            return (x0, y0, x1 - x0, y1 - y0);
        }

        private void ClampPan(double vpW, double vpH, int refW, int refH, double scale)
            => ClampPanOffset(vpW, vpH, refW, refH, scale, ref _panX, ref _panY);

        internal static void ClampPanOffset(
            double vpW, double vpH, int refW, int refH, double scale, ref double panX, ref double panY)
        {
            double scaledW = refW * scale;
            double scaledH = refH * scale;

            if (scaledW <= vpW)
            {
                panX = (vpW - scaledW) * 0.5;
            }
            else
            {
                panX = Math.Clamp(panX, vpW - scaledW, 0.0);
            }

            if (scaledH <= vpH)
            {
                panY = (vpH - scaledH) * 0.5;
            }
            else
            {
                panY = Math.Clamp(panY, vpH - scaledH, 0.0);
            }
        }

        private void ApplyMatrix(double scale, double panX, double panY, bool refreshImageOverlays = true)
        {
            if (_imageStageCanvas == null) return;
            long diagSegment = ViewportDiagnostics.Enabled ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            _imageStageCanvas.RenderTransformOrigin = RelativePoint.TopLeft;
            _imageStageCanvas.RenderTransform = new MatrixTransform(new Matrix(scale, 0.0, 0.0, scale, panX, panY));
            if (ViewportDiagnostics.Enabled)
            {
                ViewportDiagnostics.AddMoveSegment(PointerMoveSegment.ApplyMatrix, diagSegment);
                UpdateStageViewDiag(scale, panX, panY);
            }
            // The crop/mask/spot overlays live inside the transformed stage, and
            // their image-space geometry depends only on the scale. Pan-only
            // matrices therefore do not need to rebuild them.
            if (refreshImageOverlays)
            {
                long overlayStart = ViewportDiagnostics.Enabled ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                UpdateCropOverlay();
                UpdateMaskOverlay();
                if (ViewportDiagnostics.Enabled)
                {
                    ViewportDiagnostics.AddMoveSegment(PointerMoveSegment.OverlayUpdates, overlayStart);
                }
            }
            long splitStart = ViewportDiagnostics.Enabled ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            UpdateSplitWipeOverlay();
            if (ViewportDiagnostics.Enabled)
            {
                ViewportDiagnostics.AddMoveSegment(PointerMoveSegment.OverlayUpdates, splitStart);
            }
        }

        private void UpdateCropPreviewRotationTransform()
        {
            if (_previewImage == null) return;
            if (_boundVm == null || !_boundVm.IsCropMode || _boundVm.ReferencePixelWidth <= 0 || _boundVm.ReferencePixelHeight <= 0 ||
                MathF.Abs(_boundVm.StraightenAngleDeg) <= 0.05f)
            {
                _previewImage.RenderTransform = null;
                return;
            }

            double angle = _boundVm.StraightenAngleDeg;
            double zoom = ComputeStraightenZoomFactor(_boundVm.ReferencePixelWidth, _boundVm.ReferencePixelHeight, angle);
            _previewImage.RenderTransformOrigin = RelativePoint.Center;
            var tg = new TransformGroup();
            tg.Children.Add(new ScaleTransform(zoom, zoom));
            tg.Children.Add(new RotateTransform(angle));
            _previewImage.RenderTransform = tg;
        }

        private void UpdateCropOverlay()
        {
            var overlay = _cropOverlayCanvas;
            if (overlay == null) return;
            if (_boundVm == null || !_boundVm.IsCropMode || _boundVm.ReferencePixelWidth <= 0 || _boundVm.ReferencePixelHeight <= 0)
            {
                overlay.IsVisible = false;
                if (_imageClipHost != null) _imageClipHost.ClipToBounds = true;
                UpdateCropPreviewRotationTransform();
                return;
            }
            overlay.IsVisible = true;
            // Allow rotated image corners extending out of [0..refW, 0..refH] to stay visible & darkened like Lightroom
            if (_imageClipHost != null) _imageClipHost.ClipToBounds = false;
            UpdateCropPreviewRotationTransform();

            int refW = _boundVm.ReferencePixelWidth;
            int refH = _boundVm.ReferencePixelHeight;
            overlay.Width = refW;
            overlay.Height = refH;

            double x = Math.Clamp(_boundVm.CropLeft, 0f, 0.95f) * refW;
            double y = Math.Clamp(_boundVm.CropTop, 0f, 0.95f) * refH;
            double w = Math.Clamp(_boundVm.CropWidth, 0.05f, 1f - _boundVm.CropLeft) * refW;
            double h = Math.Clamp(_boundVm.CropHeight, 0.05f, 1f - _boundVm.CropTop) * refH;
            double r = x + w;
            double b = y + h;

            double pad = Math.Max(refW, refH) * 2.0;
            SetCanvasBox(_cropMaskTop, -pad, -pad, refW + pad * 2.0, y + pad);
            SetCanvasBox(_cropMaskBottom, -pad, b, refW + pad * 2.0, Math.Max(0, refH - b) + pad);
            SetCanvasBox(_cropMaskLeft, -pad, y, x + pad, h);
            SetCanvasBox(_cropMaskRight, r, y, Math.Max(0, refW - r) + pad, h);

            double scaleInv = 1.0 / Math.Max(0.05, _appliedScale);
            if (_cropFrameBorder != null)
            {
                _cropFrameBorder.BorderThickness = new Thickness(Math.Max(1.0, 1.5 * scaleInv));
                SetCanvasBox(_cropFrameBorder, x, y, w, h);
            }

            UpdateCropGridLines(x, y, w, h, r, b, scaleInv);

            double hs = Math.Clamp(10.0 * scaleInv, 4.0, Math.Min(w, h) * 0.35);
            double half = hs * 0.5;
            double bt = Math.Max(0.8, 1.0 * scaleInv);
            PlaceHandle(_cropHandleTL, x - half, y - half, hs, bt);
            PlaceHandle(_cropHandleTR, r - half, y - half, hs, bt);
            PlaceHandle(_cropHandleBL, x - half, b - half, hs, bt);
            PlaceHandle(_cropHandleBR, r - half, b - half, hs, bt);
            PlaceHandle(_cropHandleT, x + w * 0.5 - half, y - half, hs, bt);
            PlaceHandle(_cropHandleB, x + w * 0.5 - half, b - half, hs, bt);
            PlaceHandle(_cropHandleL, x - half, y + h * 0.5 - half, hs, bt);
            PlaceHandle(_cropHandleR, r - half, y + h * 0.5 - half, hs, bt);
        }

        private static void PlaceHandle(Border? ctrl, double left, double top, double size, double borderThickness)
        {
            if (ctrl == null) return;
            ctrl.BorderThickness = new Thickness(borderThickness);
            SetCanvasBox(ctrl, left, top, size, size);
        }

        private static void SetCanvasBox(Control? ctrl, double left, double top, double width, double height)
        {
            if (ctrl == null) return;
            Canvas.SetLeft(ctrl, left);
            Canvas.SetTop(ctrl, top);
            ctrl.Width = Math.Max(0, width);
            ctrl.Height = Math.Max(0, height);
        }

        private static void SetRuleLine(Avalonia.Controls.Shapes.Line? line, double x1, double y1, double x2, double y2, double scaleInv)
        {
            if (line == null) return;
            line.IsVisible = true;
            line.StartPoint = new Point(x1, y1);
            line.EndPoint = new Point(x2, y2);
            line.StrokeThickness = Math.Max(0.6, scaleInv);
        }

        private static void HideRuleLine(Avalonia.Controls.Shapes.Line? line)
        {
            if (line != null) line.IsVisible = false;
        }

        private void UpdateCropGridLines(double x, double y, double w, double h, double r, double b, double scaleInv)
        {
            var mode = _boundVm?.CropOverlay ?? CropOverlayType.Thirds;
            switch (mode)
            {
                case CropOverlayType.Grid:
                    SetRuleLine(_cropRuleV1, x + w * 0.25, y, x + w * 0.25, b, scaleInv);
                    SetRuleLine(_cropRuleV2, x + w * 0.75, y, x + w * 0.75, b, scaleInv);
                    SetRuleLine(_cropRuleH1, x, y + h * 0.25, r, y + h * 0.25, scaleInv);
                    SetRuleLine(_cropRuleH2, x, y + h * 0.75, r, y + h * 0.75, scaleInv);
                    SetRuleLine(_cropDiag1, x + w * 0.5, y, x + w * 0.5, b, scaleInv);
                    SetRuleLine(_cropDiag2, x, y + h * 0.5, r, y + h * 0.5, scaleInv);
                    break;
                case CropOverlayType.GoldenRatio:
                {
                    const double phi1 = 0.381966;
                    const double phi2 = 0.618034;
                    SetRuleLine(_cropRuleV1, x + w * phi1, y, x + w * phi1, b, scaleInv);
                    SetRuleLine(_cropRuleV2, x + w * phi2, y, x + w * phi2, b, scaleInv);
                    SetRuleLine(_cropRuleH1, x, y + h * phi1, r, y + h * phi1, scaleInv);
                    SetRuleLine(_cropRuleH2, x, y + h * phi2, r, y + h * phi2, scaleInv);
                    HideRuleLine(_cropDiag1);
                    HideRuleLine(_cropDiag2);
                    break;
                }
                case CropOverlayType.Diagonal:
                    HideRuleLine(_cropRuleV1);
                    HideRuleLine(_cropRuleV2);
                    HideRuleLine(_cropRuleH1);
                    HideRuleLine(_cropRuleH2);
                    SetRuleLine(_cropDiag1, x, y, r, b, scaleInv);
                    SetRuleLine(_cropDiag2, r, y, x, b, scaleInv);
                    break;
                case CropOverlayType.GoldenSpiral:
                {
                    double x1 = x + w * 0.618034;
                    double y1 = y + h * 0.618034;
                    double x2 = x1 + (r - x1) * 0.381966;
                    double y2 = y1 + (b - y1) * 0.618034;
                    SetRuleLine(_cropRuleV1, x1, y, x1, b, scaleInv);
                    SetRuleLine(_cropRuleH1, x1, y1, r, y1, scaleInv);
                    SetRuleLine(_cropRuleV2, x2, y1, x2, b, scaleInv);
                    SetRuleLine(_cropRuleH2, x1, y2, x2, y2, scaleInv);
                    SetRuleLine(_cropDiag1, x, b, x1, y, scaleInv);
                    SetRuleLine(_cropDiag2, x1, y, r, y1, scaleInv);
                    break;
                }
                default:
                    SetRuleLine(_cropRuleV1, x + w / 3.0, y, x + w / 3.0, b, scaleInv);
                    SetRuleLine(_cropRuleV2, x + 2.0 * w / 3.0, y, x + 2.0 * w / 3.0, b, scaleInv);
                    SetRuleLine(_cropRuleH1, x, y + h / 3.0, r, y + h / 3.0, scaleInv);
                    SetRuleLine(_cropRuleH2, x, y + 2.0 * h / 3.0, r, y + 2.0 * h / 3.0, scaleInv);
                    HideRuleLine(_cropDiag1);
                    HideRuleLine(_cropDiag2);
                    break;
            }
        }

        private void UpdateSplitWipeOverlay()
        {
            if (_boundVm == null || _viewportHost == null || _splitBeforeClip == null || _splitDividerLine == null) return;
            if (!_boundVm.IsBeforeAfterSplitWipe) return;

            double vpW = Math.Max(1.0, _viewportHost.Bounds.Width);
            double vpH = Math.Max(1.0, _viewportHost.Bounds.Height);
            double splitX = Math.Clamp(_boundVm.SplitWipePosition, 0.02, 0.98) * vpW;
            _splitBeforeClip.Width = splitX;
            _splitBeforeClip.Height = vpH;
            _splitDividerLine.Margin = new Thickness(splitX - 1.0, 0, 0, 0);

            if (_splitBeforeImage != null && _boundVm.ReferencePixelWidth > 0 && _boundVm.ReferencePixelHeight > 0)
            {
                _splitBeforeImage.Width = _boundVm.ReferencePixelWidth;
                _splitBeforeImage.Height = _boundVm.ReferencePixelHeight;
                _splitBeforeImage.RenderTransformOrigin = RelativePoint.TopLeft;
                _splitBeforeImage.RenderTransform = _imageStageCanvas?.RenderTransform;
            }
        }

        private CropDragHandle HitTestCropHandle(Point imgPt, int refW, int refH)
        {
            if (_boundVm == null || refW <= 0 || refH <= 0) return CropDragHandle.None;
            double x = _boundVm.CropLeft * refW;
            double y = _boundVm.CropTop * refH;
            double r = (_boundVm.CropLeft + _boundVm.CropWidth) * refW;
            double b = (_boundVm.CropTop + _boundVm.CropHeight) * refH;
            double mx = (x + r) * 0.5;
            double my = (y + b) * 0.5;
            double scale = Math.Max(0.05, _appliedScale);
            double tol = 11.0 / scale;

            if (Math.Abs(imgPt.X - x) <= tol && Math.Abs(imgPt.Y - y) <= tol) return CropDragHandle.TopLeft;
            if (Math.Abs(imgPt.X - r) <= tol && Math.Abs(imgPt.Y - y) <= tol) return CropDragHandle.TopRight;
            if (Math.Abs(imgPt.X - x) <= tol && Math.Abs(imgPt.Y - b) <= tol) return CropDragHandle.BottomLeft;
            if (Math.Abs(imgPt.X - r) <= tol && Math.Abs(imgPt.Y - b) <= tol) return CropDragHandle.BottomRight;
            if (Math.Abs(imgPt.X - mx) <= tol && Math.Abs(imgPt.Y - y) <= tol) return CropDragHandle.Top;
            if (Math.Abs(imgPt.X - mx) <= tol && Math.Abs(imgPt.Y - b) <= tol) return CropDragHandle.Bottom;
            if (Math.Abs(imgPt.X - x) <= tol && Math.Abs(imgPt.Y - my) <= tol) return CropDragHandle.Left;
            if (Math.Abs(imgPt.X - r) <= tol && Math.Abs(imgPt.Y - my) <= tol) return CropDragHandle.Right;

            if (imgPt.X >= x && imgPt.X <= r && imgPt.Y >= y && imgPt.Y <= b) return CropDragHandle.Move;
            if (IsExteriorCornerRotateHit(imgPt, x, y, r, b, scale)) return CropDragHandle.Rotate;
            return CropDragHandle.None;
        }

        private static double Hypot(double dx, double dy) => Math.Sqrt(dx * dx + dy * dy);

        internal static bool IsExteriorCornerRotateHit(Point imgPt, double x, double y, double r, double b, double scale)
        {
            if (imgPt.X >= x && imgPt.X <= r && imgPt.Y >= y && imgPt.Y <= b) return false;
            double tol = 11.0 / Math.Max(0.05, scale);
            double rotTol = 54.0 / Math.Max(0.05, scale);
            // Outside any corner box, within radial corner rotation zone
            if ((Math.Abs(imgPt.X - x) <= tol && Math.Abs(imgPt.Y - y) <= tol) ||
                (Math.Abs(imgPt.X - r) <= tol && Math.Abs(imgPt.Y - y) <= tol) ||
                (Math.Abs(imgPt.X - x) <= tol && Math.Abs(imgPt.Y - b) <= tol) ||
                (Math.Abs(imgPt.X - r) <= tol && Math.Abs(imgPt.Y - b) <= tol))
            {
                return false;
            }

            return Hypot(imgPt.X - x, imgPt.Y - y) <= rotTol
                || Hypot(imgPt.X - r, imgPt.Y - y) <= rotTol
                || Hypot(imgPt.X - x, imgPt.Y - b) <= rotTol
                || Hypot(imgPt.X - r, imgPt.Y - b) <= rotTol;
        }

        internal static double NormalizeAngleDeltaRad(double deltaRad)
        {
            while (deltaRad > Math.PI) deltaRad -= 2.0 * Math.PI;
            while (deltaRad < -Math.PI) deltaRad += 2.0 * Math.PI;
            return deltaRad;
        }

        internal static double ComputeStraightenZoomFactor(int refW, int refH, double angleDeg)
        {
            double rad = Math.Clamp(angleDeg, -45.0, 45.0) * Math.PI / 180.0;
            double absCos = Math.Abs(Math.Cos(rad));
            double absSin = Math.Abs(Math.Sin(rad));
            double aspect = refW > 0 && refH > 0 ? Math.Max((double)refH / refW, (double)refW / refH) : 1.0;
            return absCos + aspect * absSin;
        }

        private static readonly Dictionary<StandardCursorType, Cursor> _standardCursorCache = new();

        private static Cursor GetStandardCursor(StandardCursorType type)
        {
            if (!_standardCursorCache.TryGetValue(type, out var cursor))
            {
                cursor = new Cursor(type);
                _standardCursorCache[type] = cursor;
            }
            return cursor;
        }

        private void SetViewportCursor(Cursor cursor)
        {
            if (_viewportHost == null) return;
            if (ReferenceEquals(_viewportHost.Cursor, cursor)) return;
            _viewportHost.Cursor = cursor;
        }

        private static Cursor GetCursorForCropHandle(CropDragHandle handle) => handle switch
        {
            CropDragHandle.TopLeft => GetStandardCursor(StandardCursorType.TopLeftCorner),
            CropDragHandle.TopRight => GetStandardCursor(StandardCursorType.TopRightCorner),
            CropDragHandle.BottomLeft => GetStandardCursor(StandardCursorType.BottomLeftCorner),
            CropDragHandle.BottomRight => GetStandardCursor(StandardCursorType.BottomRightCorner),
            CropDragHandle.Top or CropDragHandle.Bottom => GetStandardCursor(StandardCursorType.SizeNorthSouth),
            CropDragHandle.Left or CropDragHandle.Right => GetStandardCursor(StandardCursorType.SizeWestEast),
            CropDragHandle.Move => GetStandardCursor(StandardCursorType.SizeAll),
            CropDragHandle.Rotate => GetRotateCursor(),
            _ => Cursor.Default
        };

        private static Cursor GetRotateCursor()
        {
            if (_cachedRotateCursor != null) return _cachedRotateCursor;
            try
            {
                const int size = 24;
                var bmp = new Avalonia.Media.Imaging.WriteableBitmap(
                    new PixelSize(size, size),
                    new Vector(96, 96),
                    Avalonia.Platform.PixelFormat.Bgra8888,
                    Avalonia.Platform.AlphaFormat.Premul);

                using (var fb = bmp.Lock())
                {
                    byte[] pixels = new byte[size * size * 4];
                    static void BlendPixel(byte[] buf, int w, int px, int py, byte r, byte g, byte b, byte a)
                    {
                        if (px < 0 || py < 0 || px >= w || py >= w) return;
                        int idx = (py * w + px) * 4;
                        double srcA = a / 255.0;
                        double invA = 1.0 - srcA;
                        buf[idx] = (byte)Math.Clamp(b * srcA + buf[idx] * invA, 0, 255);
                        buf[idx + 1] = (byte)Math.Clamp(g * srcA + buf[idx + 1] * invA, 0, 255);
                        buf[idx + 2] = (byte)Math.Clamp(r * srcA + buf[idx + 2] * invA, 0, 255);
                        buf[idx + 3] = (byte)Math.Clamp(a + buf[idx + 3] * invA, 0, 255);
                    }

                    const double cx = 11.5;
                    const double cy = 11.5;
                    const double radius = 6.5;

                    static double DistToSegment(double px, double py, double x1, double y1, double x2, double y2)
                    {
                        double dx = x2 - x1;
                        double dy = y2 - y1;
                        double lenSq = dx * dx + dy * dy;
                        double t = lenSq > 1e-6 ? Math.Clamp(((px - x1) * dx + (py - y1) * dy) / lenSq, 0.0, 1.0) : 0.0;
                        return Hypot(px - (x1 + t * dx), py - (y1 + t * dy));
                    }

                    // Double-headed curved rotation arc (~220 deg) with dark outline + crisp white core
                    double a0 = -2.35;
                    double a1 = 1.15;
                    double p1x = cx + radius * Math.Cos(a0);
                    double p1y = cy + radius * Math.Sin(a0);
                    double p2x = cx + radius * Math.Cos(a1);
                    double p2y = cy + radius * Math.Sin(a1);

                    for (int py = 0; py < size; py++)
                    {
                        for (int px = 0; px < size; px++)
                        {
                            double dx = px - cx;
                            double dy = py - cy;
                            double ang = Math.Atan2(dy, dx);
                            double dArc = ang >= a0 && ang <= a1
                                ? Math.Abs(Hypot(dx, dy) - radius)
                                : Math.Min(Hypot(px - p1x, py - p1y), Hypot(px - p2x, py - p2y));

                            // Arrowhead at p1 (counter-clockwise end) & p2 (clockwise end)
                            double dH1 = Math.Min(
                                DistToSegment(px, py, p1x, p1y, p1x + 3.6, p1y + 0.6),
                                DistToSegment(px, py, p1x, p1y, p1x + 0.4, p1y + 3.7));
                            double dH2 = Math.Min(
                                DistToSegment(px, py, p2x, p2y, p2x - 3.6, p2y - 0.5),
                                DistToSegment(px, py, p2x, p2y, p2x + 0.8, p2y - 3.6));

                            double d = Math.Min(dArc, Math.Min(dH1, dH2));
                            if (d <= 2.1)
                            {
                                byte outlineA = (byte)Math.Clamp((2.1 - d) / 0.8 * 230.0, 0, 230);
                                BlendPixel(pixels, size, px, py, 16, 18, 26, outlineA);
                            }
                            if (d <= 1.15)
                            {
                                byte fillA = (byte)Math.Clamp((1.15 - d) / 0.6 * 255.0, 0, 255);
                                BlendPixel(pixels, size, px, py, 255, 255, 255, fillA);
                            }
                        }
                    }

                    System.Runtime.InteropServices.Marshal.Copy(pixels, 0, fb.Address, pixels.Length);
                }

                _cachedRotateCursor = new Cursor(bmp, new PixelPoint(12, 12));
                return _cachedRotateCursor;
            }
            catch
            {
                return GetStandardCursor(StandardCursorType.Hand);
            }
        }

        private void ZoomAtPoint(double zoomLevel, Point focalPoint)
        {
            if (_boundVm == null || _viewportHost == null || _imageStageCanvas == null) return;
            int refW = _boundVm.ReferencePixelWidth;
            int refH = _boundVm.ReferencePixelHeight;
            if (refW <= 0 || refH <= 0) return;

            double dpiScale = GetRenderScaling();
            double vpW = Math.Max(100.0, _viewportHost.Bounds.Width);
            double vpH = Math.Max(100.0, _viewportHost.Bounds.Height);
            double oldScale = _appliedScale > 0
                ? _appliedScale
                : ComputeDipScale(_boundVm.EffectiveZoomScale, dpiScale);
            // Clamp in the user-facing space, then derive the DIP scale the matrix
            // applies, so ZoomLevel and the transform never disagree.
            double clampedZoom = Math.Clamp(zoomLevel, 0.05, 6.0);
            double clampedScale = ComputeDipScale(clampedZoom, dpiScale);

            var anchored = ComputeAnchoredZoomPan(
                focalPoint.X, focalPoint.Y, _panX, _panY, oldScale, clampedScale);
            _panX = anchored.PanX;
            _panY = anchored.PanY;
            _appliedScale = clampedScale;
            ClampPan(vpW, vpH, refW, refH, clampedScale);

            // Apply MatrixTransform immediately in the exact same UI pass, then sync VM zoom state before ROI check
            ApplyMatrix(clampedScale, _panX, _panY);
            _boundVm.SetCustomZoom(clampedZoom);
            NotifyViewportRoi(vpW, vpH, refW, refH, clampedScale);
        }

        /// <summary>
        /// Stage 2: focal pinch. The recognizer's scale is cumulative and its
        /// capture is never released here. The first event latches the applied
        /// transform (never the fit flag) and leaves fit mode once; every event
        /// after that only updates the pump target, so one pinch costs one
        /// matrix apply and one ROI notify per display tick.
        /// </summary>
        private void Viewport_Pinch(object? sender, PinchEventArgs e)
        {
            if (_boundVm == null || _viewportHost == null) return;
            // Never merge a touch pinch into a trackpad magnify gesture: end
            // the magnify first (it flushes its own final target) so the
            // touch gesture starts from the current view.
            if (_touchPadPinch.IsActive) EndTouchPadPinch();
            if (IsToolGestureActive)
            {
                // A modal tool owns the contacts; the view must not move.
                e.Handled = true;
                return;
            }
            // A platform pinch (touchpad) has no PointerPressed to clear the
            // finished session, so a new Pinch starts a fresh gesture itself.
            ViewportPinchSession? session = _pinchSession;
            if (session is { HasEnded: true }) session = null;
            session ??= TryBeginPinch();
            _pinchSession = session;
            if (session == null)
            {
                e.Handled = true;
                return;
            }

            if (session.TryApply(e.Scale, e.ScaleOrigin.X, e.ScaleOrigin.Y, out ViewportPinchTarget target))
            {
                ApplyPinchTarget(target);
            }
            e.Handled = true;
        }

        /// <summary>Arms a focal pinch from the applied transform. Returns the
        /// armed session, or null when the viewport is not ready.</summary>
        private ViewportPinchSession? TryBeginPinch()
        {
            if (_boundVm == null || _viewportHost == null || _appliedScale <= 0) return null;
            int refW = _boundVm.ReferencePixelWidth;
            int refH = _boundVm.ReferencePixelHeight;
            if (refW <= 0 || refH <= 0) return null;

            // Two contacts end the single-finger pan. Its capture already
            // belongs to the recognizer, so the pending pan is flushed without
            // touching that capture.
            if (_panGesture.IsPointerDown || _viewportStageDirty)
            {
                FlushViewportStageTarget();
            }
            _panGesture.Reset();
            if (_gestureOwner.Kind == ViewportGestureKind.Pan) _gestureOwner.Reset();

            double vpW = Math.Max(100.0, _viewportHost.Bounds.Width);
            double vpH = Math.Max(100.0, _viewportHost.Bounds.Height);
            double dpiScale = GetRenderScaling();
            // Latch from the APPLIED transform: ZoomLevel/IsFitZoom may still
            // describe fit mode and would make the first pinch event jump.
            double startZoom = ComputeZoomLevel(_appliedScale, dpiScale);
            var session = new ViewportPinchSession();
            if (!session.TryBegin(startZoom, _panX, _panY, dpiScale, vpW, vpH, refW, refH))
            {
                return null;
            }
            _pinchSession = session;

            // Leave fit mode exactly once and keep the resulting property
            // change from re-applying the matrix through SyncViewportTransform.
            _suppressZoomSync = true;
            try
            {
                _boundVm.SetCustomZoom(startZoom);
            }
            finally
            {
                _suppressZoomSync = false;
            }
            return session;
        }

        /// <summary>
        /// Stage 2: PinchEnded fires once per lifted contact (and again during
        /// capture transfer), so the session makes it idempotent. The first
        /// end forces one final apply + ROI notify and asks the view model for
        /// one exact frame through the existing ROI lane.
        /// </summary>
        private void Viewport_PinchEnded(object? sender, PinchEndedEventArgs e)
        {
            e.Handled = true;
            if (_releasingPinchCaptures) return;
            if (_pinchSession == null)
            {
                // Two-finger tap or capture transfer with no armed session:
                // hand the contacts back without moving the view.
                _remainingContactsAfterPinch = Math.Max(0, _pinchContacts.Count - 1);
                ReleasePinchContactCaptures();
                _pinchContacts.Clear();
                return;
            }
            if (!_pinchSession.TryEnd(out bool needsFinalFlush)) return;

            if (needsFinalFlush)
            {
                FlushViewportStageTarget(force: true, pinchFlush: true);
                _boundVm?.RequestViewportExactFrame();
            }

            // Hand the remaining contact back to the normal input route so it
            // can pan again from where it is (no jump).
            _remainingContactsAfterPinch = Math.Max(0, _pinchContacts.Count - 1);
            ReleasePinchContactCaptures();
            _pinchContacts.Clear();
        }

        /// <summary>
        /// macOS trackpad pinch: Avalonia reports AppKit's NSEvent.magnification
        /// as PointerTouchPadGestureMagnify* events on a mouse pointer, with an
        /// incremental delta instead of PinchEventArgs.Scale. The adapter folds
        /// the deltas into a cumulative scale; this handler feeds the same focal
        /// session as <see cref="Viewport_Pinch"/> and never touches the
        /// touch/pen contact bookkeeping (a mouse gesture has no contacts).
        /// </summary>
        private void Viewport_TouchPadMagnifyStarted(object? sender, PointerTouchPadGestureStartedEventArgs e)
        {
            if (_viewportHost == null) return;
            if (!TryBeginTouchPadPinch(e)) return;
            _touchPadPinchOrigin = e.GetPosition(_viewportHost);
            _touchPadMagnifyInFlight = true;
            e.Handled = true;
        }

        private void Viewport_TouchPadMagnify(object? sender, PointerDeltaEventArgs e)
        {
            if (_viewportHost == null || _boundVm == null) return;
            // Begin only on PointerTouchPadGestureMagnifyStarted: Avalonia's
            // gesture tracker raises MagnifyEnded only for a gesture it saw
            // start, so a lazily begun phase-None delta stream could never be
            // ended (stuck session, permanently swallowed wheel). None-phase
            // deltas are ignored and left unhandled.
            if (!_touchPadPinch.IsActive) return;

            if (_touchPadPinch.ShouldAbort(IsToolGestureActive, IsPointerOverViewport(e)))
            {
                // A modal tool took the gesture, or the pointer left the
                // viewport: stop owning it and swallow the rest of it.
                EndTouchPadPinch();
                e.Handled = true;
                return;
            }
            if (_pinchSession is { IsActive: true } && !_touchPadPinchOwnsSession)
            {
                // A touch/pen pinch owns the shared session: do not merge the
                // two gestures into one cumulative scale.
                EndTouchPadPinch();
                e.Handled = true;
                return;
            }

            // macOS sets X and Y to the same magnification; prefer the axis
            // that actually carries the value on any backend.
            double magnification = Math.Abs(e.Delta.Y) >= Math.Abs(e.Delta.X) ? e.Delta.Y : e.Delta.X;
            if (!_touchPadPinch.Accumulate(magnification, out double cumulativeScale))
            {
                // Jitter (or an unusable delta) is swallowed, never applied.
                e.Handled = true;
                return;
            }

            ViewportPinchSession? session = _pinchSession;
            if (session is { HasEnded: true }) session = null;
            if (session == null)
            {
                session = TryBeginPinch();
                if (session == null)
                {
                    EndTouchPadPinch();
                    e.Handled = true;
                    return;
                }
                _touchPadPinchOwnsSession = true;
            }
            _pinchSession = session;
            Point origin = _touchPadPinchOrigin ?? e.GetPosition(_viewportHost);
            if (session.TryApply(cumulativeScale, origin.X, origin.Y, out ViewportPinchTarget target))
            {
                ApplyPinchTarget(target);
            }
            e.Handled = true;
        }

        private void Viewport_TouchPadMagnifyEnded(object? sender, PointerTouchPadGestureEndedEventArgs e)
        {
            bool wasInFlight = _touchPadMagnifyInFlight;
            _touchPadMagnifyInFlight = false;
            if (!_touchPadPinch.IsActive)
            {
                if (wasInFlight) e.Handled = true;
                return;
            }
            e.Handled = true;
            EndTouchPadPinch();
        }

        /// <summary>Begin decision for the magnify Started event. The adapter
        /// owns the policy; the view supplies the current facts.</summary>
        private bool TryBeginTouchPadPinch(PointerEventArgs e)
        {
            if (_boundVm == null || _viewportHost == null) return false;
            var input = new TouchPadPinchBeginInput(
                IsMousePointer: e.Pointer.Type == PointerType.Mouse,
                TouchPinchActive: _pinchSession is { IsActive: true },
                ToolGestureActive: IsToolGestureActive,
                PointerOverViewport: IsPointerOverViewport(e),
                ViewportReady: _boundVm.HasSelectedPhoto &&
                    _appliedScale > 0 &&
                    _boundVm.ReferencePixelWidth > 0 &&
                    _boundVm.ReferencePixelHeight > 0);
            return _touchPadPinch.Begin(input);
        }

        private bool IsPointerOverViewport(PointerEventArgs e)
        {
            if (_viewportHost == null || !_viewportHost.IsEffectivelyVisible) return false;
            Rect bounds = _viewportHost.Bounds;
            if (bounds.Width <= 1 || bounds.Height <= 1) return false;
            Point position = e.GetPosition(_viewportHost);
            return position.X >= 0 && position.Y >= 0 &&
                position.X <= bounds.Width && position.Y <= bounds.Height;
        }

        /// <summary>Ends the trackpad gesture once. Only a session this
        /// gesture started is ended, so a touch/pen pinch sharing the field
        /// cannot be torn down by a stray magnify end.</summary>
        private void EndTouchPadPinch()
        {
            bool ownsSession = _touchPadPinchOwnsSession;
            _touchPadPinchOwnsSession = false;
            _touchPadPinchOrigin = null;
            if (!_touchPadPinch.End()) return;
            if (!ownsSession || _pinchSession == null) return;
            if (!_pinchSession.TryEnd(out bool needsFinalFlush)) return;
            if (needsFinalFlush)
            {
                FlushViewportStageTarget(force: true, pinchFlush: true);
                _boundVm?.RequestViewportExactFrame();
            }
        }

        private void ResetTouchPadPinch()
        {
            _touchPadPinch.Reset();
            _touchPadPinchOrigin = null;
            _touchPadPinchOwnsSession = false;
            _touchPadMagnifyInFlight = false;
        }

        /// <summary>Drops a pending pinch and the trackpad gesture without
        /// flushing: the photo (or the whole view model) they belonged to is
        /// gone, so their latched start zoom and reference dims are stale.</summary>
        private void DiscardPinchState()
        {
            if (_pinchSession is { IsActive: true }) _pinchSession.TryEnd(out _);
            _pinchSession = null;
            ResetTouchPadPinch();
        }

        /// <summary>Applies a pinch target as the pending view: the pump
        /// applies the matrix and notifies the ROI once per tick.</summary>
        private void ApplyPinchTarget(ViewportPinchTarget target)
        {
            _appliedScale = target.DipScale;
            _panX = target.PanX;
            _panY = target.PanY;
            _viewportStageDirty = true;
            RequestViewportRefresh();
        }

        /// <summary>Releases the pinch recognizer's hold on the tracked
        /// contacts. A pointer captured by an element belongs to a pan or tool,
        /// not to the recognizer, and is left alone. Only ever called after
        /// the session ended, and guarded so the PinchEnded it raises
        /// re-entrantly is ignored.</summary>
        private void ReleasePinchContactCaptures()
        {
            if (_releasingPinchCaptures) return;
            _releasingPinchCaptures = true;
            try
            {
                foreach (IPointer contact in _pinchContacts.Values)
                {
                    if (contact.Captured != null) continue;
                    contact.Capture(null);
                }
            }
            finally
            {
                _releasingPinchCaptures = false;
            }
        }

        /// <summary>True while a modal tool owns the pointer: its drag must
        /// survive a second touch untouched.</summary>
        private bool IsToolGestureActive =>
            _activeMaskDrag != MaskDragMode.None ||
            _activeCropHandle != CropDragHandle.None ||
            _isDraggingSplitWipe ||
            _isDrawingStraightenLine ||
            _brushResize != null;

        /// <summary>Tunnel press: a second contact must not reach the pinch
        /// recognizer while a modal tool is dragging.</summary>
        private void Viewport_PointerPressedTunnel(object? sender, PointerPressedEventArgs e)
        {
            if (e.Pointer.Type is not (PointerType.Touch or PointerType.Pen)) return;
            if (IsToolGestureActive)
            {
                e.PreventGestureRecognition();
            }
        }

        private static ViewportContactKind ContactKindOf(IPointer pointer)
        {
            if (pointer.Type == PointerType.Touch) return ViewportContactKind.Touch;
            if (pointer.Type == PointerType.Pen) return ViewportContactKind.Pen;
            if (pointer.Type == PointerType.Mouse) return ViewportContactKind.Mouse;
            return ViewportContactKind.None;
        }

        private void TrackContactPressed(IPointer pointer)
        {
            if (!ViewportPanHandoff.IsPinchContact(ContactKindOf(pointer))) return;
            _pinchContacts[pointer.Id] = pointer;
        }

        private void TrackContactReleased(IPointer pointer)
        {
            _pinchContacts.Remove(pointer.Id);
        }

        private void OnViewSizeChanged(object? sender, SizeChangedEventArgs e)
        {
            ApplyResponsiveLayout(e.NewSize.Width);
        }

        private bool? _lastLayoutCompact;

        private void ApplyResponsiveLayout(double width)
        {
            var root = this.FindControl<Grid>("RootLayoutGrid");
            var canvas = this.FindControl<Border>("CanvasPanel");
            var rightHost = this.FindControl<Grid>("RightSidebarHost");
            var inspector = this.FindControl<Border>("InspectorColumn");
            var filmstrip = this.FindControl<Border>("FilmstripBorder");
            if (root == null || canvas == null || rightHost == null || inspector == null) return;
            if (!IsEffectivelyVisible || width <= 1) return;

            bool compact = width < 780;
            if (_boundVm != null)
            {
                _boundVm.IsMobileLayout = compact;
            }

            if (compact)
            {
                if (_lastLayoutCompact != true)
                {
                    root.ColumnDefinitions = new ColumnDefinitions("*");
                    root.RowDefinitions = new RowDefinitions("*,Auto,Auto");
                    _lastLayoutCompact = true;
                }
                root.Margin = new Thickness(0);
                Grid.SetRow(canvas, 0);
                Grid.SetColumn(canvas, 0);
                canvas.Margin = new Thickness(0);
                canvas.CornerRadius = new CornerRadius(0);
                canvas.BorderThickness = new Thickness(0);
                canvas.Background = Avalonia.Media.Brushes.Transparent;

                // Float Filmstrip cleanly OVER the bottom of the preview canvas with glass blur (zero preview shrink)
                if (filmstrip != null)
                {
                    Grid.SetRow(filmstrip, 1);
                    filmstrip.ZIndex = 220;
                    filmstrip.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Bottom;
                    filmstrip.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
                    filmstrip.Margin = new Thickness(10, 0, 10, 42);
                    filmstrip.CornerRadius = new CornerRadius(20);
                    filmstrip.BorderThickness = new Thickness(1);
                    filmstrip.Background = Avalonia.Media.Brushes.Transparent;
                }

                // Float Submenu Drawer OVER the bottom of the preview canvas (Row 0) with blur backdrop (zero preview shrink)
                Grid.SetRow(rightHost, 0);
                Grid.SetColumn(rightHost, 0);
                rightHost.ZIndex = 260;
                rightHost.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Bottom;
                rightHost.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
                inspector.Width = double.NaN;
                inspector.MinWidth = 0;
                inspector.MaxWidth = double.PositiveInfinity;
                inspector.MaxHeight = 250;
                inspector.Margin = new Thickness(0);
                inspector.CornerRadius = new CornerRadius(24, 24, 0, 0);
                inspector.BorderThickness = new Thickness(1, 1, 1, 0);
                inspector.Background = Avalonia.Media.Brushes.Transparent;
                inspector.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
            }
            else
            {
                double maxAllowed = Math.Clamp(width - 360.0, PhotoEditorViewModel.MinInspectorWidth, PhotoEditorViewModel.MaxInspectorWidth);
                double desiredWidth = Math.Clamp(_boundVm?.InspectorWidth ?? PhotoEditorViewModel.DefaultInspectorWidth, PhotoEditorViewModel.MinInspectorWidth, maxAllowed);

                if (_lastLayoutCompact != false || root.ColumnDefinitions.Count != 3)
                {
                    var colViewport = new ColumnDefinition(1, GridUnitType.Star) { MinWidth = 300 };
                    var colSplitter = new ColumnDefinition(12, GridUnitType.Pixel);
                    var colInspector = new ColumnDefinition(desiredWidth, GridUnitType.Pixel)
                    {
                        MinWidth = PhotoEditorViewModel.MinInspectorWidth,
                        MaxWidth = maxAllowed
                    };
                    root.ColumnDefinitions = new ColumnDefinitions { colViewport, colSplitter, colInspector };
                    root.RowDefinitions = new RowDefinitions("*,Auto,Auto");
                    _lastLayoutCompact = false;
                }
                else
                {
                    var colInspector = root.ColumnDefinitions[2];
                    colInspector.MinWidth = PhotoEditorViewModel.MinInspectorWidth;
                    colInspector.MaxWidth = maxAllowed;
                    if (colInspector.Width.IsAbsolute && colInspector.Width.Value > maxAllowed)
                    {
                        colInspector.Width = new GridLength(maxAllowed, GridUnitType.Pixel);
                    }
                }

                root.Margin = new Thickness(12, 18, 24, 24);
                Grid.SetRow(canvas, 0);
                Grid.SetColumn(canvas, 0);
                canvas.Margin = new Thickness(0);
                canvas.ClearValue(Border.CornerRadiusProperty);
                canvas.ClearValue(Border.BorderThicknessProperty);
                canvas.ClearValue(Border.BackgroundProperty);

                if (filmstrip != null)
                {
                    Grid.SetRow(filmstrip, 2);
                    filmstrip.ZIndex = 0;
                    filmstrip.ClearValue(VerticalAlignmentProperty);
                    filmstrip.ClearValue(MarginProperty);
                    filmstrip.CornerRadius = new CornerRadius(0, 0, 22, 22);
                    filmstrip.BorderThickness = new Thickness(0, 1, 0, 0);
                    filmstrip.ClearValue(Border.BackgroundProperty);
                }

                Grid.SetRow(rightHost, 0);
                Grid.SetColumn(rightHost, 2);
                rightHost.ZIndex = 0;
                rightHost.ClearValue(VerticalAlignmentProperty);
                rightHost.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
                inspector.ClearValue(WidthProperty);
                inspector.ClearValue(MinWidthProperty);
                inspector.ClearValue(MaxWidthProperty);
                inspector.ClearValue(MaxHeightProperty);
                inspector.ClearValue(MarginProperty);
                inspector.ClearValue(Border.CornerRadiusProperty);
                inspector.ClearValue(Border.BorderThicknessProperty);
                inspector.ClearValue(Border.BackgroundProperty);
                inspector.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
            }
        }

        public void ApplyMobileSafeArea(double leftInset, double rightInset, double floatingNavClearance, double topInset = 0)
        {
            var topBarContent = this.FindControl<Grid>("EditorTopBarContent");
            if (topBarContent != null)
            {
                topBarContent.Margin = new Thickness(10 + leftInset, 4 + topInset, 10 + rightInset, 7);
            }
            var toolBar = this.FindControl<Border>("MobileBottomToolBar");
            if (toolBar != null)
            {
                toolBar.Padding = new Thickness(10 + leftInset, 8, 10 + rightInset, floatingNavClearance);
            }
        }

        private void MobileOverflowBackdrop_PointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (_boundVm != null && _boundVm.IsMobileOverflowOpen)
            {
                _boundVm.IsMobileOverflowOpen = false;
                e.Handled = true;
            }
        }

        private void MobileOverflowCard_PointerPressed(object? sender, PointerPressedEventArgs e)
        {
            // Keep clicks inside the frosted overflow popover from closing it via the backdrop.
            e.Handled = true;
        }

        private void InspectorSplitter_DragCompleted(object? sender, VectorEventArgs e)
        {
            var root = this.FindControl<Grid>("RootLayoutGrid");
            if (root == null || root.ColumnDefinitions.Count != 3 || _boundVm == null) return;
            double actual = root.ColumnDefinitions[2].ActualWidth;
            if (actual <= 1 && root.ColumnDefinitions[2].Width.IsAbsolute)
            {
                actual = root.ColumnDefinitions[2].Width.Value;
            }
            if (actual > 1)
            {
                _boundVm.InspectorWidth = actual;
            }
            SyncViewportTransform(anchorToCenterOnZoomChange: false);
        }

        private void Viewport_PointerWheelChanged(object? sender, PointerWheelEventArgs e)
        {
            if (_touchPadPinch.ShouldSuppressWheel || _touchPadMagnifyInFlight)
            {
                // A trackpad magnify is in flight (even if the adapter already
                // aborted): an interleaved scroll must not zoom or pan a
                // second time.
                e.Handled = true;
                return;
            }
            if (_boundVm == null || !_boundVm.HasSelectedPhoto || _viewportHost == null) return;

            int refW = _boundVm.ReferencePixelWidth;
            int refH = _boundVm.ReferencePixelHeight;
            if (refW <= 0 || refH <= 0) return;

            double vpW = Math.Max(100.0, _viewportHost.Bounds.Width);
            double vpH = Math.Max(100.0, _viewportHost.Bounds.Height);
            bool ctrl = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
            bool alt = (e.KeyModifiers & KeyModifiers.Alt) != 0;
            const double scrollStep = 64.0;

            if (ctrl && !alt)
            {
                double dy = Math.Abs(e.Delta.Y) > 1e-4 ? e.Delta.Y : e.Delta.X;
                _panY += dy * scrollStep;
                ClampPan(vpW, vpH, refW, refH, _appliedScale);
                MarkViewportPanTarget(_panX, _panY);
                e.Handled = true;
                return;
            }

            if (alt && !ctrl)
            {
                double dx = Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y) ? e.Delta.X : e.Delta.Y;
                _panX += dx * scrollStep;
                ClampPan(vpW, vpH, refW, refH, _appliedScale);
                MarkViewportPanTarget(_panX, _panY);
                e.Handled = true;
                return;
            }

            // Plain scroll wheel -> zoom only (anchored under pointer in one atomic transform)
            double delta = Math.Abs(e.Delta.Y) > 1e-4 ? e.Delta.Y : e.Delta.X;
            if (Math.Abs(delta) > 1e-4)
            {
                double dpiScale = GetRenderScaling();
                double newZoom = ComputeZoomLevel(_appliedScale, dpiScale) * Math.Pow(1.15, delta);
                ZoomAtPoint(newZoom, e.GetPosition(_viewportHost));
            }

            e.Handled = true;
        }

        /// <summary>
        /// S54: right-button horizontal drag resizes the active brush, as
        /// in Lightroom. Only a mouse with a brush tool active starts the
        /// gesture, so pen and touch keep their behavior and a right-click
        /// with no brush keeps the previous (unhandled) path.
        /// </summary>
        private bool TryBeginBrushResize(PointerPressedEventArgs e)
        {
            if (_viewportHost == null || _boundVm == null) return false;
            if (e.Pointer.Type != PointerType.Mouse) return false;
            if (!e.GetCurrentPoint(_viewportHost).Properties.IsRightButtonPressed) return false;

            bool maskBrush = _boundVm.IsMaskMode &&
                _boundVm.ActiveMaskTool == MaskComponentType.Brush;
            bool healBrush = _boundVm.IsSpotMode;
            if (!maskBrush && !healBrush) return false;
            if (_appliedScale <= 0 ||
                _boundVm.ReferencePixelWidth <= 0 || _boundVm.ReferencePixelHeight <= 0)
            {
                return false;
            }

            Point vpPos = e.GetPosition(_viewportHost);
            float startValue = maskBrush ? _boundVm.BrushSize : _boundVm.SpotSizeSlider;
            _brushResize = new BrushSizeDrag(vpPos.X, startValue);
            _brushResizeIsMask = maskBrush;

            // The ring stays where the press began while the pointer travels.
            _isPointerInsideViewport = true;
            _lastHoverImgPt = new Point(
                (vpPos.X - _panX) / _appliedScale,
                (vpPos.Y - _panY) / _appliedScale);

            e.Pointer.Capture(_viewportHost);
            e.Handled = true;
            UpdateBrushCursorVisual();
            UpdateHealCursorVisual();
            return true;
        }

        private bool TryApplyBrushResize(PointerEventArgs e)
        {
            if (_brushResize == null || _boundVm == null || _viewportHost == null) return false;
            // The captured pointer may leave the viewport while the user
            // chases a large size; the ring still has to show the change.
            _isPointerInsideViewport = true;
            double screenX = e.GetPosition(_viewportHost).X;
            if (_brushResizeIsMask)
            {
                _boundVm.BrushSize = _brushResize.DragTo(screenX, _appliedScale, 4f, 100f);
            }
            else
            {
                _boundVm.SpotSizeSlider = _brushResize.DragTo(
                    screenX, _appliedScale,
                    BrushSizeMapping.MinSlider, BrushSizeMapping.MaxSlider);
            }
            UpdateBrushCursorVisual();
            UpdateHealCursorVisual();
            e.Handled = true;
            return true;
        }

        private void Viewport_PointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (_viewportHost == null || _boundVm == null || !_boundVm.HasSelectedPhoto) return;
            TrackContactPressed(e.Pointer);
            // The finished session stays until a new contact sequence begins;
            // any PinchEnded it still raises in between is a no-op.
            if (_pinchSession is { HasEnded: true }) _pinchSession = null;
            // A pinch owns the contacts: pan, mask, crop and brush handling stay out.
            if (_pinchSession is { IsActive: true }) return;
            // A second contact never starts a second pan or tool. Touch and
            // pen contacts only: a mouse press must not be blocked by stale
            // touch bookkeeping.
            if (ViewportPanHandoff.IsPinchContact(ContactKindOf(e.Pointer)) &&
                _pinchContacts.Count >= 2)
            {
                return;
            }
            // Another pointer owns the gesture.
            if (_gestureOwner.IsOwned && !_gestureOwner.IsOwnedBy(e.Pointer.Id)) return;
            _remainingContactsAfterPinch = 0;
            if (TryBeginBrushResize(e))
            {
                _gestureOwner.TryClaim(ViewportGestureKind.Tool, e.Pointer.Id);
                return;
            }
            var props = e.GetCurrentPoint(_viewportHost).Properties;
            if (!props.IsLeftButtonPressed) return;

            Point vpPos = e.GetPosition(_viewportHost);

            if (_boundVm.IsBeforeAfterSplitWipe && _viewportHost.Bounds.Width > 10.0)
            {
                double splitX = Math.Clamp(_boundVm.SplitWipePosition, 0.02, 0.98) * _viewportHost.Bounds.Width;
                if (Math.Abs(vpPos.X - splitX) <= 14.0)
                {
                    _isDraggingSplitWipe = true;
                    _gestureOwner.TryClaim(ViewportGestureKind.Tool, e.Pointer.Id);
                    e.Pointer.Capture(_viewportHost);
                    SetViewportCursor(GetStandardCursor(StandardCursorType.SizeWestEast));
                    e.Handled = true;
                    return;
                }
            }

            if (_boundVm.IsPickingPointColor && _appliedScale > 0 && _boundVm.ReferencePixelWidth > 0 && _boundVm.ReferencePixelHeight > 0)
            {
                double imgX = (vpPos.X - _panX) / _appliedScale;
                double imgY = (vpPos.Y - _panY) / _appliedScale;
                float nx = (float)Math.Clamp(imgX / _boundVm.ReferencePixelWidth, 0.0, 1.0);
                float ny = (float)Math.Clamp(imgY / _boundVm.ReferencePixelHeight, 0.0, 1.0);
                if (_boundVm.TryPickPointColorAtNormalizedCanvas(nx, ny))
                {
                    e.Handled = true;
                    return;
                }
            }

            if (TryHandleMaskPointerPressed(e, vpPos))
            {
                if (_activeMaskDrag != MaskDragMode.None)
                {
                    _gestureOwner.TryClaim(ViewportGestureKind.Tool, e.Pointer.Id);
                }
                return;
            }

            if (_boundVm.IsCropMode && _appliedScale > 0)
            {
                int refW = _boundVm.ReferencePixelWidth;
                int refH = _boundVm.ReferencePixelHeight;
                Point imgPt = new((vpPos.X - _panX) / _appliedScale, (vpPos.Y - _panY) / _appliedScale);
                if (_boundVm.IsStraightenLineToolActive && refW > 0 && refH > 0)
                {
                    _isDrawingStraightenLine = true;
                    _gestureOwner.TryClaim(ViewportGestureKind.Tool, e.Pointer.Id);
                    _drawLineStartImg = imgPt;
                    if (_cropStraightenLine != null)
                    {
                        _cropStraightenLine.StartPoint = imgPt;
                        _cropStraightenLine.EndPoint = imgPt;
                        _cropStraightenLine.Stroke = Avalonia.Media.Brushes.Cyan;
                        _cropStraightenLine.StrokeThickness = Math.Max(1.5, 2.0 / Math.Max(0.05, _appliedScale));
                        _cropStraightenLine.IsVisible = true;
                    }
                    e.Pointer.Capture(_viewportHost);
                    SetViewportCursor(GetStandardCursor(StandardCursorType.Cross));
                    e.Handled = true;
                    return;
                }

                var hit = HitTestCropHandle(imgPt, refW, refH);
                if (hit != CropDragHandle.None)
                {
                    _activeCropHandle = hit;
                    _gestureOwner.TryClaim(ViewportGestureKind.Tool, e.Pointer.Id);
                    _cropDragStartImg = imgPt;
                    _cropStartL = _boundVm.CropLeft;
                    _cropStartT = _boundVm.CropTop;
                    _cropStartW = _boundVm.CropWidth;
                    _cropStartH = _boundVm.CropHeight;
                    if (hit == CropDragHandle.Rotate)
                    {
                        double cx = refW * 0.5;
                        double cy = refH * 0.5;
                        _rotateStartAngleDeg = _boundVm.StraightenAngleDeg;
                        _rotatePrevPointerAngleRad = Math.Atan2(imgPt.Y - cy, imgPt.X - cx);
                        _rotateAccumDeltaDeg = 0.0;
                        _rotateAngleChanged = false;
                        _boundVm.BeginRotateInteraction();
                    }
                    else
                    {
                        _boundVm.BeginCropInteraction();
                    }
                    e.Pointer.Capture(_viewportHost);
                    SetViewportCursor(GetCursorForCropHandle(hit));
                    e.Handled = true;
                    return;
                }
            }

            if (!_panGesture.TryBegin(e.Pointer.Id, vpPos, _panX, _panY)) return;
            _gestureOwner.TryClaim(ViewportGestureKind.Pan, e.Pointer.Id);
            RequestViewportRefresh();
            // Capture on press, before the three-pixel drag threshold, so a short
            // press released outside the viewport still delivers its release here.
            e.Pointer.Capture(_viewportHost);
        }

        private void Viewport_PointerMoved(object? sender, PointerEventArgs e)
        {
            if (_viewportHost == null || _boundVm == null) return;
            if (_pinchSession is { IsActive: true }) return;
            if (_remainingContactsAfterPinch > 0)
            {
                ViewportPanHandoffDecision handoff = ViewportPanHandoff.Decide(
                    new ViewportPanHandoffInput(
                        _remainingContactsAfterPinch,
                        ContactKindOf(e.Pointer),
                        _gestureOwner.IsOwned,
                        _panGesture.IsPointerDown,
                        _pinchSession is { IsActive: true }));
                if (handoff.ClearHandoff) _remainingContactsAfterPinch = 0;
                if (handoff.StartPan) TryRearmPanAfterPinch(e);
            }
            // Only the owning pointer may move its gesture.
            if (_gestureOwner.IsOwned && !_gestureOwner.IsOwnedBy(e.Pointer.Id)) return;

            if (_panGesture.IsPointerDown)
            {
                if (!_panGesture.IsActivePointer(e.Pointer.Id)) return;
                // A mouse button-up can be missed if capture was lost without an event;
                // the next move with no button held ends the gesture instead of panning.
                if (e.Pointer.Type != PointerType.Touch &&
                    !e.GetCurrentPoint(_viewportHost).Properties.IsLeftButtonPressed)
                {
                    EndPan(e.Pointer);
                    return;
                }
            }

            if (TryApplyBrushResize(e)) return;

            if (_isDraggingSplitWipe && _viewportHost.Bounds.Width > 10.0)
            {
                Point vpPos = e.GetPosition(_viewportHost);
                _boundVm.SplitWipePosition = (float)Math.Clamp(vpPos.X / _viewportHost.Bounds.Width, 0.02, 0.98);
                UpdateSplitWipeOverlay();
                e.Handled = true;
                return;
            }

            if (_isDrawingStraightenLine && _appliedScale > 0)
            {
                Point vpPos = e.GetPosition(_viewportHost);
                Point imgPt = new((vpPos.X - _panX) / _appliedScale, (vpPos.Y - _panY) / _appliedScale);
                if (_cropStraightenLine != null)
                {
                    _cropStraightenLine.StartPoint = _drawLineStartImg;
                    _cropStraightenLine.EndPoint = imgPt;
                }
                e.Handled = true;
                return;
            }

            if (TryHandleMaskPointerMoved(e, e.GetPosition(_viewportHost)))
            {
                return;
            }

            if (_activeCropHandle != CropDragHandle.None && _appliedScale > 0)
            {
                int refW = _boundVm.ReferencePixelWidth;
                int refH = _boundVm.ReferencePixelHeight;
                if (refW <= 0 || refH <= 0) return;

                Point vpPos = e.GetPosition(_viewportHost);

                if (_activeCropHandle == CropDragHandle.Rotate)
                {
                    double rawImgX = (vpPos.X - _panX) / _appliedScale;
                    double rawImgY = (vpPos.Y - _panY) / _appliedScale;
                    double cx = refW * 0.5;
                    double cy = refH * 0.5;
                    if (Hypot(rawImgX - cx, rawImgY - cy) > 8.0)
                    {
                        double currRad = Math.Atan2(rawImgY - cy, rawImgX - cx);
                        double dRad = NormalizeAngleDeltaRad(currRad - _rotatePrevPointerAngleRad);
                        _rotatePrevPointerAngleRad = currRad;

                        double dDeg = dRad * (180.0 / Math.PI);
                        double clampedTotal = Math.Clamp(_rotateStartAngleDeg + _rotateAccumDeltaDeg + dDeg, -45.0, 45.0);
                        _rotateAccumDeltaDeg = clampedTotal - _rotateStartAngleDeg;
                        if (Math.Abs(_rotateAccumDeltaDeg) > 0.01)
                        {
                            _rotateAngleChanged = true;
                        }

                        _boundVm.SetStraightenAngleLive((float)clampedTotal);
                        UpdateCropPreviewRotationTransform();
                    }

                    e.Handled = true;
                    return;
                }

                double imgX = Math.Clamp((vpPos.X - _panX) / _appliedScale, 0.0, refW);
                double imgY = Math.Clamp((vpPos.Y - _panY) / _appliedScale, 0.0, refH);

                if (_activeCropHandle == CropDragHandle.Move)
                {
                    float dxNorm = (float)((imgX - _cropDragStartImg.X) / refW);
                    float dyNorm = (float)((imgY - _cropDragStartImg.Y) / refH);
                    float ml = Math.Clamp(_cropStartL + dxNorm, 0f, 1f - _cropStartW);
                    float mt = Math.Clamp(_cropStartT + dyNorm, 0f, 1f - _cropStartH);
                    _boundVm.SetCropRect(ml, mt, _cropStartW, _cropStartH);
                    e.Handled = true;
                    return;
                }

                // Compute in exact image pixels relative to the fixed opposite anchor
                double l0 = _cropStartL * refW;
                double t0 = _cropStartT * refH;
                double r0 = (_cropStartL + _cropStartW) * refW;
                double b0 = (_cropStartT + _cropStartH) * refH;
                double minPx = Math.Max(16.0, 0.05 * Math.Min(refW, refH));

                float? targetAspect = _boundVm.GetActiveTargetAspectRatio();
                bool touchL = _activeCropHandle is CropDragHandle.TopLeft or CropDragHandle.Left or CropDragHandle.BottomLeft;
                bool touchR = _activeCropHandle is CropDragHandle.TopRight or CropDragHandle.Right or CropDragHandle.BottomRight;
                bool touchT = _activeCropHandle is CropDragHandle.TopLeft or CropDragHandle.Top or CropDragHandle.TopRight;
                bool touchB = _activeCropHandle is CropDragHandle.BottomLeft or CropDragHandle.Bottom or CropDragHandle.BottomRight;

                double nl = l0, nt = t0, nr = r0, nb = b0;

                if (targetAspect == null || targetAspect.Value <= 0f)
                {
                    // Free aspect ratio: move dragged edges directly with strict anchor opposite edges
                    if (touchL) nl = Math.Clamp(imgX, 0.0, r0 - minPx);
                    if (touchR) nr = Math.Clamp(imgX, l0 + minPx, refW);
                    if (touchT) nt = Math.Clamp(imgY, 0.0, b0 - minPx);
                    if (touchB) nb = Math.Clamp(imgY, t0 + minPx, refH);
                }
                else
                {
                    double aspect = targetAspect.Value;
                    bool isCorner = (touchL || touchR) && (touchT || touchB);

                    if (isCorner)
                    {
                        // Fixed opposite corner anchor (ax, ay)
                        double ax = touchL ? r0 : l0;
                        double ay = touchT ? b0 : t0;
                        double maxW = touchL ? ax : (refW - ax);
                        double maxH = touchT ? ay : (refH - ay);
                        double maxLockedW = Math.Min(maxW, maxH * aspect);
                        double minLockedW = Math.Min(maxLockedW, Math.Max(minPx, minPx * aspect));

                        double rawW = Math.Max(0.0, touchL ? (ax - imgX) : (imgX - ax));
                        double rawH = Math.Max(0.0, touchT ? (ay - imgY) : (imgY - ay));
                        double dxDrag = Math.Abs(imgX - _cropDragStartImg.X);
                        double dyDrag = Math.Abs(imgY - _cropDragStartImg.Y);
                        double desiredW = dxDrag >= dyDrag * aspect ? rawW : rawH * aspect;

                        double pw = Math.Clamp(desiredW, minLockedW, maxLockedW);
                        double ph = pw / aspect;

                        nl = touchL ? ax - pw : ax;
                        nr = touchL ? ax : ax + pw;
                        nt = touchT ? ay - ph : ay;
                        nb = touchT ? ay : ay + ph;
                    }
                    else if (touchL || touchR)
                    {
                        // Horizontal edge drag with vertical center anchored
                        double ax = touchL ? r0 : l0;
                        double cy = (t0 + b0) * 0.5;
                        double maxHalfH = Math.Min(cy, refH - cy);
                        double maxWFromH = (2.0 * maxHalfH) * aspect;
                        double maxWFromX = touchL ? ax : (refW - ax);
                        double maxLockedW = Math.Min(maxWFromX, maxWFromH);
                        double minLockedW = Math.Min(maxLockedW, Math.Max(minPx, minPx * aspect));

                        double rawW = Math.Max(0.0, touchL ? (ax - imgX) : (imgX - ax));
                        double pw = Math.Clamp(rawW, minLockedW, maxLockedW);
                        double ph = pw / aspect;

                        nl = touchL ? ax - pw : ax;
                        nr = touchL ? ax : ax + pw;
                        nt = cy - ph * 0.5;
                        nb = cy + ph * 0.5;
                    }
                    else
                    {
                        // Vertical edge drag with horizontal center anchored
                        double ay = touchT ? b0 : t0;
                        double cx = (l0 + r0) * 0.5;
                        double maxHalfW = Math.Min(cx, refW - cx);
                        double maxHFromW = (2.0 * maxHalfW) / aspect;
                        double maxHFromY = touchT ? ay : (refH - ay);
                        double maxLockedH = Math.Min(maxHFromY, maxHFromW);
                        double minLockedH = Math.Min(maxLockedH, Math.Max(minPx, minPx / aspect));

                        double rawH = Math.Max(0.0, touchT ? (ay - imgY) : (imgY - ay));
                        double ph = Math.Clamp(rawH, minLockedH, maxLockedH);
                        double pw = ph * aspect;

                        nt = touchT ? ay - ph : ay;
                        nb = touchT ? ay : ay + ph;
                        nl = cx - pw * 0.5;
                        nr = cx + pw * 0.5;
                    }
                }

                _boundVm.SetCropRect(
                    (float)(nl / refW),
                    (float)(nt / refH),
                    (float)((nr - nl) / refW),
                    (float)((nb - nt) / refH));
                e.Handled = true;
                return;
            }

            if (!_panGesture.IsPointerDown && _boundVm.IsBeforeAfterSplitWipe && _viewportHost.Bounds.Width > 10.0)
            {
                Point vpPos = e.GetPosition(_viewportHost);
                double splitX = Math.Clamp(_boundVm.SplitWipePosition, 0.02, 0.98) * _viewportHost.Bounds.Width;
                if (Math.Abs(vpPos.X - splitX) <= 14.0)
                {
                    SetViewportCursor(GetStandardCursor(StandardCursorType.SizeWestEast));
                }
                else if (!_boundVm.IsCropMode)
                {
                    SetViewportCursor(Cursor.Default);
                }
            }

            if (!_panGesture.IsPointerDown && _boundVm.IsCropMode && _appliedScale > 0)
            {
                Point vpPos = e.GetPosition(_viewportHost);
                if (_boundVm.IsStraightenLineToolActive)
                {
                    SetViewportCursor(GetStandardCursor(StandardCursorType.Cross));
                }
                else
                {
                    Point imgPt = new((vpPos.X - _panX) / _appliedScale, (vpPos.Y - _panY) / _appliedScale);
                    var hit = HitTestCropHandle(imgPt, _boundVm.ReferencePixelWidth, _boundVm.ReferencePixelHeight);
                    SetViewportCursor(GetCursorForCropHandle(hit));
                }
            }

            if (!_panGesture.IsPointerDown) return;

            Point current = e.GetPosition(_viewportHost);
            bool wasPanning = _panGesture.IsPanning;
            if (!_panGesture.TryUpdate(e.Pointer.Id, current, 3.0, out double panX, out double panY)) return;
            if (!wasPanning && _panGesture.IsPanning)
            {
                SetViewportCursor(GetStandardCursor(StandardCursorType.SizeAll));
            }

            int refWPan = _boundVm.ReferencePixelWidth;
            int refHPan = _boundVm.ReferencePixelHeight;
            double vpW = Math.Max(100.0, _viewportHost.Bounds.Width);
            double vpH = Math.Max(100.0, _viewportHost.Bounds.Height);

            _panX = panX;
            _panY = panY;
            ClampPan(vpW, vpH, refWPan, refHPan, _appliedScale);
            MarkViewportPanTarget(_panX, _panY);
            e.Handled = true;
        }

        /// <summary>After a pinch one contact can remain down. Its capture was
        /// handed back, so the first move re-arms pan from the current point
        /// and the current pan: the view never jumps.</summary>
        private void TryRearmPanAfterPinch(PointerEventArgs e)
        {
            if (_viewportHost == null) return;
            Point current = e.GetPosition(_viewportHost);
            if (!_gestureOwner.TryClaim(ViewportGestureKind.Pan, e.Pointer.Id)) return;
            if (!_panGesture.TryBegin(e.Pointer.Id, current, _panX, _panY))
            {
                _gestureOwner.TryRelease(e.Pointer.Id);
                return;
            }
            e.Pointer.Capture(_viewportHost);
            RequestViewportRefresh();
        }

        private void Viewport_PointerReleased(object? sender, PointerReleasedEventArgs e)
        {
            // Contact bookkeeping runs even when another pointer owns the
            // gesture: a second finger lifting must not leave a stale contact.
            TrackContactReleased(e.Pointer);
            if (_gestureOwner.IsOwned && !_gestureOwner.IsOwnedBy(e.Pointer.Id)) return;
            // A pending post-pinch handoff is not cancelled here: the remaining
            // contact's next move consumes it (no jump), and a new press or a
            // non-contact move clears it.
            EndPan(e.Pointer);
        }

        private void Viewport_PointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
        {
            if (_gestureOwner.IsOwned && !_gestureOwner.IsOwnedBy(e.Pointer.Id)) return;
            EndPan(e.Pointer);
        }

        private void Viewport_PointerExited(object? sender, PointerEventArgs e)
        {
            if (!_panGesture.IsActivePointer(e.Pointer.Id)) return;
            // While captured, moving outside the viewport is still a valid drag; the
            // release is routed here. Only an uncaptured exit ends an armed gesture.
            if (ReferenceEquals(e.Pointer.Captured, _viewportHost)) return;
            EndPan(e.Pointer);
        }

        private void EndPan(IPointer? pointer)
        {
            if (_brushResize != null)
            {
                _brushResize = null;
                ReleaseViewportCapture(pointer);
                ReleaseGestureOwner(pointer);
                SetViewportCursor(Cursor.Default);
                UpdateBrushCursorVisual();
                UpdateHealCursorVisual();
                return;
            }
            if (_isDraggingSplitWipe)
            {
                _isDraggingSplitWipe = false;
                ReleaseViewportCapture(pointer);
                ReleaseGestureOwner(pointer);
                SetViewportCursor(Cursor.Default);
                return;
            }
            if (_isDrawingStraightenLine)
            {
                _isDrawingStraightenLine = false;
                if (_cropStraightenLine != null && _boundVm != null && _boundVm.ReferencePixelWidth > 0 && _boundVm.ReferencePixelHeight > 0)
                {
                    double refW = _boundVm.ReferencePixelWidth;
                    double refH = _boundVm.ReferencePixelHeight;
                    float x1 = (float)(_cropStraightenLine.StartPoint.X / refW);
                    float y1 = (float)(_cropStraightenLine.StartPoint.Y / refH);
                    float x2 = (float)(_cropStraightenLine.EndPoint.X / refW);
                    float y2 = (float)(_cropStraightenLine.EndPoint.Y / refH);
                    _cropStraightenLine.IsVisible = false;
                    _boundVm.ApplyStraightenLineNormalized(x1, y1, x2, y2);
                }
                else if (_cropStraightenLine != null)
                {
                    _cropStraightenLine.IsVisible = false;
                }
                ReleaseViewportCapture(pointer);
                ReleaseGestureOwner(pointer);
                SetViewportCursor(Cursor.Default);
                return;
            }

            if (TryEndMaskDrag(pointer))
            {
                _panGesture.Reset();
                ReleaseGestureOwner(pointer);
                return;
            }
            var finishedHandle = _activeCropHandle;
            bool wasCropDrag = finishedHandle != CropDragHandle.None;
            bool wasActive = _panGesture.IsPointerDown || wasCropDrag;
            if (_panGesture.IsPointerDown || _viewportStageDirty)
            {
                FlushViewportStageTarget();
            }
            _panGesture.Reset();
            ReleaseGestureOwner(pointer);
            if (wasActive) RequestViewportRefresh();
            _activeCropHandle = CropDragHandle.None;
            SetViewportCursor(Cursor.Default);
            if (wasActive && pointer != null)
            {
                ReleaseViewportCapture(pointer);
            }
            if (finishedHandle == CropDragHandle.Rotate)
            {
                _boundVm?.CommitRotateInteraction(_rotateAngleChanged);
                UpdateCropPreviewRotationTransform();
                _rotateAngleChanged = false;
            }
            else if (wasCropDrag)
            {
                _boundVm?.CommitCropInteraction();
            }
        }

        /// <summary>
        /// Releases element capture only when the viewport holds it. During a
        /// pinch the recognizer owns the pointer, and calling Capture(null)
        /// would tear its contacts down (ending the gesture).
        /// </summary>
        private void ReleaseViewportCapture(IPointer? pointer)
        {
            if (pointer == null || _viewportHost == null) return;
            if (ReferenceEquals(pointer.Captured, _viewportHost))
            {
                pointer.Capture(null);
            }
        }

        private void ReleaseGestureOwner(IPointer? pointer)
        {
            if (pointer == null) _gestureOwner.Reset();
            else _gestureOwner.TryRelease(pointer.Id);
        }

        private void Viewport_DoubleTapped(object? sender, TappedEventArgs e)
        {
            if (_boundVm == null || !_boundVm.HasSelectedPhoto || _viewportHost == null) return;
            if (_boundVm.IsCropMode)
            {
                _boundVm.IsCropMode = false;
                e.Handled = true;
                return;
            }
            if (_boundVm.IsFitZoom)
            {
                ZoomAtPoint(1.0, e.GetPosition(_viewportHost));
            }
            else
            {
                _boundVm.ZoomFitCommand.Execute(null);
            }
            e.Handled = true;
        }

        private void OnDragOver(object? sender, DragEventArgs e)
        {
            if (e.DataTransfer.Contains(DataFormat.File))
            {
                e.DragEffects = DragDropEffects.Copy;
                e.Handled = true;
            }
        }

        private void OnDrop(object? sender, DragEventArgs e)
        {
            if (DataContext is not PhotoEditorViewModel vm) return;
            if (!e.DataTransfer.Contains(DataFormat.File)) return;

            var items = e.DataTransfer.TryGetFiles();
            if (items == null) return;

            var paths = items
                .Select(i => i.TryGetLocalPath())
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Cast<string>()
                .ToList();

            if (paths.Count > 0)
            {
                vm.OpenPaths(paths, selectFirst: true);
                e.Handled = true;
            }
        }
    }
}

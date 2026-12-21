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
using System.Buffers;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fujify.Services;
using Fujify.Services.Camera;
using Fujify.Services.Camera.Fotufilm;
using Fujify.Services.Camera.Spektrafilm;
using Fujify.Services.PhotoEditor;

namespace Fujify.ViewModels
{
    public sealed class CameraShutterStop
    {
        public double Seconds { get; }
        public string Label { get; }

        public CameraShutterStop(double seconds, string label)
        {
            Seconds = seconds;
            Label = label;
        }
    }

    public enum RawBurstStackMode
    {
        Off,
        Stack4x,
        SuperRes2x
    }

    public sealed class CameraLensOptionViewModel : ObservableObject
    {
        public CameraLensOption Model { get; }
        public string Id => Model.Id;
        public string Label => Model.Label;
        public bool IsFront => Model.IsFront;

        private bool _isSelected;
        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }

        public CameraLensOptionViewModel(CameraLensOption model)
        {
            Model = model;
        }
    }

    public sealed partial class PhotoCameraViewModel : ViewModelBase, IDisposable
    {
        private static readonly CameraShutterStop[] StandardShutterStops =
        {
            new(1.0 / 8000.0, "1/8000"),
            new(1.0 / 4000.0, "1/4000"),
            new(1.0 / 2000.0, "1/2000"),
            new(1.0 / 1000.0, "1/1000"),
            new(1.0 / 500.0, "1/500"),
            new(1.0 / 250.0, "1/250"),
            new(1.0 / 125.0, "1/125"),
            new(1.0 / 60.0, "1/60"),
            new(1.0 / 30.0, "1/30"),
            new(1.0 / 15.0, "1/15"),
            new(1.0 / 8.0, "1/8"),
            new(1.0 / 4.0, "1/4"),
            new(1.0 / 2.0, "1/2"),
            new(1.0, "1.0\"")
        };

        private const int MaxBurstFrameCap = 8;

        private readonly OfficialLutService _lutService;
        private readonly PhotoCatalogService _catalogService;
        private readonly ISettingsService? _settingsService;
        private readonly RealTimeFilmPreviewRenderer _previewRenderer;
        /// <summary>Private baker/grades for the capture queue. Live preview bakes (slider drags,
        /// queued Task.Run bakes) replace the preview renderer's cube, so a queued capture must
        /// grade with its own snapshot recipe instead of reading that shared mutable cube.</summary>
        private readonly RealTimeFilmPreviewRenderer _capturePreviewRenderer;
        private readonly FotufilmPreviewRenderer _fotufilmPreviewRenderer = new();
        private readonly EngineCaptureRenderer _engineCaptureRenderer = new();
        private readonly FotufilmPreviewLutTracker _fotufilmPreviewLut = new();
        // Camera preview frames are ISP-toned display sRGB, so the Fotufilm preview
        // LUT is composed display-linear-to-display-linear (no scene-linear expansion).
        private const bool FotufilmPreviewExpand = FotufilmCaptureRenderer.DefaultExpandDisplayLinearToSceneLinear;
        private readonly CameraBurstProcessor _burstProcessor;
        private readonly Action<string, RawEditParameters?>? _openInEditorCallback;
        private readonly Action? _closeCameraCallback;

        private IMobileCameraService? _cameraService;
        private MobileCameraCapabilities _capabilities = new();
        private readonly MobileCameraSettings _hwSettings = new();
        private RawEditParameters _recipe = new() { FilmProfile = FilmProfileId.ClassicChrome };

        private byte[]? _gradedFrameBuf;
        private readonly WriteableBitmap?[] _viewfinderPool = new WriteableBitmap?[2];
        private int _viewfinderPoolIdx;
        private readonly PreviewHistogram _previewHistogram = new();
        private readonly PreviewHistogram _histogramTake = new();
        private readonly CameraHistogramPublisher _histogramPublisher = new();
        private readonly CameraHistogramDisplay _histogramDisplay = new();
        // Cached so the throttled UI post does not allocate a delegate per update.
        private readonly Action _applyPendingHistogramAction;
        // Cached PropertyChanged args: the overlay raises these at 12.5 Hz, and
        // SetProperty would allocate a fresh args object for every raise.
        private static readonly PropertyChangedEventArgs HistLumaPointsArgs = new(nameof(HistLumaPoints));
        private static readonly PropertyChangedEventArgs HistRedPointsArgs = new(nameof(HistRedPoints));
        private static readonly PropertyChangedEventArgs HistGreenPointsArgs = new(nameof(HistGreenPoints));
        private static readonly PropertyChangedEventArgs HistBluePointsArgs = new(nameof(HistBluePoints));
        private int _frameProcessingBusy;
        private volatile bool _isRunning;
        private readonly SemaphoreSlim _sessionGate = new(1, 1);
        private CancellationTokenSource? _sessionCts;
        private CancellationTokenSource? _burstCts;
        private readonly CaptureProcessingQueue _captureQueue = new();
        private readonly Dictionary<string, (bool AutoFocus, float Diopters, bool IsHyperfocal)> _lensFocusMemory = new(StringComparer.Ordinal);
        private CancellationTokenSource? _recordingTimerCts;
        private DateTime _recordingStartUtc;

        /// <summary>Delay before the first session-lost recovery attempt so duplicate platform events coalesce.</summary>
        internal static int SessionRecoveryDebounceMs = 250;

        /// <summary>Delay between consecutive session-lost recovery attempts.</summary>
        internal static int SessionRecoveryRetryDelayMs = 500;

        /// <summary>Maximum number of session-lost recovery attempts before the user is asked to reopen.</summary>
        internal const int SessionRecoveryMaxAttempts = 3;

        /// <summary>
        /// True while the camera screen is the active workspace. Survives an app pause (the
        /// viewfinder must come back on resume) and is cleared only by <see cref="StopCameraSessionAsync"/>.
        /// </summary>
        private volatile bool _sessionWanted;

        private readonly object _recoveryLock = new();
        private CancellationTokenSource? _recoveryCts;
        private int _recoveryActive;
        private Task _sessionRecoveryTask = Task.CompletedTask;

        /// <summary>Test hook: the task started by the latest session-lost event.</summary>
        internal Task SessionRecoveryTaskForTests => _sessionRecoveryTask;

        private int _resumeActive;
        private int _lifecycleGeneration;

        /// <summary>
        /// Set once the capability-dependent persisted defaults have been clamped against the
        /// hardware ranges of the current session. Reset by <see cref="StartCameraSessionAsync"/>
        /// so a new session re-reads the persisted defaults, while in-session edits are kept.
        /// </summary>
        private bool _sessionDefaultsApplied;

        public ObservableCollection<EditorFilmOption> FilmOptions { get; } = new();
        /// <summary>The LUT rail's per-engine list: Fujifier film simulations or
        /// the selected Fotufilm stocks. Rebuilt when the rendering engine changes.</summary>
        public ObservableCollection<CameraRailOption> RailOptions { get; } = new();
        public ObservableCollection<SavedFilmRecipeItem> SavedRecipes { get; } = new();
        public ObservableCollection<CameraLensOptionViewModel> Lenses { get; } = new();

        /// <summary>
        /// Back-facing lens options only (same instances as <see cref="Lenses"/> so selection
        /// state stays in sync). The lens switcher row binds to this so the front camera never
        /// appears as a zoom level; <see cref="Lenses"/> keeps driving flip logic.
        /// </summary>
        public ObservableCollection<CameraLensOptionViewModel> BackLenses { get; } = new();
        public ObservableCollection<CameraShutterStop> AvailableShutterStops { get; } = new();
        public ObservableCollection<float> AvailableApertures { get; } = new();

        public PhotoCameraViewModel(
            PhotoCatalogService? catalogService = null,
            ISettingsService? settingsService = null,
            OfficialLutService? lutService = null,
            IMobileCameraService? cameraService = null,
            Action<string, RawEditParameters?>? openInEditorCallback = null,
            Action? closeCameraCallback = null)
        {
            _lutService = lutService ?? new OfficialLutService();
            _catalogService = catalogService ?? new PhotoCatalogService();
            _settingsService = settingsService;
            _previewRenderer = new RealTimeFilmPreviewRenderer(_lutService);
            _capturePreviewRenderer = new RealTimeFilmPreviewRenderer(_lutService);
            _burstProcessor = new CameraBurstProcessor(_lutService);
            _cameraService = cameraService;
            _openInEditorCallback = openInEditorCallback;
            _closeCameraCallback = closeCameraCallback;
            _applyPendingHistogramAction = ApplyPendingHistogram;

            BuildFilmOptions();
            RebuildRailOptions();
            RebuildShutterStops(1.0 / 4000.0, 0.5);
            LoadSavedRecipes();
            _previewRenderer.RebuildCompositeLut(_recipe);
            InitializeFotufilmControls();
            InitializeSpektrafilmControls();

            CloseCameraCommand = new RelayCommand(CloseCamera);
            SelectFilmCommand = new RelayCommand<EditorFilmOption>(opt =>
            {
                if (opt != null && opt.IsSelectable) SelectFilmProfile(opt.Id, opt.CustomLutId);
            });
            ApplySavedRecipeCommand = new RelayCommand<SavedFilmRecipeItem>(item =>
            {
                if (item != null) ApplySavedRecipe(item);
            });
            SelectEngineCommand = new RelayCommand<string>(name =>
            {
                if (!string.IsNullOrWhiteSpace(name) &&
                    Enum.TryParse(name, ignoreCase: true, out RenderingEngine engine))
                {
                    SelectRenderingEngine(engine);
                }
            });
            SelectRailOptionCommand = new RelayCommand<CameraRailOption>(option =>
            {
                if (option == null || !option.IsSelectable) return;
                if (option.IsFotufilmStock) SelectFotufilmStock(option.FotufilmStockId!);
                else if (option.IsSpektrafilmFilm) SelectSpektrafilmFilm(option.SpektrafilmFilmId!);
                else SelectFilmProfile(option.Id, option.CustomLutId);
            });
            SelectLensCommand = new AsyncRelayCommand<CameraLensOptionViewModel>(async lens =>
            {
                if (lens != null) await SwitchLensAsync(lens.Id);
            });
            FlipCameraCommand = new AsyncRelayCommand(FlipCameraAsync);
            CapturePhotoCommand = new AsyncRelayCommand(CapturePhotoAsync, () => !IsCapturing && !IsStarting && !IsBurstCapturing);
            OpenLastPhotoCommand = new RelayCommand(() =>
            {
                if (!string.IsNullOrWhiteSpace(LastCapturedPhotoPath) && File.Exists(LastCapturedPhotoPath))
                {
                    _openInEditorCallback?.Invoke(LastCapturedPhotoPath, _recipe.Clone());
                }
            }, () => !string.IsNullOrWhiteSpace(LastCapturedPhotoPath));

            ToggleExpertModeCommand = new RelayCommand(() => IsExpertMode = !IsExpertMode);
            ToggleRecipePanelCommand = new RelayCommand(() => IsRecipePanelOpen = !IsRecipePanelOpen);
            ToggleRecipeExpandedCommand = new RelayCommand(
                () => IsRecipePanelExpanded = !IsRecipePanelExpanded);
            OpenCameraOptionsCommand = new RelayCommand(() => IsCameraOptionsOpen = true);
            CloseCameraOptionsCommand = new RelayCommand(() => IsCameraOptionsOpen = false);
            OpenAppSettingsCommand = new RelayCommand(OpenAppSettings);
            SetFlashModeCommand = new RelayCommand<string>(mode =>
            {
                if (!string.IsNullOrWhiteSpace(mode) &&
                    Enum.TryParse<CameraFlashMode>(mode, ignoreCase: true, out var parsed) &&
                    Enum.IsDefined(parsed))
                {
                    FlashMode = parsed;
                }
            });
            ToggleRawCaptureCommand = new RelayCommand(() =>
            {
                if (SupportsRawCapture) CaptureRawDng = !CaptureRawDng;
            });
            ToggleGridCommand = new RelayCommand(() => ShowGrid = !ShowGrid);
            ToggleAutoExposureCommand = new RelayCommand(() => IsAutoExposure = !IsAutoExposure);
            ToggleAutoWhiteBalanceCommand = new RelayCommand(() => IsAutoWhiteBalance = !IsAutoWhiteBalance);
            SetDynamicRangeCommand = new RelayCommand<string>(val =>
            {
                if (int.TryParse(val, out int dr) && dr is 100 or 200 or 400)
                {
                    DynamicRange = dr;
                }
            });
            SetGrainCommand = new RelayCommand<string>(val =>
            {
                if (Enum.TryParse<EffectStrength>(val, true, out var gs)) Grain = gs;
            });
            SetGrainSizeCommand = new RelayCommand<string>(val =>
            {
                if (Enum.TryParse<GrainSizeOption>(val, true, out var size)) GrainSize = size;
            });
            SetMonoFilterCommand = new RelayCommand<string>(val =>
            {
                if (Enum.TryParse<MonoColorFilter>(val, true, out var mf)) MonoFilter = mf;
            });
            SelectApertureCommand = new RelayCommand<float>(fStop =>
            {
                if (SupportsVariableAperture && fStop > 0.5f)
                {
                    SelectedApertureFStop = fStop;
                }
            });
            ResetRecipeCommand = new RelayCommand(ResetRecipe);
            CycleGridModeCommand = new RelayCommand(CycleGridMode);
            ToggleLevelCommand = new RelayCommand(() => ShowLevel = !ShowLevel);
            CyclePreviewQualityCommand = new RelayCommand(CyclePreviewQuality);
            ToggleHistogramCommand = new RelayCommand(() => ShowHistogram = !ShowHistogram);
            CycleSelfTimerCommand = new RelayCommand(CycleSelfTimer);
            CycleJpegQualityCommand = new RelayCommand(CycleJpegQuality);
            CycleAspectRatioCommand = new RelayCommand(CycleAspectRatio);
            ToggleMirrorFrontCommand = new RelayCommand(() => MirrorFrontCapture = !MirrorFrontCapture);
            ToggleShutterSoundCommand = new RelayCommand(() => ShutterSound = !ShutterSound);
            ToggleVolumeButtonShutterCommand = new RelayCommand(() => VolumeButtonShutter = !VolumeButtonShutter);
            SetWhiteBalancePresetCommand = new RelayCommand<string>(preset =>
            {
                if (!string.IsNullOrWhiteSpace(preset)) SetWhiteBalancePreset(preset);
            });
            ToggleStabilizeBurstCommand = new RelayCommand(() => StabilizeBurst = !StabilizeBurst);
            ToggleAutoFocusCommand = new RelayCommand(() => IsAutoFocus = !IsAutoFocus);
            SetHyperfocalFocusCommand = new RelayCommand(ApplyHyperfocalFocus);
            CycleRawBurstModeCommand = new RelayCommand(CycleRawBurstMode);
            ToggleUltraHdrCommand = new RelayCommand(() => CaptureUltraHdr = !CaptureUltraHdr);
            ToggleVideoModeCommand = new RelayCommand(
                () =>
                {
                    if (!IsRecordingVideo) IsVideoMode = !IsVideoMode;
                },
                () => !IsRecordingVideo);
            // Direct segment taps of the Photo | Video selector below the shutter. Both are
            // disabled while recording so the capture mode can never change mid-clip.
            SetPhotoModeCommand = new RelayCommand(SetPhotoMode, () => !IsRecordingVideo);
            SetVideoModeCommand = new RelayCommand(SetVideoMode, () => !IsRecordingVideo);
            OpenGalleryCommand = new RelayCommand(OpenGallery);
            ToggleAudioRecordingCommand = new RelayCommand(() => RecordAudioEnabled = !RecordAudioEnabled);
            // Concurrent executions are required so a second shutter tap can cancel the running
            // self-timer countdown; the capture path keeps its own synchronous IsCapturing guard.
            PrimaryShutterCommand = new AsyncRelayCommand(ExecutePrimaryShutterAsync, () => (!IsCapturing && !IsStarting && !IsBurstCapturing) || IsVideoMode,
                AsyncRelayCommandOptions.AllowConcurrentExecutions);
            StartBurstCommand = new AsyncRelayCommand(StartBurstAsync, () =>
                SupportsJpegBurst && _cameraService != null && !IsCapturing && !IsStarting && !IsBurstCapturing && !IsVideoMode);
            StopBurstCommand = new RelayCommand(StopBurst);

            _captureQueue.PendingCountChanged += count =>
            {
                Dispatcher.UIThread.Post(() =>
                {
                    PendingCaptureCount = count;
                    OnPropertyChanged(nameof(HasPendingCaptureJobs));
                    OnPropertyChanged(nameof(QueueStatusBadge));
                });
            };
        }

        public ICommand CloseCameraCommand { get; }
        public ICommand SelectFilmCommand { get; }
        public ICommand SelectEngineCommand { get; }
        public ICommand SelectRailOptionCommand { get; }
        public ICommand ApplySavedRecipeCommand { get; }
        public ICommand SelectLensCommand { get; }
        public ICommand FlipCameraCommand { get; }
        public ICommand CapturePhotoCommand { get; }
        public ICommand OpenLastPhotoCommand { get; }
        public ICommand ToggleExpertModeCommand { get; }
        public ICommand ToggleRecipePanelCommand { get; }
        public ICommand ToggleRecipeExpandedCommand { get; }
        public ICommand OpenCameraOptionsCommand { get; }
        public ICommand CloseCameraOptionsCommand { get; }
        public ICommand OpenAppSettingsCommand { get; }
        public ICommand SetFlashModeCommand { get; }
        public ICommand ToggleRawCaptureCommand { get; }
        public ICommand ToggleGridCommand { get; }
        public ICommand ToggleAutoExposureCommand { get; }
        public ICommand ToggleAutoWhiteBalanceCommand { get; }
        public ICommand SetDynamicRangeCommand { get; }
        public ICommand SetGrainCommand { get; }
        public ICommand SetGrainSizeCommand { get; }
        public ICommand SetMonoFilterCommand { get; }
        public ICommand SelectApertureCommand { get; }
        public ICommand ResetRecipeCommand { get; }
        public ICommand CycleGridModeCommand { get; }
        public ICommand ToggleLevelCommand { get; }
        public ICommand CyclePreviewQualityCommand { get; }
        public ICommand ToggleHistogramCommand { get; }
        public ICommand CycleSelfTimerCommand { get; }
        public ICommand CycleJpegQualityCommand { get; }
        public ICommand CycleAspectRatioCommand { get; }
        public ICommand ToggleMirrorFrontCommand { get; }
        public ICommand ToggleShutterSoundCommand { get; }
        public ICommand ToggleVolumeButtonShutterCommand { get; }
        public ICommand SetWhiteBalancePresetCommand { get; }
        public ICommand ToggleStabilizeBurstCommand { get; }
        public ICommand ToggleAutoFocusCommand { get; }
        public ICommand SetHyperfocalFocusCommand { get; }
        public ICommand CycleRawBurstModeCommand { get; }
        public ICommand ToggleUltraHdrCommand { get; }
        public ICommand ToggleVideoModeCommand { get; }
        public ICommand SetPhotoModeCommand { get; }
        public ICommand SetVideoModeCommand { get; }
        public ICommand OpenGalleryCommand { get; }
        public ICommand ToggleAudioRecordingCommand { get; }
        public ICommand PrimaryShutterCommand { get; }
        public ICommand StartBurstCommand { get; }
        public ICommand StopBurstCommand { get; }

        private ICameraViewfinderHost? _viewfinderHost;
        public ICameraViewfinderHost? ViewfinderHost
        {
            get => _viewfinderHost;
            set
            {
                if (SetProperty(ref _viewfinderHost, value))
                {
                    _cameraService?.SetViewfinderHost(value);
                    ApplyAspectRatioToViewfinderHost();
                    OnPropertyChanged(nameof(UseGpuViewfinder));
                    SyncGpuPreviewShader();
                }
            }
        }
        public bool UseGpuViewfinder => Controls.CameraViewfinderPlatformBridge.IsGpuViewfinderSupported;

        private WriteableBitmap? _viewfinderBitmap;
        public WriteableBitmap? ViewfinderBitmap
        {
            get => _viewfinderBitmap;
            private set => SetProperty(ref _viewfinderBitmap, value);
        }

        private int _previewFrameWidth = 1080;
        public int PreviewFrameWidth
        {
            get => _previewFrameWidth;
            private set => SetProperty(ref _previewFrameWidth, Math.Max(1, value));
        }

        private int _previewFrameHeight = 1440;
        public int PreviewFrameHeight
        {
            get => _previewFrameHeight;
            private set => SetProperty(ref _previewFrameHeight, Math.Max(1, value));
        }

        private float _currentZoomFactor = 1.0f;
        public float CurrentZoomFactor
        {
            get => _currentZoomFactor;
            private set
            {
                if (SetProperty(ref _currentZoomFactor, value))
                {
                    OnPropertyChanged(nameof(ZoomBadgeText));
                    OnPropertyChanged(nameof(IsZoomBadgeVisible));
                }
            }
        }

        public float MinZoomFactor => MathF.Max(0.2f, _zoomRangeMin);
        public float MaxZoomFactor => MathF.Max(MinZoomFactor, _zoomRangeMax);
        public string ZoomBadgeText => CameraZoomHelper.FormatLiveZoomBadge(_currentZoomFactor);

        private bool _isPinchingZoom;
        public bool IsZoomBadgeVisible
        {
            get
            {
                if (_isPinchingZoom) return true;
                var sel = Lenses.FirstOrDefault(l => l.IsSelected);
                float baseZ = sel?.Model.ZoomRatio ?? 1.0f;
                return MathF.Abs(_currentZoomFactor - baseZ) >= 0.08f;
            }
        }

        private float _latestRequestedZoom;
        private int _zoomLoopActive;
        private int _zoomFlushPending;
        private float _lastSentZoom = float.NaN;
        private long _lastSentZoomTimestampMs;

        /// <summary>Hardware zoom range of the active camera; mirrored from the capabilities so a zoom
        /// update does not have to replace the whole capability snapshot.</summary>
        private float _zoomRangeMin = 1.0f;
        private float _zoomRangeMax = 10.0f;

        // The display keeps two collections per channel and swaps them, so each
        // raise hands the binding a different reference without allocating one.
        public Points HistLumaPoints => _histogramDisplay.Luma;
        public Points HistRedPoints => _histogramDisplay.Red;
        public Points HistGreenPoints => _histogramDisplay.Green;
        public Points HistBluePoints => _histogramDisplay.Blue;

        private bool _hasHistogramData;
        /// <summary>True once a non-empty histogram point set has arrived from the CPU frame loop.
        /// The Android GL viewfinder never fills HistLumaPoints, so the overlay binds its
        /// visibility to this together with ShowHistogram and stays hidden instead of showing an
        /// empty box. Filling a real GL histogram is tracked as a follow-up.</summary>
        public bool HasHistogramData
        {
            get => _hasHistogramData;
            private set => SetProperty(ref _hasHistogramData, value);
        }

        private bool _isStarting;
        public bool IsStarting
        {
            get => _isStarting;
            private set
            {
                if (SetProperty(ref _isStarting, value))
                {
                    (CapturePhotoCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
                    (PrimaryShutterCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
                    (StartBurstCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
                }
            }
        }

        private bool _isCapturing;
        public bool IsCapturing
        {
            get => _isCapturing;
            private set
            {
                if (SetProperty(ref _isCapturing, value))
                {
                    (CapturePhotoCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
                    (PrimaryShutterCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
                    (StartBurstCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
                }
            }
        }

        private bool _isBurstCapturing;
        public bool IsBurstCapturing
        {
            get => _isBurstCapturing;
            private set
            {
                if (SetProperty(ref _isBurstCapturing, value))
                {
                    (CapturePhotoCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
                    (PrimaryShutterCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
                    (StartBurstCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
                }
            }
        }

        private int _burstFrameCount = 6;
        public int BurstFrameCount
        {
            get => _burstFrameCount;
            set
            {
                int cap = Math.Clamp(_capabilities.MaxJpegBurstFrames, 1, MaxBurstFrameCap);
                SetProperty(ref _burstFrameCount, Math.Clamp(value, 1, cap));
            }
        }

        private bool _shutterFlashActive;
        public bool ShutterFlashActive
        {
            get => _shutterFlashActive;
            private set => SetProperty(ref _shutterFlashActive, value);
        }

        private string _statusMessage = string.Empty;
        public string StatusMessage
        {
            get => _statusMessage;
            private set => SetProperty(ref _statusMessage, value);
        }

        private string? _lastCapturedPhotoPath;
        public string? LastCapturedPhotoPath
        {
            get => _lastCapturedPhotoPath;
            private set
            {
                if (SetProperty(ref _lastCapturedPhotoPath, value))
                {
                    OnPropertyChanged(nameof(HasLastCapturedPhoto));
                    (OpenLastPhotoCommand as RelayCommand)?.NotifyCanExecuteChanged();
                }
            }
        }

        private WriteableBitmap? _lastCapturedThumbnail;
        public WriteableBitmap? LastCapturedThumbnail
        {
            get => _lastCapturedThumbnail;
            private set => SetProperty(ref _lastCapturedThumbnail, value);
        }

        public bool HasLastCapturedPhoto => !string.IsNullOrWhiteSpace(LastCapturedPhotoPath);

        private bool _isExpertMode;
        public bool IsExpertMode
        {
            get => _isExpertMode;
            set => SetProperty(ref _isExpertMode, value);
        }

        private bool _isRecipePanelOpen;
        public bool IsRecipePanelOpen
        {
            get => _isRecipePanelOpen;
            set
            {
                // Opening the drawer always shows its body again; the fold is a per-visit gesture,
                // not a sticky preference.
                if (SetProperty(ref _isRecipePanelOpen, value) && value) IsRecipePanelExpanded = true;
            }
        }

        private bool _isRecipePanelExpanded = true;

        /// <summary>Whether the recipe body below the single header is unfolded.</summary>
        public bool IsRecipePanelExpanded
        {
            get => _isRecipePanelExpanded;
            set => SetProperty(ref _isRecipePanelExpanded, value);
        }

        private bool _isCameraOptionsOpen;
        public bool IsCameraOptionsOpen
        {
            get => _isCameraOptionsOpen;
            set => SetProperty(ref _isCameraOptionsOpen, value);
        }

        private string _toastMessage = string.Empty;
        public string ToastMessage
        {
            get => _toastMessage;
            private set => SetProperty(ref _toastMessage, value);
        }

        private bool _isToastVisible;
        public bool IsToastVisible
        {
            get => _isToastVisible;
            private set => SetProperty(ref _isToastVisible, value);
        }

        private const int ToastVisibleMilliseconds = 2500;
        private int _toastGeneration;

        /// <summary>
        /// Shows a transient HUD toast (auto-hides after <see cref="ToastVisibleMilliseconds"/>).
        /// Used for capture errors and important messages now that the film/status caption under
        /// the shutter is gone. Safe to call from any thread.
        /// </summary>
        public void ShowToast(string? message)
        {
            if (string.IsNullOrWhiteSpace(message)) return;

            int generation = ++_toastGeneration;
            ApplyBurstStatus(() =>
            {
                ToastMessage = message;
                IsToastVisible = true;
            });
            _ = HideToastAfterDelayAsync(generation);
        }

        private async Task HideToastAfterDelayAsync(int generation)
        {
            try
            {
                await Task.Delay(ToastVisibleMilliseconds).ConfigureAwait(false);
            }
            catch
            {
                return;
            }

            ApplyBurstStatus(() =>
            {
                if (generation != Volatile.Read(ref _toastGeneration)) return;
                IsToastVisible = false;
            });
        }

        private void OpenAppSettings()
        {
            var main = MainViewModel.Instance;
            if (main == null) return;

            IsCameraOptionsOpen = false;
            void Open() => main.OpenPreferencesCommand.Execute(null);

            if (Dispatcher.UIThread.CheckAccess() || Application.Current?.ApplicationLifetime == null)
            {
                Open();
            }
            else
            {
                Dispatcher.UIThread.Post(Open);
            }
        }

        /// <summary>
        /// Opens the Library scoped to the camera capture folder (owned by
        /// <see cref="MainViewModel"/>). That command deactivates the camera (which stops the
        /// session) and shows the scoped Library; this VM only closes the options sheet and
        /// forwards the request on the UI thread.
        /// </summary>
        private void OpenGallery()
        {
            var main = MainViewModel.Instance;
            if (main == null) return;

            IsCameraOptionsOpen = false;
            void Open() => main.OpenCameraGalleryCommand.Execute(null);

            if (Dispatcher.UIThread.CheckAccess() || Application.Current?.ApplicationLifetime == null)
            {
                Open();
            }
            else
            {
                Dispatcher.UIThread.Post(Open);
            }
        }

        private void SetPhotoMode()
        {
            if (IsRecordingVideo) return;
            IsVideoMode = false;
        }

        private void SetVideoMode()
        {
            if (IsRecordingVideo) return;
            IsVideoMode = true;
        }

        private bool _showGrid = true;
        public bool ShowGrid
        {
            get => _gridMode != FrameGridMode.Off;
            set
            {
                _showGrid = value;
                GridMode = value ? FrameGridMode.RuleOfThirds : FrameGridMode.Off;
                OnPropertyChanged();
            }
        }

        private FrameGridMode _gridMode = FrameGridMode.RuleOfThirds;
        public FrameGridMode GridMode
        {
            get => _gridMode;
            set
            {
                if (SetProperty(ref _gridMode, value))
                {
                    _showGrid = value != FrameGridMode.Off;
                    OnPropertyChanged(nameof(ShowGrid));
                    OnPropertyChanged(nameof(ShowGridThirds));
                    OnPropertyChanged(nameof(ShowGridGolden));
                    OnPropertyChanged(nameof(ShowGridCrosshair));
                    OnPropertyChanged(nameof(ShowGridDiagonal));
                    OnPropertyChanged(nameof(GridBadgeText));
                }
            }
        }
        public bool ShowGridThirds => _gridMode == FrameGridMode.RuleOfThirds;
        public bool ShowGridGolden => _gridMode == FrameGridMode.GoldenRatio;
        public bool ShowGridCrosshair => _gridMode == FrameGridMode.Crosshair;
        public bool ShowGridDiagonal => _gridMode == FrameGridMode.Diagonal;
        public string GridBadgeText => _gridMode switch
        {
            FrameGridMode.RuleOfThirds => "3x3",
            FrameGridMode.GoldenRatio => "PHI",
            FrameGridMode.Crosshair => "CROSS",
            FrameGridMode.Diagonal => "DIAG",
            _ => "GRID"
        };

        private bool _showLevel = true;
        public bool ShowLevel
        {
            get => _showLevel;
            set => SetProperty(ref _showLevel, value);
        }

        // ---- Batch 1 shooting settings (persisted; encode/geometry/preview only) ----

        private bool _showHistogram;
        public bool ShowHistogram
        {
            get => _showHistogram;
            set
            {
                if (SetProperty(ref _showHistogram, value))
                {
                    PersistCameraSettings(camera => camera.ShowHistogram = value);
                }
            }
        }

        private int _selfTimerSeconds;
        public int SelfTimerSeconds
        {
            get => _selfTimerSeconds;
            set
            {
                int norm = CameraSelfTimer.NormalizeSeconds(value);
                if (SetProperty(ref _selfTimerSeconds, norm))
                {
                    PersistCameraSettings(camera => camera.SelfTimerSeconds = norm);
                    OnPropertyChanged(nameof(SelfTimerLabel));
                }
            }
        }
        public string SelfTimerLabel => _selfTimerSeconds <= 0
            ? Localization.LocalizationManager.Tr("CamOptionsOff")
            : $"{_selfTimerSeconds}s";

        private string _jpegQuality = "High";
        public string JpegQuality
        {
            get => _jpegQuality;
            set
            {
                string norm = CameraJpegQuality.Normalize(value);
                if (!string.Equals(_jpegQuality, norm, StringComparison.Ordinal))
                {
                    _jpegQuality = norm;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(JpegQualityLabel));
                    PersistCameraSettings(camera => camera.JpegQuality = norm);
                }
            }
        }
        public string JpegQualityLabel => _jpegQuality switch
        {
            "Medium" => Localization.LocalizationManager.Tr("CamJpegMedium"),
            "Low" => Localization.LocalizationManager.Tr("CamJpegLow"),
            _ => Localization.LocalizationManager.Tr("CamJpegHigh")
        };

        // Aspect ratio: geometry only. Crops the preview framing and the graded still/burst JPEG
        // (centre crop after orientation); the DNG/RAW path stays full-frame. 4:3 is the native
        // still frame and the zero-change default.
        private string _aspectRatio = CameraAspectRatio.Standard43;
        public string AspectRatio
        {
            get => _aspectRatio;
            set
            {
                string norm = CameraAspectRatio.Normalize(value);
                if (!string.Equals(_aspectRatio, norm, StringComparison.Ordinal))
                {
                    _aspectRatio = norm;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(IsAspectCropped));
                    PersistCameraSettings(camera => camera.AspectRatio = norm);
                    ApplyAspectRatioToViewfinderHost();
                }
            }
        }
        public string AspectRatioLabel => _aspectRatio;
        public bool IsAspectCropped => !CameraAspectRatio.IsDefault(_aspectRatio);

        private bool _mirrorFrontCapture;
        public bool MirrorFrontCapture
        {
            get => _mirrorFrontCapture;
            set
            {
                if (SetProperty(ref _mirrorFrontCapture, value))
                {
                    PersistCameraSettings(camera => camera.MirrorFrontCapture = value);
                }
            }
        }

        private bool _shutterSound = true;
        public bool ShutterSound
        {
            get => _shutterSound;
            set
            {
                if (SetProperty(ref _shutterSound, value))
                {
                    _hwSettings.ShutterSound = value;
                    PersistCameraSettings(camera => camera.ShutterSound = value);
                    PushHardwareSettings();
                }
            }
        }

        private bool _volumeButtonShutter;
        public bool VolumeButtonShutter
        {
            get => _volumeButtonShutter;
            set
            {
                if (SetProperty(ref _volumeButtonShutter, value))
                {
                    PersistCameraSettings(camera => camera.VolumeButtonShutter = value);
                }
            }
        }
        /// <summary>Volume-button shutter is mapped from the Android activity; hidden on iOS.</summary>
        public bool SupportsVolumeButtonShutter => OperatingSystem.IsAndroid();

        private CancellationTokenSource? _selfTimerCts;
        private bool _isSelfTimerActive;
        public bool IsSelfTimerActive
        {
            get => _isSelfTimerActive;
            private set
            {
                if (SetProperty(ref _isSelfTimerActive, value))
                {
                    (PrimaryShutterCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
                }
            }
        }

        private int _selfTimerRemainingSeconds;
        public int SelfTimerRemainingSeconds
        {
            get => _selfTimerRemainingSeconds;
            private set => SetProperty(ref _selfTimerRemainingSeconds, value);
        }

        public bool IsWbPresetAuto => IsAutoWhiteBalance;
        public bool IsWbPresetDaylight => IsWbPresetNamed("Daylight");
        public bool IsWbPresetCloudy => IsWbPresetNamed("Cloudy");
        public bool IsWbPresetShade => IsWbPresetNamed("Shade");
        public bool IsWbPresetTungsten => IsWbPresetNamed("Tungsten");
        public bool IsWbPresetFluorescent => IsWbPresetNamed("Fluorescent");

        private bool IsWbPresetNamed(string preset) =>
            !IsAutoWhiteBalance &&
            string.Equals(CameraWhiteBalancePresets.MatchKelvin(TemperatureKelvin), preset, StringComparison.Ordinal);

        private void NotifyWhiteBalancePresetFlags()
        {
            OnPropertyChanged(nameof(IsWbPresetAuto));
            OnPropertyChanged(nameof(IsWbPresetDaylight));
            OnPropertyChanged(nameof(IsWbPresetCloudy));
            OnPropertyChanged(nameof(IsWbPresetShade));
            OnPropertyChanged(nameof(IsWbPresetTungsten));
            OnPropertyChanged(nameof(IsWbPresetFluorescent));
        }

        private void SetWhiteBalancePreset(string preset)
        {
            if (CameraWhiteBalancePresets.IsAuto(preset))
            {
                IsAutoWhiteBalance = true;
                PersistCameraSettings(camera => camera.WhiteBalanceAuto = true);
            }
            else
            {
                float kelvin = CameraWhiteBalancePresets.KelvinFor(preset);
                IsAutoWhiteBalance = false;
                TemperatureKelvin = kelvin;
                PersistCameraSettings(camera =>
                {
                    camera.WhiteBalanceAuto = false;
                    camera.WhiteBalanceKelvin = kelvin;
                });
            }
            NotifyWhiteBalancePresetFlags();
        }

        private bool IsFrontLensActive()
        {
            var selected = Lenses.FirstOrDefault(l => l.IsSelected);
            if (selected != null) return selected.IsFront;
            return Lenses.FirstOrDefault(l =>
                string.Equals(l.Id, _capabilities.ActiveLensId, StringComparison.Ordinal))?.IsFront ?? false;
        }

        /// <summary>
        /// Persisted preview quality level (see <see cref="CameraSettings.PreviewQualities"/>).
        /// Preview only: Android tightens the Camera2 preview stream and CPU platforms decimate the
        /// graded frame. Stills, RAW and burst capture are never affected by this value.
        /// </summary>
        public string PreviewQuality
        {
            get => CameraSettings.NormalizePreviewQuality(_hwSettings.PreviewQuality);
            set
            {
                string norm = CameraSettings.NormalizePreviewQuality(value);
                if (string.Equals(_hwSettings.PreviewQuality, norm, StringComparison.Ordinal)) return;

                _hwSettings.PreviewQuality = norm;
                OnPropertyChanged();
                OnPropertyChanged(nameof(PreviewQualityLabel));
                OnPropertyChanged(nameof(PreviewQualityIndex));
                OnPropertyChanged(nameof(IsPreviewQualityCustom));
                PersistCameraSettings(camera => camera.PreviewQuality = norm);
                PushHardwareSettings();

                // The GPU viewfinder size comes from the Camera2 preview session, which cannot be
                // resized without reopening the camera; say so instead of silently ignoring it.
                // CPU preview frames are decimated by this view model and apply immediately.
                if (UseGpuViewfinder && _isRunning)
                {
                    string note = Localization.LocalizationManager.Tr("CamOptionsAppliesOnReopen");
                    StatusMessage = note;
                    ShowToast(note);
                }
            }
        }

        /// <summary>True when the sheet pill should render accent-filled (a non-default level).</summary>
        public bool IsPreviewQualityCustom => !string.Equals(PreviewQuality, "Auto", StringComparison.Ordinal);

        public string PreviewQualityLabel => PreviewQuality switch
        {
            "High" => Localization.LocalizationManager.Tr("CamQualityHigh"),
            "Balanced" => Localization.LocalizationManager.Tr("CamQualityBalanced"),
            "Performance" => Localization.LocalizationManager.Tr("CamQualityPerformance"),
            _ => Localization.LocalizationManager.Tr("CamQualityAuto")
        };

        public int PreviewQualityIndex
        {
            get
            {
                for (int i = 0; i < CameraSettings.PreviewQualities.Count; i++)
                {
                    if (string.Equals(CameraSettings.PreviewQualities[i], PreviewQuality, StringComparison.OrdinalIgnoreCase))
                    {
                        return i;
                    }
                }
                return 0;
            }
        }

        private void CyclePreviewQuality()
        {
            int idx = PreviewQualityIndex;
            PreviewQuality = CameraSettings.PreviewQualities[(idx + 1) % CameraSettings.PreviewQualities.Count];
        }

        private void CycleSelfTimer()
        {
            int current = _selfTimerSeconds;
            int idx = 0;
            for (int i = 0; i < CameraSelfTimer.Delays.Count; i++)
            {
                if (CameraSelfTimer.Delays[i] == current) { idx = i; break; }
            }
            SelfTimerSeconds = CameraSelfTimer.Delays[(idx + 1) % CameraSelfTimer.Delays.Count];
        }

        private void CycleJpegQuality()
        {
            int idx = 0;
            for (int i = 0; i < CameraJpegQuality.Qualities.Count; i++)
            {
                if (string.Equals(CameraJpegQuality.Qualities[i], _jpegQuality, StringComparison.OrdinalIgnoreCase))
                {
                    idx = i;
                    break;
                }
            }
            JpegQuality = CameraJpegQuality.Qualities[(idx + 1) % CameraJpegQuality.Qualities.Count];
        }

        private void CycleAspectRatio()
        {
            int idx = 0;
            for (int i = 0; i < CameraAspectRatio.Choices.Count; i++)
            {
                if (string.Equals(CameraAspectRatio.Choices[i], _aspectRatio, StringComparison.Ordinal))
                {
                    idx = i;
                    break;
                }
            }
            AspectRatio = CameraAspectRatio.Choices[(idx + 1) % CameraAspectRatio.Choices.Count];
        }

        private void CloseCamera()
        {
            IsCameraOptionsOpen = false;
            CancelSelfTimer();
            _settingsService?.FlushPendingSave();
            _closeCameraCallback?.Invoke();
        }

        /// <summary>Android volume-key entry point. Returns true when the key was consumed.</summary>
        public bool TryCaptureFromVolumeKey()
        {
            bool busy = IsCapturing || IsStarting || IsBurstCapturing;
            if (!CameraVolumeShutterPlanner.ShouldCapture(
                    _volumeButtonShutter, _isRunning && _cameraService != null, IsVideoMode, busy))
            {
                return false;
            }
            _ = ExecutePrimaryShutterAsync();
            return true;
        }

        private void CancelSelfTimer()
        {
            try { _selfTimerCts?.Cancel(); } catch (ObjectDisposedException) { }
            IsSelfTimerActive = false;
            SelfTimerRemainingSeconds = 0;
        }

        /// <summary>
        /// Counts down in whole seconds, then captures. A second shutter press (or back) cancels the
        /// pending capture. Runs on the UI thread; the 1 s ticks stay cancellable.
        /// </summary>
        private async Task RunSelfTimerThenCaptureAsync(int seconds)
        {
            _selfTimerCts?.Dispose();
            _selfTimerCts = new CancellationTokenSource();
            var token = _selfTimerCts.Token;
            IsSelfTimerActive = true;
            try
            {
                for (int remaining = seconds; remaining > 0; remaining--)
                {
                    SelfTimerRemainingSeconds = remaining;
                    await Task.Delay(1000, token);
                }
            }
            catch (OperationCanceledException)
            {
                IsSelfTimerActive = false;
                SelfTimerRemainingSeconds = 0;
                return;
            }

            IsSelfTimerActive = false;
            SelfTimerRemainingSeconds = 0;
            if (!token.IsCancellationRequested)
            {
                await CapturePhotoAsync(deferProcessing: true);
            }
        }

        /// <summary>
        /// True when the platform can stabilize the preview and JPEG burst requests. RAW output is
        /// never stabilized; iOS reports false because its burst comes from the photo output.
        /// </summary>
        public bool SupportsStabilization => _capabilities.SupportsStabilization;

        /// <summary>Video recording matrix advertised by the current camera session (null before it opens).</summary>
        public CameraVideoCapabilities? CurrentVideoCapabilities => _videoCapabilities;

        /// <summary>True once the current session reported a usable video recorder.</summary>
        public bool HasVideoRecordingSupport => _videoCapabilities?.IsSupported == true;

        private CameraVideoCapabilities? _videoCapabilities;

        /// <summary>Apply hardware video stabilization to the preview / still / burst JPEG requests.</summary>
        public bool StabilizeBurst
        {
            get => _hwSettings.StabilizeBurst;
            set
            {
                if (_hwSettings.StabilizeBurst == value) return;
                _hwSettings.StabilizeBurst = value;
                OnPropertyChanged();
                PersistCameraSettings(camera => camera.StabilizeBurst = value);
                PushHardwareSettings();
            }
        }

        /// <summary>
        /// Writes one persisted camera default and saves settings.json. A host without a settings
        /// service (tests, embedded callers) keeps the in-session value only.
        /// </summary>
        private void PersistCameraSettings(Action<CameraSettings> apply)
        {
            var settings = _settingsService?.Settings;
            if (settings?.Camera == null) return;

            try
            {
                apply(settings.Camera);
                _settingsService!.SaveDebounced();
            }
            catch
            {
                // Persistence is best-effort; the live session keeps the new value.
            }
        }

        /// <summary>
        /// Writes the complete camera look (engine and look fields) through
        /// <see cref="PersistCameraSettings"/> whenever a look control changes, and once after a
        /// validated restore so rejected catalogue ids are written back as null.
        /// </summary>
        private void PersistCameraLook()
        {
            PersistCameraSettings(camera =>
            {
                camera.RenderingEngine = RenderingEngine.ToString();
                camera.FotufilmStock = _recipe.FotufilmStock;
                camera.FotufilmDocument = _recipe.FotufilmDocument;
                camera.SpektrafilmFilm = _recipe.SpektrafilmFilm;
                camera.SpektrafilmPaper = _recipe.SpektrafilmPaper;
                camera.SpektrafilmOptions = _recipe.SpektrafilmOptions;
                camera.FilmProfile = _recipe.FilmProfile.ToString();
                camera.CustomLutId = _recipe.CustomLutId;
                camera.LutStrength = _recipe.LutStrength;
                camera.DynamicRange = (int)_recipe.DynamicRange;
                camera.WbShiftR = _recipe.WbShiftRed;
                camera.WbShiftB = _recipe.WbShiftBlue;
                camera.Tint = _recipe.Tint;
                // Under Auto WB the recipe kelvin is not what the camera meters with:
                // persisting it would overwrite the user's manual Kelvin with a stale value.
                if (!IsAutoWhiteBalance)
                {
                    camera.WhiteBalanceKelvin = _recipe.TemperatureKelvin;
                }
            });
        }

        /// <summary>Set by the camera view from its own bounds (width &gt; height * 1.15) so the HUD can
        /// switch to its rotate-layout landscape arrangement. Purely a presentation flag; no camera
        /// behaviour depends on it.</summary>
        private bool _isLandscapeLayout;
        public bool IsLandscapeLayout
        {
            get => _isLandscapeLayout;
            set
            {
                if (SetProperty(ref _isLandscapeLayout, value))
                {
                    OnPropertyChanged(nameof(IsPortraitLayout));
                    OnPropertyChanged(nameof(LutItemWidth));
                }
            }
        }

        public bool IsPortraitLayout => !_isLandscapeLayout;

        /// <summary>Width of a film-simulation chip while it is counter-rotated in the landscape rail;
        /// NaN keeps the natural width in portrait. Titles wrap inside the landscape limit.</summary>
        public double LutItemWidth => CameraHudLayout.ComputeLutItemWidth(_isLandscapeLayout);

        private double _levelAngleDegrees;
        public double LevelAngleDegrees
        {
            get => _levelAngleDegrees;
            private set
            {
                if (SetProperty(ref _levelAngleDegrees, value))
                {
                    OnPropertyChanged(nameof(IsLevelAligned));
                    OnPropertyChanged(nameof(LevelText));
                    OnPropertyChanged(nameof(LevelLineOffsetY));
                }
            }
        }
        public bool IsLevelAligned => Math.Abs(_levelAngleDegrees) <= 1.2;
        public string LevelText => $"{_levelAngleDegrees:+0.0;-0.0;0.0}°";
        public double LevelLineOffsetY => Math.Clamp(_levelAngleDegrees * 0.6, -12.0, 12.0);

        private int _pendingCaptureCount;
        public int PendingCaptureCount
        {
            get => _pendingCaptureCount;
            private set => SetProperty(ref _pendingCaptureCount, value);
        }
        public bool HasPendingCaptureJobs => _pendingCaptureCount > 0;
        public string QueueStatusBadge => $"Q:{_pendingCaptureCount}";

        private RawBurstStackMode _rawBurstMode = RawBurstStackMode.Off;
        public RawBurstStackMode RawBurstMode
        {
            get => _rawBurstMode;
            set
            {
                if (SetProperty(ref _rawBurstMode, value))
                {
                    OnPropertyChanged(nameof(IsBurstStackEnabled));
                    OnPropertyChanged(nameof(RawBurstBadgeText));
                }
            }
        }
        public bool IsBurstStackEnabled => _rawBurstMode != RawBurstStackMode.Off;
        public string RawBurstBadgeText => _rawBurstMode switch
        {
            RawBurstStackMode.Stack4x => "HDR4x",
            RawBurstStackMode.SuperRes2x => "SR2x",
            _ => "1x"
        };

        private bool _captureUltraHdr;
        public bool CaptureUltraHdr
        {
            get => _captureUltraHdr;
            set
            {
                if (SetProperty(ref _captureUltraHdr, value))
                {
                    OnPropertyChanged(nameof(FormatBadgeText));
                }
            }
        }

        private bool _isVideoMode;
        public bool IsVideoMode
        {
            get => _isVideoMode;
            set
            {
                if (SetProperty(ref _isVideoMode, value))
                {
                    OnPropertyChanged(nameof(IsPhotoMode));
                    (PrimaryShutterCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
                }
            }
        }
        public bool IsPhotoMode => !_isVideoMode;

        private bool _isRecordingVideo;
        public bool IsRecordingVideo
        {
            get => _isRecordingVideo;
            private set
            {
                if (SetProperty(ref _isRecordingVideo, value))
                {
                    // The Photo | Video selector must be locked for the whole clip.
                    (ToggleVideoModeCommand as RelayCommand)?.NotifyCanExecuteChanged();
                    (SetPhotoModeCommand as RelayCommand)?.NotifyCanExecuteChanged();
                    (SetVideoModeCommand as RelayCommand)?.NotifyCanExecuteChanged();
                }
            }
        }

        private bool _recordAudioEnabled = true;
        public bool RecordAudioEnabled
        {
            get => _recordAudioEnabled;
            set => SetProperty(ref _recordAudioEnabled, value);
        }

        private string _recordingDurationText = "00:00";
        public string RecordingDurationText
        {
            get => _recordingDurationText;
            private set => SetProperty(ref _recordingDurationText, value);
        }

        // Hardware capabilities
        public bool SupportsManualIso => _capabilities.SupportsManualIso;
        public int MinIso => Math.Max(25, _capabilities.MinIso);
        public int MaxIso => Math.Max(MinIso + 50, _capabilities.MaxIso);
        public bool SupportsManualShutter => _capabilities.SupportsManualShutter;
        public bool SupportsVariableAperture => _capabilities.SupportsVariableAperture;
        public bool SupportsExposureCompensation => _capabilities.SupportsExposureCompensation;
        public float MinEvBias => _capabilities.MinEvBias;
        public float MaxEvBias => Math.Max(MinEvBias + 0.5f, _capabilities.MaxEvBias);
        public bool SupportsManualWhiteBalance => _capabilities.SupportsManualWhiteBalance;
        public bool SupportsManualFocus => _capabilities.SupportsManualFocus;
        public float MaxFocusDiopters => Math.Max(1.0f, _capabilities.MinimumFocusDistanceDiopters);
        public bool SupportsRawCapture => _capabilities.SupportsRawCapture;
        public bool SupportsJpegBurst => _capabilities.SupportsJpegBurst;
        public bool SupportsFlash => _capabilities.SupportsFlash;
        public bool HasMultipleLenses => Lenses.Count > 1;
        public bool HasMultipleBackLenses => BackLenses.Count >= 2;
        public bool HasCanFlipCamera => Lenses.Any(l => l.IsFront) && Lenses.Any(l => !l.IsFront);

        public bool IsAutoFocus
        {
            get => _hwSettings.AutoFocus;
            set
            {
                if (_hwSettings.AutoFocus != value)
                {
                    _hwSettings.AutoFocus = value;
                    if (value) _isHyperfocalActive = false;
                    SaveFocusMemoryForActiveLens();
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(IsManualFocus));
                    OnPropertyChanged(nameof(IsHyperfocalActive));
                    OnPropertyChanged(nameof(FocusDisplayText));
                    PushHardwareSettings();
                }
            }
        }
        public bool IsManualFocus => !IsAutoFocus;

        private bool _isHyperfocalActive;
        public bool IsHyperfocalActive => _isHyperfocalActive && IsManualFocus;

        public float FocusDistanceDiopters
        {
            get => _hwSettings.FocusDistanceDiopters;
            set
            {
                float c = Math.Clamp(value, 0f, MaxFocusDiopters);
                if (MathF.Abs(_hwSettings.FocusDistanceDiopters - c) > 0.01f)
                {
                    _hwSettings.FocusDistanceDiopters = c;
                    _isHyperfocalActive = false;
                    SaveFocusMemoryForActiveLens();
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(IsHyperfocalActive));
                    OnPropertyChanged(nameof(FocusDisplayText));
                    if (!IsAutoFocus) PushHardwareSettings();
                }
            }
        }

        public string FocusDisplayText
        {
            get
            {
                if (IsAutoFocus) return "AF";
                if (_hwSettings.FocusDistanceDiopters <= 0.05f) return _isHyperfocalActive ? "HYP ∞" : "MF ∞";
                float meters = 1.0f / _hwSettings.FocusDistanceDiopters;
                string prefix = _isHyperfocalActive ? "HYP" : "MF";
                return meters >= 10f ? $"{prefix} ∞" : $"{prefix} {meters:0.0}m";
            }
        }

        // Expert camera settings
        public bool IsAutoExposure
        {
            get => _hwSettings.AutoExposure;
            set
            {
                if (_hwSettings.AutoExposure != value)
                {
                    _hwSettings.AutoExposure = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(IsManualExposure));
                    PushHardwareSettings();
                }
            }
        }
        public bool IsManualExposure => !IsAutoExposure;

        public int Iso
        {
            get => _hwSettings.Iso;
            set
            {
                int clamped = Math.Clamp(value, MinIso, MaxIso);
                if (_hwSettings.Iso != clamped)
                {
                    _hwSettings.Iso = clamped;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(IsoDisplayText));
                    if (!IsAutoExposure) PushHardwareSettings();
                }
            }
        }
        public string IsoDisplayText => IsAutoExposure ? "ISO AUTO" : $"ISO {Iso}";

        private int _shutterStopIndex = 6; // 1/125 default
        public int ShutterStopIndex
        {
            get => _shutterStopIndex;
            set
            {
                int maxIdx = Math.Max(0, AvailableShutterStops.Count - 1);
                int clamped = Math.Clamp(value, 0, maxIdx);
                if (SetProperty(ref _shutterStopIndex, clamped) && AvailableShutterStops.Count > 0)
                {
                    _hwSettings.ShutterSeconds = AvailableShutterStops[clamped].Seconds;
                    OnPropertyChanged(nameof(ShutterDisplayText));
                    if (!IsAutoExposure) PushHardwareSettings();
                }
            }
        }
        public int MaxShutterStopIndex => Math.Max(0, AvailableShutterStops.Count - 1);
        public string ShutterDisplayText => IsAutoExposure || AvailableShutterStops.Count == 0
            ? "SS AUTO"
            : AvailableShutterStops[Math.Clamp(_shutterStopIndex, 0, AvailableShutterStops.Count - 1)].Label;

        public float SelectedApertureFStop
        {
            get => _hwSettings.ApertureFStop;
            set
            {
                if (MathF.Abs(_hwSettings.ApertureFStop - value) > 0.02f)
                {
                    _hwSettings.ApertureFStop = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(ApertureDisplayText));
                    if (SupportsVariableAperture) PushHardwareSettings();
                }
            }
        }
        public string ApertureDisplayText => $"f/{_hwSettings.ApertureFStop:0.#}";

        public float ExposureCompensationEv
        {
            get => _hwSettings.ExposureCompensationEv;
            set
            {
                float c = Math.Clamp(value, MinEvBias, MaxEvBias);
                if (MathF.Abs(_hwSettings.ExposureCompensationEv - c) > 0.02f)
                {
                    _hwSettings.ExposureCompensationEv = c;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(EvDisplayText));
                    PushHardwareSettings();
                }
            }
        }
        public string EvDisplayText => $"{ExposureCompensationEv:+0.0;-0.0;0.0} EV";

        public bool IsAutoWhiteBalance
        {
            get => _hwSettings.AutoWhiteBalance;
            set
            {
                if (_hwSettings.AutoWhiteBalance != value)
                {
                    _hwSettings.AutoWhiteBalance = value;
                    OnPropertyChanged();
                    PushHardwareSettings();
                    NotifyWhiteBalancePresetFlags();
                }
            }
        }

        /// <summary>Three-way still-capture flash mode (Auto / On / Off).</summary>
        public CameraFlashMode FlashMode
        {
            get => _hwSettings.FlashMode;
            set
            {
                if (_hwSettings.FlashMode != value)
                {
                    _hwSettings.FlashMode = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(IsFlashOff));
                    OnPropertyChanged(nameof(IsFlashAuto));
                    OnPropertyChanged(nameof(IsFlashOn));
                    PersistCameraSettings(camera =>
                    {
                        camera.FlashMode = value.ToString();
                        camera.Flash = value == CameraFlashMode.On;
                    });
                    PushHardwareSettings();
                }
            }
        }

        public bool IsFlashOff => _hwSettings.FlashMode == CameraFlashMode.Off;
        public bool IsFlashAuto => _hwSettings.FlashMode == CameraFlashMode.Auto;
        public bool IsFlashOn => _hwSettings.FlashMode == CameraFlashMode.On;

        public bool CaptureRawDng
        {
            get => _hwSettings.CaptureRawDng;
            set
            {
                if (_hwSettings.CaptureRawDng != value)
                {
                    _hwSettings.CaptureRawDng = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(FormatBadgeText));
                }
            }
        }
        public string FormatBadgeText
        {
            get
            {
                string fmt = CaptureRawDng ? "DNG + JPG" : "JPG";
                return CaptureUltraHdr ? $"{fmt} • UHDR" : fmt;
            }
        }

        // Recipe Parameters applied live on viewfinder + capture
        public RenderingEngine RenderingEngine => _recipe.RenderingEngine;
        public bool IsFujifierEngine => _recipe.RenderingEngine == RenderingEngine.Fujifier;
        public bool IsFotufilmEngine => _recipe.RenderingEngine == RenderingEngine.Fotufilm;
        public bool IsSpektrafilmEngine => _recipe.RenderingEngine == RenderingEngine.Spektrafilm;

        /// <summary>
        /// The Fujifier look block in the recipe drawer. Every control in it (film simulation /
        /// LUT strength, dynamic range, WB shifts, tint, tone, effects, grain, monochrome) only
        /// feeds <see cref="RealTimeFilmPreviewRenderer"/>: the engine capture grading uses the
        /// engine's own cube and the DNG/RAW path writes ungraded sensor frames. It is hidden for
        /// both engine modes so a recipe reset can never reapply an invisible Fujifier look.
        /// </summary>
        public bool ShowsFujifierLookControls => IsFujifierEngine;

        public string? FotufilmStock => _recipe.FotufilmStock;
        public FilmProfileId FilmProfile => _recipe.FilmProfile;
        public string ActiveFilmName => FindActiveFilmOption()?.DisplayName ?? "PROVIA / Standard";
        public string ActiveFilmShortTag => FindActiveFilmOption()?.ShortTag ?? "STD";
        public bool IsAcrosSelected => _recipe.FilmProfile == FilmProfileId.Acros;
        public bool HasSavedRecipes => SavedRecipes.Count > 0;

        private EditorFilmOption? FindActiveFilmOption()
        {
            if (_recipe.FilmProfile == FilmProfileId.CustomLut && !string.IsNullOrWhiteSpace(_recipe.CustomLutId))
            {
                var customOpt = FilmOptions.FirstOrDefault(o =>
                    o.IsSelectable && o.Id == FilmProfileId.CustomLut &&
                    string.Equals(o.CustomLutId, _recipe.CustomLutId, StringComparison.OrdinalIgnoreCase));
                if (customOpt != null) return customOpt;
            }
            return FilmOptions.FirstOrDefault(o => o.IsSelectable && o.Id == _recipe.FilmProfile);
        }

        public float LutStrength
        {
            get => _recipe.LutStrength;
            set
            {
                float c = Math.Clamp(value, 0f, 100f);
                if (MathF.Abs(_recipe.LutStrength - c) > 0.1f)
                {
                    _recipe.LutStrength = c;
                    OnPropertyChanged();
                    BakeRecipe();
                    PersistCameraLook();
                }
            }
        }

        public int DynamicRange
        {
            get => (int)_recipe.DynamicRange;
            set
            {
                DynamicRangeChoice norm = DynamicRangeChoices.FromStoredValue(value);
                if (_recipe.DynamicRange != norm || _recipe.GreyCardDynamicRange != null)
                {
                    _recipe.DynamicRange = norm;
                    _recipe.GreyCardDynamicRange = null;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(IsDr100));
                    OnPropertyChanged(nameof(IsDr200));
                    OnPropertyChanged(nameof(IsDr400));
                    BakeRecipe();
                    PersistCameraLook();
                }
            }
        }
        public bool IsDr100 => _recipe.DynamicRange == DynamicRangeChoice.Dr100;
        public bool IsDr200 => _recipe.DynamicRange == DynamicRangeChoice.Dr200;
        public bool IsDr400 => _recipe.DynamicRange == DynamicRangeChoice.Dr400;

        public float TemperatureKelvin
        {
            get => _recipe.TemperatureKelvin;
            set
            {
                float c = Math.Clamp(value, 2500f, 9500f);
                if (MathF.Abs(_recipe.TemperatureKelvin - c) > 5f)
                {
                    _recipe.WhiteBalance = MathF.Abs(c - 5500f) > 50f ? WhiteBalancePreset.Custom : WhiteBalancePreset.AsShot;
                    _recipe.TemperatureKelvin = c;
                    _hwSettings.WhiteBalanceKelvin = c;
                    OnPropertyChanged();
                    BakeRecipe();
                    PushHardwareSettings();
                    PersistCameraLook();
                    NotifyWhiteBalancePresetFlags();
                }
            }
        }

        public float Tint
        {
            get => _recipe.Tint;
            set
            {
                float c = Math.Clamp(value, -100f, 100f);
                if (MathF.Abs(_recipe.Tint - c) > 0.1f)
                {
                    _recipe.Tint = c;
                    OnPropertyChanged();
                    BakeRecipe();
                    PersistCameraLook();
                }
            }
        }

        public float FlashEffect
        {
            get => _recipe.Flash;
            set
            {
                float c = Math.Clamp(value, 0f, 100f);
                if (MathF.Abs(_recipe.Flash - c) > 0.1f)
                {
                    _recipe.Flash = c;
                    OnPropertyChanged();
                    BakeRecipe();
                }
            }
        }

        public float SoftLight
        {
            get => _recipe.SoftLight;
            set
            {
                float c = Math.Clamp(value, 0f, 100f);
                if (MathF.Abs(_recipe.SoftLight - c) > 0.1f)
                {
                    _recipe.SoftLight = c;
                    OnPropertyChanged();
                    BakeRecipe();
                }
            }
        }

        public float SrgbSharpness
        {
            get => _recipe.SrgbSharpness;
            set
            {
                float c = Math.Clamp(value, -100f, 100f);
                if (MathF.Abs(_recipe.SrgbSharpness - c) > 0.1f)
                {
                    _recipe.SrgbSharpness = c;
                    OnPropertyChanged();
                    BakeRecipe();
                }
            }
        }

        public int WbShiftRed
        {
            get => _recipe.WbShiftRed;
            set
            {
                int c = Math.Clamp(value, -9, 9);
                if (_recipe.WbShiftRed != c)
                {
                    _recipe.WbShiftRed = c;
                    OnPropertyChanged();
                    BakeRecipe();
                    PersistCameraLook();
                }
            }
        }

        public int WbShiftBlue
        {
            get => _recipe.WbShiftBlue;
            set
            {
                int c = Math.Clamp(value, -9, 9);
                if (_recipe.WbShiftBlue != c)
                {
                    _recipe.WbShiftBlue = c;
                    OnPropertyChanged();
                    BakeRecipe();
                    PersistCameraLook();
                }
            }
        }

        public float Highlights
        {
            get => _recipe.Highlights;
            set
            {
                float c = Math.Clamp(value, -100f, 100f);
                if (MathF.Abs(_recipe.Highlights - c) > 0.1f)
                {
                    _recipe.Highlights = c;
                    OnPropertyChanged();
                    BakeRecipe();
                }
            }
        }

        public float Shadows
        {
            get => _recipe.Shadows;
            set
            {
                float c = Math.Clamp(value, -100f, 100f);
                if (MathF.Abs(_recipe.Shadows - c) > 0.1f)
                {
                    _recipe.Shadows = c;
                    OnPropertyChanged();
                    BakeRecipe();
                }
            }
        }

        public float Contrast
        {
            get => _recipe.Contrast;
            set
            {
                float c = Math.Clamp(value, -100f, 100f);
                if (MathF.Abs(_recipe.Contrast - c) > 0.1f)
                {
                    _recipe.Contrast = c;
                    OnPropertyChanged();
                    BakeRecipe();
                }
            }
        }

        public float Saturation
        {
            get => _recipe.Saturation;
            set
            {
                float c = Math.Clamp(value, -100f, 100f);
                if (MathF.Abs(_recipe.Saturation - c) > 0.1f)
                {
                    _recipe.Saturation = c;
                    OnPropertyChanged();
                    BakeRecipe();
                }
            }
        }

        public float HighlightDiffusion
        {
            get => _recipe.HighlightDiffusion;
            set
            {
                float c = Math.Clamp(value, 0f, 100f);
                if (MathF.Abs(_recipe.HighlightDiffusion - c) > 0.1f)
                {
                    _recipe.HighlightDiffusion = c;
                    OnPropertyChanged();
                    BakeRecipe();
                }
            }
        }

        public float Halation
        {
            get => _recipe.Halation;
            set
            {
                float c = Math.Clamp(value, 0f, 100f);
                if (MathF.Abs(_recipe.Halation - c) > 0.1f)
                {
                    _recipe.Halation = c;
                    OnPropertyChanged();
                    BakeRecipe();
                }
            }
        }

        public float BleachBypass
        {
            get => _recipe.BleachBypass;
            set
            {
                float c = Math.Clamp(value, 0f, 100f);
                if (MathF.Abs(_recipe.BleachBypass - c) > 0.1f)
                {
                    _recipe.BleachBypass = c;
                    OnPropertyChanged();
                    BakeRecipe();
                }
            }
        }

        public float Fade
        {
            get => _recipe.Fade;
            set
            {
                float c = Math.Clamp(value, 0f, 100f);
                if (MathF.Abs(_recipe.Fade - c) > 0.1f)
                {
                    _recipe.Fade = c;
                    OnPropertyChanged();
                    BakeRecipe();
                }
            }
        }

        public EffectStrength Grain
        {
            get => _recipe.Grain;
            set
            {
                if (_recipe.Grain != value)
                {
                    _recipe.Grain = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(IsGrainOff));
                    OnPropertyChanged(nameof(IsGrainWeak));
                    OnPropertyChanged(nameof(IsGrainStrong));
                    SyncGpuPreviewShader();
                }
            }
        }
        public bool IsGrainOff => Grain == EffectStrength.Off;
        public bool IsGrainWeak => Grain == EffectStrength.Weak;
        public bool IsGrainStrong => Grain == EffectStrength.Strong;

        public GrainSizeOption GrainSize
        {
            get => _recipe.GrainSize;
            set
            {
                if (_recipe.GrainSize != value)
                {
                    _recipe.GrainSize = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(IsGrainSizeSmall));
                    OnPropertyChanged(nameof(IsGrainSizeLarge));
                }
            }
        }
        public bool IsGrainSizeSmall => GrainSize == GrainSizeOption.Small;
        public bool IsGrainSizeLarge => GrainSize == GrainSizeOption.Large;

        public MonoColorFilter MonoFilter
        {
            get => _recipe.MonoFilter;
            set
            {
                if (_recipe.MonoFilter != value)
                {
                    _recipe.MonoFilter = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(IsMonoNone));
                    OnPropertyChanged(nameof(IsMonoYellow));
                    OnPropertyChanged(nameof(IsMonoRed));
                    OnPropertyChanged(nameof(IsMonoGreen));
                    BakeRecipe();
                }
            }
        }
        public bool IsMonoNone => MonoFilter == MonoColorFilter.None;
        public bool IsMonoYellow => MonoFilter == MonoColorFilter.Yellow;
        public bool IsMonoRed => MonoFilter == MonoColorFilter.Red;
        public bool IsMonoGreen => MonoFilter == MonoColorFilter.Green;

        public async Task StartCameraSessionAsync()
        {
            _sessionWanted = true;
            CancelSessionRecovery();

            await _sessionGate.WaitAsync();
            try
            {
                if (_isRunning) return;
                _isRunning = true;
                _sessionDefaultsApplied = false;
                // A fresh session has no zoom written yet, so the first pinch always sends.
                Volatile.Write(ref _lastSentZoom, float.NaN);
                Interlocked.Exchange(ref _zoomFlushPending, 0);
                IsStarting = true;
                ViewfinderBitmap = null;
                ResetHistogramOverlay();
                StatusMessage = "Starting film camera...";

                LoadSavedRecipes();

                _sessionCts?.Cancel();
                _sessionCts?.Dispose();
                _sessionCts = new CancellationTokenSource();

                try
                {
                    bool opened = await OpenSessionAsync(applyPersistedDefaults: true, _sessionCts.Token);
                    if (!opened)
                    {
                        // Do not keep believing the session is running after a failed initial open:
                        // the _isRunning guard would otherwise ignore a retry in the same session.
                        // Recovery paths keep the flag set on purpose so they can retry.
                        _isRunning = false;
                    }
                }
                finally
                {
                    IsStarting = false;
                }
            }
            finally
            {
                _sessionGate.Release();
            }
        }

        /// <summary>
        /// Opens the platform camera for the current session. Shared by the first open
        /// (<paramref name="applyPersistedDefaults"/> = true, which seeds the persisted defaults)
        /// and by pause/resume or session-lost recovery (false, so in-session user adjustments are
        /// never overwritten). Returns true when the platform reported a usable camera.
        /// </summary>
        private async Task<bool> OpenSessionAsync(bool applyPersistedDefaults, CancellationToken ct)
        {
            if (applyPersistedDefaults)
            {
                ApplyPersistedCameraDefaults();
            }

            _cameraService ??= MobileCameraServiceRegistry.CreateService();
            AttachCameraEvents(_cameraService);
            if (_viewfinderHost != null)
            {
                _cameraService.SetViewfinderHost(_viewfinderHost);
            }

            // The platform reads PreviewQuality / StabilizeBurst while it builds the first capture
            // session, so the settings have to be pushed before StartAsync.
            PushHardwareSettings();

            try
            {
                var caps = await _cameraService.StartAsync(_hwSettings.LensId, ct);
                if (!_isRunning || !_sessionWanted)
                {
                    try { await _cameraService.StopAsync(); } catch { }
                    return false;
                }

                void ApplyStartedState()
                {
                    ApplyCapabilities(caps);
                    PushHardwareSettings();
                    SyncGpuPreviewShader();
                    StatusMessage = caps.IsAvailable
                        ? $"{ActiveFilmName} ready"
                        : "Native camera requires Android or iPhone hardware.";
                }

                ApplyBurstStatus(ApplyStartedState);
                if (!caps.IsAvailable)
                {
                    try { await _cameraService.StopAsync(); } catch { }
                    return false;
                }
                return true;
            }
            catch (OperationCanceledException)
            {
                ApplyBurstStatus(() => StatusMessage = "Camera cancelled.");
                try { await _cameraService.StopAsync(); } catch { }
                return false;
            }
            catch (Exception ex)
            {
                ApplyBurstStatus(() =>
                {
                    StatusMessage = $"Camera unavailable: {ex.Message}";
                    ShowToast(StatusMessage);
                });
                try { await _cameraService.StopAsync(); } catch { }
                return false;
            }
        }

        private void AttachCameraEvents(IMobileCameraService service)
        {
            service.PreviewFrameReceived -= OnCameraFrameReceived;
            service.CapabilitiesChanged -= OnCapabilitiesUpdated;
            service.LevelAngleChanged -= OnCameraLevelAngleChanged;
            service.SessionLost -= OnCameraSessionLost;
            service.PreviewGeometryChanged -= OnCameraPreviewGeometryChanged;
            service.PreviewFrameReceived += OnCameraFrameReceived;
            service.CapabilitiesChanged += OnCapabilitiesUpdated;
            service.LevelAngleChanged += OnCameraLevelAngleChanged;
            service.SessionLost += OnCameraSessionLost;
            service.PreviewGeometryChanged += OnCameraPreviewGeometryChanged;
        }

        private void DetachCameraEvents(IMobileCameraService service)
        {
            service.PreviewFrameReceived -= OnCameraFrameReceived;
            service.CapabilitiesChanged -= OnCapabilitiesUpdated;
            service.LevelAngleChanged -= OnCameraLevelAngleChanged;
            service.SessionLost -= OnCameraSessionLost;
            service.PreviewGeometryChanged -= OnCameraPreviewGeometryChanged;
        }

        /// <summary>
        /// Tells the running camera about a UI rotation. The service only re-reads the display
        /// rotation and restyles the preview composite; the capture session is never rebuilt.
        /// </summary>
        public void RefreshCameraOrientation()
        {
            var service = _cameraService;
            if (service == null) return;
            if (Dispatcher.UIThread.CheckAccess())
            {
                service.RefreshDisplayOrientation();
            }
            else
            {
                Dispatcher.UIThread.Post(() => service.RefreshDisplayOrientation());
            }
        }

        private void OnCameraPreviewGeometryChanged(int width, int height)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (width > 0 && height > 0)
                {
                    PreviewFrameWidth = width;
                    PreviewFrameHeight = height;
                }
            });
        }

        public async Task StopCameraSessionAsync()
        {
            // A pending self-timer capture must not fire after the session is gone.
            CancelSelfTimer();
            _settingsService?.FlushPendingSave();
            // Cleared before the gate so a disconnect observed while the user closes the camera
            // cannot start a recovery that would immediately reopen it.
            _sessionWanted = false;
            // The options sheet must not come back open the next time the long-lived VM's camera
            // is shown. Reset it on every stop (Back, mode switch, gallery, app navigation).
            ApplyBurstStatus(() => IsCameraOptionsOpen = false);
            Interlocked.Increment(ref _lifecycleGeneration);
            CancelSessionRecovery();

            await _sessionGate.WaitAsync();
            try
            {
                _isRunning = false;
                Volatile.Write(ref _lastSentZoom, float.NaN);
                if (IsRecordingVideo)
                {
                    try { await StopVideoRecordingInternalAsync(); } catch { }
                }
                try { _sessionCts?.Cancel(); } catch { }

                if (_cameraService != null)
                {
                    DetachCameraEvents(_cameraService);
                    try { await _cameraService.StopAsync(); } catch { }
                }
                ApplyBurstStatus(() => ViewfinderBitmap = null);
            }
            finally
            {
                _sessionGate.Release();
            }
        }

        /// <summary>
        /// App pause (background, screen lock, another activity taking over): releases the platform
        /// camera so the OS can reclaim it, but keeps <see cref="_sessionWanted"/> and the service
        /// instance plus its subscriptions so <see cref="HandleAppResumedAsync"/> can reopen in place.
        /// </summary>
        public async Task HandleAppPausedAsync()
        {
            // Backgrounding the app also cancels a pending self-timer capture.
            CancelSelfTimer();
            _settingsService?.FlushPendingSave();
            _catalogService.FlushSave();
            int generation = Interlocked.Increment(ref _lifecycleGeneration);
            CancelSessionRecovery();

            await _sessionGate.WaitAsync();
            try
            {
                // A resume arrived while this pause was queued behind an in-flight open (for example
                // the camera-permission dialog closing): the app is in the foreground again, so the
                // pause is stale and must not leave the session stopped.
                if (Volatile.Read(ref _lifecycleGeneration) != generation) return;
                if (!_isRunning) return;
                _isRunning = false;

                if (IsRecordingVideo)
                {
                    try { await StopVideoRecordingInternalAsync(); } catch { }
                }
                try { _sessionCts?.Cancel(); } catch { }

                if (_cameraService != null)
                {
                    try { await _cameraService.StopAsync(); } catch { }
                }

                ApplyBurstStatus(() =>
                {
                    ViewfinderBitmap = null;
                    StatusMessage = Localization.LocalizationManager.Tr("CamSessionPaused");
                });
            }
            finally
            {
                _sessionGate.Release();
            }
        }

        /// <summary>
        /// App resume: reopens the camera for the still-wanted session and re-applies the in-session
        /// lens/zoom/hardware settings. Guarded by the session gate plus a reentrancy flag so a burst
        /// of pause/resume callbacks cannot stack multiple opens.
        /// </summary>
        public async Task HandleAppResumedAsync()
        {
            Interlocked.Increment(ref _lifecycleGeneration);
            if (!_sessionWanted) return;
            if (Interlocked.CompareExchange(ref _resumeActive, 1, 0) != 0) return;

            try
            {
                await _sessionGate.WaitAsync();
                try
                {
                    if (!_sessionWanted || _isRunning) return;

                    IsStarting = true;
                    _isRunning = true;
                    StatusMessage = "Starting film camera...";
                    CancelSessionRecovery();

                    _sessionCts?.Cancel();
                    _sessionCts?.Dispose();
                    _sessionCts = new CancellationTokenSource();

                    try
                    {
                        bool reopened = await OpenSessionAsync(applyPersistedDefaults: false, _sessionCts.Token);
                        if (reopened)
                        {
                            await ReapplySessionStateAsync(_sessionCts.Token);
                        }
                        else
                        {
                            // Leave the session "wanted but not running" so the next resume retries.
                            _isRunning = false;
                        }
                    }
                    finally
                    {
                        IsStarting = false;
                    }
                }
                finally
                {
                    _sessionGate.Release();
                }
            }
            finally
            {
                Interlocked.Exchange(ref _resumeActive, 0);
            }
        }

        /// <summary>
        /// Re-applies the settings that live in the view model (not in the platform service) after a
        /// reopen: the current zoom ratio and the full hardware settings snapshot.
        /// </summary>
        private async Task ReapplySessionStateAsync(CancellationToken ct)
        {
            var service = _cameraService;
            if (service == null) return;

            float zoom = CurrentZoomFactor;
            try
            {
                var caps = await service.SetZoomAsync(zoom, ct);
                Volatile.Write(ref _lastSentZoom, zoom);
                Volatile.Write(ref _lastSentZoomTimestampMs, Environment.TickCount64);
                ApplyBurstStatus(() =>
                {
                    if (caps != null) ApplyCapabilities(caps);
                    PushHardwareSettings();
                });
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Camera] Zoom restore failed: {ex.Message}");
                ApplyBurstStatus(PushHardwareSettings);
            }
        }

        private void OnCameraSessionLost(string reason)
        {
            if (!_sessionWanted || !_isRunning) return;
            System.Diagnostics.Debug.WriteLine($"[Camera] Session lost: {reason}");
            _sessionRecoveryTask = Task.Run(RecoverSessionAsync);
        }

        /// <summary>
        /// Best-effort recovery after the platform took the camera away: a bounded number of
        /// stop + reopen attempts, cancelled by a user stop or a pause. Never runs while the
        /// session is not wanted, so a user-initiated close cannot be undone by a late event.
        /// </summary>
        private async Task RecoverSessionAsync()
        {
            if (Interlocked.CompareExchange(ref _recoveryActive, 1, 0) != 0) return;

            CancellationTokenSource cts;
            lock (_recoveryLock)
            {
                _recoveryCts?.Dispose();
                cts = _recoveryCts = new CancellationTokenSource();
            }

            CancellationToken token = cts.Token;
            try
            {
                if (!await DelayAsync(SessionRecoveryDebounceMs, token)) return;

                for (int attempt = 1; attempt <= SessionRecoveryMaxAttempts; attempt++)
                {
                    if (attempt > 1 && !await DelayAsync(SessionRecoveryRetryDelayMs, token)) return;
                    if (!_sessionWanted || !_isRunning || token.IsCancellationRequested) return;

                    if (await TryReopenAfterLossAsync(token)) return;
                }

                if (token.IsCancellationRequested || !_sessionWanted) return;
                ApplyBurstStatus(() =>
                {
                    StatusMessage = Localization.LocalizationManager.Tr("CamSessionLost");
                    ShowToast(StatusMessage);
                });
            }
            finally
            {
                Interlocked.Exchange(ref _recoveryActive, 0);
                lock (_recoveryLock)
                {
                    if (ReferenceEquals(_recoveryCts, cts)) _recoveryCts = null;
                }
                cts.Dispose();
            }
        }

        /// <summary>One recovery attempt: stop the platform service (errors ignored) and reopen it.</summary>
        private async Task<bool> TryReopenAfterLossAsync(CancellationToken token)
        {
            try
            {
                await _sessionGate.WaitAsync(token);
            }
            catch (OperationCanceledException)
            {
                return false;
            }

            try
            {
                if (!_sessionWanted || !_isRunning || token.IsCancellationRequested) return false;
                if (_cameraService == null) return false;

                try { await _cameraService.StopAsync(); } catch { }
                if (token.IsCancellationRequested) return false;

                _sessionCts?.Cancel();
                _sessionCts?.Dispose();
                _sessionCts = new CancellationTokenSource();

                bool reopened = await OpenSessionAsync(applyPersistedDefaults: false, _sessionCts.Token);
                if (!reopened) return false;

                await ReapplySessionStateAsync(_sessionCts.Token);
                return true;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Camera] Recovery attempt failed: {ex.Message}");
                return false;
            }
            finally
            {
                _sessionGate.Release();
            }
        }

        private void CancelSessionRecovery()
        {
            lock (_recoveryLock)
            {
                try { _recoveryCts?.Cancel(); } catch { }
            }
        }

        private static async Task<bool> DelayAsync(int milliseconds, CancellationToken token)
        {
            if (milliseconds <= 0) return !token.IsCancellationRequested;
            try
            {
                await Task.Delay(milliseconds, token);
                return true;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }

        private void OnCameraLevelAngleChanged(double angleDeg)
        {
            Dispatcher.UIThread.Post(() => LevelAngleDegrees = angleDeg);
        }

        private void CycleGridMode()
        {
            GridMode = _gridMode switch
            {
                FrameGridMode.Off => FrameGridMode.RuleOfThirds,
                FrameGridMode.RuleOfThirds => FrameGridMode.GoldenRatio,
                FrameGridMode.GoldenRatio => FrameGridMode.Crosshair,
                FrameGridMode.Crosshair => FrameGridMode.Diagonal,
                _ => FrameGridMode.Off
            };
        }

        private void CycleRawBurstMode()
        {
            RawBurstMode = _rawBurstMode switch
            {
                RawBurstStackMode.Off => RawBurstStackMode.Stack4x,
                RawBurstStackMode.Stack4x => RawBurstStackMode.SuperRes2x,
                _ => RawBurstStackMode.Off
            };
            if (_rawBurstMode != RawBurstStackMode.Off && SupportsRawCapture && !CaptureRawDng)
            {
                CaptureRawDng = true;
            }
        }

        public static float CalculateHyperfocalDiopters(float focalLengthMm, float apertureFStop, float cocMm = 0.025f)
        {
            float f = MathF.Max(1.0f, focalLengthMm);
            float n = MathF.Max(0.95f, apertureFStop);
            float c = MathF.Max(0.005f, cocMm);
            float hyperfocalMm = (f * f) / (n * c) + f;
            return Math.Clamp(1000f / hyperfocalMm, 0f, 15f);
        }

        private void ApplyHyperfocalFocus()
        {
            if (!SupportsManualFocus) return;
            var active = Lenses.FirstOrDefault(l => l.IsSelected);
            float focal = active?.Model.FocalLengthMm ?? 24f;
            float ap = SelectedApertureFStop > 0.5f ? SelectedApertureFStop : (active?.Model.ApertureFStop ?? 1.8f);
            float diopters = Math.Clamp(CalculateHyperfocalDiopters(focal, ap), 0f, MaxFocusDiopters);

            _hwSettings.AutoFocus = false;
            _hwSettings.FocusDistanceDiopters = diopters;
            _isHyperfocalActive = true;
            SaveFocusMemoryForActiveLens();

            OnPropertyChanged(nameof(IsAutoFocus));
            OnPropertyChanged(nameof(IsManualFocus));
            OnPropertyChanged(nameof(IsHyperfocalActive));
            OnPropertyChanged(nameof(FocusDistanceDiopters));
            OnPropertyChanged(nameof(FocusDisplayText));
            PushHardwareSettings();
            StatusMessage = $"Hyperfocal locked ({FocusDisplayText})";
        }

        private void SaveFocusMemoryForActiveLens()
        {
            string key = _capabilities.ActiveLensId;
            if (!string.IsNullOrEmpty(key))
            {
                _lensFocusMemory[key] = (_hwSettings.AutoFocus, _hwSettings.FocusDistanceDiopters, _isHyperfocalActive);
            }
        }

        private void RestoreFocusMemoryForActiveLens(string lensId)
        {
            if (string.IsNullOrEmpty(lensId)) return;
            if (_lensFocusMemory.TryGetValue(lensId, out var mem) && _capabilities.SupportsManualFocus)
            {
                _hwSettings.AutoFocus = mem.AutoFocus;
                _hwSettings.FocusDistanceDiopters = Math.Clamp(mem.Diopters, 0f, MaxFocusDiopters);
                _isHyperfocalActive = mem.IsHyperfocal && !mem.AutoFocus;
            }
            else
            {
                _hwSettings.AutoFocus = true;
                _hwSettings.FocusDistanceDiopters = 0f;
                _isHyperfocalActive = false;
            }
            OnPropertyChanged(nameof(IsAutoFocus));
            OnPropertyChanged(nameof(IsManualFocus));
            OnPropertyChanged(nameof(IsHyperfocalActive));
            OnPropertyChanged(nameof(FocusDistanceDiopters));
            OnPropertyChanged(nameof(FocusDisplayText));
        }

        private async Task ExecutePrimaryShutterAsync()
        {
            if (IsVideoMode)
            {
                if (IsRecordingVideo) await StopVideoRecordingInternalAsync();
                else await StartVideoRecordingInternalAsync();
                return;
            }

            // A second shutter press during the countdown cancels it instead of restarting.
            if (IsSelfTimerActive)
            {
                CancelSelfTimer();
                return;
            }

            if (CameraSelfTimer.ShouldDelay(IsVideoMode, _selfTimerSeconds))
            {
                await RunSelfTimerThenCaptureAsync(_selfTimerSeconds);
                return;
            }

            await CapturePhotoAsync(deferProcessing: true);
        }

        private async Task StartVideoRecordingInternalAsync()
        {
            if (_cameraService == null || IsRecordingVideo) return;

            if (_videoCapabilities != null && !_videoCapabilities.IsSupported)
            {
                StatusMessage = "LUT video recording is unavailable on this device.";
                ShowToast(StatusMessage);
                return;
            }

            string stagingDir = DialogService.PlatformStagingDirectoryResolver?.Invoke()
                ?? Path.Combine(Path.GetTempPath(), "Fujifier_Staging");
            Directory.CreateDirectory(stagingDir);
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string filmSlug = ActiveFilmShortTag.Replace(" ", "_").ToLowerInvariant();
            string outMp4 = Path.Combine(stagingDir, $"FUJI_VID_{stamp}_{filmSlug}.mp4");

            var cameraDefaults = _settingsService?.Settings?.Camera ?? new CameraSettings();
            var plan = CameraVideoSettingsPlanner.Build(
                cameraDefaults.VideoResolution,
                cameraDefaults.VideoCodec,
                cameraDefaults.VideoFrameRate,
                cameraDefaults.VideoBitrateQuality,
                cameraDefaults.VideoOrientation,
                RecordAudioEnabled,
                cameraDefaults.VideoStabilization,
                _videoCapabilities,
                _capabilities.PreviewWidth > 0 ? _capabilities.PreviewWidth : PreviewFrameWidth,
                _capabilities.PreviewHeight > 0 ? _capabilities.PreviewHeight : PreviewFrameHeight);

            bool started = await _cameraService.StartVideoRecordingAsync(outMp4, plan);
            if (!started)
            {
                StatusMessage = "LUT video recording is unavailable on this device.";
                ShowToast(StatusMessage);
                return;
            }

            IsRecordingVideo = true;
            _recordingStartUtc = DateTime.UtcNow;
            RecordingDurationText = "00:00";
            StatusMessage = $"Recording {ActiveFilmName} video...";

            _recordingTimerCts?.Cancel();
            _recordingTimerCts = new CancellationTokenSource();
            var timerToken = _recordingTimerCts.Token;
            _ = Task.Run(async () =>
            {
                try
                {
                    while (!timerToken.IsCancellationRequested)
                    {
                        await Task.Delay(500, timerToken);
                        var elapsed = DateTime.UtcNow - _recordingStartUtc;
                        Dispatcher.UIThread.Post(() =>
                            RecordingDurationText = $"{(int)elapsed.TotalMinutes:00}:{elapsed.Seconds:00}");
                    }
                }
                catch (OperationCanceledException) { }
            }, timerToken);
        }

        private async Task StopVideoRecordingInternalAsync()
        {
            if (!IsRecordingVideo || _cameraService == null) return;
            _recordingTimerCts?.Cancel();
            IsRecordingVideo = false;
            string? path = await _cameraService.StopVideoRecordingAsync();
            RecordingDurationText = "00:00";
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                MobileCameraServiceRegistry.PlatformSaveToGalleryCallback?.Invoke(path);
                StatusMessage = $"Saved video {Path.GetFileName(path)}";
            }
            else
            {
                StatusMessage = "Video recording stopped.";
            }
        }

        public async Task SwitchLensAsync(string lensId)
        {
            if (_cameraService == null || string.IsNullOrWhiteSpace(lensId)) return;
            if (IsCapturing || IsBurstCapturing) return;

            // A flip shares the session gate with start/stop/pause/resume, so it cannot interleave
            // with an in-flight open or close of the platform camera.
            await _sessionGate.WaitAsync();
            try
            {
                if (!_isRunning || _cameraService == null) return;

                _isPinchingZoom = false;
                OnPropertyChanged(nameof(IsZoomBadgeVisible));
                // A lens hop rewrites the total zoom, so the next pinch must send even if it lands
                // near the ratio the previous lens had.
                Volatile.Write(ref _lastSentZoom, float.NaN);
                Interlocked.Exchange(ref _zoomFlushPending, 0);

                var service = _cameraService;
                MobileCameraCapabilities? caps = null;
                try
                {
                    caps = await service.SwitchLensAsync(lensId);
                }
                catch (Exception ex)
                {
                    caps = null;
                    StatusMessage = $"Lens switch failed: {ex.Message}";
                    ShowToast(StatusMessage);
                    return;
                }

                if (caps == null || !caps.IsAvailable)
                {
                    StatusMessage = $"Lens switch failed: {lensId}";
                    ShowToast(StatusMessage);
                    return;
                }

                ApplyBurstStatus(() =>
                {
                    ApplyCapabilities(caps);
                    PushHardwareSettings();
                });
            }
            finally
            {
                _sessionGate.Release();
            }
        }

        /// <summary>
        /// Minimum delay between two zoom writes to the camera while a pinch is in flight. Gesture
        /// moves arriving faster are coalesced into the next send (latest target wins), which keeps the
        /// repeating-request churn low enough for a smooth preview.
        /// </summary>
        internal static int ZoomSendMinIntervalMs = 60;

        /// <summary>Relative zoom change that always triggers a send, regardless of the interval throttle.</summary>
        internal const float ZoomSendMinDeltaFraction = 0.01f;

        public void BeginPinchZoom()
        {
            _isPinchingZoom = true;
            OnPropertyChanged(nameof(IsZoomBadgeVisible));
        }

        /// <summary>
        /// Records a pinch target. The badge follows the gesture immediately; the camera write is
        /// coalesced by <see cref="ProcessZoomPumpAsync"/> and always uses the latest target.
        /// </summary>
        public void RequestPinchZoom(float targetZoom)
        {
            if (_cameraService == null) return;
            float clamped = Math.Clamp(targetZoom, MinZoomFactor, MaxZoomFactor);
            if (!_isPinchingZoom)
            {
                _isPinchingZoom = true;
                OnPropertyChanged(nameof(IsZoomBadgeVisible));
            }
            CurrentZoomFactor = clamped;
            Volatile.Write(ref _latestRequestedZoom, clamped);
            StartZoomPump();
        }

        /// <summary>
        /// Ends the gesture and flushes the last requested zoom, so the lens settles exactly where the
        /// user released even when the pointer stream stopped below the send threshold.
        /// </summary>
        public void EndPinchZoom()
        {
            _isPinchingZoom = false;
            OnPropertyChanged(nameof(IsZoomBadgeVisible));
            if (_cameraService == null) return;

            float final = ClampZoomFactor(Volatile.Read(ref _latestRequestedZoom));
            Volatile.Write(ref _latestRequestedZoom, final);
            Interlocked.Exchange(ref _zoomFlushPending, 1);
            StartZoomPump();
        }

        private void StartZoomPump()
        {
            if (_cameraService == null) return;
            if (Interlocked.CompareExchange(ref _zoomLoopActive, 1, 0) == 0)
            {
                _ = Task.Run(ProcessZoomPumpAsync);
            }
        }

        private float ClampZoomFactor(float zoom) => Math.Clamp(zoom, MinZoomFactor, MaxZoomFactor);

        private float ZoomSendMinDelta(float target) =>
            MathF.Max(0.01f, MathF.Abs(target) * ZoomSendMinDeltaFraction);

        /// <summary>
        /// Single-flight zoom writer: every iteration sends the freshest target to the platform camera.
        /// Requests are coalesced by a minimum delta (≈1% of the total zoom) and a minimum interval, so
        /// a fast pinch issues a handful of writes instead of one per pointer event. A flush request
        /// (<see cref="EndPinchZoom"/>) bypasses both throttles.
        /// </summary>
        private async Task ProcessZoomPumpAsync()
        {
            try
            {
                while (true)
                {
                    var service = _cameraService;
                    if (service == null || !_isRunning) break;

                    float target = ClampZoomFactor(Volatile.Read(ref _latestRequestedZoom));
                    bool flush = Interlocked.Exchange(ref _zoomFlushPending, 0) == 1;

                    if (!flush)
                    {
                        float lastSent = Volatile.Read(ref _lastSentZoom);
                        bool hasSent = !float.IsNaN(lastSent);

                        if (hasSent && MathF.Abs(target - lastSent) < ZoomSendMinDelta(target))
                        {
                            // Still inside the dead band: a later gesture move restarts the pump.
                            break;
                        }

                        if (hasSent)
                        {
                            long waitMs = ZoomSendMinIntervalMs - (Environment.TickCount64 - Volatile.Read(ref _lastSentZoomTimestampMs));
                            if (waitMs > 0)
                            {
                                try { await Task.Delay((int)Math.Min(waitMs, ZoomSendMinIntervalMs)).ConfigureAwait(false); }
                                catch (OperationCanceledException) { }
                                if (!_isRunning) break;

                                // Re-evaluate with the freshest target instead of the stale one.
                                float refreshed = ClampZoomFactor(Volatile.Read(ref _latestRequestedZoom));
                                if (MathF.Abs(refreshed - target) >= ZoomSendMinDelta(refreshed))
                                {
                                    continue;
                                }
                                target = refreshed;
                            }
                        }
                    }

                    try
                    {
                        var caps = await service.SetZoomAsync(target).ConfigureAwait(false);
                        Volatile.Write(ref _lastSentZoom, target);
                        Volatile.Write(ref _lastSentZoomTimestampMs, Environment.TickCount64);
                        if (caps != null)
                        {
                            ApplyBurstStatus(() => ApplyZoomUpdate(caps));
                        }
                    }
                    catch { }

                    float next = ClampZoomFactor(Volatile.Read(ref _latestRequestedZoom));
                    if (MathF.Abs(next - target) < ZoomSendMinDelta(target)) break;
                }
            }
            finally
            {
                Interlocked.Exchange(ref _zoomLoopActive, 0);

                // A flush requested while the pump was winding down must not be lost.
                if (Volatile.Read(ref _zoomFlushPending) == 1 && _isRunning)
                {
                    StartZoomPump();
                }
            }
        }

        private async Task FlipCameraAsync()
        {
            var active = Lenses.FirstOrDefault(l => l.IsSelected);
            bool wantFront = active == null || !active.IsFront;
            var target = wantFront
                ? Lenses.FirstOrDefault(l => l.IsFront)
                : (Lenses.FirstOrDefault(l => !l.IsFront && (l.Label.StartsWith("1x", StringComparison.OrdinalIgnoreCase) || MathF.Abs(l.Model.ZoomRatio - 1.0f) < 0.08f))
                   ?? Lenses.FirstOrDefault(l => !l.IsFront));
            if (target != null)
            {
                await SwitchLensAsync(target.Id);
            }
        }

        public Task CapturePhotoAsync() => CapturePhotoAsync(deferProcessing: false);

        public async Task CapturePhotoAsync(bool deferProcessing)
        {
            if (_cameraService == null || IsStarting || IsCapturing || IsBurstCapturing) return;

            IsCapturing = true;
            ShutterFlashActive = true;
            var recipeSnapshot = _recipe.Clone();
            string filmNameSnapshot = ActiveFilmName;
            string filmSlug = ActiveFilmShortTag.Replace(" ", "_").ToLowerInvariant();
            bool wantRaw = CaptureRawDng && SupportsRawCapture;
            var burstMode = _rawBurstMode;
            bool wantUltraHdr = CaptureUltraHdr;
            int jpegQuality = CameraJpegQuality.EncoderQuality(_jpegQuality);
            bool mirrorFront = CameraCaptureMirror.ShouldMirror(IsFrontLensActive(), _mirrorFrontCapture);
            // Geometry snapshot for the shared grading seam; null keeps the default full framing.
            // Applies to the graded JPEG only: the DNG/RAW path below stays full-frame by design.
            string? aspectCrop = CameraAspectRatio.IsDefault(_aspectRatio) ? null : _aspectRatio;

            StatusMessage = burstMode != RawBurstStackMode.Off && wantRaw
                ? $"Capturing {RawBurstBadgeText} burst..."
                : $"Capturing with {filmNameSnapshot}...";

            _ = Task.Run(async () =>
            {
                await Task.Delay(120);
                Dispatcher.UIThread.Post(() => ShutterFlashActive = false);
            });

            try
            {
                IReadOnlyList<CameraRawFrame>? burstFrames = null;
                if (wantRaw && burstMode != RawBurstStackMode.Off)
                {
                    burstFrames = await _cameraService.CaptureRawBurstAsync(4);
                }

                var capture = await _cameraService.CapturePhotoAsync(wantRaw && (burstFrames == null || burstFrames.Count == 0));
                if (!capture.Success && (burstFrames == null || burstFrames.Count == 0))
                {
                    StatusMessage = capture.ErrorMessage ?? "Capture failed.";
                    ShowToast(StatusMessage);
                    return;
                }

                // Release shutter immediately when deferred so consecutive captures don't wait for recipe bake/RAW stack
                if (deferProcessing)
                {
                    IsCapturing = false;
                    StatusMessage = $"Processing in queue ({filmNameSnapshot})...";
                }

                var jobDoneTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _captureQueue.Enqueue(async () =>
                {
                    try
                    {
                        string stagingDir = DialogService.PlatformStagingDirectoryResolver?.Invoke()
                            ?? Path.Combine(Path.GetTempPath(), "Fujifier_Staging");
                        Directory.CreateDirectory(stagingDir);
                        string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
                        string? preferredEditorPath = null;

                        if (!string.IsNullOrWhiteSpace(capture.JpegPath) && File.Exists(capture.JpegPath))
                        {
                            string outJpg = Path.Combine(stagingDir, $"FUJI_{stamp}_{filmSlug}.jpg");
                            // Engine snapshot, not the live recipe: a queued capture keeps the look it
                            // was taken with. Fotufilm and Spektrafilm grade with the same 65^3
                            // display-sRGB cube the preview samples (tetrahedral), so preview and
                            // still match pointwise.
                            bool engineGraded = false;
                            if (CameraCaptureEngineRouter.TryResolveLut(
                                    recipeSnapshot, _fotufilmPreviewLut.Current,
                                    _spektrafilmPreviewLut.Current, out EngineCaptureLut? captureLut))
                            {
                                try
                                {
                                    await _engineCaptureRenderer.ApplyRecipeToJpegFileAsync(
                                        capture.JpegPath, outJpg, captureLut!.Value, jpegQuality: jpegQuality,
                                        exportUltraHdr: wantUltraHdr, mirrorHorizontal: mirrorFront,
                                        aspectRatio: aspectCrop);
                                    engineGraded = true;
                                }
                                catch (Exception ex)
                                {
                                    AppLog.Warn(
                                        "Camera",
                                        $"{recipeSnapshot.RenderingEngine} capture grading failed; using the Fujifier look",
                                        ex);
                                }
                            }
                            if (!engineGraded)
                            {
                                await _capturePreviewRenderer.ApplyRecipeToJpegFileAsync(
                                    capture.JpegPath, outJpg, recipeSnapshot, jpegQuality: jpegQuality, exportUltraHdr: wantUltraHdr, mirrorHorizontal: mirrorFront, aspectRatio: aspectCrop);
                            }
                            try { File.Delete(capture.JpegPath); } catch { }

                            preferredEditorPath = outJpg;
                            if (deferProcessing)
                            {
                                Dispatcher.UIThread.Post(() => UpdateLastCapturedPreview(outJpg));
                            }
                            else
                            {
                                UpdateLastCapturedPreview(outJpg);
                            }
                            MobileCameraServiceRegistry.PlatformSaveToGalleryCallback?.Invoke(outJpg);
                        }

                        // DNG/RAW outputs intentionally stay full-frame: the aspect ratio crops the
                        // preview and the graded JPEGs only. Changing the RAW geometry would touch
                        // the DNG writer/editor contract and is escalated separately.
                        if (burstFrames is { Count: > 0 })
                        {
                            string outDng = Path.Combine(stagingDir, $"FUJI_{stamp}_{filmSlug}_stack.dng");
                            bool sr = burstMode == RawBurstStackMode.SuperRes2x;
                            await Task.Run(() =>
                            {
                                var merged = RawBurstStackerAndDngWriter.StackBurst(burstFrames, enableSuperResolution: sr);
                                RawBurstStackerAndDngWriter.WriteDng(merged, outDng);
                            });
                            _catalogService.UpsertEntry(outDng, recipeSnapshot.Clone(), persistImmediately: false);
                            MobileCameraServiceRegistry.PlatformSaveToGalleryCallback?.Invoke(outDng);
                            preferredEditorPath = outDng;
                        }
                        else if (!string.IsNullOrWhiteSpace(capture.RawDngPath) && File.Exists(capture.RawDngPath))
                        {
                            string outDng = Path.Combine(stagingDir, $"FUJI_{stamp}_{filmSlug}.dng");
                            File.Move(capture.RawDngPath, outDng, overwrite: true);
                            _catalogService.UpsertEntry(outDng, recipeSnapshot.Clone(), persistImmediately: false);
                            MobileCameraServiceRegistry.PlatformSaveToGalleryCallback?.Invoke(outDng);
                            preferredEditorPath = outDng;
                        }

                        if (!string.IsNullOrWhiteSpace(preferredEditorPath))
                        {
                            if (deferProcessing)
                            {
                                Dispatcher.UIThread.Post(() =>
                                {
                                    LastCapturedPhotoPath = preferredEditorPath;
                                    StatusMessage = $"Saved {Path.GetFileName(preferredEditorPath)} ({filmNameSnapshot})";
                                });
                            }
                            else
                            {
                                LastCapturedPhotoPath = preferredEditorPath;
                                StatusMessage = $"Saved {Path.GetFileName(preferredEditorPath)} ({filmNameSnapshot})";
                            }
                        }
                        jobDoneTcs.TrySetResult(true);
                    }
                    catch (Exception ex)
                    {
                        AppLog.Error("Camera", "Capture processing failed", ex);
                        if (deferProcessing)
                        {
                            Dispatcher.UIThread.Post(() =>
                            {
                                StatusMessage = $"Capture processing error: {ex.Message}";
                                ShowToast(StatusMessage);
                            });

                            // In deferred mode nobody awaits this task: faulting it would
                            // surface later as an unobserved exception and a bogus FATAL
                            // crash entry for an error the toast already reported.
                            jobDoneTcs.TrySetResult(false);
                        }
                        else
                        {
                            jobDoneTcs.TrySetException(ex);
                        }
                    }
                });

                if (!deferProcessing)
                {
                    await jobDoneTcs.Task;
                }
            }
            catch (Exception ex)
            {
                StatusMessage = $"Capture failed: {ex.Message}";
                ShowToast(StatusMessage);
            }
            finally
            {
                IsCapturing = false;
            }
        }

        public async Task StartBurstAsync()
        {
            if (_cameraService == null || !SupportsJpegBurst || IsBurstCapturing || IsCapturing || IsStarting || IsVideoMode) return;

            int frameCount = BurstFrameCount;
            var recipeSnapshot = _recipe.Clone();
            string filmNameSnapshot = ActiveFilmName;
            bool wantUltraHdr = CaptureUltraHdr;
            string groupId = $"BURST_{DateTime.Now:yyyyMMdd_HHmmss_fff}";
            string? aspectCrop = CameraAspectRatio.IsDefault(_aspectRatio) ? null : _aspectRatio;

            IsBurstCapturing = true;
            ShutterFlashActive = true;
            StatusMessage = Localization.LocalizationManager.TrFormat("CamBurstCapturing", frameCount, filmNameSnapshot);

            _ = Task.Run(async () =>
            {
                await Task.Delay(120);
                Dispatcher.UIThread.Post(() => ShutterFlashActive = false);
            });

            _burstCts?.Dispose();
            var burstCts = new CancellationTokenSource();
            _burstCts = burstCts;
            var ct = burstCts.Token;

            IReadOnlyList<CameraBurstFrame>? frames;
            try
            {
                frames = await _cameraService.CaptureJpegBurstAsync(frameCount, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                string cancelled = Localization.LocalizationManager.Tr("CamBurstCancelled");
                ApplyBurstStatus(() => StatusMessage = cancelled);
                return;
            }
            catch (Exception ex)
            {
                string failure = Localization.LocalizationManager.TrFormat("CamBurstFailed", ex.Message);
                ApplyBurstStatus(() =>
                {
                    StatusMessage = failure;
                    ShowToast(failure);
                });
                return;
            }
            finally
            {
                // The capture await resumes on a pool thread (ConfigureAwait(false)); marshal the
                // observable state change and only clear the CTS this run owns.
                ApplyBurstStatus(() =>
                {
                    IsBurstCapturing = false;
                    if (ReferenceEquals(_burstCts, burstCts))
                    {
                        _burstCts = null;
                    }
                });
                burstCts.Dispose();
            }

            if (frames == null || frames.Count == 0)
            {
                string noFrames = Localization.LocalizationManager.Tr("CamBurstNoFrames");
                ApplyBurstStatus(() =>
                {
                    StatusMessage = noFrames;
                    ShowToast(noFrames);
                });
                return;
            }

            string processing = Localization.LocalizationManager.TrFormat("CamBurstProcessing", frames.Count, filmNameSnapshot);
            ApplyBurstStatus(() => StatusMessage = processing);
            _captureQueue.Enqueue(async () =>
            {
                try
                {
                    string stagingDir = DialogService.PlatformStagingDirectoryResolver?.Invoke()
                        ?? Path.Combine(Path.GetTempPath(), "Fujifier_Staging");
                    Directory.CreateDirectory(stagingDir);

                    var result = await _burstProcessor.ProcessAsync(
                        recipeSnapshot, frames, groupId, stagingDir,
                        jpegQuality: CameraJpegQuality.EncoderQuality(_jpegQuality), exportUltraHdr: wantUltraHdr,
                        aspectRatio: aspectCrop, cachedPreviewLut: _fotufilmPreviewLut.Current,
                        cachedSpektrafilmPreviewLut: _spektrafilmPreviewLut.Current).ConfigureAwait(false);
                    frames = null;

                    if (!result.Success || result.Frames.Count == 0 || string.IsNullOrWhiteSpace(result.MainPath))
                    {
                        string failure = Localization.LocalizationManager.TrFormat(
                            "CamBurstFailed", result.ErrorMessage ?? "no graded frames");
                        ApplyBurstStatus(() => StatusMessage = failure);
                        return;
                    }

                    foreach (var graded in result.Frames)
                    {
                        MobileCameraServiceRegistry.PlatformSaveToGalleryCallback?.Invoke(graded.Path);
                    }

                    string mainPath = result.MainPath;
                    int gradedCount = result.Frames.Count;
                    ApplyBurstStatus(() =>
                    {
                        LastCapturedPhotoPath = mainPath;
                        StatusMessage = Localization.LocalizationManager.TrFormat(
                            "CamBurstSaved", gradedCount, filmNameSnapshot);
                    });
                    UpdateLastCapturedPreview(mainPath);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    string failure = Localization.LocalizationManager.TrFormat("CamBurstFailed", ex.Message);
                    ApplyBurstStatus(() => StatusMessage = failure);
                }
            });
        }

        public void StopBurst()
        {
            try
            {
                _burstCts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The capture completed between the gesture release and this cancel.
            }
        }

        private static void ApplyBurstStatus(Action apply)
        {
            if (Dispatcher.UIThread.CheckAccess() || Application.Current?.ApplicationLifetime == null)
            {
                apply();
            }
            else
            {
                Dispatcher.UIThread.Post(apply);
            }
        }

        /// <summary>
        /// Selects the camera rendering engine. Fotufilm lazily installs the engine,
        /// lists its stocks and composes the selected stock's preview LUT
        /// asynchronously; Spektrafilm lists its films, shows the paper selector for
        /// negative films and composes the preview cube on selection (capture lands
        /// in a later step). Fujifier keeps today's composite.
        /// </summary>
        public void SelectRenderingEngine(RenderingEngine engine)
        {
            _recipe.RenderingEngine = engine;
            OnPropertyChanged(nameof(RenderingEngine));
            OnPropertyChanged(nameof(IsFujifierEngine));
            OnPropertyChanged(nameof(IsFotufilmEngine));
            OnPropertyChanged(nameof(IsSpektrafilmEngine));
            OnPropertyChanged(nameof(ShowsFujifierLookControls));
            OnPropertyChanged(nameof(ShowSpektrafilmPaperSelector));
            RebuildRailOptions();
            RefreshFotufilmControls(resetDocument: false);
            RequestFotufilmPreviewLut();
            RebuildSpektrafilmPaperOptions();
            RefreshSpektrafilmControls();
            RequestSpektrafilmPreviewLut();
            PersistCameraLook();
        }

        public void SelectFotufilmStock(string stockId)
        {
            if (string.IsNullOrWhiteSpace(stockId)) return;
            _recipe.FotufilmStock = stockId;
            // A stock change loads that stock's default document; values from the previous
            // film never leak into its catalogue.
            _recipe.FotufilmDocument = null;
            SyncRailSelection();
            OnPropertyChanged(nameof(FotufilmStock));
            if (IsFotufilmEngine)
            {
                RefreshFotufilmControls(resetDocument: true);
                RequestFotufilmPreviewLut();
            }
            PersistCameraLook();
        }

        private void RebuildRailOptions()
        {
            RailOptions.Clear();
            if (_recipe.RenderingEngine == RenderingEngine.Fotufilm)
            {
                var stocks = FotufilmService.Instance.Stocks();
                if (stocks == null) return;
                foreach (var stock in stocks)
                {
                    RailOptions.Add(new CameraRailOption(
                        FilmProfileId.Neutral,
                        stock.Name,
                        "FOTO",
                        isSelectable: true,
                        isSelected: string.Equals(_recipe.FotufilmStock, stock.Id, StringComparison.Ordinal),
                        fotufilmStockId: stock.Id));
                }
                return;
            }
            if (_recipe.RenderingEngine == RenderingEngine.Spektrafilm)
            {
                foreach (SpektrafilmFilmInfo film in SpektrafilmService.Instance.Films())
                {
                    RailOptions.Add(new CameraRailOption(
                        FilmProfileId.Neutral,
                        film.DisplayName,
                        "SPEK",
                        isSelectable: true,
                        isSelected: string.Equals(_recipe.SpektrafilmFilm, film.Id, StringComparison.Ordinal),
                        spektrafilmFilmId: film.Id));
                }
                return;
            }
            foreach (var option in FilmOptions)
            {
                RailOptions.Add(new CameraRailOption(
                    option.Id,
                    option.DisplayName,
                    option.ShortTag,
                    option.IsSelectable,
                    IsFilmSettingActive(option.Id, option.CustomLutId),
                    option.IsSectionHeader,
                    option.CustomLutId));
            }
        }

        private void SyncRailSelection()
        {
            if (_recipe.RenderingEngine == RenderingEngine.Fotufilm)
            {
                foreach (var option in RailOptions)
                {
                    option.IsSelected = option.IsFotufilmStock &&
                        string.Equals(option.FotufilmStockId, _recipe.FotufilmStock, StringComparison.Ordinal);
                }
                return;
            }
            if (_recipe.RenderingEngine == RenderingEngine.Spektrafilm)
            {
                foreach (var option in RailOptions)
                {
                    option.IsSelected = option.IsSpektrafilmFilm &&
                        string.Equals(option.SpektrafilmFilmId, _recipe.SpektrafilmFilm, StringComparison.Ordinal);
                }
                return;
            }
            foreach (var option in RailOptions)
            {
                option.IsSelected = IsFilmSettingActive(option.Id, option.CustomLutId);
            }
        }

        private bool IsFilmSettingActive(FilmProfileId id, string? customLutId) =>
            _recipe.FilmProfile == id &&
            (id != FilmProfileId.CustomLut ||
             string.Equals(_recipe.CustomLutId, customLutId, StringComparison.OrdinalIgnoreCase));

        public void SelectFilmProfile(FilmProfileId id, string? customLutId = null)
        {
            _recipe.FilmProfile = id;
            _recipe.CustomLutId = id == FilmProfileId.CustomLut ? customLutId : null;
            foreach (var opt in FilmOptions)
            {
                opt.IsSelected = opt.IsSelectable && opt.Id == id &&
                                 (id != FilmProfileId.CustomLut || string.Equals(opt.CustomLutId, customLutId, StringComparison.OrdinalIgnoreCase));
            }
            SyncRailSelection();
            OnPropertyChanged(nameof(FilmProfile));
            OnPropertyChanged(nameof(ActiveFilmName));
            OnPropertyChanged(nameof(ActiveFilmShortTag));
            OnPropertyChanged(nameof(IsAcrosSelected));
            BakeRecipe();
            PersistCameraLook();
        }

        public void ApplySavedRecipe(SavedFilmRecipeItem item)
        {
            _recipe = item.Model.Parameters.Clone();
            foreach (var rec in SavedRecipes)
            {
                rec.IsActive = rec.Id == item.Id;
            }
            RebuildRailOptions();
            RaiseAllRecipeBindings();
            RefreshFotufilmControls(resetDocument: false);
            RequestFotufilmPreviewLut();
            RebuildSpektrafilmPaperOptions();
            RefreshSpektrafilmControls();
            RequestSpektrafilmPreviewLut();
            BakeRecipe();
            _hwSettings.WhiteBalanceKelvin = _recipe.TemperatureKelvin;
            PushHardwareSettings();
            StatusMessage = $"Applied recipe: {item.Name}";
            PersistCameraLook();
        }

        public void LoadSavedRecipes()
        {
            SavedRecipes.Clear();
            var list = _settingsService?.Settings.SavedRecipes;
            if (list != null)
            {
                foreach (var r in list)
                {
                    string disp = (r.Parameters.FilmProfile == FilmProfileId.CustomLut && !string.IsNullOrWhiteSpace(r.Parameters.CustomLutId)
                        ? FilmOptions.FirstOrDefault(o => o.IsSelectable && o.Id == FilmProfileId.CustomLut &&
                            string.Equals(o.CustomLutId, r.Parameters.CustomLutId, StringComparison.OrdinalIgnoreCase))?.DisplayName
                        : FilmOptions.FirstOrDefault(o => o.IsSelectable && o.Id == r.Parameters.FilmProfile)?.DisplayName) ?? r.FilmTag;
                    SavedRecipes.Add(new SavedFilmRecipeItem(r, disp));
                }
            }
            OnPropertyChanged(nameof(HasSavedRecipes));
        }

        private void ResetRecipe()
        {
            RenderingEngine engine = _recipe.RenderingEngine;
            FilmProfileId keepFilm = _recipe.FilmProfile;
            string? keepFotufilmStock = _recipe.FotufilmStock;
            string? keepSpektrafilmFilm = _recipe.SpektrafilmFilm;
            string? keepSpektrafilmPaper = _recipe.SpektrafilmPaper;

            // ResetAdjustments() forces the Fujifier engine and drops every engine pick. The recipe
            // reset resets the look only: the chosen engine and its stock/film must survive, so a
            // tap on Reset can never silently move the camera off the selected engine.
            _recipe.ResetAdjustments(preserveRenderingEngine: true);
            _recipe.RenderingEngine = engine;
            _recipe.FilmProfile = keepFilm;
            switch (engine)
            {
                case RenderingEngine.Fotufilm:
                    _recipe.FotufilmStock = keepFotufilmStock;
                    _recipe.FotufilmDocument = null;
                    break;
                case RenderingEngine.Spektrafilm:
                    _recipe.SpektrafilmFilm = keepSpektrafilmFilm;
                    _recipe.SpektrafilmPaper = keepSpektrafilmPaper;
                    _recipe.SpektrafilmOptions = null;
                    break;
            }

            RebuildRailOptions();
            RaiseAllRecipeBindings();
            // Reload the active engine's controls from the cleared document and recompose its
            // preview; the other engine's panel is cleared as before.
            RefreshFotufilmControls(resetDocument: engine == RenderingEngine.Fotufilm);
            RequestFotufilmPreviewLut();
            RebuildSpektrafilmPaperOptions();
            RefreshSpektrafilmControls(resetTuning: engine == RenderingEngine.Spektrafilm);
            RequestSpektrafilmPreviewLut();
            BakeRecipe();
            _hwSettings.WhiteBalanceKelvin = _recipe.TemperatureKelvin;
            PushHardwareSettings();
            PersistCameraLook();
        }

        private void RaiseAllRecipeBindings()
        {
            foreach (var opt in FilmOptions)
            {
                opt.IsSelected = opt.IsSelectable && opt.Id == _recipe.FilmProfile &&
                                 (_recipe.FilmProfile != FilmProfileId.CustomLut ||
                                  string.Equals(opt.CustomLutId, _recipe.CustomLutId, StringComparison.OrdinalIgnoreCase));
            }
            OnPropertyChanged(nameof(FilmProfile));
            OnPropertyChanged(nameof(ActiveFilmName));
            OnPropertyChanged(nameof(ActiveFilmShortTag));
            OnPropertyChanged(nameof(IsAcrosSelected));
            OnPropertyChanged(nameof(LutStrength));
            OnPropertyChanged(nameof(DynamicRange));
            OnPropertyChanged(nameof(IsDr100));
            OnPropertyChanged(nameof(IsDr200));
            OnPropertyChanged(nameof(IsDr400));
            OnPropertyChanged(nameof(TemperatureKelvin));
            OnPropertyChanged(nameof(Tint));
            OnPropertyChanged(nameof(FlashEffect));
            OnPropertyChanged(nameof(SoftLight));
            OnPropertyChanged(nameof(SrgbSharpness));
            OnPropertyChanged(nameof(WbShiftRed));
            OnPropertyChanged(nameof(WbShiftBlue));
            OnPropertyChanged(nameof(Highlights));
            OnPropertyChanged(nameof(Shadows));
            OnPropertyChanged(nameof(Contrast));
            OnPropertyChanged(nameof(Saturation));
            OnPropertyChanged(nameof(Grain));
            OnPropertyChanged(nameof(IsGrainOff));
            OnPropertyChanged(nameof(IsGrainWeak));
            OnPropertyChanged(nameof(IsGrainStrong));
            OnPropertyChanged(nameof(GrainSize));
            OnPropertyChanged(nameof(IsGrainSizeSmall));
            OnPropertyChanged(nameof(IsGrainSizeLarge));
            OnPropertyChanged(nameof(HighlightDiffusion));
            OnPropertyChanged(nameof(Halation));
            OnPropertyChanged(nameof(BleachBypass));
            OnPropertyChanged(nameof(Fade));
            OnPropertyChanged(nameof(MonoFilter));
            OnPropertyChanged(nameof(IsMonoNone));
            OnPropertyChanged(nameof(IsMonoYellow));
            OnPropertyChanged(nameof(IsMonoRed));
            OnPropertyChanged(nameof(IsMonoGreen));
            OnPropertyChanged(nameof(RenderingEngine));
            OnPropertyChanged(nameof(IsFujifierEngine));
            OnPropertyChanged(nameof(IsFotufilmEngine));
            OnPropertyChanged(nameof(IsSpektrafilmEngine));
            OnPropertyChanged(nameof(ShowsFujifierLookControls));
            OnPropertyChanged(nameof(FotufilmStock));
            OnPropertyChanged(nameof(SelectedSpektrafilmFilm));
            OnPropertyChanged(nameof(SelectedSpektrafilmFilmName));
            OnPropertyChanged(nameof(SelectedSpektrafilmPaper));
            OnPropertyChanged(nameof(ShowSpektrafilmPaperSelector));
            SyncRailSelection();
        }

        private void BakeRecipe()
        {
            var snapshot = _recipe.Clone();
            Task.Run(() =>
            {
                _previewRenderer.RebuildCompositeLut(snapshot);
                SyncGpuPreviewShader();
            });
        }

        private void SyncGpuPreviewShader()
        {
            FotufilmPreviewLut? fotufilm = IsFotufilmEngine ? _fotufilmPreviewLut.Current : null;
            if (fotufilm != null)
            {
                // The composed look replaces the Fujifier cube, the Local Laplacian
                // tone pass and the display effects; the viewfinder skips them all.
                _cameraService?.UpdatePreviewShaderPipeline(new CameraGpuPipelinePayload
                {
                    RenderingEngine = RenderingEngine.Fotufilm,
                    EngineLutSize = fotufilm.Dimension,
                    EngineLutDataRgb = fotufilm.Rgb,
                    LutCacheKey = $"fotufilm:{fotufilm.StockId}",
                    UseDirectLinearInput = _previewRenderer.UseDirectLinearSensorInput,
                    Optical = default,
                    Highlights = 0f,
                    Shadows = 0f
                });
                return;
            }

            SpektrafilmPreviewLut? spektrafilm = IsSpektrafilmEngine ? _spektrafilmPreviewLut.Current : null;
            if (spektrafilm != null)
            {
                // Same engine-LUT path as Fotufilm: the composed 65^3 display-sRGB
                // cube is the whole look, so the GL view skips the Fuji stages.
                _cameraService?.UpdatePreviewShaderPipeline(new CameraGpuPipelinePayload
                {
                    RenderingEngine = RenderingEngine.Spektrafilm,
                    EngineLutSize = spektrafilm.Dimension,
                    EngineLutDataRgb = spektrafilm.Rgb,
                    LutCacheKey = $"spektrafilm:{spektrafilm.FilmId}:{spektrafilm.PaperId}:{spektrafilm.OptionsKey}",
                    UseDirectLinearInput = _previewRenderer.UseDirectLinearSensorInput,
                    Optical = default,
                    Highlights = 0f,
                    Shadows = 0f
                });
                return;
            }

            _cameraService?.UpdatePreviewShader(
                _previewRenderer.GetCompositeCubeCopy(),
                _previewRenderer.GetOpticalShaderParams());
            _cameraService?.UpdatePreviewShaderPipeline(_previewRenderer.GetGpuPipelinePayload());
        }

        /// <summary>
        /// Installs and composes the selected stock's 65^3 display-sRGB preview LUT
        /// off the UI thread and hands it to the CPU and GL preview paths. Runs on a
        /// stock/document/engine selection change only; the frame loop reads the
        /// cached instance. A missing native library or a failed compose reverts the
        /// look to the Fujifier preview and reports the reason instead of breaking
        /// the viewfinder.
        /// </summary>
        private void RequestFotufilmPreviewLut()
        {
            if (!IsFotufilmEngine)
            {
                _ = Task.Run(SyncGpuPreviewShader);
                return;
            }

            string? stock = _recipe.FotufilmStock;
            if (string.IsNullOrWhiteSpace(stock))
            {
                _fotufilmPreviewLut.Reset();
                StatusMessage = "Select a Fotufilm stock.";
                _ = Task.Run(SyncGpuPreviewShader);
                return;
            }

            string document = string.IsNullOrWhiteSpace(_recipe.FotufilmDocument) ? "{}" : _recipe.FotufilmDocument!;
            if (!_fotufilmPreviewLut.TryBeginRequest(stock!, document, FotufilmPreviewExpand, out int generation))
            {
                // Cached for this stock/document: reuse it without recomposing.
                _ = Task.Run(SyncGpuPreviewShader);
                return;
            }

            StatusMessage = "Composing Fotufilm preview...";
            _ = Task.Run(() =>
            {
                bool ok = FotufilmService.Instance.TryComposePreviewLut(
                    stock!, document, FotufilmPreviewExpand,
                    out FotufilmPreviewLut? lut, out string? error);
                if (!_fotufilmPreviewLut.TryComplete(generation, ok ? lut : null)) return;

                ApplyBurstStatus(() => StatusMessage = ok && lut != null
                    ? $"Fotufilm preview: {stock}"
                    : $"Fotufilm preview unavailable ({(error ?? "compose failed")}); using the Fujifier preview.");
                SyncGpuPreviewShader();
            });
        }

        private void OnCapabilitiesUpdated(MobileCameraCapabilities caps)
        {
            ApplyBurstStatus(() =>
            {
                // The zoom pump reports every write back through this event; a full capability rebuild
                // per tick would recreate the lens row while the user is still pinching.
                if (Volatile.Read(ref _zoomLoopActive) == 1 || _isPinchingZoom) ApplyZoomUpdate(caps);
                else ApplyCapabilities(caps);
            });
        }

        /// <summary>
        /// Seeds the session from the persisted <see cref="CameraSettings"/> defaults. Called once
        /// per session start, before the camera is opened, so the very first preview already uses
        /// them. Hardware ranges are unknown at this point: ISO, burst length and shutter speed are
        /// written as-is and clamped later by <see cref="ApplyCapabilityClampedDefaults"/>.
        /// A null settings service (tests, hosts without preferences) keeps the built-in defaults.
        /// </summary>
        private void ApplyPersistedCameraDefaults()
        {
            var camera = _settingsService?.Settings?.Camera;
            if (camera == null) return;

            try { camera.Normalize(); }
            catch { return; }

            // Capture defaults
            _hwSettings.CaptureRawDng = camera.CaptureRaw;
            OnPropertyChanged(nameof(CaptureRawDng));
            OnPropertyChanged(nameof(FormatBadgeText));
            CaptureUltraHdr = camera.UltraHdr;
            _burstFrameCount = CameraSettings.ClampBurstFrameCount(camera.BurstFrameCount);
            OnPropertyChanged(nameof(BurstFrameCount));
            _hwSettings.FlashMode = ParsePersistedFlashMode(camera.FlashMode);
            OnPropertyChanged(nameof(FlashMode));
            OnPropertyChanged(nameof(IsFlashOff));
            OnPropertyChanged(nameof(IsFlashAuto));
            OnPropertyChanged(nameof(IsFlashOn));
            RecordAudioEnabled = camera.RecordAudio;

            // Preview defaults
            GridMode = ParsePersistedGridMode(camera.GridMode);
            ShowLevel = camera.ShowLevel;
            ShowHistogram = camera.ShowHistogram;
            SelfTimerSeconds = camera.SelfTimerSeconds;
            JpegQuality = camera.JpegQuality;
            AspectRatio = camera.AspectRatio;
            MirrorFrontCapture = camera.MirrorFrontCapture;
            ShutterSound = camera.ShutterSound;
            VolumeButtonShutter = camera.VolumeButtonShutter;
            _hwSettings.ShutterSound = camera.ShutterSound;
            _hwSettings.PreviewQuality = CameraSettings.NormalizePreviewQuality(camera.PreviewQuality);
            OnPropertyChanged(nameof(PreviewQuality));
            OnPropertyChanged(nameof(PreviewQualityLabel));
            OnPropertyChanged(nameof(PreviewQualityIndex));
            OnPropertyChanged(nameof(IsPreviewQualityCustom));
            _hwSettings.StabilizeBurst = camera.StabilizeBurst;
            OnPropertyChanged(nameof(StabilizeBurst));

            // Exposure defaults
            IsAutoExposure = camera.AutoExposure;
            _hwSettings.ExposureCompensationEv = Math.Clamp(camera.ExposureCompensationEv, -5f, 5f);
            OnPropertyChanged(nameof(ExposureCompensationEv));
            OnPropertyChanged(nameof(EvDisplayText));
            IsAutoWhiteBalance = camera.WhiteBalanceAuto;
            _hwSettings.WhiteBalanceKelvin = camera.WhiteBalanceKelvin;
            NotifyWhiteBalancePresetFlags();
            _hwSettings.Iso = camera.Iso;
            OnPropertyChanged(nameof(Iso));
            OnPropertyChanged(nameof(IsoDisplayText));
            _hwSettings.ShutterSeconds = camera.ShutterSeconds;

            ApplyPersistedCameraLook(camera);
            if (!camera.WhiteBalanceAuto)
            {
                // Manual WB restores the persisted Kelvin on the film recipe too. Do this after
                // ApplyPersistedCameraLook so the setter's look persistence cannot overwrite the
                // look fields before they have been read back from settings.
                TemperatureKelvin = camera.WhiteBalanceKelvin;
            }
            // Persist the validated/clamped look so a rejected stock/film id does not linger.
            PersistCameraLook();

            PushHardwareSettings();
        }

        /// <summary>
        /// Restores the persisted rendering engine and look, validates catalogue ids (unknown or
        /// missing engine/film ids fall back to Fujifier/null), and re-runs the same refreshes the
        /// UI uses so the first preview already shows the restored look.
        /// </summary>
        private void ApplyPersistedCameraLook(CameraSettings camera)
        {
            string? fotufilmStock = ValidateFotufilmStock(camera.FotufilmStock);
            string? spektrafilmFilm = ValidateSpektrafilmFilm(camera.SpektrafilmFilm);
            string? spektrafilmPaper = spektrafilmFilm == null
                ? null
                : ValidateSpektrafilmPaper(spektrafilmFilm, camera.SpektrafilmPaper);
            FilmProfileId filmProfile = ParsePersistedFilmProfile(camera.FilmProfile);
            string? customLutId = CameraSettings.NormalizeOptionalId(camera.CustomLutId);
            if (filmProfile == FilmProfileId.CustomLut && !IsKnownCustomLut(customLutId))
            {
                // A CustomLut profile without its installed LUT id is not a usable look.
                filmProfile = FilmProfileId.Provia;
                customLutId = null;
            }
            if (filmProfile != FilmProfileId.CustomLut) customLutId = null;

            _recipe.RenderingEngine = ParsePersistedRenderingEngine(camera.RenderingEngine);
            _recipe.FilmProfile = filmProfile;
            _recipe.CustomLutId = customLutId;
            _recipe.FotufilmStock = fotufilmStock;
            _recipe.FotufilmDocument = fotufilmStock == null ? null : camera.FotufilmDocument;
            _recipe.SpektrafilmFilm = spektrafilmFilm;
            _recipe.SpektrafilmPaper = spektrafilmPaper;
            _recipe.SpektrafilmOptions = spektrafilmFilm == null ? null : camera.SpektrafilmOptions;
            _recipe.LutStrength = CameraSettings.NormalizeLutStrength(camera.LutStrength);
            _recipe.DynamicRange = DynamicRangeChoices.FromStoredValue(
                CameraSettings.NormalizeDynamicRange(camera.DynamicRange));
            _recipe.GreyCardDynamicRange = null;
            _recipe.WbShiftRed = CameraSettings.NormalizeWbShift(camera.WbShiftR);
            _recipe.WbShiftBlue = CameraSettings.NormalizeWbShift(camera.WbShiftB);
            _recipe.Tint = CameraSettings.NormalizeTint(camera.Tint);

            // The same refreshes the engine/stock/film handlers run, in their UI order, so the
            // rail, recipe panels and engine preview cubes all describe the restored look.
            RebuildRailOptions();
            RaiseAllRecipeBindings();
            RefreshFotufilmControls(resetDocument: false);
            RequestFotufilmPreviewLut();
            RebuildSpektrafilmPaperOptions();
            RefreshSpektrafilmControls();
            RequestSpektrafilmPreviewLut();
            BakeRecipe();
            SyncGpuPreviewShader();
        }

        private static RenderingEngine ParsePersistedRenderingEngine(string? value) =>
            Enum.TryParse<RenderingEngine>(CameraSettings.NormalizeRenderingEngine(value), ignoreCase: true, out var engine)
                ? engine
                : RenderingEngine.Fujifier;

        private static FilmProfileId ParsePersistedFilmProfile(string? value) =>
            Enum.TryParse<FilmProfileId>(CameraSettings.NormalizeFilmProfile(value), ignoreCase: true, out var profile)
                ? profile
                : FilmProfileId.Provia;

        private bool IsKnownCustomLut(string? customLutId)
        {
            if (string.IsNullOrWhiteSpace(customLutId)) return false;
            foreach (var lut in _lutService.GetCustomLuts())
            {
                if (string.Equals(lut.Id, customLutId, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private static string? ValidateFotufilmStock(string? stockId)
        {
            if (string.IsNullOrWhiteSpace(stockId)) return null;
            var stocks = FotufilmService.Instance.Stocks();
            if (stocks == null) return null;
            foreach (var stock in stocks)
            {
                if (string.Equals(stock.Id, stockId, StringComparison.Ordinal)) return stock.Id;
            }
            return null;
        }

        private static string? ValidateSpektrafilmFilm(string? filmId)
        {
            if (string.IsNullOrWhiteSpace(filmId)) return null;
            foreach (var film in SpektrafilmService.Instance.Films())
            {
                if (string.Equals(film.Id, filmId, StringComparison.Ordinal)) return film.Id;
            }
            return null;
        }

        private static string? ValidateSpektrafilmPaper(string filmId, string? paperId)
        {
            if (SpektrafilmService.Instance.IsPositiveFilm(filmId)) return null;
            if (string.IsNullOrWhiteSpace(paperId)) return null;
            foreach (var paper in SpektrafilmService.Instance.Papers())
            {
                if (string.Equals(paper.Id, paperId, StringComparison.Ordinal)) return paper.Id;
            }
            return null;
        }

        /// <summary>
        /// Re-applies the persisted defaults that depend on the hardware ranges (ISO, burst length,
        /// shutter stop). Runs exactly once per session from the first <see cref="ApplyCapabilities"/>,
        /// so zoom/lens refreshes and the user's in-session edits are never overwritten.
        /// </summary>
        private void ApplyCapabilityClampedDefaults()
        {
            var camera = _settingsService?.Settings?.Camera;
            if (camera == null) return;

            BurstFrameCount = camera.BurstFrameCount;
            Iso = camera.Iso;

            if (AvailableShutterStops.Count > 0)
            {
                int closest = 0;
                double bestDiff = double.MaxValue;
                for (int i = 0; i < AvailableShutterStops.Count; i++)
                {
                    double diff = Math.Abs(AvailableShutterStops[i].Seconds - camera.ShutterSeconds);
                    if (diff < bestDiff) { bestDiff = diff; closest = i; }
                }
                _hwSettings.ShutterSeconds = AvailableShutterStops[closest].Seconds;
                ShutterStopIndex = closest;
                OnPropertyChanged(nameof(ShutterDisplayText));
            }
        }

        private static FrameGridMode ParsePersistedGridMode(string? value) =>
            Enum.TryParse<FrameGridMode>(CameraSettings.NormalizeGridMode(value), ignoreCase: true, out var mode)
                ? mode
                : FrameGridMode.RuleOfThirds;

        private static CameraFlashMode ParsePersistedFlashMode(string? value) =>
            Enum.TryParse<CameraFlashMode>(CameraSettings.NormalizeFlashMode(value), ignoreCase: true, out var mode)
                ? mode
                : CameraFlashMode.Off;

        private void ApplyCapabilities(MobileCameraCapabilities caps)
        {
            _capabilities = caps;
            _videoCapabilities = caps.Video;
            BurstFrameCount = _burstFrameCount;
            _hwSettings.LensId = caps.ActiveLensId;
            _hwSettings.ApertureFStop = caps.CurrentApertureFStop > 0.5f ? caps.CurrentApertureFStop : 1.8f;

            if (caps.PreviewWidth > 0 && caps.PreviewHeight > 0)
            {
                PreviewFrameWidth = caps.PreviewWidth;
                PreviewFrameHeight = caps.PreviewHeight;
            }

            if (_previewRenderer.UseDirectLinearSensorInput != caps.SupportsLinearTonemap)
            {
                _previewRenderer.UseDirectLinearSensorInput = caps.SupportsLinearTonemap;
                BakeRecipe();
            }

            Lenses.Clear();
            foreach (var l in caps.Lenses)
            {
                var vm = new CameraLensOptionViewModel(l)
                {
                    IsSelected = string.Equals(l.Id, caps.ActiveLensId, StringComparison.Ordinal)
                };
                Lenses.Add(vm);
            }

            BackLenses.Clear();
            foreach (var lens in Lenses)
            {
                if (!lens.IsFront) BackLenses.Add(lens);
            }

            if (!_isPinchingZoom && caps.CurrentZoomRatio > 0.05f)
            {
                CurrentZoomFactor = caps.CurrentZoomRatio;
            }
            _zoomRangeMin = caps.MinZoomRatio;
            _zoomRangeMax = caps.MaxZoomRatio;
            OnPropertyChanged(nameof(MinZoomFactor));
            OnPropertyChanged(nameof(MaxZoomFactor));
            OnPropertyChanged(nameof(IsZoomBadgeVisible));

            AvailableApertures.Clear();
            if (caps.AvailableApertures.Length > 0)
            {
                foreach (float ap in caps.AvailableApertures) AvailableApertures.Add(ap);
            }

            RebuildShutterStops(caps.MinShutterSeconds, caps.MaxShutterSeconds);

            if (!caps.SupportsRawCapture) CaptureRawDng = false;
            RestoreFocusMemoryForActiveLens(caps.ActiveLensId);

            if (!_sessionDefaultsApplied)
            {
                _sessionDefaultsApplied = true;
                ApplyCapabilityClampedDefaults();
            }

            OnPropertyChanged(nameof(SupportsManualIso));
            OnPropertyChanged(nameof(MinIso));
            OnPropertyChanged(nameof(MaxIso));
            OnPropertyChanged(nameof(SupportsManualShutter));
            OnPropertyChanged(nameof(SupportsVariableAperture));
            OnPropertyChanged(nameof(SupportsExposureCompensation));
            OnPropertyChanged(nameof(MinEvBias));
            OnPropertyChanged(nameof(MaxEvBias));
            OnPropertyChanged(nameof(SupportsManualFocus));
            OnPropertyChanged(nameof(MaxFocusDiopters));
            OnPropertyChanged(nameof(SupportsRawCapture));
            OnPropertyChanged(nameof(SupportsJpegBurst));
            OnPropertyChanged(nameof(BurstFrameCount));
            OnPropertyChanged(nameof(SupportsFlash));
            OnPropertyChanged(nameof(SupportsStabilization));
            OnPropertyChanged(nameof(CurrentVideoCapabilities));
            OnPropertyChanged(nameof(HasVideoRecordingSupport));
            OnPropertyChanged(nameof(HasMultipleLenses));
            OnPropertyChanged(nameof(HasMultipleBackLenses));
            OnPropertyChanged(nameof(HasCanFlipCamera));
            OnPropertyChanged(nameof(ApertureDisplayText));
            OnPropertyChanged(nameof(SelectedApertureFStop));
            OnPropertyChanged(nameof(IsoDisplayText));
            OnPropertyChanged(nameof(ShutterDisplayText));
            OnPropertyChanged(nameof(EvDisplayText));
            OnPropertyChanged(nameof(FocusDisplayText));
            (StartBurstCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
        }

        /// <summary>
        /// Lightweight capability refresh for a pure zoom change. Only the zoom range, the badge and the
        /// active-lens flags are touched: rebuilding the lens rows, apertures, shutter stops or the
        /// per-lens focus memory for every pinch tick is what made the preview stutter. A real lens
        /// change (physical hop during the gesture) still falls back to the full refresh.
        /// </summary>
        private void ApplyZoomUpdate(MobileCameraCapabilities caps)
        {
            if (caps == null) return;

            if (!string.Equals(_capabilities.ActiveLensId, caps.ActiveLensId, StringComparison.Ordinal))
            {
                ApplyCapabilities(caps);
                return;
            }

            bool rangeChanged = MathF.Abs(_zoomRangeMin - caps.MinZoomRatio) > 0.0001f ||
                                MathF.Abs(_zoomRangeMax - caps.MaxZoomRatio) > 0.0001f;
            _zoomRangeMin = caps.MinZoomRatio;
            _zoomRangeMax = caps.MaxZoomRatio;

            if (!_isPinchingZoom && caps.CurrentZoomRatio > 0.05f)
            {
                CurrentZoomFactor = caps.CurrentZoomRatio;
            }

            bool selectionChanged = UpdateActiveLensFlags(caps.ActiveLensId);

            if (rangeChanged)
            {
                OnPropertyChanged(nameof(MinZoomFactor));
                OnPropertyChanged(nameof(MaxZoomFactor));
            }
            if (selectionChanged)
            {
                OnPropertyChanged(nameof(IsZoomBadgeVisible));
            }
        }

        /// <summary>
        /// Moves the selection flag on the existing lens items instead of recreating them, so the lens
        /// row keeps its item instances (and its visual state) across a zoom tick.
        /// </summary>
        private bool UpdateActiveLensFlags(string activeLensId)
        {
            bool changed = false;
            foreach (var lens in Lenses)
            {
                bool selected = string.Equals(lens.Id, activeLensId, StringComparison.Ordinal);
                if (lens.IsSelected != selected)
                {
                    lens.IsSelected = selected;
                    changed = true;
                }
            }
            return changed;
        }

        private void RebuildShutterStops(double minSec, double maxSec)
        {
            double lo = minSec > 0 ? minSec : 1.0 / 8000.0;
            double hi = maxSec > lo ? maxSec : 1.0;

            AvailableShutterStops.Clear();
            foreach (var stop in StandardShutterStops)
            {
                if (stop.Seconds >= lo * 0.9 && stop.Seconds <= hi * 1.1)
                {
                    AvailableShutterStops.Add(stop);
                }
            }
            if (AvailableShutterStops.Count == 0)
            {
                AvailableShutterStops.Add(new CameraShutterStop(Math.Clamp(1.0 / 60.0, lo, hi), "1/60"));
            }

            int closest = 0;
            double bestDiff = double.MaxValue;
            for (int i = 0; i < AvailableShutterStops.Count; i++)
            {
                double diff = Math.Abs(AvailableShutterStops[i].Seconds - _hwSettings.ShutterSeconds);
                if (diff < bestDiff) { bestDiff = diff; closest = i; }
            }
            _shutterStopIndex = closest;
            OnPropertyChanged(nameof(MaxShutterStopIndex));
            OnPropertyChanged(nameof(ShutterStopIndex));
            OnPropertyChanged(nameof(ShutterDisplayText));
        }

        private void PushHardwareSettings()
        {
            _cameraService?.ApplySettings(_hwSettings);
        }

        /// <summary>Pushes the aspect crop to the GPU viewfinder (0 = default full-frame framing).</summary>
        private void ApplyAspectRatioToViewfinderHost()
        {
            _viewfinderHost?.SetAspectRatio(CameraAspectRatio.LongOverShortOrZero(_aspectRatio));
        }

        private void OnCameraFrameReceived(byte[] rawBgra, int width, int height)
        {
            if (!_isRunning || width <= 0 || height <= 0 || rawBgra == null) return;
            int needed = width * height * 4;
            if (rawBgra.Length < needed) return;
            if (Interlocked.CompareExchange(ref _frameProcessingBusy, 1, 0) != 0) return;

            // Preview quality only decides how many pixels this CPU path grades and uploads.
            // "Auto"/"High" keep the platform frame size untouched (today's behaviour).
            var target = PreviewQualityMath.TargetSize(width, height, PreviewQuality);
            int workWidth = target.Width;
            int workHeight = target.Height;
            int workBytes = workWidth * workHeight * 4;

            byte[]? srcCopy = null;
            try
            {
                srcCopy = ArrayPool<byte>.Shared.Rent(needed);
                Buffer.BlockCopy(rawBgra, 0, srcCopy, 0, needed);
            }
            catch
            {
                if (srcCopy != null) ArrayPool<byte>.Shared.Return(srcCopy);
                Interlocked.Exchange(ref _frameProcessingBusy, 0);
                return;
            }

            _ = Task.Run(() =>
            {
                byte[]? rentedForUi = null;
                byte[]? decimated = null;
                try
                {
                    if (!_isRunning) return;

                    byte[] gradedSource = srcCopy;
                    if (workWidth != width || workHeight != height)
                    {
                        decimated = ArrayPool<byte>.Shared.Rent(workBytes);
                        PreviewQualityMath.DecimateBgra(srcCopy, width, height, decimated, workWidth, workHeight);
                        gradedSource = decimated;
                    }

                    if (_gradedFrameBuf == null || _gradedFrameBuf.Length != workBytes)
                    {
                        _gradedFrameBuf = new byte[workBytes];
                    }

                    bool showHistogram = Volatile.Read(ref _showHistogram);
                    // Bin only when the next UI update is due: the pending slot already
                    // holds a frame at most one throttle interval old, so a skipped
                    // frame costs nothing visible.
                    PreviewHistogram? histogram =
                        showHistogram && _histogramPublisher.IsUpdateDue(Environment.TickCount64)
                            ? _previewHistogram
                            : null;
                    if (!CameraPreviewEngineRouter.TryApply(
                            _recipe.RenderingEngine, _fotufilmPreviewLut.Current,
                            _spektrafilmPreviewLut.Current,
                            _fotufilmPreviewRenderer, gradedSource, workWidth, workHeight,
                            _gradedFrameBuf, histogram, dither: true))
                    {
                        _previewRenderer.ApplyToPreviewBgra(
                            gradedSource, workWidth, workHeight, _gradedFrameBuf, histogram, dither: true);
                    }
                    if (histogram != null) PublishHistogramIfDue();

                    // Geometry only: centre-crop the graded preview to the capture aspect so the
                    // CPU viewfinder framing matches the still. The HUD applies the same crop to
                    // the frame size it reads from PreviewFrameWidth/Height (kept full-frame).
                    byte[] previewBytes = _gradedFrameBuf;
                    int previewWidth = workWidth;
                    int previewHeight = workHeight;
                    if (!CameraAspectRatio.IsDefault(_aspectRatio))
                    {
                        var cropped = CameraAspectRatio.CropBgra(_gradedFrameBuf, workWidth, workHeight, _aspectRatio);
                        previewBytes = cropped.Bytes;
                        previewWidth = cropped.Width;
                        previewHeight = cropped.Height;
                    }
                    int previewBytesLength = previewWidth * previewHeight * 4;
                    rentedForUi = ArrayPool<byte>.Shared.Rent(previewBytesLength);
                    Buffer.BlockCopy(previewBytes, 0, rentedForUi, 0, previewBytesLength);
                    byte[] frameBytes = rentedForUi;
                    rentedForUi = null;

                    Dispatcher.UIThread.Post(() =>
                    {
                        try
                        {
                            if (!_isRunning) return;

                            _viewfinderPoolIdx ^= 1;
                            var wb = _viewfinderPool[_viewfinderPoolIdx];
                            if (wb == null ||
                                wb.PixelSize.Width != previewWidth ||
                                wb.PixelSize.Height != previewHeight)
                            {
                                wb?.Dispose();
                                wb = new WriteableBitmap(
                                    new PixelSize(previewWidth, previewHeight),
                                    new Vector(96, 96),
                                    PixelFormat.Bgra8888,
                                    AlphaFormat.Opaque);
                                _viewfinderPool[_viewfinderPoolIdx] = wb;
                            }

                            using (var fb = wb.Lock())
                            {
                                int rowBytes = previewWidth * 4;
                                if (fb.RowBytes == rowBytes)
                                {
                                    Marshal.Copy(frameBytes, 0, fb.Address, previewBytesLength);
                                }
                                else
                                {
                                    for (int y = 0; y < previewHeight; y++)
                                    {
                                        Marshal.Copy(frameBytes, y * rowBytes, fb.Address + y * fb.RowBytes, Math.Min(rowBytes, fb.RowBytes));
                                    }
                                }
                            }

                            ViewfinderBitmap = wb;
                            PreviewFrameWidth = workWidth;
                            PreviewFrameHeight = workHeight;
                        }
                        catch
                        {
                            // Guard UI dispatcher frame upload against teardown races
                        }
                        finally
                        {
                            ArrayPool<byte>.Shared.Return(frameBytes);
                        }
                    }, DispatcherPriority.Render);
                }
                catch
                {
                    if (rentedForUi != null)
                    {
                        ArrayPool<byte>.Shared.Return(rentedForUi);
                    }
                }
                finally
                {
                    if (decimated != null) ArrayPool<byte>.Shared.Return(decimated);
                    ArrayPool<byte>.Shared.Return(srcCopy);
                    Interlocked.Exchange(ref _frameProcessingBusy, 0);
                }
            });
        }

        private void UpdateLastCapturedPreview(string jpegPath)
        {
            Task.Run(() =>
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(jpegPath) || !File.Exists(jpegPath)) return;
                    using var stream = File.OpenRead(jpegPath);
                    using var codec = SkiaSharp.SKCodec.Create(stream);
                    if (codec == null) return;

                    int maxDim = Math.Max(1, Math.Max(codec.Info.Width, codec.Info.Height));
                    float scale = Math.Min(1f, 192f / maxDim);
                    var scaledInfo = codec.GetScaledDimensions(scale);
                    var decodeInfo = new SkiaSharp.SKImageInfo(
                        Math.Max(1, scaledInfo.Width),
                        Math.Max(1, scaledInfo.Height),
                        SkiaSharp.SKColorType.Bgra8888,
                        SkiaSharp.SKAlphaType.Opaque);

                    using var bmp = SkiaSharp.SKBitmap.Decode(codec, decodeInfo);
                    if (bmp == null) return;
                    using var scaled = bmp.Resize(
                        new SkiaSharp.SKImageInfo(96, 96, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Opaque),
                        new SkiaSharp.SKSamplingOptions(SkiaSharp.SKFilterMode.Linear, SkiaSharp.SKMipmapMode.Linear));
                    if (scaled == null) return;

                    int thumbW = scaled.Width;
                    int thumbH = scaled.Height;
                    byte[] bytes = scaled.Bytes;
                    if (thumbW <= 0 || thumbH <= 0 || bytes.Length == 0) return;

                    Dispatcher.UIThread.Post(() =>
                    {
                        try
                        {
                            var wb = new WriteableBitmap(
                                new PixelSize(thumbW, thumbH),
                                new Vector(96, 96),
                                PixelFormat.Bgra8888,
                                AlphaFormat.Opaque);
                            using (var fb = wb.Lock())
                            {
                                int rowBytes = thumbW * 4;
                                if (fb.RowBytes == rowBytes)
                                {
                                    Marshal.Copy(bytes, 0, fb.Address, Math.Min(bytes.Length, fb.RowBytes * thumbH));
                                }
                                else
                                {
                                    for (int y = 0; y < thumbH; y++)
                                    {
                                        Marshal.Copy(bytes, y * rowBytes, fb.Address + y * fb.RowBytes, Math.Min(rowBytes, fb.RowBytes));
                                    }
                                }
                            }
                            LastCapturedThumbnail = wb;
                        }
                        catch { }
                    });
                }
                catch { }
            });
        }

        /// <summary>
        /// Frame-worker side of the histogram handoff: stores the newest bins and,
        /// at most once per <see cref="CameraHistogramPublisher.MinIntervalMs"/>,
        /// schedules one UI post. The slot is latest-wins, so a slow UI thread
        /// never builds a backlog.
        /// </summary>
        private void PublishHistogramIfDue()
        {
            if (!_histogramPublisher.TryStore(_previewHistogram, Environment.TickCount64)) return;
            Dispatcher.UIThread.Post(_applyPendingHistogramAction, DispatcherPriority.Render);
        }

        /// <summary>
        /// UI side of the histogram handoff: rebuilds the four channel polygons from
        /// the latest pending bins. Always takes the pending slot so the in-flight
        /// flag is released even when the camera or the overlay has gone away.
        /// </summary>
        private void ApplyPendingHistogram()
        {
            if (!_histogramPublisher.TryTake(_histogramTake)) return;
            if (!_isRunning || !Volatile.Read(ref _showHistogram)) return;
            ApplyHistogramToOverlay(_histogramTake);
        }

        /// <summary>
        /// UI-side overlay update: rebuilds the four channel polygons in place and
        /// raises their cached change notifications. Also the headless seam the
        /// allocation contract drives directly.
        /// </summary>
        internal void ApplyHistogramToOverlay(PreviewHistogram bins)
        {
            _histogramDisplay.Update(bins);
            OnPropertyChanged(HistLumaPointsArgs);
            OnPropertyChanged(HistRedPointsArgs);
            OnPropertyChanged(HistGreenPointsArgs);
            OnPropertyChanged(HistBluePointsArgs);
            if (!_hasHistogramData) HasHistogramData = true;
        }

        /// <summary>Drops the previous session's histogram at start; the next bin set repopulates it.</summary>
        private void ResetHistogramOverlay()
        {
            if (!_hasHistogramData) return;
            HasHistogramData = false;
        }

        public void RefreshLutOptions()
        {
            BuildFilmOptions();
            RebuildRailOptions();
            OnPropertyChanged(nameof(ActiveFilmName));
            OnPropertyChanged(nameof(ActiveFilmShortTag));
            _previewRenderer.RebuildCompositeLut(_recipe);
        }

        private void BuildFilmOptions()
        {
            FilmOptions.Clear();
            foreach (var spec in OfficialLutService.OfficialSpecs)
            {
                bool installed = _lutService.ResolveLutFilePath(spec.Id) != null;
                FilmOptions.Add(new EditorFilmOption(spec.Id, spec.DisplayName, spec.ShortTag, spec.Description, true, installed)
                {
                    IsSelected = spec.Id == _recipe.FilmProfile
                });
            }
            FilmOptions.Add(new EditorFilmOption(FilmProfileId.Neutral, "Natural RAW", "RAW", "Standard un-graded profile", false, true)
            {
                IsSelected = _recipe.FilmProfile == FilmProfileId.Neutral
            });

            var customLuts = _lutService.GetCustomLuts();
            if (customLuts.Count > 0)
            {
                FilmOptions.Add(new EditorFilmOption(
                    FilmProfileId.CustomLut,
                    Localization.LocalizationManager.Tr("EditorCustomSectionHeader"),
                    "LUT",
                    string.Empty,
                    requiresOfficialLut: false,
                    isInstalled: true,
                    customLutId: null,
                    isSectionHeader: true));

                foreach (var spec in customLuts)
                {
                    FilmOptions.Add(new EditorFilmOption(
                        FilmProfileId.CustomLut,
                        spec.DisplayName,
                        "LUT",
                        $"{spec.GridSize}³ custom LUT",
                        requiresOfficialLut: false,
                        isInstalled: true,
                        customLutId: spec.Id)
                    {
                        IsSelected = _recipe.FilmProfile == FilmProfileId.CustomLut &&
                                     string.Equals(_recipe.CustomLutId, spec.Id, StringComparison.OrdinalIgnoreCase)
                    });
                }
            }
        }

        private readonly object _disposeLock = new();
        private Task? _disposeTask;

        /// <summary>
        /// Synchronous entry point for existing owners (using var in tests and hosts that cannot
        /// await). Teardown is ordered and runs once: cancel synchronously, stop the session,
        /// drain queued capture jobs, then dispose the platform service and shared resources.
        /// Callers that can await should use <see cref="DisposeAsync"/> so they can observe it.
        /// </summary>
        public void Dispose()
        {
            _ = DisposeAsyncCore();
        }

        public ValueTask DisposeAsync() => new(DisposeAsyncCore());

        private Task DisposeAsyncCore()
        {
            lock (_disposeLock)
            {
                _disposeTask ??= TeardownAsync();
                return _disposeTask;
            }
        }

        private async Task TeardownAsync()
        {
            _settingsService?.FlushPendingSave();
            // Cancel everything synchronously first so nothing can hand new work to services
            // that are about to be disposed.
            _sessionWanted = false;
            Interlocked.Increment(ref _lifecycleGeneration);
            CancelSessionRecovery();
            CancelSelfTimer();
            try { _sessionCts?.Cancel(); } catch (ObjectDisposedException) { }
            try { _burstCts?.Cancel(); } catch (ObjectDisposedException) { }
            try { _recordingTimerCts?.Cancel(); } catch (ObjectDisposedException) { }
            DisposeFotufilmControls();
            DisposeSpektrafilmControls();

            try
            {
                // The session stop must finish before the service is disposed, and queued capture
                // jobs must finish (their awaiters released) before the queue and service go away.
                await StopCameraSessionAsync().ConfigureAwait(false);
                await _captureQueue.DrainAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[PhotoCamera] Dispose teardown failed: {ex}");
            }

            try
            {
                ApplyBurstStatus(() =>
                {
                    ViewfinderBitmap = null;
                    for (int i = 0; i < _viewfinderPool.Length; i++)
                    {
                        _viewfinderPool[i]?.Dispose();
                        _viewfinderPool[i] = null;
                    }
                });
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[PhotoCamera] Viewfinder disposal failed: {ex}");
            }

            _captureQueue.Dispose();
            _cameraService?.Dispose();
            _sessionCts?.Dispose();
            _sessionCts = null;
            _burstCts?.Dispose();
            _burstCts = null;
            _selfTimerCts?.Dispose();
            _selfTimerCts = null;
            _recordingTimerCts?.Dispose();
            _recordingTimerCts = null;
            try { _sessionGate.Dispose(); } catch (ObjectDisposedException) { }
        }
    }
}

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
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using Fujify.Common;
using Fujify.Diagnostics;
using Fujify.Localization;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using SkiaSharp;

namespace Fujify.ViewModels
{
    public enum EditorWorkMode
    {
        FilmRecipe,
        FullEditor
    }

    public sealed class EditorFilmOption : ViewModelBase
    {
        public FilmProfileId Id { get; }
        public string? CustomLutId { get; }
        public bool IsCustomLut => Id == FilmProfileId.CustomLut && !string.IsNullOrWhiteSpace(CustomLutId);
        public bool IsSectionHeader { get; }
        public bool IsSelectable => !IsSectionHeader;
        public string DisplayName { get; }
        public string ShortTag { get; }
        public string Description { get; }
        public bool RequiresOfficialLut { get; }

        private bool _isSelected;
        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }

        internal byte[]? CachedCompareJpeg { get; set; }
        internal string? CachedCompareKey { get; set; }
        internal Points? CachedCompareHistL { get; set; }
        internal Points? CachedCompareHistR { get; set; }
        internal Points? CachedCompareHistG { get; set; }
        internal Points? CachedCompareHistB { get; set; }
        internal Stack<RawEditParameters> UndoHistory { get; } = new();
        internal Stack<RawEditParameters> RedoHistory { get; } = new();

        private bool _isInstalled;
        public bool IsInstalled
        {
            get => _isInstalled;
            set
            {
                if (SetProperty(ref _isInstalled, value))
                {
                    OnPropertyChanged(nameof(IsUnavailable));
                    OnPropertyChanged(nameof(DropdownItemOpacity));
                }
            }
        }

        public bool IsUnavailable => RequiresOfficialLut && !IsInstalled;
        public double DropdownItemOpacity => IsUnavailable ? 0.5 : 1.0;

        private WriteableBitmap? _thumbnailPreview;
        public WriteableBitmap? ThumbnailPreview
        {
            get => _thumbnailPreview;
            set
            {
                if (SetProperty(ref _thumbnailPreview, value))
                {
                    OnPropertyChanged(nameof(HasThumbnailPreview));
                }
            }
        }

        public bool HasThumbnailPreview => _thumbnailPreview != null;

        public EditorFilmOption(
            FilmProfileId id,
            string displayName,
            string shortTag,
            string description,
            bool requiresOfficialLut,
            bool isInstalled,
            string? customLutId = null,
            bool isSectionHeader = false)
        {
            Id = id;
            CustomLutId = customLutId;
            IsSectionHeader = isSectionHeader;
            DisplayName = displayName;
            ShortTag = shortTag;
            Description = description;
            RequiresOfficialLut = requiresOfficialLut;
            _isInstalled = isInstalled;
        }
    }

    public sealed class SavedFilmRecipeItem : ViewModelBase
    {
        public SavedFilmRecipe Model { get; }
        public string Id => Model.Id;
        public string Name => Model.Name;
        public string FilmTag => Model.FilmTag;
        public string GroupName => Model.GroupName;
        public bool HasGroupName => !string.IsNullOrWhiteSpace(Model.GroupName);

        private bool _isActive;
        public bool IsActive
        {
            get => _isActive;
            set => SetProperty(ref _isActive, value);
        }

        public string SummaryText { get; }

        public SavedFilmRecipeItem(SavedFilmRecipe model, string filmDisplayName)
        {
            Model = model;
            string prefix = !string.IsNullOrWhiteSpace(model.GroupName)
                ? $"[{model.GroupName}] "
                : string.Empty;
            string sourceNote = model.SourceFormat is "XMP" or "LRTEMPLATE"
                ? $" • LR {model.SourceFormat}"
                : string.Empty;
            SummaryText = MathF.Abs(model.Parameters.ExposureEv) > 0.05f
                ? $"{prefix}{filmDisplayName} • {model.Parameters.ExposureEv:+0.0;-0.0;0.0} EV{sourceNote}"
                : $"{prefix}{filmDisplayName}{sourceNote}";
        }
    }

    public sealed class EditorPhotoItem : ViewModelBase, IDisposable
    {
        public string FilePath { get; }
        public string FileName => Path.GetFileName(FilePath);
        public RawEditParameters EditParameters { get; set; } = new();
        public float BaseLiftEv { get; set; }
        public int FujiDevelopmentDr { get; set; } = 100;
        public float AsShotKelvin { get; set; } = 5500f;
        public float AsShotTint { get; set; }
        public bool HasInitializedRecipe { get; set; }
        public bool HasRestoredFromCatalog { get; set; }
        public string DetectedCameraMake { get; set; } = string.Empty;
        public string DetectedCameraModel { get; set; } = string.Empty;
        public string DetectedLensRawName { get; set; } = string.Empty;
        public string MatchedLensMaker { get; set; } = string.Empty;
        public string MatchedLensModel { get; set; } = string.Empty;
        public float MatchedCropFactor { get; set; } = 1.0f;
        /// <summary>S-L4: the GreyCard database's match quality: exact,
        /// approximate, from_body or none. An approximate name is shown
        /// and applied only when the user picks it.</summary>
        public string LensMatchQuality { get; set; } = string.Empty;
        public float DetectedFocalLengthMm { get; set; } = 50f;
        public float DetectedAperture { get; set; } = 2.8f;
        public bool HasMatchedLensProfile => !string.IsNullOrWhiteSpace(MatchedLensMaker) && !string.IsNullOrWhiteSpace(MatchedLensModel);

        private string _cameraInfo = string.Empty;
        public string CameraInfo
        {
            get => _cameraInfo;
            set => SetProperty(ref _cameraInfo, value);
        }

        private Bitmap? _thumbnail;
        public Bitmap? Thumbnail
        {
            get => _thumbnail;
            set => SetProperty(ref _thumbnail, value);
        }

        private bool _isSelected;
        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }

        private bool _isActive;
        public bool IsActive
        {
            get => _isActive;
            set => SetProperty(ref _isActive, value);
        }

        internal byte[]? CachedCompareJpeg { get; set; }
        internal string? CachedCompareKey { get; set; }
        internal Points? CachedCompareHistL { get; set; }
        internal Points? CachedCompareHistR { get; set; }
        internal Points? CachedCompareHistG { get; set; }
        internal Points? CachedCompareHistB { get; set; }
        internal Stack<RawEditParameters> UndoHistory { get; } = new();
        internal Stack<RawEditParameters> RedoHistory { get; } = new();

        /// <summary>Cancels a still-queued filmstrip thumbnail/metadata load when the item is removed.</summary>
        internal CancellationTokenSource ThumbnailLoadCts { get; } = new();

        public EditorPhotoItem(string filePath)
        {
            FilePath = filePath;
        }

        public void Dispose()
        {
            try
            {
                ThumbnailLoadCts.Cancel();
                ThumbnailLoadCts.Dispose();
            }
            catch { }

            var thumb = _thumbnail;
            _thumbnail = null;
            if (thumb != null && !ReferenceEquals(thumb, ThumbnailService.CachedPlaceholder))
            {
                thumb.Dispose();
            }
        }
    }

    public sealed partial class PhotoEditorViewModel : ViewModelBase
    {
        private static readonly JsonSerializerOptions RecipeJsonOptions = new()
        {
            WriteIndented = true
        };

        private static readonly HashSet<string> SupportedRawExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".dng", ".cr2", ".cr3", ".crw", ".erf", ".raf", ".3fr", ".kdc", ".dcs", ".dcr", ".iiq", ".mos",
            ".mef", ".mrw", ".nef", ".nrw", ".orf", ".rw2", ".pef", ".srw", ".arw", ".srf", ".sr2", ".raw", ".rwl", ".ori"
        };

        private readonly IDialogService _dialogService;
        private readonly IThumbnailService _thumbnailService;
        private readonly IMetadataService _metadataService;
        private readonly ISettingsService? _settingsService;
        private readonly PhotoCatalogService _catalogService;
        private IRenderEngine _renderEngineSeam;
        private readonly OfficialLutService _lutService;
        private CancellationTokenSource? _lutPrewarmCts;

        public PhotoCatalogService CatalogService => _catalogService;
        public bool IsRenderEngineFallbackActive => !_renderEngineSeam.Capabilities.IsAvailable;
        public string? RenderEngineFallbackReason => _renderEngineSeam.Capabilities.FallbackReason;

        private DecodedLinearRaw? _activeDecodedRaw;
        private DecodedLinearRaw? _activePreviewRaw;
        private DecodedLinearRaw? _activeDisplayRaw;
        private DecodedLinearRaw? _activeFullRaw;
        private IOpenImage? _activeSeamFullImage;
        private IOpenImage? _activeSeamDisplayImage;
        private IOpenImage? _activePreviewOpenImage;
        private IOpenImage? _activeFullOpenImage;
        private string? _activeDecodedPath;
        private int _viewportPhysW;
        private int _viewportPhysH;
        private readonly object _ctsLock = new();
        private CancellationTokenSource? _decodeCts;
        private CancellationTokenSource? _renderCts;
        private Task? _decodeTask;
        // Filmstrip metadata + thumbnail decodes are bounded: opening a folder used to start
        // one unbounded thread-pool task per photo (each reading an embedded JPEG).
        private readonly SemaphoreSlim _thumbnailLoadGate = new(3, 3);
        private long _renderGeneration;
        private bool _suppressRender;
        private RawEditParameters? _copiedRecipe;
        private bool _suppressWbPresetChange;
        private string? _lastUndoGroupKey;
        private DateTime _lastUndoPushUtc = DateTime.MinValue;

        private WriteableBitmap? _cachedCompareBitmap;
        private string? _cachedCompareKey;
        private WriteableBitmap? _cachedGradedBitmap;
        private Points? _cachedGradedHistL;
        private Points? _cachedGradedHistR;
        private Points? _cachedGradedHistG;
        private Points? _cachedGradedHistB;
        private string? _cachedGradedTimingText;

        // IR-003/IR-004: replaced bitmaps are released one UI turn later, and
        // only when no live owner below still references them.
        private readonly BitmapRetiree _bitmapRetiree;

        private bool IsBitmapStillReferenced(WriteableBitmap? bitmap)
        {
            if (bitmap == null)
            {
                return false;
            }
            if (ReferenceEquals(bitmap, _previewBitmap) ||
                ReferenceEquals(bitmap, _roiPreviewBitmap) ||
                ReferenceEquals(bitmap, _fitFrameBitmap) ||
                ReferenceEquals(bitmap, _cachedCompareBitmap) ||
                ReferenceEquals(bitmap, _cachedGradedBitmap) ||
                ReferenceEquals(bitmap, _scopeBitmap) ||
                ReferenceEquals(bitmap, _beforePreviewBitmap) ||
                ReferenceEquals(bitmap, _compareCandidateBitmap) ||
                ReferenceEquals(bitmap, _referenceBitmap) ||
                ReferenceEquals(bitmap, _retouchSource?.Bitmap))
            {
                return true;
            }
            foreach (WriteableBitmap? slot in _scopeSlots)
            {
                if (ReferenceEquals(bitmap, slot))
                {
                    return true;
                }
            }
            foreach (WriteableBitmap? slot in _dragWbPool)
            {
                if (ReferenceEquals(bitmap, slot))
                {
                    return true;
                }
            }
            foreach (WriteableBitmap? slot in _settleWbPool)
            {
                if (ReferenceEquals(bitmap, slot))
                {
                    return true;
                }
            }
            foreach (EditorFilmOption option in FilmOptions)
            {
                if (ReferenceEquals(bitmap, option.ThumbnailPreview))
                {
                    return true;
                }
            }
            return false;
        }

        private void SetCachedCompareBitmap(WriteableBitmap? value)
        {
            WriteableBitmap? old = _cachedCompareBitmap;
            _cachedCompareBitmap = value;
            if (!ReferenceEquals(old, value))
            {
                _bitmapRetiree.RetireIfUnreferenced(old);
            }
        }

        private void SetCachedGradedBitmap(WriteableBitmap? value)
        {
            WriteableBitmap? old = _cachedGradedBitmap;
            _cachedGradedBitmap = value;
            if (!ReferenceEquals(old, value))
            {
                _bitmapRetiree.RetireIfUnreferenced(old);
            }
        }

        private readonly object _lensCacheLock = new();
        private DecodedLinearRaw? _cachedLensPreviewRaw;
        private string? _cachedLensPreviewKey;
        private DecodedLinearRaw? _cachedLensFullRaw;
        private string? _cachedLensFullKey;

        private CancellationTokenSource? _thumbCts;
        private long _thumbGeneration;
        private string? _lastRenderedThumbParamsKey;

        public Func<Avalonia.Controls.Window?>? OwnerWindowResolver { get; set; }

        public ObservableCollection<EditorPhotoItem> Photos { get; } = new();
        public ObservableCollection<EditorFilmOption> FilmOptions { get; } = new();
        public ObservableCollection<LensfunProfileItem> FilteredLensProfiles { get; } = new();
        /// <summary>S-L4: picker rows that are Adobe profiles, by file name.</summary>
        private readonly Dictionary<LensfunProfileItem, string> _lcpFiles = new();
        public ObservableCollection<SavedFilmRecipeItem> SavedRecipes { get; } = new();
        public ObservableCollection<SavedFilmRecipeItem> FilmRecipesList { get; } = new();
        public ObservableCollection<SavedFilmRecipeItem> EditorPresetsList { get; } = new();

        public PhotoEditorViewModel(
            IDialogService dialogService,
            IThumbnailService thumbnailService,
            IMetadataService metadataService,
            OfficialLutService? lutService = null,
            ISettingsService? settingsService = null,
            PhotoCatalogService? catalogService = null,
            IRenderEngine? renderEngineSeam = null)
        {
            _bitmapRetiree = new BitmapRetiree(IsBitmapStillReferenced);
            _dialogService = dialogService;
            _thumbnailService = thumbnailService;
            _metadataService = metadataService;
            _settingsService = settingsService;
            if (catalogService != null)
            {
                _catalogService = catalogService;
            }
            else if (_settingsService is SettingsService ss)
            {
                string? dir = Path.GetDirectoryName(ss.SettingsFilePath);
                string defaultDir = SettingsService.GetDefaultSettingsDirectory();
                bool isCustomTestDir = !string.IsNullOrEmpty(dir) &&
                                       !dir.StartsWith(defaultDir, StringComparison.OrdinalIgnoreCase);
                string? catPath = isCustomTestDir ? Path.Combine(dir!, "editor-catalog.json") : null;
                _catalogService = new PhotoCatalogService(catPath, persistToDisk: true);
            }
            else
            {
                _catalogService = new PhotoCatalogService(persistToDisk: false);
            }
            _isCompactView = _settingsService?.Settings.EditorCompactView ?? false;
            _lutService = lutService ?? new OfficialLutService();
            // The seam is created once: a caller that supplies an engine
            // (tests, alternate hosts) must not leave a factory engine behind.
            _renderEngineSeam = renderEngineSeam ?? RenderEngineFactory.Create(_settingsService?.Settings);
            _sections = new EditorSectionsController(this);
            _sections.PropertyChanged += OnSectionsPropertyChanged;
            _retouch = new EditorRetouchController(this);
            _retouch.PropertyChanged += OnRetouchPropertyChanged;
            _mask = new EditorMaskController(this);
            _mask.PropertyChanged += OnMaskPropertyChanged;
            _export = new EditorExportController(this);
            _export.PropertyChanged += OnExportPropertyChanged;
            _export.LoadExportDefaultsFromSettings();
            InitializeControlSupport(_renderEngineSeam);
            if (IsRenderEngineFallbackActive)
            {
                StatusMessage = RenderEngineFallbackReason ?? string.Empty;
            }

            BuildFilmOptions();
            RefreshLutStatus();
            _lutPrewarmCts = new CancellationTokenSource();
            _ = _lutService.PrewarmAllInstalledLutsAsync(_lutPrewarmCts.Token);

            OpenFilesCommand = new AsyncRelayCommand(ExecuteOpenFilesAsync);
            OpenFolderCommand = new AsyncRelayCommand(ExecuteOpenFolderAsync);
            RemovePhotoCommand = new RelayCommand<EditorPhotoItem>(ExecuteRemovePhoto);
            SelectPhotoCommand = new RelayCommand<EditorPhotoItem>(item =>
            {
                if (item != null) SelectPhotoFromFilmstrip(item, ctrlPressed: false, shiftPressed: false);
            });
            ClearFilmstripSelectionCommand = new RelayCommand(ClearFilmstripSelection, () => HasMultiSelection);
            SelectAllFilmstripCommand = new RelayCommand(SelectAllFilmstrip, () => HasPhotos);
            RevealPhotoInExplorerCommand = new RelayCommand<EditorPhotoItem>(
                item =>
                {
                    var target = item ?? SelectedPhoto;
                    if (target != null) CrossPlatformLauncher.RevealFileInFolder(target.FilePath);
                },
                item => (item ?? SelectedPhoto) != null);
            OpenPhotoWithCommand = new RelayCommand<EditorPhotoItem>(
                item =>
                {
                    var target = item ?? SelectedPhoto;
                    if (target != null) CrossPlatformLauncher.OpenWith(target.FilePath);
                },
                item => (item ?? SelectedPhoto) != null);
            ShowPhotoPropertiesCommand = new RelayCommand<EditorPhotoItem>(
                item =>
                {
                    var target = item ?? SelectedPhoto;
                    if (target != null) CrossPlatformLauncher.ShowFileProperties(target.FilePath);
                },
                item => (item ?? SelectedPhoto) != null);
            PinPhotoAsReferenceCommand = new RelayCommand<EditorPhotoItem>(
                item =>
                {
                    var target = item ?? SelectedPhoto;
                    if (target == null) return;
                    ReferencePhoto = target;
                    _ = RenderSecondaryPaneAsync(target, isReferencePane: true);
                    StatusMessage = $"Pinned '{target.FileName}' as Reference.";
                },
                item => (item ?? SelectedPhoto) != null);
            ResetPhotosEditsCommand = new RelayCommand<EditorPhotoItem>(
                ExecuteResetPhotosEdits,
                item => (item ?? SelectedPhoto) != null);
            RemoveContextPhotosCommand = new RelayCommand<EditorPhotoItem>(
                ExecuteRemoveContextPhotos,
                item => (item ?? SelectedPhoto) != null);
            SelectFilmCommand = new RelayCommand<EditorFilmOption>(opt =>
            {
                if (opt != null && !opt.IsSectionHeader) SelectFilmProfile(opt.Id, opt.CustomLutId);
            });

            AutoExposureCommand = new RelayCommand(ExecuteAutoExposure, () => _activeDecodedRaw != null);
            ResetWbCommand = new RelayCommand(ExecuteResetWb, () => SelectedPhoto != null);
            ResetAllCommand = new RelayCommand(ExecuteResetAll, () => SelectedPhoto != null);
            UndoCommand = new RelayCommand(ExecuteUndo, () => CanUndo);
            RedoCommand = new RelayCommand(ExecuteRedo, () => CanRedo);
            SetEditorModeCommand = new RelayCommand<string>(val =>
            {
                if (Enum.TryParse<EditorWorkMode>(val, true, out var mode))
                {
                    WorkMode = mode;
                }
            });
            ToggleCompareCommand = new RelayCommand(() => IsComparingOriginal = !IsComparingOriginal, () => _activeDecodedRaw != null);

            ZoomInCommand = new RelayCommand(() => StepZoom(1.25));
            ZoomOutCommand = new RelayCommand(() => StepZoom(1.0 / 1.25));
            ZoomFitCommand = new RelayCommand(() => IsFitZoom = true);
            Zoom100Command = new RelayCommand(() => SetCustomZoom(1.0));

            CopyRecipeCommand = new AsyncRelayCommand(ExecuteCopyRecipeAsync, () => SelectedPhoto != null);
            PasteRecipeCommand = new AsyncRelayCommand(ExecutePasteRecipeAsync, () => SelectedPhoto != null);
            ToggleSaveRecipePromptCommand = new RelayCommand(ExecuteToggleSaveRecipePrompt, () => SelectedPhoto != null);
            ConfirmSaveRecipeCommand = new RelayCommand(ExecuteConfirmSaveRecipe, () => SelectedPhoto != null);
            CancelSaveRecipeCommand = new RelayCommand(() => IsSaveRecipePromptOpen = false);
            ApplySavedRecipeCommand = new RelayCommand<SavedFilmRecipeItem>(ExecuteApplySavedRecipe);
            DeleteSavedRecipeCommand = new RelayCommand<SavedFilmRecipeItem>(ExecuteDeleteSavedRecipe);
            ToggleRecipesSectionCommand = new RelayCommand(() => IsRecipesSectionExpanded = !IsRecipesSectionExpanded);
            OpenImportTextRecipeModalCommand = new AsyncRelayCommand(ExecuteOpenImportTextRecipeModalAsync);
            CloseImportTextRecipeModalCommand = new RelayCommand(() => IsImportTextRecipeModalOpen = false);
            PasteClipboardIntoImportTextCommand = new AsyncRelayCommand(ExecutePasteClipboardIntoImportTextAsync);
            ApplyImportedTextRecipeCommand = new RelayCommand(() => ExecuteApplyImportedTextRecipe(saveAsPreset: false), () => SelectedPhoto != null && CanApplyImportedTextRecipe);
            SaveAndApplyImportedTextRecipeCommand = new RelayCommand(() => ExecuteApplyImportedTextRecipe(saveAsPreset: true), () => CanApplyImportedTextRecipe);
            ImportLightroomPresetsCommand = new AsyncRelayCommand(ExecuteImportLightroomPresetsAsync);
            ResetActivePresetAmountCommand = new RelayCommand(() => ActivePresetAmount = 100.0, () => HasActiveSavedRecipe);
            LoadSavedRecipesFromSettings();

            _export.InitExportCommands();
            SetScopeModeCommand = new RelayCommand<string>(val =>
            {
                if (Enum.TryParse<ScopeKind>(val, true, out var kind))
                {
                    ScopeMode = kind;
                }
            });

            ToggleLutSetupCommand = new RelayCommand(() => IsLutSetupOpen = !IsLutSetupOpen);
            CloseLutSetupCommand = new RelayCommand(() => IsLutSetupOpen = false);
            OpenOfficialLutPageCommand = new RelayCommand(() => CrossPlatformLauncher.OpenUrl(OfficialLutService.OfficialDownloadPageUrl));
            InstallLutZipCommand = new AsyncRelayCommand(ExecuteInstallLutZipAsync);
            InstallLutFolderCommand = new AsyncRelayCommand(ExecuteInstallLutFolderAsync);
            ImportCustomLutCommand = new AsyncRelayCommand(ExecuteImportCustomLutAsync);

            SetDynamicRangeCommand = new RelayCommand<string>(val =>
            {
                if (int.TryParse(val, out int dr) && dr is 100 or 200 or 400)
                {
                    DynamicRange = dr;
                }
            });
            SetMonoFilterCommand = new RelayCommand<string>(val =>
            {
                if (Enum.TryParse<MonoColorFilter>(val, true, out var filter))
                {
                    MonoFilter = filter;
                }
            });
            SetColorChromeCommand = new RelayCommand<string>(val =>
            {
                if (Enum.TryParse<EffectStrength>(val, true, out var s)) ColorChrome = s;
            });
            SetColorChromeBlueCommand = new RelayCommand<string>(val =>
            {
                if (Enum.TryParse<EffectStrength>(val, true, out var s)) ColorChromeBlue = s;
            });
            SetGrainCommand = new RelayCommand<string>(val =>
            {
                if (Enum.TryParse<EffectStrength>(val, true, out var s)) Grain = s;
            });
            SetGrainSizeCommand = new RelayCommand<string>(val =>
            {
                if (Enum.TryParse<GrainSizeOption>(val, true, out var gs)) GrainSize = gs;
            });
            InitColorAndDetailCommands();
            InitGeometryAndViewCommands();
            InitRetouchAndBlurCommands();
            InitSectionCommands();
            SetCurveChannelCommand = new RelayCommand<string>(val =>
            {
                if (Enum.TryParse<ToneCurveChannel>(val, true, out var ch)) ActiveCurveChannel = ch;
            });
            ResetCurveCommand = new RelayCommand(ExecuteResetActiveCurve, () => SelectedPhoto != null);
            SetLensCorrectionModeCommand = new RelayCommand<string>(val =>
            {
                if (Enum.TryParse<LensCorrectionMode>(val, true, out var mode)) LensCorrectionMode = mode;
            });
            UseMatchedLensProfileCommand = new RelayCommand(ExecuteUseMatchedLensProfile, () => SelectedPhoto?.HasMatchedLensProfile == true);
            ImportLensProfileCommand = new AsyncRelayCommand(ExecuteImportLensProfileAsync);
            ToggleCropModeCommand = new RelayCommand(() => IsCropMode = !IsCropMode, () => SelectedPhoto != null);
            SetCropAspectPresetCommand = new RelayCommand<string>(val =>
            {
                if (Enum.TryParse<CropAspectRatioPreset>(val, true, out var preset))
                {
                    SetCropAspectPreset(preset);
                }
            }, _ => SelectedPhoto != null);
            FlipCropAspectCommand = new RelayCommand(ExecuteFlipCropAspect, () => SelectedPhoto != null);
            RotateLeftCommand = new RelayCommand(() => ApplyRotate90Step(-1), () => SelectedPhoto != null);
            RotateRightCommand = new RelayCommand(() => ApplyRotate90Step(1), () => SelectedPhoto != null);
            ResetCropCommand = new RelayCommand(ExecuteResetCrop, () => SelectedPhoto != null);
            InitializeMaskingCommands();
            RefreshFilteredLensProfiles();
        }

        /// <summary>Test-only: the same view model with caller-supplied
        /// render seams, so the GreyCard preview-only open path can be
        /// exercised without the native library.</summary>
        internal PhotoEditorViewModel(
            IDialogService dialogService,
            IThumbnailService thumbnailService,
            IMetadataService metadataService,
            IRenderEngine engine,
            ISettingsService? settingsService = null,
            PhotoCatalogService? catalogService = null,
            OfficialLutService? lutService = null)
            : this(dialogService, thumbnailService, metadataService, lutService, settingsService, catalogService, engine)
        {
        }

        public ICommand OpenFilesCommand { get; }
        public ICommand OpenFolderCommand { get; }
        public ICommand RemovePhotoCommand { get; }
        public ICommand SelectPhotoCommand { get; }
        public ICommand SelectFilmCommand { get; }
        public ICommand AutoExposureCommand { get; }
        public ICommand ResetWbCommand { get; }
        public ICommand ResetAllCommand { get; }
        public ICommand UndoCommand { get; }
        public ICommand RedoCommand { get; }
        public ICommand SetEditorModeCommand { get; }
        public ICommand ToggleCompareCommand { get; }
        public ICommand ZoomInCommand { get; }
        public ICommand ZoomOutCommand { get; }
        public ICommand ZoomFitCommand { get; }
        public ICommand Zoom100Command { get; }
        public ICommand CopyRecipeCommand { get; }
        public ICommand PasteRecipeCommand { get; }
        public ICommand SetScopeModeCommand { get; }
        public ICommand ToggleLutSetupCommand { get; }
        public ICommand CloseLutSetupCommand { get; }
        public ICommand OpenOfficialLutPageCommand { get; }
        public ICommand InstallLutZipCommand { get; }
        public ICommand InstallLutFolderCommand { get; }
        public ICommand ImportCustomLutCommand { get; }
        public ICommand SetDynamicRangeCommand { get; }
        public ICommand SetMonoFilterCommand { get; }
        public ICommand SetColorChromeCommand { get; }
        public ICommand SetColorChromeBlueCommand { get; }
        public ICommand SetGrainCommand { get; }
        public ICommand SetGrainSizeCommand { get; }
        public ICommand SetCurveChannelCommand { get; }
        public ICommand ResetCurveCommand { get; }
        public ICommand SetLensCorrectionModeCommand { get; }
        public ICommand UseMatchedLensProfileCommand { get; }
        public ICommand ImportLensProfileCommand { get; }
        public ICommand ToggleCropModeCommand { get; }
        public ICommand SetCropAspectPresetCommand { get; }
        public ICommand FlipCropAspectCommand { get; }
        public ICommand RotateLeftCommand { get; }
        public ICommand RotateRightCommand { get; }
        public ICommand ResetCropCommand { get; }
        public ICommand ToggleSaveRecipePromptCommand { get; }
        public ICommand ConfirmSaveRecipeCommand { get; }
        public ICommand CancelSaveRecipeCommand { get; }
        public ICommand ApplySavedRecipeCommand { get; }
        public ICommand DeleteSavedRecipeCommand { get; }
        public ICommand ToggleRecipesSectionCommand { get; }
        public ICommand OpenImportTextRecipeModalCommand { get; }
        public ICommand CloseImportTextRecipeModalCommand { get; }
        public ICommand PasteClipboardIntoImportTextCommand { get; }
        public ICommand ApplyImportedTextRecipeCommand { get; }
        public ICommand SaveAndApplyImportedTextRecipeCommand { get; }
        public ICommand ImportLightroomPresetsCommand { get; }
        public ICommand ResetActivePresetAmountCommand { get; }

        public WhiteBalancePreset[] WhiteBalancePresets { get; } = Enum.GetValues<WhiteBalancePreset>();

        public ObservableCollection<EditorFilmOption> CustomLutOptions { get; } = new();
        public bool HasCustomLuts => CustomLutOptions.Count > 0;

        private void BuildFilmOptions()
        {
            FilmOptions.Clear();
            foreach (var spec in OfficialLutService.OfficialSpecs)
            {
                bool installed = _lutService.ResolveLutFilePath(spec.Id) != null;
                FilmOptions.Add(new EditorFilmOption(spec.Id, spec.DisplayName, spec.ShortTag, spec.Description, true, installed));
            }
            FilmOptions.Add(new EditorFilmOption(FilmProfileId.FLog2Flat, "F-Log2 (Flat Log)", "LOG",
                "Pre-LUT F-Gamut / F-Log2 intermediate rendition before film simulation.", false, true));
            FilmOptions.Add(new EditorFilmOption(FilmProfileId.Neutral, "Neutral (Linear sRGB)", "RAW",
                "Un-graded linear-to-sRGB reference without F-Log2 film LUT.", false, true));

            RebuildCustomLutOptions();
        }

        public void RebuildCustomLutOptions()
        {
            for (int i = FilmOptions.Count - 1; i >= 0; i--)
            {
                if (FilmOptions[i].IsCustomLut) FilmOptions.RemoveAt(i);
            }
            CustomLutOptions.Clear();

            foreach (var custom in _lutService.GetCustomLuts())
            {
                string spaceLabel = custom.InputSpace switch
                {
                    CustomLutInputSpace.FLog2 => "F-Log2",
                    CustomLutInputSpace.StandardLog => "Std Log",
                    _ => "Rec.709"
                };
                var opt = new EditorFilmOption(
                    FilmProfileId.CustomLut,
                    custom.DisplayName,
                    "LUT",
                    $"Custom {custom.GridSize}³ .cube LUT ({spaceLabel})",
                    requiresOfficialLut: false,
                    isInstalled: true,
                    customLutId: custom.Id);
                CustomLutOptions.Add(opt);
                FilmOptions.Add(opt);
            }

            // Fallback cleanly if currently selected custom LUT was deleted
            if (SelectedPhoto != null &&
                SelectedPhoto.EditParameters.FilmProfile == FilmProfileId.CustomLut &&
                !CustomLutOptions.Any(c => string.Equals(c.CustomLutId, SelectedPhoto.EditParameters.CustomLutId, StringComparison.OrdinalIgnoreCase)))
            {
                string? missingId = SelectedPhoto.EditParameters.CustomLutId;
                bool greyCard = RenderEngineSeam.GreyCardEngine(_renderEngineSeam) != null;
                SelectedPhoto.EditParameters.FilmProfile =
                    !greyCard && AreLutsInstalled ? FilmProfileId.Provia : FilmProfileId.Neutral;
                SelectedPhoto.EditParameters.CustomLutId = null;
                if (greyCard)
                {
                    StatusMessage = $"Custom LUT '{missingId}' was not found. Rendering without a LUT.";
                }
            }

            OnPropertyChanged(nameof(HasCustomLuts));
            OnPropertyChanged(nameof(VisibleOfficialFilmOptions));
            OnPropertyChanged(nameof(VisibleFilmOptions));
            OnPropertyChanged(nameof(SelectedFilmOption));
            OnPropertyChanged(nameof(ActiveFilmName));
            UpdateSelectedFilmOptionHighlight();
        }

        public void RefreshLutStatus()
        {
            HookCustomLutErrors();
            var missing = _lutService.GetMissingLuts();
            MissingLutsCount = missing.Count;
            AreLutsInstalled = missing.Count == 0;

            foreach (var opt in FilmOptions)
            {
                if (opt.RequiresOfficialLut)
                {
                    opt.IsInstalled = _lutService.ResolveLutFilePath(opt.Id) != null;
                }
            }

            if (AreLutsInstalled)
            {
                LutSetupStatusMessage = $"All 10 official GFX ETERNA 55 F-Log2 LUTs verified and ready.";
                IsLutSetupOpen = false;
            }
            else
            {
                LutSetupStatusMessage = $"{missing.Count} of 10 official GFX ETERNA 55 LUTs not installed yet.";
            }

            // If user had a LUT selected that isn't installed yet, gracefully show Neutral sRGB until installed
            if (SelectedPhoto != null && !AreLutsInstalled)
            {
                var opt = FilmOptions.FirstOrDefault(o => o.Id == SelectedPhoto.EditParameters.FilmProfile);
                if (opt != null && opt.RequiresOfficialLut && !opt.IsInstalled)
                {
                    SelectedPhoto.EditParameters.FilmProfile = FilmProfileId.Neutral;
                }
            }

            RebuildCustomLutOptions();
        }

        public void PromptLutSetupIfMissing()
        {
            RefreshLutStatus();
            if (!AreLutsInstalled)
            {
                IsLutSetupOpen = true;
            }
        }

        private EditorPhotoItem? _selectionAnchor;
        private bool _preserveMultiSelectionOnPrimaryChange;

        private EditorPhotoItem? _selectedPhoto;
        public EditorPhotoItem? SelectedPhoto
        {
            get => _selectedPhoto;
            set
            {
                var prev = _selectedPhoto;
                if (SetProperty(ref _selectedPhoto, value))
                {
                    // Frames still in flight belong to the previous photo.
                    ResetViewportPresentationEpoch();
                    // Pending/active pan ROI and host drag work belongs to the
                    // previous photo too: cancel it so its finally releases
                    // the claim and it cannot start a frame for the new photo.
                    CancelZoomedRegionRefresh();
                    // Undo coalescing is per photo. Without this reset a
                    // same-named edit on the newly selected photo could fall
                    // inside the previous photo's 600 ms group window, skip
                    // its snapshot and leave its stale redo stack alive.
                    _lastUndoGroupKey = null;
                    _lastUndoPushUtc = DateTime.MinValue;
                    // Any decode for the previous selection is now stale.
                    // Cancel it before the new selection starts its own.
                    CancellationTokenSource? previousDecode;
                    lock (_ctsLock)
                    {
                        previousDecode = _decodeCts;
                        _decodeCts = null;
                    }
                    try { previousDecode?.Cancel(); } catch { }
                    // Renders for the previous photo's before/after and
                    // secondary panes must not land after this selection.
                    Interlocked.Increment(ref _beforeRenderGeneration);
                    Interlocked.Increment(ref _secondaryRenderGeneration);
                    CancelInteractiveDraftRender();
                    _interactiveDraftDirty = false;
                    // Speculative warm and the fit frame belong to the
                    // previous photo's state.
                    CancelIdleWarm(abortHostWarm: true);
                    InvalidateFitFrame();
                    _lastRoiFrameRect = null;
                    ClearActivePresetState();
                    if (prev != null)
                    {
                        prev.IsActive = false;
                        if (!_preserveMultiSelectionOnPrimaryChange)
                        {
                            prev.IsSelected = false;
                        }
                        if (prev.UndoHistory.Count > 0 || prev.HasRestoredFromCatalog)
                        {
                            _catalogService.UpsertEntry(prev.FilePath, prev.EditParameters, persistImmediately: false);
                        }
                    }
                    if (!_preserveMultiSelectionOnPrimaryChange)
                    {
                        foreach (var p in Photos)
                        {
                            if (!ReferenceEquals(p, value) && p.IsSelected)
                            {
                                p.IsSelected = false;
                            }
                        }
                    }
                    _isExplicitSliderDrag = false;
                    EndHostDragTracking();
                    _interactiveDraftScale = 1.0f;
                    _interactiveSlowStreak = 0;
                    if (IsSpotMode) IsSpotMode = false;
                    if (IsRedEyeMode) IsRedEyeMode = false;
                    if (value != null)
                    {
                        value.IsSelected = true;
                        value.IsActive = true;
                        if (!_preserveMultiSelectionOnPrimaryChange)
                        {
                            _selectionAnchor = value;
                        }
                    }
                    else if (!_preserveMultiSelectionOnPrimaryChange)
                    {
                        _selectionAnchor = null;
                    }

                    OnPropertyChanged(nameof(HasSelectedPhoto));
                    OnPropertyChanged(nameof(ShowMobileFloatingHistogram));
                    OnPropertyChanged(nameof(CanUseMasks));
                    OnPropertyChanged(nameof(CanUseRetouch));
                    RefreshUnappliedControls();
                    OnPropertyChanged(nameof(HasPhotos));
                    OnPropertyChanged(nameof(IsFilmstripContentVisible));
                    OnPropertyChanged(nameof(IsFilmstripBarVisible));
                    OnPropertyChanged(nameof(CanUndo));
                    OnPropertyChanged(nameof(CanRedo));
                    NotifySelectionPropertiesChanged();
                    NotifyCommandStates();

                    if (value != null)
                    {
                        // A different photo is never shown as the previous
                        // photo's before frame.
                        ClearComparingOriginal();
                    }

                    if (value != null)
                    {
                        BeforePreviewBitmap = null;
                        _decodeTask = LoadAndDecodePhotoAsync(value);
                        if (IsBeforeAfterActive) _ = EnsureBeforeBitmapAsync();
                        RefreshSecondaryViewportMode();
                    }
                    else
                    {
                        IsDecoding = false;
                        _activeDecodedRaw = null;
                        _activePreviewRaw = null;
                        _activeDisplayRaw = null;
                        _activeFullRaw = null;
                        ReplaceActiveImages(null, null);
                        RebuildSeamImages();
                        _activeDecodedPath = null;
                        PreviewBitmap = null;
                        RoiPreviewBitmap = null;
                        BeforePreviewBitmap = null;
                        CompareCandidateBitmap = null;
                        _cachedHistRaw = null;
                        _cachedHistSourceRef = null;
                        ReferencePixelWidth = 0;
                        ReferencePixelHeight = 0;
                        ImageDimensionsText = string.Empty;
                        ExifSummaryText = string.Empty;
                        BaseNormalizationBadge = string.Empty;
                    }
                }
            }
        }

        public bool HasSelectedPhoto => SelectedPhoto != null;
        public bool HasPhotos => Photos.Count > 0;
        public bool HasMultiplePhotos => Photos.Count > 1;
        public IReadOnlyList<EditorPhotoItem> SelectedPhotos => Photos.Where(p => p.IsSelected).ToList();
        public int SelectedPhotosCount => Photos.Count(p => p.IsSelected);
        public bool HasMultiSelection => SelectedPhotosCount > 1;
        public string FilmstripSelectionLabel => HasMultiSelection ? $"{SelectedPhotosCount} selected" : string.Empty;
        public string SyncButtonLabel => HasMultiSelection ? $"Sync Selected ({SelectedPhotosCount})" : "Sync All";
        public string ContextSyncSettingsLabel => HasMultiSelection ? $"Sync Settings to Selected ({SelectedPhotosCount})..." : "Sync Settings...";
        public string ContextResetEditsLabel => HasMultiSelection ? $"Reset Selected Edits ({SelectedPhotosCount})" : "Reset All Adjustments";
        public string ContextRemoveLabel => HasMultiSelection ? $"Remove Selected ({SelectedPhotosCount})" : "Remove from Filmstrip";
        public string SelectAllFilmstripLabel => $"Select All ({Photos.Count})";
        public string RevealInExplorerLabel => OperatingSystem.IsMacOS()
            ? "Show in Finder"
            : (OperatingSystem.IsWindows() ? "Open in Explorer" : "Open Containing Folder");

        public ICommand ClearFilmstripSelectionCommand { get; private set; } = null!;
        public ICommand SelectAllFilmstripCommand { get; private set; } = null!;
        public ICommand RevealPhotoInExplorerCommand { get; private set; } = null!;
        public ICommand OpenPhotoWithCommand { get; private set; } = null!;
        public ICommand ShowPhotoPropertiesCommand { get; private set; } = null!;
        public ICommand PinPhotoAsReferenceCommand { get; private set; } = null!;
        public ICommand ResetPhotosEditsCommand { get; private set; } = null!;
        public ICommand RemoveContextPhotosCommand { get; private set; } = null!;

        private void NotifySelectionPropertiesChanged()
        {
            OnPropertyChanged(nameof(SelectedPhotos));
            OnPropertyChanged(nameof(SelectedPhotosCount));
            OnPropertyChanged(nameof(HasMultiSelection));
            OnPropertyChanged(nameof(FilmstripSelectionLabel));
            OnPropertyChanged(nameof(SyncButtonLabel));
            NotifyExportLabelProperties();
            OnPropertyChanged(nameof(ContextSyncSettingsLabel));
            OnPropertyChanged(nameof(ContextResetEditsLabel));
            OnPropertyChanged(nameof(ContextRemoveLabel));
            OnPropertyChanged(nameof(SelectAllFilmstripLabel));
            (ClearFilmstripSelectionCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (SelectAllFilmstripCommand as RelayCommand)?.NotifyCanExecuteChanged();
        }

        public void SelectPhotoFromFilmstrip(EditorPhotoItem? item, bool ctrlPressed, bool shiftPressed)
        {
            if (item == null || !Photos.Contains(item)) return;

            if (!ctrlPressed && !shiftPressed)
            {
                foreach (var p in Photos)
                {
                    p.IsSelected = ReferenceEquals(p, item);
                }
                _selectionAnchor = item;
                SelectedPhoto = item;
                NotifySelectionPropertiesChanged();
                return;
            }

            if (shiftPressed)
            {
                var anchor = (_selectionAnchor != null && Photos.Contains(_selectionAnchor))
                    ? _selectionAnchor
                    : (SelectedPhoto ?? item);
                _selectionAnchor ??= anchor;
                int a = Photos.IndexOf(anchor);
                int b = Photos.IndexOf(item);
                if (a >= 0 && b >= 0)
                {
                    int lo = Math.Min(a, b);
                    int hi = Math.Max(a, b);
                    for (int i = 0; i < Photos.Count; i++)
                    {
                        if (!ctrlPressed)
                        {
                            Photos[i].IsSelected = i >= lo && i <= hi;
                        }
                        else if (i >= lo && i <= hi)
                        {
                            Photos[i].IsSelected = true;
                        }
                    }
                }

                _preserveMultiSelectionOnPrimaryChange = true;
                try
                {
                    SelectedPhoto = item;
                }
                finally
                {
                    _preserveMultiSelectionOnPrimaryChange = false;
                }
                NotifySelectionPropertiesChanged();
                return;
            }

            // Ctrl/Cmd + Click toggles individual item selection while preserving existing selection
            if (item.IsSelected)
            {
                if (SelectedPhotosCount > 1)
                {
                    item.IsSelected = false;
                    if (ReferenceEquals(SelectedPhoto, item))
                    {
                        var next = Photos.FirstOrDefault(p => p.IsSelected);
                        _selectionAnchor = next;
                        _preserveMultiSelectionOnPrimaryChange = true;
                        try
                        {
                            SelectedPhoto = next;
                        }
                        finally
                        {
                            _preserveMultiSelectionOnPrimaryChange = false;
                        }
                    }
                }
            }
            else
            {
                item.IsSelected = true;
                _selectionAnchor = item;
                _preserveMultiSelectionOnPrimaryChange = true;
                try
                {
                    SelectedPhoto = item;
                }
                finally
                {
                    _preserveMultiSelectionOnPrimaryChange = false;
                }
            }
            NotifySelectionPropertiesChanged();
        }

        public void ClearFilmstripSelection()
        {
            foreach (var p in Photos)
            {
                p.IsSelected = ReferenceEquals(p, SelectedPhoto);
            }
            _selectionAnchor = SelectedPhoto;
            NotifySelectionPropertiesChanged();
        }

        public void SelectAllFilmstrip()
        {
            if (Photos.Count == 0) return;
            foreach (var p in Photos)
            {
                p.IsSelected = true;
            }
            if (SelectedPhoto == null)
            {
                _preserveMultiSelectionOnPrimaryChange = true;
                try
                {
                    SelectedPhoto = Photos[0];
                }
                finally
                {
                    _preserveMultiSelectionOnPrimaryChange = false;
                }
            }
            _selectionAnchor ??= SelectedPhoto ?? Photos[0];
            NotifySelectionPropertiesChanged();
        }

        private WriteableBitmap? _previewBitmap;
        public WriteableBitmap? PreviewBitmap
        {
            get => _previewBitmap;
            private set
            {
                WriteableBitmap? old = _previewBitmap;
                if (SetProperty(ref _previewBitmap, value))
                {
                    OnPropertyChanged(nameof(HasPreviewErrorBanner));
                    _bitmapRetiree.RetireIfUnreferenced(old);
                }
            }
        }

        private WriteableBitmap? _roiPreviewBitmap;
        public WriteableBitmap? RoiPreviewBitmap
        {
            get => _roiPreviewBitmap;
            private set
            {
                WriteableBitmap? old = _roiPreviewBitmap;
                if (SetProperty(ref _roiPreviewBitmap, value))
                {
                    OnPropertyChanged(nameof(HasRoiPreview));
                    _bitmapRetiree.RetireIfUnreferenced(old);
                }
            }
        }
        public bool HasRoiPreview => RoiPreviewBitmap != null;

        private double _roiLeft;
        public double RoiLeft { get => _roiLeft; private set => SetProperty(ref _roiLeft, value); }
        private double _roiTop;
        public double RoiTop { get => _roiTop; private set => SetProperty(ref _roiTop, value); }
        private double _roiWidth;
        public double RoiWidth { get => _roiWidth; private set => SetProperty(ref _roiWidth, value); }
        private double _roiHeight;
        public double RoiHeight { get => _roiHeight; private set => SetProperty(ref _roiHeight, value); }

        private int _roiPxX;
        private int _roiPxY;
        private int _roiPxW;
        private int _roiPxH;

        public void SetViewportRoi(int x, int y, int width, int height)
        {
            int oldX, oldY, oldW, oldH;
            bool changed;
            lock (_ctsLock)
            {
                oldX = _roiPxX;
                oldY = _roiPxY;
                oldW = _roiPxW;
                oldH = _roiPxH;
                changed = _roiPxX != x || _roiPxY != y || _roiPxW != width || _roiPxH != height;
                _roiPxX = x;
                _roiPxY = y;
                _roiPxW = width;
                _roiPxH = height;
            }
            bool willSchedule = changed && !IsFitZoom && !IsCropMode && _activeFullRaw != null;
            if (willSchedule && ViewportDiagnostics.Enabled)
            {
                ViewportDiagnostics.ViewportRoi(
                    x, y, width, height, oldX, oldY, oldW, oldH,
                    changed, IsFitZoom, IsCropMode, _activeFullRaw != null, "scheduled_roi_refresh");
                ViewportDiagnostics.NoteTargetChanged(0, "viewport_roi", "scheduled_roi_refresh");
            }
            if (willSchedule)
            {
                ScheduleZoomedRegionRefreshIfNeeded();
            }
            if (changed && !willSchedule && ViewportDiagnostics.Enabled)
            {
                string effect = IsFitZoom ? "ignored_fit" : IsCropMode ? "ignored_crop" : "ignored_no_full_raw";
                ViewportDiagnostics.ViewportRoi(
                    x, y, width, height, oldX, oldY, oldW, oldH,
                    changed, IsFitZoom, IsCropMode, _activeFullRaw != null, effect);
                ViewportDiagnostics.NoteTargetChanged(0, "viewport_roi", effect);
            }
            if (changed)
            {
                // A pan or zoom is activity: the idle warm waits for it to
                // stop, but the warm in flight is the source that makes this
                // interaction fast and is left alone.
                NoteIdleWarmActivity(abortHostWarm: false);
            }
        }

        public void SetViewportPhysicalSize(int widthPx, int heightPx)
        {
            int w = Math.Max(100, widthPx);
            int h = Math.Max(100, heightPx);
            int prevLong, nextLong;
            bool grewSignificantly;
            lock (_ctsLock)
            {
                prevLong = Math.Max(_viewportPhysW, _viewportPhysH);
                nextLong = Math.Max(w, h);
                _viewportPhysW = w;
                _viewportPhysH = h;
                grewSignificantly = prevLong > 0 && nextLong > prevLong * 1.15;
            }
            ScheduleFitPreviewForViewportChange(prevLong, nextLong);
            // The fit frame key carries the viewport size: a resize makes the
            // cached frame stale and restarts the quiet period.
            NoteIdleWarmActivity(abortHostWarm: false);

            if (grewSignificantly && IsFullResolutionPreview && _activeFullRaw != null && IsFitZoom && SelectedPhoto != null &&
                !_isExplicitSliderDrag && !IsGreyCardPreviewActive)
            {
                int target = GetDisplayTargetLongEdge();
                int curEdge = _activeDisplayRaw != null ? Math.Max(_activeDisplayRaw.Width, _activeDisplayRaw.Height) : 0;
                if (target > curEdge + 96 && Math.Max(_activeFullRaw.Width, _activeFullRaw.Height) > curEdge)
                {
                    _activeDisplayRaw = Math.Max(_activeFullRaw.Width, _activeFullRaw.Height) <= target
                        ? _activeFullRaw
                        : RenderSupport.DownsampleLinearRaw(_activeFullRaw, maxEdge: target);
                    ReplaceActiveImages(
                        MemoryOpenImage.Wrap(_activeDisplayRaw, _activeDisplayRaw, hasFullResolution: false, sourcePath: null),
                        _activeFullOpenImage);
                    RebuildSeamImages();
                    ClearLensRawCaches();
                    ScheduleRender(immediate: true, saveToCatalog: false);
                }
            }
        }

        internal int GetDisplayTargetLongEdge()
        {
            int vpLong;
            lock (_ctsLock)
            {
                vpLong = Math.Max(_viewportPhysW, _viewportPhysH);
            }
            if (OperatingSystem.IsAndroid() || OperatingSystem.IsIOS() || IsMobileLayout)
            {
                return Math.Clamp(vpLong > 100 ? vpLong : 1600, 1280, 1800);
            }
            return Math.Clamp(vpLong > 100 ? vpLong : 1920, 1600, 3200);
        }

        /// <summary>
        /// A1-009: the display pipeline follows the full-resolution preview toggle.
        /// Full-resolution consumers (export, zoom ROI, retouch source) keep reading
        /// <see cref="_activeFullRaw"/> directly.
        /// </summary>
        private DecodedLinearRaw? GetEffectiveDisplayRaw() =>
            IsFullResolutionPreview
                ? _activeDisplayRaw ?? _activePreviewRaw ?? _activeDecodedRaw
                : _activePreviewRaw ?? _activeDisplayRaw ?? _activeDecodedRaw;

        /// <summary>GreyCard is the only engine and serves the open image
        /// itself.</summary>
        private bool IsGreyCardPreviewActive =>
            _renderEngineSeam.Capabilities.IsAvailable &&
            _renderEngineSeam.Capabilities.SupportsCompare &&
            _renderEngineSeam.Kind == RenderEngineKind.GreyCard;

        private RenderPreviewRequest ApplyPreviewCapabilities(RenderPreviewRequest request)
        {
            RenderEngineCapabilities caps = _renderEngineSeam.Capabilities;
            if (!caps.IsAvailable)
            {
                return request;
            }

            if (!caps.SupportsRoi && request.HasRoi)
            {
                // Defined fallback: render the framed picture and let the view show it.
                request = request with
                {
                    RoiX = 0,
                    RoiY = 0,
                    RoiW = 0,
                    RoiH = 0,
                    TargetWidth = 0,
                    TargetHeight = 0
                };
            }

            if (!caps.SupportsDraft && request.IsInteractiveDraft)
            {
                request = request with { IsInteractiveDraft = false };
            }

            if (!caps.SupportsMaskOverlay)
            {
                request = request with
                {
                    OverlayMaskId = null,
                    VisualizePointColor = null,
                    VisualizeSpots = false
                };
            }

            if (!caps.SupportsCompare && request.ForceNeutralCompare)
            {
                // Defined fallback: show the current graded preview rather than a
                // neutral render the engine cannot produce.
                request = request with { ForceNeutralCompare = false };
            }

            return request;
        }

        private static bool TryGetMemoryPixels(
            IOpenImage? image,
            out DecodedLinearRaw full,
            out DecodedLinearRaw display)
        {
            if (image is MemoryOpenImage memory)
            {
                full = memory.FullPixels;
                display = memory.DisplayPixels;
                return true;
            }

            full = null!;
            display = null!;
            return false;
        }

        private string? _lastLinearProxyError;

        /// <summary>
        /// Stage 1a: the engine-neutral linear decode behind a preview-only
        /// engine (GreyCard). DngLabNative returns unclipped, oriented linear
        /// sRGB; the decoded arrays outlive the short-lived open image. No
        /// Fujify adapter or RawPhotoRenderEngine is involved.
        /// </summary>
        private async Task<(DecodedLinearRaw Full, DecodedLinearRaw Display)?> DecodeLinearProxyAsync(
            string path,
            int maxEdge,
            bool full,
            int displayEdge,
            CancellationToken ct)
        {
            _lastLinearProxyError = null;
            try
            {
                bool decodeFull = full || maxEdge <= 0;
                int decodeEdge = decodeFull ? 0 : maxEdge;
                var (ok, decoded, error) = await DngLabNative.DecodeLinearRgbAsync(path, decodeEdge, ct)
                    .ConfigureAwait(false);
                if (!ok || decoded is null)
                {
                    string reason = string.IsNullOrWhiteSpace(error) ? "unknown native error" : error;
                    _lastLinearProxyError = $"Could not decode the RAW: {reason}";
                    AppLog.Warn("PhotoEditor", $"Linear proxy decode failed for '{path}': {reason}");
                    return null;
                }

                DecodedLinearRaw display = decoded;
                if (decodeFull &&
                    displayEdge > 0 &&
                    Math.Max(decoded.Width, decoded.Height) > displayEdge)
                {
                    display = await Task.Run(
                        () => RenderSupport.DownsampleLinearRaw(decoded, displayEdge), ct)
                        .ConfigureAwait(false);
                }

                return (decoded, display);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _lastLinearProxyError = $"Could not decode the RAW: {ex.Message}";
                AppLog.Warn("PhotoEditor", $"Linear proxy decode failed for '{path}'", ex);
                return null;
            }
        }

        private void ReplaceActiveImages(IOpenImage? preview, IOpenImage? full)
        {
            // A draft render may still be reading the images this call
            // retires: stop it, and let the disposal trail its task instead
            // of blocking the caller (often the UI thread) on the render.
            CancelInteractiveDraftRender();

            Task viewportTeardown = Task.CompletedTask;
            if (_viewportHost != null &&
                (!ReferenceEquals(_activePreviewOpenImage, preview) ||
                 !ReferenceEquals(_activeFullOpenImage, full)))
            {
                // The source the host uploaded is about to be released:
                // destroy its device before the image goes away.
                viewportTeardown = DisposeViewportHost();
            }

            var oldPreview = _activePreviewOpenImage;
            var oldFull = _activeFullOpenImage;
            _activePreviewOpenImage = preview;
            _activeFullOpenImage = full;

            if (oldPreview != null &&
                !ReferenceEquals(oldPreview, preview) &&
                !ReferenceEquals(oldPreview, full))
            {
                RetireOpenImage(oldPreview, viewportTeardown);
            }
            if (oldFull != null &&
                !ReferenceEquals(oldFull, preview) &&
                !ReferenceEquals(oldFull, full))
            {
                ReleaseRetouchSourceForImage(oldFull);
                RetireOpenImage(oldFull, viewportTeardown);
            }
        }

        /// <summary>
        /// Releases an image once the cancelled draft loop has stopped: the
        /// loop may still be inside a native call, and the image's own
        /// dispose waits for the engine gate anyway. Deferring keeps the UI
        /// thread from waiting on that render while still ordering the
        /// release after the last reader.
        /// </summary>
        private void RetireOpenImage(IOpenImage image, Task? after = null)
        {
            Task? draft = _interactiveDraftTask;
            Task? wait = after;
            if (draft is { IsCompleted: false })
            {
                wait = wait is { IsCompleted: false } ? Task.WhenAll(draft, wait) : draft;
            }
            if (wait is { IsCompleted: false })
            {
                _ = wait.ContinueWith(
                    _ => image.Dispose(), CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                return;
            }
            image.Dispose();
        }

        private void RebuildSeamImages()
        {
            var oldDisplay = _activeSeamDisplayImage;
            var oldFull = _activeSeamFullImage;

            _activeSeamDisplayImage = _activePreviewOpenImage;
            _activeSeamFullImage = _activeFullOpenImage;

            if (_activeSeamDisplayImage == null && _activeDisplayRaw != null)
            {
                _activeSeamDisplayImage = MemoryOpenImage.Wrap(
                    _activeDisplayRaw, _activeDisplayRaw, hasFullResolution: false, sourcePath: null);
            }
            if (_activeSeamFullImage == null && _activeFullRaw != null)
            {
                _activeSeamFullImage = MemoryOpenImage.Wrap(
                    _activeFullRaw,
                    _activeDisplayRaw ?? _activeFullRaw,
                    hasFullResolution: true,
                    sourcePath: null);
            }

            if (oldDisplay != null &&
                !ReferenceEquals(oldDisplay, _activeSeamDisplayImage) &&
                !ReferenceEquals(oldDisplay, _activePreviewOpenImage) &&
                !ReferenceEquals(oldDisplay, _activeFullOpenImage))
            {
                RetireOpenImage(oldDisplay);
            }
            if (oldFull != null &&
                !ReferenceEquals(oldFull, _activeSeamFullImage) &&
                !ReferenceEquals(oldFull, _activePreviewOpenImage) &&
                !ReferenceEquals(oldFull, _activeFullOpenImage))
            {
                ReleaseRetouchSourceForImage(oldFull);
                RetireOpenImage(oldFull);
            }
        }

        private int _referencePixelWidth;
        public int ReferencePixelWidth
        {
            get => _referencePixelWidth;
            private set => SetProperty(ref _referencePixelWidth, value);
        }

        private int _referencePixelHeight;
        public int ReferencePixelHeight
        {
            get => _referencePixelHeight;
            private set => SetProperty(ref _referencePixelHeight, value);
        }

        private bool _isDecoding;
        public bool IsDecoding
        {
            get => _isDecoding;
            private set
            {
                if (SetProperty(ref _isDecoding, value))
                {
                    OnPropertyChanged(nameof(HasPreviewErrorBanner));
                }
            }
        }

        public bool HasPreviewErrorBanner =>
            HasSelectedPhoto && !IsDecoding && PreviewBitmap == null && !string.IsNullOrWhiteSpace(StatusMessage);

        private bool _isRendering;
        public bool IsRendering
        {
            get => _isRendering;
            private set => SetProperty(ref _isRendering, value);
        }

        private string _statusMessage = "Open any RAW photo to apply Fujifilm F-Log2 film LUTs.";
        public string StatusMessage
        {
            get => _statusMessage;
            private set
            {
                if (SetProperty(ref _statusMessage, value))
                {
                    OnPropertyChanged(nameof(HasPreviewErrorBanner));
                }
            }
        }

        private string _imageDimensionsText = string.Empty;
        public string ImageDimensionsText
        {
            get => _imageDimensionsText;
            private set => SetProperty(ref _imageDimensionsText, value);
        }

        private string _exifSummaryText = string.Empty;
        public string ExifSummaryText
        {
            get => _exifSummaryText;
            private set => SetProperty(ref _exifSummaryText, value);
        }

        private string _baseNormalizationBadge = string.Empty;
        public string BaseNormalizationBadge
        {
            get => _baseNormalizationBadge;
            private set => SetProperty(ref _baseNormalizationBadge, value);
        }

        private string _renderTimingText = string.Empty;
        public string RenderTimingText
        {
            get => _renderTimingText;
            private set
            {
                string old = _renderTimingText;
                if (SetProperty(ref _renderTimingText, value) && ViewportDiagnostics.Enabled)
                {
                    ViewportDiagnostics.StatusChange(
                        "timing", old, value,
                        Interlocked.Read(ref _renderGeneration), SelectedPhoto?.FilePath);
                }
            }
        }

        private bool _isComparingOriginal;
        private int _compareGeneration;
        public bool IsComparingOriginal
        {
            get => _isComparingOriginal;
            set
            {
                if (SetProperty(ref _isComparingOriginal, value))
                {
                    // Compare changes what a frame shows even when the cached
                    // compare path does not advance the content generation.
                    ResetViewportPresentationEpoch();
                    StartCompareToggle(value);
                }
            }
        }

        private bool _isCompactView;
        public bool IsCompactView
        {
            get => _isCompactView;
            set => SetProperty(ref _isCompactView, value);
        }

        public void RefreshFromSettings()
        {
            if (_settingsService != null)
            {
                IsCompactView = _settingsService.Settings.EditorCompactView;
                _export.LoadExportDefaultsFromSettings();
            }
            RefreshLutStatus();
        }

        private bool _isFullResolutionPreview = true;
        public bool IsFullResolutionPreview
        {
            get => _isFullResolutionPreview;
            set
            {
                if (!SetProperty(ref _isFullResolutionPreview, value) || SelectedPhoto == null)
                {
                    return;
                }

                // Full-resolution vs proxy is a display mode change: old ROI
                // and fit frames must not land in the other mode.
                ResetViewportPresentationEpoch();
                if (value)
                {
                    if (_activeFullRaw != null)
                    {
                        _activeDecodedRaw = _activeFullRaw;
                        UpdateReferenceForPreviewResolution(_activeFullRaw, isProxy: false);
                        ScheduleRender(immediate: true, saveToCatalog: false);
                    }
                    else
                    {
                        _ = LoadFullResolutionUpgradeAsync(SelectedPhoto);
                    }
                }
                else
                {
                    if (_activePreviewRaw != null)
                    {
                        _activeDecodedRaw = _activePreviewRaw;
                        UpdateReferenceForPreviewResolution(_activePreviewRaw, isProxy: true);
                    }
                    // The zoom ROI is a full-resolution artifact; drop it and let
                    // the fit preview re-render from the effective display source.
                    RoiPreviewBitmap = null;
                    // A region refresh queued for the full-resolution view must not
                    // publish a stale ROI after the display source flipped to proxy.
                    CancelZoomedRegionRefresh();
                    // The retouch source is a full-resolution artifact too: stop
                    // its render and release it so it cannot rebind the full canvas
                    // over the proxy state.
                    CancellationTokenSource? retouchCts;
                    lock (_ctsLock)
                    {
                        retouchCts = _retouchPreviewCts;
                    }
                    try { retouchCts?.Cancel(); } catch { }
                    ReleaseRetouchSource();
                    ScheduleRender(immediate: true, saveToCatalog: false);
                }
            }
        }

        /// <summary>
        /// Keeps the dimensions text, the reference canvas and the ROI source in
        /// step with the raw the display pipeline will actually render.
        /// </summary>
        private void UpdateReferenceForPreviewResolution(DecodedLinearRaw raw, bool isProxy)
        {
            ImageDimensionsText = isProxy
                ? $"{raw.Width}×{raw.Height} px (Proxy)"
                : $"{raw.Width}×{raw.Height} px";
            if (!isProxy && IsGreyCardPreviewActive && SelectedPhoto != null &&
                SelectedPhoto.EditParameters.Spots.Count > 0)
            {
                // With a retouch the reference frame is the full display canvas
                // (crop and turn applied), not the sensor frame.
                (ReferencePixelWidth, ReferencePixelHeight) = SpotCoordinateMapper.CanvasSize(
                    SelectedPhoto.EditParameters, raw.Width, raw.Height);
            }
            else
            {
                ReferencePixelWidth = raw.Width;
                ReferencePixelHeight = raw.Height;
            }
        }

        private bool _isFitZoom = true;
        public bool IsFitZoom
        {
            get => _isFitZoom;
            set
            {
                if (SetProperty(ref _isFitZoom, value))
                {
                    // Fit vs zoomed changes the view mode: frames requested
                    // before the toggle must not apply into the new mode.
                    ResetViewportPresentationEpoch();
                    OnPropertyChanged(nameof(ZoomLabel));
                    OnPropertyChanged(nameof(IsFitMode));
                    OnPropertyChanged(nameof(EffectiveZoomScale));
                    if (value)
                    {
                        RoiPreviewBitmap = null;
                        _lastRoiFrameRect = null;
                        // Zoom-out is instant when the idle warm already
                        // drew this exact state; otherwise render the fit
                        // view now instead of showing the pre-zoom frame
                        // until the next edit.
                        if (!ApplyCachedFitFrameIfValid())
                        {
                            ScheduleRender(immediate: true, skipDebounce: true, saveToCatalog: false);
                        }
                    }
                    else
                    {
                        ScheduleZoomedRegionRefreshIfNeeded();
                    }
                    NoteIdleWarmActivity(abortHostWarm: false);
                }
            }
        }

        private double _measuredFitScale = 1.0;
        private double _devicePixelScale = 1.0;

        /// <summary>
        /// B1-003: device pixels per DIP as reported by the view. 100% zoom means
        /// one image pixel per device pixel, so the DIP transform scale is
        /// <see cref="ZoomLevel"/> divided by this value.
        /// </summary>
        public double DevicePixelScale => _devicePixelScale;

        public void SetDevicePixelScale(double scale)
        {
            double normalized = double.IsFinite(scale) && scale > 0.1 ? scale : 1.0;
            if (Math.Abs(_devicePixelScale - normalized) < 1e-6) return;
            _devicePixelScale = normalized;
            if (IsFitZoom)
            {
                OnPropertyChanged(nameof(EffectiveZoomScale));
            }
        }

        public double EffectiveZoomScale => IsFitZoom ? _measuredFitScale * _devicePixelScale : ZoomLevel;

        public void SetMeasuredFitScale(double fitScale)
        {
            double clamped = Math.Clamp(fitScale, 0.05, 6.0);
            if (Math.Abs(_measuredFitScale - clamped) > 1e-4)
            {
                _measuredFitScale = clamped;
                if (IsFitZoom)
                {
                    OnPropertyChanged(nameof(EffectiveZoomScale));
                }
            }
        }

        public void ScaleZoomWithoutJump(double ratio)
        {
            if (ratio <= 0 || Math.Abs(ratio - 1.0) < 1e-6) return;
            double previousZoomLevel = _zoomLevel;
            _zoomLevel = Math.Clamp(_zoomLevel * ratio, 0.05, 6.0);
            if (Math.Abs(_zoomLevel - previousZoomLevel) < 1e-6) return;
            OnPropertyChanged(nameof(ZoomLabel));
            OnPropertyChanged(nameof(EffectiveZoomScale));
            if (!IsFitZoom)
            {
                ScheduleZoomedRegionRefreshIfNeeded();
            }
        }

        public void SetCustomZoom(double scale)
        {
            bool wasFit = _isFitZoom;
            double previousZoomLevel = _zoomLevel;
            _isFitZoom = false;
            if (wasFit)
            {
                // Same fit -> zoomed mode transition as IsFitZoom = false.
                ResetViewportPresentationEpoch();
            }
            ZoomLevel = scale;
            bool scaleChanged = Math.Abs(_zoomLevel - previousZoomLevel) > 1e-6;
            OnPropertyChanged(nameof(IsFitZoom));
            OnPropertyChanged(nameof(IsFitMode));
            OnPropertyChanged(nameof(ZoomLabel));
            OnPropertyChanged(nameof(EffectiveZoomScale));
            if (wasFit || scaleChanged)
            {
                ScheduleZoomedRegionRefreshIfNeeded();
            }
        }

        /// <summary>
        /// Steps the user-facing zoom in one direction. The zoom range is clamped to
        /// 0.05..6.0, so a fit scale above the ceiling would otherwise make "zoom in"
        /// clamp down to 6.0 and move the wrong way; in that case the step is a no-op.
        /// </summary>
        private void StepZoom(double factor)
        {
            double current = EffectiveZoomScale;
            double target = Math.Clamp(current * factor, 0.05, 6.0);
            bool movesInRequestedDirection = factor > 1.0
                ? target > current + 1e-6
                : target < current - 1e-6;
            if (movesInRequestedDirection)
            {
                SetCustomZoom(target);
            }
        }

        private double _zoomLevel = 1.0;
        public double ZoomLevel
        {
            get => _zoomLevel;
            set
            {
                double clamped = Math.Clamp(value, 0.05, 6.0);
                if (SetProperty(ref _zoomLevel, clamped))
                {
                    OnPropertyChanged(nameof(ZoomLabel));
                    OnPropertyChanged(nameof(IsFitMode));
                    OnPropertyChanged(nameof(EffectiveZoomScale));
                }
            }
        }

        public bool IsFitMode => IsFitZoom;
        public string ZoomLabel => IsFitZoom ? "Fit" : $"{Math.Round(ZoomLevel * 100)}%";

        private bool _areLutsInstalled;
        public bool AreLutsInstalled
        {
            get => _areLutsInstalled;
            private set => SetProperty(ref _areLutsInstalled, value);
        }

        private int _missingLutsCount;
        public int MissingLutsCount
        {
            get => _missingLutsCount;
            private set => SetProperty(ref _missingLutsCount, value);
        }

        private bool _isLutSetupOpen;
        public bool IsLutSetupOpen
        {
            get => _isLutSetupOpen;
            set => SetProperty(ref _isLutSetupOpen, value);
        }

        private string _lutSetupStatusMessage = string.Empty;
        public string LutSetupStatusMessage
        {
            get => _lutSetupStatusMessage;
            private set => SetProperty(ref _lutSetupStatusMessage, value);
        }

        // Histogram polygon points (in a 240 x 72 coordinate space)
        private Points _histLumaPoints = new();
        public Points HistLumaPoints { get => _histLumaPoints; private set => SetProperty(ref _histLumaPoints, value); }
        private Points _histRedPoints = new();
        public Points HistRedPoints { get => _histRedPoints; private set => SetProperty(ref _histRedPoints, value); }
        private Points _histGreenPoints = new();
        public Points HistGreenPoints { get => _histGreenPoints; private set => SetProperty(ref _histGreenPoints, value); }
        private Points _histBluePoints = new();
        public Points HistBluePoints { get => _histBluePoints; private set => SetProperty(ref _histBluePoints, value); }

        private ScopeKind _scopeMode = ScopeKind.Histogram;
        public ScopeKind ScopeMode
        {
            get => _scopeMode;
            set
            {
                if (SetProperty(ref _scopeMode, value))
                {
                    OnPropertyChanged(nameof(IsScopeHistogram));
                    OnPropertyChanged(nameof(IsScopeImageView));
                    OnPropertyChanged(nameof(IsScopeWaveform));
                    OnPropertyChanged(nameof(IsScopeParade));
                    OnPropertyChanged(nameof(IsScopeVectorscope));
                    if (value == ScopeKind.Histogram)
                    {
                        ClearScopeBitmap();
                    }
                    else
                    {
                        RecomputeScope();
                    }
                }
            }
        }

        public bool IsScopeHistogram => _scopeMode == ScopeKind.Histogram;
        public bool IsScopeImageView => !IsScopeHistogram;
        public bool IsScopeWaveform => _scopeMode == ScopeKind.Waveform;
        public bool IsScopeParade => _scopeMode == ScopeKind.Parade;
        public bool IsScopeVectorscope => _scopeMode == ScopeKind.Vectorscope;

        private WriteableBitmap? _scopeBitmap;
        public WriteableBitmap? ScopeBitmap
        {
            get => _scopeBitmap;
            private set
            {
                WriteableBitmap? old = _scopeBitmap;
                if (SetProperty(ref _scopeBitmap, value))
                {
                    // The double-buffer slot usually still owns it; it is
                    // released when the slot is resized.
                    _bitmapRetiree.RetireIfUnreferenced(old);
                }
            }
        }

        private readonly WriteableBitmap?[] _scopeSlots = new WriteableBitmap?[2];
        private int _scopeSlot;

        private byte[]? _lastScopeBgra;
        private int _lastScopeWidth;
        private int _lastScopeHeight;

        internal void UpdateScopeSource(RenderedPhotoResult rendered)
        {
            // The histogram scope reads the bins, not the pixels, and the
            // viewport host reuses its frame buffer once the frame is shown:
            // only a scope that draws the picture keeps the pixels, and it
            // owns a copy of them.
            if (_scopeMode == ScopeKind.Histogram)
            {
                _lastScopeBgra = null;
            }
            else
            {
                byte[] copy = new byte[rendered.BgraBytes.Length];
                Buffer.BlockCopy(rendered.BgraBytes, 0, copy, 0, copy.Length);
                _lastScopeBgra = copy;
            }
            _lastScopeWidth = rendered.Width;
            _lastScopeHeight = rendered.Height;
            if (_scopeMode != ScopeKind.Histogram)
            {
                RecomputeScope();
            }
        }

        internal const int InteractiveScopeIntervalMs = 100;
        private long _lastInteractiveScopeTicks;

        /// <summary>Drag frames update the scopes at a capped rate: the scope
        /// pass reads the whole frame and must not run for every slider tick.
        /// The settle frame after the drag updates them exactly.</summary>
        internal void UpdateScopeSourceThrottled(RenderedPhotoResult rendered, bool interactive)
        {
            if (!interactive)
            {
                UpdateScopeSource(rendered);
                return;
            }
            long now = Environment.TickCount64;
            long previous = Interlocked.Read(ref _lastInteractiveScopeTicks);
            if (previous != 0 && now - previous < InteractiveScopeIntervalMs)
            {
                return;
            }
            Interlocked.Exchange(ref _lastInteractiveScopeTicks, now);
            UpdateScopeSource(rendered);
        }

        private CancellationTokenSource? _scopeCts;
        private long _scopeGeneration;

        private void RecomputeScope()
        {
            _ = RecomputeScopeAsync();
        }

        private async Task RecomputeScopeAsync()
        {
            byte[]? bgra = _lastScopeBgra;
            int width = _lastScopeWidth;
            int height = _lastScopeHeight;
            ScopeKind kind = _scopeMode;
            if (bgra == null || width <= 0 || height <= 0)
            {
                ClearScopeBitmap();
                return;
            }

            RenderEngineCapabilities caps = _renderEngineSeam.Capabilities;
            if (!caps.SupportsScopes)
            {
                ClearScopeBitmap();
                return;
            }

            int outWidth = kind == ScopeKind.Vectorscope ? 120 : 240;
            const int outHeight = 120;
            var cts = new CancellationTokenSource();
            var prev = Interlocked.Exchange(ref _scopeCts, cts);
            try { prev?.Cancel(); } catch { }
            prev?.Dispose();
            long generation = Interlocked.Increment(ref _scopeGeneration);

            try
            {
                ScopeData? data = await _renderEngineSeam.ComputeScopesAsync(
                    bgra, width, height, kind, outWidth, outHeight, cts.Token);
                if (cts.IsCancellationRequested ||
                    Interlocked.Read(ref _scopeGeneration) != generation ||
                    _scopeMode != kind)
                {
                    return;
                }

                if (data == null)
                {
                    ClearScopeBitmap();
                    return;
                }

                ApplyScopeData(data);
            }
            catch (OperationCanceledException)
            {
            }
            catch
            {
                if (Interlocked.Read(ref _scopeGeneration) == generation)
                {
                    ClearScopeBitmap();
                }
            }
            finally
            {
                Interlocked.CompareExchange(ref _scopeCts, null, cts);
                cts.Dispose();
            }
        }

        private void ApplyScopeData(ScopeData data)
        {
            int slotIndex = _scopeSlot ^ 1;
            WriteableBitmap? slot = _scopeSlots[slotIndex];
            if (slot == null || slot.PixelSize.Width != data.Width || slot.PixelSize.Height != data.Height)
            {
                WriteableBitmap? old = slot;
                slot = new WriteableBitmap(
                    new PixelSize(data.Width, data.Height),
                    new Vector(96, 96),
                    PixelFormat.Bgra8888,
                    AlphaFormat.Opaque);
                _scopeSlots[slotIndex] = slot;
                _bitmapRetiree.RetireIfUnreferenced(old);
            }

            using (var fb = slot.Lock())
            {
                int rowBytes = data.Width * 4;
                if (fb.RowBytes == rowBytes && data.Stride == rowBytes)
                {
                    Marshal.Copy(data.BgraBytes, 0, fb.Address, data.BgraBytes.Length);
                }
                else
                {
                    for (int y = 0; y < data.Height; y++)
                    {
                        Marshal.Copy(data.BgraBytes, y * data.Stride, fb.Address + y * fb.RowBytes, rowBytes);
                    }
                }
            }

            _scopeSlot = slotIndex;
            ScopeBitmap = slot;
        }

        private void ClearScopeBitmap()
        {
            var cts = Interlocked.Exchange(ref _scopeCts, null);
            try { cts?.Cancel(); } catch { }
            cts?.Dispose();
            ScopeBitmap = null;
        }

        #region Bound Edit Properties

        private RawEditParameters CurrentEdit => SelectedPhoto?.EditParameters ?? _fallbackParams;
        private readonly RawEditParameters _fallbackParams = new();

        public FilmProfileId FilmProfile
        {
            get => CurrentEdit.FilmProfile;
            set => SelectFilmProfile(value);
        }

        public string ActiveFilmName
        {
            get
            {
                if (FilmProfile == FilmProfileId.CustomLut)
                {
                    return CustomLutOptions.FirstOrDefault(o => string.Equals(o.CustomLutId, CurrentEdit.CustomLutId, StringComparison.OrdinalIgnoreCase))?.DisplayName
                           ?? "Custom LUT";
                }
                return FilmOptions.FirstOrDefault(o => !o.IsCustomLut && o.Id == FilmProfile)?.DisplayName ?? FilmProfile.ToString();
            }
        }

        public EditorFilmOption? SelectedFilmOption
        {
            get
            {
                if (FilmProfile == FilmProfileId.CustomLut)
                {
                    return CustomLutOptions.FirstOrDefault(o => string.Equals(o.CustomLutId, CurrentEdit.CustomLutId, StringComparison.OrdinalIgnoreCase))
                           ?? FilmOptions.FirstOrDefault(o => !o.IsCustomLut);
                }
                return FilmOptions.FirstOrDefault(o => !o.IsCustomLut && o.Id == FilmProfile);
            }
            set
            {
                if (value == null) return;
                if (value.IsSectionHeader)
                {
                    UiDispatch.Post(() => OnPropertyChanged(nameof(SelectedFilmOption)));
                    return;
                }
                bool changed = value.Id != FilmProfile ||
                    (value.IsCustomLut && !string.Equals(value.CustomLutId, CurrentEdit.CustomLutId, StringComparison.OrdinalIgnoreCase));
                if (changed)
                {
                    SelectFilmProfile(value.Id, value.CustomLutId);
                    if (value.Id != FilmProfile || (value.IsCustomLut && !string.Equals(value.CustomLutId, CurrentEdit.CustomLutId, StringComparison.OrdinalIgnoreCase)))
                    {
                        UiDispatch.Post(() => OnPropertyChanged(nameof(SelectedFilmOption)));
                    }
                }
            }
        }

        private bool _isFilmBrowserExpanded;
        public bool IsFilmBrowserExpanded
        {
            get => _isFilmBrowserExpanded;
            set
            {
                if (SetProperty(ref _isFilmBrowserExpanded, value) && value)
                {
                    ScheduleFilmThumbnailsRefresh(skipDebounce: true);
                }
            }
        }

        private bool _isSaveRecipePromptOpen;
        public bool IsSaveRecipePromptOpen
        {
            get => _isSaveRecipePromptOpen;
            set => SetProperty(ref _isSaveRecipePromptOpen, value);
        }

        private string _newRecipeName = string.Empty;
        public string NewRecipeName
        {
            get => _newRecipeName;
            set => SetProperty(ref _newRecipeName, value);
        }

        public bool HasSavedRecipes => SavedRecipes.Count > 0;
        public string SavedRecipesCountText => SavedRecipes.Count > 0 ? $"({SavedRecipes.Count})" : string.Empty;
        public bool HasFilmRecipes => FilmRecipesList.Count > 0;
        public string FilmRecipesCountText => FilmRecipesList.Count > 0 ? $"({FilmRecipesList.Count})" : string.Empty;
        public bool HasEditorPresets => EditorPresetsList.Count > 0;
        public string EditorPresetsCountText => EditorPresetsList.Count > 0 ? $"({EditorPresetsList.Count})" : string.Empty;

        private readonly Dictionary<EditorPhotoItem, RawEditParameters> _activePresetBaselines = new();
        private SavedFilmRecipeItem? _activeSavedRecipe;
        private double _activePresetAmount = 100.0;
        private bool _suppressPresetAmountApply;

        public SavedFilmRecipeItem? ActiveSavedRecipe
        {
            get => _activeSavedRecipe;
            private set
            {
                if (SetProperty(ref _activeSavedRecipe, value))
                {
                    OnPropertyChanged(nameof(HasActiveSavedRecipe));
                    OnPropertyChanged(nameof(HasActiveEditorPreset));
                    (ResetActivePresetAmountCommand as RelayCommand)?.NotifyCanExecuteChanged();
                }
            }
        }

        public bool HasActiveSavedRecipe => _activeSavedRecipe != null && SelectedPhoto != null;
        public bool HasActiveEditorPreset =>
            HasActiveSavedRecipe && IsFullEditorMode && IsEditorPresetSource(_activeSavedRecipe?.Model.SourceFormat);

        public static bool IsEditorPresetSource(string? sourceFormat) =>
            sourceFormat is "XMP" or "LRTEMPLATE" or "FujifyPreset";

        public double ActivePresetAmount
        {
            get => _activePresetAmount;
            set
            {
                double clamped = Math.Round(Math.Clamp(value, 0.0, 200.0), 0);
                if (SetProperty(ref _activePresetAmount, clamped) && !_suppressPresetAmountApply)
                {
                    ApplyActivePresetAmount(clamped);
                }
            }
        }

        private void ClearActivePresetState()
        {
            _activePresetBaselines.Clear();
            foreach (var r in SavedRecipes) r.IsActive = false;
            _suppressPresetAmountApply = true;
            _activePresetAmount = 100.0;
            OnPropertyChanged(nameof(ActivePresetAmount));
            _suppressPresetAmountApply = false;
            ActiveSavedRecipe = null;
        }

        private bool _isImportTextRecipeModalOpen;
        public bool IsImportTextRecipeModalOpen
        {
            get => _isImportTextRecipeModalOpen;
            set => SetProperty(ref _isImportTextRecipeModalOpen, value);
        }

        private string _importRecipeText = string.Empty;
        public string ImportRecipeText
        {
            get => _importRecipeText;
            set
            {
                if (SetProperty(ref _importRecipeText, value))
                {
                    UpdateImportRecipePreview();
                }
            }
        }

        private string _importRecipeName = string.Empty;
        public string ImportRecipeName
        {
            get => _importRecipeName;
            set => SetProperty(ref _importRecipeName, value);
        }

        private FujifilmRecipeParseResult? _latestImportPreview;
        private string _importRecipeParseSummary = "Paste a Fujifilm recipe above to preview detected parameters.";
        public string ImportRecipeParseSummary
        {
            get => _importRecipeParseSummary;
            private set => SetProperty(ref _importRecipeParseSummary, value);
        }

        private string _importRecipeWarningsText = string.Empty;
        public string ImportRecipeWarningsText
        {
            get => _importRecipeWarningsText;
            private set
            {
                if (SetProperty(ref _importRecipeWarningsText, value))
                {
                    OnPropertyChanged(nameof(ImportRecipeHasWarnings));
                }
            }
        }

        public bool ImportRecipeHasWarnings => !string.IsNullOrWhiteSpace(_importRecipeWarningsText);

        private bool _canApplyImportedTextRecipe;
        public bool CanApplyImportedTextRecipe
        {
            get => _canApplyImportedTextRecipe;
            private set
            {
                if (SetProperty(ref _canApplyImportedTextRecipe, value))
                {
                    (ApplyImportedTextRecipeCommand as RelayCommand)?.NotifyCanExecuteChanged();
                    (SaveAndApplyImportedTextRecipeCommand as RelayCommand)?.NotifyCanExecuteChanged();
                }
            }
        }

        public bool IsAcrosSelected => FilmProfile == FilmProfileId.Acros;
        public bool IsLutFilmSelected => FilmProfile != FilmProfileId.Neutral && FilmProfile != FilmProfileId.FLog2Flat;

        public float LutStrength
        {
            get => CurrentEdit.LutStrength;
            set => UpdateEditParam(p => p.LutStrength = Math.Clamp(value, 0f, 100f), nameof(LutStrength));
        }

        private EditorWorkMode _workMode = EditorWorkMode.FullEditor;
        public EditorWorkMode WorkMode
        {
            get => _workMode;
            set
            {
                if (SetProperty(ref _workMode, value))
                {
                    IsSaveRecipePromptOpen = false;
                    OnPropertyChanged(nameof(IsFilmRecipeMode));
                    OnPropertyChanged(nameof(IsFullEditorMode));
                    OnPropertyChanged(nameof(IsFilmRecipesPanelVisible));
                    OnPropertyChanged(nameof(IsEditorPresetsPanelVisible));
                    OnPropertyChanged(nameof(HasActiveEditorPreset));
                    OnPropertyChanged(nameof(IsDesktopHistogramVisible));
                    OnPropertyChanged(nameof(VisibleOfficialFilmOptions));
                    OnPropertyChanged(nameof(VisibleFilmOptions));
                    OnPropertyChanged(nameof(SelectedFilmOption));
                }
            }
        }
        public bool IsFilmRecipeMode => WorkMode == EditorWorkMode.FilmRecipe;
        public bool IsFullEditorMode => WorkMode == EditorWorkMode.FullEditor;

        public IEnumerable<EditorFilmOption> VisibleOfficialFilmOptions =>
            IsFilmRecipeMode
                ? FilmOptions.Where(o => !o.IsCustomLut && o.RequiresOfficialLut)
                : FilmOptions.Where(o => !o.IsCustomLut);

        public IEnumerable<EditorFilmOption> VisibleFilmOptions
        {
            get
            {
                var fuji = VisibleOfficialFilmOptions.ToList();
                if (CustomLutOptions.Count == 0)
                {
                    return fuji;
                }

                var combined = new List<EditorFilmOption>(fuji.Count + CustomLutOptions.Count + 2)
                {
                    new(FilmProfileId.Neutral, "FUJIFILM SIMULATIONS", "", "", false, false, isSectionHeader: true)
                };
                combined.AddRange(fuji);
                combined.Add(new(FilmProfileId.CustomLut, "CUSTOM LUTs", "", "", false, false, isSectionHeader: true));
                combined.AddRange(CustomLutOptions);
                return combined;
            }
        }

        public bool CanUndo => SelectedPhoto != null && SelectedPhoto.UndoHistory.Count > 0;
        public bool CanRedo => SelectedPhoto != null && SelectedPhoto.RedoHistory.Count > 0;

        public MonoColorFilter MonoFilter
        {
            get => CurrentEdit.MonoFilter;
            set
            {
                if (CurrentEdit.MonoFilter != value)
                {
                    RecordUndoBeforeMutation(nameof(MonoFilter), discrete: true);
                    CurrentEdit.MonoFilter = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(IsMonoFilterNone));
                    OnPropertyChanged(nameof(IsMonoFilterYellow));
                    OnPropertyChanged(nameof(IsMonoFilterRed));
                    OnPropertyChanged(nameof(IsMonoFilterGreen));
                    ScheduleRender();
                }
            }
        }
        public bool IsMonoFilterNone => MonoFilter == MonoColorFilter.None;
        public bool IsMonoFilterYellow => MonoFilter == MonoColorFilter.Yellow;
        public bool IsMonoFilterRed => MonoFilter == MonoColorFilter.Red;
        public bool IsMonoFilterGreen => MonoFilter == MonoColorFilter.Green;

        public WhiteBalancePreset WhiteBalance
        {
            get => CurrentEdit.WhiteBalance;
            set
            {
                if (CurrentEdit.WhiteBalance != value)
                {
                    if (!_suppressWbPresetChange)
                    {
                        RecordUndoBeforeMutation(nameof(WhiteBalance), discrete: true);
                    }
                    CurrentEdit.WhiteBalance = value;
                    OnPropertyChanged();
                    if (!_suppressWbPresetChange && SelectedPhoto != null)
                    {
                        var (k, t) = WhiteBalanceMath.PresetToTemperatureAndTint(
                            value,
                            SelectedPhoto.AsShotKelvin,
                            SelectedPhoto.AsShotTint,
                            CurrentEdit.TemperatureKelvin,
                            CurrentEdit.Tint);
                        using (SuppressRender())
                        {
                            CurrentEdit.TemperatureKelvin = k;
                            CurrentEdit.Tint = t;
                            OnPropertyChanged(nameof(TemperatureKelvin));
                            OnPropertyChanged(nameof(Tint));
                        }
                    }
                    ScheduleRender();
                }
            }
        }

        public float TemperatureKelvin
        {
            get => CurrentEdit.TemperatureKelvin;
            set
            {
                float clamped = Math.Clamp(value, 2000f, 10000f);
                if (MathF.Abs(CurrentEdit.TemperatureKelvin - clamped) > 0.5f)
                {
                    RecordUndoBeforeMutation(nameof(TemperatureKelvin));
                    CurrentEdit.TemperatureKelvin = clamped;
                    OnPropertyChanged();
                    if (!_suppressRender && CurrentEdit.WhiteBalance != WhiteBalancePreset.Custom)
                    {
                        _suppressWbPresetChange = true;
                        WhiteBalance = WhiteBalancePreset.Custom;
                        _suppressWbPresetChange = false;
                    }
                    ScheduleRender();
                }
            }
        }

        public float Tint
        {
            get => CurrentEdit.Tint;
            set
            {
                float clamped = Math.Clamp(value, -100f, 100f);
                if (MathF.Abs(CurrentEdit.Tint - clamped) > 0.1f)
                {
                    RecordUndoBeforeMutation(nameof(Tint));
                    CurrentEdit.Tint = clamped;
                    OnPropertyChanged();
                    if (!_suppressRender && CurrentEdit.WhiteBalance != WhiteBalancePreset.Custom)
                    {
                        _suppressWbPresetChange = true;
                        WhiteBalance = WhiteBalancePreset.Custom;
                        _suppressWbPresetChange = false;
                    }
                    ScheduleRender();
                }
            }
        }

        public int WbShiftRed
        {
            get => CurrentEdit.WbShiftRed;
            set => UpdateEditParam(p => p.WbShiftRed = Math.Clamp(value, -9, 9), nameof(WbShiftRed));
        }

        public int WbShiftBlue
        {
            get => CurrentEdit.WbShiftBlue;
            set => UpdateEditParam(p => p.WbShiftBlue = Math.Clamp(value, -9, 9), nameof(WbShiftBlue));
        }

        // Film Recipe mode stepped properties mapped bidirectionally to RawEditParameters
        public double FujiHighlightTone
        {
            get => Math.Round(Math.Clamp(Highlights / 25.0, -2.0, 4.0) * 2.0) / 2.0;
            set
            {
                double stepped = Math.Round(Math.Clamp(value, -2.0, 4.0) * 2.0) / 2.0;
                float mapped = (float)(stepped * 25.0);
                if (MathF.Abs(CurrentEdit.Highlights - mapped) > 0.1f)
                {
                    RecordUndoBeforeMutation(nameof(FujiHighlightTone));
                    CurrentEdit.Highlights = mapped;
                    OnPropertyChanged(nameof(FujiHighlightTone));
                    OnPropertyChanged(nameof(Highlights));
                    ScheduleRender();
                }
            }
        }

        public double FujiShadowTone
        {
            get => Math.Round(Math.Clamp(-Shadows / 25.0, -2.0, 4.0) * 2.0) / 2.0;
            set
            {
                double stepped = Math.Round(Math.Clamp(value, -2.0, 4.0) * 2.0) / 2.0;
                float mapped = (float)(-stepped * 25.0);
                if (MathF.Abs(CurrentEdit.Shadows - mapped) > 0.1f)
                {
                    RecordUndoBeforeMutation(nameof(FujiShadowTone));
                    CurrentEdit.Shadows = mapped;
                    OnPropertyChanged(nameof(FujiShadowTone));
                    OnPropertyChanged(nameof(Shadows));
                    ScheduleRender();
                }
            }
        }

        public int FujiColorStep
        {
            get => (int)Math.Round(Math.Clamp(Saturation / 12.5, -4.0, 4.0));
            set
            {
                int stepped = Math.Clamp(value, -4, 4);
                float mapped = stepped * 12.5f;
                if (MathF.Abs(CurrentEdit.Saturation - mapped) > 0.1f)
                {
                    RecordUndoBeforeMutation(nameof(FujiColorStep));
                    CurrentEdit.Saturation = mapped;
                    OnPropertyChanged(nameof(FujiColorStep));
                    OnPropertyChanged(nameof(Saturation));
                    ScheduleRender();
                }
            }
        }

        public int FujiClarityStep
        {
            get => (int)Math.Round(Math.Clamp(Clarity / 15.0, -5.0, 5.0));
            set
            {
                int stepped = Math.Clamp(value, -5, 5);
                float mapped = stepped * 15f;
                if (MathF.Abs(CurrentEdit.Clarity - mapped) > 0.1f)
                {
                    RecordUndoBeforeMutation(nameof(FujiClarityStep));
                    CurrentEdit.Clarity = mapped;
                    OnPropertyChanged(nameof(FujiClarityStep));
                    OnPropertyChanged(nameof(Clarity));
                    ScheduleRender();
                }
            }
        }

        public int FujiSharpnessStep
        {
            get => (int)Math.Round(Math.Clamp(Sharpness / 20.0, 0.0, 4.0));
            set
            {
                int stepped = Math.Clamp(value, 0, 4);
                bool clamped = stepped != value;
                float mapped = stepped > 0 ? stepped * 20f : 0f;
                if (MathF.Abs(CurrentEdit.Sharpness - mapped) > 0.1f)
                {
                    RecordUndoBeforeMutation(nameof(FujiSharpnessStep));
                    CurrentEdit.Sharpness = mapped;
                    OnPropertyChanged(nameof(FujiSharpnessStep));
                    OnPropertyChanged(nameof(Sharpness));
                    ScheduleRender();
                }
                else if (clamped)
                {
                    // Negative sharpness steps are not supported and the step is
                    // clamped to 0..4. The bound control still shows the value it
                    // asked for, so raise the clamped one back to snap it into range.
                    OnPropertyChanged(nameof(FujiSharpnessStep));
                }
            }
        }

        public int FujiNoiseReductionStep
        {
            get => (int)Math.Round(Math.Clamp(NoiseReduction / 20.0, 0.0, 4.0));
            set
            {
                int stepped = Math.Clamp(value, 0, 4);
                float mapped = stepped > 0 ? stepped * 20f : 0f;
                if (MathF.Abs(CurrentEdit.NoiseReduction - mapped) > 0.1f)
                {
                    RecordUndoBeforeMutation(nameof(FujiNoiseReductionStep));
                    CurrentEdit.NoiseReduction = mapped;
                    OnPropertyChanged(nameof(FujiNoiseReductionStep));
                    OnPropertyChanged(nameof(NoiseReduction));
                    ScheduleRender();
                }
            }
        }

        public float ExposureEv
        {
            get => CurrentEdit.ExposureEv;
            set => UpdateEditParam(p => p.ExposureEv = Math.Clamp(value, -5f, 5f), nameof(ExposureEv));
        }

        public float Contrast
        {
            get => CurrentEdit.Contrast;
            set => UpdateEditParam(p => p.Contrast = Math.Clamp(value, -100f, 100f), nameof(Contrast));
        }

        public int DynamicRange
        {
            get => CurrentEdit.DynamicRange;
            set
            {
                if (CurrentEdit.DynamicRange != value && value is 100 or 200 or 400)
                {
                    RecordUndoBeforeMutation(nameof(DynamicRange), discrete: true);
                    CurrentEdit.DynamicRange = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(IsDr100));
                    OnPropertyChanged(nameof(IsDr200));
                    OnPropertyChanged(nameof(IsDr400));
                    OnPropertyChanged(nameof(GreyCardDynamicRange));
                    ScheduleRender();
                }
            }
        }
        public bool IsDr100 => DynamicRange == 100;
        public bool IsDr200 => DynamicRange == 200;
        public bool IsDr400 => DynamicRange == 400;

        public float Highlights
        {
            get => CurrentEdit.Highlights;
            set => UpdateEditParam(p => p.Highlights = Math.Clamp(value, -100f, 100f), nameof(Highlights));
        }

        public float Shadows
        {
            get => CurrentEdit.Shadows;
            set => UpdateEditParam(p => p.Shadows = Math.Clamp(value, -100f, 100f), nameof(Shadows));
        }

        public float Whites
        {
            get => CurrentEdit.Whites;
            set => UpdateEditParam(p => p.Whites = Math.Clamp(value, -100f, 100f), nameof(Whites));
        }

        public float Blacks
        {
            get => CurrentEdit.Blacks;
            set => UpdateEditParam(p => p.Blacks = Math.Clamp(value, -100f, 100f), nameof(Blacks));
        }

        public float Saturation
        {
            get => CurrentEdit.Saturation;
            set => UpdateEditParam(p => p.Saturation = Math.Clamp(value, -100f, 100f), nameof(Saturation));
        }

        public float Vibrance
        {
            get => CurrentEdit.Vibrance;
            set => UpdateEditParam(p => p.Vibrance = Math.Clamp(value, -100f, 100f), nameof(Vibrance));
        }

        public EffectStrength ColorChrome
        {
            get => CurrentEdit.ColorChrome;
            set
            {
                if (CurrentEdit.ColorChrome != value)
                {
                    RecordUndoBeforeMutation(nameof(ColorChrome), discrete: true);
                    CurrentEdit.ColorChrome = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(IsColorChromeOff));
                    OnPropertyChanged(nameof(IsColorChromeWeak));
                    OnPropertyChanged(nameof(IsColorChromeStrong));
                    ScheduleRender();
                }
            }
        }
        public bool IsColorChromeOff => ColorChrome == EffectStrength.Off;
        public bool IsColorChromeWeak => ColorChrome == EffectStrength.Weak;
        public bool IsColorChromeStrong => ColorChrome == EffectStrength.Strong;

        public EffectStrength ColorChromeBlue
        {
            get => CurrentEdit.ColorChromeBlue;
            set
            {
                if (CurrentEdit.ColorChromeBlue != value)
                {
                    RecordUndoBeforeMutation(nameof(ColorChromeBlue), discrete: true);
                    CurrentEdit.ColorChromeBlue = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(IsFxBlueOff));
                    OnPropertyChanged(nameof(IsFxBlueWeak));
                    OnPropertyChanged(nameof(IsFxBlueStrong));
                    ScheduleRender();
                }
            }
        }
        public bool IsFxBlueOff => ColorChromeBlue == EffectStrength.Off;
        public bool IsFxBlueWeak => ColorChromeBlue == EffectStrength.Weak;
        public bool IsFxBlueStrong => ColorChromeBlue == EffectStrength.Strong;

        public float Clarity
        {
            get => CurrentEdit.Clarity;
            set => UpdateEditParam(p => p.Clarity = Math.Clamp(value, -100f, 100f), nameof(Clarity));
        }

        public float Dehaze
        {
            get => CurrentEdit.Dehaze;
            set => UpdateEditParam(p => p.Dehaze = Math.Clamp(value, -100f, 100f), nameof(Dehaze));
        }

        public float Sharpness
        {
            get => CurrentEdit.Sharpness;
            set => UpdateEditParam(p => p.Sharpness = Math.Clamp(value, 0f, 100f), nameof(Sharpness));
        }

        public float NoiseReduction
        {
            get => CurrentEdit.NoiseReduction;
            set => UpdateEditParam(p => p.NoiseReduction = Math.Clamp(value, 0f, 100f), nameof(NoiseReduction));
        }

        public float Vignette
        {
            get => CurrentEdit.Vignette;
            set
            {
                UpdateEditParam(p => p.Vignette = Math.Clamp(value, -100f, 100f), nameof(Vignette));
                OnPropertyChanged(nameof(HasVignetteEnabled));
            }
        }

        public EffectStrength Grain
        {
            get => CurrentEdit.Grain;
            set
            {
                if (CurrentEdit.Grain != value)
                {
                    RecordUndoBeforeMutation(nameof(Grain), discrete: true);
                    CurrentEdit.Grain = value;
                    CurrentEdit.GrainAmount = value switch
                    {
                        EffectStrength.Weak => 32f,
                        EffectStrength.Strong => 65f,
                        _ => 0f
                    };
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(GrainAmount));
                    OnPropertyChanged(nameof(IsGrainOff));
                    OnPropertyChanged(nameof(IsGrainWeak));
                    OnPropertyChanged(nameof(IsGrainStrong));
                    OnPropertyChanged(nameof(HasGrainEnabled));
                    ScheduleRender();
                }
            }
        }
        public bool IsGrainOff => Grain == EffectStrength.Off;
        public bool IsGrainWeak => Grain == EffectStrength.Weak;
        public bool IsGrainStrong => Grain == EffectStrength.Strong;
        public bool HasGrainEnabled => Grain != EffectStrength.Off;

        public GrainSizeOption GrainSize
        {
            get => CurrentEdit.GrainSize;
            set
            {
                if (CurrentEdit.GrainSize != value)
                {
                    RecordUndoBeforeMutation(nameof(GrainSize), discrete: true);
                    CurrentEdit.GrainSize = value;
                    CurrentEdit.GrainSizeNumeric = value == GrainSizeOption.Large ? 65f : 20f;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(GrainSizeNumeric));
                    OnPropertyChanged(nameof(IsGrainSmall));
                    OnPropertyChanged(nameof(IsGrainLarge));
                    ScheduleRender();
                }
            }
        }
        public bool IsGrainSmall => GrainSize == GrainSizeOption.Small;
        public bool IsGrainLarge => GrainSize == GrainSizeOption.Large;

        #region Tone Curve & Lens Correction Properties

        private ToneCurveChannel _activeCurveChannel = ToneCurveChannel.Rgb;
        public ToneCurveChannel ActiveCurveChannel
        {
            get => _activeCurveChannel;
            set
            {
                if (SetProperty(ref _activeCurveChannel, value))
                {
                    RaiseCurveBindings();
                }
            }
        }

        public bool IsCurveRgb => ActiveCurveChannel == ToneCurveChannel.Rgb;
        public bool IsCurveRed => ActiveCurveChannel == ToneCurveChannel.Red;
        public bool IsCurveGreen => ActiveCurveChannel == ToneCurveChannel.Green;
        public bool IsCurveBlue => ActiveCurveChannel == ToneCurveChannel.Blue;

        public IReadOnlyList<ToneCurvePoint> ActiveCurvePoints
        {
            get
            {
                var src = GetCurveList(CurrentEdit, ActiveCurveChannel);
                return new List<ToneCurvePoint>(src);
            }
        }

        public Color ActiveCurveColor => ActiveCurveChannel switch
        {
            ToneCurveChannel.Red => Color.Parse("#FF6B6B"),
            ToneCurveChannel.Green => Color.Parse("#6BFF95"),
            ToneCurveChannel.Blue => Color.Parse("#6EB8FF"),
            _ => Color.Parse("#D0B8FF")
        };

        private static List<ToneCurvePoint> GetCurveList(RawEditParameters p, ToneCurveChannel ch) => ch switch
        {
            ToneCurveChannel.Red => p.CurveRed,
            ToneCurveChannel.Green => p.CurveGreen,
            ToneCurveChannel.Blue => p.CurveBlue,
            _ => p.CurveRgb
        };

        private static void SetCurveList(RawEditParameters p, ToneCurveChannel ch, List<ToneCurvePoint> points)
        {
            var copy = new List<ToneCurvePoint>(points);
            switch (ch)
            {
                case ToneCurveChannel.Red: p.CurveRed = copy; break;
                case ToneCurveChannel.Green: p.CurveGreen = copy; break;
                case ToneCurveChannel.Blue: p.CurveBlue = copy; break;
                default: p.CurveRgb = copy; break;
            }
        }

        public void UpdateActiveCurvePoints(List<ToneCurvePoint> newPoints)
        {
            if (SelectedPhoto == null || newPoints == null) return;
            RecordUndoBeforeMutation($"ToneCurve_{ActiveCurveChannel}");
            SetCurveList(SelectedPhoto.EditParameters, ActiveCurveChannel, newPoints);
            OnPropertyChanged(nameof(ActiveCurvePoints));
            ScheduleRender();
            PropagateAutoSyncIfEnabled();
        }

        private void ExecuteResetActiveCurve()
        {
            if (SelectedPhoto == null) return;
            var current = GetCurveList(SelectedPhoto.EditParameters, ActiveCurveChannel);
            if (RawEditParameters.IsIdentityCurve(current)) return;

            RecordUndoBeforeMutation($"ResetCurve_{ActiveCurveChannel}", discrete: true);
            SetCurveList(SelectedPhoto.EditParameters, ActiveCurveChannel, [new ToneCurvePoint(0f, 0f), new ToneCurvePoint(1f, 1f)]);
            if (ActiveCurveChannel == ToneCurveChannel.Rgb)
            {
                SelectedPhoto.EditParameters.ParametricCurve.Reset();
                RaiseParametricCurveBindings();
            }
            OnPropertyChanged(nameof(ActiveCurvePoints));
            ScheduleRender(immediate: false, skipDebounce: true);
        }

        private void RaiseCurveBindings()
        {
            OnPropertyChanged(nameof(IsCurveRgb));
            OnPropertyChanged(nameof(IsCurveRed));
            OnPropertyChanged(nameof(IsCurveGreen));
            OnPropertyChanged(nameof(IsCurveBlue));
            OnPropertyChanged(nameof(ActiveCurveColor));
            OnPropertyChanged(nameof(ActiveCurvePoints));
        }

        public LensCorrectionMode LensCorrectionMode
        {
            get => CurrentEdit.LensCorrectionMode;
            set
            {
                if (CurrentEdit.LensCorrectionMode != value)
                {
                    RecordUndoBeforeMutation(nameof(LensCorrectionMode), discrete: true);
                    CurrentEdit.LensCorrectionMode = value;

                    if ((value == LensCorrectionMode.Auto || value == LensCorrectionMode.Manual) &&
                        string.IsNullOrWhiteSpace(CurrentEdit.LensProfileModel) &&
                        SelectedPhoto?.HasMatchedLensProfile == true)
                    {
                        CurrentEdit.LensProfileMaker = SelectedPhoto.MatchedLensMaker;
                        CurrentEdit.LensProfileModel = SelectedPhoto.MatchedLensModel;
                        CurrentEdit.LensCropFactor = SelectedPhoto.MatchedCropFactor;
                    }

                    RaiseLensBindings();
                    ScheduleRender(immediate: false, skipDebounce: true);
                }
            }
        }

        public bool IsLensOff => LensCorrectionMode == LensCorrectionMode.Off;
        public bool IsLensAuto => LensCorrectionMode == LensCorrectionMode.Auto;
        public bool IsLensManual => LensCorrectionMode == LensCorrectionMode.Manual;
        public bool IsLensEnabled => LensCorrectionMode != LensCorrectionMode.Off;
        public bool HasMatchedLensProfile => SelectedPhoto?.HasMatchedLensProfile == true;

        public string MatchedLensBadgeText
        {
            get
            {
                if (ActiveEngineKind == RenderEngineKind.GreyCard &&
                    SelectedPhoto?.LensMatchQuality == "approximate" &&
                    !string.IsNullOrWhiteSpace(SelectedPhoto.MatchedLensModel))
                {
                    return $"Approximate: {SelectedPhoto.MatchedLensModel} (pick to apply)";
                }
                if (ActiveEngineKind == RenderEngineKind.GreyCard &&
                    SelectedPhoto?.LensMatchQuality == "from_body" &&
                    !string.IsNullOrWhiteSpace(SelectedPhoto.MatchedLensModel))
                {
                    return $"From body: {SelectedPhoto.MatchedLensModel}";
                }
                return SelectedPhoto?.HasMatchedLensProfile == true
                    ? $"Lensfun EXIF: {SelectedPhoto.MatchedLensModel}"
                    : (!string.IsNullOrWhiteSpace(SelectedPhoto?.DetectedLensRawName)
                        ? $"EXIF: {SelectedPhoto.DetectedLensRawName} (no auto profile)"
                        : "No EXIF lens metadata found");
            }
        }

        /// <summary>S-L4: Adobe .lcp import is GreyCard only.</summary>
        public bool SupportsLcpImport => RenderEngineSeam.GreyCardEngine(_renderEngineSeam) != null;

        public string ActiveLensProfileDisplay =>
            !string.IsNullOrWhiteSpace(CurrentEdit.LensLcpFile)
                ? $"Adobe • {CurrentEdit.LensLcpFile}"
                : (!string.IsNullOrWhiteSpace(CurrentEdit.LensProfileModel)
                    ? $"{CurrentEdit.LensProfileMaker} • {CurrentEdit.LensProfileModel}".Trim(' ', '•')
                    : "None selected");

        private string _lensProfileSearchQuery = string.Empty;
        public string LensProfileSearchQuery
        {
            get => _lensProfileSearchQuery;
            set
            {
                if (SetProperty(ref _lensProfileSearchQuery, value))
                {
                    RefreshFilteredLensProfiles();
                }
            }
        }

        public LensfunProfileItem? SelectedLensProfile
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(CurrentEdit.LensLcpFile))
                {
                    return FilteredLensProfiles.FirstOrDefault(x =>
                        _lcpFiles.TryGetValue(x, out string? file) &&
                        string.Equals(file, CurrentEdit.LensLcpFile, StringComparison.OrdinalIgnoreCase));
                }
                string? m = CurrentEdit.LensProfileModel;
                if (string.IsNullOrWhiteSpace(m)) return null;
                return FilteredLensProfiles.FirstOrDefault(x =>
                    !_lcpFiles.ContainsKey(x) &&
                    string.Equals(x.Model, m, StringComparison.OrdinalIgnoreCase) &&
                    (string.IsNullOrWhiteSpace(CurrentEdit.LensProfileMaker) ||
                     string.Equals(x.Maker, CurrentEdit.LensProfileMaker, StringComparison.OrdinalIgnoreCase)));
            }
            set
            {
                if (value == null || SelectedPhoto == null) return;
                if (string.Equals(CurrentEdit.LensProfileMaker, value.Maker, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(CurrentEdit.LensProfileModel, value.Model, StringComparison.OrdinalIgnoreCase) &&
                    (!_lcpFiles.TryGetValue(value, out string? sameFile) ||
                     string.Equals(sameFile, CurrentEdit.LensLcpFile, StringComparison.OrdinalIgnoreCase)))
                {
                    return;
                }

                RecordUndoBeforeMutation(nameof(SelectedLensProfile), discrete: true);
                CurrentEdit.LensProfileMaker = value.Maker;
                if (_lcpFiles.TryGetValue(value, out string? lcpFile))
                {
                    CurrentEdit.LensLcpFile = lcpFile;
                    CurrentEdit.LensProfileModel = null;
                }
                else
                {
                    CurrentEdit.LensProfileModel = value.Model;
                    // Picking a database lens replaces an imported .lcp.
                    CurrentEdit.LensLcpFile = null;
                }
                if (CurrentEdit.LensCorrectionMode == LensCorrectionMode.Off)
                {
                    CurrentEdit.LensCorrectionMode = LensCorrectionMode.Manual;
                }
                RaiseLensBindings();
                ScheduleRender(immediate: false, skipDebounce: true);
            }
        }

        public bool LensFixDistortion
        {
            get => CurrentEdit.LensFixDistortion;
            set => UpdateLensToggle(p => p.LensFixDistortion = value, nameof(LensFixDistortion));
        }

        public float LensDistortionAmount
        {
            get => CurrentEdit.LensDistortionAmount;
            set => UpdateEditParam(p => p.LensDistortionAmount = Math.Clamp(value, 0f, 200f), nameof(LensDistortionAmount));
        }

        public bool LensFixChromaticAberration
        {
            get => CurrentEdit.LensFixChromaticAberration;
            set => UpdateLensToggle(p => p.LensFixChromaticAberration = value, nameof(LensFixChromaticAberration));
        }

        public bool LensFixVignetting
        {
            get => CurrentEdit.LensFixVignetting;
            set => UpdateLensToggle(p => p.LensFixVignetting = value, nameof(LensFixVignetting));
        }

        public float LensVignetteAmount
        {
            get => CurrentEdit.LensVignetteAmount;
            set => UpdateEditParam(p => p.LensVignetteAmount = Math.Clamp(value, 0f, 200f), nameof(LensVignetteAmount));
        }

        public float LensManualDistortion
        {
            get => CurrentEdit.LensManualDistortion;
            set => UpdateEditParam(p => p.LensManualDistortion = Math.Clamp(value, -100f, 100f), nameof(LensManualDistortion));
        }

        public float LensManualCaRed
        {
            get => CurrentEdit.LensManualCaRed;
            set => UpdateEditParam(p => p.LensManualCaRed = Math.Clamp(value, -100f, 100f), nameof(LensManualCaRed));
        }

        public float LensManualCaBlue
        {
            get => CurrentEdit.LensManualCaBlue;
            set => UpdateEditParam(p => p.LensManualCaBlue = Math.Clamp(value, -100f, 100f), nameof(LensManualCaBlue));
        }

        public float LensManualVignette
        {
            get => CurrentEdit.LensManualVignette;
            set => UpdateEditParam(p => p.LensManualVignette = Math.Clamp(value, -100f, 100f), nameof(LensManualVignette));
        }

        public bool LensConstrainCrop
        {
            get => CurrentEdit.LensConstrainCrop;
            set => UpdateLensToggle(p => p.LensConstrainCrop = value, nameof(LensConstrainCrop));
        }

        private void UpdateLensToggle(Action<RawEditParameters> setter, string propertyName)
        {
            if (SelectedPhoto == null) return;
            RecordUndoBeforeMutation(propertyName, discrete: true);
            setter(SelectedPhoto.EditParameters);
            OnPropertyChanged(propertyName);
            ScheduleRender(immediate: false, skipDebounce: true);
        }

        private async Task ExecuteImportLensProfileAsync()
        {
            if (RenderEngineSeam.GreyCardEngine(_renderEngineSeam) is not { } greyEngine)
            {
                StatusMessage = "Adobe lens profiles are imported on the GreyCard engine.";
                return;
            }
            var owner = OwnerWindowResolver?.Invoke();
            var files = await _dialogService.ShowOpenLcpFilesDialogAsync(
                owner, "Import Adobe lens profile (.lcp)");
            if (files.Count == 0) return;
            int imported = 0;
            foreach (string file in files)
            {
                string? stored = greyEngine.ImportLcp(file, out string? error);
                if (stored == null)
                {
                    StatusMessage = error ?? "The lens profile could not be imported.";
                    continue;
                }
                imported++;
                if (CurrentEdit != null)
                {
                    CurrentEdit.LensLcpFile = stored;
                    CurrentEdit.LensProfileMaker = "Adobe";
                    CurrentEdit.LensProfileModel = null;
                    CurrentEdit.LensCorrectionMode = LensCorrectionMode.Manual;
                }
            }
            if (imported > 0)
            {
                RefreshFilteredLensProfiles();
                RaiseLensBindings();
                ScheduleRender(immediate: false, skipDebounce: true);
                StatusMessage = imported == 1
                    ? "Imported an Adobe lens profile"
                    : $"Imported {imported} Adobe lens profiles";
            }
        }

        private void ExecuteUseMatchedLensProfile()
        {
            if (SelectedPhoto == null || !SelectedPhoto.HasMatchedLensProfile) return;
            RecordUndoBeforeMutation(nameof(ExecuteUseMatchedLensProfile), discrete: true);
            SelectedPhoto.EditParameters.LensProfileMaker = SelectedPhoto.MatchedLensMaker;
            SelectedPhoto.EditParameters.LensProfileModel = SelectedPhoto.MatchedLensModel;
            SelectedPhoto.EditParameters.LensCropFactor = SelectedPhoto.MatchedCropFactor;
            SelectedPhoto.EditParameters.LensFocalLengthMm = SelectedPhoto.DetectedFocalLengthMm;
            SelectedPhoto.EditParameters.LensAperture = SelectedPhoto.DetectedAperture;
            if (ActiveEngineKind == RenderEngineKind.GreyCard)
            {
                // The acknowledged lens becomes an explicit choice; the
                // automatic path never applies an approximate name.
                SelectedPhoto.EditParameters.LensCorrectionMode = LensCorrectionMode.Manual;
                SelectedPhoto.EditParameters.LensLcpFile = null;
            }
            else if (SelectedPhoto.EditParameters.LensCorrectionMode == LensCorrectionMode.Off)
            {
                SelectedPhoto.EditParameters.LensCorrectionMode = LensCorrectionMode.Auto;
            }
            EnsureSelectedProfileVisibleInList();
            RaiseLensBindings();
            ScheduleRender(immediate: false, skipDebounce: true);
        }

        public void RefreshFilteredLensProfiles()
        {
            FilteredLensProfiles.Clear();
            _lcpFiles.Clear();
            if (RenderEngineSeam.GreyCardEngine(_renderEngineSeam) is { } greyEngine &&
                (_activePreviewOpenImage ?? _activeFullOpenImage) is GreyCardOpenImage greyImage)
            {
                // S-L4: the GreyCard database's lenses, on the body's
                // mounts and off them for an adapter, plus its Adobe
                // profiles. An off-mount lens is hidden until the search
                // names it, as GreyCard's picker does.
                bool searching = !string.IsNullOrWhiteSpace(_lensProfileSearchQuery);
                foreach (GreyCardLensOption option in greyEngine.ListLenses(greyImage, offMount: true))
                {
                    if (option.OffMount && !searching) continue;
                    if (searching &&
                        option.Name.IndexOf(_lensProfileSearchQuery, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                    var row = new LensfunProfileItem(
                        option.Source == "lcp" ? "Adobe" : option.Maker ?? "Lensfun",
                        option.Name);
                    FilteredLensProfiles.Add(row);
                    if (option.Source == "lcp" && option.File != null)
                        _lcpFiles[row] = option.File;
                }
            }
            else
            {
                string? makeHint = string.IsNullOrWhiteSpace(_lensProfileSearchQuery)
                    ? SelectedPhoto?.MatchedLensMaker
                    : null;
                foreach (var item in DngLabNative.SearchLensfunProfiles(_lensProfileSearchQuery, makeHint))
                {
                    FilteredLensProfiles.Add(item);
                }
            }
            EnsureSelectedProfileVisibleInList();
            OnPropertyChanged(nameof(SelectedLensProfile));
        }

        private void EnsureSelectedProfileVisibleInList()
        {
            string maker = CurrentEdit.LensProfileMaker ?? string.Empty;
            string model = CurrentEdit.LensProfileModel ?? string.Empty;
            if (string.IsNullOrWhiteSpace(model)) return;

            bool present = FilteredLensProfiles.Any(x =>
                string.Equals(x.Model, model, StringComparison.OrdinalIgnoreCase) &&
                (string.IsNullOrWhiteSpace(maker) || string.Equals(x.Maker, maker, StringComparison.OrdinalIgnoreCase)));
            if (!present)
            {
                FilteredLensProfiles.Insert(0, new LensfunProfileItem(maker, model));
            }
        }

        private void RaiseLensBindings()
        {
            OnPropertyChanged(nameof(LensCorrectionMode));
            OnPropertyChanged(nameof(IsLensOff));
            OnPropertyChanged(nameof(IsLensAuto));
            OnPropertyChanged(nameof(IsLensManual));
            OnPropertyChanged(nameof(IsLensEnabled));
            OnPropertyChanged(nameof(HasMatchedLensProfile));
            OnPropertyChanged(nameof(MatchedLensBadgeText));
            OnPropertyChanged(nameof(SupportsLcpImport));
            OnPropertyChanged(nameof(ActiveLensProfileDisplay));
            EnsureSelectedProfileVisibleInList();
            OnPropertyChanged(nameof(SelectedLensProfile));
            OnPropertyChanged(nameof(LensFixDistortion));
            OnPropertyChanged(nameof(LensDistortionAmount));
            OnPropertyChanged(nameof(LensFixChromaticAberration));
            OnPropertyChanged(nameof(LensFixVignetting));
            OnPropertyChanged(nameof(LensVignetteAmount));
            OnPropertyChanged(nameof(LensManualDistortion));
            OnPropertyChanged(nameof(LensManualCaRed));
            OnPropertyChanged(nameof(LensManualCaBlue));
            OnPropertyChanged(nameof(LensManualVignette));
            OnPropertyChanged(nameof(LensConstrainCrop));
        }

        #region Crop & Rotate Tool

        private bool _isCropMode;
        public bool IsCropMode
        {
            get => _isCropMode;
            set
            {
                if (SetProperty(ref _isCropMode, value))
                {
                    // Entering or leaving crop changes what a frame shows.
                    ResetViewportPresentationEpoch();
                    if (value && IsMaskMode)
                    {
                        IsMaskMode = false;
                    }
                    if (value && IsSpotMode)
                    {
                        IsSpotMode = false;
                    }
                    if (value && IsRedEyeMode)
                    {
                        IsRedEyeMode = false;
                    }
                    if (!value && SelectedPhoto != null)
                    {
                        _catalogService.UpsertEntry(SelectedPhoto.FilePath, SelectedPhoto.EditParameters, persistImmediately: false);
                    }
                    if (value) NotifyToolModeActivatedForMobile("Crop");
                    else RaiseMobileLayoutProperties();
                    RaiseToolVisibilityProperties();
                    IsFitZoom = true;
                    ScheduleRender(immediate: true, skipDebounce: true, saveToCatalog: false);
                }
            }
        }

        public float CropLeft => CurrentEdit.CropLeft;
        public float CropTop => CurrentEdit.CropTop;
        public float CropWidth => CurrentEdit.CropWidth;
        public float CropHeight => CurrentEdit.CropHeight;

        public float StraightenAngleDeg
        {
            get => CurrentEdit.StraightenAngleDeg;
            set
            {
                float clamped = Math.Clamp(value, -45f, 45f);
                if (MathF.Abs(CurrentEdit.StraightenAngleDeg - clamped) > 0.01f && SelectedPhoto != null)
                {
                    RecordUndoBeforeMutation(nameof(StraightenAngleDeg));
                    CurrentEdit.StraightenAngleDeg = clamped;
                    OnPropertyChanged(nameof(StraightenAngleDeg));
                    OnPropertyChanged(nameof(CropAngleDisplay));
                    if (!IsCropMode)
                    {
                        ScheduleRender(immediate: false);
                    }
                }
            }
        }

        public string CropAngleDisplay => $"{StraightenAngleDeg:+0.0;-0.0;0.0}°";

        public CropAspectRatioPreset CropAspectPreset => CurrentEdit.CropAspectPreset;
        public bool IsCropOriginal => CropAspectPreset == CropAspectRatioPreset.Original;
        public bool IsCropFree => CropAspectPreset == CropAspectRatioPreset.Free;
        public bool IsCrop1x1 => CropAspectPreset == CropAspectRatioPreset.Ratio1x1;
        public bool IsCrop4x5 => CropAspectPreset == CropAspectRatioPreset.Ratio4x5;
        public bool IsCrop5x7 => CropAspectPreset == CropAspectRatioPreset.Ratio5x7;
        public bool IsCrop4x3 => CropAspectPreset == CropAspectRatioPreset.Ratio4x3;
        public bool IsCrop3x2 => CropAspectPreset == CropAspectRatioPreset.Ratio3x2;
        public bool IsCrop16x9 => CropAspectPreset == CropAspectRatioPreset.Ratio16x9;
        public bool IsCropCustom => CropAspectPreset == CropAspectRatioPreset.Custom;
        public bool IsCropAspectPortrait => CurrentEdit.CropAspectPortrait;

        public float CropCustomWidthRatio
        {
            get => CurrentEdit.CropCustomWidthRatio;
            set
            {
                float clamped = Math.Clamp(value, 0.1f, 100f);
                if (MathF.Abs(CurrentEdit.CropCustomWidthRatio - clamped) > 0.001f && SelectedPhoto != null)
                {
                    RecordUndoBeforeMutation(nameof(CropCustomWidthRatio));
                    CurrentEdit.CropCustomWidthRatio = clamped;
                    OnPropertyChanged(nameof(CropCustomWidthRatio));
                    if (CropAspectPreset == CropAspectRatioPreset.Custom)
                    {
                        ApplyLockedAspectCentered();
                    }
                }
            }
        }

        public float CropCustomHeightRatio
        {
            get => CurrentEdit.CropCustomHeightRatio;
            set
            {
                float clamped = Math.Clamp(value, 0.1f, 100f);
                if (MathF.Abs(CurrentEdit.CropCustomHeightRatio - clamped) > 0.001f && SelectedPhoto != null)
                {
                    RecordUndoBeforeMutation(nameof(CropCustomHeightRatio));
                    CurrentEdit.CropCustomHeightRatio = clamped;
                    OnPropertyChanged(nameof(CropCustomHeightRatio));
                    if (CropAspectPreset == CropAspectRatioPreset.Custom)
                    {
                        ApplyLockedAspectCentered();
                    }
                }
            }
        }

        public string CropDimensionsDisplay
        {
            get
            {
                var raw = _activeFullRaw ?? _activePreviewRaw ?? _activeDecodedRaw;
                if (raw == null) return string.Empty;
                int orientedW = (CurrentEdit.Rotation90Steps % 2 != 0) ? raw.Height : raw.Width;
                int orientedH = (CurrentEdit.Rotation90Steps % 2 != 0) ? raw.Width : raw.Height;
                int w = Math.Max(2, (int)Math.Round(orientedW * CurrentEdit.CropWidth));
                int h = Math.Max(2, (int)Math.Round(orientedH * CurrentEdit.CropHeight));
                return $"{w} × {h} px";
            }
        }

        public float GetOrientedImageAspect()
        {
            var raw = _activeFullRaw ?? _activePreviewRaw ?? _activeDecodedRaw;
            if (raw == null || raw.Width <= 0 || raw.Height <= 0)
            {
                return ReferencePixelWidth > 0 && ReferencePixelHeight > 0
                    ? (float)ReferencePixelWidth / ReferencePixelHeight
                    : 1.5f;
            }
            bool swap = (CurrentEdit.Rotation90Steps % 2) != 0;
            return swap ? (float)raw.Height / raw.Width : (float)raw.Width / raw.Height;
        }

        public float? GetActiveTargetAspectRatio()
        {
            return ImageGeometryTransform.ResolveTargetAspectRatio(
                CurrentEdit.CropAspectPreset,
                GetOrientedImageAspect(),
                CurrentEdit.CropCustomWidthRatio,
                CurrentEdit.CropCustomHeightRatio,
                CurrentEdit.CropAspectPortrait);
        }

        public void SetCropAspectPreset(CropAspectRatioPreset preset)
        {
            if (SelectedPhoto == null) return;
            RecordUndoBeforeMutation(nameof(CropAspectPreset), discrete: true);
            CurrentEdit.CropAspectPreset = preset;
            if (preset is CropAspectRatioPreset.Original or CropAspectRatioPreset.Custom)
            {
                CurrentEdit.CropAspectPortrait = false;
            }
            if (preset != CropAspectRatioPreset.Free)
            {
                ApplyLockedAspectCentered();
            }
            else
            {
                RaiseCropBindings();
                if (!IsCropMode) ScheduleRender(immediate: false, skipDebounce: true);
            }
        }

        private void ApplyLockedAspectCentered()
        {
            if (SelectedPhoto == null) return;
            float imgAspect = GetOrientedImageAspect();
            float? target = GetActiveTargetAspectRatio();
            if (target != null)
            {
                var (l, t, w, h) = ImageGeometryTransform.ComputeCenteredCropForAspect(imgAspect, target.Value);
                CurrentEdit.CropLeft = l;
                CurrentEdit.CropTop = t;
                CurrentEdit.CropWidth = w;
                CurrentEdit.CropHeight = h;
            }
            RaiseCropBindings();
            if (!IsCropMode) ScheduleRender(immediate: false, skipDebounce: true);
        }

        private void ExecuteFlipCropAspect()
        {
            if (SelectedPhoto == null) return;
            RecordUndoBeforeMutation(nameof(ExecuteFlipCropAspect), discrete: true);
            if (CurrentEdit.CropAspectPreset == CropAspectRatioPreset.Custom)
            {
                (CurrentEdit.CropCustomWidthRatio, CurrentEdit.CropCustomHeightRatio) =
                    (CurrentEdit.CropCustomHeightRatio, CurrentEdit.CropCustomWidthRatio);
                ApplyLockedAspectCentered();
            }
            else if (CurrentEdit.CropAspectPreset == CropAspectRatioPreset.Free)
            {
                float imgAspect = GetOrientedImageAspect();
                float curAspect = (CurrentEdit.CropWidth * imgAspect) / MathF.Max(0.05f, CurrentEdit.CropHeight);
                var (l, t, w, h) = ImageGeometryTransform.ComputeCenteredCropForAspect(imgAspect, 1.0f / MathF.Max(0.1f, curAspect));
                CurrentEdit.CropLeft = l;
                CurrentEdit.CropTop = t;
                CurrentEdit.CropWidth = w;
                CurrentEdit.CropHeight = h;
                RaiseCropBindings();
                if (!IsCropMode) ScheduleRender(immediate: false, skipDebounce: true);
            }
            else
            {
                CurrentEdit.CropAspectPortrait = !CurrentEdit.CropAspectPortrait;
                ApplyLockedAspectCentered();
            }
        }

        public void ApplyRotate90Step(int delta)
        {
            if (SelectedPhoto == null) return;
            RecordUndoBeforeMutation(nameof(RawEditParameters.Rotation90Steps), discrete: true);
            int next = (((CurrentEdit.Rotation90Steps + delta) % 4) + 4) % 4;
            int normDelta = ((delta % 4) + 4) % 4;

            // Rotate crop rectangle along with 90-deg orientation step cleanly
            float l = CurrentEdit.CropLeft;
            float t = CurrentEdit.CropTop;
            float w = CurrentEdit.CropWidth;
            float h = CurrentEdit.CropHeight;
            if (normDelta == 1) // 90 CW: (x, y) -> (1 - y - h, x)
            {
                CurrentEdit.CropLeft = Math.Clamp(1f - t - h, 0f, 0.95f);
                CurrentEdit.CropTop = Math.Clamp(l, 0f, 0.95f);
                CurrentEdit.CropWidth = Math.Clamp(h, 0.05f, 1f - CurrentEdit.CropLeft);
                CurrentEdit.CropHeight = Math.Clamp(w, 0.05f, 1f - CurrentEdit.CropTop);
            }
            else if (normDelta == 3) // 90 CCW: (x, y) -> (y, 1 - x - w)
            {
                CurrentEdit.CropLeft = Math.Clamp(t, 0f, 0.95f);
                CurrentEdit.CropTop = Math.Clamp(1f - l - w, 0f, 0.95f);
                CurrentEdit.CropWidth = Math.Clamp(h, 0.05f, 1f - CurrentEdit.CropLeft);
                CurrentEdit.CropHeight = Math.Clamp(w, 0.05f, 1f - CurrentEdit.CropTop);
            }

            CurrentEdit.Rotation90Steps = next;
            MaskEvaluator.RotateMasks90(CurrentEdit.Masks, normDelta);
            RaiseCropBindings();
            RefreshMasksFromParameters();
            ScheduleRender(immediate: true, skipDebounce: true);
        }

        public void BeginCropInteraction()
        {
            if (SelectedPhoto == null) return;
            RecordUndoBeforeMutation("CropRect", discrete: true);
        }

        public void CommitCropInteraction()
        {
            if (SelectedPhoto == null) return;
            _catalogService.UpsertEntry(SelectedPhoto.FilePath, SelectedPhoto.EditParameters, persistImmediately: false);
            if (!IsCropMode)
            {
                ScheduleRender(immediate: true, skipDebounce: true, saveToCatalog: false);
            }
        }

        public void BeginRotateInteraction()
        {
            if (SelectedPhoto == null) return;
            RecordUndoBeforeMutation(nameof(StraightenAngleDeg), discrete: true);
        }

        public void SetStraightenAngleLive(float angleDeg)
        {
            if (SelectedPhoto == null) return;
            float clamped = Math.Clamp(angleDeg, -45f, 45f);
            if (MathF.Abs(CurrentEdit.StraightenAngleDeg - clamped) > 0.005f)
            {
                CurrentEdit.StraightenAngleDeg = clamped;
                OnPropertyChanged(nameof(StraightenAngleDeg));
                OnPropertyChanged(nameof(CropAngleDisplay));
            }
        }

        public void CommitRotateInteraction(bool angleChanged)
        {
            if (SelectedPhoto == null) return;
            _catalogService.UpsertEntry(SelectedPhoto.FilePath, SelectedPhoto.EditParameters, persistImmediately: false);
            if (angleChanged && !IsCropMode)
            {
                ScheduleRender(immediate: true, skipDebounce: true, saveToCatalog: false);
            }
        }

        public void SetCropRect(float left, float top, float width, float height, bool recordUndo = false)
        {
            if (SelectedPhoto == null) return;
            float l = Math.Clamp(left, 0f, 0.95f);
            float t = Math.Clamp(top, 0f, 0.95f);
            float w = Math.Clamp(width, 0.05f, 1f - l);
            float h = Math.Clamp(height, 0.05f, 1f - t);

            if (recordUndo)
            {
                RecordUndoBeforeMutation("CropRect");
            }
            CurrentEdit.CropLeft = l;
            CurrentEdit.CropTop = t;
            CurrentEdit.CropWidth = w;
            CurrentEdit.CropHeight = h;

            // Only update lightweight crop coordinates during live drag (never re-render full RAW per pixel!)
            OnPropertyChanged(nameof(CropLeft));
            OnPropertyChanged(nameof(CropTop));
            OnPropertyChanged(nameof(CropWidth));
            OnPropertyChanged(nameof(CropHeight));
            OnPropertyChanged(nameof(CropDimensionsDisplay));

            if (!IsCropMode)
            {
                ScheduleRender(immediate: false, skipDebounce: false);
            }
        }

        private void ExecuteResetCrop()
        {
            if (SelectedPhoto == null) return;
            RecordUndoBeforeMutation(nameof(ExecuteResetCrop), discrete: true);
            CurrentEdit.Rotation90Steps = 0;
            CurrentEdit.StraightenAngleDeg = 0f;
            CurrentEdit.CropLeft = 0f;
            CurrentEdit.CropTop = 0f;
            CurrentEdit.CropWidth = 1f;
            CurrentEdit.CropHeight = 1f;
            CurrentEdit.CropAspectPreset = CropAspectRatioPreset.Original;
            CurrentEdit.CropAspectPortrait = false;
            RaiseCropBindings();
            ScheduleRender(immediate: true, skipDebounce: true);
        }

        private void RaiseCropBindings()
        {
            OnPropertyChanged(nameof(CropLeft));
            OnPropertyChanged(nameof(CropTop));
            OnPropertyChanged(nameof(CropWidth));
            OnPropertyChanged(nameof(CropHeight));
            OnPropertyChanged(nameof(StraightenAngleDeg));
            OnPropertyChanged(nameof(CropAngleDisplay));
            OnPropertyChanged(nameof(CropAspectPreset));
            OnPropertyChanged(nameof(IsCropOriginal));
            OnPropertyChanged(nameof(IsCropFree));
            OnPropertyChanged(nameof(IsCrop1x1));
            OnPropertyChanged(nameof(IsCrop4x5));
            OnPropertyChanged(nameof(IsCrop5x7));
            OnPropertyChanged(nameof(IsCrop4x3));
            OnPropertyChanged(nameof(IsCrop3x2));
            OnPropertyChanged(nameof(IsCrop16x9));
            OnPropertyChanged(nameof(IsCropCustom));
            OnPropertyChanged(nameof(IsCropAspectPortrait));
            OnPropertyChanged(nameof(CropCustomWidthRatio));
            OnPropertyChanged(nameof(CropCustomHeightRatio));
            OnPropertyChanged(nameof(CropDimensionsDisplay));
        }

        #endregion

        private static string BuildLensCacheKey(string filePath, bool isFull, RawEditParameters p, DecodedLinearRaw? source = null) =>
            $"{filePath}|{(isFull ? 'F' : 'P')}|{source?.Width ?? 0}x{source?.Height ?? 0}|{p.LensCorrectionMode}|{p.LensProfileMaker}|{p.LensProfileModel}|{p.LensCropFactor:F3}|{p.LensFocalLengthMm:F2}|{p.LensAperture:F2}|{p.LensFixDistortion}|{p.LensDistortionAmount:F1}|{p.LensFixChromaticAberration}|{p.LensFixVignetting}|{p.LensVignetteAmount:F1}|{p.LensManualDistortion:F1}|{p.LensManualCaRed:F1}|{p.LensManualCaBlue:F1}|{p.LensManualVignette:F1}|{p.LensConstrainCrop}";

        private DecodedLinearRaw GetOrComputeLensCorrectedRaw(EditorPhotoItem photo, DecodedLinearRaw source, RawEditParameters p, bool isFull)
        {
            if (p.LensCorrectionMode == LensCorrectionMode.Off)
            {
                return source;
            }

            string key = BuildLensCacheKey(photo.FilePath, isFull, p, source);
            lock (_lensCacheLock)
            {
                if (isFull && _cachedLensFullRaw != null && string.Equals(_cachedLensFullKey, key, StringComparison.Ordinal))
                {
                    return _cachedLensFullRaw;
                }
                if (!isFull && _cachedLensPreviewRaw != null && string.Equals(_cachedLensPreviewKey, key, StringComparison.Ordinal))
                {
                    return _cachedLensPreviewRaw;
                }
            }

            DecodedLinearRaw corrected = RenderSupport.ApplyOpticalLensCorrectionIfEnabled(
                source, p, out string? lensWarning);
            if (!string.IsNullOrWhiteSpace(lensWarning))
            {
                string text = lensWarning!;
                UiDispatch.Post(() => StatusMessage = text);
            }
            lock (_lensCacheLock)
            {
                if (isFull)
                {
                    _cachedLensFullRaw = corrected;
                    _cachedLensFullKey = key;
                }
                else
                {
                    _cachedLensPreviewRaw = corrected;
                    _cachedLensPreviewKey = key;
                }
            }
            return corrected;
        }

        private DecodedLinearRaw? _cachedGeomPreviewRaw;
        private string? _cachedGeomPreviewKey;
        private DecodedLinearRaw? _cachedGeomFullRaw;
        private string? _cachedGeomFullKey;

        private DecodedLinearRaw GetOrComputeTransformedRaw(
            EditorPhotoItem photo,
            DecodedLinearRaw source,
            RawEditParameters p,
            bool isFull,
            bool applyCrop,
            bool applyStraighten = true)
        {
            DecodedLinearRaw optical = GetOrComputeLensCorrectedRaw(photo, source, p, isFull);
            int rot = ((p.Rotation90Steps % 4) + 4) % 4;
            bool hasFlip = p.FlipHorizontal || p.FlipVertical;
            double[] forwardH = PerspectiveSolver.ComposeEffectiveHomography(p);
            bool hasPersp = !PerspectiveSolver.IsIdentity(forwardH);
            bool hasStraighten = applyStraighten && MathF.Abs(p.StraightenAngleDeg) > 0.05f;
            bool hasCrop = applyCrop && p.HasCrop;
            if (rot == 0 && !hasFlip && !hasPersp && !hasStraighten && !hasCrop)
            {
                return optical;
            }

            string cropKey = hasCrop ? $"{p.CropLeft:F4},{p.CropTop:F4},{p.CropWidth:F4},{p.CropHeight:F4}" : "full";
            float angleKey = hasStraighten ? p.StraightenAngleDeg : 0f;
            string perspKey = hasPersp ? string.Join(',', forwardH.Select(v => v.ToString("F4"))) : "id";
            string geomKey = $"{BuildLensCacheKey(photo.FilePath, isFull, p, source)}|{rot}|{hasFlip}|{p.FlipHorizontal}|{p.FlipVertical}|{angleKey:F2}|{perspKey}|{p.PerspectiveConstrainCrop}|{cropKey}";
            lock (_lensCacheLock)
            {
                if (isFull && _cachedGeomFullRaw != null && string.Equals(_cachedGeomFullKey, geomKey, StringComparison.Ordinal))
                {
                    return _cachedGeomFullRaw;
                }
                if (!isFull && _cachedGeomPreviewRaw != null && string.Equals(_cachedGeomPreviewKey, geomKey, StringComparison.Ordinal))
                {
                    return _cachedGeomPreviewRaw;
                }
            }

            DecodedLinearRaw transformed = ImageGeometryTransform.ApplyTransform(optical, p, applyCrop, applyStraighten: applyStraighten);
            lock (_lensCacheLock)
            {
                if (isFull)
                {
                    _cachedGeomFullRaw = transformed;
                    _cachedGeomFullKey = geomKey;
                }
                else
                {
                    _cachedGeomPreviewRaw = transformed;
                    _cachedGeomPreviewKey = geomKey;
                }
            }
            return transformed;
        }

        private void ClearLensRawCaches()
        {
            lock (_lensCacheLock)
            {
                _cachedLensPreviewRaw = null;
                _cachedLensPreviewKey = null;
                _cachedLensFullRaw = null;
                _cachedLensFullKey = null;
                _cachedGeomPreviewRaw = null;
                _cachedGeomPreviewKey = null;
                _cachedGeomFullRaw = null;
                _cachedGeomFullKey = null;
                _maskInteractiveSrcRaw = null;
                _maskInteractiveProxyRaw = null;
            }
        }

        private static float TryParseFirstFloat(string? text, float fallback)
        {
            if (string.IsNullOrWhiteSpace(text)) return fallback;
            int start = -1;
            int end = -1;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (start < 0)
                {
                    if (char.IsDigit(c) || c == '-' || c == '+')
                    {
                        start = i;
                        end = i + 1;
                    }
                }
                else
                {
                    if (char.IsDigit(c) || c == '.' || c == ',')
                    {
                        end = i + 1;
                    }
                    else
                    {
                        break;
                    }
                }
            }
            if (start < 0 || end <= start) return fallback;
            string slice = text[start..end].Replace(',', '.');
            return float.TryParse(slice, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float parsed)
                ? parsed
                : fallback;
        }

        #endregion

        /// <summary>
        /// Temporarily suppresses rendering, undo recording and catalog
        /// persistence while a batch of edits is applied. Dispose always
        /// restores the previous state, including when a mutation throws.
        /// </summary>
        private SuppressRenderScope SuppressRender() => new(this);

        private readonly struct SuppressRenderScope : IDisposable
        {
            private readonly PhotoEditorViewModel _owner;
            private readonly bool _previous;

            internal SuppressRenderScope(PhotoEditorViewModel owner)
            {
                _owner = owner;
                _previous = owner._suppressRender;
                owner._suppressRender = true;
            }

            public void Dispose() => _owner._suppressRender = _previous;
        }

        private void RecordUndoBeforeMutation(string groupKey, bool discrete = false)
        {
            if (_suppressRender || SelectedPhoto == null) return;

            var now = DateTime.UtcNow;
            bool shouldPush = discrete ||
                              !string.Equals(_lastUndoGroupKey, groupKey, StringComparison.Ordinal) ||
                              (now - _lastUndoPushUtc).TotalMilliseconds > 600.0;

            if (shouldPush)
            {
                if (SelectedPhoto.UndoHistory.Count >= 50)
                {
                    // Trim oldest while keeping stack order intact
                    var keep = SelectedPhoto.UndoHistory.Take(49).Reverse().ToList();
                    SelectedPhoto.UndoHistory.Clear();
                    foreach (var item in keep) SelectedPhoto.UndoHistory.Push(item);
                }

                SelectedPhoto.UndoHistory.Push(SelectedPhoto.EditParameters.Clone());
                SelectedPhoto.RedoHistory.Clear();
                _lastUndoGroupKey = groupKey;
                OnPropertyChanged(nameof(CanUndo));
                OnPropertyChanged(nameof(CanRedo));
                NotifyCommandStates();
            }

            _lastUndoPushUtc = now;
        }

        private void UpdateEditParam(Action<RawEditParameters> setter, string propertyName)
        {
            if (SelectedPhoto == null) return;
            bool diag = ViewportDiagnostics.Enabled;
            long diagStart = 0, diagMark = 0, diagAllocStart = 0;
            double diagUndo = 0, diagNotify = 0, diagSchedule = 0, diagSync = 0;
            double? diagOld = null;
            long diagGenBefore = 0;
            if (diag)
            {
                diagStart = System.Diagnostics.Stopwatch.GetTimestamp();
                diagGenBefore = Interlocked.Read(ref _renderGeneration);
                diagOld = ViewportDiagnostics.ReadNumericProperty(this, propertyName);
                diagAllocStart = GC.GetAllocatedBytesForCurrentThread();
                diagMark = System.Diagnostics.Stopwatch.GetTimestamp();
            }
            RecordUndoBeforeMutation(propertyName);
            if (diag)
            {
                diagUndo = ViewportDiagnostics.DurationMs(diagMark, System.Diagnostics.Stopwatch.GetTimestamp());
                diagMark = System.Diagnostics.Stopwatch.GetTimestamp();
            }
            setter(SelectedPhoto.EditParameters);
            OnPropertyChanged(propertyName);

            switch (propertyName)
            {
                case nameof(Highlights):
                    OnPropertyChanged(nameof(FujiHighlightTone));
                    break;
                case nameof(Shadows):
                    OnPropertyChanged(nameof(FujiShadowTone));
                    break;
                case nameof(Saturation):
                    OnPropertyChanged(nameof(FujiColorStep));
                    break;
                case nameof(Clarity):
                    OnPropertyChanged(nameof(FujiClarityStep));
                    break;
                case nameof(Sharpness):
                    OnPropertyChanged(nameof(FujiSharpnessStep));
                    break;
                case nameof(NoiseReduction):
                    OnPropertyChanged(nameof(FujiNoiseReductionStep));
                    break;
            }

            if (diag)
            {
                diagNotify = ViewportDiagnostics.DurationMs(diagMark, System.Diagnostics.Stopwatch.GetTimestamp());
                diagMark = System.Diagnostics.Stopwatch.GetTimestamp();
            }
            ScheduleRender();
            if (diag)
            {
                diagSchedule = ViewportDiagnostics.DurationMs(diagMark, System.Diagnostics.Stopwatch.GetTimestamp());
                diagMark = System.Diagnostics.Stopwatch.GetTimestamp();
            }
            PropagateAutoSyncIfEnabled();
            if (diag)
            {
                diagSync = ViewportDiagnostics.DurationMs(diagMark, System.Diagnostics.Stopwatch.GetTimestamp());
                long diagAlloc = Math.Max(0, GC.GetAllocatedBytesForCurrentThread() - diagAllocStart);
                ViewportDiagnostics.EditParam(
                    SelectedPhoto?.FilePath, propertyName, diagOld,
                    ViewportDiagnostics.ReadNumericProperty(this, propertyName),
                    diagStart, diagUndo, diagNotify, diagSchedule, diagSync,
                    _isExplicitSliderDrag, diagGenBefore, Interlocked.Read(ref _renderGeneration),
                    SelectedPhoto != null, diagAlloc);
            }
        }

        private void SelectFilmProfile(FilmProfileId id, string? customLutId = null)
        {
            var opt = id == FilmProfileId.CustomLut
                ? CustomLutOptions.FirstOrDefault(o => string.Equals(o.CustomLutId, customLutId, StringComparison.OrdinalIgnoreCase))
                : FilmOptions.FirstOrDefault(o => !o.IsCustomLut && o.Id == id);
            if (opt != null && opt.RequiresOfficialLut && !opt.IsInstalled)
            {
                IsLutSetupOpen = true;
                StatusMessage = $"Install the official GFX ETERNA 55 LUT pack to use {opt.DisplayName}.";
                return;
            }

            string? nextCustomId = id == FilmProfileId.CustomLut ? customLutId : null;
            if (SelectedPhoto != null &&
                (SelectedPhoto.EditParameters.FilmProfile != id ||
                 !string.Equals(SelectedPhoto.EditParameters.CustomLutId, nextCustomId, StringComparison.OrdinalIgnoreCase)))
            {
                RecordUndoBeforeMutation(nameof(FilmProfile), discrete: true);
                SelectedPhoto.EditParameters.FilmProfile = id;
                SelectedPhoto.EditParameters.CustomLutId = nextCustomId;
            }
            else if (SelectedPhoto == null)
            {
                _fallbackParams.FilmProfile = id;
                _fallbackParams.CustomLutId = nextCustomId;
            }

            ClearComparingOriginal();

            UpdateSelectedFilmOptionHighlight();
            OnPropertyChanged(nameof(FilmProfile));
            OnPropertyChanged(nameof(SelectedFilmOption));
            OnPropertyChanged(nameof(ActiveFilmName));
            OnPropertyChanged(nameof(IsAcrosSelected));
            OnPropertyChanged(nameof(MonoFilterAvailable));
            OnPropertyChanged(nameof(IsLutFilmSelected));
            ScheduleRender(immediate: false, skipDebounce: true);
        }

        private void UpdateSelectedFilmOptionHighlight()
        {
            var current = FilmProfile;
            var currentCustomId = CurrentEdit.CustomLutId;
            foreach (var opt in FilmOptions)
            {
                opt.IsSelected = opt.Id == current &&
                    (current != FilmProfileId.CustomLut || string.Equals(opt.CustomLutId, currentCustomId, StringComparison.OrdinalIgnoreCase));
            }
        }

        private void RaiseAllEditBindings()
        {
            OnPropertyChanged(nameof(FilmProfile));
            OnPropertyChanged(nameof(SelectedFilmOption));
            OnPropertyChanged(nameof(ActiveFilmName));
            OnPropertyChanged(nameof(IsAcrosSelected));
            OnPropertyChanged(nameof(IsLutFilmSelected));
            OnPropertyChanged(nameof(LutStrength));
            OnPropertyChanged(nameof(MonoFilter));
            OnPropertyChanged(nameof(IsMonoFilterNone));
            OnPropertyChanged(nameof(IsMonoFilterYellow));
            OnPropertyChanged(nameof(IsMonoFilterRed));
            OnPropertyChanged(nameof(IsMonoFilterGreen));
            OnPropertyChanged(nameof(WhiteBalance));
            OnPropertyChanged(nameof(TemperatureKelvin));
            OnPropertyChanged(nameof(Tint));
            OnPropertyChanged(nameof(WbShiftRed));
            OnPropertyChanged(nameof(WbShiftBlue));
            OnPropertyChanged(nameof(ExposureEv));
            OnPropertyChanged(nameof(Contrast));
            OnPropertyChanged(nameof(DynamicRange));
            OnPropertyChanged(nameof(GreyCardDynamicRange));
            OnPropertyChanged(nameof(IsDr100));
            OnPropertyChanged(nameof(IsDr200));
            OnPropertyChanged(nameof(IsDr400));
            OnPropertyChanged(nameof(Highlights));
            OnPropertyChanged(nameof(FujiHighlightTone));
            OnPropertyChanged(nameof(Shadows));
            OnPropertyChanged(nameof(FujiShadowTone));
            OnPropertyChanged(nameof(Whites));
            OnPropertyChanged(nameof(Blacks));
            OnPropertyChanged(nameof(Saturation));
            OnPropertyChanged(nameof(FujiColorStep));
            OnPropertyChanged(nameof(Vibrance));
            OnPropertyChanged(nameof(ColorChrome));
            OnPropertyChanged(nameof(IsColorChromeOff));
            OnPropertyChanged(nameof(IsColorChromeWeak));
            OnPropertyChanged(nameof(IsColorChromeStrong));
            OnPropertyChanged(nameof(ColorChromeBlue));
            OnPropertyChanged(nameof(IsFxBlueOff));
            OnPropertyChanged(nameof(IsFxBlueWeak));
            OnPropertyChanged(nameof(IsFxBlueStrong));
            OnPropertyChanged(nameof(Clarity));
            OnPropertyChanged(nameof(FujiClarityStep));
            OnPropertyChanged(nameof(Dehaze));
            OnPropertyChanged(nameof(Sharpness));
            OnPropertyChanged(nameof(FujiSharpnessStep));
            OnPropertyChanged(nameof(NoiseReduction));
            OnPropertyChanged(nameof(FujiNoiseReductionStep));
            OnPropertyChanged(nameof(Vignette));
            OnPropertyChanged(nameof(Grain));
            OnPropertyChanged(nameof(IsGrainOff));
            OnPropertyChanged(nameof(IsGrainWeak));
            OnPropertyChanged(nameof(IsGrainStrong));
            OnPropertyChanged(nameof(HasGrainEnabled));
            OnPropertyChanged(nameof(GrainSize));
            OnPropertyChanged(nameof(IsGrainSmall));
            OnPropertyChanged(nameof(IsGrainLarge));
            RaiseCurveBindings();
            RaiseLensBindings();
            RaiseCropBindings();
            RaiseColorAndDetailBindings();
            RaiseGeometryAndViewBindings();
            RaiseRetouchAndBlurBindings();
            RefreshMasksFromParameters();
            UpdateSelectedFilmOptionHighlight();
        }

        #endregion

        #region Loading, Decoding & Rendering

        public void OpenPaths(IEnumerable<string> paths, bool selectFirst = true)
        {
            if (IsDisposed)
            {
                return;
            }
            EditorPhotoItem? firstAdded = null;
            foreach (var p in paths)
            {
                if (string.IsNullOrWhiteSpace(p) || !File.Exists(p)) continue;
                string ext = Path.GetExtension(p);
                if (!SupportedRawExtensions.Contains(ext)) continue;

                var existing = Photos.FirstOrDefault(x => string.Equals(x.FilePath, p, StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                {
                    firstAdded ??= existing;
                    continue;
                }

                var item = new EditorPhotoItem(p);
                if (_catalogService.TryGetParameters(p, out var restoredParams) && restoredParams != null)
                {
                    item.EditParameters = restoredParams;
                    item.HasRestoredFromCatalog = true;
                    item.HasInitializedRecipe = true;
                }
                if (!AreLutsInstalled && FilmOptions.FirstOrDefault(o => o.Id == item.EditParameters.FilmProfile)?.RequiresOfficialLut == true)
                {
                    item.EditParameters.FilmProfile = FilmProfileId.Neutral;
                }
                Photos.Add(item);
                firstAdded ??= item;
                _ = LoadPhotoThumbnailAndMetaAsync(item);
            }

            OnPropertyChanged(nameof(HasPhotos));
            OnPropertyChanged(nameof(IsFilmstripContentVisible));
            OnPropertyChanged(nameof(IsFilmstripBarVisible));
            OnPropertyChanged(nameof(HasMultiplePhotos));
            NotifyCommandStates();

            if (selectFirst && firstAdded != null)
            {
                SelectedPhoto = firstAdded;
            }
        }

        private async Task LoadPhotoThumbnailAndMetaAsync(EditorPhotoItem item)
        {
            CancellationToken ct;
            try
            {
                ct = item.ThumbnailLoadCts.Token;
            }
            catch (ObjectDisposedException)
            {
                // The item was removed before its load started.
                return;
            }

            try
            {
                await _thumbnailLoadGate.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            try
            {
                if (ct.IsCancellationRequested) return;

                await Task.Run(() =>
                {
                    try
                    {
                        string cam = _metadataService.GetCameraMakeAndModel(item.FilePath);
                        if (ct.IsCancellationRequested) return;

                        var thumb = _thumbnailService.GenerateThumbnail(item.FilePath);
                        if (ct.IsCancellationRequested)
                        {
                            ThumbnailService.DisposeThumbnailIfOwned(thumb);
                            return;
                        }

                        UiDispatch.Post(() =>
                        {
                            if (ct.IsCancellationRequested)
                            {
                                ThumbnailService.DisposeThumbnailIfOwned(thumb);
                                return;
                            }
                            item.CameraInfo = cam;
                            item.Thumbnail = thumb;
                        });
                    }
                    catch { }
                }).ConfigureAwait(false);
            }
            finally
            {
                _thumbnailLoadGate.Release();
            }
        }

        private async Task LoadAndDecodePhotoAsync(EditorPhotoItem item)
        {
            var cts = new CancellationTokenSource();
            CancellationTokenSource? prevDecodeCts;
            lock (_ctsLock)
            {
                prevDecodeCts = _decodeCts;
                _decodeCts = cts;
            }
            try { prevDecodeCts?.Cancel(); } catch { }
            var ct = cts.Token;

            IsDecoding = true;
            StatusMessage = $"Decoding {item.FileName}...";
            RenderTimingText = string.Empty;

            // One owner from the open until ReplaceActiveImages takes it:
            // an exception or cancellation anywhere in between must release
            // the native image, which has no finalizer.
            IOpenImage? openImage = null;
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                int displayEdge = GetDisplayTargetLongEdge();
                try
                {
                    openImage = await _renderEngineSeam.OpenAsync(
                        item.FilePath, new RenderOpenOptions(MaxEdge: displayEdge), ct);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    StatusMessage = ex.Message;
                    _activeDecodedRaw = null;
                    _activePreviewRaw = null;
                    _activeDisplayRaw = null;
                    _activeFullRaw = null;
                    ReplaceActiveImages(null, null);
                    RebuildSeamImages();
                    PreviewBitmap = null;
                    return;
                }

                if (ct.IsCancellationRequested || !ReferenceEquals(SelectedPhoto, item))
                {
                    openImage.Dispose();
                    return;
                }

                if (!TryGetMemoryPixels(openImage, out _, out var decoded))
                {
                    // A preview-only engine (GreyCard) has no linear pixels
                    // of its own. The edit, geometry, lens and display-linear
                    // consumers still need linear data; decode it directly
                    // with DngLabNative, not through the Fujify adapter.
                    var proxy = await DecodeLinearProxyAsync(
                        item.FilePath, displayEdge, full: false, displayEdge, ct);
                    if (ct.IsCancellationRequested || !ReferenceEquals(SelectedPhoto, item))
                    {
                        openImage.Dispose();
                        return;
                    }
                    if (proxy == null)
                    {
                        openImage.Dispose();
                        StatusMessage = _lastLinearProxyError
                            ?? "The selected render engine cannot provide linear pixels yet.";
                        _activeDecodedRaw = null;
                        _activePreviewRaw = null;
                        _activeDisplayRaw = null;
                        _activeFullRaw = null;
                        ReplaceActiveImages(null, null);
                        RebuildSeamImages();
                        PreviewBitmap = null;
                        return;
                    }
                    decoded = proxy.Value.Display;
                }

                int fujiDr = await Task.Run(() => RawMetadataReader.TryGetFujiDevelopmentDynamicRange(item.FilePath), ct);
                var exifData = await Task.Run(() => _metadataService.GetExifData(item.FilePath), ct);
                string camModel = await Task.Run(() => _metadataService.GetCameraMakeAndModel(item.FilePath), ct);
                if (ct.IsCancellationRequested || !ReferenceEquals(SelectedPhoto, item)) { openImage.Dispose(); return; }

                float baseLift = await _renderEngineSeam.ComputeBaseLiftAsync(item.FilePath, openImage, fujiDr, ct);
                if (ct.IsCancellationRequested || !ReferenceEquals(SelectedPhoto, item)) { openImage.Dispose(); return; }
                var (asShotK, asShotTint) = WhiteBalanceMath.EstimateAsShotTemperatureAndTint(decoded.WbCoeffs, decoded.CamToSrgb);
                LensfunMatchResult lensMatch;
                GreyCardLensReport? greyLens = null;
                if (RenderEngineSeam.TryGetGreyCardLensSource(
                        _renderEngineSeam, openImage, out var greyEngine, out var greyImage))
                {
                    // S-L4: the GreyCard rail asks its own database; it
                    // never calls Fujify's lensfun code.
                    greyLens = await Task.Run(() => greyEngine.ResolveLens(greyImage), ct);
                    bool automatic = greyLens is { Quality: "exact" or "from_body" };
                    lensMatch = new LensfunMatchResult(
                        automatic,
                        automatic ? "Lensfun" : string.Empty,
                        greyLens?.Camera ?? camModel,
                        1.0f,
                        automatic ? "Lensfun" : string.Empty,
                        automatic ? greyLens?.Lens ?? string.Empty : string.Empty);
                }
                else
                {
                    lensMatch = await Task.Run(
                        () => DngLabNative.MatchLensfunProfile(null, camModel, exifData?.Lens), ct);
                }
                if (ct.IsCancellationRequested || !ReferenceEquals(SelectedPhoto, item))
                {
                    openImage.Dispose();
                    return;
                }

                float detectedFocal = TryParseFirstFloat(exifData?.FocalLength, 50f);
                float detectedAperture = TryParseFirstFloat(exifData?.Aperture, 2.8f);

                item.FujiDevelopmentDr = fujiDr;
                item.BaseLiftEv = baseLift;
                item.AsShotKelvin = asShotK;
                item.AsShotTint = asShotTint;
                item.DetectedCameraModel = lensMatch.CameraModel.Length > 0 ? lensMatch.CameraModel : camModel;
                item.DetectedCameraMake = lensMatch.CameraMaker;
                item.DetectedLensRawName = exifData?.Lens ?? string.Empty;
                item.MatchedLensMaker = lensMatch.Matched ? lensMatch.LensMaker : string.Empty;
                item.MatchedLensModel = lensMatch.Matched ? lensMatch.LensModel : string.Empty;
                item.MatchedCropFactor = lensMatch.CropFactor > 0.1f ? lensMatch.CropFactor : 1.0f;
                if (greyLens != null)
                {
                    // Show an approximate match in the picker and badge,
                    // but give it no automatic correction: accepting it
                    // is a manual choice.
                    item.LensMatchQuality = greyLens.Quality;
                    item.MatchedLensMaker = string.IsNullOrWhiteSpace(greyLens.Lens)
                        ? string.Empty : "Lensfun";
                    item.MatchedLensModel = greyLens.Lens ?? string.Empty;
                }
                item.DetectedFocalLengthMm = detectedFocal;
                item.DetectedAperture = detectedAperture;

                if (!item.HasInitializedRecipe)
                {
                    item.EditParameters.TemperatureKelvin = asShotK;
                    item.EditParameters.Tint = asShotTint;
                    item.EditParameters.LensCropFactor = item.MatchedCropFactor;
                    item.EditParameters.LensFocalLengthMm = detectedFocal;
                    item.EditParameters.LensAperture = detectedAperture;
                    if (lensMatch.Matched)
                    {
                        item.EditParameters.LensProfileMaker = lensMatch.LensMaker;
                        item.EditParameters.LensProfileModel = lensMatch.LensModel;
                    }
                    item.HasInitializedRecipe = true;
                }
                else if (item.HasRestoredFromCatalog)
                {
                    if (item.EditParameters.WhiteBalance == WhiteBalancePreset.AsShot)
                    {
                        item.EditParameters.TemperatureKelvin = asShotK;
                        item.EditParameters.Tint = asShotTint;
                    }
                    if (item.EditParameters.LensCropFactor <= 0.1f) item.EditParameters.LensCropFactor = item.MatchedCropFactor;
                    if (item.EditParameters.LensFocalLengthMm <= 0.1f) item.EditParameters.LensFocalLengthMm = detectedFocal;
                    if (item.EditParameters.LensAperture <= 0.1f) item.EditParameters.LensAperture = detectedAperture;
                    if (string.IsNullOrWhiteSpace(item.EditParameters.LensProfileModel) && lensMatch.Matched)
                    {
                        item.EditParameters.LensProfileMaker = lensMatch.LensMaker;
                        item.EditParameters.LensProfileModel = lensMatch.LensModel;
                    }
                }

                if (ct.IsCancellationRequested || !ReferenceEquals(SelectedPhoto, item)) { openImage.Dispose(); return; }
                ClearLensRawCaches();
                ClearFilmThumbnailPreviews();
                _activePreviewRaw = decoded;
                _activeDisplayRaw = decoded;
                _activeFullRaw = null;
                _activeDecodedRaw = decoded;
                ReplaceActiveImages(openImage, null);
                openImage = null;
                RebuildSeamImages();
                _activeDecodedPath = item.FilePath;
                RoiPreviewBitmap = null;
                SetCachedCompareBitmap(null);
                _cachedCompareKey = null;
                SetCachedGradedBitmap(null);
                RefreshFilteredLensProfiles();

                // Reset view zoom to Fit only when loading a photo (never on edit changes)
                _isFitZoom = true;
                _zoomLevel = 1.0;
                OnPropertyChanged(nameof(IsFitZoom));
                OnPropertyChanged(nameof(IsFitMode));
                OnPropertyChanged(nameof(ZoomLabel));
                ReferencePixelWidth = decoded.Width;
                ReferencePixelHeight = decoded.Height;

                ImageDimensionsText = $"{decoded.Width}×{decoded.Height} px";
                BaseNormalizationBadge = MathF.Abs(baseLift) > 0.05f
                    ? $"F-Log2 Base {baseLift:+0.00;-0.00} EV"
                    : "F-Log2 Base 0.00 EV";

                if (exifData != null)
                {
                    var parts = new List<string>();
                    if (!string.IsNullOrWhiteSpace(camModel)) parts.Add(camModel);
                    if (!string.IsNullOrWhiteSpace(exifData.FocalLength)) parts.Add(exifData.FocalLength);
                    if (!string.IsNullOrWhiteSpace(exifData.Aperture)) parts.Add($"f/{exifData.Aperture}");
                    if (!string.IsNullOrWhiteSpace(exifData.ShutterSpeed)) parts.Add($"{exifData.ShutterSpeed}s");
                    if (!string.IsNullOrWhiteSpace(exifData.Iso)) parts.Add($"ISO {exifData.Iso}");
                    ExifSummaryText = string.Join("  •  ", parts);
                }
                else
                {
                    ExifSummaryText = camModel;
                }

                using (SuppressRender())
                {
                    RaiseAllEditBindings();
                }

                sw.Stop();
                StatusMessage = IsFullResolutionPreview
                    ? $"Loaded preview {item.FileName} ({sw.ElapsedMilliseconds} ms) — decoding full resolution..."
                    : $"Loaded {item.FileName} ({sw.ElapsedMilliseconds} ms)";
                NotifyCommandStates();

                // Hide blocking decode overlay as soon as fast preview is ready
                lock (_ctsLock)
                {
                    if (ReferenceEquals(_decodeCts, cts))
                    {
                        IsDecoding = false;
                    }
                }

                ScheduleRender(immediate: true, saveToCatalog: false);
                if (IsBeforeAfterActive) _ = EnsureBeforeBitmapAsync();
                RefreshSecondaryViewportMode();
                if (IsFilmBrowserExpanded)
                {
                    ScheduleFilmThumbnailsRefresh(skipDebounce: true);
                }

                // Stage 2: Upgrade cleanly to full sensor resolution in the background
                if (IsFullResolutionPreview && !ct.IsCancellationRequested)
                {
                    await DecodeFullResolutionCoreAsync(item, ct);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[PhotoEditor] decode failed for {item.FilePath}: {ex}");
                StatusMessage = $"Decode error: {ex.Message}";
            }
            finally
            {
                openImage?.Dispose();
                lock (_ctsLock)
                {
                    if (ReferenceEquals(_decodeCts, cts))
                    {
                        _decodeCts = null;
                        IsDecoding = false;
                    }
                }
                cts.Dispose();
            }
        }

        private async Task LoadFullResolutionUpgradeAsync(EditorPhotoItem item)
        {
            var cts = new CancellationTokenSource();
            CancellationTokenSource? prevDecodeCts;
            lock (_ctsLock)
            {
                prevDecodeCts = _decodeCts;
                _decodeCts = cts;
            }
            try { prevDecodeCts?.Cancel(); } catch { }

            try
            {
                await DecodeFullResolutionCoreAsync(item, cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            finally
            {
                lock (_ctsLock)
                {
                    if (ReferenceEquals(_decodeCts, cts))
                    {
                        _decodeCts = null;
                    }
                }
                cts.Dispose();
            }
        }

        private async Task DecodeFullResolutionCoreAsync(EditorPhotoItem item, CancellationToken ct)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            int displayEdge = GetDisplayTargetLongEdge();
            // One owner from the open until ReplaceActiveImages takes it:
            // a cancellation or exception anywhere in between must release
            // the native image, which has no finalizer.
            IOpenImage? openImage = null;
            try
            {
                try
                {
                    openImage = await _renderEngineSeam.OpenAsync(
                        item.FilePath,
                        new RenderOpenOptions(DecodeFullResolution: true, DisplayEdge: displayEdge),
                        ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    UiDispatch.Post(() =>
                    {
                        if (!ct.IsCancellationRequested && SelectedPhoto == item)
                        {
                            StatusMessage = $"Using 1600px preview ({ex.Message})";
                        }
                    });
                    return;
                }

                if (ct.IsCancellationRequested)
                {
                    return;
                }

                if (!TryGetMemoryPixels(openImage, out var fullRaw, out var displayRaw))
                {
                    // Same split as the preview open: GreyCard keeps the
                    // full-resolution develop; decode the linear pixels the
                    // edit, geometry and display-linear consumers read directly
                    // with DngLabNative, not through the Fujify adapter.
                    var proxy = await DecodeLinearProxyAsync(
                        item.FilePath, 0, full: true, displayEdge, ct).ConfigureAwait(false);
                    if (proxy == null)
                    {
                        UiDispatch.Post(() =>
                        {
                            if (!ct.IsCancellationRequested && SelectedPhoto == item)
                            {
                                StatusMessage = _lastLinearProxyError
                                    ?? "The selected render engine cannot provide full-resolution linear pixels yet.";
                            }
                        });
                        return;
                    }
                    fullRaw = proxy.Value.Full;
                    displayRaw = proxy.Value.Display;
                }

                sw.Stop();

                if (ct.IsCancellationRequested)
                {
                    return;
                }

                await UiDispatch.InvokeAsync(() =>
                {
                    if (ct.IsCancellationRequested || SelectedPhoto != item || !string.Equals(_activeDecodedPath, item.FilePath, StringComparison.OrdinalIgnoreCase))
                    {
                        return;
                    }

                    _activeFullRaw = fullRaw;
                    _activeDisplayRaw = displayRaw;
                    // GreyCard has no separate display picture: a fit preview
                    // drawn from the full open resizes the whole develop on
                    // every slider tick. Keep the reduced preview open for the
                    // display seam; zoom, retouch and export use the full one.
                    IOpenImage previewImage =
                        IsGreyCardPreviewActive &&
                        _activePreviewOpenImage is GreyCardOpenImage reduced &&
                        !ReferenceEquals(reduced, openImage)
                            ? reduced
                            : openImage!;
                    ReplaceActiveImages(previewImage, openImage);
                    openImage = null;
                    RebuildSeamImages();
                    bool keepLowResCropProxy = IsCropMode && _activePreviewRaw != null;
                    bool deferMobileHeavyWork = (OperatingSystem.IsAndroid() || OperatingSystem.IsIOS()) && IsFitZoom && !IsBeforeAfterActive && !IsComparingOriginal;
                    if (IsFullResolutionPreview && !keepLowResCropProxy)
                    {
                        _activeDecodedRaw = fullRaw;
                        // With a retouch the reference frame is the full display
                        // canvas (crop and turn applied), not the sensor frame:
                        // the ROI, the pointer and the overlay all measure it.
                        bool retouchCanvas = IsGreyCardPreviewActive && item.EditParameters.Spots.Count > 0;
                        if (!retouchCanvas && !IsFitZoom && ReferencePixelWidth > 0 && ReferencePixelWidth != fullRaw.Width)
                        {
                            double ratio = (double)ReferencePixelWidth / fullRaw.Width;
                            _zoomLevel = Math.Clamp(_zoomLevel * ratio, 0.05, 6.0);
                            OnPropertyChanged(nameof(ZoomLabel));
                            OnPropertyChanged(nameof(EffectiveZoomScale));
                        }
                        if (!deferMobileHeavyWork)
                        {
                            if (retouchCanvas)
                            {
                                (ReferencePixelWidth, ReferencePixelHeight) = SpotCoordinateMapper.CanvasSize(
                                    item.EditParameters, fullRaw.Width, fullRaw.Height);
                            }
                            else
                            {
                                ReferencePixelWidth = fullRaw.Width;
                                ReferencePixelHeight = fullRaw.Height;
                            }
                            ImageDimensionsText = $"{fullRaw.Width}×{fullRaw.Height} px";
                            StatusMessage = $"Full resolution {item.FileName} ({fullRaw.Width}×{fullRaw.Height} px, {sw.ElapsedMilliseconds} ms)";
                            ScheduleRender(immediate: true, saveToCatalog: false);
                            _ = PrewarmCompareJpegAsync(item, fullRaw, ct);
                        }
                        else
                        {
                            ImageDimensionsText = $"{fullRaw.Width}×{fullRaw.Height} px";
                            StatusMessage = $"Loaded {item.FileName} ({fullRaw.Width}×{fullRaw.Height} px, {sw.ElapsedMilliseconds} ms)";
                        }
                    }
                    else
                    {
                        if (keepLowResCropProxy && !deferMobileHeavyWork)
                        {
                            _ = PrewarmCompareJpegAsync(item, fullRaw, ct);
                        }
                        StatusMessage = $"Loaded {item.FileName} ({sw.ElapsedMilliseconds} ms)";
                    }
                });
            }
            finally
            {
                openImage?.Dispose();
            }
        }

        private static string BuildCompareKey(EditorPhotoItem item) =>
            $"{item.FilePath}|{item.EditParameters.WhiteBalance}|{item.EditParameters.TemperatureKelvin:F0}|{item.EditParameters.Tint:F1}|{item.EditParameters.ExposureEv:F2}|{(item.BaseLiftEv):F3}";

        private async Task PrewarmCompareJpegAsync(EditorPhotoItem item, DecodedLinearRaw fullRaw, CancellationToken ct)
        {
            try
            {
                string key = BuildCompareKey(item);
                if (item.CachedCompareJpeg != null && string.Equals(item.CachedCompareKey, key, StringComparison.Ordinal))
                {
                    return;
                }

                await Task.Delay(250, ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested || SelectedPhoto != item) return;

                var editSnapshot = item.EditParameters.Clone();
                float baseLift = item.BaseLiftEv;
                float asShotK = item.AsShotKelvin;
                float asShotTint = item.AsShotTint;

                IOpenImage? compareImage = IsGreyCardPreviewActive
                    ? _activeSeamDisplayImage ?? _activeSeamFullImage
                    : MemoryOpenImage.Wrap(fullRaw, fullRaw, hasFullResolution: false, sourcePath: null);
                if (compareImage == null) return;

                var frame = await _renderEngineSeam.RenderPreviewAsync(
                    compareImage,
                    editSnapshot, baseLift, asShotK, asShotTint,
                    ApplyPreviewCapabilities(new RenderPreviewRequest(
                        ForceNeutralCompare: true)),
                    ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested) return;
                var rendered = frame.ToRenderedPhotoResult();
                var (jpegBytes, histL, histR, histG, histB) = await Task.Run(() =>
                {
                    if (ct.IsCancellationRequested) return (Array.Empty<byte>(), new Points(), new Points(), new Points(), new Points());
                    byte[] encoded = EncodeBgraToJpeg(rendered.BgraBytes, rendered.Width, rendered.Height, 92);
                    return (
                        encoded,
                        BuildHistogramPolygon(rendered.HistLuma),
                        BuildHistogramPolygon(rendered.HistR),
                        BuildHistogramPolygon(rendered.HistG),
                        BuildHistogramPolygon(rendered.HistB));
                }, ct).ConfigureAwait(false);

                if (ct.IsCancellationRequested || jpegBytes.Length == 0) return;

                item.CachedCompareJpeg = jpegBytes;
                item.CachedCompareKey = key;
                item.CachedCompareHistL = histL;
                item.CachedCompareHistR = histR;
                item.CachedCompareHistG = histG;
                item.CachedCompareHistB = histB;
            }
            catch (OperationCanceledException) { }
            catch { }
        }

        private void StartCompareToggle(bool comparing)
        {
            _ = ObserveCompareToggleAsync(comparing);
        }

        /// <summary>Records a bitmap that a compare cache path put on screen
        /// without going through the render scheduler, so a frame already in
        /// flight cannot replace it afterwards.</summary>
        private void MarkCurrentViewportPresentation()
        {
            _viewportPresentationGate.MarkPresented(
                Volatile.Read(ref _viewportEpoch),
                Interlocked.Read(ref _renderGeneration));
        }

        /// <summary>Turns compare off on paths that changed the field directly
        /// instead of through <see cref="IsComparingOriginal"/>; closes the
        /// presentation epoch so in-flight frames cannot land in the restored
        /// graded view.</summary>
        private void ClearComparingOriginal()
        {
            if (!_isComparingOriginal) return;
            _isComparingOriginal = false;
            OnPropertyChanged(nameof(IsComparingOriginal));
            ResetViewportPresentationEpoch();
        }

        private async Task ObserveCompareToggleAsync(bool comparing)
        {
            try
            {
                await HandleCompareToggleAsync(comparing);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[PhotoEditor] compare toggle failed: {ex}");
                UiDispatch.Post(() => StatusMessage = $"Compare failed: {ex.Message}");
            }
        }

        private async Task HandleCompareToggleAsync(bool comparing)
        {
            int generation = Interlocked.Increment(ref _compareGeneration);
            var photo = SelectedPhoto;
            var activeRaw = _activeFullRaw ?? _activeDecodedRaw;
            if (photo == null || activeRaw == null)
            {
                return;
            }

            if (comparing && !_renderEngineSeam.Capabilities.SupportsCompare)
            {
                ClearComparingOriginal();
                StatusMessage = $"{_renderEngineSeam.Kind} does not support Compare; showing the current preview.";
                return;
            }

            if (!comparing)
            {
                if (_cachedGradedBitmap != null && !HasRoiPreview)
                {
                    PreviewBitmap = _cachedGradedBitmap;
                    RoiPreviewBitmap = null;
                    if (_cachedGradedHistL != null) HistLumaPoints = _cachedGradedHistL;
                    if (_cachedGradedHistR != null) HistRedPoints = _cachedGradedHistR;
                    if (_cachedGradedHistG != null) HistGreenPoints = _cachedGradedHistG;
                    if (_cachedGradedHistB != null) HistBluePoints = _cachedGradedHistB;
                    if (!string.IsNullOrEmpty(_cachedGradedTimingText)) RenderTimingText = _cachedGradedTimingText;
                    MarkCurrentViewportPresentation();
                    return;
                }
                ScheduleRender(immediate: false, skipDebounce: true, saveToCatalog: false);
                return;
            }

            // Snapshot current graded preview so toggling Compare OFF is instantaneous
            if (!HasRoiPreview && PreviewBitmap != null)
            {
                SetCachedGradedBitmap(PreviewBitmap);
                _cachedGradedHistL = HistLumaPoints;
                _cachedGradedHistR = HistRedPoints;
                _cachedGradedHistG = HistGreenPoints;
                _cachedGradedHistB = HistBluePoints;
                _cachedGradedTimingText = RenderTimingText;
            }

            string key = BuildCompareKey(photo);

            // 1. Instant 0ms WriteableBitmap cache hit
            if (_cachedCompareBitmap != null && string.Equals(_cachedCompareKey, key, StringComparison.Ordinal))
            {
                PreviewBitmap = _cachedCompareBitmap;
                RoiPreviewBitmap = null;
                if (photo.CachedCompareHistL != null) HistLumaPoints = photo.CachedCompareHistL;
                if (photo.CachedCompareHistR != null) HistRedPoints = photo.CachedCompareHistR;
                if (photo.CachedCompareHistG != null) HistGreenPoints = photo.CachedCompareHistG;
                if (photo.CachedCompareHistB != null) HistBluePoints = photo.CachedCompareHistB;
                RenderTimingText = "Original Reference • cached";
                MarkCurrentViewportPresentation();
                return;
            }

            // 2. Fast Skia full-size JPEG cache decode (<25ms)
            if (photo.CachedCompareJpeg != null && string.Equals(photo.CachedCompareKey, key, StringComparison.Ordinal))
            {
                byte[] cachedJpeg = photo.CachedCompareJpeg;
                var cachedBitmap = await Task.Run(() => DecodeJpegToWriteableBitmap(cachedJpeg));
                if (generation != Volatile.Read(ref _compareGeneration) ||
                    !IsComparingOriginal || !ReferenceEquals(SelectedPhoto, photo)) return;
                if (cachedBitmap != null)
                {
                    SetCachedCompareBitmap(cachedBitmap);
                    _cachedCompareKey = key;
                    PreviewBitmap = cachedBitmap;
                    RoiPreviewBitmap = null;
                    if (photo.CachedCompareHistL != null) HistLumaPoints = photo.CachedCompareHistL;
                    if (photo.CachedCompareHistR != null) HistRedPoints = photo.CachedCompareHistR;
                    if (photo.CachedCompareHistG != null) HistGreenPoints = photo.CachedCompareHistG;
                    if (photo.CachedCompareHistB != null) HistBluePoints = photo.CachedCompareHistB;
                    RenderTimingText = "Original Reference • cached JPG";
                    MarkCurrentViewportPresentation();
                    return;
                }
            }

            if (IsGreyCardPreviewActive)
            {
                // The GreyCard seam owns the open image: let the normal
                // preview or region path render the neutral frame with the
                // same generation and cancellation as a graded render.
                ScheduleRender(immediate: true, skipDebounce: true, saveToCatalog: false);
                return;
            }

            // 3. First-time generation: render full-res neutral compare once, cache as full-size JPEG + WriteableBitmap
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var editSnapshot = photo.EditParameters.Clone();
            float baseLift = photo.BaseLiftEv;
            float asShotK = photo.AsShotKelvin;
            float asShotTint = photo.AsShotTint;

            var frame = await _renderEngineSeam.RenderPreviewAsync(
                MemoryOpenImage.Wrap(activeRaw, activeRaw, hasFullResolution: false, sourcePath: null),
                editSnapshot, baseLift, asShotK, asShotTint,
                ApplyPreviewCapabilities(new RenderPreviewRequest(
                    ForceNeutralCompare: true)));
            if (generation != Volatile.Read(ref _compareGeneration) ||
                !IsComparingOriginal || !ReferenceEquals(SelectedPhoto, photo)) return;

            var rendered = frame.ToRenderedPhotoResult();
            var (wb, jpeg, histL, histR, histG, histB) = await Task.Run(() =>
            {
                byte[] encoded = EncodeBgraToJpeg(rendered.BgraBytes, rendered.Width, rendered.Height, 92);
                var bmp = CreateWriteableBitmap(rendered);
                return (
                    bmp,
                    encoded,
                    BuildHistogramPolygon(rendered.HistLuma),
                    BuildHistogramPolygon(rendered.HistR),
                    BuildHistogramPolygon(rendered.HistG),
                    BuildHistogramPolygon(rendered.HistB));
            });
            sw.Stop();

            if (generation != Volatile.Read(ref _compareGeneration) ||
                !IsComparingOriginal || !ReferenceEquals(SelectedPhoto, photo)) return;

            photo.CachedCompareJpeg = jpeg;
            photo.CachedCompareKey = key;
            photo.CachedCompareHistL = histL;
            photo.CachedCompareHistR = histR;
            photo.CachedCompareHistG = histG;
            photo.CachedCompareHistB = histB;

            SetCachedCompareBitmap(wb);
            _cachedCompareKey = key;

            if (IsComparingOriginal && ReferenceEquals(SelectedPhoto, photo))
            {
                PreviewBitmap = wb;
                RoiPreviewBitmap = null;
                HistLumaPoints = histL;
                HistRedPoints = histR;
                HistGreenPoints = histG;
                HistBluePoints = histB;
                RenderTimingText = $"Original Reference • {sw.ElapsedMilliseconds} ms (cached)";
                MarkCurrentViewportPresentation();
            }
        }

        private static byte[] EncodeBgraToJpeg(byte[] bgra, int width, int height, int quality)
        {
            var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque, SKColorSpace.CreateSrgb());
            using var data = SKData.CreateCopy(bgra);
            using var img = SKImage.FromPixels(info, data, width * 4);
            using var encoded = img.Encode(SKEncodedImageFormat.Jpeg, quality);
            return encoded.ToArray();
        }

        private static WriteableBitmap? DecodeJpegToWriteableBitmap(byte[] jpegBytes)
        {
            using var skBmp = SKBitmap.Decode(jpegBytes);
            if (skBmp == null) return null;

            SKBitmap converted = skBmp;
            bool disposeConverted = false;
            if (skBmp.ColorType != SKColorType.Bgra8888)
            {
                converted = skBmp.Copy(SKColorType.Bgra8888);
                disposeConverted = true;
            }

            try
            {
                int w = converted.Width;
                int h = converted.Height;
                var wb = new WriteableBitmap(
                    new PixelSize(w, h),
                    new Vector(96, 96),
                    PixelFormat.Bgra8888,
                    AlphaFormat.Opaque);

                using var fb = wb.Lock();
                int srcStride = converted.RowBytes;
                int dstStride = fb.RowBytes;
                byte[] pixels = converted.Bytes;
                if (srcStride == dstStride && pixels.Length <= dstStride * h)
                {
                    Marshal.Copy(pixels, 0, fb.Address, pixels.Length);
                }
                else
                {
                    int copyBytes = Math.Min(srcStride, dstStride);
                    for (int y = 0; y < h; y++)
                    {
                        Marshal.Copy(pixels, y * srcStride, fb.Address + y * dstStride, copyBytes);
                    }
                }
                return wb;
            }
            finally
            {
                if (disposeConverted) converted.Dispose();
            }
        }

        private volatile bool _isExplicitSliderDrag;
        private long _lastSliderChangeTicksMs;
        private volatile bool _interactiveDraftRunning;
        private volatile bool _interactiveDraftDirty;
        private CancellationTokenSource? _interactiveDraftCts;
        private Task? _interactiveDraftTask;
        private CancellationTokenSource? _settleRefineCts;
        private CancellationTokenSource? _zoomRoiRefreshCts;
        private readonly ViewportInFlightClaim _roiRefreshClaim = new();
        private readonly object _roiRefreshLaneLock = new();
        private bool _roiRefreshPending;
        private long _lastPanChromeTicks;
        private (int X, int Y, int Width, int Height)? _lastRoiFrameRect;
        internal (int X, int Y, int Width, int Height)? LastRoiFrameRectForTests =>
            _lastRoiFrameRect;
        private float _interactiveDraftScale = 1.0f;
        private int _interactiveSlowStreak;
        private volatile bool _interactiveNeedsFullSettle;
        // Area 2: the film section when the drag began, so the draft can tell
        // a drag that moves the spatial glow from one that does not.
        private volatile FilmEffectsSettings? _dragStartFilm;
        private readonly WriteableBitmap?[] _dragWbPool = new WriteableBitmap?[2];
        private int _dragWbIdx;
        private readonly WriteableBitmap?[] _settleWbPool = new WriteableBitmap?[2];
        private int _settleWbIdx;

        public void BeginInteractiveEdit()
        {
            _isExplicitSliderDrag = true;
            _interactiveDraftScale = 1.0f;
            _interactiveSlowStreak = 0;
            _dragStartFilm = SelectedPhoto?.EditParameters.Film.Clone();
            BeginHostDragTracking();
            // The user took over: no speculative warm may start or keep
            // holding the engine while the drag frames are drawn.
            MarkInteraction();
            CancelIdleWarm(abortHostWarm: true);
            var prevSettle = Interlocked.Exchange(ref _settleRefineCts, null);
            try { prevSettle?.Cancel(); } catch { }
            if (ViewportDiagnostics.Enabled)
            {
                ViewportDiagnostics.InteractiveEdit(
                    true, _zoomLevel, _isFitZoom, Interlocked.Read(ref _renderGeneration),
                    SelectedPhoto?.FilePath);
            }
        }

        public void EndInteractiveEdit()
        {
            if (!_isExplicitSliderDrag) return;
            _isExplicitSliderDrag = false;
            bool hostDragUsed = _hostDragUsed;
            EndHostDragTracking();
            if (SelectedPhoto != null)
            {
                _catalogService.UpsertEntry(SelectedPhoto.FilePath, SelectedPhoto.EditParameters, persistImmediately: false);
                // A host drag left the last frame's histogram capped and the
                // last edit possibly unrendered: always settle it once. The
                // CPU draft path already asks for its own settle.
                ScheduleDebouncedFullSettle(delayMs: 45, force: hostDragUsed);
                if (IsFilmBrowserExpanded)
                {
                    ScheduleFilmThumbnailsRefresh(skipDebounce: false);
                }
                NoteIdleWarmActivity(abortHostWarm: false);
            }
            _dragStartFilm = null;
            if (ViewportDiagnostics.Enabled)
            {
                ViewportDiagnostics.InteractiveEdit(
                    false, _zoomLevel, _isFitZoom, Interlocked.Read(ref _renderGeneration),
                    SelectedPhoto?.FilePath);
            }
        }

        /// <summary>
        /// Part 4b: one coalesced region refresh for a pan/zoom view change.
        ///
        /// With a warm host the frame is exact for the new view, so a refresh
        /// runs as soon as one is not already in flight: a continuous pan then
        /// draws a frame every render time instead of cancelling each one. If
        /// the host is gated or warming, the last frame stays on screen
        /// (transformed by the view matrix) and is refined when the warm
        /// completes.
        ///
        /// On the CPU path a frame is rendered with overscan. While the view
        /// stays inside that rendered rectangle the bitmap is simply
        /// translated, so a refresh is deferred to a trailing settle instead
        /// of re-rendering on every pointer move.
        /// </summary>
        private void ScheduleZoomedRegionRefreshIfNeeded()
        {
            if (_suppressRender || IsFitZoom || IsCropMode || _activeFullRaw == null || !IsFullResolutionPreview || SelectedPhoto == null || _isExplicitSliderDrag)
            {
                return;
            }
            EditorPhotoItem photo = SelectedPhoto;
            bool hostCanDraw = CanDrawCurrentViewThroughHost(photo);
            bool covered = !hostCanDraw && IsCurrentRoiCoveredByLastFrame();
            if (hostCanDraw)
            {
                bool start;
                lock (_roiRefreshLaneLock)
                {
                    // One host request in flight; a request arriving meanwhile
                    // only flags the pending latest-wins refresh.
                    if (!_roiRefreshClaim.TryAcquire())
                    {
                        _roiRefreshPending = true;
                        start = false;
                    }
                    else
                    {
                        _roiRefreshPending = false;
                        start = true;
                    }
                }
                if (!start)
                {
                    if (ViewportDiagnostics.Enabled)
                    {
                        var pendingRoi = ViewportRoiForDiag;
                        ViewportDiagnostics.RoiRefreshSchedule(
                            Interlocked.Read(ref _renderGeneration), true, covered, 0, true, true,
                            pendingRoi.X, pendingRoi.Y, pendingRoi.Width, pendingRoi.Height, true, !covered);
                    }
                    return;
                }
                bool handedToStart = false;
                try
                {
                    if (ViewportDiagnostics.Enabled)
                    {
                        var scheduleRoi = ViewportRoiForDiag;
                        ViewportDiagnostics.RoiRefreshSchedule(
                            Interlocked.Read(ref _renderGeneration), hostCanDraw, covered, 0, false, false,
                            scheduleRoi.X, scheduleRoi.Y, scheduleRoi.Width, scheduleRoi.Height, true, !covered);
                    }
                    handedToStart = true;
                    StartZoomedRegionRefreshTask(hostCanDraw: true, covered: false, delayMs: 0);
                    return;
                }
                catch
                {
                    // StartZoomedRegionRefreshTask releases the claim itself if
                    // its setup throws; only failures before that handoff do it here.
                    if (!handedToStart)
                    {
                        _roiRefreshClaim.Release();
                    }
                    throw;
                }
            }

            // CPU path: a new request cancels the previous delayed refresh.
            int delayMs = covered ? 300 : 75;
            if (ViewportDiagnostics.Enabled)
            {
                var scheduleRoi = ViewportRoiForDiag;
                ViewportDiagnostics.RoiRefreshSchedule(
                    Interlocked.Read(ref _renderGeneration), hostCanDraw, covered, delayMs, false, false,
                    scheduleRoi.X, scheduleRoi.Y, scheduleRoi.Width, scheduleRoi.Height, true, !covered);
            }
            StartZoomedRegionRefreshTask(hostCanDraw: false, covered: covered, delayMs: delayMs);
        }

        /// <summary>
        /// Starts one coalesced pan/zoom ROI refresh task. With
        /// <paramref name="hostCanDraw"/> the caller owns the host lane claim;
        /// the task's finally block releases it exactly once. The CPU path
        /// keeps its own cancellation-based coalescing.
        /// </summary>
        private void StartZoomedRegionRefreshTask(bool hostCanDraw, bool covered, int delayMs)
        {
            CancellationTokenSource? nextCts = null;
            CancellationTokenSource? prev = null;
            try
            {
                nextCts = new CancellationTokenSource();
                prev = Interlocked.Exchange(ref _zoomRoiRefreshCts, nextCts);
                try { prev?.Cancel(); } catch { }
                var ct = nextCts.Token;
                // Deliberately not passing ct to Task.Run: a host refresh that
                // is cancelled before the pooled task starts must still run its
                // body and finally block, otherwise the host lane claim would
                // never be released. Cancellation is observed inside the body.
                _ = Task.Run(async () =>
                {
                    try
                    {
                        if (delayMs > 0)
                        {
                            await Task.Delay(delayMs, ct).ConfigureAwait(false);
                        }
                        else
                        {
                            await Task.Yield();
                        }
                        if (ct.IsCancellationRequested || IsFitZoom || IsCropMode || _isExplicitSliderDrag ||
                            !IsFullResolutionPreview || _activeFullRaw == null)
                        {
                            return;
                        }
                        int rx, ry, rw, rh;
                        lock (_ctsLock)
                        {
                            rx = _roiPxX; ry = _roiPxY; rw = _roiPxW; rh = _roiPxH;
                        }
                        if (rw <= 8 || rh <= 8) return;
                        CancelInteractiveDraftRender();
                        long gen = Interlocked.Increment(ref _renderGeneration);
                        // Inside the overscan the bitmap already covers the view;
                        // the trailing render is the crisp exact one.
                        await RenderRegionPreviewAsync(
                            gen, rx, ry, rw, rh, viewOnly: true,
                            allowOverscan: !covered).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) { }
                    finally
                    {
                        if (hostCanDraw)
                        {
                            FinishZoomedRegionHostRefresh(ct);
                        }
                    }
                });
            }
            catch
            {
                if (nextCts != null)
                {
                    Interlocked.CompareExchange(ref _zoomRoiRefreshCts, prev, nextCts);
                    nextCts.Dispose();
                }
                if (hostCanDraw)
                {
                    bool pending;
                    lock (_roiRefreshLaneLock)
                    {
                        pending = _roiRefreshPending;
                        _roiRefreshPending = false;
                        _roiRefreshClaim.Release();
                    }
                    if (pending)
                    {
                        ScheduleZoomedRegionRefreshIfNeeded();
                    }
                }
                throw;
            }
        }

        /// <summary>
        /// Releases the host pan/zoom claim, or keeps it for the pending
        /// latest-wins refresh. Pending is consumed under the lane lock, so a
        /// request arriving from the UI can never be cleared unserved and is
        /// never scheduled twice.
        /// </summary>
        private void FinishZoomedRegionHostRefresh(CancellationToken ct)
        {
            // The lane lock covers the pending decision and every claim
            // release: a UI request either runs before this lock (and its
            // pending flag is consumed here) or after it (and sees the claim
            // held for the next task, or free and starts one itself). No
            // release can therefore orphan a pending request.
            lock (_roiRefreshLaneLock)
            {
                bool pending = _roiRefreshPending;
                _roiRefreshPending = false;
                if (ct.IsCancellationRequested || !pending)
                {
                    // A cancelled request must release the claim and drop its
                    // pending flag: the canceller (a CPU-path schedule, mode
                    // change, photo switch or teardown) already scheduled its
                    // own replacement or deliberately dropped the work.
                    _roiRefreshClaim.Release();
                    return;
                }

                if (_suppressRender || IsFitZoom || IsCropMode || _activeFullRaw == null ||
                    !IsFullResolutionPreview || SelectedPhoto == null || _isExplicitSliderDrag)
                {
                    _roiRefreshClaim.Release();
                    return;
                }
                if (!CanDrawCurrentViewThroughHost(SelectedPhoto))
                {
                    // The view no longer wants a host frame: release and let
                    // the regular scheduler pick the CPU path while the lane
                    // lock still excludes a new UI request.
                    _roiRefreshClaim.Release();
                    ScheduleZoomedRegionRefreshIfNeeded();
                    return;
                }

                bool handedToStart = false;
                try
                {
                    if (ViewportDiagnostics.Enabled)
                    {
                        var scheduleRoi = ViewportRoiForDiag;
                        ViewportDiagnostics.RoiRefreshSchedule(
                            Interlocked.Read(ref _renderGeneration), true, false, 0, false, false,
                            scheduleRoi.X, scheduleRoi.Y, scheduleRoi.Width, scheduleRoi.Height, true, true);
                    }
                    handedToStart = true;
                    StartZoomedRegionRefreshTask(hostCanDraw: true, covered: false, delayMs: 0);
                }
                catch
                {
                    // StartZoomedRegionRefreshTask releases the claim itself
                    // when its setup throws; only failures before that handoff
                    // release it here while the lock is still held.
                    if (!handedToStart)
                    {
                        _roiRefreshClaim.Release();
                    }
                    throw;
                }
            }
        }

        /// <summary>Drops the pending pan/zoom refresh and cancels the running
        /// one; its finally releases the host claim exactly once.</summary>
        private void CancelZoomedRegionRefresh()
        {
            lock (_roiRefreshLaneLock)
            {
                _roiRefreshPending = false;
            }
            CancellationTokenSource? roiRefresh = Interlocked.Exchange(ref _zoomRoiRefreshCts, null);
            try { roiRefresh?.Cancel(); } catch { }
        }

        /// <summary>True while the visible ROI lies inside the rectangle the
        /// last CPU-rendered zoom frame covers. The overlay is placed at that
        /// rectangle, so the frame is still correct for the new view (it is
        /// translated by the view matrix, not re-rendered).</summary>
        private bool IsCurrentRoiCoveredByLastFrame()
        {
            if (_lastRoiFrameRect is not { } rect)
            {
                return false;
            }
            int rx, ry, rw, rh;
            lock (_ctsLock)
            {
                rx = _roiPxX; ry = _roiPxY; rw = _roiPxW; rh = _roiPxH;
            }
            return ViewportOverscan.Contains(
                rect.X, rect.Y, rect.Width, rect.Height, rx, ry, rw, rh);
        }

        private WriteableBitmap GetOrCreateDragWriteableBitmap(RenderedPhotoResult rendered)
        {
            int idx = _dragWbIdx;
            _dragWbIdx ^= 1;
            var existing = _dragWbPool[idx];
            if (existing == null || existing.PixelSize.Width != rendered.Width || existing.PixelSize.Height != rendered.Height)
            {
                WriteableBitmap? old = existing;
                existing = new WriteableBitmap(
                    new PixelSize(rendered.Width, rendered.Height),
                    new Vector(96, 96),
                    PixelFormat.Bgra8888,
                    AlphaFormat.Opaque);
                _dragWbPool[idx] = existing;
                _bitmapRetiree.RetireIfUnreferenced(old);
            }

            using var fb = existing.Lock();
            int stride = fb.RowBytes;
            int rowBytes = rendered.Width * 4;
            if (stride == rowBytes)
            {
                Marshal.Copy(rendered.BgraBytes, 0, fb.Address, rendered.BgraBytes.Length);
            }
            else
            {
                for (int y = 0; y < rendered.Height; y++)
                {
                    Marshal.Copy(rendered.BgraBytes, y * rowBytes, fb.Address + y * stride, rowBytes);
                }
            }
            return existing;
        }

        private void ScheduleInteractiveDraftRender()
        {
            _interactiveDraftDirty = true;
            if (_interactiveDraftRunning) return;
            _interactiveDraftRunning = true;
            var cts = new CancellationTokenSource();
            lock (_ctsLock)
            {
                _interactiveDraftCts = cts;
            }
            _interactiveDraftTask = Task.Run(() => RunInteractiveDraftLoop(cts));
        }

        private void CancelInteractiveDraftRender()
        {
            CancellationTokenSource? cts;
            lock (_ctsLock)
            {
                cts = _interactiveDraftCts;
                _interactiveDraftCts = null;
            }
            _interactiveDraftDirty = false;
            try { cts?.Cancel(); } catch { }
        }

        /// <summary>
        /// Area 2: whether the interactive draft must skip the film glow.
        /// While an explicit drag moves the film's spatial block (the
        /// halation or diffusion amounts, or their shaping fields), the
        /// half-resolution glow pass costs more than the rest of the draft,
        /// so the draft keeps only the pointwise white-balance crossover and
        /// the debounced full settle paints the glow. A drag that leaves the
        /// spatial block alone (for example exposure under an existing halo)
        /// keeps the glow, as before.
        /// </summary>
        private bool ShouldDropFilmGlowFromDraft(FilmEffectsSettings film)
        {
            FilmEffectsSettings? start = _dragStartFilm;
            if (!_isExplicitSliderDrag || start == null) return false;
            if (film.HalationAmount <= 0f && film.DiffusionAmount <= 0f) return false;
            return !SameFilmSpatial(start, film);
        }

        private static bool SameFilmSpatial(FilmEffectsSettings a, FilmEffectsSettings b) =>
            Near(a.HalationAmount, b.HalationAmount) &&
            Near(a.HalationThreshold, b.HalationThreshold) &&
            Near(a.HalationRadius, b.HalationRadius) &&
            Near(a.HalationTint, b.HalationTint) &&
            Near(a.HalationCore, b.HalationCore) &&
            Near(a.DiffusionAmount, b.DiffusionAmount) &&
            Near(a.DiffusionThreshold, b.DiffusionThreshold) &&
            Near(a.DiffusionRadius, b.DiffusionRadius) &&
            Near(a.DiffusionRolloff, b.DiffusionRolloff) &&
            Near(a.DiffusionMidLift, b.DiffusionMidLift) &&
            a.DiffusionReuseHalation == b.DiffusionReuseHalation;

        private static bool Near(float a, float b) => MathF.Abs(a - b) < 1e-4f;

        /// <summary>The draft's own copy with the two glow amounts off; the
        /// crossover and every shaping field stay as the edit has them.</summary>
        private static RawEditParameters WithoutFilmGlow(RawEditParameters edit)
        {
            RawEditParameters draft = edit.Clone();
            draft.Film.HalationAmount = 0f;
            draft.Film.DiffusionAmount = 0f;
            return draft;
        }

        private void RunInteractiveDraftLoop(CancellationTokenSource cts)
        {
            var ct = cts.Token;
            try
            {
                while (_interactiveDraftDirty)
                {
                    _interactiveDraftDirty = false;
                    var photo = SelectedPhoto;
                    if (_suppressRender || photo == null ||
                        !string.Equals(_activeDecodedPath, photo.FilePath, StringComparison.OrdinalIgnoreCase))
                    {
                        break;
                    }
                    // The CPU draft is drawing this drag frame: say so instead
                    // of leaving the previous GPU settle's status on screen.
                    SetViewportHostStatus(GreyCardViewportHost.CpuStatus(
                        _interactiveCpuReason ?? "interactive draft"));

                    var srcRaw = GetEffectiveDisplayRaw();
                    if (srcRaw == null) break;

                    long gen = Interlocked.Read(ref _renderGeneration);
                    long viewEpoch = Volatile.Read(ref _viewportEpoch);
                    var snapshot = photo.EditParameters.Clone();
                    // Area 2: the draft edit is a copy; the drag's edit and the
                    // catalog are never touched. The glow is dropped only while
                    // the drag moves the film's spatial block.
                    bool filmGlowDropped = ShouldDropFilmGlowFromDraft(snapshot.Film);
                    RawEditParameters draftEdit = filmGlowDropped
                        ? WithoutFilmGlow(snapshot)
                        : snapshot;
                    bool compare = IsComparingOriginal;
                    string? overlayMaskId = !compare ? GetActiveMaskOverlayId() : null;
                    var visualizePointColor = !compare ? GetVisualizePointColorTarget() : null;
                    float baseLift = photo.BaseLiftEv;
                    float asShotK = photo.AsShotKelvin;
                    float asShotTint = photo.AsShotTint;
                    bool applyCrop = !IsCropMode;

                    int rx, ry, rw, rh;
                    lock (_ctsLock)
                    {
                        rx = _roiPxX; ry = _roiPxY; rw = _roiPxW; rh = _roiPxH;
                    }

                    bool useFullRoi = !IsFitZoom && !IsCropMode && IsFullResolutionPreview && _activeFullRaw != null &&
                        rw > 8 && rh > 8 &&
                        ((double)rw * rh) < (_activeFullRaw.Width * (double)_activeFullRaw.Height * 0.72);

                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    if (useFullRoi && _activeFullRaw != null)
                    {
                        var roiImage = _activeFullOpenImage
                            ?? MemoryOpenImage.Wrap(
                                _activeFullRaw, _activeDisplayRaw ?? _activeFullRaw,
                                hasFullResolution: true, sourcePath: null);
                        var (previewW, previewH) = _renderEngineSeam.GetPreviewSizeAsync(
                            roiImage, snapshot, useFullResolution: true,
                            applyCrop, ct).GetAwaiter().GetResult();
                        int x0 = Math.Clamp(rx, 0, Math.Max(0, previewW - 1));
                        int y0 = Math.Clamp(ry, 0, Math.Max(0, previewH - 1));
                        int cw = Math.Clamp(rw, 1, previewW - x0);
                        int ch = Math.Clamp(rh, 1, previewH - y0);
                        int vpW, vpH;
                        lock (_ctsLock)
                        {
                            vpW = _viewportPhysW > 100 ? _viewportPhysW : 1600;
                            vpH = _viewportPhysH > 100 ? _viewportPhysH : 1000;
                        }
                        var roiRequest = ApplyPreviewCapabilities(new RenderPreviewRequest(
                            RoiX: x0,
                            RoiY: y0,
                            RoiW: cw,
                            RoiH: ch,
                            ForceNeutralCompare: compare,
                            OverlayMaskId: overlayMaskId,
                            VisualizePointColor: visualizePointColor,
                            OverlayStyle: MaskOverlayStyleMode,
                            VisualizeSpots: false,
                            IsInteractiveDraft: true,
                            ViewportWidth: vpW,
                            ViewportHeight: vpH,
                            Generation: (ulong)gen));
                        if (ViewportDiagnostics.Enabled)
                        {
                            ViewportDiagnostics.RenderRequest(new RenderRequestInfo
                            {
                                Generation = (ulong)gen,
                                Path = ViewportDiagPaths.CpuDraftRoi,
                                Role = "roi",
                                Interactive = true,
                                TargetWidth = cw,
                                TargetHeight = ch,
                                Zoom = 1.0,
                                CenterX = x0 + cw / 2.0,
                                CenterY = y0 + ch / 2.0,
                                RoiX = rx,
                                RoiY = ry,
                                RoiW = rw,
                                RoiH = rh,
                                RenderRoiX = x0,
                                RenderRoiY = y0,
                                RenderRoiW = cw,
                                RenderRoiH = ch,
                                SourceWidth = _activeFullRaw.Width,
                                SourceHeight = _activeFullRaw.Height,
                                ViewportWidth = vpW,
                                ViewportHeight = vpH,
                                Note = "interactive_cpu_draft_roi"
                            });
                        }
                        var roiFrame = _renderEngineSeam.RenderPreviewAsync(
                            roiImage, draftEdit, baseLift, asShotK, asShotTint, roiRequest,
                            ct).GetAwaiter().GetResult();
                        var rendered = roiFrame.ToRenderedPhotoResult();
                        sw.Stop();
                        _interactiveNeedsFullSettle = true;

                        if (SelectedPhoto != photo || Volatile.Read(ref _renderGeneration) != gen ||
                            Volatile.Read(ref _viewportEpoch) != viewEpoch) break;
                        double diagReadyMs = 0;
                        if (ViewportDiagnostics.Enabled)
                        {
                            diagReadyMs = ViewportDiagnostics.NowMs();
                            ViewportDiagnostics.FrameReady(
                                (ulong)gen, ViewportDiagPaths.CpuDraftRoi, "roi",
                                rendered.Width, rendered.Height, rendered.BgraBytes.Length, "cpu",
                                interactive: true, renderMs: sw.Elapsed.TotalMilliseconds);
                        }
                        var histL = BuildHistogramPolygon(rendered.HistLuma);
                        var histR = BuildHistogramPolygon(rendered.HistR);
                        var histG = BuildHistogramPolygon(rendered.HistG);
                        var histB = BuildHistogramPolygon(rendered.HistB);
                        FrameApplyContext diagApply = default;
                        if (ViewportDiagnostics.Enabled)
                        {
                            diagApply = new FrameApplyContext(
                                (ulong)gen, ViewportDiagPaths.CpuDraftRoi, "roi",
                                rendered.Width, rendered.Height, diagReadyMs, true, "cpu");
                        }
                        UiDispatch.PostFrame(() =>
                        {
                            if (SelectedPhoto != photo || Volatile.Read(ref _renderGeneration) != gen ||
                                Volatile.Read(ref _viewportEpoch) != viewEpoch)
                            {
                                ViewportDiagnostics.MarkApplyDropped("stale_generation");
                                return;
                            }
                            _viewportPresentationGate.MarkPresented(viewEpoch, gen);
                            RoiLeft = x0; RoiTop = y0; RoiWidth = cw; RoiHeight = ch;
                            long diagBmpStart = ViewportDiagnostics.BeginBitmapWrite();
                            RoiPreviewBitmap = CreateWriteableBitmap(rendered);
                            ViewportDiagnostics.EndBitmapWrite(diagBmpStart);
                            if (ViewportDiagnostics.Enabled)
                            {
                                ViewportDiagnostics.NoteApplyDisplay(CreateApplyDisplayInfo(
                                    "roi", x0, y0, cw, ch, rendered.Width, rendered.Height));
                            }
                            HistLumaPoints = histL; HistRedPoints = histR; HistGreenPoints = histG; HistBluePoints = histB;
                            UpdateScopeSourceThrottled(rendered, interactive: true);
                            RenderTimingText = $"{ActiveFilmName} (ROI) • {sw.ElapsedMilliseconds} ms";
                        }, diagApply);
                    }
                    else
                    {
                        var draftImage = _activeSeamDisplayImage
                            ?? MemoryOpenImage.Wrap(srcRaw, srcRaw, hasFullResolution: false, sourcePath: null);
                        var (previewW, previewH) = _renderEngineSeam.GetPreviewSizeAsync(
                            draftImage, snapshot, useFullResolution: false, applyCrop,
                            ct).GetAwaiter().GetResult();
                        int maxDim = Math.Max(previewW, previewH);
                        float draftScale = Math.Clamp(_interactiveDraftScale, 0.55f, 1.0f);
                        if (OperatingSystem.IsAndroid() || OperatingSystem.IsIOS() || IsMobileLayout)
                        {
                            draftScale = Math.Min(draftScale, 0.55f);
                        }
                        int targetEdge = maxDim <= 640
                            ? maxDim
                            : Math.Clamp((int)MathF.Round(maxDim * draftScale), 640, maxDim);
                        bool usedReducedDraft = targetEdge < maxDim;
                        var draftRequest = ApplyPreviewCapabilities(new RenderPreviewRequest(
                            ForceNeutralCompare: compare,
                            OverlayMaskId: overlayMaskId,
                            VisualizePointColor: visualizePointColor,
                            OverlayStyle: MaskOverlayStyleMode,
                            VisualizeSpots: false,
                            IsInteractiveDraft: true,
                            DraftMaxEdge: usedReducedDraft ? targetEdge : 0,
                            Generation: (ulong)gen));
                        if (ViewportDiagnostics.Enabled)
                        {
                            var draftPhysical = ViewportPhysicalSizeForDiag;
                            ViewportDiagnostics.RenderRequest(new RenderRequestInfo
                            {
                                Generation = (ulong)gen,
                                Path = ViewportDiagPaths.CpuDraftFit,
                                Role = "fit",
                                Interactive = true,
                                DraftEdge = usedReducedDraft ? targetEdge : 0,
                                SourceWidth = draftImage.Width,
                                SourceHeight = draftImage.Height,
                                ViewportWidth = draftPhysical.Width,
                                ViewportHeight = draftPhysical.Height,
                                Note = "interactive_cpu_draft_fit"
                            });
                        }
                        var draftFrame = _renderEngineSeam.RenderPreviewAsync(
                            draftImage, draftEdit, baseLift, asShotK, asShotTint, draftRequest,
                            ct).GetAwaiter().GetResult();
                        var rendered = draftFrame.ToRenderedPhotoResult();
                        sw.Stop();

                        // LightCraft DragScale rule: stay at full display resolution unless 2+ sustained CPU fallback frames exceed 24ms
                        long ms = sw.ElapsedMilliseconds;
                        if (ms > 24)
                        {
                            _interactiveSlowStreak++;
                            if (_interactiveSlowStreak >= 2 && _interactiveDraftScale > 0.60f)
                            {
                                _interactiveDraftScale = 0.60f;
                            }
                        }
                        else
                        {
                            _interactiveSlowStreak = 0;
                        }
                        _interactiveNeedsFullSettle = filmGlowDropped || usedReducedDraft || snapshot.RemoveHotPixels || snapshot.NoiseReduction > 0.5f || snapshot.ColorNoiseReduction > 0.5f;

                        if (SelectedPhoto != photo || Volatile.Read(ref _renderGeneration) != gen ||
                            Volatile.Read(ref _viewportEpoch) != viewEpoch) break;
                        double diagReadyMs = 0;
                        if (ViewportDiagnostics.Enabled)
                        {
                            diagReadyMs = ViewportDiagnostics.NowMs();
                            ViewportDiagnostics.FrameReady(
                                (ulong)gen, ViewportDiagPaths.CpuDraftFit, "fit",
                                rendered.Width, rendered.Height, rendered.BgraBytes.Length, "cpu",
                                interactive: true, renderMs: sw.Elapsed.TotalMilliseconds);
                        }
                        var histL = BuildHistogramPolygon(rendered.HistLuma);
                        var histR = BuildHistogramPolygon(rendered.HistR);
                        var histG = BuildHistogramPolygon(rendered.HistG);
                        var histB = BuildHistogramPolygon(rendered.HistB);
                        FrameApplyContext diagApply = default;
                        if (ViewportDiagnostics.Enabled)
                        {
                            diagApply = new FrameApplyContext(
                                (ulong)gen, ViewportDiagPaths.CpuDraftFit, "fit",
                                rendered.Width, rendered.Height, diagReadyMs, true, "cpu");
                        }
                        UiDispatch.PostFrame(() =>
                        {
                            if (SelectedPhoto != photo || Volatile.Read(ref _renderGeneration) != gen ||
                                Volatile.Read(ref _viewportEpoch) != viewEpoch)
                            {
                                ViewportDiagnostics.MarkApplyDropped("stale_generation");
                                return;
                            }
                            _viewportPresentationGate.MarkPresented(viewEpoch, gen);
                            long diagBmpStart = ViewportDiagnostics.BeginBitmapWrite();
                            PreviewBitmap = GetOrCreateDragWriteableBitmap(rendered);
                            ViewportDiagnostics.EndBitmapWrite(diagBmpStart);
                            RoiPreviewBitmap = null;
                            if (ReferencePixelWidth <= 0 || ReferencePixelHeight <= 0)
                            {
                                ReferencePixelWidth = rendered.Width;
                                ReferencePixelHeight = rendered.Height;
                            }
                            if (ViewportDiagnostics.Enabled)
                            {
                                ViewportDiagnostics.NoteApplyDisplay(CreateApplyDisplayInfo(
                                    "fit", 0, 0, 0, 0, rendered.Width, rendered.Height));
                            }
                            HistLumaPoints = histL; HistRedPoints = histR; HistGreenPoints = histG; HistBluePoints = histB;
                            UpdateScopeSourceThrottled(rendered, interactive: true);
                            RenderTimingText = compare ? $"Original Reference • {ms} ms" : $"{ActiveFilmName} • {ms} ms";
                        }, diagApply);
                    }
                }
            }
            catch { }
            finally
            {
                lock (_ctsLock)
                {
                    if (ReferenceEquals(_interactiveDraftCts, cts))
                    {
                        _interactiveDraftCts = null;
                    }
                }
                cts.Dispose();
                _interactiveDraftRunning = false;
                if (_interactiveDraftDirty)
                {
                    ScheduleInteractiveDraftRender();
                }
            }
        }

        private DecodedLinearRaw? _cachedHistRaw;
        private DecodedLinearRaw? _cachedHistSourceRef;

        private DecodedLinearRaw? GetTinyHistogramRaw()
        {
            var src = _activePreviewRaw ?? GetEffectiveDisplayRaw();
            if (src == null) return null;
            if (ReferenceEquals(_cachedHistSourceRef, src) && _cachedHistRaw != null) return _cachedHistRaw;
            _cachedHistSourceRef = src;
            _cachedHistRaw = Math.Max(src.Width, src.Height) <= 320
                ? src
                : RenderSupport.DownsampleLinearRaw(src, maxEdge: 320);
            return _cachedHistRaw;
        }

        private void ScheduleDebouncedFullSettle(int delayMs, bool force = false)
        {
            var nextCts = new CancellationTokenSource();
            var prev = Interlocked.Exchange(ref _settleRefineCts, nextCts);
            try { prev?.Cancel(); } catch { }
            var ct = nextCts.Token;

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(delayMs, ct).ConfigureAwait(false);
                    if (ct.IsCancellationRequested || _isExplicitSliderDrag) return;
                    // A host drag frame may still be in flight and would
                    // supersede this settle request; let its loop stop first.
                    Task? hostDrag = _hostDragTask;
                    if (hostDrag is { IsCompleted: false })
                    {
                        try
                        {
                            await hostDrag.WaitAsync(ct).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            return;
                        }
                        catch
                        {
                        }
                    }
                    if (ct.IsCancellationRequested) return;
                    var photo = SelectedPhoto;
                    if (!IsFitZoom && _activeFullRaw != null && IsFullResolutionPreview && !IsCropMode)
                    {
                        int rx, ry, rw, rh;
                        lock (_ctsLock) { rx = _roiPxX; ry = _roiPxY; rw = _roiPxW; rh = _roiPxH; }
                        if (rw > 8 && rh > 8 && ((double)rw * rh) < (_activeFullRaw.Width * (double)_activeFullRaw.Height * 0.72))
                        {
                            CancelInteractiveDraftRender();
                            long roiGen = Interlocked.Increment(ref _renderGeneration);
                            await RenderRegionPreviewAsync(roiGen, rx, ry, rw, rh).ConfigureAwait(false);
                            return;
                        }
                    }
                    if (!force && !_interactiveNeedsFullSettle) return;
                    CancelInteractiveDraftRender();
                    long gen = Interlocked.Increment(ref _renderGeneration);
                    await RenderActivePreviewAsync(gen, useFullRes: false).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { }
            }, ct);
        }

        private DecodedLinearRaw? TryGetCachedTransformedRaw(
            EditorPhotoItem photo,
            DecodedLinearRaw source,
            RawEditParameters p,
            bool isFull,
            bool applyCrop,
            bool applyStraighten = true)
        {
            if (p.HasAnyLensCorrection)
            {
                string lensKey = BuildLensCacheKey(photo.FilePath, isFull, p, source);
                lock (_lensCacheLock)
                {
                    if (isFull && _cachedLensFullRaw != null && string.Equals(_cachedLensFullKey, lensKey, StringComparison.Ordinal))
                        source = _cachedLensFullRaw;
                    else if (!isFull && _cachedLensPreviewRaw != null && string.Equals(_cachedLensPreviewKey, lensKey, StringComparison.Ordinal))
                        source = _cachedLensPreviewRaw;
                    else
                        return null;
                }
            }

            int rot = ((p.Rotation90Steps % 4) + 4) % 4;
            bool hasFlip = p.FlipHorizontal || p.FlipVertical;
            double[] forwardH = PerspectiveSolver.ComposeEffectiveHomography(p);
            bool hasPersp = !PerspectiveSolver.IsIdentity(forwardH);
            bool hasStraighten = applyStraighten && MathF.Abs(p.StraightenAngleDeg) > 0.05f;
            bool hasCrop = applyCrop && p.HasCrop;
            if (rot == 0 && !hasFlip && !hasPersp && !hasStraighten && !hasCrop)
            {
                return source;
            }

            string cropKey = hasCrop ? $"{p.CropLeft:F4},{p.CropTop:F4},{p.CropWidth:F4},{p.CropHeight:F4}" : "full";
            float angleKey = hasStraighten ? p.StraightenAngleDeg : 0f;
            string perspKey = hasPersp ? string.Join(',', forwardH.Select(v => v.ToString("F4"))) : "id";
            string geomKey = $"{BuildLensCacheKey(photo.FilePath, isFull, p, source)}|{rot}|{hasFlip}|{p.FlipHorizontal}|{p.FlipVertical}|{angleKey:F2}|{perspKey}|{p.PerspectiveConstrainCrop}|{cropKey}";
            lock (_lensCacheLock)
            {
                if (isFull && _cachedGeomFullRaw != null && string.Equals(_cachedGeomFullKey, geomKey, StringComparison.Ordinal))
                    return _cachedGeomFullRaw;
                if (!isFull && _cachedGeomPreviewRaw != null && string.Equals(_cachedGeomPreviewKey, geomKey, StringComparison.Ordinal))
                    return _cachedGeomPreviewRaw;
            }
            return null;
        }

        private void ScheduleRender(bool immediate = false, bool skipDebounce = false, bool saveToCatalog = true)
        {
            if (IsDisposed)
            {
                return;
            }
            // Any edit or view change makes the rectangle the last CPU zoom
            // frame covered stale.
            _lastRoiFrameRect = null;
            // Every edit restarts the idle quiet period; outside a drag it
            // also makes the warm in flight obsolete (its source is for the
            // previous edit). A drag tick does not abort: the drag's own warm
            // is what keeps its frames fast.
            NoteIdleWarmActivity(abortHostWarm: !_isExplicitSliderDrag);
            // S43: a new edit supersedes the idle whole-frame settle an
            // incremental spot update scheduled.
            CancellationTokenSource? retouchSettle = Interlocked.Exchange(ref _retouchSettleCts, null);
            try { retouchSettle?.Cancel(); } catch { }
            RefreshUnappliedControls();
            if (!_suppressRender && saveToCatalog && SelectedPhoto != null && !_isExplicitSliderDrag)
            {
                _catalogService.UpsertEntry(SelectedPhoto.FilePath, SelectedPhoto.EditParameters, persistImmediately: false);
            }

            if (_suppressRender || (GetEffectiveDisplayRaw() == null) || SelectedPhoto == null) return;

            if (!IsComparingOriginal)
            {
                SetCachedGradedBitmap(null);
            }

            var photo = SelectedPhoto;
            long nowMs = Environment.TickCount64;
            long prevMs = Interlocked.Exchange(ref _lastSliderChangeTicksMs, nowMs);
            bool rapidScrub = !immediate && !skipDebounce && (nowMs - prevMs) < 160;
            bool interactiveDrag = !immediate && (_isExplicitSliderDrag || rapidScrub);

            if (interactiveDrag)
            {
                Interlocked.Increment(ref _renderGeneration);
                // A finish-only change on an explicit slider drag is drawn by
                // the warm GPU viewport; anything else keeps the CPU draft.
                if (_isExplicitSliderDrag && TryScheduleHostDragFrame())
                {
                    CancelInteractiveDraftRender();
                }
                else
                {
                    ScheduleInteractiveDraftRender();
                }
                ScheduleDebouncedFullSettle(delayMs: _isExplicitSliderDrag ? 200 : 120);
                return;
            }

            var prevSettle = Interlocked.Exchange(ref _settleRefineCts, null);
            try { prevSettle?.Cancel(); } catch { }

            CancelInteractiveDraftRender();
            long gen = Interlocked.Increment(ref _renderGeneration);
            CancellationTokenSource? inFlight;
            lock (_ctsLock)
            {
                inFlight = _renderCts;
            }
            try { inFlight?.Cancel(); } catch { }

            _ = Task.Run(async () =>
            {
                if (Interlocked.Read(ref _renderGeneration) != gen) return;

                bool zoomedRoiActive = !IsFitZoom && !IsCropMode && IsFullResolutionPreview && _activeFullRaw != null;
                if (zoomedRoiActive)
                {
                    int rx, ry, rw, rh;
                    lock (_ctsLock)
                    {
                        rx = _roiPxX;
                        ry = _roiPxY;
                        rw = _roiPxW;
                        rh = _roiPxH;
                    }

                    if (rw > 8 && rh > 8 && ((double)rw * rh) < (_activeFullRaw!.Width * (double)_activeFullRaw.Height * 0.72))
                    {
                        await RenderRegionPreviewAsync(gen, rx, ry, rw, rh).ConfigureAwait(false);
                        return;
                    }
                }

                // In Fit view (or Crop mode), LightCraft-style screen display resolution IS full quality for the screen!
                await RenderActivePreviewAsync(gen, useFullRes: false).ConfigureAwait(false);
            });

            if (IsFilmBrowserExpanded)
            {
                ScheduleFilmThumbnailsRefresh(skipDebounce: false);
            }
        }

        private void ClearFilmThumbnailPreviews()
        {
            Interlocked.Increment(ref _thumbGeneration);
            CancellationTokenSource? prev;
            lock (_ctsLock)
            {
                prev = _thumbCts;
                _thumbCts = null;
                _lastRenderedThumbParamsKey = null;
            }
            try { prev?.Cancel(); } catch { }

            foreach (var opt in FilmOptions)
            {
                WriteableBitmap? old = opt.ThumbnailPreview;
                opt.ThumbnailPreview = null;
                _bitmapRetiree.RetireIfUnreferenced(old);
            }
        }

        private static string BuildFilmThumbParamsKey(EditorPhotoItem photo, RawEditParameters p) =>
            $"{photo.FilePath}|{p.WhiteBalance}|{p.TemperatureKelvin:F0}|{p.Tint:F1}|{p.WbShiftRed}|{p.WbShiftBlue}|{p.ExposureEv:F2}|{p.Contrast:F1}|{p.Highlights:F1}|{p.Shadows:F1}|{p.Whites:F1}|{p.Blacks:F1}|{p.DynamicRange}|{p.Saturation:F1}|{p.Vibrance:F1}|{p.ColorChrome}|{p.ColorChromeBlue}|{p.MonoFilter}|{p.LutStrength:F0}|{p.LensCorrectionMode}|{p.LensProfileModel}|{p.LensManualDistortion:F0}|{p.LensManualVignette:F0}|{p.HasAnyCurveModifications}";

        private void ScheduleFilmThumbnailsRefresh(bool skipDebounce)
        {
            var photo = SelectedPhoto;
            var sourceRaw = _activePreviewRaw ?? _activeDecodedRaw;
            if (!_isFilmBrowserExpanded || photo == null || sourceRaw == null)
            {
                return;
            }

            var snapshot = photo.EditParameters.Clone();
            string paramsKey = BuildFilmThumbParamsKey(photo, snapshot);
            if (string.Equals(_lastRenderedThumbParamsKey, paramsKey, StringComparison.Ordinal) &&
                FilmOptions.Any(o => (!o.RequiresOfficialLut || o.IsInstalled) && o.ThumbnailPreview != null))
            {
                return;
            }

            long gen = Interlocked.Increment(ref _thumbGeneration);
            var cts = new CancellationTokenSource();
            CancellationTokenSource? prev;
            lock (_ctsLock)
            {
                prev = _thumbCts;
                _thumbCts = cts;
            }
            try { prev?.Cancel(); } catch { }
            var ct = cts.Token;

            string filePath = photo.FilePath;
            float baseLift = photo.BaseLiftEv;
            float asShotK = photo.AsShotKelvin;
            float asShotTint = photo.AsShotTint;
            var options = FilmOptions.ToList();

            _ = Task.Run(async () =>
            {
                try
                {
                    if (!skipDebounce)
                    {
                        await Task.Delay(160, ct).ConfigureAwait(false);
                    }
                    if (ct.IsCancellationRequested || Interlocked.Read(ref _thumbGeneration) != gen) return;

                    await RenderFilmThumbnailsOnGreyCardAsync(
                        photo, filePath, baseLift, asShotK, asShotTint,
                        options, paramsKey, gen, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { }
                catch { }
                finally
                {
                    lock (_ctsLock)
                    {
                        if (ReferenceEquals(_thumbCts, cts))
                        {
                            _thumbCts = null;
                        }
                    }
                    cts.Dispose();
                }
            }, ct);
        }

        /// <summary>
        /// Stage 1b: film-simulation thumbnails on the GreyCard engine. The
        /// RAW is opened once at thumbnail resolution; each film profile is
        /// rendered through the same GreyCard C ABI, so neither the Fujify
        /// thumbnail engine nor its adapter is involved.
        /// </summary>
        private async Task RenderFilmThumbnailsOnGreyCardAsync(
            EditorPhotoItem photo,
            string filePath,
            float baseLift,
            float asShotK,
            float asShotTint,
            List<EditorFilmOption> options,
            string paramsKey,
            long gen,
            CancellationToken ct)
        {
            var snapshot = photo.EditParameters.Clone();
            snapshot.Clarity = 0f;
            snapshot.Texture = 0f;
            snapshot.Structure = 0f;
            snapshot.Defringe = 0f;
            snapshot.Sharpness = 0f;
            snapshot.NoiseReduction = 0f;
            snapshot.ColorNoiseReduction = 0f;
            snapshot.RemoveHotPixels = false;
            snapshot.Grain = EffectStrength.Off;
            snapshot.GrainAmount = 0f;

            IOpenImage? opened = null;
            var updates = new List<(EditorFilmOption opt, WriteableBitmap wb)>(options.Count);
            bool posted = false;
            try
            {
                opened = await _renderEngineSeam.OpenAsync(
                    filePath, new RenderOpenOptions(MaxEdge: 112), ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested || Interlocked.Read(ref _thumbGeneration) != gen) return;

                int targetLong = 112;
                int tw, th;
                if (opened.Width >= opened.Height)
                {
                    tw = Math.Min(opened.Width, targetLong);
                    th = Math.Max(1, (int)Math.Round((double)tw * opened.Height / Math.Max(1, opened.Width)));
                }
                else
                {
                    th = Math.Min(opened.Height, targetLong);
                    tw = Math.Max(1, (int)Math.Round((double)th * opened.Width / Math.Max(1, opened.Height)));
                }

                foreach (var opt in options)
                {
                    if (ct.IsCancellationRequested || Interlocked.Read(ref _thumbGeneration) != gen) return;
                    if (opt.IsSectionHeader || (opt.RequiresOfficialLut && !opt.IsInstalled)) continue;

                    snapshot.FilmProfile = opt.Id;
                    snapshot.CustomLutId = opt.CustomLutId;
                    var request = ApplyPreviewCapabilities(new RenderPreviewRequest(
                        TargetWidth: tw,
                        TargetHeight: th));
                    var frame = await _renderEngineSeam.RenderPreviewAsync(
                        opened, snapshot, baseLift, asShotK, asShotTint, request, ct)
                        .ConfigureAwait(false);

                    if (ct.IsCancellationRequested || Interlocked.Read(ref _thumbGeneration) != gen) return;
                    updates.Add((opt, CreateWriteableBitmap(frame.ToRenderedPhotoResult())));
                }

                UiDispatch.Post(() =>
                {
                    ApplyFilmThumbnailUpdates(updates, paramsKey, gen, ct);
                });
                posted = true;
            }
            finally
            {
                // A refresh that stopped before queueing its apply still owns
                // every bitmap it created; release them on the UI thread.
                if (!posted && updates.Count > 0)
                {
                    UiDispatch.Post(() => DiscardFilmThumbnailUpdates(updates));
                }
                opened?.Dispose();
            }
        }

        /// <summary>Assigns a finished thumbnail batch, or releases every
        /// created bitmap when the refresh was cancelled or superseded.</summary>
        internal void ApplyFilmThumbnailUpdates(
            List<(EditorFilmOption opt, WriteableBitmap wb)> updates,
            string paramsKey, long gen, CancellationToken ct)
        {
            bool valid = !ct.IsCancellationRequested &&
                         Interlocked.Read(ref _thumbGeneration) == gen;
            foreach (var (opt, wb) in updates)
            {
                if (!valid)
                {
                    _bitmapRetiree.RetireIfUnreferenced(wb);
                    continue;
                }
                WriteableBitmap? old = opt.ThumbnailPreview;
                opt.ThumbnailPreview = wb;
                _bitmapRetiree.RetireIfUnreferenced(old);
            }
            if (valid)
            {
                _lastRenderedThumbParamsKey = paramsKey;
            }
        }

        private void DiscardFilmThumbnailUpdates(
            List<(EditorFilmOption opt, WriteableBitmap wb)> updates)
        {
            foreach (var (_, wb) in updates)
            {
                _bitmapRetiree.RetireIfUnreferenced(wb);
            }
        }

        private async Task RenderRegionPreviewAsync(
            long gen, int roiX, int roiY, int roiW, int roiH,
            bool forceRetouchFull = false, bool viewOnly = false,
            bool allowOverscan = true)
        {
            if (await TryRenderRetouchRegionPreviewAsync(
                    gen, roiX, roiY, roiW, roiH, forceRetouchFull).ConfigureAwait(false))
            {
                // The retouch path draws its own exact crop; the overscan
                // rectangle no longer describes what is on screen.
                _lastRoiFrameRect = null;
                return;
            }
            long viewEpoch = Volatile.Read(ref _viewportEpoch);
            var raw = _activeFullRaw;
            var photo = SelectedPhoto;
            if (raw == null || photo == null || !string.Equals(_activeDecodedPath, photo.FilePath, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            int x0 = Math.Clamp(roiX, 0, Math.Max(0, raw.Width - 1));
            int y0 = Math.Clamp(roiY, 0, Math.Max(0, raw.Height - 1));
            int wOut = Math.Clamp(roiW, 1, raw.Width - x0);
            int hOut = Math.Clamp(roiH, 1, raw.Height - y0);

            var renderCts = new CancellationTokenSource();
            CancellationTokenSource? prevRenderCts;
            lock (_ctsLock)
            {
                if (Interlocked.Read(ref _renderGeneration) != gen)
                {
                    renderCts.Dispose();
                    return;
                }
                prevRenderCts = _renderCts;
                _renderCts = renderCts;
            }
            try { prevRenderCts?.Cancel(); } catch { }

            var ct = renderCts.Token;
            var snapshot = photo.EditParameters.Clone();
            bool compare = IsComparingOriginal;
            string? overlayMaskId = !compare ? GetActiveMaskOverlayId() : null;
            var visualizePointColor = !compare ? GetVisualizePointColorTarget() : null;
            float baseLift = photo.BaseLiftEv;
            float asShotK = photo.AsShotKelvin;
            float asShotTint = photo.AsShotTint;

            UiDispatch.Post(() => IsRendering = true);

            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                int vpW, vpH;
                lock (_ctsLock)
                {
                    vpW = _viewportPhysW > 100 ? _viewportPhysW : 1600;
                    vpH = _viewportPhysH > 100 ? _viewportPhysH : 1000;
                }
                var seamImage = _activeSeamFullImage
                    ?? MemoryOpenImage.Wrap(raw, raw, hasFullResolution: false, sourcePath: null);

                EnsureViewportHost();
                PreviewFrame frame;
                bool hosted = false;
                GreyCardViewportHost? frameHost = null;
                // The rect the posted bitmap covers. It is the visible ROI for
                // a host frame and the (larger) overscan rect for a CPU frame.
                int overlayX = x0, overlayY = y0;
                int overlayWidth = wOut, overlayHeight = hOut;
                bool overscanned = false;
                string diagFramePath = ViewportDiagPaths.GpuHostRoi;
                bool diagLogCpuFrameReady = false;
                string? hostCpuReason = ViewportHostCpuReason(
                    seamImage, snapshot, compare, overlayMaskId, visualizePointColor, false);
                GreyCardOpenImage? greyImage = seamImage as GreyCardOpenImage;
                if (hostCpuReason == null &&
                    (greyImage == null || greyImage.Width != raw.Width || greyImage.Height != raw.Height))
                {
                    hostCpuReason = "full-resolution GreyCard image unavailable";
                }
                if (hostCpuReason == null)
                {
                    greyImage = (GreyCardOpenImage)seamImage;
                    RoiHostView(
                        wOut, hOut, out int hostWidth, out int hostHeight, out float hostZoom);
                    ViewportHostAttempt attempt = await RenderViewportHostAsync(
                        greyImage, snapshot, baseLift, hostWidth, hostHeight, hostZoom,
                        x0 + wOut / 2f, y0 + hOut / 2f,
                        (ulong)gen, ct, ViewportHostRole.Roi, viewOnly).ConfigureAwait(false);
                    if (attempt.Superseded) return;
                    hosted = attempt.Frame != null;
                    if (attempt.Frame != null)
                    {
                        frame = attempt.Frame;
                        frameHost = attempt.Host;
                    }
                    else
                    {
                        if (attempt.Warming && attempt.WarmRequest != null &&
                            attempt.Host != null && !ct.IsCancellationRequested &&
                            Interlocked.Read(ref _renderGeneration) == gen &&
                            ReferenceEquals(_viewportHost, attempt.Host))
                        {
                            WarmViewportInBackground(
                                attempt.Host, attempt.WarmRequest, refineViewOnly: viewOnly);
                            if (viewOnly)
                            {
                                // The host is warming exactly this source: keep
                                // the last frame on screen and refine when it is
                                // ready instead of running a slow CPU draft for
                                // a view change.
                                return;
                            }
                        }
                        (overlayX, overlayY, overlayWidth, overlayHeight, overscanned) =
                            allowOverscan
                                ? ChooseOverscanRoi(
                                    x0, y0, wOut, hOut, vpW, vpH, snapshot, compare,
                                    overlayMaskId, visualizePointColor)
                                : (x0, y0, wOut, hOut, false);
                        diagFramePath = overscanned
                            ? ViewportDiagPaths.CpuRoiOverscan
                            : ViewportDiagPaths.CpuRoiExact;
                        diagLogCpuFrameReady = true;
                        if (ViewportDiagnostics.Enabled)
                        {
                            ViewportDiagnostics.RenderRequest(new RenderRequestInfo
                            {
                                Generation = (ulong)gen,
                                Path = diagFramePath,
                                Role = "roi",
                                Interactive = false,
                                ViewOnly = viewOnly,
                                TargetWidth = overlayWidth,
                                TargetHeight = overlayHeight,
                                Zoom = 1.0,
                                CenterX = overlayX + overlayWidth / 2.0,
                                CenterY = overlayY + overlayHeight / 2.0,
                                RoiX = x0,
                                RoiY = y0,
                                RoiW = wOut,
                                RoiH = hOut,
                                RenderRoiX = overlayX,
                                RenderRoiY = overlayY,
                                RenderRoiW = overlayWidth,
                                RenderRoiH = overlayHeight,
                                Overscan = overscanned,
                                SourceWidth = raw.Width,
                                SourceHeight = raw.Height,
                                ViewportWidth = vpW,
                                ViewportHeight = vpH,
                                Note = "cpu_fallback_from_host"
                            });
                        }
                        frame = await _renderEngineSeam.RenderPreviewAsync(
                            seamImage, snapshot, baseLift, asShotK, asShotTint,
                            BuildRegionRequest(
                                compare, overlayMaskId, visualizePointColor,
                                overlayX, overlayY, overlayWidth, overlayHeight,
                                vpW, vpH, gen),
                            ct)
                            .ConfigureAwait(false);
                    }
                }
                else
                {
                    SetViewportHostStatus(GreyCardViewportHost.CpuStatus(hostCpuReason!));
                    (overlayX, overlayY, overlayWidth, overlayHeight, overscanned) =
                        allowOverscan
                            ? ChooseOverscanRoi(
                                x0, y0, wOut, hOut, vpW, vpH, snapshot, compare,
                                overlayMaskId, visualizePointColor)
                            : (x0, y0, wOut, hOut, false);
                    diagFramePath = overscanned
                        ? ViewportDiagPaths.CpuRoiOverscan
                        : ViewportDiagPaths.CpuRoiExact;
                    diagLogCpuFrameReady = true;
                    if (ViewportDiagnostics.Enabled)
                    {
                        ViewportDiagnostics.RenderRequest(new RenderRequestInfo
                        {
                            Generation = (ulong)gen,
                            Path = diagFramePath,
                            Role = "roi",
                            Interactive = false,
                            ViewOnly = viewOnly,
                            TargetWidth = overlayWidth,
                            TargetHeight = overlayHeight,
                            Zoom = 1.0,
                            CenterX = overlayX + overlayWidth / 2.0,
                            CenterY = overlayY + overlayHeight / 2.0,
                            RoiX = x0,
                            RoiY = y0,
                            RoiW = wOut,
                            RoiH = hOut,
                            RenderRoiX = overlayX,
                            RenderRoiY = overlayY,
                            RenderRoiW = overlayWidth,
                            RenderRoiH = overlayHeight,
                            Overscan = overscanned,
                            SourceWidth = raw.Width,
                            SourceHeight = raw.Height,
                            ViewportWidth = vpW,
                            ViewportHeight = vpH,
                            Note = hostCpuReason == null ? "cpu_fallback" : "cpu_gate"
                        });
                    }
                    frame = await _renderEngineSeam.RenderPreviewAsync(
                        seamImage, snapshot, baseLift, asShotK, asShotTint,
                        BuildRegionRequest(
                            compare, overlayMaskId, visualizePointColor,
                            overlayX, overlayY, overlayWidth, overlayHeight,
                            vpW, vpH, gen),
                        ct)
                        .ConfigureAwait(false);
                }
                var rendered = frame.ToRenderedPhotoResult();
                sw.Stop();
                double diagReadyMs = 0;
                if (ViewportDiagnostics.Enabled)
                {
                    diagReadyMs = ViewportDiagnostics.NowMs();
                    if (diagLogCpuFrameReady)
                    {
                        ViewportDiagnostics.FrameReady(
                            (ulong)gen, diagFramePath, "roi",
                            rendered.Width, rendered.Height, rendered.BgraBytes.Length, "cpu",
                            interactive: false, renderMs: sw.Elapsed.TotalMilliseconds);
                    }
                }

                if (ct.IsCancellationRequested || Interlocked.Read(ref _renderGeneration) != gen ||
                    Volatile.Read(ref _viewportEpoch) != viewEpoch)
                {
                    frameHost?.ReleaseFrame(frame, interactive: false, ViewportHostRole.Roi);
                    return;
                }

                // Pan frames are view-only: histogram polygons, scopes and the
                // timing strip are rate-capped and the final exact frame (or a
                // slow-enough interval) refreshes them.
                long chromeTicks = Environment.TickCount64;
                bool updateChrome = !viewOnly || chromeTicks - Volatile.Read(ref _lastPanChromeTicks) >= 100;
                Points? histL = null, histR = null, histG = null, histB = null;
                if (updateChrome)
                {
                    histL = BuildHistogramPolygon(rendered.HistLuma);
                    histR = BuildHistogramPolygon(rendered.HistR);
                    histG = BuildHistogramPolygon(rendered.HistG);
                    histB = BuildHistogramPolygon(rendered.HistB);
                    Interlocked.Exchange(ref _lastPanChromeTicks, chromeTicks);
                }

                FrameApplyContext diagApply = default;
                if (ViewportDiagnostics.Enabled)
                {
                    diagApply = new FrameApplyContext(
                        (ulong)gen, diagFramePath, "roi", frame.Width, frame.Height, diagReadyMs,
                        false, hosted ? "gpu_host" : "cpu");
                }
                UiDispatch.PostFrame(() =>
                {
                    if (SelectedPhoto != photo)
                    {
                        ViewportDiagnostics.MarkApplyDropped("stale_generation");
                        frameHost?.ReleaseFrame(frame, interactive: viewOnly, ViewportHostRole.Roi);
                        return;
                    }
                    if (viewOnly)
                    {
                        // A view-only (pan) frame is useful even though the
                        // pointer moved on: it is anchored at its own ROI and
                        // the stage matrix supplies the exact shift. Reject it
                        // only if a newer view frame was already presented.
                        if (!_viewportPresentationGate.TryAccept(viewEpoch, gen))
                        {
                            ViewportDiagnostics.MarkApplyDropped("stale_generation");
                            frameHost?.ReleaseFrame(frame, interactive: true, ViewportHostRole.Roi);
                            return;
                        }
                    }
                    else
                    {
                        if (ct.IsCancellationRequested || Interlocked.Read(ref _renderGeneration) != gen ||
                            Volatile.Read(ref _viewportEpoch) != viewEpoch)
                        {
                            ViewportDiagnostics.MarkApplyDropped("stale_generation");
                            frameHost?.ReleaseFrame(frame, interactive: false, ViewportHostRole.Roi);
                            return;
                        }
                        _viewportPresentationGate.MarkPresented(viewEpoch, gen);
                    }

                    long diagBmpStart = ViewportDiagnostics.BeginBitmapWrite();
                    var wb = GetOrCreateSettleWriteableBitmap(rendered);
                    ViewportDiagnostics.EndBitmapWrite(diagBmpStart);
                    RoiLeft = overlayX;
                    RoiTop = overlayY;
                    RoiWidth = overlayWidth;
                    RoiHeight = overlayHeight;
                    // The pan path may reuse this frame while the view stays
                    // inside it; an exact host frame covers only itself.
                    _lastRoiFrameRect = overscanned
                        ? (overlayX, overlayY, overlayWidth, overlayHeight)
                        : null;
                    RoiPreviewBitmap = wb;
                    if (ViewportDiagnostics.Enabled)
                    {
                        ViewportDiagnostics.NoteApplyDisplay(CreateApplyDisplayInfo(
                            "roi", overlayX, overlayY, overlayWidth, overlayHeight,
                        rendered.Width, rendered.Height));
                    }
                    int curX, curY, curW, curH;
                    lock (_ctsLock)
                    {
                        curX = _roiPxX; curY = _roiPxY; curW = _roiPxW; curH = _roiPxH;
                    }
                    bool exactView = viewOnly && !overscanned && !IsFitZoom &&
                                     overlayX == curX && overlayY == curY &&
                                     overlayWidth == curW && overlayHeight == curH;
                    if (!updateChrome && exactView)
                    {
                        // The idle exact frame finishes the rate-capped panel
                        // even when it arrives inside the 100 ms window.
                        histL = BuildHistogramPolygon(rendered.HistLuma);
                        histR = BuildHistogramPolygon(rendered.HistR);
                        histG = BuildHistogramPolygon(rendered.HistG);
                        histB = BuildHistogramPolygon(rendered.HistB);
                        updateChrome = true;
                        Interlocked.Exchange(ref _lastPanChromeTicks, Environment.TickCount64);
                    }
                    if (updateChrome && histL != null && histR != null && histG != null && histB != null)
                    {
                        HistLumaPoints = histL;
                        HistRedPoints = histR;
                        HistGreenPoints = histG;
                        HistBluePoints = histB;
                        UpdateScopeSource(rendered);
                    }
                    // Copied into the bitmap (and the scope source, if it
                    // kept the pixels): the buffer can go back, and its
                    // exact histogram is made from it off this thread.
                    frameHost?.ReleaseFrame(
                        frame, interactive: viewOnly && !exactView, ViewportHostRole.Roi);
                    if (updateChrome && !viewOnly)
                    {
                        RenderTimingText = compare
                            ? $"Original Crop • {sw.ElapsedMilliseconds} ms"
                            : hosted
                                ? $"{ActiveFilmName} (GPU viewport) • {sw.ElapsedMilliseconds} ms"
                                : $"{ActiveFilmName} (Viewport) • {sw.ElapsedMilliseconds} ms";
                    }
                    else if (updateChrome && viewOnly && exactView)
                    {
                        RenderTimingText = compare
                            ? $"Original Crop • {sw.ElapsedMilliseconds} ms"
                            : hosted
                                ? $"{ActiveFilmName} (GPU viewport) • {sw.ElapsedMilliseconds} ms"
                                : $"{ActiveFilmName} (Viewport) • {sw.ElapsedMilliseconds} ms";
                    }
                }, diagApply);
            }
            catch (OperationCanceledException) { }
            catch (FileNotFoundException)
            {
                UiDispatch.Post(() =>
                {
                    IsLutSetupOpen = true;
                    StatusMessage = "Official GFX ETERNA 55 LUTs not installed.";
                });
            }
            catch (Exception ex)
            {
                UiDispatch.Post(() => StatusMessage = $"Render error: {ex.Message}");
            }
            finally
            {
                bool isStillCurrent;
                lock (_ctsLock)
                {
                    isStillCurrent = ReferenceEquals(_renderCts, renderCts);
                    if (isStillCurrent) _renderCts = null;
                }
                renderCts.Dispose();
                if (isStillCurrent)
                {
                    UiDispatch.Post(() => IsRendering = false);
                }
            }
        }

        private static WriteableBitmap CreateWriteableBitmap(RenderedPhotoResult rendered)
        {
            var wb = new WriteableBitmap(
                new PixelSize(rendered.Width, rendered.Height),
                new Vector(96, 96),
                PixelFormat.Bgra8888,
                AlphaFormat.Opaque);

            using var fb = wb.Lock();
            int stride = fb.RowBytes;
            int rowBytes = rendered.Width * 4;
            if (stride == rowBytes)
            {
                Marshal.Copy(rendered.BgraBytes, 0, fb.Address, rendered.BgraBytes.Length);
            }
            else
            {
                for (int y = 0; y < rendered.Height; y++)
                {
                    Marshal.Copy(rendered.BgraBytes, y * rowBytes, fb.Address + y * stride, rowBytes);
                }
            }

            return wb;
        }

        private RenderPreviewRequest BuildRegionRequest(
            bool compare,
            string? overlayMaskId,
            PointColorTarget? visualizePointColor,
            int x, int y, int width, int height,
            int viewportWidth, int viewportHeight, long generation) =>
            ApplyPreviewCapabilities(new RenderPreviewRequest(
                RoiX: x,
                RoiY: y,
                RoiW: width,
                RoiH: height,
                ForceNeutralCompare: compare,
                OverlayMaskId: overlayMaskId,
                VisualizePointColor: visualizePointColor,
                OverlayStyle: MaskOverlayStyleMode,
                VisualizeSpots: false,
                IsInteractiveDraft: false,
                ViewportWidth: viewportWidth,
                ViewportHeight: viewportHeight,
                Generation: (ulong)generation));

        /// <summary>
        /// Part 4b: the source rect a CPU-rendered zoom frame covers. When the
        /// visible ROI is viewport-sized, growing it by
        /// <see cref="ViewportOverscan.Factor"/> lets a pan translate the
        /// already drawn bitmap instead of re-rendering on every move. Mask
        /// overlays, point-colour previews, retouch and lens blur keep their
        /// exact ROI: they map coordinates into the frame and must not see
        /// more of the image than the view asked for.
        /// </summary>
        private (int X, int Y, int Width, int Height, bool Expanded) ChooseOverscanRoi(
            int x, int y, int width, int height,
            int viewportWidth, int viewportHeight,
            RawEditParameters edit,
            bool compare,
            string? overlayMaskId,
            PointColorTarget? visualizePointColor)
        {
            if (compare || overlayMaskId != null || visualizePointColor != null ||
                edit.HasAnyMaskModifications || edit.HasRetouchOrLensBlurModifications ||
                _activeFullRaw == null ||
                !ViewportOverscan.ShouldExpand(width, height, viewportWidth, viewportHeight))
            {
                return (x, y, width, height, false);
            }
            var expanded = ViewportOverscan.Expand(
                x, y, width, height, _activeFullRaw.Width, _activeFullRaw.Height);
            if (expanded.Width <= width && expanded.Height <= height)
            {
                return (x, y, width, height, false);
            }
            return (expanded.X, expanded.Y, expanded.Width, expanded.Height, true);
        }

        /// <summary>A settle frame reuses one of two bitmap slots: a viewport
        /// frame is megabytes, and allocating a new bitmap per settle is pure
        /// garbage. A slot some other owner still references (the compare
        /// cache aliases the preview) is never reused; a fresh bitmap takes
        /// its place and the old one is retired when its owners let go.</summary>
        private WriteableBitmap GetOrCreateSettleWriteableBitmap(RenderedPhotoResult rendered)
        {
            int index = _settleWbIdx;
            _settleWbIdx ^= 1;
            WriteableBitmap? existing = _settleWbPool[index];
            bool reusable = existing != null &&
                existing.PixelSize.Width == rendered.Width &&
                existing.PixelSize.Height == rendered.Height &&
                !IsSettleBitmapAliasedElsewhere(existing);
            if (!reusable)
            {
                WriteableBitmap? old = existing;
                existing = new WriteableBitmap(
                    new PixelSize(rendered.Width, rendered.Height),
                    new Vector(96, 96),
                    PixelFormat.Bgra8888,
                    AlphaFormat.Opaque);
                _settleWbPool[index] = existing;
                _bitmapRetiree.RetireIfUnreferenced(old);
            }

            using var fb = existing!.Lock();
            int stride = fb.RowBytes;
            int rowBytes = rendered.Width * 4;
            if (stride == rowBytes)
            {
                Marshal.Copy(rendered.BgraBytes, 0, fb.Address, rendered.BgraBytes.Length);
            }
            else
            {
                for (int y = 0; y < rendered.Height; y++)
                {
                    Marshal.Copy(
                        rendered.BgraBytes, y * rowBytes, fb.Address + y * stride, rowBytes);
                }
            }
            return existing;
        }

        private bool IsSettleBitmapAliasedElsewhere(WriteableBitmap bitmap) =>
            ReferenceEquals(bitmap, _previewBitmap) ||
            ReferenceEquals(bitmap, _roiPreviewBitmap) ||
            ReferenceEquals(bitmap, _fitFrameBitmap) ||
            ReferenceEquals(bitmap, _cachedCompareBitmap) ||
            ReferenceEquals(bitmap, _cachedGradedBitmap) ||
            ReferenceEquals(bitmap, _scopeBitmap) ||
            ReferenceEquals(bitmap, _beforePreviewBitmap) ||
            ReferenceEquals(bitmap, _compareCandidateBitmap) ||
            ReferenceEquals(bitmap, _referenceBitmap) ||
            ReferenceEquals(bitmap, _retouchSource?.Bitmap);

        private async Task RenderActivePreviewAsync(
            long gen, bool useFullRes, bool forceRetouchFull = false)
        {
            // S40 follow-up: with a retouch the one full-develop render is
            // kept and every view derives from it; no edit means the
            // reduced preview path below is untouched.
            if (await TryRenderRetouchFitPreviewAsync(gen, forceRetouchFull).ConfigureAwait(false))
            {
                return;
            }
            // S40: a retouch changes the developed picture as a patch is
            // dragged or its source is chosen; the fit preview must use the
            // full-resolution develop so the binned decode cannot reorder
            // the patch. Zero patches keeps the reduced path.
            if (IsGreyCardPreviewActive &&
                SelectedPhoto?.EditParameters?.HasRetouchOrLensBlurModifications == true)
            {
                useFullRes = true;
            }
            var raw = useFullRes ? (_activeFullRaw ?? _activeDecodedRaw) : GetEffectiveDisplayRaw();
            var photo = SelectedPhoto;
            if (raw == null || photo == null || !string.Equals(_activeDecodedPath, photo.FilePath, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var renderCts = new CancellationTokenSource();
            CancellationTokenSource? prevRenderCts;
            lock (_ctsLock)
            {
                if (Interlocked.Read(ref _renderGeneration) != gen)
                {
                    renderCts.Dispose();
                    return;
                }
                prevRenderCts = _renderCts;
                _renderCts = renderCts;
            }
            try { prevRenderCts?.Cancel(); } catch { }

            var ct = renderCts.Token;
            long viewEpoch = Volatile.Read(ref _viewportEpoch);
            var snapshot = photo.EditParameters.Clone();
            bool compare = IsComparingOriginal;
            string? overlayMaskId = !compare ? GetActiveMaskOverlayId() : null;
            var visualizePointColor = !compare ? GetVisualizePointColorTarget() : null;
            float baseLift = photo.BaseLiftEv;
            float asShotK = photo.AsShotKelvin;
            float asShotTint = photo.AsShotTint;

            UiDispatch.Post(() => IsRendering = true);

            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var seamImage = ReferenceEquals(raw, _activeFullRaw)
                    ? _activeSeamFullImage
                    : _activeSeamDisplayImage;
                seamImage ??= MemoryOpenImage.Wrap(raw, raw, hasFullResolution: false, sourcePath: null);
                bool fullFit = ReferenceEquals(raw, _activeFullRaw);
                int fitVpW, fitVpH;
                lock (_ctsLock)
                {
                    fitVpW = _viewportPhysW > 100 ? _viewportPhysW : 1600;
                    fitVpH = _viewportPhysH > 100 ? _viewportPhysH : 1000;
                }
                var request = ApplyPreviewCapabilities(new RenderPreviewRequest(
                    ForceNeutralCompare: compare,
                    OverlayMaskId: overlayMaskId,
                    VisualizePointColor: visualizePointColor,
                    OverlayStyle: MaskOverlayStyleMode,
                    VisualizeSpots: false,
                    IsInteractiveDraft: false,
                    // The reduced fit preview falls back to the app's
                    // 1600-long-edge default before the viewport is known.
                    ViewportWidth: fullFit ? 0 : fitVpW,
                    ViewportHeight: fullFit ? 0 : fitVpH,
                    Generation: (ulong)gen));

                EnsureViewportHost();
                PreviewFrame frame;
                bool hosted = false;
                GreyCardViewportHost? frameHost = null;
                string diagFramePath = ViewportDiagPaths.GpuHostFit;
                bool diagLogCpuFrameReady = false;
                string? hostCpuReason = ViewportHostCpuReason(
                    seamImage, snapshot, compare, overlayMaskId, visualizePointColor, false);
                GreyCardOpenImage? greyImage = seamImage as GreyCardOpenImage;
                if (hostCpuReason == null && ReferenceEquals(raw, _activeFullRaw))
                {
                    hostCpuReason = "full-resolution fit uses CPU";
                }
                if (hostCpuReason == null)
                {
                    greyImage = (GreyCardOpenImage)seamImage;
                    WholeHostView(
                        greyImage.Metadata.DisplayWidth, greyImage.Metadata.DisplayHeight,
                        fitVpW, fitVpH,
                        out int hostWidth, out int hostHeight, out float hostZoom);
                    ViewportHostAttempt attempt = await RenderViewportHostAsync(
                        greyImage, snapshot, baseLift, hostWidth, hostHeight, hostZoom,
                        greyImage.Metadata.DisplayWidth / 2f,
                        greyImage.Metadata.DisplayHeight / 2f,
                        (ulong)gen, ct, ViewportHostRole.Fit).ConfigureAwait(false);
                    if (attempt.Superseded) return;
                    hosted = attempt.Frame != null;
                    if (attempt.Frame != null)
                    {
                        frame = attempt.Frame;
                        frameHost = attempt.Host;
                    }
                    else
                    {
                        diagFramePath = ViewportDiagPaths.CpuFit;
                        diagLogCpuFrameReady = true;
                        if (ViewportDiagnostics.Enabled)
                        {
                            ViewportDiagnostics.RenderRequest(new RenderRequestInfo
                            {
                                Generation = (ulong)gen,
                                Path = diagFramePath,
                                Role = "fit",
                                Interactive = false,
                                SourceWidth = raw.Width,
                                SourceHeight = raw.Height,
                                ViewportWidth = fitVpW,
                                ViewportHeight = fitVpH,
                                Note = "cpu_fallback_from_host"
                            });
                        }
                        frame = await _renderEngineSeam.RenderPreviewAsync(
                            seamImage, snapshot, baseLift, asShotK, asShotTint, request, ct)
                            .ConfigureAwait(false);
                        if (attempt.Warming && attempt.WarmRequest != null &&
                            attempt.Host != null && !ct.IsCancellationRequested &&
                            Interlocked.Read(ref _renderGeneration) == gen &&
                            ReferenceEquals(_viewportHost, attempt.Host))
                        {
                            WarmViewportInBackground(attempt.Host, attempt.WarmRequest);
                        }
                    }
                }
                else
                {
                    SetViewportHostStatus(GreyCardViewportHost.CpuStatus(hostCpuReason!));
                    diagFramePath = ViewportDiagPaths.CpuFit;
                    diagLogCpuFrameReady = true;
                    if (ViewportDiagnostics.Enabled)
                    {
                        ViewportDiagnostics.RenderRequest(new RenderRequestInfo
                        {
                            Generation = (ulong)gen,
                            Path = diagFramePath,
                            Role = "fit",
                            Interactive = false,
                            SourceWidth = raw.Width,
                            SourceHeight = raw.Height,
                            ViewportWidth = fitVpW,
                            ViewportHeight = fitVpH,
                            Note = "cpu_gate"
                        });
                    }
                    frame = await _renderEngineSeam.RenderPreviewAsync(
                        seamImage, snapshot, baseLift, asShotK, asShotTint, request, ct)
                        .ConfigureAwait(false);
                }
                var rendered = frame.ToRenderedPhotoResult();
                sw.Stop();
                double diagReadyMs = 0;
                if (ViewportDiagnostics.Enabled)
                {
                    diagReadyMs = ViewportDiagnostics.NowMs();
                    if (diagLogCpuFrameReady)
                    {
                        ViewportDiagnostics.FrameReady(
                            (ulong)gen, diagFramePath, "fit",
                            rendered.Width, rendered.Height, rendered.BgraBytes.Length, "cpu",
                            interactive: false, renderMs: sw.Elapsed.TotalMilliseconds);
                    }
                }

                if (ct.IsCancellationRequested || Interlocked.Read(ref _renderGeneration) != gen ||
                    Volatile.Read(ref _viewportEpoch) != viewEpoch)
                {
                    frameHost?.ReleaseFrame(frame, interactive: false, ViewportHostRole.Fit);
                    return;
                }

                var histL = BuildHistogramPolygon(rendered.HistLuma);
                var histR = BuildHistogramPolygon(rendered.HistR);
                var histG = BuildHistogramPolygon(rendered.HistG);
                var histB = BuildHistogramPolygon(rendered.HistB);
                // The fit frame is what a zoom-out shows: keep it (and the
                // exact state it was drawn for) so leaving 100 % needs no
                // render. The key carries the whole edit, finish-only fields
                // included, and the display state that also changes the bitmap
                // (mask overlay, point colour, compare, before/after, crop).
                string? fitCacheKey = !compare
                    ? ViewportWarmPolicy.FitFrameKey(
                        photo.FilePath, snapshot, baseLift, fitVpW, fitVpH,
                        ViewportWarmPolicy.DisplayStateKey(
                            compare, overlayMaskId, visualizePointColor,
                            MaskOverlayStyleMode, IsBeforeAfterActive, IsCropMode))
                    : null;

                FrameApplyContext diagApply = default;
                if (ViewportDiagnostics.Enabled)
                {
                    diagApply = new FrameApplyContext(
                        (ulong)gen, diagFramePath, "fit", frame.Width, frame.Height, diagReadyMs,
                        false, hosted ? "gpu_host" : "cpu");
                }
                UiDispatch.PostFrame(() =>
                {
                    if (ct.IsCancellationRequested || Interlocked.Read(ref _renderGeneration) != gen ||
                        Volatile.Read(ref _viewportEpoch) != viewEpoch)
                    {
                        ViewportDiagnostics.MarkApplyDropped("stale_generation");
                        frameHost?.ReleaseFrame(frame, interactive: false, ViewportHostRole.Fit);
                        return;
                    }
                    _viewportPresentationGate.MarkPresented(viewEpoch, gen);

                    long diagBmpStart = ViewportDiagnostics.BeginBitmapWrite();
                    var wb = GetOrCreateSettleWriteableBitmap(rendered);
                    ViewportDiagnostics.EndBitmapWrite(diagBmpStart);

                    PreviewBitmap = wb;
                    RoiPreviewBitmap = null;
                    if (ViewportDiagnostics.Enabled)
                    {
                        ViewportDiagnostics.NoteApplyDisplay(CreateApplyDisplayInfo(
                            "fit", 0, 0, 0, 0, rendered.Width, rendered.Height));
                    }
                    if (fitCacheKey != null)
                    {
                        StoreFitFrame(wb, fitCacheKey, histL, histR, histG, histB);
                    }
                    if (IsBeforeAfterActive && BeforePreviewBitmap == null && !compare)
                    {
                        _ = EnsureBeforeBitmapAsync();
                    }
                    // Never shrink ReferencePixelWidth/Height back to low-res proxy dimensions while full-res is active:
                    // PreviewImage stretches cleanly across the canonical frame without zooming in/out mid-slider!
                    bool sameAspect = ReferencePixelWidth > 0 && ReferencePixelHeight > 0 &&
                        Math.Abs(((float)ReferencePixelWidth / ReferencePixelHeight) - ((float)rendered.Width / Math.Max(1, rendered.Height))) < 0.025f;
                    bool keepCanonicalFullResDims = IsFullResolutionPreview && !useFullRes && !IsCropMode && sameAspect && ReferencePixelWidth > rendered.Width;
                    if (!keepCanonicalFullResDims)
                    {
                        if (ReferencePixelWidth != rendered.Width) ReferencePixelWidth = rendered.Width;
                        if (ReferencePixelHeight != rendered.Height) ReferencePixelHeight = rendered.Height;
                        ImageDimensionsText = IsFullResolutionPreview
                            ? $"{rendered.Width}×{rendered.Height} px"
                            : $"{rendered.Width}×{rendered.Height} px (Proxy)";
                    }
                    OnPropertyChanged(nameof(CropDimensionsDisplay));
                    HistLumaPoints = histL;
                    HistRedPoints = histR;
                    HistGreenPoints = histG;
                    HistBluePoints = histB;
                    UpdateScopeSource(rendered);
                    frameHost?.ReleaseFrame(frame, interactive: false, ViewportHostRole.Fit);
                    RenderTimingText = compare
                        ? $"Original Reference • {sw.ElapsedMilliseconds} ms"
                        : hosted
                            ? $"{ActiveFilmName} • GPU viewport {sw.ElapsedMilliseconds} ms"
                            : $"{ActiveFilmName} • {sw.ElapsedMilliseconds} ms";
                }, diagApply);
            }
            catch (OperationCanceledException) { }
            catch (FileNotFoundException)
            {
                UiDispatch.Post(() =>
                {
                    IsLutSetupOpen = true;
                    StatusMessage = "Official GFX ETERNA 55 LUTs not installed.";
                });
            }
            catch (Exception ex)
            {
                UiDispatch.Post(() => StatusMessage = $"Render error: {ex.Message}");
            }
            finally
            {
                bool isStillCurrent;
                lock (_ctsLock)
                {
                    isStillCurrent = ReferenceEquals(_renderCts, renderCts);
                    if (isStillCurrent) _renderCts = null;
                }
                renderCts.Dispose();
                if (isStillCurrent)
                {
                    UiDispatch.Post(() => IsRendering = false);
                }
            }
        }

        private static Points BuildHistogramPolygon(int[] bins)
        {
            const double width = 240.0;
            const double height = 68.0;

            // Ignore extreme 0 and 255 clipping spikes for scaling so midtones stay readable
            int maxVal = 1;
            for (int i = 2; i < 254; i++)
            {
                if (bins[i] > maxVal) maxVal = bins[i];
            }
            // Fallback if image is purely black/white
            if (maxVal <= 1)
            {
                for (int i = 0; i < 256; i++)
                {
                    if (bins[i] > maxVal) maxVal = bins[i];
                }
            }

            var pts = new Points { new Point(0, height) };
            for (int i = 0; i < 256; i += 2)
            {
                double val = (bins[i] + bins[i + 1]) * 0.5;
                double norm = Math.Min(1.0, val / maxVal);
                double x = (i / 255.0) * width;
                double y = height - (norm * (height - 4));
                pts.Add(new Point(x, y));
            }
            pts.Add(new Point(width, height));
            return pts;
        }

        #endregion

        #region Commands

        private async Task ExecuteOpenFilesAsync()
        {
            var files = await _dialogService.ShowOpenFileDialogAsync(
                OwnerWindowResolver?.Invoke(),
                "Open RAW Photos for Editing",
                allowMultiple: true);
            if (files.Count > 0)
            {
                OpenPaths(files, selectFirst: true);
            }
        }

        private async Task ExecuteOpenFolderAsync()
        {
            var files = await _dialogService.ShowOpenFolderFilesDialogAsync(
                OwnerWindowResolver?.Invoke(),
                "Open RAW Folder",
                SupportedRawExtensions);
            if (files.Count > 0)
            {
                OpenPaths(files, selectFirst: true);
            }
        }

        private void ExecuteRemovePhoto(EditorPhotoItem? item)
        {
            if (item == null || !Photos.Contains(item)) return;
            bool wasSelected = ReferenceEquals(SelectedPhoto, item);
            if (ReferenceEquals(_selectionAnchor, item))
            {
                _selectionAnchor = null;
            }
            int idx = Photos.IndexOf(item);
            Photos.Remove(item);
            item.Dispose();

            OnPropertyChanged(nameof(HasPhotos));
            OnPropertyChanged(nameof(IsFilmstripContentVisible));
            OnPropertyChanged(nameof(IsFilmstripBarVisible));
            OnPropertyChanged(nameof(HasMultiplePhotos));
            NotifyCommandStates();

            if (wasSelected)
            {
                if (Photos.Count > 0)
                {
                    var remainingSelected = Photos.FirstOrDefault(p => p.IsSelected);
                    if (remainingSelected != null)
                    {
                        _preserveMultiSelectionOnPrimaryChange = true;
                        try
                        {
                            SelectedPhoto = remainingSelected;
                        }
                        finally
                        {
                            _preserveMultiSelectionOnPrimaryChange = false;
                        }
                        _selectionAnchor ??= remainingSelected;
                    }
                    else
                    {
                        SelectedPhoto = Photos[Math.Min(idx, Photos.Count - 1)];
                    }
                }
                else
                {
                    SelectedPhoto = null;
                }
            }
            NotifySelectionPropertiesChanged();
        }

        private void ExecuteAutoExposure()
        {
            if (_activeDecodedRaw == null || SelectedPhoto == null) return;
            RecordUndoBeforeMutation(nameof(ExecuteAutoExposure), discrete: true);
            float autoEv = RenderSupport.EstimateAutoExposureEv(_activeDecodedRaw, SelectedPhoto.BaseLiftEv);
            using (SuppressRender())
            {
                SelectedPhoto.EditParameters.ExposureEv = Math.Clamp(autoEv, -5f, 5f);
                OnPropertyChanged(nameof(ExposureEv));
            }
            ScheduleRender();
            StatusMessage = $"Auto exposure set to {autoEv:+0.00;-0.00;0.00} EV for F-Log2 middle gray.";
        }

        private void ExecuteResetWb()
        {
            if (SelectedPhoto == null) return;
            RecordUndoBeforeMutation(nameof(ExecuteResetWb), discrete: true);
            using (SuppressRender())
            {
                SelectedPhoto.EditParameters.WhiteBalance = WhiteBalancePreset.AsShot;
                SelectedPhoto.EditParameters.TemperatureKelvin = SelectedPhoto.AsShotKelvin;
                SelectedPhoto.EditParameters.Tint = SelectedPhoto.AsShotTint;
                SelectedPhoto.EditParameters.WbShiftRed = 0;
                SelectedPhoto.EditParameters.WbShiftBlue = 0;
                OnPropertyChanged(nameof(WhiteBalance));
                OnPropertyChanged(nameof(TemperatureKelvin));
                OnPropertyChanged(nameof(Tint));
                OnPropertyChanged(nameof(WbShiftRed));
                OnPropertyChanged(nameof(WbShiftBlue));
            }
            ScheduleRender(immediate: true);
        }

        private void ExecuteRemoveContextPhotos(EditorPhotoItem? item)
        {
            if (HasMultiSelection && (item == null || item.IsSelected))
            {
                foreach (var selected in SelectedPhotos.ToList())
                {
                    ExecuteRemovePhoto(selected);
                }
                return;
            }
            ExecuteRemovePhoto(item ?? SelectedPhoto);
        }

        private void ExecuteResetPhotosEdits(EditorPhotoItem? item)
        {
            var targets = (HasMultiSelection && (item == null || item.IsSelected))
                ? SelectedPhotos.ToList()
                : ((item ?? SelectedPhoto) is { } single ? new List<EditorPhotoItem> { single } : new List<EditorPhotoItem>());

            if (targets.Count == 0) return;

            bool touchedActive = false;
            var defaultProfile = AreLutsInstalled ? FilmProfileId.Provia : FilmProfileId.Neutral;
            foreach (var target in targets)
            {
                if (ReferenceEquals(target, SelectedPhoto))
                {
                    RecordUndoBeforeMutation(nameof(ExecuteResetAll), discrete: true);
                    using (SuppressRender())
                    {
                        target.EditParameters.ResetAdjustments(target.AsShotKelvin, target.AsShotTint);
                        target.EditParameters.FilmProfile = defaultProfile;
                        RaiseAllEditBindings();
                    }
                    touchedActive = true;
                }
                else
                {
                    target.UndoHistory.Push(target.EditParameters.Clone());
                    target.RedoHistory.Clear();
                    target.EditParameters.ResetAdjustments(target.AsShotKelvin, target.AsShotTint);
                    target.EditParameters.FilmProfile = defaultProfile;
                }
                _catalogService.UpsertEntry(target.FilePath, target.EditParameters);
            }

            if (touchedActive)
            {
                IsComparingOriginal = false;
                ScheduleRender(immediate: false, skipDebounce: true);
            }
            StatusMessage = targets.Count > 1
                ? $"Reset adjustments on {targets.Count} selected photos."
                : "All adjustments reset.";
        }

        private void ExecuteResetAll()
        {
            if (SelectedPhoto == null) return;
            RecordUndoBeforeMutation(nameof(ExecuteResetAll), discrete: true);
            using (SuppressRender())
            {
                ClearActivePresetState();
                SelectedPhoto.EditParameters.ResetAdjustments(SelectedPhoto.AsShotKelvin, SelectedPhoto.AsShotTint);
                SelectedPhoto.EditParameters.FilmProfile = AreLutsInstalled ? FilmProfileId.Provia : FilmProfileId.Neutral;
                RaiseAllEditBindings();
            }
            IsComparingOriginal = false;
            ScheduleRender(immediate: false, skipDebounce: true);
            StatusMessage = "All adjustments reset.";
        }

        private void ExecuteUndo()
        {
            if (SelectedPhoto == null || SelectedPhoto.UndoHistory.Count == 0) return;

            var previous = SelectedPhoto.UndoHistory.Pop();
            SelectedPhoto.RedoHistory.Push(SelectedPhoto.EditParameters.Clone());
            _lastUndoGroupKey = null;

            using (SuppressRender())
            {
                SelectedPhoto.EditParameters = previous;
                if (!AreLutsInstalled && FilmOptions.FirstOrDefault(o => o.Id == previous.FilmProfile)?.RequiresOfficialLut == true)
                {
                    SelectedPhoto.EditParameters.FilmProfile = FilmProfileId.FLog2Flat;
                }
                RaiseAllEditBindings();
            }

            ClearComparingOriginal();

            OnPropertyChanged(nameof(CanUndo));
            OnPropertyChanged(nameof(CanRedo));
            NotifyCommandStates();
            ScheduleRender(immediate: false, skipDebounce: true);
            StatusMessage = "Undid last change.";
        }

        private void ExecuteRedo()
        {
            if (SelectedPhoto == null || SelectedPhoto.RedoHistory.Count == 0) return;

            var next = SelectedPhoto.RedoHistory.Pop();
            SelectedPhoto.UndoHistory.Push(SelectedPhoto.EditParameters.Clone());
            _lastUndoGroupKey = null;

            using (SuppressRender())
            {
                SelectedPhoto.EditParameters = next;
                if (!AreLutsInstalled && FilmOptions.FirstOrDefault(o => o.Id == next.FilmProfile)?.RequiresOfficialLut == true)
                {
                    SelectedPhoto.EditParameters.FilmProfile = FilmProfileId.FLog2Flat;
                }
                RaiseAllEditBindings();
            }

            ClearComparingOriginal();

            OnPropertyChanged(nameof(CanUndo));
            OnPropertyChanged(nameof(CanRedo));
            NotifyCommandStates();
            ScheduleRender(immediate: false, skipDebounce: true);
            StatusMessage = "Redid change.";
        }

        private async Task ExecuteCopyRecipeAsync()
        {
            if (SelectedPhoto == null) return;
            try
            {
                _copiedMask = null;
                _copiedRecipe = SelectedPhoto.EditParameters.Clone();
                var topLevel = OwnerWindowResolver?.Invoke() is Avalonia.Controls.TopLevel tl ? tl : null;
                if (topLevel?.Clipboard != null)
                {
                    string json = JsonSerializer.Serialize(_copiedRecipe, RecipeJsonOptions);
                    await topLevel.Clipboard.SetTextAsync(json);
                }
                StatusMessage = "Edit recipe copied.";
            }
            catch (Exception ex)
            {
                StatusMessage = $"Could not copy recipe: {ex.Message}";
            }
        }

        private async Task ExecutePasteRecipeAsync()
        {
            if (SelectedPhoto == null) return;
            try
            {
                RawEditParameters? parsed = null;
                string? clipboardText = null;
                if (_copiedMask == null)
                {
                    var topLevel = OwnerWindowResolver?.Invoke() is Avalonia.Controls.TopLevel tl ? tl : null;
                    if (topLevel?.Clipboard != null)
                    {
                        clipboardText = await topLevel.Clipboard.TryGetTextAsync();
                        if (!string.IsNullOrWhiteSpace(clipboardText))
                        {
                            string trimmed = clipboardText.TrimStart();
                            if (trimmed.StartsWith("{", StringComparison.Ordinal))
                            {
                                try
                                {
                                    parsed = JsonSerializer.Deserialize<RawEditParameters>(trimmed, RecipeJsonOptions);
                                }
                                catch (JsonException)
                                {
                                    parsed = null;
                                }
                            }

                            if (parsed == null && TryApplyPlainTextRecipe(clipboardText))
                            {
                                return;
                            }
                        }
                    }
                }

                parsed ??= _copiedRecipe?.Clone();
                if (parsed == null)
                {
                    StatusMessage = !string.IsNullOrWhiteSpace(clipboardText)
                        ? "Clipboard text did not match a valid Fujify JSON or Fujifilm text recipe."
                        : "Clipboard is empty and no copied recipe is available.";
                    return;
                }

                var targets = HasMultiSelection
                    ? Photos.Where(p => p.IsSelected).ToList()
                    : new List<EditorPhotoItem> { SelectedPhoto };

                RecordUndoBeforeMutation(nameof(ExecutePasteRecipeAsync), discrete: true);
                using (SuppressRender())
                {
                    foreach (var target in targets)
                    {
                        if (!ReferenceEquals(target, SelectedPhoto))
                        {
                            target.UndoHistory.Push(target.EditParameters.Clone());
                            target.RedoHistory.Clear();
                        }
                        if (_copiedMask != null)
                        {
                            CopySettingsMask.ApplySelectedGroups(
                                parsed, target.EditParameters, _copiedMask,
                                target.AsShotKelvin, target.AsShotTint);
                        }
                        else if (ReferenceEquals(target, SelectedPhoto))
                        {
                            target.EditParameters = parsed;
                        }
                        else
                        {
                            target.EditParameters = parsed.Clone();
                        }
                        if (!AreLutsInstalled && FilmOptions.FirstOrDefault(o => o.Id == parsed.FilmProfile)?.RequiresOfficialLut == true)
                        {
                            target.EditParameters.FilmProfile = FilmProfileId.FLog2Flat;
                        }
                        _catalogService.UpsertEntry(target.FilePath, target.EditParameters);
                    }
                    RaiseAllEditBindings();
                }
                ScheduleRender(immediate: true);
                StatusMessage = targets.Count > 1
                    ? $"Edit recipe pasted to {targets.Count} selected photos."
                    : "Edit recipe pasted.";
            }
            catch (Exception ex)
            {
                StatusMessage = $"Invalid recipe in clipboard: {ex.Message}";
            }
        }

        public bool TryApplyPlainTextRecipe(string recipeText, bool saveAsPreset = false, string? explicitName = null)
        {
            if (SelectedPhoto == null || string.IsNullOrWhiteSpace(recipeText)) return false;

            var parsed = FujifilmRecipeParser.Parse(recipeText, SelectedPhoto.EditParameters);
            if (!parsed.Success || parsed.SettingsAppliedCount == 0) return false;

            var targets = HasMultiSelection
                ? Photos.Where(p => p.IsSelected).ToList()
                : new List<EditorPhotoItem> { SelectedPhoto };

            RecordUndoBeforeMutation(nameof(TryApplyPlainTextRecipe), discrete: true);
            using (SuppressRender())
            {
                foreach (var target in targets)
                {
                    if (!ReferenceEquals(target, SelectedPhoto))
                    {
                        target.UndoHistory.Push(target.EditParameters.Clone());
                        target.RedoHistory.Clear();
                    }

                    var cloned = ReferenceEquals(target, SelectedPhoto)
                        ? parsed.Parameters
                        : FujifilmRecipeParser.Parse(recipeText, target.EditParameters).Parameters;

                    if (cloned.WhiteBalance == WhiteBalancePreset.AsShot)
                    {
                        cloned.TemperatureKelvin = target.AsShotKelvin;
                        cloned.Tint = target.AsShotTint;
                    }
                    if (!AreLutsInstalled && FilmOptions.FirstOrDefault(o => o.Id == cloned.FilmProfile)?.RequiresOfficialLut == true)
                    {
                        cloned.FilmProfile = FilmProfileId.FLog2Flat;
                    }

                    target.EditParameters = cloned;
                    _catalogService.UpsertEntry(target.FilePath, target.EditParameters);
                }

                if (saveAsPreset)
                {
                    var filmOpt = FilmOptions.FirstOrDefault(o => o.Id == SelectedPhoto.EditParameters.FilmProfile);
                    string presetName = !string.IsNullOrWhiteSpace(explicitName)
                        ? explicitName.Trim()
                        : !string.IsNullOrWhiteSpace(parsed.DetectedTitle)
                            ? parsed.DetectedTitle
                            : $"{filmOpt?.DisplayName ?? ActiveFilmName} #{SavedRecipes.Count + 1}";

                    var preset = new SavedFilmRecipe
                    {
                        Id = Guid.NewGuid().ToString("N"),
                        Name = presetName,
                        FilmTag = filmOpt?.ShortTag ?? "LUT",
                        SourceFormat = "FujifyRecipe",
                        Parameters = SelectedPhoto.EditParameters.Clone()
                    };
                    var item = new SavedFilmRecipeItem(preset, filmOpt?.DisplayName ?? ActiveFilmName);
                    foreach (var existing in SavedRecipes) existing.IsActive = false;
                    item.IsActive = true;
                    SavedRecipes.Insert(0, item);
                    PersistSavedRecipes();
                    IsRecipesSectionExpanded = true;
                    RefreshModeFilteredSavedCollections();
                }
                else
                {
                    foreach (var existing in SavedRecipes) existing.IsActive = false;
                }

                RaiseAllEditBindings();
            }
            ClearComparingOriginal();
            ScheduleRender(immediate: true);

            string countSuffix = targets.Count > 1 ? $" to {targets.Count} photos" : string.Empty;
            string savedSuffix = saveAsPreset ? " & saved recipe" : string.Empty;
            StatusMessage = $"Imported {parsed.SettingsAppliedCount} Fujifilm recipe setting(s){countSuffix}{savedSuffix}.";
            return true;
        }

        private async Task ExecuteOpenImportTextRecipeModalAsync()
        {
            IsSaveRecipePromptOpen = false;
            ImportRecipeName = string.Empty;
            ImportRecipeText = string.Empty;

            try
            {
                var topLevel = OwnerWindowResolver?.Invoke() is Avalonia.Controls.TopLevel tl ? tl : null;
                if (topLevel?.Clipboard != null)
                {
                    string? clip = await topLevel.Clipboard.TryGetTextAsync();
                    if (!string.IsNullOrWhiteSpace(clip) && !clip.TrimStart().StartsWith("{", StringComparison.Ordinal))
                    {
                        var probe = FujifilmRecipeParser.Parse(clip);
                        if (probe.Success && probe.SettingsAppliedCount > 0)
                        {
                            ImportRecipeText = clip.Trim();
                            if (!string.IsNullOrWhiteSpace(probe.DetectedTitle))
                            {
                                ImportRecipeName = probe.DetectedTitle;
                            }
                        }
                    }
                }
            }
            catch
            {
                // Clipboard read may fail in headless environments
            }

            UpdateImportRecipePreview();
            IsImportTextRecipeModalOpen = true;
        }

        private async Task ExecutePasteClipboardIntoImportTextAsync()
        {
            try
            {
                var topLevel = OwnerWindowResolver?.Invoke() is Avalonia.Controls.TopLevel tl ? tl : null;
                if (topLevel?.Clipboard != null)
                {
                    string? clip = await topLevel.Clipboard.TryGetTextAsync();
                    if (!string.IsNullOrWhiteSpace(clip))
                    {
                        ImportRecipeText = clip.Trim();
                        if (string.IsNullOrWhiteSpace(ImportRecipeName) && !string.IsNullOrWhiteSpace(_latestImportPreview?.DetectedTitle))
                        {
                            ImportRecipeName = _latestImportPreview.DetectedTitle;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                StatusMessage = $"Could not read clipboard: {ex.Message}";
            }
        }

        private void ExecuteApplyImportedTextRecipe(bool saveAsPreset)
        {
            if (SelectedPhoto != null)
            {
                if (TryApplyPlainTextRecipe(ImportRecipeText, saveAsPreset, ImportRecipeName))
                {
                    IsImportTextRecipeModalOpen = false;
                }
                else
                {
                    StatusMessage = "Could not detect any Fujifilm recipe parameters in text.";
                }
                return;
            }

            if (saveAsPreset)
            {
                var parsed = FujifilmRecipeParser.Parse(ImportRecipeText);
                if (!parsed.Success || parsed.SettingsAppliedCount == 0)
                {
                    StatusMessage = "Could not detect any Fujifilm recipe parameters in text.";
                    return;
                }

                var filmOpt = FilmOptions.FirstOrDefault(o => o.Id == parsed.Parameters.FilmProfile);
                string presetName = !string.IsNullOrWhiteSpace(ImportRecipeName)
                    ? ImportRecipeName.Trim()
                    : !string.IsNullOrWhiteSpace(parsed.DetectedTitle)
                        ? parsed.DetectedTitle
                        : $"{filmOpt?.DisplayName ?? parsed.Parameters.FilmProfile.ToString()} #{FilmRecipesList.Count + 1}";

                var recipe = new SavedFilmRecipe
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Name = presetName,
                    FilmTag = filmOpt?.ShortTag ?? "LUT",
                    SourceFormat = "FujifyRecipe",
                    Parameters = parsed.Parameters.Clone()
                };
                SavedRecipes.Insert(0, new SavedFilmRecipeItem(recipe, filmOpt?.DisplayName ?? parsed.Parameters.FilmProfile.ToString()));
                PersistSavedRecipes();
                RefreshModeFilteredSavedCollections();
                IsRecipesSectionExpanded = true;
                IsImportTextRecipeModalOpen = false;
                StatusMessage = $"Saved Fujifilm recipe '{presetName}'.";
            }
        }

        private void UpdateImportRecipePreview()
        {
            if (string.IsNullOrWhiteSpace(ImportRecipeText))
            {
                _latestImportPreview = null;
                ImportRecipeParseSummary = "Paste a Fujifilm recipe above to preview detected parameters.";
                ImportRecipeWarningsText = string.Empty;
                CanApplyImportedTextRecipe = false;
                return;
            }

            var parsed = FujifilmRecipeParser.Parse(ImportRecipeText, SelectedPhoto?.EditParameters);
            _latestImportPreview = parsed;
            CanApplyImportedTextRecipe = parsed.Success && parsed.SettingsAppliedCount > 0;

            if (!parsed.Success || parsed.SettingsAppliedCount == 0)
            {
                ImportRecipeParseSummary = "No Fujifilm parameters recognized yet. Include lines like \"Film Simulation: Reala Ace\" or \"Highlight: -1\".";
                ImportRecipeWarningsText = string.Empty;
                return;
            }

            var parts = parsed.MatchedFields
                .Where(f => f.FieldKey != RecipeFieldKey.CameraMetadata)
                .Select(f => $"{f.CanonicalName}: {f.ParsedSummary}")
                .ToList();

            ImportRecipeParseSummary = $"{parsed.SettingsAppliedCount} setting(s) detected — " + string.Join(" · ", parts);

            var notes = new List<string>();
            int fuzzyCount = parsed.MatchedFields.Count(f => f.WasFuzzyMatched);
            if (fuzzyCount > 0)
            {
                notes.Add($"Auto-corrected {fuzzyCount} typo(s).");
            }
            notes.AddRange(parsed.Warnings);
            if (parsed.UnrecognizedLines.Count > 0)
            {
                notes.Add($"Ignored: {string.Join(", ", parsed.UnrecognizedLines.Take(3))}");
            }
            ImportRecipeWarningsText = string.Join(" ", notes);
        }

        private void LoadSavedRecipesFromSettings()
        {
            SavedRecipes.Clear();
            var list = _settingsService?.Settings.SavedRecipes;
            if (list != null)
            {
                foreach (var r in list)
                {
                    string filmName = FilmOptions.FirstOrDefault(o => o.Id == r.Parameters.FilmProfile)?.DisplayName
                        ?? r.Parameters.FilmProfile.ToString();
                    SavedRecipes.Add(new SavedFilmRecipeItem(r, filmName));
                }
            }
            SeedFilmStockPresets();
            RefreshModeFilteredSavedCollections();
        }

        /// <summary>
        /// Area 2: inserts the built-in film-stock presets once per settings
        /// file. The marker keeps a later launch from re-adding a preset the
        /// user deleted, and an Id already in the list is never duplicated.
        /// </summary>
        private void SeedFilmStockPresets()
        {
            if (_settingsService == null || _settingsService.Settings.FilmPresetsSeeded) return;

            var existing = new HashSet<string>(
                SavedRecipes.Select(r => r.Model.Id), StringComparer.Ordinal);
            foreach (SavedFilmRecipe preset in FilmStockPresets.Create())
            {
                if (!existing.Add(preset.Id)) continue;
                string filmName = FilmOptions.FirstOrDefault(o => o.Id == preset.Parameters.FilmProfile)?.DisplayName
                    ?? preset.Parameters.FilmProfile.ToString();
                SavedRecipes.Add(new SavedFilmRecipeItem(preset, filmName));
            }

            _settingsService.Settings.FilmPresetsSeeded = true;
            PersistSavedRecipes();
        }

        private void RefreshModeFilteredSavedCollections()
        {
            FilmRecipesList.Clear();
            EditorPresetsList.Clear();
            foreach (var r in SavedRecipes)
            {
                if (IsEditorPresetSource(r.Model.SourceFormat))
                {
                    EditorPresetsList.Add(r);
                }
                else
                {
                    FilmRecipesList.Add(r);
                }
            }
            OnPropertyChanged(nameof(HasSavedRecipes));
            OnPropertyChanged(nameof(SavedRecipesCountText));
            OnPropertyChanged(nameof(HasFilmRecipes));
            OnPropertyChanged(nameof(FilmRecipesCountText));
            OnPropertyChanged(nameof(HasEditorPresets));
            OnPropertyChanged(nameof(EditorPresetsCountText));
            OnPropertyChanged(nameof(HasActiveEditorPreset));
        }

        private void PersistSavedRecipes()
        {
            if (_settingsService == null) return;
            _settingsService.Settings.SavedRecipes = SavedRecipes.Select(x => x.Model).ToList();
            _settingsService.Save();
        }

        private void ExecuteToggleSaveRecipePrompt()
        {
            if (SelectedPhoto == null) return;
            if (!IsSaveRecipePromptOpen)
            {
                string defaultPrefix = IsFullEditorMode ? $"{ActiveFilmName} Preset" : $"{ActiveFilmName} Look";
                int existingCount = IsFullEditorMode ? EditorPresetsList.Count : FilmRecipesList.Count;
                string suggested = SavedRecipes.Any(r => string.Equals(r.Name, defaultPrefix, StringComparison.OrdinalIgnoreCase))
                    ? $"{defaultPrefix} #{existingCount + 1}"
                    : defaultPrefix;
                NewRecipeName = suggested;
                IsRecipesSectionExpanded = true;
                IsSaveRecipePromptOpen = true;
            }
            else
            {
                IsSaveRecipePromptOpen = false;
            }
        }

        private void ExecuteConfirmSaveRecipe()
        {
            if (SelectedPhoto == null) return;
            bool isFullMode = IsFullEditorMode;
            int countForMode = isFullMode ? EditorPresetsList.Count : FilmRecipesList.Count;
            string fallbackBase = isFullMode ? "Preset" : ActiveFilmName;
            string name = string.IsNullOrWhiteSpace(NewRecipeName)
                ? $"{fallbackBase} #{countForMode + 1}"
                : NewRecipeName.Trim();

            var filmOpt = FilmOptions.FirstOrDefault(o => o.Id == SelectedPhoto.EditParameters.FilmProfile);
            var preset = new SavedFilmRecipe
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = name,
                FilmTag = isFullMode ? "PRE" : (filmOpt?.ShortTag ?? "LUT"),
                SourceFormat = isFullMode ? "FujifyPreset" : "FujifyRecipe",
                GroupName = isFullMode ? "Custom Presets" : string.Empty,
                Parameters = SelectedPhoto.EditParameters.Clone()
            };

            var item = new SavedFilmRecipeItem(preset, filmOpt?.DisplayName ?? ActiveFilmName);
            foreach (var existing in SavedRecipes) existing.IsActive = false;
            item.IsActive = true;

            SavedRecipes.Insert(0, item);
            PersistSavedRecipes();
            IsSaveRecipePromptOpen = false;
            IsRecipesSectionExpanded = true;
            NewRecipeName = string.Empty;
            RefreshModeFilteredSavedCollections();
            StatusMessage = isFullMode ? $"Saved preset '{name}'." : $"Saved recipe '{name}'.";
        }

        private void ExecuteApplySavedRecipe(SavedFilmRecipeItem? item)
        {
            if (item == null || SelectedPhoto == null) return;

            var targets = HasMultiSelection
                ? Photos.Where(p => p.IsSelected).ToList()
                : new List<EditorPhotoItem> { SelectedPhoto };

            RecordUndoBeforeMutation(nameof(ExecuteApplySavedRecipe), discrete: true);
            using (SuppressRender())
            {
                _activePresetBaselines.Clear();

                foreach (var target in targets)
                {
                    if (!ReferenceEquals(target, SelectedPhoto))
                    {
                        target.UndoHistory.Push(target.EditParameters.Clone());
                        target.RedoHistory.Clear();
                    }

                    _activePresetBaselines[target] = target.EditParameters.Clone();
                    target.EditParameters = LightroomPresetImporter.ApplyRecipeWithAmount(
                        item.Model,
                        _activePresetBaselines[target],
                        100f,
                        target.AsShotKelvin,
                        target.AsShotTint,
                        AreLutsInstalled);
                    _catalogService.UpsertEntry(target.FilePath, target.EditParameters);
                }

                foreach (var r in SavedRecipes) r.IsActive = ReferenceEquals(r, item);
                _suppressPresetAmountApply = true;
                _activePresetAmount = 100.0;
                OnPropertyChanged(nameof(ActivePresetAmount));
                _suppressPresetAmountApply = false;
                ActiveSavedRecipe = item;

                RaiseAllEditBindings();
            }
            ClearComparingOriginal();
            ScheduleRender(immediate: false, skipDebounce: true);
            StatusMessage = targets.Count > 1
                ? $"Applied preset '{item.Name}' to {targets.Count} photos."
                : $"Applied preset '{item.Name}'.";
        }

        private void ApplyActivePresetAmount(double amountPercent)
        {
            if (_activeSavedRecipe == null || SelectedPhoto == null || _activePresetBaselines.Count == 0) return;

            RecordUndoBeforeMutation(nameof(ActivePresetAmount), discrete: false);
            using (SuppressRender())
            {
                foreach (var kv in _activePresetBaselines)
                {
                    var target = kv.Key;
                    var baseline = kv.Value;
                    target.EditParameters = LightroomPresetImporter.ApplyRecipeWithAmount(
                        _activeSavedRecipe.Model,
                        baseline,
                        (float)amountPercent,
                        target.AsShotKelvin,
                        target.AsShotTint,
                        AreLutsInstalled);
                    _catalogService.UpsertEntry(target.FilePath, target.EditParameters);
                }

                RaiseAllEditBindings();
            }
            ScheduleRender();
        }

        private async Task ExecuteImportLightroomPresetsAsync()
        {
            var owner = OwnerWindowResolver?.Invoke();
            var files = await _dialogService.ShowOpenPresetFilesDialogAsync(
                owner,
                "Import Lightroom Presets (.xmp, .lrtemplate, .zip)");
            if (files.Count == 0) return;

            int count = ImportLightroomPresetFiles(files);
            if (count == 0)
            {
                StatusMessage = "No valid .xmp or .lrtemplate presets found in the selected files.";
            }
        }

        public int ImportLightroomPresetFiles(IEnumerable<string> paths)
        {
            var results = LightroomPresetImporter.ImportFromFiles(paths);
            int added = 0;
            SavedFilmRecipeItem? firstImported = null;
            var warnings = new List<string>();

            foreach (var res in results)
            {
                warnings.AddRange(res.Warnings);
                if (!res.Success || res.Recipe == null) continue;

                string filmName = FilmOptions.FirstOrDefault(o => o.Id == res.Recipe.Parameters.FilmProfile)?.DisplayName
                    ?? res.Recipe.Parameters.FilmProfile.ToString();
                var item = new SavedFilmRecipeItem(res.Recipe, filmName);
                SavedRecipes.Insert(0, item);
                firstImported ??= item;
                added++;
            }

            if (added > 0)
            {
                PersistSavedRecipes();
                IsRecipesSectionExpanded = true;
                RefreshModeFilteredSavedCollections();
                if (SelectedPhoto != null && firstImported != null)
                {
                    ExecuteApplySavedRecipe(firstImported);
                }
                string warnSuffix = warnings.Count > 0 ? $" ({warnings[0]})" : string.Empty;
                StatusMessage = added == 1
                    ? $"Imported Lightroom preset '{firstImported!.Name}'.{warnSuffix}"
                    : $"Imported {added} Lightroom presets.{warnSuffix}";
            }
            else if (warnings.Count > 0)
            {
                StatusMessage = warnings[0];
            }

            return added;
        }

        private void ExecuteDeleteSavedRecipe(SavedFilmRecipeItem? item)
        {
            if (item == null || !SavedRecipes.Contains(item)) return;
            if (ReferenceEquals(ActiveSavedRecipe, item))
            {
                ClearActivePresetState();
            }
            SavedRecipes.Remove(item);
            PersistSavedRecipes();
            RefreshModeFilteredSavedCollections();
            StatusMessage = $"Deleted '{item.Name}'.";
        }

        private async Task ExecuteInstallLutZipAsync()
        {
            var owner = OwnerWindowResolver?.Invoke();
            string? zipPath = await _dialogService.ShowOpenArchiveDialogAsync(
                owner,
                "Select GFX ETERNA 55 v1.10 LUT Archive (.zip)");
            if (!string.IsNullOrWhiteSpace(zipPath))
            {
                await InstallLutsFromSourceAsync(zipPath, owner);
            }
        }

        private async Task ExecuteInstallLutFolderAsync()
        {
            var owner = OwnerWindowResolver?.Invoke();
            string? folder = await _dialogService.ShowFolderBrowserDialogAsync(
                owner,
                "Select Extracted GFX ETERNA 55 LUT Folder");
            if (!string.IsNullOrWhiteSpace(folder))
            {
                await InstallLutsFromSourceAsync(folder, owner);
            }
        }

        private async Task ExecuteImportCustomLutAsync()
        {
            var owner = OwnerWindowResolver?.Invoke();
            var files = await _dialogService.ShowOpenCustomLutFilesDialogAsync(
                owner,
                "Import Custom 3D LUT (.cube)");
            if (files.Count == 0) return;

            try
            {
                var imported = await _lutService.ImportCustomLutFilesAsync(files);
                RebuildCustomLutOptions();
                if (imported.Count > 0 && SelectedPhoto != null)
                {
                    SelectFilmProfile(FilmProfileId.CustomLut, imported[0].Id);
                }
                MainViewModel.Instance?.Preferences.RefreshCustomLuts();
                MainViewModel.Instance?.Camera.RefreshLutOptions();
                StatusMessage = imported.Count == 1
                    ? $"Imported custom LUT '{imported[0].DisplayName}'"
                    : $"Imported {imported.Count} custom LUTs";
            }
            catch (Exception ex)
            {
                StatusMessage = $"LUT import failed: {ex.Message}";
                await _dialogService.ShowMessageAsync(owner, "Custom LUT Import Failed", ex.Message, isSuccess: false);
            }
        }

        private async Task InstallLutsFromSourceAsync(string sourcePath, Avalonia.Controls.Window? owner)
        {
            try
            {
                StatusMessage = "Verifying SHA-256 and installing official Fujifilm LUTs...";
                string installedDir = await _lutService.InstallFromZipOrFolderAsync(sourcePath);
                RefreshLutStatus();
                if (SelectedPhoto != null && SelectedPhoto.EditParameters.FilmProfile == FilmProfileId.FLog2Flat)
                {
                    SelectFilmProfile(FilmProfileId.Provia);
                }
                else
                {
                    ScheduleRender(immediate: true, saveToCatalog: false);
                }
                IsLutSetupOpen = false;
                StatusMessage = $"10 official GFX ETERNA 55 LUTs installed in {installedDir}";
            }
            catch (Exception ex)
            {
                StatusMessage = $"LUT install failed: {ex.Message}";
                await _dialogService.ShowMessageAsync(owner, "LUT Installation Failed", ex.Message, isSuccess: false);
            }
        }

        private void NotifyCommandStates()
        {
            (AutoExposureCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (ResetWbCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (ResetAllCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (UndoCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (RedoCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (ResetCurveCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (UseMatchedLensProfileCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (ToggleCompareCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (CopyRecipeCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
            (PasteRecipeCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
            (ToggleSaveRecipePromptCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (ConfirmSaveRecipeCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (OpenImportTextRecipeModalCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
            (ApplyImportedTextRecipeCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (SaveAndApplyImportedTextRecipeCommand as RelayCommand)?.NotifyCanExecuteChanged();
            NotifyExportCommandStates();
            (ToggleCropModeCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (SetCropAspectPresetCommand as RelayCommand<string>)?.NotifyCanExecuteChanged();
            (FlipCropAspectCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (RotateLeftCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (RotateRightCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (ResetCropCommand as RelayCommand)?.NotifyCanExecuteChanged();
            NotifyMaskCommandStates();
            NotifyColorAndDetailCommandStates();
            NotifyGeometryAndViewCommandStates();
            NotifyRetouchAndBlurCommandStates();
            NotifySelectionPropertiesChanged();
        }

        #endregion
    }
}

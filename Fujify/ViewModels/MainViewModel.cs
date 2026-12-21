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
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using Fujify.Common;
using Fujify.Localization;
using Fujify.Models;
using Fujify.Services;
using Fujify.Services.Camera;
using Fujify.Views;

namespace Fujify.ViewModels
{
    public class MainViewModel : ViewModelBase, IAsyncDisposable
    {
        private readonly IRawConverterService _rawConverterService;
        private readonly IRafConverterService _rafConverterService;
        private readonly IMetadataService _metadataService;
        private readonly IThumbnailService _thumbnailService;
        private readonly IDialogService _dialogService;
        private readonly ISettingsService _settingsService;
        private readonly ILicenseService _licenseService;
        private readonly IUpdateService _updateService;
        private readonly IAdService _adService;
        private readonly IFileIntegrityService _fileIntegrityService;
        private readonly EventHandler<LicenseStatus> _licenseChangedHandler;
        private readonly EventHandler<LicenseStatus> _anyLicenseChangedHandler;
        private readonly EventHandler _languageChangedHandler;
        private bool _eventsAttached;
        private readonly object _disposeLock = new();
        private Task? _disposeTask;

        public bool IsPro => _licenseService.IsPro;
        public ILicenseService LicenseService => _licenseService;
        public ISettingsService SettingsService => _settingsService;

        private readonly HashSet<string> _supportedFormats = new(StringComparer.OrdinalIgnoreCase)
        {
            ".dng", ".cr2", ".cr3", ".crw", ".erf", ".raf", ".3fr", ".kdc", ".dcs", ".dcr", ".iiq", ".mos",
            ".mef", ".mrw", ".nef", ".nrw", ".orf", ".rw2", ".pef", ".srw", ".arw", ".srf", ".sr2"
        };

        private readonly SemaphoreSlim _importSemaphore = new(1, 1);
        private CancellationTokenSource? _processingCts;
        private string? _outputFolderPath;
        private bool _createBackup = true;
        private bool _isProcessing;
        private bool _isLoading;
        private bool _isProgressVisible;
        private double _progressValue;
        private bool _isStopping;
        public bool SuppressBackupConfirmation { get; set; }

        public Window? OwnerWindow { get; set; }

        public ObservableCollection<FileItem> Files { get; } = new();

        public event Action? ProcessingCompleted;

        public MainViewModel(
            IRawConverterService? rawConverterService = null,
            IMetadataService? metadataService = null,
            IThumbnailService? thumbnailService = null,
            IDialogService? dialogService = null,
            ISettingsService? settingsService = null,
            ILicenseService? licenseService = null,
            IUpdateService? updateService = null,
            IAdService? adService = null,
            IRafConverterService? rafConverterService = null,
            IFileIntegrityService? fileIntegrityService = null)
        {
            _rawConverterService = rawConverterService ?? new RawConverterService();
            _rafConverterService = rafConverterService ?? new RafConverterService();
            _metadataService = metadataService ?? new MetadataService();
            _thumbnailService = thumbnailService ?? new ThumbnailService();
            _settingsService = settingsService ?? new SettingsService();
            _licenseService = licenseService ?? Services.LicenseService.Instance ?? new Services.LicenseService(_settingsService);
            _dialogService = dialogService ?? new DialogService(_settingsService, _licenseService);
            _updateService = updateService ?? new UpdateService(_settingsService);
            _adService = adService ?? new AdService(_licenseService);
            _fileIntegrityService = fileIntegrityService ?? new FileIntegrityService();
            _createBackup = _settingsService.Settings.BackupOriginalFile;
            _outputFolderPath = _settingsService.Settings.CustomOutputFolder;
            _isPhotoEditorActive = string.Equals(_settingsService.Settings.LastWorkspaceMode, "Editor", StringComparison.OrdinalIgnoreCase);
            Instance = this;

            PhotoEditor = new PhotoEditorViewModel(_dialogService, _thumbnailService, _metadataService, settingsService: _settingsService)
            {
                OwnerWindowResolver = () => OwnerWindow
            };
            Library = new LibraryViewModel(
                _dialogService,
                _thumbnailService,
                _settingsService,
                PhotoEditor.CatalogService,
                _supportedFormats,
                ownerResolver: () => OwnerWindow,
                openInConvert: paths =>
                {
                    LeaveCameraLibraryScope();
                    IsCameraActive = false;
                    if (IsPhoneLayout)
                    {
                        IsLibraryOpen = false;
                    }
                    IsPhotoEditorActive = false;
                    _ = AddFilesAsync(paths);
                },
                openInEditor: paths =>
                {
                    LeaveCameraLibraryScope();
                    IsCameraActive = false;
                    if (IsPhoneLayout)
                    {
                        IsLibraryOpen = false;
                    }
                    PhotoEditor.OpenPaths(paths, selectFirst: true);
                    IsPhotoEditorActive = true;
                },
                closeLibrary: () => IsLibraryOpen = false,
                exitScope: ExitCameraLibraryToCamera);
            Library.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(LibraryViewModel.PhotoCountLabel))
                {
                    OnPropertyChanged(nameof(PhoneTopSubtitleText));
                }
                else if (e.PropertyName == nameof(LibraryViewModel.IsScopedView))
                {
                    OnPropertyChanged(nameof(PhoneTopTitleText));
                    OnPropertyChanged(nameof(PhoneTopSubtitleText));
                    OnPropertyChanged(nameof(ShowPhoneLibraryAddFolder));
                }
            };
            ToggleLibraryCommand = new RelayCommand(() => IsLibraryOpen = !IsLibraryOpen);
            SelectLibraryModeCommand = new RelayCommand(() =>
            {
                IsCameraActive = false;
                if (Library.IsScopedView)
                {
                    // The Library tab is the direct route back to the catalog root.
                    LeaveCameraLibraryScope();
                    Library.EnsureLoaded();
                }
                IsLibraryOpen = true;
            });
            Camera = new PhotoCameraViewModel(
                PhotoEditor.CatalogService,
                _settingsService,
                openInEditorCallback: (path, _) =>
                {
                    IsCameraActive = false;
                    if (string.Equals(Path.GetExtension(path), ".dng", StringComparison.OrdinalIgnoreCase))
                    {
                        if (IsPhoneLayout)
                        {
                            IsLibraryOpen = false;
                        }
                        PhotoEditor.OpenPaths(new[] { path }, selectFirst: true);
                        IsPhotoEditorActive = true;
                    }
                    else
                    {
                        CrossPlatformLauncher.OpenPath(path);
                    }
                },
                closeCameraCallback: () => IsCameraActive = false);
            OpenCameraGalleryCommand = new RelayCommand(OpenCameraCaptureLibrary);
            SelectCameraModeCommand = new RelayCommand(() => IsCameraActive = true);
            CloseCameraModeCommand = new RelayCommand(() => IsCameraActive = false);
            if (_isPhotoEditorActive)
            {
                PhotoEditor.PromptLutSetupIfMissing();
            }
            SelectBatchModeCommand = new RelayCommand(() =>
            {
                LeaveCameraLibraryScope();
                IsCameraActive = false;
                if (IsPhoneLayout)
                {
                    IsLibraryOpen = false;
                }
                IsPhotoEditorActive = false;
            });
            SelectEditorModeCommand = new RelayCommand(() =>
            {
                LeaveCameraLibraryScope();
                IsCameraActive = false;
                if (IsPhoneLayout)
                {
                    IsLibraryOpen = false;
                }
                IsPhotoEditorActive = true;
                if (!PhotoEditor.HasPhotos && Files.Count > 0)
                {
                    var target = SelectedFile ?? Files[0];
                    PhotoEditor.OpenPaths(new[] { target.FilePath }, selectFirst: true);
                }
            });
            OpenInPhotoEditorCommand = new RelayCommand<FileItem>(item =>
            {
                var target = item ?? SelectedFile;
                if (target != null && !string.IsNullOrWhiteSpace(target.FilePath))
                {
                    LeaveCameraLibraryScope();
                    IsCameraActive = false;
                    if (IsPhoneLayout)
                    {
                        IsLibraryOpen = false;
                    }
                    PhotoEditor.OpenPaths(new[] { target.FilePath }, selectFirst: true);
                    IsPhotoEditorActive = true;
                }
            });

            void OnLicenseUpdated(LicenseStatus status)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    OnPropertyChanged(nameof(IsPro));
                    OnPropertyChanged(nameof(LosslessCompression));
                    OnPropertyChanged(nameof(CanProcess));
                    OnPropertyChanged(nameof(CanClear));
                    OnPropertyChanged(nameof(OverallStatusText));
                    OnPropertyChanged(nameof(ProgressSummaryText));
                    OnPropertyChanged(nameof(AvatarInitials));
                    OnPropertyChanged(nameof(LicenseService));
                    (ClearCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
                    (ProcessCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
                    (StopCommand as RelayCommand)?.NotifyCanExecuteChanged();

                    if (OperatingSystem.IsWindows())
                    {
                        if (_settingsService.Settings.EnableWindowsContextMenu && status.IsPro)
                        {
                            WindowsContextMenuService.RegisterContextMenu();
                        }
                        else if (WindowsContextMenuService.IsContextMenuRegistered())
                        {
                            WindowsContextMenuService.UnregisterContextMenu();
                        }
                    }
                });
            }

            _licenseChangedHandler = (s, status) => OnLicenseUpdated(status);
            _anyLicenseChangedHandler = (s, status) => OnLicenseUpdated(status);

            ProcessCommand = new AsyncRelayCommand(
                ExecuteProcessAsync,
                () => CanProcess);
            StopCommand = new RelayCommand(
                ExecuteStop,
                () => IsProcessing && !_isStopping);
            ClearCommand = new AsyncRelayCommand(ExecuteClearAsync, () => CanClear);
            BrowseFolderCommand = new AsyncRelayCommand(ExecuteBrowseFolderAsync);
            AddFilesCommand = new AsyncRelayCommand(ExecuteAddFilesAsync);
            AddFolderCommand = new AsyncRelayCommand(ExecuteAddFolderAsync);

            Files.CollectionChanged += (s, e) =>
            {
                if (_selectedFile == null && Files.Count > 0)
                {
                    SelectedFile = Files[0];
                }
                OnPropertyChanged(nameof(HasFiles));
                OnPropertyChanged(nameof(ShowPhoneConvertClear));
                OnPropertyChanged(nameof(CanProcess));
                OnPropertyChanged(nameof(CanClear));
                OnPropertyChanged(nameof(OverallStatusText));
                OnPropertyChanged(nameof(ProgressSummaryText));
                OnPropertyChanged(nameof(ActiveStep));
                OnPropertyChanged(nameof(IsStep1Current));
                OnPropertyChanged(nameof(IsStep2Current));
                OnPropertyChanged(nameof(IsStep3Current));
                OnPropertyChanged(nameof(IsStep4Current));
                OnPropertyChanged(nameof(SubfolderPreview));
                (ClearCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
                (ProcessCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
            };
            DeleteSelectedFilesCommand = new RelayCommand<System.Collections.IList>(ExecuteDeleteSelectedFiles);
            OpenFileCommand = new RelayCommand<FileItem>(ExecuteOpenFile);
            OpenFolderCommand = new RelayCommand<FileItem>(ExecuteOpenFolder);
            OpenPreferencesCommand = new AsyncRelayCommand(ExecuteOpenPreferencesAsync);
            OpenHelpCommand = new RelayCommand(ExecuteOpenHelp);
            OpenUpdateCommand = new AsyncRelayCommand(ExecuteOpenUpdateAsync);
            ReportBugCommand = new RelayCommand(ExecuteReportBug);
            ToggleQuickSettingsCommand = new RelayCommand(() => IsQuickSettingsExpanded = !IsQuickSettingsExpanded);
            SelectLightroomModeCommand = new RelayCommand(() => ConversionTargetMode = "Lightroom");
            SelectCaptureOneModeCommand = new RelayCommand(() => ConversionTargetMode = "CaptureOne");
            _isQuickSettingsExpanded = _settingsService.Settings.IsQuickSettingsExpanded;

            SelectInspectorSettingsTabCommand = new RelayCommand(() => InspectorTabIndex = 0);
            SelectInspectorInfoTabCommand = new RelayCommand(() =>
            {
                InspectorTabIndex = 1;
                if (SelectedFile == null && Files.Count > 0)
                {
                    SelectedFile = Files[0];
                }
            });
            ToggleMobileSidebarCommand = new RelayCommand(() =>
            {
                IsMobileAddMenuOpen = false;
                IsMobileSidebarOpen = !IsMobileSidebarOpen;
            });
            CloseMobileSidebarCommand = new RelayCommand(() => IsMobileSidebarOpen = false);
            OpenMobileSidebarCommand = new RelayCommand(() =>
            {
                IsMobileAddMenuOpen = false;
                IsMobileSidebarOpen = true;
            });
            ToggleMobileAddMenuCommand = new RelayCommand(() => IsMobileAddMenuOpen = !IsMobileAddMenuOpen);
            CloseMobileAddMenuCommand = new RelayCommand(() => IsMobileAddMenuOpen = false);
            MobileAddFilesCommand = new AsyncRelayCommand(async () =>
            {
                IsMobileAddMenuOpen = false;
                await ExecuteAddFilesAsync();
            });
            MobileAddFolderCommand = new AsyncRelayCommand(async () =>
            {
                IsMobileAddMenuOpen = false;
                await ExecuteAddFolderAsync();
            });
            ToggleQueueFabMenuCommand = new RelayCommand(() => IsQueueFabMenuOpen = !IsQueueFabMenuOpen);
            CloseQueueFabMenuCommand = new RelayCommand(() => IsQueueFabMenuOpen = false);

            EnterMultiSelectModeCommand = new RelayCommand<FileItem>(item => EnterMultiSelectMode(item));
            ExitMultiSelectModeCommand = new RelayCommand(ExitMultiSelectMode);
            ToggleSelectAllCommand = new RelayCommand(ToggleSelectAll);
            DeleteSelectedMultiSelectCommand = new RelayCommand(DeleteSelectedMultiSelect);
            ToggleFileSelectionCommand = new RelayCommand<FileItem>(item => ToggleFileSelection(item));

            RemoveFileCommand = new RelayCommand<object>(param =>
            {
                if (param is System.Collections.IList list && list.Count > 0)
                {
                    RemoveFiles(list.OfType<FileItem>());
                }
                else if (param is FileItem file && Files.Contains(file))
                {
                    RemoveFiles(new[] { file });
                }
                else if (SelectedFile != null)
                {
                    RemoveFiles(new[] { SelectedFile });
                }
            });

            SelectFileCommand = new RelayCommand<FileItem>(file =>
            {
                if (file != null)
                {
                    SelectedFile = file;
                }
            });

            SetListViewCommand = new RelayCommand(() => IsGridView = false);
            SetGridViewCommand = new RelayCommand(() => IsGridView = true);
            ShowPropertiesCommand = new RelayCommand<FileItem>(file =>
            {
                if (file != null)
                {
                    SelectedFile = file;
                    CrossPlatformLauncher.ShowFileProperties(file.FilePath);
                }
            });
            OpenWithCommand = new RelayCommand<FileItem>(ExecuteOpenWith);
            ResetStatusCommand = new RelayCommand<object>(ExecuteResetStatus);

            OpenOutputFolderCommand = new RelayCommand(ExecuteOpenOutputFolder);
            ClearOutputFolderCommand = new RelayCommand(() => OutputFolderPath = null);

            CloseModalCommand = new RelayCommand(CloseModal);
            ClearQueueAndCloseModalCommand = new AsyncRelayCommand(async () =>
            {
                CloseModal();
                await ExecuteClearAsync();
            });

            OpenWebsiteCommand = new RelayCommand(() => CrossPlatformLauncher.OpenUrl("https://fujifier.cc"));
            OpenGitHubCommand = new RelayCommand(() => CrossPlatformLauncher.OpenUrl("https://github.com/ip-web/Fujify"));
            OpenReleasesCommand = new RelayCommand(() => CrossPlatformLauncher.OpenUrl("https://github.com/ip-web/Fujify/releases"));
            BuyProCommand = new RelayCommand(() => CrossPlatformLauncher.OpenUrl("https://fujifier.cc/pro"));
            DelayGoogleSignInCommand = new AsyncRelayCommand(ExecuteDelayGoogleSignInAsync);
            DelayToggleKeyCommand = new RelayCommand(() => IsDelayKeyInputVisible = !IsDelayKeyInputVisible);
            DelayActivateKeyCommand = new AsyncRelayCommand(ExecuteDelayActivateKeyAsync);

            ConfirmModalActionCommand = new RelayCommand(() => ResolveConfirmation(true));
            CancelModalActionCommand = new RelayCommand(() => ResolveConfirmation(false));

            OpenPlayStoreCommand = new RelayCommand(() => CrossPlatformLauncher.OpenUrl(UpdateGooglePlayUrl));
            OpenGitHubReleaseCommand = new RelayCommand(() => CrossPlatformLauncher.OpenUrl(UpdateGitHubUrl));

            ShowFileErrorCommand = new RelayCommand<FileItem>(item =>
            {
                if (item == null) return;
                string title = LocalizationManager.Tr("StatusError");
                string msg = !string.IsNullOrWhiteSpace(item.ErrorMessage) ? item.ErrorMessage : item.Status;
                ShowMessageModal(title, msg, isSuccess: false);
            });

            ViewFailureLogCommand = new RelayCommand(() =>
            {
                string? logPath = LastFailureLogPath;
                if (string.IsNullOrEmpty(logPath) || !File.Exists(logPath))
                {
                    logPath = ConversionLogService.GetLatestFailureLogPath();
                }
                if (!string.IsNullOrEmpty(logPath) && File.Exists(logPath))
                {
                    if (OperatingSystem.IsIOS() || OperatingSystem.IsAndroid())
                    {
                        try
                        {
                            string logContent = File.ReadAllText(logPath);
                            if (logContent.Length > 2000)
                            {
                                logContent = logContent.Substring(0, 2000) + "\n... (truncated)";
                            }
                            ShowMessageModal(LocalizationManager.Tr("ViewErrorLog"), logContent, isSuccess: false);
                            return;
                        }
                        catch { }
                    }
                    CrossPlatformLauncher.OpenPath(logPath);
                }
            });

            _languageChangedHandler = (s, e) =>
            {
                OnPropertyChanged(nameof(Loc));
                OnPropertyChanged(nameof(OverallStatusText));
                OnPropertyChanged(nameof(OverallStatusDotColor));
                OnPropertyChanged(nameof(ProgressSummaryText));
                OnPropertyChanged(nameof(OutputDestinationSummary));
                OnPropertyChanged(nameof(FormattedOutputFolderPath));
                OnPropertyChanged(nameof(ProcessButtonContent));
                OnPropertyChanged(nameof(ProcessButtonTooltip));
                OnPropertyChanged(nameof(QuickSettingsSummary));
                OnPropertyChanged(nameof(SuffixPreview));
                OnPropertyChanged(nameof(SubfolderPreview));
                OnPropertyChanged(nameof(ActiveStep));
                Library.NotifyLanguageChanged();
                foreach (var file in Files)
                {
                    file.NotifyLanguageChanged();
                }
            };
            OpenInLightroomCommand = new RelayCommand(() =>
            {
                CloseModal();
                OpenInLightroom(_recentlyConvertedDngFiles);
            });

            OpenInCaptureOneCommand = new RelayCommand(() =>
            {
                CloseModal();
                OpenInCaptureOne(GetAllBatchOutputFiles());
            });

            ResolveConflictCommand = new RelayCommand<string>(choiceStr =>
            {
                if (Enum.TryParse<ConflictChoice>(choiceStr, true, out var choice))
                {
                    ResolveConflict(choice, ConflictApplyToAll);
                }
            });

            if (PendingInitialFiles.Count > 0)
            {
                var pending = PendingInitialFiles.ToList();
                PendingInitialFiles.Clear();
                PostAsync(() => AddFilesAsync(pending));
            }

            AttachEvents();
        }

        /// <summary>
        /// Subscribes to the app-lifetime license and localization events. Kept separate from the
        /// constructor so the view can detach a view model when it leaves the visual tree (and
        /// re-attach it if the same view model is shown again).
        /// </summary>
        public void AttachEvents()
        {
            if (_eventsAttached || _disposeTask != null) return;
            _eventsAttached = true;
            _licenseService.LicenseChanged += _licenseChangedHandler;
            Services.LicenseService.AnyLicenseChanged += _anyLicenseChangedHandler;
            LocalizationManager.Instance.LanguageChanged += _languageChangedHandler;
        }

        public void DetachEvents()
        {
            if (!_eventsAttached) return;
            _eventsAttached = false;
            _licenseService.LicenseChanged -= _licenseChangedHandler;
            Services.LicenseService.AnyLicenseChanged -= _anyLicenseChangedHandler;
            LocalizationManager.Instance.LanguageChanged -= _languageChangedHandler;
        }

        /// <summary>
        /// H2-002 / H2B-002: releases the shell and its editor exactly once.
        /// The window close starts it; the entry point drains the same task
        /// before the process exits.
        /// </summary>
        public ValueTask DisposeAsync()
        {
            lock (_disposeLock)
            {
                _disposeTask ??= DisposeCoreAsync();
                return new ValueTask(_disposeTask);
            }
        }

        private async Task DisposeCoreAsync()
        {
            DetachEvents();
            try
            {
                _processingCts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
            catch (AggregateException ex)
            {
                System.Diagnostics.Debug.WriteLine($"[MainViewModel] processing cancellation failed: {ex}");
            }

            try
            {
                await PhotoEditor.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[MainViewModel] editor disposal failed: {ex}");
            }

            PreferencesViewModel? preferences = _preferences;
            _preferences = null;
            try
            {
                preferences?.Dispose();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[MainViewModel] preferences disposal failed: {ex}");
            }

            // The static instance is the app-lifetime root that kept the
            // editor and its engine alive: clear it before the process ends.
            if (ReferenceEquals(Instance, this))
            {
                Instance = null;
            }

            try
            {
                _importSemaphore.Dispose();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        /// <summary>
        /// Posts an asynchronous operation to the UI thread and observes it: an exception is
        /// logged instead of escaping an async void dispatcher callback and terminating the app.
        /// </summary>
        private void PostAsync(Func<Task> operation)
        {
            Dispatcher.UIThread.Post(async () =>
            {
                try
                {
                    await operation();
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[MainViewModel] Posted operation failed: {ex}");
                }
            });
        }

        public PhotoEditorViewModel PhotoEditor { get; }
        public LibraryViewModel Library { get; }
        public PhotoCameraViewModel Camera { get; }
        public ICommand SelectBatchModeCommand { get; }
        public ICommand SelectEditorModeCommand { get; }
        public ICommand ToggleLibraryCommand { get; }
        public ICommand SelectLibraryModeCommand { get; }
        public ICommand SelectCameraModeCommand { get; }
        public ICommand CloseCameraModeCommand { get; }
        public ICommand OpenInPhotoEditorCommand { get; }
        public ICommand OpenCameraGalleryCommand { get; }

        private bool _isLibraryOpen;
        private bool _libraryReturnsToCamera;
        public bool IsLibraryOpen
        {
            get => _isLibraryOpen;
            set
            {
                if (SetProperty(ref _isLibraryOpen, value))
                {
                    if (value)
                    {
                        // The library is constructed at startup; its catalog scan and thumbnail
                        // decode only run once the view is actually opened.
                        Library.EnsureLoaded();
                    }
                    else
                    {
                        if (Library.IsScopedView)
                        {
                            Library.CloseScope();
                        }
                        _libraryReturnsToCamera = false;
                    }
                    RaiseMobileNavProperties();
                }
            }
        }

        /// <summary>True while the Library was opened from the camera, so Back must return there.</summary>
        public bool IsCameraLibraryOpen => _libraryReturnsToCamera;

        public bool IsMobileCameraSupported => OperatingSystem.IsAndroid() || OperatingSystem.IsIOS();

        /// <summary>
        /// Flushes debounced persistence when the app is backgrounded or suspended.
        /// Mobile heads call this from their pause/background hooks; desktop windows
        /// flush from their Closing/Deactivated handlers.
        /// </summary>
        public void HandleAppSuspending()
        {
            _settingsService.FlushPendingSave();
            PhotoEditor.CatalogService.FlushSave();
        }

        private bool _isCameraActive;
        public bool IsCameraActive
        {
            get => _isCameraActive;
            set
            {
                if (SetProperty(ref _isCameraActive, value))
                {
                    OnPropertyChanged(nameof(ShowCameraNavButton));
                    RaiseMobileNavProperties();
                    if (value)
                    {
                        if (Library.IsScopedView)
                        {
                            _libraryReturnsToCamera = false;
                            Library.CloseScope();
                            IsLibraryOpen = false;
                        }
                        _ = Camera.StartCameraSessionAsync();
                    }
                    else
                    {
                        _ = Camera.StopCameraSessionAsync();
                    }
                }
            }
        }

        public bool ShowCameraNavButton => IsMobileCameraSupported && !IsCameraActive;

        private bool _isPhotoEditorActive;
        public bool IsPhotoEditorActive
        {
            get => _isPhotoEditorActive;
            set
            {
                if (SetProperty(ref _isPhotoEditorActive, value))
                {
                    OnPropertyChanged(nameof(HeaderSubtitleText));
                    RaiseMobileNavProperties();
                    _settingsService.Settings.LastWorkspaceMode = value ? "Editor" : "Batch";
                    if (Avalonia.Application.Current != null && !Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
                    {
                        _settingsService.Save();
                    }
                    else if (Avalonia.Application.Current != null)
                    {
                        Avalonia.Threading.Dispatcher.UIThread.Post(() => _settingsService.Save(), Avalonia.Threading.DispatcherPriority.Background);
                    }
                    else
                    {
                        _settingsService.Save();
                    }
                    if (value)
                    {
                        PhotoEditor.PromptLutSetupIfMissing();
                    }
                }
            }
        }

        public bool IsMobileConvertNavActive => !IsLibraryOpen && !IsPhotoEditorActive && !IsCameraActive;
        public bool IsMobileLibraryNavActive => IsLibraryOpen && !IsCameraActive;
        public bool IsMobileEditorNavActive => !IsLibraryOpen && IsPhotoEditorActive && !IsCameraActive;
        public bool IsMobileCameraNavActive => IsCameraActive;

        public bool ShowPhoneConvertScreen => IsMobileConvertNavActive;
        public bool ShowPhoneLibraryScreen => IsPhoneLayout && IsMobileLibraryNavActive;
        public bool ShowPhoneEditorScreen => IsMobileEditorNavActive;
        public bool ShowPhoneHeaderBar => !ShowPhoneEditorScreen;
        public bool ShowPhoneConvertClear => HasFiles && IsMobileConvertNavActive;
        public bool ShowPhoneFloatingNav => IsPhoneLayout
            && !IsCameraActive
            && !IsPreferencesModal
            && !IsAboutModal
            && !IsMultiSelectMode
            && !IsMobileSidebarOpen
            && !IsBottomSheetOpen;

        public string PhoneTopTitleText => IsLibraryOpen
            ? (Library.IsScopedView ? Library.ScopeTitle : "Library")
            : (IsPhotoEditorActive ? LocalizationManager.Tr("NavEditor") : "Fujifier");

        public string PhoneTopSubtitleText => IsLibraryOpen
            ? (Library.IsScopedView ? Library.ScopeSubtitle : Library.PhotoCountLabel)
            : HeaderSubtitleText;

        /// <summary>Adding catalog folders is hidden while the Library is scoped to the camera folder.</summary>
        public bool ShowPhoneLibraryAddFolder => ShowPhoneLibraryScreen && !Library.IsScopedView;

        private void RaiseMobileNavProperties()
        {
            OnPropertyChanged(nameof(IsMobileConvertNavActive));
            OnPropertyChanged(nameof(IsMobileLibraryNavActive));
            OnPropertyChanged(nameof(IsMobileEditorNavActive));
            OnPropertyChanged(nameof(IsMobileCameraNavActive));
            OnPropertyChanged(nameof(ShowPhoneConvertScreen));
            OnPropertyChanged(nameof(ShowPhoneLibraryScreen));
            OnPropertyChanged(nameof(ShowPhoneEditorScreen));
            OnPropertyChanged(nameof(ShowPhoneHeaderBar));
            OnPropertyChanged(nameof(ShowPhoneConvertClear));
            OnPropertyChanged(nameof(ShowPhoneFloatingNav));
            OnPropertyChanged(nameof(ShowPhoneLibraryAddFolder));
            OnPropertyChanged(nameof(PhoneTopTitleText));
            OnPropertyChanged(nameof(PhoneTopSubtitleText));
        }

        public string HeaderSubtitleText => IsPhotoEditorActive
            ? LocalizationManager.Tr("EditorSubtitle")
            : LocalizationManager.Tr("TaglineSub");

        public static MainViewModel? Instance { get; set; }
        public static readonly List<string> PendingInitialFiles = new();
        public static Action<string>? PlatformFileCreatedCallback { get; set; }
        public static Action<IReadOnlyList<string>>? PlatformOpenInLightroomCallback { get; set; }
        public static Action<IReadOnlyList<string>>? PlatformOpenInCaptureOneCallback { get; set; }
        public static Func<Task<IReadOnlyList<string>?>>? PlatformPickPhotosCallback { get; set; }

        private readonly List<string> _recentlyConvertedDngFiles = new();
        private readonly List<string> _batchExistingSkippedFiles = new();
        public IReadOnlyList<string> RecentlyConvertedDngFiles => _recentlyConvertedDngFiles;
        public IReadOnlyList<string> BatchExistingSkippedFiles => _batchExistingSkippedFiles;
        public bool HasRecentlyConvertedFiles => _recentlyConvertedDngFiles.Count > 0;
        public bool HasBatchOutputFiles => _recentlyConvertedDngFiles.Count > 0 || _batchExistingSkippedFiles.Count > 0;
        public bool IsOpenInLightroomSupported => OperatingSystem.IsAndroid() || OperatingSystem.IsIOS();
        public bool IsOpenInCaptureOneSupported => !OperatingSystem.IsAndroid();
        public bool ShowOpenInLightroom => IsOpenInLightroomSupported && IsLightroomModeSelected;
        public bool ShowOpenInCaptureOne => IsOpenInCaptureOneSupported && IsCaptureOneModeSelected;
        public bool IsMobile => OperatingSystem.IsAndroid() || OperatingSystem.IsIOS();
        public bool CanOpenInLightroom => IsOpenInLightroomSupported && IsLightroomModeSelected && HasRecentlyConvertedFiles && (IsBatchSummaryModal || ModalTitle == "Processing completed" || ModalTitle == LocalizationManager.Tr("BatchCompleteTitle"));
        public bool CanOpenInCaptureOne => IsOpenInCaptureOneSupported && IsCaptureOneModeSelected && HasBatchOutputFiles && (IsBatchSummaryModal || ModalTitle == "Processing completed" || ModalTitle == LocalizationManager.Tr("BatchCompleteTitle"));
        public bool CanOpenOutputFolder => !OperatingSystem.IsIOS() && !OperatingSystem.IsAndroid() && HasBatchOutputFiles && (IsBatchSummaryModal || ModalTitle == "Processing completed" || ModalTitle == LocalizationManager.Tr("BatchCompleteTitle"));
        public string OpenOutputFolderButtonClass => CanOpenInCaptureOne ? "secondary" : "primary";
        public bool IsAndroid => OperatingSystem.IsAndroid();
        public bool IsMobileSubtitleVisible => !OperatingSystem.IsAndroid();
        public bool IsSubfolderOptionSupported => true;
        public LocalizationManager Loc => LocalizationManager.Instance;

        #region Properties

        public ICommand RemoveFileCommand { get; }
        public ICommand SelectFileCommand { get; }
        public ICommand CloseModalCommand { get; }
        public IRelayCommand ConfirmModalActionCommand { get; }
        public IRelayCommand CancelModalActionCommand { get; }
        public ICommand ClearQueueAndCloseModalCommand { get; }
        public ICommand OpenGitHubCommand { get; }
        public ICommand OpenReleasesCommand { get; }
        public ICommand BuyProCommand { get; }
        public ICommand OpenPlayStoreCommand { get; }
        public ICommand OpenGitHubReleaseCommand { get; }
        public ICommand DelayGoogleSignInCommand { get; }
        public ICommand DelayToggleKeyCommand { get; }
        public ICommand DelayActivateKeyCommand { get; }
        public ICommand OpenInLightroomCommand { get; }
        public ICommand OpenInCaptureOneCommand { get; }
        public ICommand InstallLightroomPresetsCommand => Preferences.InstallLightroomPresetsCommand;
        public ICommand ExportLightroomPresetsCommand => Preferences.ExportLightroomPresetsCommand;
        public ICommand ResolveConflictCommand { get; }
        public ICommand SetListViewCommand { get; }
        public ICommand SetGridViewCommand { get; }
        public ICommand ShowPropertiesCommand { get; }
        public ICommand OpenOutputFolderCommand { get; }
        public ICommand ShowFileErrorCommand { get; }
        public ICommand ViewFailureLogCommand { get; }
        public ICommand ClearOutputFolderCommand { get; }
        public ICommand OpenWithCommand { get; }
        public ICommand ResetStatusCommand { get; }
        public ICommand ToggleQuickSettingsCommand { get; }
        public ICommand SelectInspectorSettingsTabCommand { get; }
        public ICommand SelectInspectorInfoTabCommand { get; }
        public ICommand ToggleMobileSidebarCommand { get; }
        public ICommand CloseMobileSidebarCommand { get; }
        public ICommand OpenMobileSidebarCommand { get; }
        public ICommand ToggleMobileAddMenuCommand { get; }
        public ICommand CloseMobileAddMenuCommand { get; }
        public ICommand MobileAddFilesCommand { get; }
        public ICommand MobileAddFolderCommand { get; }
        public IRelayCommand ToggleQueueFabMenuCommand { get; }
        public IRelayCommand CloseQueueFabMenuCommand { get; }
        public IRelayCommand EnterMultiSelectModeCommand { get; }
        public IRelayCommand ExitMultiSelectModeCommand { get; }
        public IRelayCommand ToggleSelectAllCommand { get; }
        public IRelayCommand DeleteSelectedMultiSelectCommand { get; }
        public IRelayCommand ToggleFileSelectionCommand { get; }
        public ICommand SelectLightroomModeCommand { get; }
        public ICommand SelectCaptureOneModeCommand { get; }

        private bool _isMultiSelectMode;
        public bool IsMultiSelectMode
        {
            get => _isMultiSelectMode;
            set
            {
                if (SetProperty(ref _isMultiSelectMode, value))
                {
                    OnPropertyChanged(nameof(MultiSelectCountText));
                    OnPropertyChanged(nameof(HasSelectedFiles));
                    OnPropertyChanged(nameof(SelectAllButtonText));
                    OnPropertyChanged(nameof(SelectedFilesList));
                    OnPropertyChanged(nameof(ShowPhoneFloatingNav));
                }
            }
        }

        public int SelectedFilesCount => Files.Count(f => f.IsSelected);
        public bool HasSelectedFiles => SelectedFilesCount > 0;
        public List<FileItem> SelectedFilesList => Files.Where(f => f.IsSelected).ToList();

        public string MultiSelectCountText => LocalizationManager.Instance.Format("SelectedCountFormat", SelectedFilesCount);

        public string SelectAllButtonText => Files.Count > 0 && Files.All(f => f.IsSelected)
            ? LocalizationManager.Tr("DeselectAll")
            : LocalizationManager.Tr("SelectAll");

        public void EnterMultiSelectMode(FileItem? initialItem = null)
        {
            IsMultiSelectMode = true;
            foreach (var file in Files)
            {
                file.IsSelected = false;
            }
            if (initialItem != null)
            {
                initialItem.IsSelected = true;
                _selectedFile = initialItem;
                OnPropertyChanged(nameof(SelectedFile));
                if (!initialItem.HasExifLoaded)
                {
                    LoadExifForFile(initialItem);
                }
            }
            UpdateSelectionState();
        }

        public void ExitMultiSelectMode()
        {
            IsMultiSelectMode = false;
            foreach (var file in Files)
            {
                file.IsSelected = false;
            }
            if (Files.Count > 0)
            {
                _selectedFile = Files[0];
                _selectedFile.IsSelected = true;
                OnPropertyChanged(nameof(SelectedFile));
            }
            UpdateSelectionState();
        }

        public void ToggleFileSelection(FileItem? item)
        {
            if (item == null) return;
            item.IsSelected = !item.IsSelected;
            if (item.IsSelected)
            {
                _selectedFile = item;
                OnPropertyChanged(nameof(SelectedFile));
                if (!item.HasExifLoaded)
                {
                    LoadExifForFile(item);
                }
            }
            UpdateSelectionState();
        }

        public void ToggleSelectAll()
        {
            bool allSelected = Files.Count > 0 && Files.All(f => f.IsSelected);
            foreach (var f in Files)
            {
                f.IsSelected = !allSelected;
            }
            UpdateSelectionState();
        }

        public void UpdateSelectionState()
        {
            OnPropertyChanged(nameof(SelectedFilesCount));
            OnPropertyChanged(nameof(HasSelectedFiles));
            OnPropertyChanged(nameof(MultiSelectCountText));
            OnPropertyChanged(nameof(SelectAllButtonText));
            OnPropertyChanged(nameof(SelectedFilesList));
        }

        public void DeleteSelectedMultiSelect()
        {
            var toRemove = Files.Where(f => f.IsSelected).ToList();
            if (toRemove.Count > 0)
            {
                RemoveFiles(toRemove);
            }
            if (Files.Count == 0 || !Files.Any(f => f.IsSelected))
            {
                ExitMultiSelectMode();
            }
            else
            {
                UpdateSelectionState();
            }
        }

        private bool _isQueueFabMode;
        public bool IsQueueFabMode
        {
            get => _isQueueFabMode;
            set
            {
                if (SetProperty(ref _isQueueFabMode, value))
                {
                    if (!value)
                    {
                        IsQueueFabMenuOpen = false;
                    }
                }
            }
        }

        private bool _isQueueFabMenuOpen;
        public bool IsQueueFabMenuOpen
        {
            get => _isQueueFabMenuOpen;
            set => SetProperty(ref _isQueueFabMenuOpen, value);
        }

        private bool _isMobileAddMenuOpen;
        public bool IsMobileAddMenuOpen
        {
            get => _isMobileAddMenuOpen;
            set
            {
                if (SetProperty(ref _isMobileAddMenuOpen, value))
                {
                    OnPropertyChanged(nameof(MobileAddMenuAngle));
                }
            }
        }

        public double MobileAddMenuAngle => _isMobileAddMenuOpen ? 45.0 : 0.0;

        private bool _isMobileSidebarOpen;
        public bool IsMobileSidebarOpen
        {
            get => _isMobileSidebarOpen;
            set
            {
                if (SetProperty(ref _isMobileSidebarOpen, value))
                {
                    OnPropertyChanged(nameof(MobileSidebarChevron));
                    OnPropertyChanged(nameof(ShowPhoneFloatingNav));
                }
            }
        }

        public string MobileSidebarChevron => _isMobileSidebarOpen ? "▼" : "▲";

        private int _inspectorTabIndex = 0; // 0 = Settings, 1 = Photo info
        public int InspectorTabIndex
        {
            get => _inspectorTabIndex;
            set
            {
                if (SetProperty(ref _inspectorTabIndex, value))
                {
                    OnPropertyChanged(nameof(IsInspectorSettingsTab));
                    OnPropertyChanged(nameof(IsInspectorInfoTab));
                }
            }
        }
        public bool IsInspectorSettingsTab => InspectorTabIndex == 0;
        public bool IsInspectorInfoTab => InspectorTabIndex == 1;

        public string AvatarInitials
        {
            get
            {
                if (_licenseService?.CurrentStatus?.IsPro == true) return "PRO";
                string? email = _licenseService?.CurrentStatus?.AccountEmail;
                if (!string.IsNullOrWhiteSpace(email) && email.Length >= 2)
                {
                    return email.Substring(0, 2).ToUpperInvariant();
                }
                return "FU";
            }
        }

        public string OutputDestinationSummary
        {
            get
            {
                if (IsSubfolderOptionSupported && CreateSubfolder)
                {
                    string folderName = SubfolderUseOriginalName ? $"(original){SubfolderSuffix}" : SubfolderCustomName;
                    return LocalizationManager.TrFormat("SubfolderPrefix", folderName);
                }
                if (!string.IsNullOrEmpty(_outputFolderPath))
                {
                    return _outputFolderPath;
                }
                return LocalizationManager.Tr("SameFolderAsOriginals");
            }
        }

        public string ActiveStep
        {
            get
            {
                if (Files.Count == 0) return "1";
                if (IsProcessing) return "3";
                if (Files.Count > 0 && Files.All(f => f.IsCompleted)) return "4";
                return "2";
            }
        }
        public bool IsStep1Current => ActiveStep == "1";
        public bool IsStep2Current => ActiveStep == "2";
        public bool IsStep3Current => ActiveStep == "3";
        public bool IsStep4Current => ActiveStep == "4";

        private bool _isDragOver;
        public bool IsDragOver
        {
            get => _isDragOver;
            set => SetProperty(ref _isDragOver, value);
        }

        private bool _isGridView;
        public bool IsGridView
        {
            get => _isGridView;
            set
            {
                if (SetProperty(ref _isGridView, value))
                {
                    OnPropertyChanged(nameof(IsListView));
                }
            }
        }
        public bool IsListView => !_isGridView;

        private FileItem? _selectedFile;
        public FileItem? SelectedFile
        {
            get
            {
                if (_selectedFile == null && Files.Count > 0)
                {
                    _selectedFile = Files[0];
                    _selectedFile.IsSelected = true;
                    if (!_selectedFile.HasExifLoaded)
                    {
                        LoadExifForFile(_selectedFile);
                    }
                }
                return _selectedFile;
            }
            set
            {
                var previous = _selectedFile;
                if (SetProperty(ref _selectedFile, value))
                {
                    if (!IsMultiSelectMode)
                    {
                        if (previous != null)
                        {
                            previous.IsSelected = false;
                        }
                        if (value != null)
                        {
                            value.IsSelected = true;
                        }
                    }
                    OnPropertyChanged(nameof(HasSelectedFile));
                    if (value != null && !value.HasExifLoaded)
                    {
                        LoadExifForFile(value);
                    }
                }
            }
        }

        public bool HasSelectedFile => SelectedFile != null;

        private void LoadExifForFile(FileItem item)
        {
            Task.Run(() =>
            {
                try
                {
                    var exif = _metadataService.GetExifData(item.FilePath);
                    if (exif != null)
                    {
                        Dispatcher.UIThread.Post(() =>
                        {
                            item.Lens = exif.Lens;
                            item.Aperture = exif.Aperture;
                            item.ShutterSpeed = exif.ShutterSpeed;
                            item.Iso = exif.Iso;
                            item.FocalLength = exif.FocalLength;
                            item.DateTimeOriginal = exif.DateTimeOriginal;
                            item.Orientation = exif.Orientation;
                            item.HasExifLoaded = true;
                        });
                    }
                    else
                    {
                        item.HasExifLoaded = true;
                    }
                }
                catch
                {
                    item.HasExifLoaded = true;
                }
            });
        }

        private string _targetCameraModel = "Fujifilm X-T5";
        public string TargetCameraModel
        {
            get => _targetCameraModel;
            set => SetProperty(ref _targetCameraModel, value);
        }

        // Adaptive Layout Support (Phone, Tablet, Desktop)
        private bool _isPhoneLayout;
        public bool IsPhoneLayout
        {
            get => _isPhoneLayout;
            set
            {
                if (SetProperty(ref _isPhoneLayout, value))
                {
                    Library.IsPhoneMode = value;
                    OnPropertyChanged(nameof(IsTabletOrDesktopLayout));
                    RaiseMobileNavProperties();
                }
            }
        }

        public bool IsTabletOrDesktopLayout => !_isPhoneLayout;

        private bool _isWindowActive = true;
        public bool IsWindowActive
        {
            get => _isWindowActive;
            set => SetProperty(ref _isWindowActive, value);
        }

        public bool IsMacOS => OperatingSystem.IsMacOS() || System.Environment.GetEnvironmentVariable("FUJIFIER_SIMULATE_MACOS") == "1";
        public bool IsWindows => OperatingSystem.IsWindows();

        public bool ShowCaptionButtons =>
            !OperatingSystem.IsAndroid() &&
            !OperatingSystem.IsIOS() &&
            !(Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.ISingleViewApplicationLifetime);

        // On macOS and Windows, native window caption buttons / traffic lights are rendered natively by the OS
        // (AppKit on macOS, DWM on Windows) via WindowDecorations="Full" and ExtendClientAreaToDecorationsHint="True".
        // Custom XAML caption buttons are disabled to prevent duplicate superposed controls.
        public bool ShowMacCaptionButtons => false;
        public bool ShowWindowsCaptionButtons => false;

        public Avalonia.Thickness TitleBarLogoMargin => new Avalonia.Thickness(16, 0, 0, 0);

        private bool _isTabletLayout;
        public bool IsTabletLayout
        {
            get => _isTabletLayout;
            set => SetProperty(ref _isTabletLayout, value);
        }

        public bool AppendSuffix
        {
            get => _settingsService.Settings.AppendSuffix;
            set
            {
                if (_settingsService.Settings.AppendSuffix != value)
                {
                    _settingsService.Settings.AppendSuffix = value;
                    _settingsService.Save();
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(SuffixPreview));
                    OnPropertyChanged(nameof(SuffixLabelContent));
                    OnPropertyChanged(nameof(QuickSettingsSummary));
                }
            }
        }

        public string Suffix
        {
            get => _settingsService.Settings.Suffix;
            set
            {
                if (_settingsService.Settings.Suffix != value)
                {
                    _settingsService.Settings.Suffix = value;
                    _settingsService.SaveDebounced();
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(SuffixPreview));
                    OnPropertyChanged(nameof(SuffixLabelContent));
                    OnPropertyChanged(nameof(QuickSettingsSummary));
                }
            }
        }

        public string SuffixPreview => AppendSuffix && !string.IsNullOrWhiteSpace(Suffix)
            ? $"DSC0001{Suffix.Trim()}{(IsCaptureOneModeSelected ? ".raf" : ".dng")}"
            : (IsCaptureOneModeSelected ? "DSC0001.raf" : "DSC0001.dng");

        public bool IsCaptureOneModeUnlocked => _settingsService.Settings.EnableCaptureOneMode;

        public string ConversionTargetMode
        {
            get => _settingsService.Settings.ConversionTargetMode ?? "Lightroom";
            set
            {
                if (_settingsService.Settings.ConversionTargetMode != value)
                {
                    _settingsService.Settings.ConversionTargetMode = value;
                    _settingsService.Save();
                    OnPropertyChanged(nameof(ConversionTargetMode));
                    OnPropertyChanged(nameof(IsLightroomModeSelected));
                    OnPropertyChanged(nameof(IsCaptureOneModeSelected));
                    OnPropertyChanged(nameof(ShowOpenInCaptureOne));
                    OnPropertyChanged(nameof(ShowOpenInLightroom));
                    OnPropertyChanged(nameof(CanOpenInCaptureOne));
                    OnPropertyChanged(nameof(CanOpenInLightroom));
                    OnPropertyChanged(nameof(OpenOutputFolderButtonClass));
                    OnPropertyChanged(nameof(ConversionModeSummaryText));
                    OnPropertyChanged(nameof(OutputExtensionBadge));
                    OnPropertyChanged(nameof(SuffixPreview));
                    OnPropertyChanged(nameof(QuickSettingsSummary));
                }
            }
        }

        public bool IsLightroomModeSelected => !IsCaptureOneModeSelected;

        public bool IsCaptureOneModeSelected => IsCaptureOneModeUnlocked &&
            string.Equals(ConversionTargetMode, "CaptureOne", StringComparison.OrdinalIgnoreCase);

        public string ConversionModeSummaryText => IsCaptureOneModeSelected
            ? LocalizationManager.Tr("ConversionModeCaptureOne")
            : LocalizationManager.Tr("ConversionModeLightroom");

        public string OutputExtensionBadge => IsCaptureOneModeSelected ? ".RAF" : ".DNG";

        public void RefreshCaptureOneModeState()
        {
            OnPropertyChanged(nameof(IsCaptureOneModeUnlocked));
            OnPropertyChanged(nameof(IsLightroomModeSelected));
            OnPropertyChanged(nameof(IsCaptureOneModeSelected));
            OnPropertyChanged(nameof(ShowOpenInCaptureOne));
            OnPropertyChanged(nameof(ShowOpenInLightroom));
            OnPropertyChanged(nameof(CanOpenInCaptureOne));
            OnPropertyChanged(nameof(CanOpenInLightroom));
            OnPropertyChanged(nameof(OpenOutputFolderButtonClass));
            OnPropertyChanged(nameof(ConversionModeSummaryText));
            OnPropertyChanged(nameof(OutputExtensionBadge));
            OnPropertyChanged(nameof(SuffixPreview));
            OnPropertyChanged(nameof(QuickSettingsSummary));
        }

        public string SuffixLabelContent => $"Add Suffix ({(string.IsNullOrWhiteSpace(Suffix) ? "-fujified" : Suffix.Trim())})";

        public bool CreateSubfolder
        {
            get => IsSubfolderOptionSupported && _settingsService.Settings.CreateSubfolder;
            set
            {
                if (!IsSubfolderOptionSupported) return;
                if (_settingsService.Settings.CreateSubfolder != value)
                {
                    _settingsService.Settings.CreateSubfolder = value;
                    _settingsService.Save();
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(SubfolderPreview));
                    OnPropertyChanged(nameof(QuickSettingsSummary));
                    OnPropertyChanged(nameof(OutputDestinationSummary));
                    if (_preferences != null)
                    {
                        _preferences.CreateSubfolder = value;
                    }
                }
            }
        }

        public bool SubfolderUseOriginalName
        {
            get => _settingsService.Settings.SubfolderUseOriginalName;
            set
            {
                if (_settingsService.Settings.SubfolderUseOriginalName != value)
                {
                    _settingsService.Settings.SubfolderUseOriginalName = value;
                    _settingsService.Save();
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(SubfolderPreview));
                    OnPropertyChanged(nameof(QuickSettingsSummary));
                    OnPropertyChanged(nameof(OutputDestinationSummary));
                    if (_preferences != null)
                    {
                        _preferences.SubfolderUseOriginalName = value;
                    }
                }
            }
        }

        public string SubfolderSuffix
        {
            get => _settingsService.Settings.SubfolderSuffix;
            set
            {
                if (_settingsService.Settings.SubfolderSuffix != value)
                {
                    _settingsService.Settings.SubfolderSuffix = value;
                    _settingsService.SaveDebounced();
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(SubfolderPreview));
                    OnPropertyChanged(nameof(QuickSettingsSummary));
                    OnPropertyChanged(nameof(OutputDestinationSummary));
                    if (_preferences != null)
                    {
                        _preferences.SubfolderSuffix = value;
                    }
                }
            }
        }

        public string SubfolderCustomName
        {
            get => _settingsService.Settings.SubfolderCustomName;
            set
            {
                if (_settingsService.Settings.SubfolderCustomName != value)
                {
                    _settingsService.Settings.SubfolderCustomName = value;
                    _settingsService.SaveDebounced();
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(SubfolderPreview));
                    OnPropertyChanged(nameof(QuickSettingsSummary));
                    OnPropertyChanged(nameof(OutputDestinationSummary));
                    if (_preferences != null)
                    {
                        _preferences.SubfolderCustomName = value;
                    }
                }
            }
        }

        private string GetEffectiveBaseFolderName()
        {
            if (!string.IsNullOrWhiteSpace(OutputFolderPath))
            {
                var name = Path.GetFileName(OutputFolderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (!string.IsNullOrWhiteSpace(name))
                {
                    return name;
                }
            }

            if (Files.Count > 0 && !string.IsNullOrWhiteSpace(Files[0].FilePath))
            {
                var dir = Path.GetDirectoryName(Files[0].FilePath);
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    var name = Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        return name;
                    }
                }
            }

            return "Photos";
        }

        public string SubfolderPreview
        {
            get
            {
                if (!CreateSubfolder) return string.Empty;

                string folderSample = GetEffectiveBaseFolderName();

                string subfolderName = SubfolderUseOriginalName
                    ? $"{folderSample}{(string.IsNullOrEmpty(SubfolderSuffix) ? "" : SubfolderSuffix)}"
                    : (string.IsNullOrWhiteSpace(SubfolderCustomName) ? "Fujified" : SubfolderCustomName);

                return $"{folderSample}/{subfolderName}/";
            }
        }

        public bool AutoOpenInLightroom
        {
            get => _settingsService.Settings.AutoOpenInLightroom;
            set
            {
                if (_settingsService.Settings.AutoOpenInLightroom != value)
                {
                    _settingsService.Settings.AutoOpenInLightroom = value;
                    _settingsService.Save();
                    OnPropertyChanged();
                    if (_preferences != null)
                    {
                        _preferences.AutoOpenInLightroom = value;
                    }
                    OnPropertyChanged(nameof(QuickSettingsSummary));
                }
            }
        }

        public bool AutoOpenInCaptureOne
        {
            get => _settingsService.Settings.AutoOpenInCaptureOne;
            set
            {
                if (_settingsService.Settings.AutoOpenInCaptureOne != value)
                {
                    _settingsService.Settings.AutoOpenInCaptureOne = value;
                    _settingsService.Save();
                    OnPropertyChanged();
                    if (_preferences != null)
                    {
                        _preferences.AutoOpenInCaptureOne = value;
                    }
                    OnPropertyChanged(nameof(QuickSettingsSummary));
                }
            }
        }

        public bool AutoOpenOutputFolder
        {
            get => _settingsService.Settings.AutoOpenOutputFolder;
            set
            {
                if (_settingsService.Settings.AutoOpenOutputFolder != value)
                {
                    _settingsService.Settings.AutoOpenOutputFolder = value;
                    _settingsService.Save();
                    OnPropertyChanged();
                    if (_preferences != null)
                    {
                        _preferences.AutoOpenOutputFolder = value;
                    }
                    OnPropertyChanged(nameof(QuickSettingsSummary));
                }
            }
        }

        public bool EmbedOriginalRaw
        {
            get => _settingsService.Settings.EmbedOriginalRaw;
            set
            {
                if (_settingsService.Settings.EmbedOriginalRaw != value)
                {
                    _settingsService.Settings.EmbedOriginalRaw = value;
                    _settingsService.Save();
                    OnPropertyChanged();
                    if (_preferences != null)
                    {
                        _preferences.EmbedOriginalRaw = value;
                    }
                    OnPropertyChanged(nameof(QuickSettingsSummary));
                }
            }
        }

        public bool VerifyFileIntegrity
        {
            get => _settingsService.Settings.VerifyFileIntegrity;
            set
            {
                if (_settingsService.Settings.VerifyFileIntegrity != value)
                {
                    _settingsService.Settings.VerifyFileIntegrity = value;
                    _settingsService.Save();
                    OnPropertyChanged();
                    if (_preferences != null)
                    {
                        _preferences.VerifyFileIntegrity = value;
                    }
                    OnPropertyChanged(nameof(QuickSettingsSummary));
                }
            }
        }

        private bool _isQuickSettingsExpanded = true;
        public bool IsQuickSettingsExpanded
        {
            get => _isQuickSettingsExpanded;
            set
            {
                if (SetProperty(ref _isQuickSettingsExpanded, value))
                {
                    _settingsService.Settings.IsQuickSettingsExpanded = value;
                    _settingsService.Save();
                }
            }
        }

        public string QuickSettingsSummary
        {
            get
            {
                var parts = new List<string>();
                if (CreateBackup) parts.Add("Backup");
                if (EmbedOriginalRaw) parts.Add("Embed RAW");
                if (VerifyFileIntegrity) parts.Add("Verify");
                if (AppendSuffix) parts.Add("Suffix");
                if (IsSubfolderOptionSupported && CreateSubfolder) parts.Add("Subfolder");
                if (AutoOpenOutputFolder) parts.Add("Open Folder");
                if (IsCaptureOneModeSelected)
                {
                    if (IsOpenInCaptureOneSupported && AutoOpenInCaptureOne) parts.Add("Capture One");
                }
                else
                {
                    if (IsOpenInLightroomSupported && AutoOpenInLightroom) parts.Add("Lightroom");
                }
                return parts.Count > 0 ? string.Join(" • ", parts) : "Default";
            }
        }

        public void ShowSplashAd() => _adService.ShowSplashAd();

        public bool LosslessCompression
        {
            get => _licenseService.IsPro && _settingsService.Settings.LosslessCompression;
            set
            {
                if (value && !_licenseService.IsPro)
                {
                    OnPropertyChanged(nameof(LosslessCompression));
                    return;
                }

                if (_settingsService.Settings.LosslessCompression != value)
                {
                    _settingsService.Settings.LosslessCompression = value;
                    _settingsService.Save();
                    OnPropertyChanged();
                    if (_preferences != null)
                    {
                        _preferences.LosslessCompression = value;
                    }
                }
            }
        }

        public string OverallStatusText
        {
            get
            {
                if (IsImporting)
                {
                    return !string.IsNullOrEmpty(ImportStatusText) ? ImportStatusText : LocalizationManager.Tr("ImportingPhotos");
                }
                if (IsProcessing)
                {
                    int done = Files.Count(f => f.IsCompleted || f.IsError || f.ProcessingState == FileProcessingState.Skipped || (f.Status != null && f.Status != "Pending"));
                    return LocalizationManager.TrFormat("ProcessingPhotoCount", Math.Min(done + 1, Files.Count), Files.Count);
                }
                if (!HasFiles)
                {
                    return LocalizationManager.Tr("Ready");
                }
                int pendingCount = Files.Count(f => f.ProcessingState == FileProcessingState.Pending);
                int successCount = Files.Count(f => f.IsCompleted);
                int errorCount = Files.Count(f => f.IsError);

                if (pendingCount == 0 && (successCount > 0 || errorCount > 0))
                {
                    if (errorCount == 0)
                    {
                        return LocalizationManager.TrFormat("AllPhotosConvertedSuccess", successCount);
                    }
                    if (successCount > 0)
                    {
                        return LocalizationManager.TrFormat("PhotosConvertedWithFailures", successCount, Files.Count, errorCount);
                    }
                    return LocalizationManager.TrFormat("AllPhotosConversionFailed", errorCount);
                }

                if (Files.Count == 1)
                {
                    return LocalizationManager.TrFormat("PhotoInQueueSingle", Files.Count, pendingCount);
                }
                return LocalizationManager.TrFormat("PhotosInQueue", Files.Count, pendingCount);
            }
        }

        public string OverallStatusDotColor
        {
            get
            {
                if (IsProcessing) return "#31A8FF";
                if (!HasFiles) return "#A5D5B7";
                int pendingCount = Files.Count(f => f.ProcessingState == FileProcessingState.Pending);
                int errorCount = Files.Count(f => f.IsError);
                int successCount = Files.Count(f => f.IsCompleted);

                if (pendingCount == 0 && (successCount > 0 || errorCount > 0))
                {
                    if (errorCount > 0 && successCount == 0) return "#E74C3C";
                    if (errorCount > 0) return "#F39C12";
                    return "#01D701";
                }
                return "#A5D5B7";
            }
        }

        public string ProgressSummaryText
        {
            get
            {
                if (!HasFiles) return string.Empty;
                int done = Files.Count(f => f.Status == "✔");
                int errorCount = Files.Count(f => f.IsError || (f.Status != null && f.Status.StartsWith("Error", StringComparison.OrdinalIgnoreCase)));
                int pendingCount = Files.Count(f => f.Status == "Pending");

                if (IsProcessing || ProgressValue > 0 || (Files.Count > 0 && pendingCount < Files.Count))
                {
                    if (errorCount > 0)
                        return $"{done} / {Files.Count} completed ({errorCount} failed)";
                    return $"{done} / {Files.Count} completed";
                }
                long totalBytes = Files.Sum(f => f.FileSizeBytes);
                if (totalBytes > 0)
                {
                    if (totalBytes >= 1024L * 1024 * 1024)
                        return $"{totalBytes / (1024.0 * 1024.0 * 1024.0):F1} GB";
                    if (totalBytes >= 1024 * 1024)
                        return $"{totalBytes / (1024.0 * 1024.0):F1} MB";
                    if (totalBytes >= 1024)
                        return $"{totalBytes / 1024.0:F1} KB";
                    return $"{totalBytes} B";
                }
                return $"{Files.Count} items";
            }
        }

        private string? _lastFailureLogPath;
        public string? LastFailureLogPath
        {
            get => _lastFailureLogPath;
            set
            {
                if (SetProperty(ref _lastFailureLogPath, value))
                {
                    OnPropertyChanged(nameof(HasFailureLog));
                }
            }
        }

        public bool HasFailureLog => !string.IsNullOrEmpty(LastFailureLogPath) && File.Exists(LastFailureLogPath);

        public void RefreshSettings()
        {
            _licenseService.SyncFromSettings();
            _createBackup = _settingsService.Settings.BackupOriginalFile;
            OnPropertyChanged(nameof(CreateBackup));
            OnPropertyChanged(nameof(IsPro));
            OnPropertyChanged(nameof(LosslessCompression));
            OnPropertyChanged(nameof(AvatarInitials));
            OnPropertyChanged(nameof(CanProcess));
            OnPropertyChanged(nameof(CanClear));
            OnPropertyChanged(nameof(AppendSuffix));
            OnPropertyChanged(nameof(Suffix));
            OnPropertyChanged(nameof(SuffixPreview));
            OnPropertyChanged(nameof(SuffixLabelContent));
            OnPropertyChanged(nameof(IsSubfolderOptionSupported));
            OnPropertyChanged(nameof(CreateSubfolder));
            OnPropertyChanged(nameof(SubfolderUseOriginalName));
            OnPropertyChanged(nameof(SubfolderSuffix));
            OnPropertyChanged(nameof(SubfolderCustomName));
            OnPropertyChanged(nameof(SubfolderPreview));
            OnPropertyChanged(nameof(AutoOpenInLightroom));
            OnPropertyChanged(nameof(IsOpenInLightroomSupported));
            OnPropertyChanged(nameof(AutoOpenOutputFolder));
            OnPropertyChanged(nameof(OverallStatusText));
            OnPropertyChanged(nameof(ProgressSummaryText));
            PhotoEditor.RefreshFromSettings();
            (ClearCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
            (ProcessCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
        }

        public void UpdateLayoutMode(double width, double height)
        {
            if (double.IsNaN(width) || double.IsInfinity(width) || width <= 0) return;

            IsPhoneLayout = width < 650;
            IsTabletLayout = width >= 650 && width < 900;
            IsQueueFabMode = width < 920;
            if (!IsPhoneLayout)
            {
                IsMobileSidebarOpen = false;
            }
            if (!IsQueueFabMode)
            {
                IsQueueFabMenuOpen = false;
            }
            if (_selectedFile == null && Files.Count > 0)
            {
                SelectedFile = Files[0];
            }
        }

        // In-App Modal / Bottom Sheet Support for Mobile & Desktop
        private bool _isModalOpen;
        public bool IsModalOpen
        {
            get => _isModalOpen;
            set
            {
                if (SetProperty(ref _isModalOpen, value))
                {
                    OnPropertyChanged(nameof(IsBottomSheetOpen));
                    OnPropertyChanged(nameof(IsPreferencesModal));
                    OnPropertyChanged(nameof(IsAboutModal));
                    OnPropertyChanged(nameof(IsCameraPickerModal));
                    OnPropertyChanged(nameof(IsConflictModal));
                    OnPropertyChanged(nameof(IsMessageModal));
                    OnPropertyChanged(nameof(IsFreeTierDelayModal));
                    OnPropertyChanged(nameof(IsBatchSummaryModal));
                    OnPropertyChanged(nameof(IsUpdateAvailableModal));
                    OnPropertyChanged(nameof(ShowPhoneFloatingNav));
                }
            }
        }

        private string _modalType = "None";

        /// <summary>
        /// The modal About was opened from (currently only "Preferences"), so Back/Close
        /// returns to Settings instead of the main screen. Null for every other entry point.
        /// </summary>
        private string? _modalTypeBeforeAbout;

        public string ModalType
        {
            get => _modalType;
            set
            {
                if (SetProperty(ref _modalType, value))
                {
                    OnPropertyChanged(nameof(IsCameraPickerModal));
                    OnPropertyChanged(nameof(IsConflictModal));
                    OnPropertyChanged(nameof(IsPreferencesModal));
                    OnPropertyChanged(nameof(IsAboutModal));
                    OnPropertyChanged(nameof(IsMessageModal));
                    OnPropertyChanged(nameof(IsFreeTierDelayModal));
                    OnPropertyChanged(nameof(IsConfirmationModal));
                    OnPropertyChanged(nameof(IsBatchSummaryModal));
                    OnPropertyChanged(nameof(IsUpdateAvailableModal));
                    OnPropertyChanged(nameof(IsBottomSheetOpen));
                    OnPropertyChanged(nameof(ShowPhoneFloatingNav));
                }
            }
        }

        public bool IsCameraPickerModal => _modalType == "CameraPicker";
        public bool IsConflictModal => _modalType == "Conflict";
        public bool IsPreferencesModal => _modalType == "Preferences" && _isModalOpen;
        public bool IsAboutModal => _modalType == "About" && _isModalOpen;
        public bool IsMessageModal => _modalType == "Message";
        public bool IsConfirmationModal => _modalType == "Confirmation";
        public bool IsFreeTierDelayModal => _modalType == "FreeTierDelay";
        public bool IsBatchSummaryModal => _modalType == "BatchSummary";
        public bool IsUpdateAvailableModal => _modalType == "UpdateAvailable";
        public bool IsBottomSheetOpen => _isModalOpen && (IsCameraPickerModal || IsConflictModal || IsMessageModal || IsConfirmationModal || IsFreeTierDelayModal || IsBatchSummaryModal || IsUpdateAvailableModal);

        /// <summary>
        /// One queued modal request. Each request owns its completion so a request can never be
        /// lost (and its awaiter never hang) when another modal is requested meanwhile.
        /// </summary>
        private sealed class QueuedModal
        {
            public QueuedModal(Action show) => Show = show;

            public Action Show { get; }

            public TaskCompletionSource<bool> Completion { get; } =
                new(TaskCreationOptions.RunContinuationsAsynchronously);

            /// <summary>A superseded request that has not been shown yet; skipped when dequeued.</summary>
            public bool IsCancelled { get; set; }
        }

        private readonly Queue<QueuedModal> _modalQueue = new();
        private QueuedModal? _activeQueuedModal;
        private QueuedModal? _freeTierDelayRequest;

        private string _modalTitle = string.Empty;
        public string ModalTitle
        {
            get => _modalTitle;
            set => SetProperty(ref _modalTitle, value);
        }

        private string _modalMessage = string.Empty;
        public string ModalMessage
        {
            get => _modalMessage;
            set => SetProperty(ref _modalMessage, value);
        }

        private string _conflictFilePath = string.Empty;
        public string ConflictFilePath
        {
            get => _conflictFilePath;
            set
            {
                if (SetProperty(ref _conflictFilePath, value))
                {
                    OnPropertyChanged(nameof(ConflictFileName));
                    OnPropertyChanged(nameof(ConflictDirectoryPath));
                }
            }
        }

        public string ConflictFileName => Path.GetFileName(_conflictFilePath);
        public string ConflictDirectoryPath => !string.IsNullOrEmpty(_conflictFilePath) ? (Path.GetDirectoryName(_conflictFilePath) ?? string.Empty) : string.Empty;

        private bool _conflictApplyToAll;
        public bool ConflictApplyToAll
        {
            get => _conflictApplyToAll;
            set => SetProperty(ref _conflictApplyToAll, value);
        }

        private TaskCompletionSource<FileConflictResolution>? _conflictTcs;

        private PreferencesViewModel? _preferences;
        public PreferencesViewModel Preferences
        {
            get => _preferences ??= new PreferencesViewModel(_settingsService, _licenseService, updateService: null, dialogService: _dialogService, cameraCapabilitiesProvider: () => Camera.CurrentVideoCapabilities);
            set => SetProperty(ref _preferences, value);
        }

        private string _modalIcon = "✔";
        public string ModalIcon
        {
            get => _modalIcon;
            set => SetProperty(ref _modalIcon, value);
        }

        private IBrush _modalIconColor = new ImmutableSolidColorBrush(Color.Parse("#00C781"));
        public IBrush ModalIconColor
        {
            get => _modalIconColor;
            set => SetProperty(ref _modalIconColor, value);
        }

        private IBrush _modalBadgeBackground = new ImmutableSolidColorBrush(Color.FromArgb(40, 0, 199, 129));
        public IBrush ModalBadgeBackground
        {
            get => _modalBadgeBackground;
            set => SetProperty(ref _modalBadgeBackground, value);
        }

        public void ShowMessageModal(string title, string message, bool isSuccess = true)
        {
            void Action()
            {
                ModalTitle = title;
                ModalMessage = message;
                ModalType = "Message";

                if (title.Contains("Free Tier", StringComparison.OrdinalIgnoreCase) ||
                    title.Contains("Cooldown", StringComparison.OrdinalIgnoreCase))
                {
                    ModalIcon = "⏳";
                    ModalIconColor = new SolidColorBrush(Color.Parse("#3498DB"));
                    ModalBadgeBackground = new SolidColorBrush(Color.FromArgb(40, 52, 152, 219));
                }
                else if (!isSuccess || title.Contains("Fail", StringComparison.OrdinalIgnoreCase) ||
                         title.Contains("Error", StringComparison.OrdinalIgnoreCase))
                {
                    ModalIcon = "✕";
                    ModalIconColor = new SolidColorBrush(Color.Parse("#E74C3C"));
                    ModalBadgeBackground = new SolidColorBrush(Color.FromArgb(40, 231, 76, 60));
                }
                else
                {
                    ModalIcon = "✔";
                    ModalIconColor = new SolidColorBrush(Color.Parse("#00C781"));
                    ModalBadgeBackground = new SolidColorBrush(Color.FromArgb(40, 0, 199, 129));
                }

                OnPropertyChanged(nameof(CanOpenInLightroom));
                OnPropertyChanged(nameof(CanOpenInCaptureOne));
                OnPropertyChanged(nameof(CanOpenOutputFolder));
                OnPropertyChanged(nameof(OpenOutputFolderButtonClass));
                IsModalOpen = true;
            }

            if (Avalonia.Application.Current == null || Dispatcher.UIThread.CheckAccess())
            {
                Action();
            }
            else
            {
                Dispatcher.UIThread.Post(Action);
            }
        }

        private string _batchSummaryPhotosCountText = string.Empty;
        public string BatchSummaryPhotosCountText
        {
            get => _batchSummaryPhotosCountText;
            set => SetProperty(ref _batchSummaryPhotosCountText, value);
        }

        private string _batchSummaryDurationText = string.Empty;
        public string BatchSummaryDurationText
        {
            get => _batchSummaryDurationText;
            set => SetProperty(ref _batchSummaryDurationText, value);
        }

        private string _batchSummarySpeedText = string.Empty;
        public string BatchSummarySpeedText
        {
            get => _batchSummarySpeedText;
            set => SetProperty(ref _batchSummarySpeedText, value);
        }

        private string _batchSummaryVolumeText = string.Empty;
        public string BatchSummaryVolumeText
        {
            get => _batchSummaryVolumeText;
            set => SetProperty(ref _batchSummaryVolumeText, value);
        }

        private string _batchSummaryBadgeText = string.Empty;
        public string BatchSummaryBadgeText
        {
            get => _batchSummaryBadgeText;
            set => SetProperty(ref _batchSummaryBadgeText, value);
        }

        private string _batchSummaryNoticeText = string.Empty;
        public string BatchSummaryNoticeText
        {
            get => _batchSummaryNoticeText;
            set => SetProperty(ref _batchSummaryNoticeText, value);
        }

        public string BatchSummaryTargetModeText => IsCaptureOneModeSelected ? "Capture One (RAF)" : "Lightroom (DNG)";

        public void ShowBatchSummaryModal(int totalCount, int successCount, TimeSpan duration, long totalBytes, bool hasErrors, int skippedCount = 0)
        {
            EnqueueModal(new QueuedModal(
                () => PopulateBatchSummaryModal(totalCount, successCount, duration, totalBytes, hasErrors, skippedCount)));
        }

        private void PopulateBatchSummaryModal(int totalCount, int successCount, TimeSpan duration, long totalBytes, bool hasErrors, int skippedCount)
        {
            void Action()
            {
                ModalType = "BatchSummary";
                ModalTitle = LocalizationManager.Tr("BatchCompleteTitle");

                int errorCount = Math.Max(0, totalCount - successCount - skippedCount);

                if (skippedCount == totalCount && totalCount > 0)
                {
                    BatchSummaryPhotosCountText = LocalizationManager.TrFormat("AllPhotosSkipped", totalCount);
                    BatchSummaryBadgeText = LocalizationManager.Tr("AllPhotosSkippedBadge");
                    ModalIcon = "ℹ";
                    ModalIconColor = new SolidColorBrush(Color.Parse("#3498DB"));
                    ModalBadgeBackground = new SolidColorBrush(Color.FromArgb(40, 52, 152, 219));
                    BatchSummaryNoticeText = LocalizationManager.Tr("BatchNoticeAllSkipped");
                }
                else if (errorCount == 0 && !hasErrors)
                {
                    if (skippedCount > 0)
                    {
                        BatchSummaryPhotosCountText = LocalizationManager.TrFormat("PhotosConvertedWithSkipped", successCount, totalCount, skippedCount);
                    }
                    else
                    {
                        BatchSummaryPhotosCountText = LocalizationManager.TrFormat("PhotosConvertedCount", successCount, totalCount);
                    }

                    BatchSummaryBadgeText = LocalizationManager.Tr("AllPhotosConverted");
                    ModalIcon = "✔";
                    ModalIconColor = new SolidColorBrush(Color.Parse("#00C781"));
                    ModalBadgeBackground = new SolidColorBrush(Color.FromArgb(40, 0, 199, 129));
                    BatchSummaryNoticeText = IsCaptureOneModeSelected
                        ? LocalizationManager.Tr("BatchNoticeRafReady")
                        : LocalizationManager.Tr("BatchNoticeSuccess");
                }
                else
                {
                    if (skippedCount > 0)
                    {
                        BatchSummaryPhotosCountText = LocalizationManager.TrFormat("PhotosConvertedWithSkippedAndFailures", successCount, totalCount, skippedCount, errorCount);
                    }
                    else
                    {
                        BatchSummaryPhotosCountText = LocalizationManager.TrFormat("PhotosConvertedWithFailures", successCount, totalCount, errorCount);
                    }

                    BatchSummaryBadgeText = LocalizationManager.Tr("CompletedWithWarnings");
                    ModalIcon = "⚠";
                    ModalIconColor = new SolidColorBrush(Color.Parse("#E67E22"));
                    ModalBadgeBackground = new SolidColorBrush(Color.FromArgb(40, 230, 126, 34));
                    BatchSummaryNoticeText = LocalizationManager.Tr("BatchNoticeWarnings");
                }

                if (duration.TotalSeconds < 60)
                {
                    BatchSummaryDurationText = $"{duration.TotalSeconds:F1}s";
                }
                else
                {
                    BatchSummaryDurationText = $"{(int)duration.TotalMinutes}m {duration.Seconds}s";
                }

                double photosPerSec = duration.TotalSeconds > 0 ? successCount / duration.TotalSeconds : successCount;
                BatchSummarySpeedText = $"{photosPerSec:F1} photos/s";

                if (totalBytes >= 1024L * 1024 * 1024)
                {
                    BatchSummaryVolumeText = $"{(totalBytes / (1024.0 * 1024.0 * 1024.0)):F2} GB";
                }
                else
                {
                    BatchSummaryVolumeText = $"{(totalBytes / (1024.0 * 1024.0)):F1} MB";
                }

                OnPropertyChanged(nameof(BatchSummaryTargetModeText));
                OnPropertyChanged(nameof(CanOpenOutputFolder));
                OnPropertyChanged(nameof(CanOpenInLightroom));
                OnPropertyChanged(nameof(CanOpenInCaptureOne));
                OnPropertyChanged(nameof(OpenOutputFolderButtonClass));
                IsModalOpen = true;
            }

            if (Avalonia.Application.Current == null || Dispatcher.UIThread.CheckAccess())
            {
                Action();
            }
            else
            {
                Dispatcher.UIThread.Post(Action);
            }
        }

        public void ShowPreferencesModal(string? sectionId = null)
        {
            void Action()
            {
                if (Preferences == null)
                {
                    Preferences = new PreferencesViewModel(_settingsService, _licenseService, updateService: null, dialogService: _dialogService, cameraCapabilitiesProvider: () => Camera.CurrentVideoCapabilities);
                }
                else
                {
                    Preferences.RefreshFromSettings();
                }

                Preferences.CloseAction = ok =>
                {
                    // Closing Settings must not be undone by a pending About restore.
                    _modalTypeBeforeAbout = null;
                    RefreshSettings();
                    RefreshCaptureOneModeState();
                    CloseModal();
                };
                // Deep links open the nested section directly; a normal open always
                // starts on the section list, even after closing from a detail.
                if (string.IsNullOrWhiteSpace(sectionId) || !Preferences.TryOpenSection(sectionId))
                {
                    Preferences.ResetSectionNavigation();
                }
                ModalTitle = "Settings";
                ModalType = "Preferences";
                IsMobileAddMenuOpen = false;
                IsModalOpen = true;
            }

            if (Avalonia.Application.Current == null || Dispatcher.UIThread.CheckAccess())
            {
                Action();
            }
            else
            {
                Dispatcher.UIThread.Post(Action);
            }
        }

        public void ShowAboutModal()
        {
            void Action()
            {
                // Opened from Settings: keep the Settings modal underneath so closing
                // About returns there (and staged Settings edits are not reloaded away).
                _modalTypeBeforeAbout = IsPreferencesModal ? "Preferences" : null;
                ModalTitle = "About Fujifier";
                ModalType = "About";
                IsMobileAddMenuOpen = false;
                IsModalOpen = true;
            }

            if (Avalonia.Application.Current == null || Dispatcher.UIThread.CheckAccess())
            {
                Action();
            }
            else
            {
                Dispatcher.UIThread.Post(Action);
            }
        }

        private TaskCompletionSource<bool>? _confirmationTcs;
        private string _confirmationConfirmText = string.Empty;
        public string ConfirmationConfirmText
        {
            get => _confirmationConfirmText;
            set => SetProperty(ref _confirmationConfirmText, value);
        }

        private string _confirmationCancelText = string.Empty;
        public string ConfirmationCancelText
        {
            get => _confirmationCancelText;
            set => SetProperty(ref _confirmationCancelText, value);
        }

        public Task<bool> ShowConfirmationModalAsync(string title, string message, string? confirmText = null, string? cancelText = null)
        {
            var tcs = new TaskCompletionSource<bool>();
            _confirmationTcs = tcs;

            void Action()
            {
                ModalTitle = string.IsNullOrWhiteSpace(title) ? LocalizationManager.Tr("Warning") : title;
                ModalMessage = message;
                ConfirmationConfirmText = string.IsNullOrWhiteSpace(confirmText) ? LocalizationManager.Tr("Done") : confirmText;
                ConfirmationCancelText = string.IsNullOrWhiteSpace(cancelText) ? LocalizationManager.Tr("Cancel") : cancelText;
                ModalIcon = "⚠";
                ModalIconColor = new SolidColorBrush(Color.Parse("#E74C3C"));
                ModalBadgeBackground = new SolidColorBrush(Color.FromArgb(40, 231, 76, 60));
                ModalType = "Confirmation";
                IsModalOpen = true;
            }

            if (Avalonia.Application.Current == null || Dispatcher.UIThread.CheckAccess())
            {
                Action();
            }
            else
            {
                Dispatcher.UIThread.Post(Action);
            }

            return tcs.Task;
        }

        public void ResolveConfirmation(bool confirmed)
        {
            IsModalOpen = false;
            ModalType = "None";
            _confirmationTcs?.TrySetResult(confirmed);
            _confirmationTcs = null;
        }

        public Task<FileConflictResolution> ShowConflictModalAsync(string filePath)
        {
            var desktopLifetime = Avalonia.Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime;
            var singleViewLifetime = Avalonia.Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.ISingleViewApplicationLifetime;
            if (desktopLifetime?.MainWindow == null && singleViewLifetime?.MainView == null)
            {
                return Task.FromResult(new FileConflictResolution(ConflictChoice.Skip, false));
            }

            var tcs = new TaskCompletionSource<FileConflictResolution>();
            _conflictTcs = tcs;

            Dispatcher.UIThread.Post(() =>
            {
                ConflictFilePath = filePath;
                ConflictApplyToAll = false;
                ModalTitle = LocalizationManager.Tr("FileConflictTitle");
                ModalType = "Conflict";
                IsModalOpen = true;
            });

            return tcs.Task;
        }

        public void ResolveConflict(ConflictChoice choice, bool applyToAll)
        {
            IsModalOpen = false;
            ModalType = "None";
            _conflictTcs?.TrySetResult(new FileConflictResolution(choice, applyToAll));
            _conflictTcs = null;
        }

        private TaskCompletionSource<bool>? _freeTierDelayTcs;
        private DispatcherTimer? _delayTimer;
        private int _delayRemainingSeconds = 15;
        private bool _canDismissModal = true;
        private bool _isDelayUnlocked = false;
        private string _delayStatusText = "Cooldown active: 15s remaining...";
        private string _delayDismissButtonText = "Continue with Free Version (15s)";
        private double _delayProgressBarValue = 0;
        private bool _isDelayKeyInputVisible = false;
        private string _delayLicenseKey = string.Empty;
        private string _delayLicenseError = string.Empty;

        public int DelayTotalSeconds => _licenseService?.DelaySeconds ?? 15;

        public bool CanDismissModal
        {
            get => _canDismissModal;
            set => SetProperty(ref _canDismissModal, value);
        }

        public bool IsDelayUnlocked
        {
            get => _isDelayUnlocked;
            set => SetProperty(ref _isDelayUnlocked, value);
        }

        public int DelayRemainingSeconds
        {
            get => _delayRemainingSeconds;
            set => SetProperty(ref _delayRemainingSeconds, value);
        }

        public double DelayProgressBarValue
        {
            get => _delayProgressBarValue;
            set => SetProperty(ref _delayProgressBarValue, value);
        }

        public string DelayStatusText
        {
            get => _delayStatusText;
            set => SetProperty(ref _delayStatusText, value);
        }

        public string DelayDismissButtonText
        {
            get => _delayDismissButtonText;
            set => SetProperty(ref _delayDismissButtonText, value);
        }

        public bool IsDelayKeyInputVisible
        {
            get => _isDelayKeyInputVisible;
            set => SetProperty(ref _isDelayKeyInputVisible, value);
        }

        public string DelayLicenseKey
        {
            get => _delayLicenseKey;
            set => SetProperty(ref _delayLicenseKey, value);
        }

        public string DelayLicenseError
        {
            get => _delayLicenseError;
            set
            {
                if (SetProperty(ref _delayLicenseError, value))
                {
                    OnPropertyChanged(nameof(HasDelayLicenseError));
                }
            }
        }

        public bool HasDelayLicenseError => !string.IsNullOrWhiteSpace(_delayLicenseError);

        public Task<bool> ShowFreeTierDelayModalAsync(ILicenseService licenseService, bool isPostConversion = false)
        {
            if (licenseService.IsPro)
            {
                return Task.FromResult(true);
            }

            // Supersede a delay that is queued but not shown yet: complete its awaiter instead of
            // silently dropping it. An already visible delay keeps running and the new one queues.
            var previous = _freeTierDelayRequest;
            if (previous != null && !ReferenceEquals(previous, _activeQueuedModal))
            {
                previous.IsCancelled = true;
                previous.Completion.TrySetResult(licenseService.IsPro);
            }
            else if (previous == null && _freeTierDelayTcs != null)
            {
                // Stale completion from an older flow: stop its countdown and never leave its awaiter hanging.
                _delayTimer?.Stop();
                _delayTimer = null;
                _freeTierDelayTcs.TrySetResult(licenseService.IsPro);
            }

            var request = new QueuedModal(() => ShowFreeTierDelayCore(licenseService, isPostConversion));
            _freeTierDelayRequest = request;
            _freeTierDelayTcs = request.Completion;
            EnqueueModal(request);
            return request.Completion.Task;
        }

        private void ShowFreeTierDelayCore(ILicenseService licenseService, bool isPostConversion)
        {
            void Action()
            {
                int totalDelay = licenseService.DelaySeconds;
                ModalTitle = isPostConversion ? "Conversion Finished (Free Tier)" : "Fujifier Free Tier";
                ModalMessage = isPostConversion
                    ? $"Your photos have been processed! Under the Free tier, a {totalDelay}-second cooldown is required after conversions. Upgrade to Fujifier Pro to enjoy instant batch processing, unlimited queues, and all pro features."
                    : $"You are currently using the Free tier of Fujifier. Free version is limited to 10 photos per queue with a {totalDelay}-second cooldown timer. Upgrade to Fujifier Pro to enjoy unlimited batch processing, instant execution, and all pro features!";
                ModalIcon = "⏳";
                ModalType = "FreeTierDelay";
                CanDismissModal = false;
                IsDelayUnlocked = false;
                IsDelayKeyInputVisible = false;
                DelayLicenseKey = string.Empty;
                DelayLicenseError = string.Empty;
                DelayRemainingSeconds = totalDelay;
                DelayProgressBarValue = 0;
                DelayStatusText = LocalizationManager.TrFormat("CooldownActive", totalDelay);
                DelayDismissButtonText = $"{LocalizationManager.Tr("ContinueWithFreeVersion")} ({totalDelay}s)";

                _delayTimer?.Stop();
                _delayTimer = new DispatcherTimer
                {
                    Interval = TimeSpan.FromSeconds(1)
                };
                _delayTimer.Tick += (s, e) =>
                {
                    if (licenseService.IsPro)
                    {
                        _delayTimer?.Stop();
                        IsDelayUnlocked = true;
                        CanDismissModal = true;
                        DelayStatusText = "Pro license active.";
                        DelayDismissButtonText = "Start Using Fujifier Pro";
                        DelayProgressBarValue = totalDelay;
                        return;
                    }

                    DelayRemainingSeconds--;
                    if (DelayRemainingSeconds > 0)
                    {
                        DelayProgressBarValue = totalDelay - DelayRemainingSeconds;
                        DelayStatusText = LocalizationManager.TrFormat("CooldownActive", DelayRemainingSeconds);
                        DelayDismissButtonText = $"{LocalizationManager.Tr("ContinueWithFreeVersion")} ({DelayRemainingSeconds}s)";
                    }
                    else
                    {
                        _delayTimer?.Stop();
                        CanDismissModal = true;
                        DelayProgressBarValue = totalDelay;
                        DelayStatusText = LocalizationManager.Tr("CooldownFinished");
                        DelayDismissButtonText = LocalizationManager.Tr("ContinueWithFreeVersion");
                    }
                };

                _delayTimer.Start();
                IsModalOpen = true;
            }

            if (Avalonia.Application.Current == null || Dispatcher.UIThread.CheckAccess())
            {
                Action();
            }
            else
            {
                Dispatcher.UIThread.Post(Action);
            }
        }

        private async Task ExecuteDelayGoogleSignInAsync()
        {
            DelayStatusText = "Signing in with Google...";
            var result = await _licenseService.LoginWithGoogleOAuthAsync(msg =>
            {
                DelayStatusText = msg;
            });

            if (result.Success && _licenseService.IsPro)
            {
                _delayTimer?.Stop();
                IsDelayUnlocked = true;
                CanDismissModal = true;
                ModalTitle = "✔ Pro Unlocked!";
                ModalMessage = "Welcome to Fujifier Pro! All tier limits, countdown delays, and advertisements have been removed permanently.";
                DelayStatusText = "Pro license active.";
                DelayDismissButtonText = "Start Using Fujifier Pro";
                DelayProgressBarValue = _licenseService?.DelaySeconds ?? 15;
                IsDelayKeyInputVisible = false;
                RefreshSettings();
            }
            else if (result.Success)
            {
                DelayStatusText = result.ErrorMessage ?? "Signed in. No active Pro license found on fujifier.cc.";
            }
            else
            {
                DelayStatusText = result.ErrorMessage ?? "Google Sign-In failed.";
            }
        }

        private async Task ExecuteDelayActivateKeyAsync()
        {
            string key = DelayLicenseKey?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(key))
            {
                DelayLicenseError = "Please enter a valid license key.";
                return;
            }

            var result = await _licenseService.ActivateLicenseKeyAsync(key);
            if (result.Success)
            {
                _delayTimer?.Stop();
                IsDelayUnlocked = true;
                CanDismissModal = true;
                DelayLicenseError = string.Empty;
                ModalTitle = "✔ Pro Unlocked!";
                ModalMessage = "Thank you for upgrading to Fujifier Pro! All tier limits, countdown delays, and advertisements have been removed permanently.";
                DelayStatusText = "License active.";
                DelayDismissButtonText = "Start Using Fujifier Pro";
                DelayProgressBarValue = _licenseService?.DelaySeconds ?? 15;
                IsDelayKeyInputVisible = false;
                RefreshSettings();
            }
            else
            {
                DelayLicenseError = result.ErrorMessage ?? "Invalid license key.";
            }
        }

        private string _updateVersionText = string.Empty;
        public string UpdateVersionText
        {
            get => _updateVersionText;
            set
            {
                if (SetProperty(ref _updateVersionText, value))
                {
                    OnPropertyChanged(nameof(HasUpdateVersion));
                }
            }
        }

        public bool HasUpdateVersion => !string.IsNullOrWhiteSpace(_updateVersionText);

        private string _updateGooglePlayUrl = "https://play.google.com/store/apps/details?id=com.ipweb.fujifier";
        public string UpdateGooglePlayUrl
        {
            get => _updateGooglePlayUrl;
            set => SetProperty(ref _updateGooglePlayUrl, value);
        }

        private string _updateGitHubUrl = "https://github.com/ip-web/Fujifier/releases/latest";
        public string UpdateGitHubUrl
        {
            get => _updateGitHubUrl;
            set => SetProperty(ref _updateGitHubUrl, value);
        }

        public async Task ShowUpdateAvailableModalAsync(UpdateInfo updateInfo)
        {
            if (updateInfo == null) return;

            // If a free-tier delay modal is currently active/counting down, wait until the timer has run out
            // and the user has completed or dismissed the delay modal before presenting the update dialog.
            if (IsFreeTierDelayModal || (_freeTierDelayTcs != null && !_freeTierDelayTcs.Task.IsCompleted))
            {
                while (IsFreeTierDelayModal && DelayRemainingSeconds > 0)
                {
                    await Task.Delay(500);
                }

                if (_freeTierDelayTcs != null && !_freeTierDelayTcs.Task.IsCompleted)
                {
                    await Task.WhenAny(_freeTierDelayTcs.Task, Task.Delay(60000));
                }

                await Task.Delay(400);
            }

            void Action()
            {
                ModalTitle = LocalizationManager.Tr("NewVersionAvailable");
                UpdateVersionText = $"v{updateInfo.VersionString}";
                ModalMessage = string.IsNullOrWhiteSpace(updateInfo.Title) || updateInfo.Title == updateInfo.VersionString
                    ? $"A new version of Fujifier is available: v{updateInfo.VersionString}.\nUpdate now to get the latest features and improvements."
                    : $"A new version of Fujifier is available: v{updateInfo.VersionString} ({updateInfo.Title}).\nUpdate now to get the latest features and improvements.";

                UpdateGooglePlayUrl = "https://play.google.com/store/apps/details?id=com.ipweb.fujifier";
                UpdateGitHubUrl = !string.IsNullOrWhiteSpace(updateInfo.ReleaseUrl)
                    ? updateInfo.ReleaseUrl
                    : "https://github.com/ip-web/Fujifier/releases/latest";

                ModalIcon = "🚀";
                ModalIconColor = new SolidColorBrush(Color.Parse("#3498DB"));
                ModalBadgeBackground = new SolidColorBrush(Color.FromArgb(40, 52, 152, 219));
                ModalType = "UpdateAvailable";
                IsModalOpen = true;
            }

            if (Avalonia.Application.Current == null || Dispatcher.UIThread.CheckAccess())
            {
                Action();
            }
            else
            {
                Dispatcher.UIThread.Post(Action);
            }
        }

        public void CloseModal()
        {
            if (ModalType == "FreeTierDelay" && !CanDismissModal)
            {
                return;
            }

            string closingType = ModalType;
            string? restoreModalType = closingType == "About" ? _modalTypeBeforeAbout : null;
            _modalTypeBeforeAbout = null;
            var closingQueued = _activeQueuedModal;

            if (closingType == "FreeTierDelay")
            {
                _delayTimer?.Stop();
                _delayTimer = null;
            }

            if (closingType == "Preferences")
            {
                App.ApplyTheme(_settingsService.Settings.ThemeMode);
            }
            IsModalOpen = false;
            IsMobileAddMenuOpen = false;
            ModalType = "None";

            if (restoreModalType == "Preferences" && Preferences != null)
            {
                // About was opened from Settings: put Settings back, without reloading it,
                // so Back/Close from About does not land on the main screen or drop edits.
                ModalType = "Preferences";
                ModalTitle = "Settings";
                IsModalOpen = true;
            }

            _conflictTcs?.TrySetResult(new FileConflictResolution(ConflictChoice.Skip, false));
            _conflictTcs = null;
            _confirmationTcs?.TrySetResult(false);
            _confirmationTcs = null;

            if (closingQueued != null)
            {
                _activeQueuedModal = null;
                // A summary resolves as dismissed; the cooldown resolves as unlocked only when Pro.
                closingQueued.Completion.TrySetResult(
                    closingType == "FreeTierDelay" && _licenseService.IsPro);

                if (ReferenceEquals(_freeTierDelayRequest, closingQueued))
                {
                    _freeTierDelayRequest = null;
                    _freeTierDelayTcs = null;
                }
            }

            OnPropertyChanged(nameof(CanOpenInLightroom));
            OnPropertyChanged(nameof(CanOpenInCaptureOne));
            OnPropertyChanged(nameof(CanOpenOutputFolder));
            OnPropertyChanged(nameof(OpenOutputFolderButtonClass));

            ShowNextQueuedModal();
        }

        /// <summary>Shows a request now, or queues it behind the modal that is currently open.</summary>
        private void EnqueueModal(QueuedModal request)
        {
            if (IsModalOpen)
            {
                _modalQueue.Enqueue(request);
                return;
            }

            ShowQueuedModal(request);
        }

        private void ShowQueuedModal(QueuedModal request)
        {
            if (request.IsCancelled)
            {
                request.Completion.TrySetResult(false);
                return;
            }

            _activeQueuedModal = request;
            request.Show();
        }

        /// <summary>Presents the next queued request after a modal closes. Shows at most one.</summary>
        private void ShowNextQueuedModal()
        {
            while (!IsModalOpen && _modalQueue.Count > 0)
            {
                var next = _modalQueue.Dequeue();
                if (next.IsCancelled)
                {
                    next.Completion.TrySetResult(false);
                    continue;
                }

                ShowQueuedModal(next);
                return;
            }
        }

        /// <summary>
        /// Camera gallery entry: opens the Library on the camera capture folder without
        /// registering that folder in the catalog, and remembers that Back returns to the camera.
        /// </summary>
        private void OpenCameraCaptureLibrary()
        {
            _libraryReturnsToCamera = true;
            IsCameraActive = false;
            Library.OpenScoped(CameraCaptureGalleryService.TryResolveCaptureDirectory(), LibraryScope.CameraFolder);
            IsLibraryOpen = true;
        }

        /// <summary>Closes the camera-scoped Library and reopens the live viewfinder.</summary>
        private void ExitCameraLibraryToCamera()
        {
            IsLibraryOpen = false;
            IsCameraActive = true;
        }

        /// <summary>
        /// Leaves the camera-scoped Library without reopening the camera (Editor, Convert or the
        /// Library tab). Clears the return-to-camera flag on every layout, not only phones.
        /// </summary>
        private void LeaveCameraLibraryScope()
        {
            _libraryReturnsToCamera = false;
            if (!Library.IsScopedView)
            {
                return;
            }

            if (IsLibraryOpen)
            {
                IsLibraryOpen = false;
            }
            else
            {
                Library.CloseScope();
            }
        }

        /// <summary>
        /// Handles back button or back gesture navigation (Android/mobile).
        /// Returns true if an open view/modal/drawer was handled (closed);
        /// returns false if already on the root main screen and ready for exit confirmation.
        /// </summary>
        public bool HandleBackAction()
        {
            // 0. If multi-selection mode is active, exit multi-selection mode
            if (IsMultiSelectMode)
            {
                ExitMultiSelectMode();
                return true;
            }

            // 0.1 A confirmation dialog sits above every screen (including the Library
            // viewer): Back must dismiss it, not the screen underneath.
            if (IsConfirmationModal)
            {
                ResolveConfirmation(false);
                return true;
            }

            // 0.5 If Camera viewfinder is active on mobile, close it cleanly
            if (IsCameraActive)
            {
                // The options sheet is modal over the viewfinder: Back dismisses it first and
                // stays on the camera. The recipe drawer is intentionally not modal, so it does
                // not get a Back step here.
                if (Camera.IsCameraOptionsOpen)
                {
                    Camera.IsCameraOptionsOpen = false;
                    return true;
                }

                IsCameraActive = false;
                return true;
            }

            // 0.7 Library photo viewer: dismiss the info sheet first, then the viewer itself.
            if (Library.Viewer.IsOpen)
            {
                if (Library.Viewer.IsInfoOpen)
                {
                    Library.Viewer.CloseInfoCommand.Execute(null);
                }
                else
                {
                    Library.Viewer.Close();
                }
                return true;
            }

            // 0.8 The Library was opened from the camera: Back returns to the viewfinder
            // (the viewer, if one was open, was closed above).
            if (IsLibraryOpen && _libraryReturnsToCamera)
            {
                ExitCameraLibraryToCamera();
                return true;
            }

            // 1. If Preferences modal (Settings) or About modal is open, close it and return to main screen
            if (IsPreferencesModal || IsAboutModal)
            {
                if (IsPreferencesModal && Preferences != null)
                {
                    // One Back step: a section detail pops to the section list; only
                    // the list step closes settings (with the usual Close semantics).
                    Preferences.HandleBackNavigation();
                }
                else
                {
                    CloseModal();
                }
                return true;
            }

            // 3. If any other modal is open (Message, CameraPicker, Conflict, FreeTierDelay, BatchSummary), close it
            if (IsModalOpen)
            {
                CloseModal();
                return true;
            }

            // 4. If mobile sidebar / options drawer is open, close it
            if (IsMobileSidebarOpen)
            {
                IsMobileSidebarOpen = false;
                return true;
            }

            // 5. If mobile add menu (FAB) is open, close it
            if (IsMobileAddMenuOpen)
            {
                IsMobileAddMenuOpen = false;
                return true;
            }

            // 6. If mobile Editor curve overlay, overflow popover, or inspector drawer is open, close it
            if (IsPhoneLayout && ShowPhoneEditorScreen)
            {
                if (PhotoEditor.IsMobileCurveEditorOpen)
                {
                    PhotoEditor.IsMobileCurveEditorOpen = false;
                    return true;
                }
                if (PhotoEditor.IsMobileOverflowOpen)
                {
                    PhotoEditor.IsMobileOverflowOpen = false;
                    return true;
                }
                if (PhotoEditor.IsMobileDrawerOpen && PhotoEditor.CloseMobileDrawerCommand.CanExecute(null))
                {
                    PhotoEditor.CloseMobileDrawerCommand.Execute(null);
                    return true;
                }
            }

            // 7. If full-screen mobile Library tab is active, return to previous tab
            if (IsPhoneLayout && IsLibraryOpen)
            {
                IsLibraryOpen = false;
                return true;
            }

            // At root main view
            return false;
        }

        public void ImportSharedFiles(IEnumerable<string> filePaths)
        {
            PostAsync(() => AddFilesAsync(filePaths));
        }

        public IReadOnlyList<string> GetAllBatchOutputFiles()
        {
            lock (_recentlyConvertedDngFiles)
            {
                var list = new List<string>(_recentlyConvertedDngFiles);
                foreach (var f in _batchExistingSkippedFiles)
                {
                    if (!list.Contains(f, StringComparer.OrdinalIgnoreCase) && File.Exists(f))
                    {
                        list.Add(f);
                    }
                }
                return list;
            }
        }

        public void OpenInLightroom(IReadOnlyList<string>? files = null)
        {
            IReadOnlyList<string> targetFiles;
            if (files == null)
            {
                targetFiles = GetAllBatchOutputFiles();
            }
            else
            {
                // The platform callback keeps going on another thread after awaits, while the
                // conversion batch keeps mutating the live list under this lock. Hand it a snapshot.
                lock (_recentlyConvertedDngFiles)
                {
                    targetFiles = new List<string>(files);
                }
            }

            if (targetFiles.Count == 0) return;

            if (PlatformOpenInLightroomCallback != null)
            {
                PlatformOpenInLightroomCallback(targetFiles);
            }
        }

        public void OpenInCaptureOne(IReadOnlyList<string>? files = null)
        {
            var targetFiles = files ?? GetAllBatchOutputFiles();
            if (targetFiles == null || targetFiles.Count == 0) return;

            if (PlatformOpenInCaptureOneCallback != null)
            {
                PlatformOpenInCaptureOneCallback(targetFiles);
                return;
            }

            CrossPlatformLauncher.OpenInCaptureOne(targetFiles);
        }

        public string? OutputFolderPath
        {
            get => IsMobile ? null : _outputFolderPath;
            set
            {
                if (IsMobile) return;
                string? resolved = value;
                if (!string.IsNullOrWhiteSpace(resolved) && (OperatingSystem.IsAndroid() || resolved.Contains("primary:") || resolved.StartsWith("/tree/")))
                {
                    resolved = DialogService.ResolveAndroidStoragePathString(resolved);
                }
                if (SetProperty(ref _outputFolderPath, resolved))
                {
                    _settingsService.Settings.CustomOutputFolder = resolved;
                    _settingsService.Save();
                    OnPropertyChanged(nameof(FormattedOutputFolderPath));
                    OnPropertyChanged(nameof(HasCustomOutputFolder));
                    OnPropertyChanged(nameof(OutputDestinationSummary));
                    OnPropertyChanged(nameof(SubfolderPreview));
                }
            }
        }

        public bool HasCustomOutputFolder => !IsMobile && !string.IsNullOrWhiteSpace(_outputFolderPath);

        public string FormattedOutputFolderPath =>
            IsMobile
                ? "Pictures/Fujifier"
                : (string.IsNullOrWhiteSpace(_outputFolderPath)
                    ? LocalizationManager.Tr("Optional")
                    : _outputFolderPath.Replace(Path.DirectorySeparatorChar.ToString(), "  >  "));

        private static bool HasActiveWindowOrView(Window? owner)
        {
            if (owner != null) return true;
            if (Avalonia.Application.Current == null) return false;
            if (Avalonia.Application.Current.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop && desktop.MainWindow != null)
                return true;
            if (Avalonia.Application.Current.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.ISingleViewApplicationLifetime singleView && singleView.MainView != null)
                return true;
            return false;
        }

        private bool _isConfirmingDisableBackup;

        public void SetCreateBackupDirect(bool value)
        {
            _createBackup = value;
            OnPropertyChanged(nameof(CreateBackup));
            OnPropertyChanged(nameof(QuickSettingsSummary));
        }

        public bool CreateBackup
        {
            get => IsMobile || _createBackup;
            set
            {
                if (IsMobile) return;
                if (_createBackup == value) return;

                if (!value && HasActiveWindowOrView(OwnerWindow) && !SuppressBackupConfirmation)
                {
                    if (_isConfirmingDisableBackup) return;
                    _isConfirmingDisableBackup = true;

                    PostAsync(async () =>
                    {
                        try
                        {
                            bool confirmed = await _dialogService.ShowConfirmationAsync(
                                OwnerWindow,
                                LocalizationManager.Tr("DisableBackupTitle"),
                                LocalizationManager.Tr("DisableBackupWarning"),
                                LocalizationManager.Tr("DisableBackupConfirm"),
                                LocalizationManager.Tr("DisableBackupCancel"));

                            if (confirmed)
                            {
                                _createBackup = false;
                                _settingsService.Settings.BackupOriginalFile = false;
                                _settingsService.Save();
                                if (_preferences != null)
                                {
                                    _preferences.SetBackupOriginalFileDirect(false);
                                }
                            }
                            else
                            {
                                // User clicked "Keep Backup" -> keep the backup enabled. The toggle
                                // already moved visually, so the property notification below puts it back.
                                _createBackup = true;
                                _settingsService.Settings.BackupOriginalFile = true;
                                _settingsService.Save();
                                if (_preferences != null)
                                {
                                    _preferences.SetBackupOriginalFileDirect(true);
                                }
                            }
                        }
                        finally
                        {
                            _isConfirmingDisableBackup = false;
                            // Also resynchronizes the toggle if the dialog threw before changing anything.
                            OnPropertyChanged(nameof(CreateBackup));
                            OnPropertyChanged(nameof(QuickSettingsSummary));
                        }
                    });
                    return;
                }

                _createBackup = value;
                _settingsService.Settings.BackupOriginalFile = value;
                _settingsService.Save();
                if (_preferences != null)
                {
                    _preferences.SetBackupOriginalFileDirect(value);
                }
                OnPropertyChanged(nameof(CreateBackup));
                OnPropertyChanged(nameof(QuickSettingsSummary));
            }
        }

        public bool IsProcessing
        {
            get => _isProcessing;
            private set
            {
                if (SetProperty(ref _isProcessing, value))
                {
                    OnPropertyChanged(nameof(CanProcess));
                    OnPropertyChanged(nameof(CanClear));
                    OnPropertyChanged(nameof(ProcessButtonContent));
                    OnPropertyChanged(nameof(ProcessButtonIcon));
                    OnPropertyChanged(nameof(ProcessButtonTooltip));
                    OnPropertyChanged(nameof(ProcessButtonForegroundBrush));
                    OnPropertyChanged(nameof(OverallStatusText));
                    OnPropertyChanged(nameof(ProgressSummaryText));
                    OnPropertyChanged(nameof(ActiveStep));
                    OnPropertyChanged(nameof(IsStep1Current));
                    OnPropertyChanged(nameof(IsStep2Current));
                    OnPropertyChanged(nameof(IsStep3Current));
                    OnPropertyChanged(nameof(IsStep4Current));
                    (ClearCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
                    (ProcessCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
                    (StopCommand as RelayCommand)?.NotifyCanExecuteChanged();
                }
            }
        }

        private bool _isImporting;
        public bool IsImporting
        {
            get => _isImporting;
            private set
            {
                if (SetProperty(ref _isImporting, value))
                {
                    OnPropertyChanged(nameof(OverallStatusText));
                }
            }
        }

        private double _importProgress;
        public double ImportProgress
        {
            get => _importProgress;
            private set
            {
                if (SetProperty(ref _importProgress, value))
                {
                    OnPropertyChanged(nameof(ImportPercentText));
                }
            }
        }

        private string _importStatusText = string.Empty;
        public string ImportStatusText
        {
            get => _importStatusText;
            private set
            {
                if (SetProperty(ref _importStatusText, value))
                {
                    OnPropertyChanged(nameof(OverallStatusText));
                }
            }
        }

        public string ImportPercentText => $"{(int)_importProgress}%";

        public bool IsLoading
        {
            get => _isLoading;
            private set => SetProperty(ref _isLoading, value);
        }

        public bool HasFiles => Files.Count > 0;

        public bool CanProcess => !IsProcessing && Files.Any(f => f.Status == "Pending");

        public bool CanClear => !IsProcessing && Files.Count > 0;

        public string ProcessButtonContent => LocalizationManager.Tr("Process");

        public const string SparkleIconData = "M 10 1 L 12.5 7.5 L 19 10 L 12.5 12.5 L 10 19 L 7.5 12.5 L 1 10 L 7.5 7.5 Z M 17 13 L 18.2 16.2 L 21.5 17.5 L 18.2 18.8 L 17 22 L 15.8 18.8 L 12.5 17.5 L 15.8 16.2 Z";
        public const string StopIconData = "M 5 5 H 19 V 19 H 5 Z";

        public string ProcessButtonIcon => SparkleIconData;

        public string ProcessButtonTooltip => LocalizationManager.Tr("TooltipProcessBatch");

        private static readonly IBrush PrimaryForegroundBrush = new SolidColorBrush(Color.Parse("#FF252332"));

        public IBrush ProcessButtonForegroundBrush => PrimaryForegroundBrush;

        /// <summary>Label of the explicit cancel action shown while a batch is running.</summary>
        public string CancelButtonContent => _isStopping
            ? LocalizationManager.Tr("Stopping")
            : LocalizationManager.Tr("Cancel");

        public string CancelButtonTooltip => LocalizationManager.Tr("TooltipStopBatch");

        public double ProgressValue
        {
            get => _progressValue;
            set
            {
                if (SetProperty(ref _progressValue, value))
                {
                    OnPropertyChanged(nameof(OverallStatusText));
                    OnPropertyChanged(nameof(ProgressSummaryText));
                }
            }
        }

        public bool IsProgressVisible
        {
            get => _isProgressVisible;
            set => SetProperty(ref _isProgressVisible, value);
        }

        #endregion

        #region Commands

        public ICommand ProcessCommand { get; }
        public IRelayCommand StopCommand { get; }
        public ICommand ClearCommand { get; }
        public ICommand BrowseFolderCommand { get; }
        public ICommand AddFilesCommand { get; }
        public ICommand AddFolderCommand { get; }
        public ICommand DeleteSelectedFilesCommand { get; }
        public ICommand OpenFileCommand { get; }
        public ICommand OpenFolderCommand { get; }
        public ICommand OpenPreferencesCommand { get; }
        public ICommand OpenHelpCommand { get; }
        public ICommand OpenUpdateCommand { get; }
        public ICommand ReportBugCommand { get; }
        public ICommand OpenWebsiteCommand { get; }

        public static Action<string>? PlatformOpenUrlCallback { get; set; }

        #endregion

        #region Actions & Business Logic

        public async Task AddFilesAsync(IEnumerable<string> fileOrFolderPaths)
        {
            await _importSemaphore.WaitAsync();
            try
            {
                IsLoading = true;
                IsImporting = true;
                ImportProgress = 0;
                ImportStatusText = "Scanning folders and files...";
                IsProgressVisible = true;
                ProgressValue = 0;
                try
                {
                    var inputList = fileOrFolderPaths.ToList();
                var filesToAdd = new List<string>();

                await Task.Run(() =>
                {
                    foreach (var path in inputList)
                    {
                        if (Directory.Exists(path))
                        {
                            try
                            {
                                var files = Directory.EnumerateFiles(path, "*.*", SearchOption.AllDirectories)
                                                     .Where(file => _supportedFormats.Contains(Path.GetExtension(file)));
                                filesToAdd.AddRange(files);
                            }
                            catch (Exception ex)
                            {
                                PostAsync(() =>
                                    _dialogService.ShowMessageAsync(OwnerWindow, "Error", $"Failed to access files in folder: {ex.Message}"));
                            }
                        }
                        else if (File.Exists(path) || _supportedFormats.Contains(Path.GetExtension(path)))
                        {
                            filesToAdd.Add(path);
                        }
                    }
                });

                if (filesToAdd.Count == 0 && inputList.Count > 0)
                {
                    PostAsync(() =>
                        _dialogService.ShowMessageAsync(OwnerWindow, "No Supported Photos Found", "No supported RAW or DNG photos could be loaded from the selection."));
                }

                // Free Tier Queue Limit Enforcement (Max 10 photos)
                if (!_licenseService.IsPro)
                {
                    if (Files.Count >= _licenseService.MaxFreeQueueSize)
                    {
                        PostAsync(() => _dialogService.ShowMessageAsync(
                                OwnerWindow,
                                "Free Tier Queue Limit",
                                $"The Free tier of Fujifier allows up to {_licenseService.MaxFreeQueueSize} photos in the queue.\nUpgrade to Fujifier Pro to convert unlimited photos at once!"));
                        return;
                    }

                    int availableSlots = _licenseService.MaxFreeQueueSize - Files.Count;
                    if (filesToAdd.Count > availableSlots)
                    {
                        int skipped = filesToAdd.Count - availableSlots;
                        filesToAdd = filesToAdd.Take(availableSlots).ToList();
                        PostAsync(() => _dialogService.ShowMessageAsync(
                                OwnerWindow,
                                "Free Tier Limit Applied",
                                $"Under the Free tier, the queue is capped at {_licenseService.MaxFreeQueueSize} photos. Added {availableSlots} photos ({skipped} skipped).\nUpgrade to Fujifier Pro for unlimited batch processing!"));
                    }
                }

                var existingPaths = new HashSet<string>(Files.Select(f => f.FilePath), StringComparer.OrdinalIgnoreCase);

                var validFiles = new List<string>();
                foreach (var filePath in filesToAdd)
                {
                    if (existingPaths.Contains(filePath)) continue;

                    string extension = Path.GetExtension(filePath);
                    if (_supportedFormats.Contains(extension))
                    {
                        existingPaths.Add(filePath);
                        validFiles.Add(filePath);
                    }
                    else
                    {
                        PostAsync(() =>
                            _dialogService.ShowMessageAsync(OwnerWindow, "Unsupported File Format", $"The file format {extension} is not supported."));
                    }
                }

                int totalFiles = validFiles.Count;
                if (totalFiles == 0)
                {
                    return;
                }

                // Stage 1: Instant Ingestion.
                // Add FileItem records with lightweight placeholders to the queue immediately in batches so user gets instant visual feedback.
                var placeholder = _thumbnailService.GetPlaceholderImage();
                var createdItems = new List<FileItem>(totalFiles);

                foreach (var filePath in validFiles)
                {
                    createdItems.Add(new FileItem
                    {
                        FilePath = filePath,
                        Status = "Pending",
                        Thumbnail = placeholder,
                        CameraMakeAndModel = string.Empty,
                        RemoveCommand = RemoveFileCommand
                    });
                }

                // Batch dispatch to UI collection
                const int uiBatchSize = 100;
                for (int i = 0; i < totalFiles; i += uiBatchSize)
                {
                    int count = Math.Min(uiBatchSize, totalFiles - i);
                    var batchSlice = createdItems.GetRange(i, count);
                    Dispatcher.UIThread.Post(() =>
                    {
                        foreach (var item in batchSlice)
                        {
                            Files.Add(item);
                        }
                        if (SelectedFile == null && Files.Count > 0)
                        {
                            SelectedFile = Files[0];
                        }
                    });
                }

                // Stage 2: Concurrent Multi-Threaded Thumbnail & Metadata Processing
                bool skipThumbnails = _settingsService.Settings.SkipThumbnailGeneration;
                int maxConcurrency = DrivePerformanceHelper.GetOptimalIngestionConcurrency(createdItems.FirstOrDefault()?.FilePath);
                var parallelOptions = new ParallelOptions
                {
                    MaxDegreeOfParallelism = maxConcurrency
                };

                int processedCount = 0;
                long lastProgressUpdateTicks = 0;
                var progressSw = System.Diagnostics.Stopwatch.StartNew();

                Dispatcher.UIThread.Post(() =>
                {
                    ImportStatusText = $"Loading photo details (0 of {totalFiles})...";
                    ImportProgress = 0;
                    ProgressValue = 0;
                });

                await Task.Run(async () =>
                {
                    await Parallel.ForEachAsync(createdItems, parallelOptions, async (item, ct) =>
                    {
                        try
                        {
                            string cameraModel = _metadataService.GetCameraMakeAndModel(item.FilePath);
                            if (!string.IsNullOrEmpty(cameraModel))
                            {
                                item.CameraMakeAndModel = cameraModel;
                            }

                            if (!skipThumbnails)
                            {
                                var thumbnail = _thumbnailService.GenerateThumbnail(item.FilePath);
                                if (thumbnail != null)
                                {
                                    item.Thumbnail = thumbnail;
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            System.Diagnostics.Debug.WriteLine($"[Fujifier] Error loading details for {item.FilePath}: {ex.Message}");
                        }
                        finally
                        {
                            int curr = Interlocked.Increment(ref processedCount);
                            long elapsed = progressSw.ElapsedMilliseconds;
                            // Throttle progress bar & status text updates to at most once per 60ms to prevent UI event loop congestion
                            if (elapsed - Interlocked.Read(ref lastProgressUpdateTicks) > 60 || curr == totalFiles)
                            {
                                Interlocked.Exchange(ref lastProgressUpdateTicks, elapsed);
                                double pct = (double)curr / totalFiles * 100.0;
                                Dispatcher.UIThread.Post(() =>
                                {
                                    ImportProgress = pct;
                                    ProgressValue = pct;
                                    ImportStatusText = $"Loading photo details ({curr} of {totalFiles})...";
                                });
                            }
                        }
                    });
                });
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Fujifier] Exception in AddFilesAsync: {ex}");
                PostAsync(() =>
                    _dialogService.ShowMessageAsync(OwnerWindow, "Import Error", $"Could not import photos: {ex.Message}"));
            }
            finally
            {
                IsLoading = false;
                IsImporting = false;
                ImportProgress = 0;
                ImportStatusText = string.Empty;
                if (!IsProcessing)
                {
                    IsProgressVisible = false;
                    ProgressValue = 0;
                }
                OnPropertyChanged(nameof(OverallStatusText));
                OnPropertyChanged(nameof(ImportPercentText));
            }
            }
            finally
            {
                _importSemaphore.Release();
            }
        }

        public void ExecuteStop()
        {
            if (IsProcessing && !_isStopping)
            {
                _isStopping = true;
                _processingCts?.Cancel();
                OnPropertyChanged(nameof(CancelButtonContent));
                OnPropertyChanged(nameof(ProcessButtonContent));
                OnPropertyChanged(nameof(ProcessButtonIcon));
                OnPropertyChanged(nameof(ProcessButtonTooltip));
                (ProcessCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
                (StopCommand as RelayCommand)?.NotifyCanExecuteChanged();
            }
        }

        private async Task ExecuteProcessAsync()
        {
            // Start-only: while a batch runs the explicit Cancel button is the way to stop it.
            if (IsProcessing)
            {
                return;
            }

            if (OperatingSystem.IsAndroid())
            {
                DialogService.PlatformEnsurePermissionsCallback?.Invoke();
            }

            var pendingFiles = Files.Where(f => f.Status == "Pending").Select(f => f.FilePath).ToList();

            if (pendingFiles.Count == 0)
            {
                await _dialogService.ShowMessageAsync(OwnerWindow, "Warning", "No files to process.");
                return;
            }

            await ProcessFilesAsync(pendingFiles);
        }

        public async Task ProcessFilesAsync(List<string> files)
        {
            // Defensive guard for callers that bypass the command (CLI/mobile hooks/tests).
            if (IsProcessing)
            {
                return;
            }

            // A pending debounced settings write must land before the conversion reads them.
            _settingsService.FlushPendingSave();

            if (IsCaptureOneModeSelected)
            {
                bool hasNonRafFiles = files.Any(f => !f.EndsWith(".raf", StringComparison.OrdinalIgnoreCase));
                if (hasNonRafFiles)
                {
                    string? containerPath = _settingsService.Settings.RafContainerPath;
                    string resolvedContainer = _rafConverterService.ResolveContainerArgument(containerPath);
                    if (string.IsNullOrWhiteSpace(resolvedContainer) || !_rafConverterService.HasValidContainer(resolvedContainer))
                    {
                        await _dialogService.ShowMessageAsync(
                            OwnerWindow,
                            LocalizationManager.Tr("EnableCaptureOneModeTitle"),
                            LocalizationManager.Tr("MissingRafContainerError"),
                            isSuccess: false);
                        return;
                    }
                    if (string.IsNullOrEmpty(containerPath) || !string.Equals(containerPath, resolvedContainer, StringComparison.OrdinalIgnoreCase))
                    {
                        _settingsService.Settings.RafContainerPath = resolvedContainer;
                        _settingsService.Save();
                    }
                }
            }

            _processingCts = new CancellationTokenSource();
            var token = _processingCts.Token;

            ProgressValue = 0;
            IsProgressVisible = true;
            IsProcessing = true;
            LastFailureLogPath = null;
            OnPropertyChanged(nameof(LastFailureLogPath));
            OnPropertyChanged(nameof(HasFailureLog));
            lock (_recentlyConvertedDngFiles)
            {
                _recentlyConvertedDngFiles.Clear();
                _batchExistingSkippedFiles.Clear();
            }
            OnPropertyChanged(nameof(HasRecentlyConvertedFiles));
            OnPropertyChanged(nameof(HasBatchOutputFiles));
            OnPropertyChanged(nameof(CanOpenInLightroom));
            OnPropertyChanged(nameof(CanOpenInCaptureOne));
            OnPropertyChanged(nameof(CanOpenOutputFolder));
            OnPropertyChanged(nameof(OpenOutputFolderButtonClass));

            bool createBackup = IsMobile || CreateBackup;
            string? currentOutputFolder = IsMobile ? null : OutputFolderPath;
            int hasProcessingErrorsFlag = 0;

            // Snapshot UI-bound file metadata before worker threads run (avoids cross-thread collection reads)
            var fileMetadataSnapshot = Files
                .Where(f => !string.IsNullOrEmpty(f.FilePath))
                .GroupBy(f => f.FilePath, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    g => g.Key,
                    g => (Camera: g.First().CameraMakeAndModel, Lens: g.First().Lens ?? string.Empty),
                    StringComparer.OrdinalIgnoreCase);

            int totalFiles = files.Count;
            int configuredConcurrency = _settingsService.Settings.MaxConcurrentConversions;
            int maxConcurrency = DrivePerformanceHelper.GetOptimalConversionConcurrency(
                files.FirstOrDefault(),
                configuredConcurrency,
                _licenseService.IsPro);
            int processedCount = 0;
            int successCount = 0;
            int skippedCount = 0;

            var batchStopwatch = System.Diagnostics.Stopwatch.StartNew();
            long totalBytes = 0;
            foreach (var f in files)
            {
                try
                {
                    var fi = new FileInfo(f);
                    if (fi.Exists)
                    {
                        totalBytes += fi.Length;
                    }
                }
                catch { }
            }

            bool cancelled = false;
            Exception? error = null;
            var failedEntries = new System.Collections.Concurrent.ConcurrentBag<FailedConversionEntry>();

            try
            {
                var parallelOptions = new ParallelOptions
                {
                    MaxDegreeOfParallelism = maxConcurrency,
                    CancellationToken = token
                };

                var conflictLock = new SemaphoreSlim(1, 1);
                ConflictChoice? batchConflictChoice = null;
                var reservedOutputPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                await Parallel.ForEachAsync(files, parallelOptions, async (filePath, ct) =>
                {
                    ct.ThrowIfCancellationRequested();

                    UpdateFileStatus(filePath, "Processing", state: FileProcessingState.Processing);

                    try
                    {
                        bool converted = await ProcessSingleFileAsync(
                            filePath,
                            createBackup,
                            currentOutputFolder,
                            conflictLock,
                            () => batchConflictChoice,
                            choice => batchConflictChoice = choice,
                            reservedOutputPaths,
                            ct);
                        if (converted)
                        {
                            Interlocked.Increment(ref successCount);
                        }
                        else
                        {
                            Interlocked.Increment(ref skippedCount);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        UpdateFileStatus(filePath, "Pending", state: FileProcessingState.Pending);
                        throw;
                    }
                    catch (Exception ex)
                    {
                        UpdateFileStatus(filePath, $"Error: {ex.Message}", ex.ToString(), FileProcessingState.Error);
                        Interlocked.Exchange(ref hasProcessingErrorsFlag, 1);
                        fileMetadataSnapshot.TryGetValue(filePath, out var snap);
                        string camera = !string.IsNullOrWhiteSpace(snap.Camera)
                            ? snap.Camera
                            : (RawMetadataReader.TryGetCameraMakeAndModel(filePath) ?? "Unknown Camera");
                        string lens = snap.Lens ?? string.Empty;
                        failedEntries.Add(new FailedConversionEntry(
                            filePath,
                            camera,
                            lens,
                            IsCaptureOneModeSelected ? "Capture One (RAF)" : "Lightroom (DNG)",
                            TargetCameraModel,
                            ex.Message,
                            ex.ToString(),
                            DateTime.Now
                        ));
                    }
                    finally
                    {
                        int current = Interlocked.Increment(ref processedCount);
                        int progressPercentage = (int)((double)current / totalFiles * 100);
                        Dispatcher.UIThread.Post(() => ProgressValue = progressPercentage);
                    }
                });
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
            }
            catch (Exception ex)
            {
                error = ex;
            }
            finally
            {
                _processingCts?.Dispose();
                _processingCts = null;
                _isStopping = false;
                IsProcessing = false;
                OnPropertyChanged(nameof(CancelButtonContent));
                OnPropertyChanged(nameof(ProcessButtonContent));
                OnPropertyChanged(nameof(ProcessButtonIcon));
                OnPropertyChanged(nameof(ProcessButtonTooltip));
                OnPropertyChanged(nameof(ProcessButtonForegroundBrush));
                (ProcessCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
                (StopCommand as RelayCommand)?.NotifyCanExecuteChanged();
            }

            if (cancelled)
            {
                foreach (var item in Files.Where(f => f.Status == "Processing"))
                {
                    item.Status = "Pending";
                }
                IsProgressVisible = false;
                OnPropertyChanged(nameof(CanProcess));
                OnPropertyChanged(nameof(OverallStatusText));
                OnPropertyChanged(nameof(OverallStatusDotColor));
                OnPropertyChanged(nameof(ProgressSummaryText));
                (ProcessCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
                (StopCommand as RelayCommand)?.NotifyCanExecuteChanged();
                await _dialogService.ShowMessageAsync(OwnerWindow, string.Empty, LocalizationManager.Tr("ProcessingCancelled"));
            }
            else if (error != null)
            {
                await _dialogService.ShowMessageAsync(OwnerWindow, "Error", $"An error occurred: {error.Message}");
            }
            else
            {
                SortFilesByStatus();

                OnPropertyChanged(nameof(ActiveStep));
                OnPropertyChanged(nameof(IsStep1Current));
                OnPropertyChanged(nameof(IsStep2Current));
                OnPropertyChanged(nameof(IsStep3Current));
                OnPropertyChanged(nameof(IsStep4Current));

                ProcessingCompleted?.Invoke();

                bool hasProcessingErrors = Volatile.Read(ref hasProcessingErrorsFlag) != 0;
                string message = hasProcessingErrors
                    ? "Processing completed with some errors. Please check the status for details."
                    : "Enjoy your new Film simulations!";

                batchStopwatch.Stop();

                if (failedEntries.Count > 0)
                {
                    var failuresList = failedEntries.OrderBy(e => e.Timestamp).ToList();
                    string? targetLogDir = null;
                    if (!string.IsNullOrEmpty(currentOutputFolder) && Directory.Exists(currentOutputFolder))
                    {
                        targetLogDir = currentOutputFolder;
                    }
                    else if (!string.IsNullOrEmpty(OutputFolderPath) && Directory.Exists(OutputFolderPath))
                    {
                        targetLogDir = OutputFolderPath;
                    }
                    else if (Files.Count > 0)
                    {
                        targetLogDir = Path.GetDirectoryName(Files[0].FilePath);
                    }

                    LastFailureLogPath = ConversionLogService.WriteFailureLog(
                        failuresList,
                        totalFiles,
                        successCount,
                        batchStopwatch.Elapsed,
                        targetLogDir,
                        _settingsService.Settings.ExportFailedConversionsLog);

                    OnPropertyChanged(nameof(LastFailureLogPath));
                    OnPropertyChanged(nameof(HasFailureLog));
                }
                else
                {
                    LastFailureLogPath = null;
                    ConversionLogService.ClearLatestFailureLog();
                    OnPropertyChanged(nameof(LastFailureLogPath));
                    OnPropertyChanged(nameof(HasFailureLog));
                }

                OnPropertyChanged(nameof(OverallStatusText));
                OnPropertyChanged(nameof(OverallStatusDotColor));
                OnPropertyChanged(nameof(ProgressSummaryText));

                if (_settingsService.Settings.AutoOpenOutputFolder)
                {
                    ExecuteOpenOutputFolder();
                }

                ShowBatchSummaryModal(totalFiles, successCount, batchStopwatch.Elapsed, totalBytes, hasProcessingErrors, skippedCount);

                void TriggerAutoOpen()
                {
                    if (IsCaptureOneModeSelected)
                    {
                        if (IsOpenInCaptureOneSupported && _settingsService.Settings.AutoOpenInCaptureOne && HasBatchOutputFiles)
                        {
                            OpenInCaptureOneCommand.Execute(null);
                        }
                    }
                    else
                    {
                        if (IsOpenInLightroomSupported && _settingsService.Settings.AutoOpenInLightroom && HasBatchOutputFiles)
                        {
                            OpenInLightroomCommand.Execute(null);
                        }
                    }
                }

                if (Avalonia.Application.Current == null || Dispatcher.UIThread.CheckAccess())
                {
                    TriggerAutoOpen();
                }
                else
                {
                    Dispatcher.UIThread.Post(TriggerAutoOpen);
                }

                if (!_licenseService.IsPro)
                {
                    _adService.ShowInterstitialAd();
                    await FreeTierDelayDialog.ShowDelayDialogAsync(OwnerWindow, _licenseService, isPostConversion: true);
                }
            }
        }

        public void ExecuteOpenOutputFolder()
        {
            string folder = string.Empty;
            lock (_recentlyConvertedDngFiles)
            {
                var sample = _recentlyConvertedDngFiles.FirstOrDefault() ?? _batchExistingSkippedFiles.FirstOrDefault();
                if (!string.IsNullOrEmpty(sample))
                {
                    var dir = Path.GetDirectoryName(sample);
                    if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                    {
                        folder = dir;
                    }
                }
            }

            if (string.IsNullOrEmpty(folder))
            {
                folder = !string.IsNullOrEmpty(OutputFolderPath) && Directory.Exists(OutputFolderPath)
                    ? OutputFolderPath
                    : (Files.Count > 0 ? (Path.GetDirectoryName(Files[0].FilePath) ?? "") : "");
            }

            if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder))
            {
                CrossPlatformLauncher.OpenFolder(folder);
            }
        }

        public void SortFilesByStatus()
        {
            void PerformSort()
            {
                if (Files.Count <= 1) return;

                int GetStatusPriority(FileItem item)
                {
                    if (item.IsError) return 0;
                    if (!item.IsCompleted && item.Status != "✔" && item.Status != "✓") return 1;
                    return 2;
                }

                var sorted = Files
                    .Select((item, index) => (item, index))
                    .OrderBy(x => GetStatusPriority(x.item))
                    .ThenBy(x => x.index)
                    .Select(x => x.item)
                    .ToList();

                for (int i = 0; i < sorted.Count; i++)
                {
                    int currentIndex = Files.IndexOf(sorted[i]);
                    if (currentIndex != i)
                    {
                        Files.Move(currentIndex, i);
                    }
                }

                if (sorted.Count > 0 && sorted[0].IsError)
                {
                    SelectedFile = sorted[0];
                }
            }

            if (Avalonia.Application.Current == null || Dispatcher.UIThread.CheckAccess())
            {
                PerformSort();
            }
            else
            {
                Dispatcher.UIThread.Post(PerformSort);
            }
        }

        private static string GetUniqueFilePath(string filePath, HashSet<string>? reservedPaths = null) =>
            ConversionPipelineHelper.GetUniqueFilePath(filePath, reservedPaths);

        internal async Task<bool> ProcessSingleFileAsync(
            string filePath,
            string? outputFolder,
            bool createBackup,
            ConflictChoice conflictChoice,
            HashSet<string> reservedOutputPaths,
            CancellationToken ct)
        {
            var conflictLock = new SemaphoreSlim(1, 1);
            return await ProcessSingleFileAsync(
                filePath,
                createBackup,
                outputFolder,
                conflictLock,
                () => conflictChoice,
                _ => { },
                reservedOutputPaths,
                ct);
        }

        private async Task<bool> ProcessSingleFileAsync(
            string filePath,
            bool createBackup,
            string? outputFolder,
            SemaphoreSlim conflictLock,
            Func<ConflictChoice?> getBatchChoice,
            Action<ConflictChoice> setBatchChoice,
            HashSet<string> reservedOutputPaths,
            CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                UpdateFileStatus(filePath, "Invalid file path.");
                throw new ArgumentException("Invalid file path.", nameof(filePath));
            }

            bool isCaptureOneMode = IsCaptureOneModeUnlocked && IsCaptureOneModeSelected;
            string targetExt = isCaptureOneMode ? ".raf" : ".dng";
            bool isOriginallyTarget = filePath.EndsWith(targetExt, StringComparison.OrdinalIgnoreCase);
            bool isOriginallyDng = filePath.EndsWith(".dng", StringComparison.OrdinalIgnoreCase);
            string baseFileName = Path.GetFileNameWithoutExtension(filePath);
            bool appendSuffix = _settingsService.Settings.AppendSuffix && !string.IsNullOrWhiteSpace(_settingsService.Settings.Suffix);
            if (appendSuffix)
            {
                baseFileName += _settingsService.Settings.Suffix.Trim();
            }

            string initialDestFilePath = OutputLocationHelper.ComputeInitialDestinationFilePath(
                filePath,
                outputFolder,
                _settingsService.Settings,
                targetExt);

            string inputDir = Path.GetDirectoryName(filePath) ?? string.Empty;
            string outputDir = Path.GetDirectoryName(initialDestFilePath) ?? string.Empty;
            bool isSameFolder = string.Equals(Path.GetFullPath(inputDir), Path.GetFullPath(outputDir), StringComparison.OrdinalIgnoreCase);
            bool isExactSameFilePath = isOriginallyTarget && string.Equals(Path.GetFullPath(filePath), Path.GetFullPath(initialDestFilePath), StringComparison.OrdinalIgnoreCase);

            bool fileAlreadyExists;
            lock (reservedOutputPaths)
            {
                fileAlreadyExists = File.Exists(initialDestFilePath) || reservedOutputPaths.Contains(initialDestFilePath);
            }

            bool destinationConflict = !isExactSameFilePath && !(isOriginallyTarget && isSameFolder && createBackup) && fileAlreadyExists;
            string finalDestFilePath = initialDestFilePath;
            bool reservationHeld = false;

            // Claim the destination and record the in-flight reservation in one lock scope so two
            // concurrent jobs can never both write the same file. A path already claimed by another
            // job falls back to a unique name, including when the user chose Overwrite for a
            // pre-existing file - overwrite must never target a file another job is writing.
            string ClaimDestination(string candidate)
            {
                lock (reservedOutputPaths)
                {
                    if (reservedOutputPaths.Contains(candidate))
                    {
                        return GetUniqueFilePath(candidate, reservedOutputPaths);
                    }

                    reservedOutputPaths.Add(candidate);
                    return candidate;
                }
            }

            // Check for file conflict in the destination prior to conversion
            if (destinationConflict)
            {
                ConflictChoice choice;
                var batchChoice = getBatchChoice();

                if (batchChoice.HasValue)
                {
                    choice = batchChoice.Value;
                }
                else
                {
                    await conflictLock.WaitAsync(ct);
                    try
                    {
                        batchChoice = getBatchChoice();
                        if (batchChoice.HasValue)
                        {
                            choice = batchChoice.Value;
                        }
                        else
                        {
                            var result = await _dialogService.PromptFileConflictAsync(OwnerWindow, initialDestFilePath);
                            choice = result.Choice;
                            if (result.ApplyToAll)
                            {
                                setBatchChoice(choice);
                            }
                        }
                    }
                    finally
                    {
                        conflictLock.Release();
                    }
                }

                if (choice == ConflictChoice.Skip)
                {
                    UpdateFileStatus(filePath, "Skipped (Exists)", state: FileProcessingState.Skipped);
                    lock (_recentlyConvertedDngFiles)
                    {
                        _batchExistingSkippedFiles.Add(initialDestFilePath);
                    }
                    return false;
                }
                else if (choice == ConflictChoice.UseUniqueName)
                {
                    lock (reservedOutputPaths)
                    {
                        finalDestFilePath = GetUniqueFilePath(initialDestFilePath, reservedOutputPaths);
                    }
                    reservationHeld = true;
                }
                else // Overwrite
                {
                    finalDestFilePath = ClaimDestination(initialDestFilePath);
                    reservationHeld = true;
                }
            }
            else
            {
                finalDestFilePath = ClaimDestination(initialDestFilePath);
                reservationHeld = true;
            }

            try
            {
                var request = new SingleConversionRequest(
                    SourceFilePath: filePath,
                    FinalDestFilePath: finalDestFilePath,
                    OutputFolder: outputFolder,
                    CreateBackup: createBackup,
                    EmbedOriginalRaw: _settingsService.Settings.EmbedOriginalRaw,
                    LosslessCompression: _licenseService.IsPro && _settingsService.Settings.LosslessCompression,
                    VerifyFileIntegrity: _settingsService.Settings.VerifyFileIntegrity,
                    IsCaptureOneMode: isCaptureOneMode,
                    RafContainerPath: _settingsService.Settings.RafContainerPath,
                    TargetUniqueCameraModel: TargetCameraModel,
                    StatusCallback: s => UpdateFileStatus(filePath, s, state: FileProcessingState.Processing));

                await ConversionPipelineHelper.ExecuteSingleConversionAsync(
                    request,
                    _rawConverterService,
                    _rafConverterService,
                    _metadataService,
                    _fileIntegrityService,
                    ct);

                UpdateFileStatus(filePath, "✔", state: FileProcessingState.Completed);
                lock (_recentlyConvertedDngFiles)
                {
                    _recentlyConvertedDngFiles.Add(finalDestFilePath);
                }
                PlatformFileCreatedCallback?.Invoke(finalDestFilePath);
                return true;
            }
            catch (OperationCanceledException)
            {
                UpdateFileStatus(filePath, "Pending", state: FileProcessingState.Pending);
                throw;
            }
            catch (Exception ex)
            {
                UpdateFileStatus(filePath, ex.Message, state: FileProcessingState.Error);
                throw;
            }
            finally
            {
                if (reservationHeld)
                {
                    lock (reservedOutputPaths)
                    {
                        reservedOutputPaths.Remove(finalDestFilePath);
                    }
                }
            }
        }

        public void UpdateFileStatus(string filePath, string status, string? errorMessage = null, FileProcessingState? state = null)
        {
            Dispatcher.UIThread.Post(() =>
            {
                var fileItem = Files.FirstOrDefault(f => string.Equals(f.FilePath, filePath, StringComparison.OrdinalIgnoreCase));
                if (fileItem != null)
                {
                    if (state.HasValue)
                    {
                        fileItem.SetStatus(status, state.Value, errorMessage);
                    }
                    else
                    {
                        fileItem.Status = status;
                        if (!string.IsNullOrEmpty(errorMessage))
                        {
                            fileItem.ErrorMessage = errorMessage;
                        }
                    }
                    OnPropertyChanged(nameof(CanProcess));
                    OnPropertyChanged(nameof(OverallStatusText));
                    OnPropertyChanged(nameof(OverallStatusDotColor));
                    OnPropertyChanged(nameof(ProgressSummaryText));
                    (ProcessCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
                    (StopCommand as RelayCommand)?.NotifyCanExecuteChanged();
                }
            });
        }

        private async Task ExecuteClearAsync()
        {
            IsQueueFabMenuOpen = false;
            if (Files.Count == 0) return;
            foreach (var file in Files)
            {
                file.Dispose();
            }
            Files.Clear();
            SelectedFile = null;
            IsProgressVisible = false;
            ProgressValue = 0;
            await Task.CompletedTask;
        }

        private async Task ExecuteBrowseFolderAsync()
        {
            if (IsMobile) return;
            if (OperatingSystem.IsAndroid())
            {
                DialogService.PlatformEnsurePermissionsCallback?.Invoke();
            }
            string? selectedFolder = await _dialogService.ShowFolderBrowserDialogAsync(OwnerWindow, "Select output folder");
            if (!string.IsNullOrEmpty(selectedFolder))
            {
                OutputFolderPath = selectedFolder;
            }
        }

        private async Task ExecuteAddFilesAsync()
        {
            IsQueueFabMenuOpen = false;
            try
            {
                IReadOnlyList<string>? selectedFiles = null;
                if (PlatformPickPhotosCallback != null)
                {
                    selectedFiles = await PlatformPickPhotosCallback();
                }
                else
                {
                    selectedFiles = await _dialogService.ShowOpenFileDialogAsync(OwnerWindow, "Select RAW & DNG files", allowMultiple: true);
                }

                if (selectedFiles != null && selectedFiles.Count > 0)
                {
                    await AddFilesAsync(selectedFiles);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Fujifier] Error in ExecuteAddFilesAsync: {ex}");
                await _dialogService.ShowMessageAsync(OwnerWindow, "Import Error", $"Failed to select files: {ex.Message}");
            }
        }

        private async Task ExecuteAddFolderAsync()
        {
            IsQueueFabMenuOpen = false;
            try
            {
                var files = await _dialogService.ShowOpenFolderFilesDialogAsync(
                    OwnerWindow,
                    LocalizationManager.Tr("SelectFolderTitle") ?? "Select folder containing RAW pictures",
                    _supportedFormats);

                if (files != null && files.Count > 0)
                {
                    await AddFilesAsync(files);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Fujifier] Error in ExecuteAddFolderAsync: {ex}");
                await _dialogService.ShowMessageAsync(OwnerWindow, "Import Error", $"Failed to select folder: {ex.Message}");
            }
        }

        private void ExecuteDeleteSelectedFiles(System.Collections.IList? selectedList)
        {
            if (selectedList == null || selectedList.Count == 0) return;

            var itemsToRemove = selectedList.OfType<FileItem>().ToList();
            RemoveFiles(itemsToRemove);
        }

        private void ExecuteOpenFile(FileItem? item)
        {
            if (item == null || string.IsNullOrWhiteSpace(item.FilePath)) return;
            CrossPlatformLauncher.OpenPath(item.FilePath);
        }

        private void ExecuteOpenFolder(FileItem? item)
        {
            if (item == null || string.IsNullOrWhiteSpace(item.FilePath)) return;
            string? folderPath = Path.GetDirectoryName(item.FilePath);
            if (!string.IsNullOrEmpty(folderPath) && Directory.Exists(folderPath))
            {
                CrossPlatformLauncher.OpenFolder(folderPath);
            }
        }

        private void ExecuteOpenWith(FileItem? item)
        {
            var targetItem = item ?? SelectedFile;
            if (targetItem == null || string.IsNullOrWhiteSpace(targetItem.FilePath)) return;
            CrossPlatformLauncher.OpenWith(targetItem.FilePath);
        }

        private void ExecuteResetStatus(object? param)
        {
            if (param is System.Collections.IList list && list.Count > 0)
            {
                foreach (var item in list.OfType<FileItem>())
                {
                    item.Status = "Pending";
                    item.ErrorMessage = null;
                }
            }
            else if (param is FileItem single)
            {
                single.Status = "Pending";
                single.ErrorMessage = null;
            }
            else if (SelectedFile != null)
            {
                SelectedFile.Status = "Pending";
                SelectedFile.ErrorMessage = null;
            }

            int pendingCount = Files.Count(f => f.Status == "Pending");
            if (pendingCount == Files.Count)
            {
                ProgressValue = 0;
                IsProgressVisible = false;
            }

            OnPropertyChanged(nameof(CanProcess));
            OnPropertyChanged(nameof(OverallStatusText));
            OnPropertyChanged(nameof(OverallStatusDotColor));
            OnPropertyChanged(nameof(ProgressSummaryText));
            OnPropertyChanged(nameof(ProcessButtonContent));
            OnPropertyChanged(nameof(ProcessButtonTooltip));
            (ProcessCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
            (StopCommand as RelayCommand)?.NotifyCanExecuteChanged();
        }

        public void RemoveFiles(IEnumerable<FileItem> items)
        {
            var list = items.ToList();
            if (list.Count == 0) return;
            foreach (var file in list)
            {
                file.Dispose();
                Files.Remove(file);
            }
            if (_selectedFile != null && !Files.Contains(_selectedFile))
            {
                SelectedFile = Files.FirstOrDefault();
            }
            OnPropertyChanged(nameof(HasFiles));
            OnPropertyChanged(nameof(CanClear));
            OnPropertyChanged(nameof(CanProcess));
            OnPropertyChanged(nameof(OverallStatusText));
            OnPropertyChanged(nameof(OverallStatusDotColor));
            OnPropertyChanged(nameof(ProgressSummaryText));
            OnPropertyChanged(nameof(ProcessButtonContent));
            OnPropertyChanged(nameof(ProcessButtonTooltip));
            (ProcessCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
            (StopCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (ClearCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
        }

        private async Task ExecuteOpenPreferencesAsync()
        {
            if (IsPhoneLayout || Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.ISingleViewApplicationLifetime)
            {
                ShowPreferencesModal();
            }
            else
            {
                await _dialogService.ShowPreferencesDialogAsync(OwnerWindow);
            }
            RefreshSettings();
        }

        private void ExecuteOpenHelp()
        {
            CrossPlatformLauncher.OpenUrl("https://github.com/ip-web/Fujify");
        }

        private async Task ExecuteOpenUpdateAsync()
        {
            try
            {
                var result = await _updateService.CheckForUpdateAsync(force: true);
                if (result.IsUpdateAvailable && result.UpdateInfo != null)
                {
                    if (OwnerWindow != null)
                    {
                        await UpdateDialog.ShowUpdateDialogAsync(OwnerWindow, result.UpdateInfo, _updateService, _settingsService);
                    }
                    else
                    {
                        await UpdateDialog.ShowUpdateDialogAsync(null, result.UpdateInfo, _updateService, _settingsService);
                    }
                }
                else if (result.Success && !result.IsUpdateAvailable)
                {
                    ShowMessageModal("Up to Date", $"You are running the latest version of Fujifier (v{_updateService.CurrentVersionString}).");
                }
                else
                {
                    ShowMessageModal("Update Check", result.ErrorMessage ?? "Could not check for updates. Please check your internet connection.", isSuccess: false);
                }
            }
            catch (Exception ex)
            {
                ShowMessageModal("Update Check Error", $"An error occurred: {ex.Message}", isSuccess: false);
            }
        }

        private void ExecuteReportBug()
        {
            CrossPlatformLauncher.OpenUrl("https://github.com/ip-web/Fujify/issues");
        }

        #endregion
    }
}

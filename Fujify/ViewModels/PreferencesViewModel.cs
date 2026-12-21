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
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fujify.Common;
using Fujify.Localization;
using Fujify.Models;
using Fujify.Services;
using Fujify.Services.Camera;
using Fujify.Services.PhotoEditor;
using Fujify.Views;

namespace Fujify.ViewModels
{
    public enum PreferencesTab
    {
        General,
        Camera,
        Editor,
        Performance,
        FileHandling,
        Experimental,
        License,
        Updates
    }

    public class PreferencesViewModel : ObservableObject, IDisposable
    {
        private readonly ISettingsService _settingsService;
        private readonly ILicenseService _licenseService;
        private readonly IUpdateService _updateService;
        private readonly IDialogService? _dialogService;
        private readonly ILightroomPresetService _lightroomPresetService;
        private readonly OfficialLutService _lutService = new OfficialLutService();
        private readonly EventHandler<LicenseStatus> _licenseChangedHandler;
        private readonly EventHandler _devicesChangedHandler;
        private readonly EventHandler _languageChangedHandler;
        private bool _disposed;

        public Avalonia.Controls.Window? OwnerWindow { get; set; }

        private bool _isDarkTheme;
        private bool _backupOriginalFile = true;
        private bool _embedOriginalRaw;
        private bool _verifyFileIntegrity;
        private bool _skipThumbnailGeneration;
        private bool _losslessCompression = true;
        private int _maxConcurrentConversions;
        private bool _autoOpenInLightroom;
        private bool _autoOpenInCaptureOne;
        private bool _appendSuffix;
        private string _suffix = "-fujified";
        private bool _createSubfolder;
        private bool _subfolderUseOriginalName = true;
        private string _subfolderSuffix = "-fujified";
        private string _subfolderCustomName = "Fujified";
        private bool _autoOpenOutputFolder;
        private bool _isWindowsContextMenuEnabled;
        private string _themeMode = "Automatic";
        private bool _checkForUpdatesOnStartup = true;
        private bool _enableCaptureOneMode;
        private string? _rafContainerPath;
        private bool _exportFailedConversionsLog;
        private bool _editorCompactView;
        private bool _backdropBlur = Controls.BackdropBlur.DefaultEnabled;
        private bool _backdropBlurDirty;
        private int _viewportRenderingIndex = 2;
        private bool _viewportRenderingDirty;
        private string _editorExportFormat = "Jpeg";
        private int _editorExportQuality = 95;
        private string _editorExportAuthor = string.Empty;
        private bool _editorExportToSameFolder = true;
        private string _editorExportFolder = string.Empty;
        private bool _editorExportCreateSubfolder;
        private string _editorExportSubfolderName = "Export";
        private string _editorPostExportAction = "DoNothing";

        // Live camera defaults (AppSettings.Camera)
        private bool _cameraCaptureRaw;
        private bool _cameraUltraHdr;
        private int _cameraBurstFrameCount = 6;
        private string _cameraFlashMode = "Off";
        private bool _cameraRecordAudio = true;
        private string _cameraGridMode = "RuleOfThirds";
        private bool _cameraShowLevel = true;
        private string _cameraPreviewQuality = "Auto";
        private bool _cameraAutoExposure = true;
        private double _cameraExposureCompensationEv;
        private bool _cameraWhiteBalanceAuto = true;
        private double _cameraWhiteBalanceKelvin = 5500;
        private int _cameraIso = 200;
        private double _cameraShutterSeconds = 1.0 / 125.0;

        // Video recording defaults (AppSettings.Camera video fields). The option lists are filtered
        // by the capabilities the live camera session reports, so unsupported tiers never appear.
        private string _cameraVideoResolution = "1080p";
        private string _cameraVideoCodec = "HEVC";
        private int _cameraVideoFrameRate = 30;
        private string _cameraVideoBitrateQuality = "High";
        private bool _cameraVideoStabilization = true;
        private string _cameraVideoOrientation = "Auto";
        private Func<CameraVideoCapabilities?>? _cameraCapabilitiesProvider;
        private CameraVideoCapabilities? _videoCapabilities;

        private bool _isCheckingForUpdate;
        private string _updateStatusMessage = string.Empty;
        private string _updateStatusColor = "#A0A0AC";
        private bool _hasUpdateStatusMessage;

        private string _licenseKeyInput = string.Empty;
        private string _accountEmailInput = string.Empty;
        private string _accountPasswordInput = string.Empty;
        private bool _isAccountTabActive = false;
        private bool _isGoogleLoggingIn = false;
        private bool _isRetrievingLicense = false;
        private string _licenseMessageText = string.Empty;
        private string _licenseMessageColor = "#A0A0AC";
        private bool _hasLicenseMessage = false;

        public ObservableCollection<LicenseDeviceItemViewModel> RegisteredDevices { get; } = new();
        public bool HasRegisteredDevices => RegisteredDevices.Count > 0;
        private bool _isLoadingDevices;
        public bool IsLoadingDevices
        {
            get => _isLoadingDevices;
            set => SetProperty(ref _isLoadingDevices, value);
        }

        public int TotalThreads => Environment.ProcessorCount;
        public int DefaultConcurrency => Common.DrivePerformanceHelper.GetOptimalConversionConcurrency(null, 0, true);

        public bool IsPro => _licenseService.IsPro;

        public string LicenseStatusText => _licenseService.IsPro
            ? "Fujifier Pro"
            : "Fujifier Free Tier";

        public string LicenseDescriptionText => _licenseService.IsPro
            ? (!string.IsNullOrWhiteSpace(_licenseService.CurrentStatus.LicenseeEmail)
                ? $"Licensed to: {_licenseService.CurrentStatus.LicenseeEmail} ({SlotInfoText})"
                : $"Lifetime Pro License Active ({SlotInfoText})")
            : $"Queue limited to 10 photos, {_licenseService.DelaySeconds}s cooldown timer, context menu locked.";

        public string LicenseKeyInput
        {
            get => _licenseKeyInput;
            set => SetProperty(ref _licenseKeyInput, value);
        }

        public string AccountEmailInput
        {
            get => _accountEmailInput;
            set => SetProperty(ref _accountEmailInput, value);
        }

        public string AccountPasswordInput
        {
            get => _accountPasswordInput;
            set => SetProperty(ref _accountPasswordInput, value);
        }

        public bool IsAccountTabActive
        {
            get => _isAccountTabActive;
            set
            {
                if (SetProperty(ref _isAccountTabActive, value))
                {
                    OnPropertyChanged(nameof(IsKeyTabActive));
                }
            }
        }

        public bool IsKeyTabActive => !IsAccountTabActive;

        public bool IsAccountLoggedIn => _licenseService.IsAccountLoggedIn;

        public string AccountDisplayText => _licenseService.AccountEmail ?? "Not connected";

        public string? AccountDisplayName => _settingsService.Settings.AccountDisplayName;

        public bool IsGoogleLoggingIn
        {
            get => _isGoogleLoggingIn;
            set => SetProperty(ref _isGoogleLoggingIn, value);
        }

        public bool IsRetrievingLicense
        {
            get => _isRetrievingLicense;
            set => SetProperty(ref _isRetrievingLicense, value);
        }

        public string SlotInfoText => _licenseService.SlotInfoText;
        public bool ShowDeviceManagement => IsPro || IsAccountLoggedIn || HasRegisteredDevices;
        public bool CanActivateThisDevice => !IsPro && (IsAccountLoggedIn || HasAccountLicense || !string.IsNullOrWhiteSpace(LicenseKeyInput));
        public bool HasAccountLicense => _licenseService.HasAccountLicense;

        public string LicenseMessageText
        {
            get => _licenseMessageText;
            set => SetProperty(ref _licenseMessageText, value);
        }

        public string LicenseMessageColor
        {
            get => _licenseMessageColor;
            set => SetProperty(ref _licenseMessageColor, value);
        }

        public bool HasLicenseMessage
        {
            get => _hasLicenseMessage;
            set => SetProperty(ref _hasLicenseMessage, value);
        }

        public bool LosslessCompression
        {
            get => _licenseService.IsPro && _losslessCompression;
            set
            {
                if (value && !_licenseService.IsPro)
                {
                    LicenseMessageText = "Lossless DNG compression is exclusive to Fujifier Pro.";
                    LicenseMessageColor = "#F39C12";
                    HasLicenseMessage = true;
                    OnPropertyChanged(nameof(LosslessCompression));
                    return;
                }

                SetProperty(ref _losslessCompression, value);
            }
        }

        public bool AppendSuffix
        {
            get => _appendSuffix;
            set => SetProperty(ref _appendSuffix, value);
        }

        public string Suffix
        {
            get => _suffix;
            set => SetProperty(ref _suffix, value);
        }

        public bool CreateSubfolder
        {
            get => IsSubfolderOptionSupported && _createSubfolder;
            set
            {
                if (!IsSubfolderOptionSupported) return;
                if (SetProperty(ref _createSubfolder, value))
                {
                    OnPropertyChanged(nameof(SubfolderPreview));
                }
            }
        }

        public bool SubfolderUseOriginalName
        {
            get => _subfolderUseOriginalName;
            set
            {
                if (SetProperty(ref _subfolderUseOriginalName, value))
                {
                    OnPropertyChanged(nameof(SubfolderPreview));
                }
            }
        }

        public string SubfolderSuffix
        {
            get => _subfolderSuffix;
            set
            {
                if (SetProperty(ref _subfolderSuffix, value))
                {
                    OnPropertyChanged(nameof(SubfolderPreview));
                }
            }
        }

        public string SubfolderCustomName
        {
            get => _subfolderCustomName;
            set
            {
                if (SetProperty(ref _subfolderCustomName, value))
                {
                    OnPropertyChanged(nameof(SubfolderPreview));
                }
            }
        }

        private string GetEffectiveBaseFolderName()
        {
            string? customOutput = _settingsService?.Settings?.CustomOutputFolder;
            if (!string.IsNullOrWhiteSpace(customOutput))
            {
                var name = Path.GetFileName(customOutput.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (!string.IsNullOrWhiteSpace(name))
                {
                    return name;
                }
            }
            return "Photos";
        }

        public string SubfolderPreview
        {
            get
            {
                if (!CreateSubfolder) return string.Empty;
                string folder = GetEffectiveBaseFolderName();
                string subName = SubfolderUseOriginalName
                    ? (!string.IsNullOrEmpty(_subfolderSuffix) ? folder + _subfolderSuffix : folder)
                    : (!string.IsNullOrWhiteSpace(_subfolderCustomName) ? _subfolderCustomName : "Fujified");
                return $"{folder} → {folder}/{subName}/";
            }
        }

        public bool AutoOpenOutputFolder
        {
            get => !IsMobile && _autoOpenOutputFolder;
            set => SetProperty(ref _autoOpenOutputFolder, IsMobile ? false : value);
        }

        public bool IsMobile => OperatingSystem.IsAndroid() || OperatingSystem.IsIOS();

        public bool IsOpenInLightroomSupported => OperatingSystem.IsAndroid() || OperatingSystem.IsIOS();

        public bool IsSubfolderOptionSupported => true;

        public bool EnableCaptureOneMode
        {
            get => _enableCaptureOneMode;
            set
            {
                if (SetProperty(ref _enableCaptureOneMode, value))
                {
                    _settingsService.Settings.EnableCaptureOneMode = value;
                    _settingsService.Save();
                    OnPropertyChanged(nameof(ShowCaptureOneContainerSettings));
                    OnPropertyChanged(nameof(ShowOpenInCaptureOne));
                    if (MainViewModel.Instance != null)
                    {
                        MainViewModel.Instance.RefreshCaptureOneModeState();
                    }
                }
            }
        }

        public bool ShowCaptureOneContainerSettings => EnableCaptureOneMode;
        public bool ShowOpenInCaptureOne => IsOpenInCaptureOneSupported && EnableCaptureOneMode;

        public ObservableCollection<RafContainerItemViewModel> RafContainers { get; } = new();
        public bool HasRafContainers => RafContainers.Count > 0;

        public string RafContainerPath
        {
            get => _rafContainerPath ?? string.Empty;
            set
            {
                if (SetProperty(ref _rafContainerPath, value))
                {
                    LoadContainersFromSetting(value);
                    _settingsService.Settings.RafContainerPath = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
                    _settingsService.Save();
                    OnPropertyChanged(nameof(HasRafContainerPath));
                    OnPropertyChanged(nameof(HasRafContainers));
                    OnPropertyChanged(nameof(RafContainerCountText));
                    OnPropertyChanged(nameof(RafContainerStatusText));
                }
            }
        }

        public bool HasRafContainerPath => !string.IsNullOrWhiteSpace(_rafContainerPath) || HasRafContainers;

        public string RafContainerCountText => RafContainers.Count switch
        {
            0 => string.Empty,
            1 => LocalizationManager.Tr("RafContainerCountSingle"),
            _ => LocalizationManager.TrFormat("RafContainerCountMultiple", RafContainers.Count)
        };

        public string RafContainerStatusText
        {
            get
            {
                if (RafContainers.Count == 0)
                {
                    return LocalizationManager.Tr("NoRafContainerConfigured");
                }
                return RafContainers.Count == 1
                    ? LocalizationManager.TrFormat("RafContainerConfigured", RafContainers[0].DisplayText)
                    : $"{RafContainers.Count} donor containers configured";
            }
        }

        public bool IsWindows => OperatingSystem.IsWindows();
        public bool IsMacOS => OperatingSystem.IsMacOS();
        public bool IsContextMenuSupported => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();

        public string ContextMenuTitle => OperatingSystem.IsMacOS()
            ? (Localization.LocalizationManager.Instance["MacQuickActionTitle"] ?? "Finder Quick Actions (Fujifier)")
            : (Localization.LocalizationManager.Instance["WindowsContextMenuTitle"] ?? "Windows Context Menu (Fujifier)");

        public string ContextMenuDesc => OperatingSystem.IsMacOS()
            ? (Localization.LocalizationManager.Instance["MacQuickActionDesc"] ?? "Adds 'Fujifier' quick conversion options ('Convert with previous' and 'Convert with options') to Finder Quick Actions and Preview pane")
            : (Localization.LocalizationManager.Instance["WindowsContextMenuDesc"] ?? "Adds 'Fujifier' quick conversion options ('Convert with previous' and 'Convert with options') to right-click menu on RAW files");

        public bool IsWindowsContextMenuEnabled
        {
            get => _licenseService.IsPro && _isWindowsContextMenuEnabled;
            set
            {
                if (value && !_licenseService.IsPro)
                {
                    LicenseMessageText = OperatingSystem.IsMacOS()
                        ? "macOS Finder Quick Actions integration is exclusive to Fujifier Pro."
                        : "Windows Explorer context menu integration is exclusive to Fujifier Pro.";
                    LicenseMessageColor = "#F39C12";
                    HasLicenseMessage = true;
                    OnPropertyChanged(nameof(IsWindowsContextMenuEnabled));
                    return;
                }

                SetProperty(ref _isWindowsContextMenuEnabled, value);
            }
        }

        public string ThemeMode
        {
            get => _themeMode;
            set
            {
                string normalized = value?.Trim() ?? "Automatic";
                if (normalized.Equals("Light", StringComparison.OrdinalIgnoreCase)) normalized = "Light";
                else if (normalized.Equals("Amoled", StringComparison.OrdinalIgnoreCase)) normalized = "Amoled";
                else if (normalized.Equals("Dark", StringComparison.OrdinalIgnoreCase)) normalized = "Dark";
                else normalized = "Automatic";

                if (SetProperty(ref _themeMode, normalized))
                {
                    _isDarkTheme = !normalized.Equals("Light", StringComparison.OrdinalIgnoreCase);
                    OnPropertyChanged(nameof(IsDarkTheme));
                    OnPropertyChanged(nameof(IsAutoThemeSelected));
                    OnPropertyChanged(nameof(IsDarkThemeSelected));
                    OnPropertyChanged(nameof(IsAmoledThemeSelected));
                    OnPropertyChanged(nameof(IsLightThemeSelected));
                    App.ApplyTheme(normalized);
                }
            }
        }

        public bool IsDarkTheme
        {
            get => _isDarkTheme;
            set
            {
                if (SetProperty(ref _isDarkTheme, value))
                {
                    _themeMode = value ? "Dark" : "Light";
                    OnPropertyChanged(nameof(ThemeMode));
                    OnPropertyChanged(nameof(IsAutoThemeSelected));
                    OnPropertyChanged(nameof(IsDarkThemeSelected));
                    OnPropertyChanged(nameof(IsAmoledThemeSelected));
                    OnPropertyChanged(nameof(IsLightThemeSelected));
                    App.ApplyTheme(_themeMode);
                }
            }
        }

        public bool IsAutoThemeSelected
        {
            get => _themeMode.Equals("Automatic", StringComparison.OrdinalIgnoreCase) || _themeMode.Equals("Auto", StringComparison.OrdinalIgnoreCase);
            set
            {
                if (value)
                {
                    ThemeMode = "Automatic";
                }
            }
        }

        public bool IsDarkThemeSelected
        {
            get => _themeMode.Equals("Dark", StringComparison.OrdinalIgnoreCase);
            set
            {
                if (value)
                {
                    ThemeMode = "Dark";
                }
            }
        }

        public bool IsAmoledThemeSelected
        {
            get => _themeMode.Equals("Amoled", StringComparison.OrdinalIgnoreCase);
            set
            {
                if (value)
                {
                    ThemeMode = "Amoled";
                }
            }
        }

        public bool IsLightThemeSelected
        {
            get => _themeMode.Equals("Light", StringComparison.OrdinalIgnoreCase);
            set
            {
                if (value)
                {
                    ThemeMode = "Light";
                }
            }
        }

        public LocalizationManager Loc => LocalizationManager.Instance;

        public System.Collections.Generic.IReadOnlyList<LanguageItem> AvailableLanguages => LocalizationManager.AvailableLanguages;

        public LanguageItem? SelectedLanguageItem
        {
            get
            {
                string norm = LocalizationManager.NormalizeLanguageCode(_language);
                foreach (var item in AvailableLanguages)
                {
                    if (item.Code.Equals(norm, StringComparison.OrdinalIgnoreCase))
                        return item;
                }
                return AvailableLanguages.Count > 0 ? AvailableLanguages[0] : null;
            }
            set
            {
                if (value != null && !string.Equals(value.Code, _language, StringComparison.OrdinalIgnoreCase))
                {
                    Language = value.Code;
                    OnPropertyChanged(nameof(SelectedLanguageItem));
                }
            }
        }

        private string _language = "en";
        public string Language
        {
            get => _language;
            set
            {
                string normalized = LocalizationManager.NormalizeLanguageCode(value);
                if (SetProperty(ref _language, normalized))
                {
                    OnPropertyChanged(nameof(SelectedLanguageItem));
                    OnPropertyChanged(nameof(IsEnglishSelected));
                    OnPropertyChanged(nameof(IsFrenchSelected));
                    OnPropertyChanged(nameof(IsSpanishSelected));
                    OnPropertyChanged(nameof(IsGermanSelected));
                    OnPropertyChanged(nameof(IsItalianSelected));
                    OnPropertyChanged(nameof(IsJapaneseSelected));
                    OnPropertyChanged(nameof(IsChineseSelected));
                    OnPropertyChanged(nameof(IsPortugueseSelected));
                    OnPropertyChanged(nameof(IsKoreanSelected));
                    OnPropertyChanged(nameof(IsDutchSelected));
                    OnPropertyChanged(nameof(IsRussianSelected));
                    OnPropertyChanged(nameof(IsPolishSelected));
                    LocalizationManager.Instance.SetLanguage(normalized);
                }
            }
        }

        public bool IsEnglishSelected
        {
            get => _language.Equals("en", StringComparison.OrdinalIgnoreCase);
            set { if (value) Language = "en"; }
        }

        public bool IsFrenchSelected
        {
            get => _language.Equals("fr", StringComparison.OrdinalIgnoreCase);
            set { if (value) Language = "fr"; }
        }

        public bool IsSpanishSelected
        {
            get => _language.Equals("es", StringComparison.OrdinalIgnoreCase);
            set { if (value) Language = "es"; }
        }

        public bool IsGermanSelected
        {
            get => _language.Equals("de", StringComparison.OrdinalIgnoreCase);
            set { if (value) Language = "de"; }
        }

        public bool IsItalianSelected
        {
            get => _language.Equals("it", StringComparison.OrdinalIgnoreCase);
            set { if (value) Language = "it"; }
        }

        public bool IsJapaneseSelected
        {
            get => _language.Equals("ja", StringComparison.OrdinalIgnoreCase);
            set { if (value) Language = "ja"; }
        }

        public bool IsChineseSelected
        {
            get => _language.Equals("zh", StringComparison.OrdinalIgnoreCase);
            set { if (value) Language = "zh"; }
        }

        public bool IsPortugueseSelected
        {
            get => _language.Equals("pt", StringComparison.OrdinalIgnoreCase);
            set { if (value) Language = "pt"; }
        }

        public bool IsKoreanSelected
        {
            get => _language.Equals("ko", StringComparison.OrdinalIgnoreCase);
            set { if (value) Language = "ko"; }
        }

        public bool IsDutchSelected
        {
            get => _language.Equals("nl", StringComparison.OrdinalIgnoreCase);
            set { if (value) Language = "nl"; }
        }

        public bool IsRussianSelected
        {
            get => _language.Equals("ru", StringComparison.OrdinalIgnoreCase);
            set { if (value) Language = "ru"; }
        }

        public bool IsPolishSelected
        {
            get => _language.Equals("pl", StringComparison.OrdinalIgnoreCase);
            set { if (value) Language = "pl"; }
        }

        public bool SuppressBackupConfirmation { get; set; }
        private static bool HasActiveWindowOrView(Avalonia.Controls.Window? owner)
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

        public void SetBackupOriginalFileDirect(bool value)
        {
            _backupOriginalFile = value;
            OnPropertyChanged(nameof(BackupOriginalFile));
        }

        public bool BackupOriginalFile
        {
            get => IsMobile || _backupOriginalFile;
            set
            {
                if (IsMobile) return;
                if (_backupOriginalFile == value) return;

                if (!value && HasActiveWindowOrView(OwnerWindow) && !SuppressBackupConfirmation)
                {
                    if (_isConfirmingDisableBackup) return;
                    _isConfirmingDisableBackup = true;

                    PostAsync(async () =>
                    {
                        try
                        {
                            var dialogService = _dialogService ?? new DialogService(_settingsService, _licenseService);
                            bool confirmed = await dialogService.ShowConfirmationAsync(
                                OwnerWindow,
                                LocalizationManager.Tr("DisableBackupTitle"),
                                LocalizationManager.Tr("DisableBackupWarning"),
                                LocalizationManager.Tr("DisableBackupConfirm"),
                                LocalizationManager.Tr("DisableBackupCancel"));

                            if (confirmed)
                            {
                                _backupOriginalFile = false;
                                _settingsService.Settings.BackupOriginalFile = false;
                                _settingsService.Save();
                                if (MainViewModel.Instance != null)
                                {
                                    MainViewModel.Instance.SetCreateBackupDirect(false);
                                }
                            }
                            else
                            {
                                // User clicked "Keep Backup" -> keep the backup enabled. The toggle
                                // already moved visually, so the notification below puts it back.
                                _backupOriginalFile = true;
                                _settingsService.Settings.BackupOriginalFile = true;
                                _settingsService.Save();
                                if (MainViewModel.Instance != null)
                                {
                                    MainViewModel.Instance.SetCreateBackupDirect(true);
                                }
                            }
                        }
                        finally
                        {
                            _isConfirmingDisableBackup = false;
                            // Also resynchronizes the toggle if the dialog threw before changing anything.
                            OnPropertyChanged(nameof(BackupOriginalFile));
                        }
                    });
                    return;
                }

                _backupOriginalFile = value;
                _settingsService.Settings.BackupOriginalFile = value;
                _settingsService.Save();
                if (MainViewModel.Instance != null)
                {
                    MainViewModel.Instance.SetCreateBackupDirect(value);
                }
                OnPropertyChanged(nameof(BackupOriginalFile));
            }
        }

        public bool EmbedOriginalRaw
        {
            get => _embedOriginalRaw;
            set => SetProperty(ref _embedOriginalRaw, value);
        }

        public bool VerifyFileIntegrity
        {
            get => _verifyFileIntegrity;
            set => SetProperty(ref _verifyFileIntegrity, value);
        }

        public bool IsOpenInCaptureOneSupported => !OperatingSystem.IsAndroid();

        public bool AutoOpenInLightroom
        {
            get => _autoOpenInLightroom;
            set => SetProperty(ref _autoOpenInLightroom, value);
        }

        public bool AutoOpenInCaptureOne
        {
            get => _autoOpenInCaptureOne;
            set => SetProperty(ref _autoOpenInCaptureOne, value);
        }

        public bool ExportFailedConversionsLog
        {
            get => _exportFailedConversionsLog;
            set
            {
                if (SetProperty(ref _exportFailedConversionsLog, value))
                {
                    _settingsService.Settings.ExportFailedConversionsLog = value;
                    _settingsService.Save();
                }
            }
        }

        public bool HasLatestFailureLog => ConversionLogService.HasLatestFailureLog();

        public bool SkipThumbnailGeneration
        {
            get => _skipThumbnailGeneration;
            set
            {
                if (SetProperty(ref _skipThumbnailGeneration, value))
                {
                    OnPropertyChanged(nameof(ImportPicturesInstantly));
                }
            }
        }

        public bool ImportPicturesInstantly
        {
            get => SkipThumbnailGeneration;
            set => SkipThumbnailGeneration = value;
        }

        public int MaxConcurrentConversions
        {
            get => _licenseService.IsPro ? _maxConcurrentConversions : 1;
            set
            {
                if (!_licenseService.IsPro)
                {
                    if (value > 1)
                    {
                        LicenseMessageText = "Concurrent batch conversions are exclusive to Fujifier Pro (Free tier is limited to 1 thread).";
                        LicenseMessageColor = "#F39C12";
                        HasLicenseMessage = true;
                    }
                    SetProperty(ref _maxConcurrentConversions, 1);
                    OnPropertyChanged(nameof(MaxConcurrentConversions));
                    OnPropertyChanged(nameof(ConcurrencyHint));
                    return;
                }

                if (SetProperty(ref _maxConcurrentConversions, value))
                {
                    OnPropertyChanged(nameof(ConcurrencyHint));
                }
            }
        }

        public string ConcurrencyHint
        {
            get
            {
                if (!_licenseService.IsPro)
                    return "1 file (Free tier: sequential conversion. Upgrade to Pro for multi-file parallel processing)";
                if (_maxConcurrentConversions == 1)
                    return "1 file (Sequential conversion - lowest memory footprint and thermal load)";
                if (_maxConcurrentConversions == DefaultConcurrency)
                    return $"Default: {_maxConcurrentConversions} files (Recommended: optimal cache throughput & sustained boost clocks)";
                if (_maxConcurrentConversions <= 4)
                    return $"{_maxConcurrentConversions} files in parallel (High throughput; each file utilizes multi-core CPU)";
                return $"{_maxConcurrentConversions} files in parallel (High concurrency: may increase memory bandwidth pressure or thermal throttling)";
            }
        }

        public bool CheckForUpdatesOnStartup
        {
            get => _checkForUpdatesOnStartup;
            set => SetProperty(ref _checkForUpdatesOnStartup, value);
        }

        public bool EditorCompactView
        {
            get => _editorCompactView;
            set => SetProperty(ref _editorCompactView, value);
        }

        /// <summary>Native backdrop blur on glass overlays. Applies to newly
        /// laid-out overlays immediately; the viewport is always excluded.</summary>
        public bool BackdropBlur
        {
            get => _backdropBlur;
            set
            {
                if (SetProperty(ref _backdropBlur, value))
                {
                    _backdropBlurDirty = true;
                }
            }
        }

        public string[] ViewportRenderingOptions
        {
            get
            {
                string auto = LocalizationManager.Tr("EditorViewportRenderingAuto");
                string gpu = LocalizationManager.Tr("EditorViewportRenderingGpu");
                string cpu = LocalizationManager.Tr("EditorViewportRenderingCpu");
                if (ViewportPlatformDefaults.CurrentDefault == ViewportRenderingPreference.Cpu)
                {
                    cpu = LocalizationManager.Tr("EditorViewportRenderingCpuDefault");
                }
                else
                {
                    auto = LocalizationManager.Tr("EditorViewportRenderingAutoDefault");
                }
                return new[] { auto, gpu, cpu };
            }
        }

        public int ViewportRenderingIndex
        {
            get => _viewportRenderingIndex;
            set
            {
                if (value < 0 || value > 2) return;
                if (SetProperty(ref _viewportRenderingIndex, value))
                {
                    _viewportRenderingDirty = true;
                }
            }
        }

        public string[] EditorExportFormatOptions { get; } = { "JPG", "HEIC", "TIFF", "DNG" };

        public string EditorExportFormat
        {
            get => _editorExportFormat;
            set
            {
                string norm = NormalizeExportFormatKey(value);
                if (SetProperty(ref _editorExportFormat, norm))
                {
                    OnPropertyChanged(nameof(SelectedEditorExportFormatDisplay));
                    OnPropertyChanged(nameof(IsEditorLossyExportFormat));
                }
            }
        }

        public string SelectedEditorExportFormatDisplay
        {
            get => _editorExportFormat switch
            {
                "Heic" => "HEIC",
                "Tiff" => "TIFF",
                "Dng" => "DNG",
                _ => "JPG"
            };
            set
            {
                if (!string.IsNullOrWhiteSpace(value))
                {
                    EditorExportFormat = value;
                }
            }
        }

        public bool IsEditorLossyExportFormat => _editorExportFormat is "Jpeg" or "Heic";

        public int EditorExportQuality
        {
            get => _editorExportQuality;
            set => SetProperty(ref _editorExportQuality, Math.Clamp(value, 50, 100));
        }

        public string EditorExportAuthor
        {
            get => _editorExportAuthor;
            set => SetProperty(ref _editorExportAuthor, value ?? string.Empty);
        }

        public bool EditorExportToSameFolder
        {
            get => _editorExportToSameFolder;
            set
            {
                if (SetProperty(ref _editorExportToSameFolder, value))
                {
                    OnPropertyChanged(nameof(IsEditorCustomExportFolder));
                }
            }
        }

        public bool IsEditorCustomExportFolder
        {
            get => !_editorExportToSameFolder;
            set => EditorExportToSameFolder = !value;
        }

        public string EditorExportFolder
        {
            get => _editorExportFolder;
            set => SetProperty(ref _editorExportFolder, value ?? string.Empty);
        }

        public bool EditorExportCreateSubfolder
        {
            get => _editorExportCreateSubfolder;
            set => SetProperty(ref _editorExportCreateSubfolder, value);
        }

        public string EditorExportSubfolderName
        {
            get => _editorExportSubfolderName;
            set => SetProperty(ref _editorExportSubfolderName, value ?? string.Empty);
        }

        public string[] EditorPostExportActionLabels { get; } =
        {
            LocalizationManager.Tr("EditorPostActionNothing"),
            LocalizationManager.Tr("EditorPostActionOpenFolder"),
            LocalizationManager.Tr("EditorPostActionOpenImage")
        };

        public string EditorPostExportAction
        {
            get => _editorPostExportAction;
            set
            {
                string norm = NormalizePostExportActionKey(value);
                if (SetProperty(ref _editorPostExportAction, norm))
                {
                    OnPropertyChanged(nameof(EditorPostExportActionIndex));
                }
            }
        }

        public int EditorPostExportActionIndex
        {
            get => _editorPostExportAction switch
            {
                "OpenFolder" => 1,
                "OpenImage" => 2,
                _ => 0
            };
            set => EditorPostExportAction = value switch
            {
                1 => "OpenFolder",
                2 => "OpenImage",
                _ => "DoNothing"
            };
        }

        private static string NormalizeExportFormatKey(string? value) =>
            (value ?? string.Empty).Trim().ToUpperInvariant() switch
            {
                "HEIC" or "HEIF" => "Heic",
                "TIFF" or "TIF" => "Tiff",
                "DNG" => "Dng",
                _ => "Jpeg"
            };

        private static int ViewportRenderingIndexFromSettings(ViewportRenderingPreference? preference) =>
            (preference ?? ViewportPlatformDefaults.CurrentDefault) switch
            {
                ViewportRenderingPreference.Auto => 0,
                ViewportRenderingPreference.Gpu => 1,
                _ => 2
            };

        private void LoadViewportRendering(AppSettings settings)
        {
            _viewportRenderingIndex = ViewportRenderingIndexFromSettings(settings.ViewportRendering);
            _viewportRenderingDirty = false;
        }

        private static ViewportRenderingPreference ViewportRenderingFromIndex(int index) =>
            index switch
            {
                0 => ViewportRenderingPreference.Auto,
                1 => ViewportRenderingPreference.Gpu,
                _ => ViewportRenderingPreference.Cpu
            };

        private static string NormalizePostExportActionKey(string? value) =>
            (value ?? string.Empty).Trim() switch
            {
                "OpenFolder" => "OpenFolder",
                "OpenImage" => "OpenImage",
                _ => "DoNothing"
            };

        public bool IsCheckingForUpdate
        {
            get => _isCheckingForUpdate;
            set => SetProperty(ref _isCheckingForUpdate, value);
        }

        public string UpdateStatusMessage
        {
            get => _updateStatusMessage;
            set => SetProperty(ref _updateStatusMessage, value);
        }

        public string UpdateStatusColor
        {
            get => _updateStatusColor;
            set => SetProperty(ref _updateStatusColor, value);
        }

        public bool HasUpdateStatusMessage
        {
            get => _hasUpdateStatusMessage;
            set => SetProperty(ref _hasUpdateStatusMessage, value);
        }

        public string CurrentAppVersionText => $"Current Version: v{_updateService.CurrentVersionString}";

        public ICommand SaveCommand { get; }
        public ICommand CloseCommand { get; }
        public ICommand UpgradeToProCommand { get; }
        public ICommand ActivateLicenseCommand { get; }
        public ICommand DeactivateLicenseCommand { get; }
        public ICommand RefreshDevicesCommand { get; }
        public ICommand DeactivateDeviceCommand { get; }
        public ICommand CheckForUpdatesCommand { get; }
        public ICommand OpenAboutCommand { get; }
        public ICommand AccountLoginCommand { get; }
        public ICommand ForgotPasswordCommand { get; }
        public ICommand LogoutAccountCommand { get; }
        public ICommand LoginWithGoogleCommand { get; }
        public ICommand RetrieveLicenseCommand { get; }
        public ICommand SetKeyTabCommand { get; }
        public ICommand SetAccountTabCommand { get; }
        public ICommand OpenAccountDashboardCommand { get; }
        public ICommand ActivateThisDeviceCommand { get; }
        public ICommand BrowseRafContainerFileCommand { get; }
        public ICommand BrowseRafContainerFolderCommand { get; }
        public ICommand BrowseEditorExportFolderCommand { get; }
        public ICommand ClearRafContainerCommand { get; }
        public ICommand OpenPixlsUsCommand { get; }
        public ICommand OpenDngLabDbCommand { get; }
        public ICommand OpenLatestFailureLogCommand { get; }

        public ICommand SelectGeneralTabCommand { get; }
        public ICommand SelectCameraTabCommand { get; }
        public ICommand SelectEditorTabCommand { get; }
        public ICommand SelectPerformanceTabCommand { get; }
        public ICommand SelectFileHandlingTabCommand { get; }
        public ICommand SelectExperimentalTabCommand { get; }
        public ICommand SelectLicenseTabCommand { get; }
        public ICommand SelectUpdatesTabCommand { get; }

        private PreferencesTab _selectedTab = PreferencesTab.General;
        public PreferencesTab SelectedTab
        {
            get => _selectedTab;
            set
            {
                if (SetProperty(ref _selectedTab, value))
                {
                    if (value == PreferencesTab.Camera)
                    {
                        // Pull capabilities lazily: the camera view model may have opened a session
                        // after this preferences instance was created.
                        RefreshCameraVideoCapabilities();
                    }
                    OnPropertyChanged(nameof(IsGeneralTabSelected));
                    OnPropertyChanged(nameof(IsCameraTabSelected));
                    OnPropertyChanged(nameof(IsEditorTabSelected));
                    OnPropertyChanged(nameof(IsPerformanceTabSelected));
                    OnPropertyChanged(nameof(IsFileHandlingTabSelected));
                    OnPropertyChanged(nameof(IsExperimentalTabSelected));
                    OnPropertyChanged(nameof(IsLicenseTabSelected));
                    OnPropertyChanged(nameof(IsUpdatesTabSelected));
                    OnPropertyChanged(nameof(CurrentSectionTitle));
                }
            }
        }

        public bool IsGeneralTabSelected => SelectedTab == PreferencesTab.General;
        public bool IsCameraTabSelected => SelectedTab == PreferencesTab.Camera;
        public bool IsEditorTabSelected => SelectedTab == PreferencesTab.Editor;
        public bool IsPerformanceTabSelected => SelectedTab == PreferencesTab.Performance;
        public bool IsFileHandlingTabSelected => SelectedTab == PreferencesTab.FileHandling;
        public bool IsExperimentalTabSelected => SelectedTab == PreferencesTab.Experimental;
        public bool IsLicenseTabSelected => SelectedTab == PreferencesTab.License;
        public bool IsUpdatesTabSelected => SelectedTab == PreferencesTab.Updates;

        public string CurrentSectionTitle => SelectedTab switch
        {
            PreferencesTab.General => LocalizationManager.Tr("General"),
            PreferencesTab.Camera => LocalizationManager.Tr("CameraTab"),
            PreferencesTab.Editor => LocalizationManager.Tr("EditorTab"),
            PreferencesTab.Performance => LocalizationManager.Tr("Performance"),
            PreferencesTab.FileHandling => LocalizationManager.Tr("FileHandling"),
            PreferencesTab.Experimental => LocalizationManager.Tr("ExperimentalFeaturesTitle"),
            PreferencesTab.License => LocalizationManager.Tr("LicenseAndPlan"),
            PreferencesTab.Updates => LocalizationManager.Tr("Updates"),
            _ => LocalizationManager.Tr("Settings")
        };

        public void SelectTab(PreferencesTab tab) => SelectedTab = tab;

        public Action<bool>? CloseAction { get; set; }

        /// <summary>Writes any debounced settings save; the window calls it on close and focus loss.</summary>
        public void FlushPendingSettings() => _settingsService.FlushPendingSave();

        public ICommand InstallLightroomPresetsCommand { get; }
        public ICommand ExportLightroomPresetsCommand { get; }
        public bool IsLightroomDirectoryDetected => _lightroomPresetService.IsLightroomDirectoryDetected;
        public string LightroomDetectedPath => _lightroomPresetService.DetectLightroomSettingsDirectory() ?? "Not detected";

        private bool _isInstallingPresets;
        public bool IsInstallingPresets
        {
            get => _isInstallingPresets;
            set => SetProperty(ref _isInstallingPresets, value);
        }

        private double _presetInstallProgress;
        public double PresetInstallProgress
        {
            get => _presetInstallProgress;
            set
            {
                if (SetProperty(ref _presetInstallProgress, value))
                    OnPropertyChanged(nameof(PresetInstallPercentText));
            }
        }

        private string _presetInstallStatusText = string.Empty;
        public string PresetInstallStatusText
        {
            get => _presetInstallStatusText;
            set => SetProperty(ref _presetInstallStatusText, value);
        }

        public string PresetInstallPercentText => $"{(int)_presetInstallProgress}%";

        private bool _areLutsInstalled;
        public bool AreLutsInstalled
        {
            get => _areLutsInstalled;
            private set => SetProperty(ref _areLutsInstalled, value);
        }

        private string _lutSetupStatusMessage = string.Empty;
        public string LutSetupStatusMessage
        {
            get => _lutSetupStatusMessage;
            private set => SetProperty(ref _lutSetupStatusMessage, value);
        }

        private string _lutStatusBadgeText = string.Empty;
        public string LutStatusBadgeText
        {
            get => _lutStatusBadgeText;
            private set => SetProperty(ref _lutStatusBadgeText, value);
        }

        public ICommand OpenOfficialLutPageCommand { get; }
        public ICommand InstallLutZipCommand { get; }
        public ICommand InstallLutFolderCommand { get; }
        public ICommand ImportCustomLutsCommand { get; }
        public ICommand DeleteCustomLutCommand { get; }
        public ICommand OpenCustomLutFolderCommand { get; }
        public ICommand ToggleCustomLutInputSpaceCommand { get; }

        public ObservableCollection<CustomLutSpecItemViewModel> CustomLuts { get; } = new();
        public bool HasCustomLuts => CustomLuts.Count > 0;
        public string CustomLutsCountBadge => CustomLuts.Count == 0 ? "0" : CustomLuts.Count.ToString();
        public bool HasCustomLutFolder => Directory.Exists(_lutService.GetCustomLutDirectory());

        // Live camera defaults (AppSettings.Camera). Persisted on Save; the camera
        // chain reads them on session start.
        public bool CameraCaptureRaw
        {
            get => _cameraCaptureRaw;
            set => SetProperty(ref _cameraCaptureRaw, value);
        }

        public bool CameraUltraHdr
        {
            get => _cameraUltraHdr;
            set => SetProperty(ref _cameraUltraHdr, value);
        }

        public int CameraBurstFrameCount
        {
            get => _cameraBurstFrameCount;
            set => SetProperty(ref _cameraBurstFrameCount, CameraSettings.ClampBurstFrameCount(value));
        }

        public string[] CameraFlashModeLabels => new[]
        {
            LocalizationManager.Tr("CamOptionsFlashOff"),
            LocalizationManager.Tr("CamOptionsFlashAuto"),
            LocalizationManager.Tr("CamOptionsFlashOn")
        };

        public string CameraFlashMode
        {
            get => _cameraFlashMode;
            set
            {
                string norm = CameraSettings.NormalizeFlashMode(value);
                if (SetProperty(ref _cameraFlashMode, norm))
                {
                    OnPropertyChanged(nameof(CameraFlashModeIndex));
                }
            }
        }

        public int CameraFlashModeIndex
        {
            get
            {
                int idx = 0;
                for (int i = 0; i < CameraSettings.FlashModes.Count; i++)
                {
                    if (string.Equals(CameraSettings.FlashModes[i], _cameraFlashMode, StringComparison.OrdinalIgnoreCase))
                    {
                        idx = i;
                        break;
                    }
                }
                return idx;
            }
            set
            {
                int idx = Math.Clamp(value, 0, CameraSettings.FlashModes.Count - 1);
                CameraFlashMode = CameraSettings.FlashModes[idx];
            }
        }

        public bool CameraRecordAudio
        {
            get => _cameraRecordAudio;
            set => SetProperty(ref _cameraRecordAudio, value);
        }

        // ----- Video defaults (gated by the live session capabilities) -----

        /// <summary>True once the camera reported a usable video recorder; the video block stays hidden otherwise.</summary>
        public bool HasVideoRecordingSupport => _videoCapabilities?.IsSupported == true;

        public bool ShowVideoStabilization => HasVideoRecordingSupport && _videoCapabilities!.SupportsStabilization;

        private IReadOnlyList<string> EffectiveVideoResolutions =>
            _videoCapabilities is { IsSupported: true, SupportedResolutions.Count: > 0 } caps
                ? caps.SupportedResolutions
                : CameraVideoSettingsPlanner.Resolutions;

        private IReadOnlyList<int> EffectiveVideoFrameRates =>
            _videoCapabilities is { IsSupported: true, SupportedFrameRates.Count: > 0 } caps
                ? caps.SupportedFrameRates
                : new[] { 30 };

        public string[] CameraVideoResolutionLabels => EffectiveVideoResolutions.ToArray();

        public string CameraVideoResolution
        {
            get => _cameraVideoResolution;
            set
            {
                string norm = CameraVideoSettingsPlanner.NormalizeSupportedResolution(value, EffectiveVideoResolutions);
                if (SetProperty(ref _cameraVideoResolution, norm))
                {
                    OnPropertyChanged(nameof(CameraVideoResolutionIndex));
                }
            }
        }

        public int CameraVideoResolutionIndex
        {
            get => IndexOfOption(EffectiveVideoResolutions, _cameraVideoResolution);
            set
            {
                var list = EffectiveVideoResolutions;
                if (value >= 0 && value < list.Count)
                {
                    CameraVideoResolution = list[value];
                }
            }
        }

        public string[] CameraVideoCodecLabels =>
            _videoCapabilities?.SupportsHevc == true ? new[] { "H.264", "HEVC" } : new[] { "H.264" };

        public string CameraVideoCodec
        {
            get => _cameraVideoCodec;
            set
            {
                string norm = string.Equals(value?.Trim(), "HEVC", StringComparison.OrdinalIgnoreCase) &&
                              _videoCapabilities?.SupportsHevc == true
                    ? "HEVC"
                    : "H264";
                if (SetProperty(ref _cameraVideoCodec, norm))
                {
                    OnPropertyChanged(nameof(CameraVideoCodecIndex));
                }
            }
        }

        public int CameraVideoCodecIndex
        {
            get => string.Equals(_cameraVideoCodec, "HEVC", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            set => CameraVideoCodec = value == 1 && _videoCapabilities?.SupportsHevc == true ? "HEVC" : "H264";
        }

        public string[] CameraVideoFrameRateLabels => EffectiveVideoFrameRates.Select(fps => $"{fps} fps").ToArray();

        public int CameraVideoFrameRate
        {
            get => _cameraVideoFrameRate;
            set
            {
                int norm = CameraVideoSettingsPlanner.NormalizeFrameRate(value, EffectiveVideoFrameRates);
                if (SetProperty(ref _cameraVideoFrameRate, norm))
                {
                    OnPropertyChanged(nameof(CameraVideoFrameRateIndex));
                }
            }
        }

        public int CameraVideoFrameRateIndex
        {
            get => IndexOfOption(EffectiveVideoFrameRates, _cameraVideoFrameRate);
            set
            {
                var list = EffectiveVideoFrameRates;
                if (value >= 0 && value < list.Count)
                {
                    CameraVideoFrameRate = list[value];
                }
            }
        }

        public string[] CameraVideoBitrateLabels => new[]
        {
            LocalizationManager.Tr("CamVideoBitrateHigh"),
            LocalizationManager.Tr("CamVideoBitrateMedium"),
            LocalizationManager.Tr("CamVideoBitrateLow")
        };

        public string CameraVideoBitrateQuality
        {
            get => _cameraVideoBitrateQuality;
            set
            {
                string norm = CameraVideoSettingsPlanner.NormalizeBitrateQuality(value);
                if (SetProperty(ref _cameraVideoBitrateQuality, norm))
                {
                    OnPropertyChanged(nameof(CameraVideoBitrateIndex));
                }
            }
        }

        public int CameraVideoBitrateIndex
        {
            get => IndexOfOption(CameraVideoSettingsPlanner.BitrateQualities, _cameraVideoBitrateQuality);
            set
            {
                var list = CameraVideoSettingsPlanner.BitrateQualities;
                if (value >= 0 && value < list.Count)
                {
                    CameraVideoBitrateQuality = list[value];
                }
            }
        }

        public string[] CameraVideoOrientationLabels => new[]
        {
            LocalizationManager.Tr("CamVideoOrientationAuto"),
            LocalizationManager.Tr("CamVideoOrientationPortrait"),
            LocalizationManager.Tr("CamVideoOrientationLandscape")
        };

        public string CameraVideoOrientation
        {
            get => _cameraVideoOrientation;
            set
            {
                string norm = CameraVideoSettingsPlanner.NormalizeOrientation(value);
                if (SetProperty(ref _cameraVideoOrientation, norm))
                {
                    OnPropertyChanged(nameof(CameraVideoOrientationIndex));
                }
            }
        }

        public int CameraVideoOrientationIndex
        {
            get => IndexOfOption(CameraVideoSettingsPlanner.Orientations, _cameraVideoOrientation);
            set
            {
                var list = CameraVideoSettingsPlanner.Orientations;
                if (value >= 0 && value < list.Count)
                {
                    CameraVideoOrientation = list[value];
                }
            }
        }

        public bool CameraVideoStabilization
        {
            get => _cameraVideoStabilization;
            set => SetProperty(ref _cameraVideoStabilization, value);
        }

        private static int IndexOfOption<T>(IReadOnlyList<T> list, T value)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (EqualityComparer<T>.Default.Equals(list[i], value))
                {
                    return i;
                }
            }
            return 0;
        }

        /// <summary>
        /// Pulls the latest video capabilities from the live camera session and clamps the persisted
        /// selections to options the device advertises. Called when the Camera tab opens and on load.
        /// </summary>
        public void RefreshCameraVideoCapabilities()
        {
            var caps = _cameraCapabilitiesProvider?.Invoke();
            _videoCapabilities = caps;

            if (caps is { IsSupported: true })
            {
                _cameraVideoResolution = CameraVideoSettingsPlanner.NormalizeSupportedResolution(
                    _cameraVideoResolution, caps.SupportedResolutions);

                if (caps.SupportsHevc == false)
                {
                    _cameraVideoCodec = "H264";
                }

                if (caps.SupportedFrameRates.Count > 0 &&
                    !caps.SupportedFrameRates.Contains(_cameraVideoFrameRate))
                {
                    _cameraVideoFrameRate = caps.SupportedFrameRates[caps.SupportedFrameRates.Count - 1];
                }

                if (!caps.SupportsStabilization)
                {
                    _cameraVideoStabilization = false;
                }
            }

            OnPropertyChanged(nameof(HasVideoRecordingSupport));
            OnPropertyChanged(nameof(ShowVideoStabilization));
            OnPropertyChanged(nameof(CameraVideoResolutionLabels));
            OnPropertyChanged(nameof(CameraVideoResolutionIndex));
            OnPropertyChanged(nameof(CameraVideoCodecLabels));
            OnPropertyChanged(nameof(CameraVideoCodecIndex));
            OnPropertyChanged(nameof(CameraVideoFrameRateLabels));
            OnPropertyChanged(nameof(CameraVideoFrameRateIndex));
            OnPropertyChanged(nameof(CameraVideoBitrateLabels));
            OnPropertyChanged(nameof(CameraVideoBitrateIndex));
            OnPropertyChanged(nameof(CameraVideoOrientationLabels));
            OnPropertyChanged(nameof(CameraVideoOrientationIndex));
        }

        public bool CameraShowLevel
        {
            get => _cameraShowLevel;
            set => SetProperty(ref _cameraShowLevel, value);
        }

        public string[] CameraGridModeLabels => new[]
        {
            LocalizationManager.Tr("CamGridOff"),
            LocalizationManager.Tr("CamGridThirds"),
            LocalizationManager.Tr("CamGridGolden"),
            LocalizationManager.Tr("CamGridCrosshair"),
            LocalizationManager.Tr("CamGridDiagonal")
        };

        public string CameraGridMode
        {
            get => _cameraGridMode;
            set
            {
                string norm = CameraSettings.NormalizeGridMode(value);
                if (SetProperty(ref _cameraGridMode, norm))
                {
                    OnPropertyChanged(nameof(CameraGridModeIndex));
                }
            }
        }

        public int CameraGridModeIndex
        {
            get
            {
                int idx = 0;
                for (int i = 0; i < CameraSettings.GridModes.Count; i++)
                {
                    if (string.Equals(CameraSettings.GridModes[i], _cameraGridMode, StringComparison.OrdinalIgnoreCase))
                    {
                        idx = i;
                        break;
                    }
                }
                return idx;
            }
            set
            {
                int idx = Math.Clamp(value, 0, CameraSettings.GridModes.Count - 1);
                CameraGridMode = CameraSettings.GridModes[idx];
            }
        }

        public string[] CameraPreviewQualityLabels => new[]
        {
            LocalizationManager.Tr("CamQualityAuto"),
            LocalizationManager.Tr("CamQualityHigh"),
            LocalizationManager.Tr("CamQualityBalanced"),
            LocalizationManager.Tr("CamQualityPerformance")
        };

        public string CameraPreviewQuality
        {
            get => _cameraPreviewQuality;
            set
            {
                string norm = CameraSettings.NormalizePreviewQuality(value);
                if (SetProperty(ref _cameraPreviewQuality, norm))
                {
                    OnPropertyChanged(nameof(CameraPreviewQualityIndex));
                }
            }
        }

        public int CameraPreviewQualityIndex
        {
            get
            {
                int idx = 0;
                for (int i = 0; i < CameraSettings.PreviewQualities.Count; i++)
                {
                    if (string.Equals(CameraSettings.PreviewQualities[i], _cameraPreviewQuality, StringComparison.OrdinalIgnoreCase))
                    {
                        idx = i;
                        break;
                    }
                }
                return idx;
            }
            set
            {
                int idx = Math.Clamp(value, 0, CameraSettings.PreviewQualities.Count - 1);
                CameraPreviewQuality = CameraSettings.PreviewQualities[idx];
            }
        }

        public bool CameraAutoExposure
        {
            get => _cameraAutoExposure;
            set => SetProperty(ref _cameraAutoExposure, value);
        }

        public double CameraExposureCompensationEv
        {
            get => _cameraExposureCompensationEv;
            set
            {
                if (SetProperty(ref _cameraExposureCompensationEv, Math.Clamp(value, -3.0, 3.0)))
                {
                    OnPropertyChanged(nameof(CameraEvDisplayText));
                }
            }
        }

        public string CameraEvDisplayText => $"{_cameraExposureCompensationEv:+0.0;-0.0;0.0} EV";

        public bool CameraWhiteBalanceAuto
        {
            get => _cameraWhiteBalanceAuto;
            set => SetProperty(ref _cameraWhiteBalanceAuto, value);
        }

        public double CameraWhiteBalanceKelvin
        {
            get => _cameraWhiteBalanceKelvin;
            set
            {
                if (SetProperty(ref _cameraWhiteBalanceKelvin, Math.Clamp(value, 2500.0, 9500.0)))
                {
                    OnPropertyChanged(nameof(CameraKelvinDisplayText));
                }
            }
        }

        public string CameraKelvinDisplayText => $"{_cameraWhiteBalanceKelvin:0} K";

        public int CameraIso
        {
            get => _cameraIso;
            set => SetProperty(ref _cameraIso, Math.Clamp(value, 25, 409600));
        }

        public double CameraShutterSeconds
        {
            get => _cameraShutterSeconds;
            set => SetProperty(ref _cameraShutterSeconds, Math.Clamp(value, 1.0 / 8000.0, 30.0));
        }

        public ObservableCollection<CameraRecipeItemViewModel> CameraRecipes { get; } = new();
        public bool HasCameraRecipes => CameraRecipes.Count > 0;
        public string CameraRecipeCountBadge => CameraRecipes.Count.ToString();

        public PreferencesViewModel(
            ISettingsService settingsService,
            ILicenseService? licenseService = null,
            IUpdateService? updateService = null,
            IDialogService? dialogService = null,
            ILightroomPresetService? lightroomPresetService = null,
            Func<CameraVideoCapabilities?>? cameraCapabilitiesProvider = null)
        {
            _settingsService = settingsService;
            _cameraCapabilitiesProvider = cameraCapabilitiesProvider;
            _licenseService = licenseService ?? LicenseService.Instance ?? new LicenseService(_settingsService);
            _updateService = updateService ?? new UpdateService(_settingsService);
            _dialogService = dialogService;
            _lightroomPresetService = lightroomPresetService ?? LightroomPresetService.Instance ?? new LightroomPresetService(_licenseService);
            var settings = _settingsService.Settings;

            _checkForUpdatesOnStartup = settings.CheckForUpdatesOnStartup;

            bool wasPro = _licenseService.IsPro;
            _licenseChangedHandler = (s, status) =>
            {
                bool becamePro = status.IsPro && !wasPro;
                wasPro = status.IsPro;

                if (status.IsPro)
                {
                    _losslessCompression = true;
                    _maxConcurrentConversions = DefaultConcurrency;
                }

                if (becamePro)
                {
                    _ = RefreshDevicesAsync();
                }
                else
                {
                    UpdateRegisteredDevicesCollection();
                }
                OnPropertyChanged(nameof(IsPro));
                OnPropertyChanged(nameof(LicenseStatusText));
                OnPropertyChanged(nameof(LicenseDescriptionText));
                OnPropertyChanged(nameof(IsWindowsContextMenuEnabled));
                OnPropertyChanged(nameof(LosslessCompression));
                OnPropertyChanged(nameof(MaxConcurrentConversions));
                OnPropertyChanged(nameof(ConcurrencyHint));
                OnPropertyChanged(nameof(IsAccountLoggedIn));
                OnPropertyChanged(nameof(AccountDisplayText));
                OnPropertyChanged(nameof(AccountDisplayName));
                OnPropertyChanged(nameof(SlotInfoText));
                OnPropertyChanged(nameof(ShowDeviceManagement));
                OnPropertyChanged(nameof(CanActivateThisDevice));
                OnPropertyChanged(nameof(HasAccountLicense));
            };
            _licenseService.LicenseChanged += _licenseChangedHandler;

            _devicesChangedHandler = (s, e) => UpdateRegisteredDevicesCollection();
            _licenseService.DevicesChanged += _devicesChangedHandler;

            _language = settings.Language is { Length: > 0 } savedLanguage
                ? LocalizationManager.NormalizeLanguageCode(savedLanguage)
                : LocalizationManager.ActiveLanguageCode;
            _themeMode = string.IsNullOrEmpty(settings.ThemeMode)
                ? (settings.IsDarkTheme ? "Dark" : "Light")
                : settings.ThemeMode;
            _isDarkTheme = _themeMode != "Light";
            _backupOriginalFile = settings.BackupOriginalFile;
            _embedOriginalRaw = settings.EmbedOriginalRaw;
            _verifyFileIntegrity = settings.VerifyFileIntegrity;
            _skipThumbnailGeneration = settings.SkipThumbnailGeneration;
            _autoOpenInLightroom = settings.AutoOpenInLightroom;
            _autoOpenInCaptureOne = settings.AutoOpenInCaptureOne;
            _losslessCompression = settings.LosslessCompression;
            _appendSuffix = settings.AppendSuffix;
            _suffix = string.IsNullOrWhiteSpace(settings.Suffix) ? "-fujified" : settings.Suffix;
            _createSubfolder = settings.CreateSubfolder;
            _subfolderUseOriginalName = settings.SubfolderUseOriginalName;
            _subfolderSuffix = settings.SubfolderSuffix ?? "-fujified";
            _subfolderCustomName = string.IsNullOrWhiteSpace(settings.SubfolderCustomName) ? "Fujified" : settings.SubfolderCustomName;
            _autoOpenOutputFolder = settings.AutoOpenOutputFolder;
            if (OperatingSystem.IsWindows())
            {
                _isWindowsContextMenuEnabled = _licenseService.IsPro &&
                    (WindowsContextMenuService.IsContextMenuRegistered() || settings.EnableWindowsContextMenu);
            }
            else if (OperatingSystem.IsMacOS())
            {
                _isWindowsContextMenuEnabled = _licenseService.IsPro &&
                    (MacQuickActionService.AreQuickActionsRegistered() || settings.EnableWindowsContextMenu);
            }
            else
            {
                _isWindowsContextMenuEnabled = false;
            }

            int saved = settings.MaxConcurrentConversions;
            if (saved <= 0 || saved > TotalThreads) saved = DefaultConcurrency;
            _maxConcurrentConversions = saved;

            _enableCaptureOneMode = settings.EnableCaptureOneMode;
            _rafContainerPath = settings.RafContainerPath;
            LoadContainersFromSetting(settings.RafContainerPath);
            _exportFailedConversionsLog = settings.ExportFailedConversionsLog;
            _editorCompactView = settings.EditorCompactView;
            _backdropBlur = settings.BackdropBlur ?? Controls.BackdropBlur.DefaultEnabled;
            _backdropBlurDirty = false;
            LoadViewportRendering(settings);
            _editorExportFormat = NormalizeExportFormatKey(settings.EditorExportFormat);
            _editorExportQuality = Math.Clamp(settings.EditorExportQuality, 50, 100);
            _editorExportAuthor = settings.EditorExportAuthor ?? string.Empty;
            _editorExportToSameFolder = settings.EditorExportToSameFolder;
            _editorExportFolder = settings.EditorExportFolder ?? string.Empty;
            _editorExportCreateSubfolder = settings.EditorExportCreateSubfolder;
            _editorExportSubfolderName = string.IsNullOrWhiteSpace(settings.EditorExportSubfolderName) ? "Export" : settings.EditorExportSubfolderName;
            _editorPostExportAction = NormalizePostExportActionKey(settings.EditorPostExportAction);

            BrowseRafContainerFileCommand = new AsyncRelayCommand(ExecuteBrowseRafContainerFileAsync);
            BrowseRafContainerFolderCommand = new AsyncRelayCommand(ExecuteBrowseRafContainerFolderAsync);
            BrowseEditorExportFolderCommand = new AsyncRelayCommand(ExecuteBrowseEditorExportFolderAsync);
            OpenOfficialLutPageCommand = new RelayCommand(() => CrossPlatformLauncher.OpenUrl(OfficialLutService.OfficialDownloadPageUrl));
            InstallLutZipCommand = new AsyncRelayCommand(ExecuteInstallLutZipAsync);
            InstallLutFolderCommand = new AsyncRelayCommand(ExecuteInstallLutFolderAsync);
            ImportCustomLutsCommand = new AsyncRelayCommand(ExecuteImportCustomLutsAsync);
            DeleteCustomLutCommand = new AsyncRelayCommand<CustomLutSpecItemViewModel>(ExecuteDeleteCustomLutAsync);
            OpenCustomLutFolderCommand = new RelayCommand(() =>
            {
                string dir = _lutService.GetCustomLutDirectory();
                try { Directory.CreateDirectory(dir); } catch { }
                CrossPlatformLauncher.OpenPath(dir);
                OnPropertyChanged(nameof(HasCustomLutFolder));
            });
            ToggleCustomLutInputSpaceCommand = new RelayCommand<CustomLutSpecItemViewModel>(item =>
            {
                if (item == null) return;
                var next = item.InputSpace switch
                {
                    CustomLutInputSpace.FLog2 => CustomLutInputSpace.StandardLog,
                    CustomLutInputSpace.StandardLog => CustomLutInputSpace.Rec709Srgb,
                    _ => CustomLutInputSpace.FLog2
                };
                _lutService.SetCustomLutInputSpace(item.Id, next);
                RefreshCustomLuts();
                SyncLutChangesToWorkspace();
            });
            RefreshLutStatus();
            RefreshCustomLuts();
            LoadCameraSettings(settings);
            RefreshCameraRecipes();
            ClearRafContainerCommand = new RelayCommand(ClearAllContainers);
            OpenPixlsUsCommand = new RelayCommand(() => CrossPlatformLauncher.OpenUrl("https://raw.pixls.us/"));
            OpenDngLabDbCommand = new RelayCommand(() => CrossPlatformLauncher.OpenUrl("https://rawdb.dnglab.org/"));
            OpenLatestFailureLogCommand = new RelayCommand(() =>
            {
                string logPath = ConversionLogService.GetLatestFailureLogPath();
                if (File.Exists(logPath))
                {
                    CrossPlatformLauncher.OpenPath(logPath);
                }
            });

            SaveCommand = new RelayCommand(Save);
            CloseCommand = new RelayCommand(Close);

            UpgradeToProCommand = new RelayCommand(() =>
            {
                CrossPlatformLauncher.OpenUrl("https://fujifier.cc/pro");
            });

            InstallLightroomPresetsCommand = new AsyncRelayCommand(InstallLightroomPresetsAsync);
            ExportLightroomPresetsCommand = new AsyncRelayCommand(ExportLightroomPresetsAsync);

            SetKeyTabCommand = new RelayCommand(() => IsAccountTabActive = false);
            SetAccountTabCommand = new RelayCommand(() => IsAccountTabActive = true);

            SelectGeneralTabCommand = new RelayCommand(() => SelectedTab = PreferencesTab.General);
            SelectCameraTabCommand = new RelayCommand(() => SelectedTab = PreferencesTab.Camera);
            SelectEditorTabCommand = new RelayCommand(() => SelectedTab = PreferencesTab.Editor);
            SelectPerformanceTabCommand = new RelayCommand(() => SelectedTab = PreferencesTab.Performance);
            SelectFileHandlingTabCommand = new RelayCommand(() => SelectedTab = PreferencesTab.FileHandling);
            SelectExperimentalTabCommand = new RelayCommand(() => SelectedTab = PreferencesTab.Experimental);
            SelectLicenseTabCommand = new RelayCommand(() => SelectedTab = PreferencesTab.License);
            SelectUpdatesTabCommand = new RelayCommand(() => SelectedTab = PreferencesTab.Updates);

            _languageChangedHandler = (s, e) =>
            {
                OnPropertyChanged(nameof(CurrentSectionTitle));
                OnPropertyChanged(nameof(ContextMenuTitle));
                OnPropertyChanged(nameof(ContextMenuDesc));
                OnPropertyChanged(nameof(CameraGridModeLabels));
                OnPropertyChanged(nameof(CameraPreviewQualityLabels));
                OnPropertyChanged(nameof(CameraFlashModeLabels));
                OnPropertyChanged(nameof(CameraVideoBitrateLabels));
                OnPropertyChanged(nameof(CameraVideoOrientationLabels));
            };
            LocalizationManager.Instance.LanguageChanged += _languageChangedHandler;

            LoginWithGoogleCommand = new AsyncRelayCommand(async () =>
            {
                if (IsGoogleLoggingIn) return;
                IsGoogleLoggingIn = true;
                LicenseMessageText = "Opening browser for Google Sign-In...";
                LicenseMessageColor = "#A0A0AC";
                HasLicenseMessage = true;

                try
                {
                    var res = await _licenseService.LoginWithGoogleOAuthAsync(msg =>
                    {
                        LicenseMessageText = msg;
                        LicenseMessageColor = "#A0A0AC";
                        HasLicenseMessage = true;
                    });

                    if (res.Success)
                    {
                        if (_licenseService.IsPro)
                        {
                            _losslessCompression = true;
                            _maxConcurrentConversions = DefaultConcurrency;
                            _settingsService.Settings.LosslessCompression = true;
                            _settingsService.Settings.MaxConcurrentConversions = DefaultConcurrency;
                            _settingsService.Save();
                        }
                        string msg = res.ErrorMessage ?? "Signed in with Google and license synced!";
                        LicenseMessageText = $"✔ {msg}";
                        LicenseMessageColor = "#01D701";
                        HasLicenseMessage = true;
                        await ShowResultDialogAsync("Google Sign-In Successful", msg, isSuccess: true);
                    }
                    else
                    {
                        string msg = res.ErrorMessage ?? "Google Sign-In failed.";
                        LicenseMessageText = msg;
                        LicenseMessageColor = "#E74C3C";
                        HasLicenseMessage = true;
                    }
                }
                finally
                {
                    IsGoogleLoggingIn = false;
                }
            });

            RetrieveLicenseCommand = new AsyncRelayCommand(async () =>
            {
                if (IsRetrievingLicense) return;
                IsRetrievingLicense = true;
                LicenseMessageText = "Retrieving license from fujifier.cc...";
                LicenseMessageColor = "#A0A0AC";
                HasLicenseMessage = true;

                try
                {
                    var res = await _licenseService.RetrieveLicenseFromAccountAsync();
                    if (res.Success && _licenseService.IsPro)
                    {
                        string msg = res.ErrorMessage ?? "Pro license retrieved and activated on this device!";
                        LicenseMessageText = $"✔ {msg}";
                        LicenseMessageColor = "#01D701";
                        HasLicenseMessage = true;
                        _losslessCompression = true;
                        _maxConcurrentConversions = DefaultConcurrency;
                        _settingsService.Settings.LosslessCompression = true;
                        _settingsService.Settings.MaxConcurrentConversions = DefaultConcurrency;
                        _settingsService.Save();
                        await ShowResultDialogAsync("License Retrieved", msg, isSuccess: true);
                    }
                    else if (res.Success)
                    {
                        string msg = res.ErrorMessage ?? "Checked account. No active Pro license found on fujifier.cc.";
                        LicenseMessageText = msg;
                        LicenseMessageColor = "#F39C12";
                        HasLicenseMessage = true;
                    }
                    else
                    {
                        string msg = res.ErrorMessage ?? "Failed to retrieve license.";
                        LicenseMessageText = msg;
                        LicenseMessageColor = "#E74C3C";
                        HasLicenseMessage = true;
                    }
                }
                finally
                {
                    IsRetrievingLicense = false;
                }
            });

            AccountLoginCommand = new AsyncRelayCommand(async () =>
            {
                if (string.IsNullOrWhiteSpace(AccountEmailInput) || string.IsNullOrWhiteSpace(AccountPasswordInput))
                {
                    LicenseMessageText = "Please enter both your account email and password.";
                    LicenseMessageColor = "#E74C3C";
                    HasLicenseMessage = true;
                    return;
                }

                LicenseMessageText = "Signing in to fujifier.cc...";
                LicenseMessageColor = "#A0A0AC";
                HasLicenseMessage = true;

                var res = await _licenseService.LoginWithAccountAsync(AccountEmailInput, AccountPasswordInput);
                if (res.Success)
                {
                    if (_licenseService.IsPro)
                    {
                        _losslessCompression = true;
                        _maxConcurrentConversions = DefaultConcurrency;
                        _settingsService.Settings.LosslessCompression = true;
                        _settingsService.Settings.MaxConcurrentConversions = DefaultConcurrency;
                        _settingsService.Save();
                    }
                    string msg = res.ErrorMessage ?? "Signed in successfully and license synced!";
                    LicenseMessageText = $"✔ {msg}";
                    LicenseMessageColor = "#01D701";
                    HasLicenseMessage = true;
                    AccountPasswordInput = string.Empty;
                    await ShowResultDialogAsync("Sign-In Successful", msg, isSuccess: true);
                }
                else
                {
                    string msg = res.ErrorMessage ?? "Authentication failed.";
                    LicenseMessageText = msg;
                    LicenseMessageColor = "#E74C3C";
                    HasLicenseMessage = true;
                }
            });

            ForgotPasswordCommand = new AsyncRelayCommand(async () =>
            {
                if (string.IsNullOrWhiteSpace(AccountEmailInput))
                {
                    LicenseMessageText = "Please enter your account email above first.";
                    LicenseMessageColor = "#F39C12";
                    HasLicenseMessage = true;
                    return;
                }

                LicenseMessageText = "Sending password reset link...";
                LicenseMessageColor = "#A0A0AC";
                HasLicenseMessage = true;

                var (success, msg) = await _licenseService.RequestPasswordResetAsync(AccountEmailInput.Trim());
                LicenseMessageText = success ? $"✔ {msg}" : msg;
                LicenseMessageColor = success ? "#01D701" : "#E74C3C";
                HasLicenseMessage = true;
            });

            LogoutAccountCommand = new AsyncRelayCommand(async () =>
            {
                await _licenseService.LogoutAccountAsync();
                LicenseMessageText = "Disconnected from Fujifier account.";
                LicenseMessageColor = "#A0A0AC";
                HasLicenseMessage = true;
            });

            ActivateLicenseCommand = new AsyncRelayCommand(async () =>
            {
                if (string.IsNullOrWhiteSpace(LicenseKeyInput))
                {
                    LicenseMessageText = "Please enter your license key (e.g. FUJI-XXXX-XXXX-XXXX).";
                    LicenseMessageColor = "#E74C3C";
                    HasLicenseMessage = true;
                    return;
                }

                LicenseMessageText = "Verifying license and activating device slot...";
                LicenseMessageColor = "#A0A0AC";
                HasLicenseMessage = true;

                var res = await _licenseService.ActivateLicenseKeyAsync(LicenseKeyInput);
                if (res.Success)
                {
                    _losslessCompression = true;
                    _maxConcurrentConversions = DefaultConcurrency;
                    _settingsService.Settings.LosslessCompression = true;
                    _settingsService.Settings.MaxConcurrentConversions = DefaultConcurrency;
                    _settingsService.Save();
                    LicenseMessageText = "✔ Pro license activated on this device!";
                    LicenseMessageColor = "#01D701";
                    HasLicenseMessage = true;
                    LicenseKeyInput = string.Empty;
                    await ShowResultDialogAsync("Activation Successful", "Pro license has been verified and activated on this device!", isSuccess: true);
                }
                else
                {
                    string msg = res.ErrorMessage ?? "Invalid license key.";
                    LicenseMessageText = msg;
                    LicenseMessageColor = "#E74C3C";
                    HasLicenseMessage = true;
                }
            });

            DeactivateLicenseCommand = new AsyncRelayCommand(async () =>
            {
                var dialogService = _dialogService ?? new DialogService(_settingsService, _licenseService);
                bool confirmed = await dialogService.ShowConfirmationAsync(
                    OwnerWindow,
                    LocalizationManager.Tr("ConfirmDeactivateDeviceTitle"),
                    LocalizationManager.TrFormat("ConfirmDeactivateDeviceMessage", _licenseService.RegisteredDevices.FirstOrDefault(d => string.Equals(d.DeviceId, _licenseService.CurrentDeviceId, StringComparison.OrdinalIgnoreCase))?.DeviceName ?? "this device"),
                    LocalizationManager.Tr("Deactivate"),
                    LocalizationManager.Tr("Cancel"));

                if (!confirmed) return;

                LicenseMessageText = LocalizationManager.Tr("DeactivatingDevice");
                LicenseMessageColor = "#A0A0AC";
                HasLicenseMessage = true;

                await _licenseService.DeactivateLicenseAsync();
                _losslessCompression = false;
                _maxConcurrentConversions = 1;
                _settingsService.Settings.LosslessCompression = false;
                _settingsService.Settings.MaxConcurrentConversions = 1;
                _settingsService.Save();
                UpdateRegisteredDevicesCollection();
                LicenseMessageText = "License deactivated. Device slot freed on fujifier.cc.";
                LicenseMessageColor = "#A0A0AC";
                HasLicenseMessage = true;
            });

            RefreshDevicesCommand = new AsyncRelayCommand(RefreshDevicesAsync);
            DeactivateDeviceCommand = new AsyncRelayCommand<LicenseDeviceItemViewModel>(DeactivateDeviceAsync);

            OpenAccountDashboardCommand = new RelayCommand(() =>
            {
                CrossPlatformLauncher.OpenUrl(_licenseService.AccountDashboardUrl);
            });

            ActivateThisDeviceCommand = new AsyncRelayCommand(async () =>
            {
                LicenseMessageText = "Activating Pro license on this device...";
                LicenseMessageColor = "#A0A0AC";
                HasLicenseMessage = true;

                var res = await _licenseService.ActivateCurrentDeviceAsync();
                if (res.Success && _licenseService.IsPro)
                {
                    _losslessCompression = true;
                    _maxConcurrentConversions = DefaultConcurrency;
                    _settingsService.Settings.LosslessCompression = true;
                    _settingsService.Settings.MaxConcurrentConversions = DefaultConcurrency;
                    _settingsService.Save();

                    string msg = res.ErrorMessage ?? "Pro license successfully activated on this device!";
                    LicenseMessageText = $"✔ {msg}";
                    LicenseMessageColor = "#01D701";
                    HasLicenseMessage = true;
                    UpdateRegisteredDevicesCollection();
                    await ShowResultDialogAsync("Device Activated", msg, isSuccess: true);
                }
                else
                {
                    string msg = res.ErrorMessage ?? "Could not activate this device. Please check your available device slots.";
                    LicenseMessageText = msg;
                    LicenseMessageColor = "#E74C3C";
                    HasLicenseMessage = true;
                    await ShowResultDialogAsync("Activation Failed", msg, isSuccess: false);
                }
            });

            CheckForUpdatesCommand = new AsyncRelayCommand(async () =>
            {
                IsCheckingForUpdate = true;
                UpdateStatusMessage = "Checking for updates...";
                UpdateStatusColor = "#A0A0AC";
                HasUpdateStatusMessage = true;

                try
                {
                    var result = await _updateService.CheckForUpdateAsync(force: true);
                    if (result.IsUpdateAvailable && result.UpdateInfo != null)
                    {
                        UpdateStatusMessage = $"Update available: {result.UpdateInfo.TagName}!";
                        UpdateStatusColor = "#01D701";

                        if (Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
                        {
                            await UpdateDialog.ShowUpdateDialogAsync(desktop.MainWindow, result.UpdateInfo, _updateService, _settingsService);
                        }
                        else
                        {
                            await UpdateDialog.ShowUpdateDialogAsync(null, result.UpdateInfo, _updateService, _settingsService);
                        }
                    }
                    else if (result.Success && !result.IsUpdateAvailable)
                    {
                        UpdateStatusMessage = $"You're on the latest version ({_updateService.CurrentVersionString}).";
                        UpdateStatusColor = "#01D701";
                    }
                    else
                    {
                        UpdateStatusMessage = result.ErrorMessage ?? "Could not check for updates.";
                        UpdateStatusColor = "#E74C3C";
                    }
                }
                catch (Exception ex)
                {
                    UpdateStatusMessage = $"Error: {ex.Message}";
                    UpdateStatusColor = "#E74C3C";
                }
                finally
                {
                    IsCheckingForUpdate = false;
                }
            });

            OpenAboutCommand = new AsyncRelayCommand(ExecuteOpenAboutAsync);

            UpdateRegisteredDevicesCollection();
            if (_licenseService.IsPro || _licenseService.IsAccountLoggedIn)
            {
                _ = RefreshDevicesAsync();
            }
        }

        /// <summary>
        /// PreferencesViewModel instances created for a modal dialog subscribe to app-lifetime
        /// events; the dialog owner calls Dispose once the dialog is closed so the instance can be
        /// collected. The cached mobile instance is kept alive and simply stays subscribed.
        /// </summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _licenseService.LicenseChanged -= _licenseChangedHandler;
            _licenseService.DevicesChanged -= _devicesChangedHandler;
            LocalizationManager.Instance.LanguageChanged -= _languageChangedHandler;
            GC.SuppressFinalize(this);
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
                    System.Diagnostics.Debug.WriteLine($"[PreferencesViewModel] Posted operation failed: {ex}");
                }
            });
        }

        /// <summary>
        /// Writes every preference staged in this view model and applies the live
        /// language/theme. Shared by Done and Close: Close is not a revert (owner
        /// decision B2-002), so it must not silently drop edits that are only
        /// persisted here rather than on each setter.
        /// </summary>
        private void PersistAll()
        {
            var s = _settingsService.Settings;
            s.Language = _language;
            LocalizationManager.Instance.SetLanguage(_language);
            s.ThemeMode = _themeMode;
            s.BackupOriginalFile = _backupOriginalFile;
            s.EmbedOriginalRaw = _embedOriginalRaw;
            s.VerifyFileIntegrity = _verifyFileIntegrity;
            s.SkipThumbnailGeneration = _skipThumbnailGeneration;
            s.LosslessCompression = _licenseService.IsPro && _losslessCompression;
            s.MaxConcurrentConversions = _licenseService.IsPro ? _maxConcurrentConversions : 1;
            s.AutoOpenInLightroom = _autoOpenInLightroom;
            s.AutoOpenInCaptureOne = _autoOpenInCaptureOne;
            s.AppendSuffix = _appendSuffix;
            s.Suffix = string.IsNullOrWhiteSpace(_suffix) ? "-fujified" : _suffix.Trim();
            s.CreateSubfolder = IsSubfolderOptionSupported && _createSubfolder;
            s.SubfolderUseOriginalName = _subfolderUseOriginalName;
            s.SubfolderSuffix = _subfolderSuffix;
            s.SubfolderCustomName = string.IsNullOrWhiteSpace(_subfolderCustomName) ? "Fujified" : _subfolderCustomName.Trim();
            s.AutoOpenOutputFolder = _autoOpenOutputFolder;
            s.ExportFailedConversionsLog = _exportFailedConversionsLog;
            s.CheckForUpdatesOnStartup = _checkForUpdatesOnStartup;
            s.EditorCompactView = _editorCompactView;
            // A never-chosen preference stays null (platform default) until the
            // user actually flips the row, like ViewportRendering above.
            if (_backdropBlurDirty)
            {
                s.BackdropBlur = _backdropBlur;
                Controls.BackdropBlur.Configure(_backdropBlur);
            }
            // A never-chosen preference stays null (absent from settings.json)
            // until the user actually changes the row in this dialog.
            if (_viewportRenderingDirty)
            {
                s.ViewportRendering = ViewportRenderingFromIndex(_viewportRenderingIndex);
            }
            s.EditorExportFormat = _editorExportFormat;
            s.EditorExportQuality = Math.Clamp(_editorExportQuality, 50, 100);
            s.EditorExportAuthor = _editorExportAuthor?.Trim() ?? string.Empty;
            s.EditorExportToSameFolder = _editorExportToSameFolder;
            s.EditorExportFolder = _editorExportFolder?.Trim() ?? string.Empty;
            s.EditorExportCreateSubfolder = _editorExportCreateSubfolder;
            s.EditorExportSubfolderName = Fujify.Services.PhotoEditor.ImageGeometryTransform.SanitizeSubfolderName(_editorExportSubfolderName);
            s.EditorPostExportAction = _editorPostExportAction;
            WriteCameraSettings(s.Camera);
            s.EnableCaptureOneMode = _enableCaptureOneMode;
            if (RafContainers.Count > 0)
            {
                _rafContainerPath = string.Join(";", RafContainers.Select(c => c.FilePath));
            }
            s.RafContainerPath = string.IsNullOrWhiteSpace(_rafContainerPath) ? null : _rafContainerPath.Trim();

            if (OperatingSystem.IsWindows())
            {
                if (_isWindowsContextMenuEnabled && _licenseService.IsPro)
                {
                    WindowsContextMenuService.RegisterContextMenu();
                    s.EnableWindowsContextMenu = true;
                }
                else if (s.EnableWindowsContextMenu || WindowsContextMenuService.IsContextMenuRegistered())
                {
                    WindowsContextMenuService.UnregisterContextMenu();
                    s.EnableWindowsContextMenu = false;
                }
            }
            else if (OperatingSystem.IsMacOS())
            {
                if (_isWindowsContextMenuEnabled && _licenseService.IsPro)
                {
                    MacQuickActionService.RegisterQuickActions();
                    s.EnableWindowsContextMenu = true;
                }
                else if (s.EnableWindowsContextMenu || MacQuickActionService.AreQuickActionsRegistered())
                {
                    MacQuickActionService.UnregisterQuickActions();
                    s.EnableWindowsContextMenu = false;
                }
            }

            _settingsService.Save();
            App.ApplyTheme(_themeMode);
        }

        private void Save()
        {
            PersistAll();
            CloseAction?.Invoke(true);
        }

        /// <summary>
        /// Closes without reverting anything. Language and theme are already live, and
        /// staged edits are persisted first; a true revert would need a transaction
        /// layer, which is explicitly out of scope.
        /// </summary>
        private void Close()
        {
            PersistAll();
            CloseAction?.Invoke(false);
        }

        public void RefreshFromSettings()
        {
            var settings = _settingsService.Settings;
            _checkForUpdatesOnStartup = settings.CheckForUpdatesOnStartup;
            _language = settings.Language is { Length: > 0 } savedLanguage
                ? LocalizationManager.NormalizeLanguageCode(savedLanguage)
                : LocalizationManager.ActiveLanguageCode;
            _themeMode = string.IsNullOrEmpty(settings.ThemeMode)
                ? (settings.IsDarkTheme ? "Dark" : "Light")
                : settings.ThemeMode;
            _isDarkTheme = _themeMode != "Light";
            _backupOriginalFile = settings.BackupOriginalFile;
            _embedOriginalRaw = settings.EmbedOriginalRaw;
            _verifyFileIntegrity = settings.VerifyFileIntegrity;
            _skipThumbnailGeneration = settings.SkipThumbnailGeneration;
            _autoOpenInLightroom = settings.AutoOpenInLightroom;
            _autoOpenInCaptureOne = settings.AutoOpenInCaptureOne;
            _losslessCompression = settings.LosslessCompression;
            _appendSuffix = settings.AppendSuffix;
            _suffix = string.IsNullOrWhiteSpace(settings.Suffix) ? "-fujified" : settings.Suffix;
            _createSubfolder = settings.CreateSubfolder;
            _subfolderUseOriginalName = settings.SubfolderUseOriginalName;
            _subfolderSuffix = settings.SubfolderSuffix ?? "-fujified";
            _subfolderCustomName = string.IsNullOrWhiteSpace(settings.SubfolderCustomName) ? "Fujified" : settings.SubfolderCustomName;
            _autoOpenOutputFolder = settings.AutoOpenOutputFolder;
            if (OperatingSystem.IsWindows())
            {
                _isWindowsContextMenuEnabled = _licenseService.IsPro &&
                    (WindowsContextMenuService.IsContextMenuRegistered() || settings.EnableWindowsContextMenu);
            }
            else if (OperatingSystem.IsMacOS())
            {
                _isWindowsContextMenuEnabled = _licenseService.IsPro &&
                    (MacQuickActionService.AreQuickActionsRegistered() || settings.EnableWindowsContextMenu);
            }
            else
            {
                _isWindowsContextMenuEnabled = false;
            }

            int saved = settings.MaxConcurrentConversions;
            if (saved <= 0 || saved > TotalThreads) saved = DefaultConcurrency;
            _maxConcurrentConversions = saved;

            _enableCaptureOneMode = settings.EnableCaptureOneMode;
            _rafContainerPath = settings.RafContainerPath;
            LoadContainersFromSetting(settings.RafContainerPath);
            _exportFailedConversionsLog = settings.ExportFailedConversionsLog;
            _editorCompactView = settings.EditorCompactView;
            _backdropBlur = settings.BackdropBlur ?? Controls.BackdropBlur.DefaultEnabled;
            _backdropBlurDirty = false;
            LoadViewportRendering(settings);
            _editorExportFormat = NormalizeExportFormatKey(settings.EditorExportFormat);
            _editorExportQuality = Math.Clamp(settings.EditorExportQuality, 50, 100);
            _editorExportAuthor = settings.EditorExportAuthor ?? string.Empty;
            _editorExportToSameFolder = settings.EditorExportToSameFolder;
            _editorExportFolder = settings.EditorExportFolder ?? string.Empty;
            _editorExportCreateSubfolder = settings.EditorExportCreateSubfolder;
            _editorExportSubfolderName = string.IsNullOrWhiteSpace(settings.EditorExportSubfolderName) ? "Export" : settings.EditorExportSubfolderName;
            _editorPostExportAction = NormalizePostExportActionKey(settings.EditorPostExportAction);

            LoadCameraSettings(settings);
            RefreshCameraRecipes();
            RefreshCustomLuts();

            UpdateRegisteredDevicesCollection();
            if (_licenseService.IsPro || _licenseService.IsAccountLoggedIn)
            {
                _ = RefreshDevicesAsync();
            }

            OnPropertyChanged(string.Empty);
        }

        private void LoadCameraSettings(AppSettings settings)
        {
            var camera = settings.Camera ?? new CameraSettings();
            _cameraCaptureRaw = camera.CaptureRaw;
            _cameraUltraHdr = camera.UltraHdr;
            _cameraBurstFrameCount = CameraSettings.ClampBurstFrameCount(camera.BurstFrameCount);
            _cameraFlashMode = CameraSettings.NormalizeFlashMode(camera.FlashMode);
            _cameraRecordAudio = camera.RecordAudio;
            _cameraGridMode = CameraSettings.NormalizeGridMode(camera.GridMode);
            _cameraShowLevel = camera.ShowLevel;
            _cameraPreviewQuality = CameraSettings.NormalizePreviewQuality(camera.PreviewQuality);
            _cameraAutoExposure = camera.AutoExposure;
            _cameraExposureCompensationEv = Math.Clamp(camera.ExposureCompensationEv, -3f, 3f);
            _cameraWhiteBalanceAuto = camera.WhiteBalanceAuto;
            _cameraWhiteBalanceKelvin = Math.Clamp(camera.WhiteBalanceKelvin, 2500f, 9500f);
            _cameraIso = Math.Clamp(camera.Iso, 25, 409600);
            _cameraShutterSeconds = Math.Clamp(camera.ShutterSeconds, 1.0 / 8000.0, 30.0);
            _cameraVideoResolution = CameraVideoSettingsPlanner.NormalizeResolution(camera.VideoResolution);
            _cameraVideoCodec = string.Equals(camera.VideoCodec?.Trim(), "HEVC", StringComparison.OrdinalIgnoreCase) ? "HEVC" : "H264";
            _cameraVideoFrameRate = camera.VideoFrameRate >= 60 ? 60 : 30;
            _cameraVideoBitrateQuality = CameraVideoSettingsPlanner.NormalizeBitrateQuality(camera.VideoBitrateQuality);
            _cameraVideoStabilization = camera.VideoStabilization;
            _cameraVideoOrientation = CameraVideoSettingsPlanner.NormalizeOrientation(camera.VideoOrientation);
            RefreshCameraVideoCapabilities();
        }

        private void WriteCameraSettings(CameraSettings camera)
        {
            camera.CaptureRaw = _cameraCaptureRaw;
            camera.UltraHdr = _cameraUltraHdr;
            camera.BurstFrameCount = CameraSettings.ClampBurstFrameCount(_cameraBurstFrameCount);
            camera.FlashMode = CameraSettings.NormalizeFlashMode(_cameraFlashMode);
            camera.Flash = string.Equals(camera.FlashMode, "On", StringComparison.Ordinal);
            camera.RecordAudio = _cameraRecordAudio;
            camera.GridMode = CameraSettings.NormalizeGridMode(_cameraGridMode);
            camera.ShowLevel = _cameraShowLevel;
            camera.PreviewQuality = CameraSettings.NormalizePreviewQuality(_cameraPreviewQuality);
            camera.AutoExposure = _cameraAutoExposure;
            camera.ExposureCompensationEv = (float)_cameraExposureCompensationEv;
            camera.WhiteBalanceAuto = _cameraWhiteBalanceAuto;
            camera.WhiteBalanceKelvin = (float)_cameraWhiteBalanceKelvin;
            camera.Iso = _cameraIso;
            camera.ShutterSeconds = _cameraShutterSeconds;
            camera.VideoResolution = CameraVideoSettingsPlanner.NormalizeResolution(_cameraVideoResolution);
            camera.VideoCodec = string.Equals(_cameraVideoCodec, "HEVC", StringComparison.OrdinalIgnoreCase) &&
                                (_videoCapabilities == null || _videoCapabilities.SupportsHevc)
                ? "HEVC"
                : "H264";
            camera.VideoFrameRate = _cameraVideoFrameRate >= 60 ? 60 : 30;
            camera.VideoBitrateQuality = CameraVideoSettingsPlanner.NormalizeBitrateQuality(_cameraVideoBitrateQuality);
            camera.VideoStabilization = _cameraVideoStabilization;
            camera.VideoOrientation = CameraVideoSettingsPlanner.NormalizeOrientation(_cameraVideoOrientation);
            camera.Normalize();
        }

        private void UpdateRegisteredDevicesCollection()
        {
            if (Avalonia.Application.Current == null || Dispatcher.UIThread.CheckAccess())
            {
                ApplyRegisteredDevices();
            }
            else
            {
                Dispatcher.UIThread.Post(ApplyRegisteredDevices);
            }

            void ApplyRegisteredDevices()
            {
                RegisteredDevices.Clear();
                string curId = _licenseService.CurrentDeviceId;
                foreach (var d in _licenseService.RegisteredDevices)
                {
                    RegisteredDevices.Add(new LicenseDeviceItemViewModel(d, string.Equals(d.DeviceId, curId, StringComparison.OrdinalIgnoreCase)));
                }
                OnPropertyChanged(nameof(HasRegisteredDevices));
                OnPropertyChanged(nameof(ShowDeviceManagement));
                OnPropertyChanged(nameof(CanActivateThisDevice));
                OnPropertyChanged(nameof(HasAccountLicense));
                OnPropertyChanged(nameof(SlotInfoText));
                OnPropertyChanged(nameof(LicenseDescriptionText));
            }
        }

        public async Task RefreshDevicesAsync()
        {
            if (IsLoadingDevices) return;
            if (!_licenseService.IsPro && !_licenseService.IsAccountLoggedIn)
            {
                UpdateRegisteredDevicesCollection();
                return;
            }

            IsLoadingDevices = true;
            try
            {
                await _licenseService.FetchRegisteredDevicesAsync();
                UpdateRegisteredDevicesCollection();
            }
            finally
            {
                IsLoadingDevices = false;
            }
        }

        private async Task DeactivateDeviceAsync(LicenseDeviceItemViewModel? deviceItem)
        {
            if (deviceItem == null) return;

            var dialogService = _dialogService ?? new DialogService(_settingsService, _licenseService);
            bool confirmed = await dialogService.ShowConfirmationAsync(
                OwnerWindow,
                LocalizationManager.Tr("ConfirmDeactivateDeviceTitle"),
                LocalizationManager.TrFormat("ConfirmDeactivateDeviceMessage", deviceItem.DeviceName),
                LocalizationManager.Tr("Deactivate"),
                LocalizationManager.Tr("Cancel"));

            if (!confirmed) return;

            LicenseMessageText = LocalizationManager.Tr("DeactivatingDevice");
            LicenseMessageColor = "#A0A0AC";
            HasLicenseMessage = true;

            bool success = await _licenseService.DeactivateRemoteDeviceAsync(deviceItem.DeviceId);
            if (success)
            {
                if (deviceItem.IsCurrentDevice)
                {
                    _losslessCompression = false;
                    _maxConcurrentConversions = 1;
                    _settingsService.Settings.LosslessCompression = false;
                    _settingsService.Settings.MaxConcurrentConversions = 1;
                    _settingsService.Save();
                }

                string msg = LocalizationManager.TrFormat("DeviceDeactivatedSuccess", deviceItem.DeviceName);
                LicenseMessageText = $"✔ {msg}";
                LicenseMessageColor = "#01D701";
                HasLicenseMessage = true;
                UpdateRegisteredDevicesCollection();
                await ShowResultDialogAsync(LocalizationManager.Tr("ConfirmDeactivateDeviceTitle"), msg, isSuccess: true);
            }
            else
            {
                string errorMsg = "Failed to deactivate device on server. Please check your internet connection.";
                LicenseMessageText = errorMsg;
                LicenseMessageColor = "#E74C3C";
                HasLicenseMessage = true;
                await ShowResultDialogAsync("Deactivation Failed", errorMsg, isSuccess: false);
            }
        }

        private async Task InstallLightroomPresetsAsync()
        {
            if (!_licenseService.IsPro)
            {
                await ShowResultDialogAsync(
                    "Fujifier Pro Feature",
                    "Automatic 1-click Lightroom preset installation is exclusive to Fujifier Pro.\n\nUpgrade to Pro to unlock instant preset installation directly into Adobe Lightroom & Camera Raw.",
                    isSuccess: false);
                return;
            }

            try
            {
                IsInstallingPresets = true;
                PresetInstallProgress = 0;
                PresetInstallStatusText = "Preparing presets...";

                var progress = new Progress<(int current, int total, string presetName)>(info =>
                {
                    PresetInstallProgress = (double)info.current / info.total * 100.0;
                    PresetInstallStatusText = $"Installing {info.presetName} ({info.current}/{info.total})...";
                });

                PresetInstallResult result = null!;
                await Task.Run(async () =>
                {
                    string? baseDir = _lightroomPresetService.DetectLightroomSettingsDirectory();
                    if (string.IsNullOrEmpty(baseDir))
                    {
                        result = new PresetInstallResult(false, 0, null, "Adobe Camera Raw / Lightroom settings directory could not be located on this system. You can use 'Export Presets (.zip)' to save the preset pack manually.");
                        return;
                    }

                    string targetDir = Path.Combine(baseDir, "Fujifier Film Simulations");
                    if (!Directory.Exists(targetDir))
                    {
                        Directory.CreateDirectory(targetDir);
                    }

                    int count = 0;
                    int total = _lightroomPresetService.Presets.Count;
                    foreach (var preset in _lightroomPresetService.Presets)
                    {
                        string xml = _lightroomPresetService.GeneratePresetXml(preset);
                        string path = Path.Combine(targetDir, preset.FileName);
                        File.WriteAllText(path, xml, System.Text.Encoding.UTF8);
                        count++;
                        ((IProgress<(int, int, string)>)progress).Report((count, total, preset.DisplayName));
                        await Task.Delay(25);
                    }

                    result = new PresetInstallResult(true, count, targetDir, null);
                });

                if (result.Success)
                {
                    string msg = $"Successfully installed {result.Count} Fujifilm film simulation presets into Adobe Lightroom & Camera Raw!\n\n" +
                                 $"Installed folder:\n{result.TargetPath}\n\n" +
                                 $"Restart or open Lightroom/Camera Raw to see them in your Develop Presets panel under 'Fujifilm Film Simulations (Fujifier)'.\n\n" +
                                 $"⚠️ Important Notice: Photos must be converted to DNG with Fujifier beforehand for Lightroom to recognize the Fujifilm camera profiles.";
                    await ShowResultDialogAsync("Lightroom Presets Installed", msg, isSuccess: true);
                }
                else
                {
                    await ShowResultDialogAsync("Installation Failed", result.ErrorMessage ?? "Could not install presets to Lightroom.", isSuccess: false);
                }
            }
            finally
            {
                IsInstallingPresets = false;
                PresetInstallProgress = 0;
                PresetInstallStatusText = string.Empty;
            }
        }

        private async Task ExportLightroomPresetsAsync()
        {
            if (!_licenseService.IsPro)
            {
                await ShowResultDialogAsync(
                    "Fujifier Pro Feature",
                    "Exporting Lightroom preset packs is exclusive to Fujifier Pro.\n\nUpgrade to Pro to unlock preset exports for Lightroom Mobile, iPad, and desktop.",
                    isSuccess: false);
                return;
            }

            try
            {
                IsInstallingPresets = true;
                PresetInstallProgress = 0;
                PresetInstallStatusText = "Exporting preset pack...";

                string targetDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                if (string.IsNullOrEmpty(targetDir) || !Directory.Exists(targetDir))
                {
                    targetDir = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                }
                if (string.IsNullOrEmpty(targetDir) || !Directory.Exists(targetDir))
                {
                    targetDir = Path.GetTempPath();
                }

                string zipPath = Path.Combine(targetDir, "Fujifier-Lightroom-Presets.zip");

                var progress = new Progress<(int current, int total, string presetName)>(info =>
                {
                    PresetInstallProgress = (double)info.current / info.total * 100.0;
                    PresetInstallStatusText = $"Packaging {info.presetName} ({info.current}/{info.total})...";
                });

                byte[] zipBytes = null!;
                await Task.Run(async () =>
                {
                    zipBytes = _lightroomPresetService.GeneratePresetsZip(progress);
                    await Task.Delay(100);
                });

                File.WriteAllBytes(zipPath, zipBytes);

                string msg = $"Lightroom Presets exported successfully!\n\n" +
                             $"Saved file:\n{zipPath}\n\n" +
                             $"You can import this .zip file directly into Lightroom Classic, Lightroom CC, or Lightroom Mobile on iOS/Android.\n\n" +
                             $"⚠️ Important Notice: Photos must be converted to DNG using Fujifier beforehand for Fujifilm simulation profiles to take effect.";
                await ShowResultDialogAsync("Presets Exported", msg, isSuccess: true);
            }
            catch (Exception ex)
            {
                await ShowResultDialogAsync("Export Failed", $"Failed to export presets: {ex.Message}", isSuccess: false);
            }
            finally
            {
                IsInstallingPresets = false;
                PresetInstallProgress = 0;
                PresetInstallStatusText = string.Empty;
            }
        }

        private void LoadContainersFromSetting(string? setting)
        {
            RafContainers.Clear();
            if (string.IsNullOrWhiteSpace(setting))
            {
                OnPropertyChanged(nameof(HasRafContainers));
                OnPropertyChanged(nameof(HasRafContainerPath));
                OnPropertyChanged(nameof(RafContainerCountText));
                OnPropertyChanged(nameof(RafContainerStatusText));
                return;
            }

            var parts = setting.Split(new[] { ';', '|' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var part in parts)
            {
                AddContainerPathInternal(part, save: false);
            }
            OnPropertyChanged(nameof(HasRafContainers));
            OnPropertyChanged(nameof(HasRafContainerPath));
            OnPropertyChanged(nameof(RafContainerCountText));
            OnPropertyChanged(nameof(RafContainerStatusText));
        }

        private void AddContainerPathInternal(string path, bool save = true)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            string cleanPath = path.Trim('\"', '\'', ' ');
            if (string.IsNullOrWhiteSpace(cleanPath)) return;

            if (Directory.Exists(cleanPath))
            {
                var rafFiles = Directory.GetFiles(cleanPath, "*.*", SearchOption.TopDirectoryOnly)
                    .Where(f => f.EndsWith(".raf", StringComparison.OrdinalIgnoreCase))
                    .ToArray();

                foreach (var file in rafFiles)
                {
                    AddSingleContainerFile(file);
                }
                if (rafFiles.Length == 0)
                {
                    AddSingleContainerFile(cleanPath);
                }
            }
            else
            {
                AddSingleContainerFile(cleanPath);
            }

            if (save)
            {
                SyncContainersToSetting();
            }
        }

        private void AddSingleContainerFile(string filePath)
        {
            if (RafContainers.Any(c => string.Equals(c.FilePath, filePath, StringComparison.OrdinalIgnoreCase)))
                return;

            string camera = "Fujifilm";
            if (File.Exists(filePath))
            {
                var inspection = RafConverterService.InspectContainerStatic(filePath);
                if (!string.IsNullOrWhiteSpace(inspection.CameraModel))
                {
                    camera = inspection.Width > 0 && inspection.Height > 0
                        ? $"{inspection.CameraModel} ({inspection.Width} × {inspection.Height})"
                        : inspection.CameraModel;
                }
                else
                {
                    camera = RawMetadataReader.TryGetCameraMakeAndModel(filePath) ?? "Fujifilm Camera";
                }
            }
            else if (Directory.Exists(filePath))
            {
                camera = "Folder";
            }

            RafContainers.Add(new RafContainerItemViewModel(filePath, camera, RemoveContainerItem));
        }

        private void RemoveContainerItem(RafContainerItemViewModel item)
        {
            RafContainers.Remove(item);
            SyncContainersToSetting();
            try
            {
                // If the container was stored in the dedicated persistent storage, clean it up
                string containerDir = RafConverterService.GetContainersDirectory();
                if (item.FilePath.StartsWith(containerDir, StringComparison.OrdinalIgnoreCase) && File.Exists(item.FilePath))
                {
                    File.Delete(item.FilePath);
                }
            }
            catch { }
        }

        private void ClearAllContainers()
        {
            var oldItems = RafContainers.ToList();
            RafContainers.Clear();
            SyncContainersToSetting();
            try
            {
                string containerDir = RafConverterService.GetContainersDirectory();
                foreach (var item in oldItems)
                {
                    if (item.FilePath.StartsWith(containerDir, StringComparison.OrdinalIgnoreCase) && File.Exists(item.FilePath))
                    {
                        File.Delete(item.FilePath);
                    }
                }
            }
            catch { }
        }

        private void SyncContainersToSetting()
        {
            _rafContainerPath = RafContainers.Count > 0 ? string.Join(";", RafContainers.Select(c => c.FilePath)) : string.Empty;
            _settingsService.Settings.RafContainerPath = string.IsNullOrWhiteSpace(_rafContainerPath) ? null : _rafContainerPath.Trim();
            _settingsService.Save();
            OnPropertyChanged(nameof(RafContainerPath));
            OnPropertyChanged(nameof(HasRafContainerPath));
            OnPropertyChanged(nameof(HasRafContainers));
            OnPropertyChanged(nameof(RafContainerCountText));
            OnPropertyChanged(nameof(RafContainerStatusText));
        }

        private async Task ExecuteBrowseRafContainerFileAsync()
        {
            var dialogService = _dialogService ?? new DialogService(_settingsService, _licenseService);
            var files = await dialogService.ShowOpenFileDialogAsync(OwnerWindow, LocalizationManager.Tr("RafContainerFilePickerTitle"), allowMultiple: true);
            if (files != null && files.Count > 0)
            {
                await AddContainerPathsAsync(files);
            }
        }

        private async Task ExecuteBrowseEditorExportFolderAsync()
        {
            var dialogService = _dialogService ?? new DialogService(_settingsService, _licenseService);
            var folder = await dialogService.ShowFolderBrowserDialogAsync(OwnerWindow, LocalizationManager.Tr("EditorExportDestinationLabel"));
            if (!string.IsNullOrWhiteSpace(folder))
            {
                EditorExportFolder = folder;
                EditorExportToSameFolder = false;
            }
        }

        public void RefreshLutStatus()
        {
            var missing = _lutService.GetMissingLuts();
            AreLutsInstalled = missing.Count == 0;
            LutStatusBadgeText = AreLutsInstalled ? "10/10 Installed" : $"{missing.Count}/10 Missing";
            LutSetupStatusMessage = AreLutsInstalled
                ? "All 10 official GFX ETERNA 55 F-Log2 LUTs verified and ready."
                : $"{missing.Count} of 10 official GFX ETERNA 55 LUTs not installed yet.";
        }

        public void RefreshCustomLuts()
        {
            CustomLuts.Clear();
            foreach (var spec in _lutService.GetCustomLuts())
            {
                CustomLuts.Add(new CustomLutSpecItemViewModel(spec));
            }
            OnPropertyChanged(nameof(HasCustomLuts));
            OnPropertyChanged(nameof(CustomLutsCountBadge));
            OnPropertyChanged(nameof(HasCustomLutFolder));
        }

        private async Task ExecuteDeleteCustomLutAsync(CustomLutSpecItemViewModel? item)
        {
            if (item == null) return;

            var dialogService = _dialogService ?? new DialogService(_settingsService, _licenseService);
            bool confirmed = await dialogService.ShowConfirmationAsync(
                OwnerWindow,
                LocalizationManager.Tr("CamSettingsDeleteLutTitle"),
                LocalizationManager.TrFormat("CamSettingsDeleteLutMessage", item.DisplayName),
                LocalizationManager.Tr("Delete"),
                LocalizationManager.Tr("Cancel"));

            if (!confirmed) return;

            if (_lutService.DeleteCustomLut(item.Id))
            {
                RefreshCustomLuts();
                SyncLutChangesToWorkspace();
            }
        }

        public void RefreshCameraRecipes()
        {
            CameraRecipes.Clear();
            var saved = _settingsService.Settings.SavedRecipes;
            if (saved != null)
            {
                foreach (var recipe in saved)
                {
                    CameraRecipes.Add(new CameraRecipeItemViewModel(recipe, BeginRenameCameraRecipe, CommitRenameCameraRecipe, ExecuteDeleteCameraRecipeAsync));
                }
            }
            OnPropertyChanged(nameof(HasCameraRecipes));
            OnPropertyChanged(nameof(CameraRecipeCountBadge));
        }

        private static void BeginRenameCameraRecipe(CameraRecipeItemViewModel item) => item.IsRenaming = true;

        private void CommitRenameCameraRecipe(CameraRecipeItemViewModel item)
        {
            if (!RenameCameraRecipe(item.Id, item.Name))
            {
                item.Name = item.OriginalName;
            }
            item.IsRenaming = false;
        }

        private async Task ExecuteDeleteCameraRecipeAsync(CameraRecipeItemViewModel item)
        {
            var dialogService = _dialogService ?? new DialogService(_settingsService, _licenseService);
            bool confirmed = await dialogService.ShowConfirmationAsync(
                OwnerWindow,
                LocalizationManager.Tr("CamSettingsDeleteRecipeTitle"),
                LocalizationManager.TrFormat("CamSettingsDeleteRecipeMessage", item.DisplayName),
                LocalizationManager.Tr("Delete"),
                LocalizationManager.Tr("Cancel"));

            if (!confirmed) return;

            DeleteCameraRecipe(item.Id);
        }

        /// <summary>Renames a saved camera recipe in place, keeping its Id stable.</summary>
        public bool RenameCameraRecipe(string id, string? newName)
        {
            string trimmed = (newName ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(id) || trimmed.Length == 0) return false;

            var saved = _settingsService.Settings.SavedRecipes;
            var recipe = saved?.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.Ordinal));
            if (recipe == null) return false;

            recipe.Name = trimmed;
            _settingsService.Save();
            RefreshCameraRecipes();
            SyncRecipeChangesToWorkspace();
            return true;
        }

        /// <summary>Deletes a saved camera recipe and persists the change.</summary>
        public bool DeleteCameraRecipe(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return false;

            var saved = _settingsService.Settings.SavedRecipes;
            if (saved == null) return false;

            int removed = saved.RemoveAll(r => string.Equals(r.Id, id, StringComparison.Ordinal));
            if (removed == 0) return false;

            _settingsService.Save();
            RefreshCameraRecipes();
            SyncRecipeChangesToWorkspace();
            return true;
        }

        private static void SyncRecipeChangesToWorkspace()
        {
            MainViewModel.Instance?.Camera.LoadSavedRecipes();
        }

        private async Task ExecuteImportCustomLutsAsync()
        {
            var dialogService = _dialogService ?? new DialogService(_settingsService, _licenseService);
            var files = await dialogService.ShowOpenCustomLutFilesDialogAsync(
                OwnerWindow,
                LocalizationManager.Tr("SettingsImportCubeBtn"));
            if (files.Count == 0)
            {
                return;
            }

            try
            {
                var imported = await _lutService.ImportCustomLutFilesAsync(files);
                RefreshCustomLuts();
                SyncLutChangesToWorkspace();
                if (imported.Count > 0)
                {
                    await ShowResultDialogAsync(
                        LocalizationManager.Tr("SettingsCustomLutsTitle"),
                        $"Imported {imported.Count} custom .cube LUT{(imported.Count == 1 ? "" : "s")}.",
                        isSuccess: true);
                }
            }
            catch (Exception ex)
            {
                RefreshCustomLuts();
                await ShowResultDialogAsync("Custom LUT Import Failed", ex.Message, isSuccess: false);
            }
        }

        private static void SyncLutChangesToWorkspace()
        {
            MainViewModel.Instance?.PhotoEditor.RefreshLutStatus();
            MainViewModel.Instance?.Camera.RefreshLutOptions();
        }

        private async Task ExecuteInstallLutZipAsync()
        {
            var dialogService = _dialogService ?? new DialogService(_settingsService, _licenseService);
            string? zipPath = await dialogService.ShowOpenArchiveDialogAsync(
                OwnerWindow,
                "Select GFX ETERNA 55 v1.10 LUT Archive (.zip)");
            if (!string.IsNullOrWhiteSpace(zipPath))
            {
                await InstallLutsFromSourceAsync(zipPath);
            }
        }

        private async Task ExecuteInstallLutFolderAsync()
        {
            var dialogService = _dialogService ?? new DialogService(_settingsService, _licenseService);
            string? folder = await dialogService.ShowFolderBrowserDialogAsync(
                OwnerWindow,
                "Select Extracted GFX ETERNA 55 LUT Folder");
            if (!string.IsNullOrWhiteSpace(folder))
            {
                await InstallLutsFromSourceAsync(folder);
            }
        }

        private async Task InstallLutsFromSourceAsync(string sourcePath)
        {
            try
            {
                LutSetupStatusMessage = "Verifying SHA-256 and installing official Fujifilm LUTs...";
                string installedDir = await _lutService.InstallFromZipOrFolderAsync(sourcePath);
                RefreshLutStatus();
                SyncLutChangesToWorkspace();
                await ShowResultDialogAsync(
                    LocalizationManager.Tr("EditorLutSetupTitle"),
                    $"10 official GFX ETERNA 55 LUTs installed in {installedDir}",
                    isSuccess: true);
            }
            catch (Exception ex)
            {
                RefreshLutStatus();
                await ShowResultDialogAsync("LUT Installation Failed", ex.Message, isSuccess: false);
            }
        }

        private async Task ExecuteBrowseRafContainerFolderAsync()
        {
            var dialogService = _dialogService ?? new DialogService(_settingsService, _licenseService);
            var folder = await dialogService.ShowFolderBrowserDialogAsync(OwnerWindow, LocalizationManager.Tr("RafContainerFolderPickerTitle"));
            if (!string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder))
            {
                var rafFiles = Directory.GetFiles(folder, "*.*", SearchOption.TopDirectoryOnly)
                    .Where(f => f.EndsWith(".raf", StringComparison.OrdinalIgnoreCase))
                    .ToList();

                if (rafFiles.Count == 0)
                {
                    await ShowResultDialogAsync(
                        LocalizationManager.Tr("RafContainerNoneFoundTitle"),
                        LocalizationManager.Tr("RafContainerNoneFoundMessage"),
                        isSuccess: false);
                    return;
                }

                await AddContainerPathsAsync(rafFiles);
            }
        }

        private async Task AddContainerPathsAsync(IEnumerable<string> paths)
        {
            var skippedXTrans = new List<string>();
            var skippedInvalid = new List<string>();
            int addedCount = 0;

            foreach (var path in paths)
            {
                if (string.IsNullOrWhiteSpace(path)) continue;
                string cleanPath = path.Trim('\"', '\'', ' ');
                if (!File.Exists(cleanPath)) continue;

                // Inspect binary file data directly (checking CFA Meta Directory for X-Trans 6x6 pattern vs Bayer)
                var inspection = RafConverterService.InspectContainerStatic(cleanPath);

                if (inspection.SensorType == RafSensorType.XTrans)
                {
                    string desc = !string.IsNullOrWhiteSpace(inspection.CameraModel)
                        ? $"{Path.GetFileName(cleanPath)} ({inspection.CameraModel})"
                        : Path.GetFileName(cleanPath);
                    skippedXTrans.Add(desc);
                    continue;
                }

                if (!inspection.IsValid || inspection.SensorType != RafSensorType.Bayer)
                {
                    skippedInvalid.Add(Path.GetFileName(cleanPath));
                    continue;
                }

                // Ensure reference container is copied into persistent application storage
                // so it survives temp folder cleanups and sandbox file provider expiration (critical for iOS & Android)
                string persistentPath = cleanPath;
                try
                {
                    string containerDir = RafConverterService.GetContainersDirectory();
                    string destFile = Path.Combine(containerDir, Path.GetFileName(cleanPath));
                    if (!string.Equals(Path.GetFullPath(cleanPath), Path.GetFullPath(destFile), StringComparison.OrdinalIgnoreCase))
                    {
                        File.Copy(cleanPath, destFile, overwrite: true);
                        persistentPath = destFile;
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[PreferencesViewModel] Failed to copy container to persistent storage: {ex.Message}");
                }

                if (RafContainers.Any(c => string.Equals(c.FilePath, persistentPath, StringComparison.OrdinalIgnoreCase) ||
                                           string.Equals(c.FilePath, cleanPath, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                string cameraDisplay = !string.IsNullOrWhiteSpace(inspection.CameraModel)
                    ? (inspection.Width > 0 && inspection.Height > 0
                        ? $"{inspection.CameraModel} ({inspection.Width} × {inspection.Height})"
                        : inspection.CameraModel)
                    : (RawMetadataReader.TryGetCameraMakeAndModel(persistentPath) ?? "Fujifilm Bayer");

                RafContainers.Add(new RafContainerItemViewModel(persistentPath, cameraDisplay, RemoveContainerItem));
                addedCount++;
            }

            if (addedCount > 0)
            {
                SyncContainersToSetting();
            }

            if (skippedXTrans.Count > 0)
            {
                string skippedList = string.Join("\n• ", skippedXTrans.Take(5)) +
                    (skippedXTrans.Count > 5 ? $"\n...and {skippedXTrans.Count - 5} more" : "");

                if (addedCount == 0)
                {
                    await ShowResultDialogAsync(
                        LocalizationManager.Tr("RafContainerXTransRejectedTitle"),
                        LocalizationManager.TrFormat("RafContainerXTransRejectedMessage", skippedList),
                        isSuccess: false);
                }
                else
                {
                    await ShowResultDialogAsync(
                        LocalizationManager.Tr("RafContainerPartialSkippedTitle"),
                        LocalizationManager.TrFormat("RafContainerPartialSkippedMessage", addedCount, skippedList),
                        isSuccess: true);
                }
            }
            else if (skippedInvalid.Count > 0 && addedCount == 0)
            {
                await ShowResultDialogAsync(
                    LocalizationManager.Tr("RafContainerInvalidTitle"),
                    LocalizationManager.Tr("RafContainerInvalidMessage"),
                    isSuccess: false);
            }
        }

        private async Task ShowResultDialogAsync(string title, string message, bool isSuccess)
        {
            try
            {
                if (_dialogService != null)
                {
                    await _dialogService.ShowMessageAsync(OwnerWindow, title, message, isSuccess);
                    return;
                }

                if (Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
                {
                    var win = OwnerWindow ?? System.Linq.Enumerable.LastOrDefault(desktop.Windows, w => w.IsActive && w.IsVisible) ?? desktop.MainWindow;
                    var dialog = new Views.MessageDialog(title, message, isSuccess);
                    if (win != null)
                    {
                        await dialog.ShowDialog(win);
                    }
                    else
                    {
                        dialog.Show();
                    }
                }
                else
                {
                    MainViewModel.Instance?.ShowMessageModal(title, message, isSuccess);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[PreferencesViewModel] Failed to display result dialog: {ex.Message}");
            }
        }

        /// <summary>
        /// Opens the About view from Settings. Mobile shows the About slide panel over Settings;
        /// <see cref="MainViewModel"/> restores Settings when About closes.
        /// </summary>
        private async Task ExecuteOpenAboutAsync()
        {
            var dialogService = _dialogService ?? new DialogService(_settingsService, _licenseService);
            await dialogService.ShowAboutDialogAsync(OwnerWindow);
        }
    }

    public sealed class CustomLutSpecItemViewModel : ViewModelBase
    {
        public CustomLutSpec Model { get; }
        public string Id => Model.Id;
        public string DisplayName => Model.DisplayName;
        public CustomLutInputSpace InputSpace => Model.InputSpace;
        public string InputSpaceLabel => Model.InputSpace switch
        {
            CustomLutInputSpace.FLog2 => "F-Log2",
            CustomLutInputSpace.StandardLog => "Standard Log",
            _ => "Rec.709 / sRGB"
        };
        public string Subtitle => $"{Model.GridSize}³ .cube • {Model.FileName}";

        public CustomLutSpecItemViewModel(CustomLutSpec model)
        {
            Model = model;
        }
    }

    /// <summary>
    /// One row of the saved-recipe manager. Rename/delete flow through the
    /// owning PreferencesViewModel so persistence stays on the settings service.
    /// </summary>
    public sealed class CameraRecipeItemViewModel : ViewModelBase
    {
        private readonly Action<CameraRecipeItemViewModel> _beginRename;
        private readonly Action<CameraRecipeItemViewModel> _commitRename;
        private readonly Func<CameraRecipeItemViewModel, Task> _deleteAsync;
        private string _name;
        private string _originalName;
        private bool _isRenaming;

        public string Id { get; }

        public string FilmTag { get; }

        public string Subtitle { get; }

        public CameraRecipeItemViewModel(
            SavedFilmRecipe model,
            Action<CameraRecipeItemViewModel> beginRename,
            Action<CameraRecipeItemViewModel> commitRename,
            Func<CameraRecipeItemViewModel, Task> deleteAsync)
        {
            Id = model.Id;
            FilmTag = string.IsNullOrWhiteSpace(model.FilmTag) ? "STD" : model.FilmTag;
            string profile = model.Parameters?.FilmProfile.ToString() ?? "ClassicChrome";
            Subtitle = string.IsNullOrWhiteSpace(model.GroupName)
                ? $"{FilmTag} · {profile}"
                : $"{FilmTag} · {profile} · {model.GroupName}";
            _name = model.Name ?? string.Empty;
            _originalName = _name;
            _beginRename = beginRename;
            _commitRename = commitRename;
            _deleteAsync = deleteAsync;

            BeginRenameCommand = new RelayCommand(() => _beginRename(this));
            CommitRenameCommand = new RelayCommand(() => _commitRename(this));
            CancelRenameCommand = new RelayCommand(() =>
            {
                Name = _originalName;
                IsRenaming = false;
            });
            DeleteCommand = new AsyncRelayCommand(() => _deleteAsync(this));
        }

        public string DisplayName => string.IsNullOrWhiteSpace(_name) ? Id : _name;

        public string OriginalName
        {
            get => _originalName;
            set => SetProperty(ref _originalName, value);
        }

        public string Name
        {
            get => _name;
            set
            {
                if (SetProperty(ref _name, value ?? string.Empty))
                {
                    OnPropertyChanged(nameof(DisplayName));
                }
            }
        }

        public bool IsRenaming
        {
            get => _isRenaming;
            set
            {
                if (SetProperty(ref _isRenaming, value))
                {
                    OnPropertyChanged(nameof(IsNotRenaming));
                }
            }
        }

        public bool IsNotRenaming => !_isRenaming;

        public ICommand BeginRenameCommand { get; }
        public ICommand CommitRenameCommand { get; }
        public ICommand CancelRenameCommand { get; }
        public ICommand DeleteCommand { get; }
    }

    public class RafContainerItemViewModel : ViewModelBase
    {
        public string FilePath { get; }
        public string FileName => Path.GetFileName(FilePath);
        public string CameraModel { get; }
        public string DisplayText => string.IsNullOrWhiteSpace(CameraModel)
            ? FileName
            : $"{FileName} - {CameraModel}";

        public ICommand RemoveCommand { get; }

        public RafContainerItemViewModel(string filePath, string cameraModel, Action<RafContainerItemViewModel> onRemove)
        {
            FilePath = filePath;
            CameraModel = cameraModel;
            RemoveCommand = new RelayCommand(() => onRemove(this));
        }
    }
}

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
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.Input;
using Fujify.Common;
using Fujify.Localization;
using Fujify.Services;
using Fujify.Services.PhotoEditor;

namespace Fujify.ViewModels
{
    /// <summary>
    /// Narrow host contract the export controller needs from
    /// <see cref="PhotoEditorViewModel"/>. Keeping it this small means the
    /// controller can be reasoned about (and later reused) without dragging the
    /// whole editor view model along.
    /// </summary>
    public interface IEditorExportHost
    {
        EditorPhotoItem? SelectedPhoto { get; }
        IList<EditorPhotoItem> Photos { get; }
        IReadOnlyList<EditorPhotoItem> SelectedPhotos { get; }
        int SelectedPhotosCount { get; }
        bool HasMultiSelection { get; }
        bool HasMultiplePhotos { get; }
        string StatusMessage { get; set; }
        Func<Window?>? OwnerWindowResolver { get; }
        IDialogService DialogService { get; }
        ISettingsService? SettingsService { get; }
        IRenderEngine RenderEngine { get; }
        void NotifyCommandStates();
        void NotifySelectionPropertiesChanged();
    }

    /// <summary>
    /// Owns the editor's export state, settings, commands and operations. The
    /// view model keeps thin forwarding members so existing AXAML bindings and
    /// tests keep working while this class owns the behavior.
    /// </summary>
    public sealed class EditorExportController : ViewModelBase
    {
        private readonly IEditorExportHost _host;

        public EditorExportController(IEditorExportHost host)
        {
            _host = host;
        }

        public void InitExportCommands()
        {
            ExportCurrentCommand = new AsyncRelayCommand(ExecuteExportCurrentAsync, () => _host.SelectedPhoto != null && !IsExporting);
            ExportAllCommand = new AsyncRelayCommand(ExecuteExportAllAsync, () => _host.Photos.Count > 0 && !IsExporting);
            OpenExportModalCommand = new RelayCommand(ExecuteOpenExportModal, () => _host.SelectedPhoto != null && !IsExporting);
            CloseExportModalCommand = new RelayCommand(() => IsExportModalOpen = false);
            ConfirmExportModalCommand = new AsyncRelayCommand(ExecuteConfirmExportModalAsync, () => _host.SelectedPhoto != null && !IsExporting);
            ExportWithPreviousCommand = new AsyncRelayCommand(ExecuteExportWithPreviousAsync, () => _host.SelectedPhoto != null && !IsExporting);
            BrowseExportFolderCommand = new AsyncRelayCommand(ExecuteBrowseExportFolderAsync);
            SetExportFormatCommand = new RelayCommand<string>(val =>
            {
                if (Enum.TryParse<PhotoExportFormat>(val, true, out var fmt))
                {
                    ExportFormat = fmt;
                }
            });
            SetExportLongEdgeCommand = new RelayCommand<string>(val =>
            {
                if (int.TryParse(val, out int pixels))
                {
                    ExportLongEdge = pixels;
                }
            });
            SetExportColorSpaceCommand = new RelayCommand<string>(val =>
            {
                if (Enum.TryParse<ExportColorSpace>(val, true, out var space))
                {
                    SelectedExportColorSpace = space;
                }
            });
            SetExportOutputSharpeningCommand = new RelayCommand<string>(val =>
            {
                if (Enum.TryParse<OutputSharpeningLevel>(val, true, out var level))
                {
                    ExportOutputSharpening = level;
                }
            });
        }

        public ICommand ExportCurrentCommand { get; private set; } = null!;
        public ICommand ExportAllCommand { get; private set; } = null!;
        public ICommand OpenExportModalCommand { get; private set; } = null!;
        public ICommand CloseExportModalCommand { get; private set; } = null!;
        public ICommand ConfirmExportModalCommand { get; private set; } = null!;
        public ICommand ExportWithPreviousCommand { get; private set; } = null!;
        public ICommand BrowseExportFolderCommand { get; private set; } = null!;
        public ICommand SetExportFormatCommand { get; private set; } = null!;
        public ICommand SetExportLongEdgeCommand { get; private set; } = null!;
        public ICommand SetExportColorSpaceCommand { get; private set; } = null!;
        public ICommand SetExportOutputSharpeningCommand { get; private set; } = null!;

        public string ExportSelectedScopeLabel => $"Selected photos ({_host.SelectedPhotosCount})";
        public string ContextExportLabel => _host.HasMultiSelection ? $"Export Selected ({_host.SelectedPhotosCount})..." : "Export...";
        public string ContextExportPreviousLabel => _host.HasMultiSelection ? $"Export Selected w/ Previous ({_host.SelectedPhotosCount})" : "Export w/ Previous";

        private bool _isExporting;
        public bool IsExporting
        {
            get => _isExporting;
            private set
            {
                if (SetProperty(ref _isExporting, value))
                {
                    _host.NotifyCommandStates();
                }
            }
        }

        private int _exportJpegQuality = 95;
        public int ExportJpegQuality
        {
            get => _exportJpegQuality;
            set
            {
                int clamped = Math.Clamp(value, 50, 100);
                if (SetProperty(ref _exportJpegQuality, clamped))
                {
                    OnPropertyChanged(nameof(ExportPreviousSummary));
                }
            }
        }

        private PhotoExportFormat _exportFormat = PhotoExportFormat.Jpeg;
        public PhotoExportFormat ExportFormat
        {
            get => _exportFormat;
            set
            {
                if (SetProperty(ref _exportFormat, value))
                {
                    OnPropertyChanged(nameof(IsExportFormatJpeg));
                    OnPropertyChanged(nameof(IsExportFormatHeic));
                    OnPropertyChanged(nameof(IsExportFormatTiff));
                    OnPropertyChanged(nameof(IsExportFormatDng));
                    OnPropertyChanged(nameof(IsLossyExportFormat));
                    OnPropertyChanged(nameof(IsExportRasterFormat));
                    OnPropertyChanged(nameof(IsExportSizeVisible));
                    OnPropertyChanged(nameof(IsExportColorSpaceVisible));
                    OnPropertyChanged(nameof(IsOutputSharpeningVisible));
                    OnPropertyChanged(nameof(IsOutputSharpeningActive));
                    OnPropertyChanged(nameof(CanExportUltraHdr));
                    OnPropertyChanged(nameof(IsUltraHdrEffective));
                    OnPropertyChanged(nameof(ExportPreviousSummary));
                    RefreshExportEngineNote();
                    // Ultra HDR is a JPEG-only payload. Leaving the format turns the
                    // option off, but the user's long-edge and color-space choices stay.
                    if (!CanExportUltraHdr && _exportUltraHdr)
                    {
                        ExportUltraHdr = false;
                    }
                }
            }
        }

        private string? _exportEngineNote;
        /// <summary>
        /// S26: why this export will use a different rail than the chosen
        /// engine, or null when it serves the request. GreyCard writes every
        /// exposed format, so no fallback rail exists and this stays null.
        /// </summary>
        public string? ExportEngineNote
        {
            get => _exportEngineNote;
            private set
            {
                if (SetProperty(ref _exportEngineNote, value))
                {
                    OnPropertyChanged(nameof(HasExportEngineNote));
                }
            }
        }

        public bool HasExportEngineNote => !string.IsNullOrEmpty(_exportEngineNote);

        private void RefreshExportEngineNote()
        {
            ExportEngineNote = null;
        }

        public bool IsExportFormatJpeg => _exportFormat == PhotoExportFormat.Jpeg;
        public bool IsExportFormatHeic => _exportFormat == PhotoExportFormat.Heic;
        public bool IsExportFormatTiff => _exportFormat == PhotoExportFormat.Tiff;
        public bool IsExportFormatDng => _exportFormat == PhotoExportFormat.Dng;
        public bool IsLossyExportFormat => _exportFormat is PhotoExportFormat.Jpeg or PhotoExportFormat.Heic;

        private bool _exportUltraHdr;
        public bool ExportUltraHdr
        {
            get => _exportUltraHdr;
            set
            {
                bool effective = value && CanExportUltraHdr;
                if (SetProperty(ref _exportUltraHdr, effective))
                {
                    OnPropertyChanged(nameof(IsUltraHdrEffective));
                    OnPropertyChanged(nameof(IsExportSizeVisible));
                    OnPropertyChanged(nameof(IsExportColorSpaceVisible));
                    OnPropertyChanged(nameof(IsOutputSharpeningVisible));
                    OnPropertyChanged(nameof(IsOutputSharpeningActive));
                    OnPropertyChanged(nameof(ExportPreviousSummary));
                    RefreshExportEngineNote();
                }
            }
        }

        public bool CanExportUltraHdr => _exportFormat == PhotoExportFormat.Jpeg;
        public bool IsUltraHdrEffective => CanExportUltraHdr && _exportUltraHdr;
        public bool IsExportRasterFormat => _exportFormat is PhotoExportFormat.Jpeg or PhotoExportFormat.Png or PhotoExportFormat.Heic or PhotoExportFormat.Tiff;
        public bool IsExportSizeVisible => IsExportRasterFormat && !IsUltraHdrEffective;
        public bool IsExportColorSpaceVisible => IsExportRasterFormat && !IsUltraHdrEffective && _exportFormat != PhotoExportFormat.Heic;
        public bool IsOutputSharpeningVisible => IsExportRasterFormat && !IsUltraHdrEffective;
        public bool IsOutputSharpeningActive => IsOutputSharpeningVisible && _exportLongEdge > 0;

        private int _exportLongEdge;
        public int ExportLongEdge
        {
            get => _exportLongEdge;
            set
            {
                int clamped = value <= 0 ? 0 : Math.Clamp(value, 64, 20000);
                if (SetProperty(ref _exportLongEdge, clamped))
                {
                    OnPropertyChanged(nameof(IsExportLongEdgeFull));
                    OnPropertyChanged(nameof(IsExportLongEdge4096));
                    OnPropertyChanged(nameof(IsExportLongEdge2048));
                    OnPropertyChanged(nameof(IsExportLongEdge1024));
                    OnPropertyChanged(nameof(ExportLongEdgeText));
                    OnPropertyChanged(nameof(IsOutputSharpeningActive));
                    OnPropertyChanged(nameof(ExportPreviousSummary));
                }
            }
        }

        public string ExportLongEdgeText
        {
            get => _exportLongEdge == 0 ? string.Empty : _exportLongEdge.ToString();
            set
            {
                string text = value?.Trim() ?? string.Empty;
                if (text.Length == 0)
                {
                    ExportLongEdge = 0;
                }
                else if (int.TryParse(text, out int pixels) && pixels >= 64 && pixels <= 20000)
                {
                    ExportLongEdge = pixels;
                }
            }
        }

        public bool IsExportLongEdgeFull => _exportLongEdge == 0;
        public bool IsExportLongEdge4096 => _exportLongEdge == 4096;
        public bool IsExportLongEdge2048 => _exportLongEdge == 2048;
        public bool IsExportLongEdge1024 => _exportLongEdge == 1024;

        private ExportColorSpace _selectedExportColorSpace = ExportColorSpace.Srgb;
        public ExportColorSpace SelectedExportColorSpace
        {
            get => _selectedExportColorSpace;
            set
            {
                if (SetProperty(ref _selectedExportColorSpace, value))
                {
                    OnPropertyChanged(nameof(IsExportColorSpaceSrgb));
                    OnPropertyChanged(nameof(IsExportColorSpaceP3));
                    OnPropertyChanged(nameof(IsExportColorSpaceAdobe));
                    OnPropertyChanged(nameof(IsExportColorSpaceRec2020));
                    OnPropertyChanged(nameof(IsExportColorSpaceProPhoto));
                    OnPropertyChanged(nameof(ExportPreviousSummary));
                }
            }
        }

        public bool IsExportColorSpaceSrgb => _selectedExportColorSpace == ExportColorSpace.Srgb;
        public bool IsExportColorSpaceP3 => _selectedExportColorSpace == ExportColorSpace.DisplayP3;
        public bool IsExportColorSpaceAdobe => _selectedExportColorSpace == ExportColorSpace.AdobeRgb;
        public bool IsExportColorSpaceRec2020 => _selectedExportColorSpace == ExportColorSpace.Rec2020;
        public bool IsExportColorSpaceProPhoto => _selectedExportColorSpace == ExportColorSpace.ProPhoto;

        private OutputSharpeningLevel _exportOutputSharpening = OutputSharpeningLevel.Standard;
        public OutputSharpeningLevel ExportOutputSharpening
        {
            get => _exportOutputSharpening;
            set
            {
                if (SetProperty(ref _exportOutputSharpening, value))
                {
                    OnPropertyChanged(nameof(IsOutputSharpeningOff));
                    OnPropertyChanged(nameof(IsOutputSharpeningLow));
                    OnPropertyChanged(nameof(IsOutputSharpeningStandard));
                    OnPropertyChanged(nameof(IsOutputSharpeningHigh));
                    OnPropertyChanged(nameof(ExportPreviousSummary));
                }
            }
        }

        public bool IsOutputSharpeningOff => _exportOutputSharpening == OutputSharpeningLevel.Off;
        public bool IsOutputSharpeningLow => _exportOutputSharpening == OutputSharpeningLevel.Low;
        public bool IsOutputSharpeningStandard => _exportOutputSharpening == OutputSharpeningLevel.Standard;
        public bool IsOutputSharpeningHigh => _exportOutputSharpening == OutputSharpeningLevel.High;

        internal PhotoExportSettings BuildExportSettings()
        {
            bool ultraHdr = IsUltraHdrEffective;
            return new PhotoExportSettings
            {
                Format = _exportFormat,
                Quality = _exportJpegQuality,
                // Ultra HDR requires full-resolution sRGB. The user's own size and
                // color-space properties are preserved for when it is disabled.
                LongEdge = ultraHdr ? 0 : _exportLongEdge,
                ColorSpace = ultraHdr ? ExportColorSpace.Srgb : _selectedExportColorSpace,
                OutputSharpening = _exportOutputSharpening,
                Author = _exportAuthor?.Trim(),
                UltraHdr = ultraHdr
            };
        }

        private bool _isExportModalOpen;
        public bool IsExportModalOpen
        {
            get => _isExportModalOpen;
            set
            {
                if (SetProperty(ref _isExportModalOpen, value) && value)
                {
                    RefreshExportEngineNote();
                }
            }
        }

        private PhotoEditorViewModel.PhotoExportBatchScope _exportBatchScope = PhotoEditorViewModel.PhotoExportBatchScope.Current;
        public PhotoEditorViewModel.PhotoExportBatchScope ExportBatchScope
        {
            get => _exportBatchScope;
            set
            {
                if (SetProperty(ref _exportBatchScope, value))
                {
                    OnPropertyChanged(nameof(ExportCurrentOnly));
                    OnPropertyChanged(nameof(ExportSelectedInBatch));
                    OnPropertyChanged(nameof(ExportAllInBatch));
                }
            }
        }

        public bool ExportCurrentOnly
        {
            get => _exportBatchScope == PhotoEditorViewModel.PhotoExportBatchScope.Current;
            set { if (value) ExportBatchScope = PhotoEditorViewModel.PhotoExportBatchScope.Current; }
        }

        public bool ExportSelectedInBatch
        {
            get => _exportBatchScope == PhotoEditorViewModel.PhotoExportBatchScope.Selected;
            set { if (value) ExportBatchScope = PhotoEditorViewModel.PhotoExportBatchScope.Selected; }
        }

        public bool ExportAllInBatch
        {
            get => _exportBatchScope == PhotoEditorViewModel.PhotoExportBatchScope.All;
            set
            {
                if (value)
                {
                    ExportBatchScope = PhotoEditorViewModel.PhotoExportBatchScope.All;
                }
                else if (_exportBatchScope == PhotoEditorViewModel.PhotoExportBatchScope.All)
                {
                    ExportBatchScope = PhotoEditorViewModel.PhotoExportBatchScope.Current;
                }
            }
        }

        private string _exportAuthor = string.Empty;
        public string ExportAuthor
        {
            get => _exportAuthor;
            set => SetProperty(ref _exportAuthor, value ?? string.Empty);
        }

        private bool _exportToSameFolder = true;
        public bool ExportToSameFolder
        {
            get => _exportToSameFolder;
            set
            {
                if (SetProperty(ref _exportToSameFolder, value))
                {
                    OnPropertyChanged(nameof(IsCustomExportFolder));
                    OnPropertyChanged(nameof(ExportPreviousSummary));
                }
            }
        }

        public bool IsCustomExportFolder
        {
            get => !_exportToSameFolder;
            set => ExportToSameFolder = !value;
        }

        private string _exportFolder = string.Empty;
        public string ExportFolder
        {
            get => _exportFolder;
            set
            {
                if (SetProperty(ref _exportFolder, value ?? string.Empty))
                {
                    OnPropertyChanged(nameof(ExportPreviousSummary));
                }
            }
        }

        private bool _exportCreateSubfolder;
        public bool ExportCreateSubfolder
        {
            get => _exportCreateSubfolder;
            set
            {
                if (SetProperty(ref _exportCreateSubfolder, value))
                {
                    OnPropertyChanged(nameof(ExportPreviousSummary));
                }
            }
        }

        private string _exportSubfolderName = "Export";
        public string ExportSubfolderName
        {
            get => _exportSubfolderName;
            set
            {
                if (SetProperty(ref _exportSubfolderName, value ?? string.Empty))
                {
                    OnPropertyChanged(nameof(ExportPreviousSummary));
                }
            }
        }

        private EditorPostExportAction _postExportAction = EditorPostExportAction.DoNothing;
        public EditorPostExportAction PostExportAction
        {
            get => _postExportAction;
            set
            {
                if (SetProperty(ref _postExportAction, value))
                {
                    OnPropertyChanged(nameof(PostExportActionIndex));
                    OnPropertyChanged(nameof(ExportPreviousSummary));
                }
            }
        }

        public string[] PostExportActionLabels { get; } =
        {
            LocalizationManager.Tr("EditorPostActionNothing"),
            LocalizationManager.Tr("EditorPostActionOpenFolder"),
            LocalizationManager.Tr("EditorPostActionOpenImage")
        };

        public int PostExportActionIndex
        {
            get => _postExportAction switch
            {
                EditorPostExportAction.OpenFolder => 1,
                EditorPostExportAction.OpenImage => 2,
                _ => 0
            };
            set => PostExportAction = value switch
            {
                1 => EditorPostExportAction.OpenFolder,
                2 => EditorPostExportAction.OpenImage,
                _ => EditorPostExportAction.DoNothing
            };
        }

        public string ExportPreviousSummary
        {
            get
            {
                string fmt = _exportFormat switch
                {
                    PhotoExportFormat.Heic => "HEIC",
                    PhotoExportFormat.Tiff => "TIFF",
                    PhotoExportFormat.Dng => "DNG",
                    PhotoExportFormat.Png => "PNG",
                    _ => "JPG"
                };
                string qPart = IsLossyExportFormat ? $" ({_exportJpegQuality}%)" : string.Empty;
                string destPart = _exportToSameFolder || string.IsNullOrWhiteSpace(_exportFolder)
                    ? LocalizationManager.Tr("EditorExportSameFolder")
                    : _exportFolder;
                string subPart = _exportCreateSubfolder
                    ? $" / {ImageGeometryTransform.SanitizeSubfolderName(_exportSubfolderName)}"
                    : string.Empty;
                string sizePart = _exportLongEdge > 0 ? $" • {_exportLongEdge}px" : string.Empty;
                string spacePart = IsExportColorSpaceVisible
                    ? $" • {ExportColorProfiles.DisplayName(_selectedExportColorSpace)}"
                    : string.Empty;
                string sharpPart = IsOutputSharpeningActive ? $" • {_exportOutputSharpening}" : string.Empty;
                return $"{fmt}{qPart}{sizePart}{spacePart}{sharpPart} • {destPart}{subPart}";
            }
        }

        public void LoadExportDefaultsFromSettings()
        {
            var settingsService = _host.SettingsService;
            if (settingsService == null) return;
            var s = settingsService.Settings;
            ExportFormat = s.EditorExportFormat?.Trim().ToUpperInvariant() switch
            {
                "HEIC" or "HEIF" => PhotoExportFormat.Heic,
                "TIFF" or "TIF" => PhotoExportFormat.Tiff,
                "DNG" => PhotoExportFormat.Dng,
                "PNG" => PhotoExportFormat.Png,
                _ => PhotoExportFormat.Jpeg
            };
            ExportJpegQuality = Math.Clamp(s.EditorExportQuality, 50, 100);
            ExportLongEdge = s.EditorExportLongEdge;
            SelectedExportColorSpace = Enum.TryParse<ExportColorSpace>(s.EditorExportColorSpace, true, out var space)
                ? space
                : ExportColorSpace.Srgb;
            ExportOutputSharpening = Enum.TryParse<OutputSharpeningLevel>(s.EditorExportOutputSharpening, true, out var sharpening)
                ? sharpening
                : OutputSharpeningLevel.Standard;
            ExportAuthor = s.EditorExportAuthor ?? string.Empty;
            ExportToSameFolder = s.EditorExportToSameFolder;
            ExportFolder = s.EditorExportFolder ?? string.Empty;
            ExportCreateSubfolder = s.EditorExportCreateSubfolder;
            ExportSubfolderName = string.IsNullOrWhiteSpace(s.EditorExportSubfolderName) ? "Export" : s.EditorExportSubfolderName;
            PostExportAction = s.EditorPostExportAction?.Trim() switch
            {
                "OpenFolder" => EditorPostExportAction.OpenFolder,
                "OpenImage" => EditorPostExportAction.OpenImage,
                _ => EditorPostExportAction.DoNothing
            };
        }

        private void PersistExportSettings()
        {
            var settingsService = _host.SettingsService;
            if (settingsService == null) return;
            var s = settingsService.Settings;
            s.EditorExportFormat = _exportFormat.ToString();
            s.EditorExportQuality = Math.Clamp(_exportJpegQuality, 50, 100);
            s.EditorExportLongEdge = _exportLongEdge;
            s.EditorExportColorSpace = _selectedExportColorSpace.ToString();
            s.EditorExportOutputSharpening = _exportOutputSharpening.ToString();
            s.EditorExportAuthor = _exportAuthor?.Trim() ?? string.Empty;
            s.EditorExportToSameFolder = _exportToSameFolder;
            s.EditorExportFolder = _exportFolder?.Trim() ?? string.Empty;
            s.EditorExportCreateSubfolder = _exportCreateSubfolder;
            s.EditorExportSubfolderName = ImageGeometryTransform.SanitizeSubfolderName(_exportSubfolderName);
            s.EditorPostExportAction = _postExportAction.ToString();
            settingsService.Save();
            OnPropertyChanged(nameof(ExportPreviousSummary));
        }

        private void ExecuteOpenExportModal()
        {
            if (_host.SelectedPhoto == null) return;
            LoadExportDefaultsFromSettings();
            if (_host.HasMultiSelection)
            {
                ExportBatchScope = PhotoEditorViewModel.PhotoExportBatchScope.Selected;
            }
            else if (!_host.HasMultiplePhotos || ExportBatchScope == PhotoEditorViewModel.PhotoExportBatchScope.Selected)
            {
                ExportBatchScope = PhotoEditorViewModel.PhotoExportBatchScope.Current;
            }
            _host.NotifySelectionPropertiesChanged();
            IsExportModalOpen = true;
        }

        private async Task ExecuteBrowseExportFolderAsync()
        {
            var owner = _host.OwnerWindowResolver?.Invoke();
            string? folder = await _host.DialogService.ShowFolderBrowserDialogAsync(
                owner,
                LocalizationManager.Tr("EditorExportDestinationLabel"));
            if (!string.IsNullOrWhiteSpace(folder))
            {
                ExportFolder = folder;
                ExportToSameFolder = false;
            }
        }

        private Task ExecuteConfirmExportModalAsync()
        {
            IsExportModalOpen = false;
            PersistExportSettings();
            var scope = ExportBatchScope switch
            {
                PhotoEditorViewModel.PhotoExportBatchScope.All when _host.Photos.Count > 1 => PhotoEditorViewModel.PhotoExportBatchScope.All,
                PhotoEditorViewModel.PhotoExportBatchScope.Selected when _host.HasMultiSelection => PhotoEditorViewModel.PhotoExportBatchScope.Selected,
                _ => PhotoEditorViewModel.PhotoExportBatchScope.Current
            };
            return RunConfiguredExportAsync(scope);
        }

        private Task ExecuteExportWithPreviousAsync()
        {
            PersistExportSettings();
            return RunConfiguredExportAsync(_host.HasMultiSelection
                ? PhotoEditorViewModel.PhotoExportBatchScope.Selected
                : PhotoEditorViewModel.PhotoExportBatchScope.Current);
        }

        private static string GetExportExtension(PhotoExportFormat format) => format switch
        {
            PhotoExportFormat.Heic => ".heic",
            PhotoExportFormat.Tiff => ".tif",
            PhotoExportFormat.Dng => ".dng",
            PhotoExportFormat.Png => ".png",
            _ => ".jpg"
        };

        private static string GetExportExtensionName(PhotoExportFormat format) =>
            GetExportExtension(format).TrimStart('.');

        private async Task RunConfiguredExportAsync(PhotoEditorViewModel.PhotoExportBatchScope scope)
        {
            var targets = scope switch
            {
                PhotoEditorViewModel.PhotoExportBatchScope.All when _host.Photos.Count > 1 => _host.Photos.ToList(),
                PhotoEditorViewModel.PhotoExportBatchScope.Selected => _host.SelectedPhotos.Count > 0
                    ? _host.SelectedPhotos.ToList()
                    : (_host.SelectedPhoto != null ? new List<EditorPhotoItem> { _host.SelectedPhoto } : new List<EditorPhotoItem>()),
                _ => _host.SelectedPhoto != null ? new List<EditorPhotoItem> { _host.SelectedPhoto } : new List<EditorPhotoItem>()
            };

            if (targets.Count == 0) return;

            var owner = _host.OwnerWindowResolver?.Invoke();
            if (!ExportToSameFolder && string.IsNullOrWhiteSpace(ExportFolder))
            {
                string? pickedFolder = await _host.DialogService.ShowFolderBrowserDialogAsync(
                    owner,
                    LocalizationManager.Tr("EditorExportDestinationLabel"));
                if (string.IsNullOrWhiteSpace(pickedFolder)) return;
                ExportFolder = pickedFolder;
                PersistExportSettings();
            }

            IsExporting = true;
            string ext = GetExportExtension(ExportFormat);
            int total = targets.Count;
            int done = 0;
            int failed = 0;
            string? lastError = null;
            var exportedPaths = new List<string>(total);
            var exportFailures = new List<(string FileName, string Error)>(total);

            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                foreach (var photo in targets)
                {
                    _host.StatusMessage = total == 1
                        ? $"Exporting {photo.FileName}..."
                        : $"Exporting {done + 1} of {total}: {photo.FileName}...";

                    try
                    {
                        string baseDir = ExportToSameFolder
                            ? (Path.GetDirectoryName(photo.FilePath) ?? Environment.GetFolderPath(Environment.SpecialFolder.MyPictures))
                            : ExportFolder;
                        string targetDir = ExportCreateSubfolder
                            ? Path.Combine(baseDir, ImageGeometryTransform.SanitizeSubfolderName(ExportSubfolderName))
                            : baseDir;

                        Directory.CreateDirectory(targetDir);
                        string filmSlug = photo.EditParameters.FilmProfile.ToString().ToLowerInvariant();
                        string destPath = Path.Combine(targetDir, $"{Path.GetFileNameWithoutExtension(photo.FileName)}_{filmSlug}{ext}");
                        if (File.Exists(destPath))
                        {
                            destPath = ConversionPipelineHelper.GetUniqueFilePath(destPath);
                        }

                        await _host.RenderEngine.ExportAsync(
                            photo.FilePath,
                            destPath,
                            photo.EditParameters.Clone(),
                            BuildExportSettings(),
                            photo.FujiDevelopmentDr,
                            photo.HasInitializedRecipe ? photo.BaseLiftEv : null);

                        exportedPaths.Add(destPath);
                        done++;
                    }
                    catch (Exception ex)
                    {
                        lastError = ex.Message;
                        failed++;
                        exportFailures.Add((photo.FileName, ex.Message));
                        AppLog.Warn("Export", $"Batch export failed for '{photo.FilePath}'", ex);
                    }
                }
                sw.Stop();

                if (done > 0)
                {
                    _host.StatusMessage = total == 1
                        ? $"Exported {Path.GetFileName(exportedPaths[0])} in {sw.Elapsed.TotalSeconds:F1}s"
                        : (failed == 0
                            ? $"Exported {done} photos"
                            : $"Exported {done} of {total} photos ({failed} failed)");

                    try
                    {
                        if (PostExportAction == EditorPostExportAction.OpenImage)
                        {
                            CrossPlatformLauncher.OpenPath(exportedPaths[0]);
                        }
                        else if (PostExportAction == EditorPostExportAction.OpenFolder)
                        {
                            string? outDir = Path.GetDirectoryName(exportedPaths[0]);
                            if (!string.IsNullOrEmpty(outDir))
                            {
                                CrossPlatformLauncher.OpenFolder(outDir);
                            }
                        }
                    }
                    catch
                    {
                    }

                    if (PostExportAction == EditorPostExportAction.DoNothing)
                    {
                        await _host.DialogService.ShowMessageAsync(
                            owner,
                            "Export Complete",
                            total == 1
                                ? $"Successfully exported full-resolution photo:\n{exportedPaths[0]}"
                                : _host.StatusMessage + FormatBatchExportFailureDetails(exportFailures),
                            isSuccess: failed == 0);
                    }
                }
                else
                {
                    _host.StatusMessage = $"Export failed: {lastError ?? "Unknown error"}";
                    await _host.DialogService.ShowMessageAsync(owner, "Export Failed", lastError ?? "Export failed.", isSuccess: false);
                }
            }
            finally
            {
                IsExporting = false;
            }
        }

        // Kept pure so the completion dialog's failure text is unit-testable.
        internal static string FormatBatchExportFailureDetails(
            IReadOnlyList<(string FileName, string Error)> failures, int maxShown = 3)
        {
            if (failures.Count == 0) return string.Empty;

            var lines = new List<string> { "Failed photos:" };
            int shown = Math.Min(Math.Max(0, maxShown), failures.Count);
            for (int i = 0; i < shown; i++)
            {
                lines.Add($" - {failures[i].FileName}: {failures[i].Error}");
            }
            if (failures.Count > shown)
            {
                lines.Add($" - ... and {failures.Count - shown} more (all failures were written to the log).");
            }
            return Environment.NewLine + Environment.NewLine + string.Join(Environment.NewLine, lines);
        }

        private async Task ExecuteExportCurrentAsync()
        {
            if (_host.SelectedPhoto == null) return;

            var owner = _host.OwnerWindowResolver?.Invoke();
            string filmSlug = _host.SelectedPhoto.EditParameters.FilmProfile.ToString().ToLowerInvariant();
            string ext = GetExportExtension(ExportFormat);
            string defaultName = $"{Path.GetFileNameWithoutExtension(_host.SelectedPhoto.FileName)}_{filmSlug}{ext}";
            string? initialDir = Path.GetDirectoryName(_host.SelectedPhoto.FilePath);

            string? destPath = await _host.DialogService.ShowSaveImageDialogAsync(
                owner,
                "Export Developed Photo",
                defaultName,
                initialDir,
                GetExportExtensionName(ExportFormat));

            if (string.IsNullOrWhiteSpace(destPath)) return;

            IsExporting = true;
            _host.StatusMessage = $"Exporting full-resolution {Path.GetFileName(destPath)}...";
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                await _host.RenderEngine.ExportAsync(
                    _host.SelectedPhoto.FilePath,
                    destPath,
                    _host.SelectedPhoto.EditParameters.Clone(),
                    BuildExportSettings(),
                    _host.SelectedPhoto.FujiDevelopmentDr,
                    _host.SelectedPhoto.HasInitializedRecipe ? _host.SelectedPhoto.BaseLiftEv : null);
                sw.Stop();

                _host.StatusMessage = $"Exported {Path.GetFileName(destPath)} in {sw.Elapsed.TotalSeconds:F1}s";
                await _host.DialogService.ShowMessageAsync(
                    owner,
                    "Export Complete",
                    $"Successfully exported full-resolution photo:\n{destPath}",
                    isSuccess: true);
            }
            catch (Exception ex)
            {
                _host.StatusMessage = $"Export failed: {ex.Message}";
                await _host.DialogService.ShowMessageAsync(owner, "Export Failed", ex.Message, isSuccess: false);
            }
            finally
            {
                IsExporting = false;
            }
        }

        private async Task ExecuteExportAllAsync()
        {
            if (_host.Photos.Count == 0) return;
            var owner = _host.OwnerWindowResolver?.Invoke();
            string? folder = await _host.DialogService.ShowFolderBrowserDialogAsync(owner, "Select Output Folder for Export");
            if (string.IsNullOrWhiteSpace(folder)) return;

            IsExporting = true;
            int total = _host.Photos.Count;
            int done = 0;
            int failed = 0;
            string ext = GetExportExtension(ExportFormat);

            try
            {
                foreach (var photo in _host.Photos.ToList())
                {
                    _host.StatusMessage = $"Exporting {done + 1} of {total}: {photo.FileName}...";
                    try
                    {
                        string filmSlug = photo.EditParameters.FilmProfile.ToString().ToLowerInvariant();
                        string dest = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(photo.FileName)}_{filmSlug}{ext}");
                        if (File.Exists(dest))
                        {
                            dest = ConversionPipelineHelper.GetUniqueFilePath(dest);
                        }

                        await _host.RenderEngine.ExportAsync(
                            photo.FilePath,
                            dest,
                            photo.EditParameters.Clone(),
                            BuildExportSettings(),
                            photo.FujiDevelopmentDr,
                            photo.HasInitializedRecipe ? photo.BaseLiftEv : null);
                        done++;
                    }
                    catch
                    {
                        failed++;
                    }
                }

                _host.StatusMessage = failed == 0
                    ? $"Exported {done} photos to {folder}"
                    : $"Exported {done} of {total} photos ({failed} failed)";

                await _host.DialogService.ShowMessageAsync(
                    owner,
                    "Batch Export Complete",
                    _host.StatusMessage,
                    isSuccess: failed == 0);
            }
            finally
            {
                IsExporting = false;
            }
        }

        public void NotifyExportCommandStates()
        {
            (ExportCurrentCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
            (ExportAllCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
            (OpenExportModalCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (ConfirmExportModalCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
            (ExportWithPreviousCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
        }

        public void NotifyExportLabelProperties()
        {
            OnPropertyChanged(nameof(ExportSelectedScopeLabel));
            OnPropertyChanged(nameof(ContextExportLabel));
            OnPropertyChanged(nameof(ContextExportPreviousLabel));
        }
    }
}

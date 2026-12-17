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
using System.Windows.Input;
using Avalonia.Controls;
using Fujify.Services;
using Fujify.Services.PhotoEditor;

namespace Fujify.ViewModels
{
    /// <summary>
    /// Thin forwarding surface for the export controller. State, commands and
    /// operations live in <see cref="EditorExportController"/>; the members stay
    /// on the view model so compiled AXAML bindings and tests keep their names.
    /// </summary>
    public sealed partial class PhotoEditorViewModel : ViewModelBase, IEditorExportHost
    {
        private readonly EditorExportController _export;

        public enum PhotoExportBatchScope
        {
            Current,
            Selected,
            All
        }

        private void OnExportPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (!string.IsNullOrEmpty(e.PropertyName))
            {
                OnPropertyChanged(e.PropertyName);
            }
        }

        public ICommand ExportCurrentCommand => _export.ExportCurrentCommand;
        public ICommand ExportAllCommand => _export.ExportAllCommand;
        public ICommand OpenExportModalCommand => _export.OpenExportModalCommand;
        public ICommand CloseExportModalCommand => _export.CloseExportModalCommand;
        public ICommand ConfirmExportModalCommand => _export.ConfirmExportModalCommand;
        public ICommand ExportWithPreviousCommand => _export.ExportWithPreviousCommand;
        public ICommand BrowseExportFolderCommand => _export.BrowseExportFolderCommand;
        public ICommand SetExportFormatCommand => _export.SetExportFormatCommand;
        public ICommand SetExportLongEdgeCommand => _export.SetExportLongEdgeCommand;
        public ICommand SetExportColorSpaceCommand => _export.SetExportColorSpaceCommand;
        public ICommand SetExportOutputSharpeningCommand => _export.SetExportOutputSharpeningCommand;

        public string ExportSelectedScopeLabel => _export.ExportSelectedScopeLabel;
        public string ContextExportLabel => _export.ContextExportLabel;
        public string ContextExportPreviousLabel => _export.ContextExportPreviousLabel;

        public bool IsExporting => _export.IsExporting;

        public int ExportJpegQuality
        {
            get => _export.ExportJpegQuality;
            set => _export.ExportJpegQuality = value;
        }

        public PhotoExportFormat ExportFormat
        {
            get => _export.ExportFormat;
            set => _export.ExportFormat = value;
        }

        public string? ExportEngineNote => _export.ExportEngineNote;
        public bool HasExportEngineNote => _export.HasExportEngineNote;

        public bool IsExportFormatJpeg => _export.IsExportFormatJpeg;
        public bool IsExportFormatHeic => _export.IsExportFormatHeic;
        public bool IsExportFormatTiff => _export.IsExportFormatTiff;
        public bool IsExportFormatDng => _export.IsExportFormatDng;
        public bool IsLossyExportFormat => _export.IsLossyExportFormat;

        public bool ExportUltraHdr
        {
            get => _export.ExportUltraHdr;
            set => _export.ExportUltraHdr = value;
        }

        public bool CanExportUltraHdr => _export.CanExportUltraHdr;
        public bool IsUltraHdrEffective => _export.IsUltraHdrEffective;
        public bool IsExportRasterFormat => _export.IsExportRasterFormat;
        public bool IsExportSizeVisible => _export.IsExportSizeVisible;
        public bool IsExportColorSpaceVisible => _export.IsExportColorSpaceVisible;
        public bool IsOutputSharpeningVisible => _export.IsOutputSharpeningVisible;
        public bool IsOutputSharpeningActive => _export.IsOutputSharpeningActive;

        public int ExportLongEdge
        {
            get => _export.ExportLongEdge;
            set => _export.ExportLongEdge = value;
        }

        public string ExportLongEdgeText
        {
            get => _export.ExportLongEdgeText;
            set => _export.ExportLongEdgeText = value;
        }

        public bool IsExportLongEdgeFull => _export.IsExportLongEdgeFull;
        public bool IsExportLongEdge4096 => _export.IsExportLongEdge4096;
        public bool IsExportLongEdge2048 => _export.IsExportLongEdge2048;
        public bool IsExportLongEdge1024 => _export.IsExportLongEdge1024;

        public ExportColorSpace SelectedExportColorSpace
        {
            get => _export.SelectedExportColorSpace;
            set => _export.SelectedExportColorSpace = value;
        }

        public bool IsExportColorSpaceSrgb => _export.IsExportColorSpaceSrgb;
        public bool IsExportColorSpaceP3 => _export.IsExportColorSpaceP3;
        public bool IsExportColorSpaceAdobe => _export.IsExportColorSpaceAdobe;
        public bool IsExportColorSpaceRec2020 => _export.IsExportColorSpaceRec2020;
        public bool IsExportColorSpaceProPhoto => _export.IsExportColorSpaceProPhoto;

        public OutputSharpeningLevel ExportOutputSharpening
        {
            get => _export.ExportOutputSharpening;
            set => _export.ExportOutputSharpening = value;
        }

        public bool IsOutputSharpeningOff => _export.IsOutputSharpeningOff;
        public bool IsOutputSharpeningLow => _export.IsOutputSharpeningLow;
        public bool IsOutputSharpeningStandard => _export.IsOutputSharpeningStandard;
        public bool IsOutputSharpeningHigh => _export.IsOutputSharpeningHigh;

        public bool IsExportModalOpen
        {
            get => _export.IsExportModalOpen;
            set => _export.IsExportModalOpen = value;
        }

        public PhotoExportBatchScope ExportBatchScope
        {
            get => _export.ExportBatchScope;
            set => _export.ExportBatchScope = value;
        }

        public bool ExportCurrentOnly
        {
            get => _export.ExportCurrentOnly;
            set => _export.ExportCurrentOnly = value;
        }

        public bool ExportSelectedInBatch
        {
            get => _export.ExportSelectedInBatch;
            set => _export.ExportSelectedInBatch = value;
        }

        public bool ExportAllInBatch
        {
            get => _export.ExportAllInBatch;
            set => _export.ExportAllInBatch = value;
        }

        public string ExportAuthor
        {
            get => _export.ExportAuthor;
            set => _export.ExportAuthor = value;
        }

        public bool ExportToSameFolder
        {
            get => _export.ExportToSameFolder;
            set => _export.ExportToSameFolder = value;
        }

        public bool IsCustomExportFolder
        {
            get => _export.IsCustomExportFolder;
            set => _export.IsCustomExportFolder = value;
        }

        public string ExportFolder
        {
            get => _export.ExportFolder;
            set => _export.ExportFolder = value;
        }

        public bool ExportCreateSubfolder
        {
            get => _export.ExportCreateSubfolder;
            set => _export.ExportCreateSubfolder = value;
        }

        public string ExportSubfolderName
        {
            get => _export.ExportSubfolderName;
            set => _export.ExportSubfolderName = value;
        }

        public EditorPostExportAction PostExportAction
        {
            get => _export.PostExportAction;
            set => _export.PostExportAction = value;
        }

        public string[] PostExportActionLabels => _export.PostExportActionLabels;

        public int PostExportActionIndex
        {
            get => _export.PostExportActionIndex;
            set => _export.PostExportActionIndex = value;
        }

        public string ExportPreviousSummary => _export.ExportPreviousSummary;

        private PhotoExportSettings BuildExportSettings() => _export.BuildExportSettings();

        internal static string FormatBatchExportFailureDetails(
            IReadOnlyList<(string FileName, string Error)> failures, int maxShown = 3) =>
            EditorExportController.FormatBatchExportFailureDetails(failures, maxShown);

        private void NotifyExportCommandStates() => _export.NotifyExportCommandStates();

        private void NotifyExportLabelProperties() => _export.NotifyExportLabelProperties();

        EditorPhotoItem? IEditorExportHost.SelectedPhoto => SelectedPhoto;
        IList<EditorPhotoItem> IEditorExportHost.Photos => Photos;
        IReadOnlyList<EditorPhotoItem> IEditorExportHost.SelectedPhotos => SelectedPhotos;
        int IEditorExportHost.SelectedPhotosCount => SelectedPhotosCount;
        bool IEditorExportHost.HasMultiSelection => HasMultiSelection;
        bool IEditorExportHost.HasMultiplePhotos => HasMultiplePhotos;
        string IEditorExportHost.StatusMessage
        {
            get => StatusMessage;
            set => StatusMessage = value;
        }
        Func<Window?>? IEditorExportHost.OwnerWindowResolver => OwnerWindowResolver;
        IDialogService IEditorExportHost.DialogService => _dialogService;
        ISettingsService? IEditorExportHost.SettingsService => _settingsService;
        IRenderEngine IEditorExportHost.RenderEngine => _renderEngineSeam;
        void IEditorExportHost.NotifyCommandStates() => NotifyCommandStates();
        void IEditorExportHost.NotifySelectionPropertiesChanged() => NotifySelectionPropertiesChanged();
    }
}

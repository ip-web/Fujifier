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

using System.Collections.Generic;
using System.ComponentModel;
using System.Windows.Input;
using Fujify.Services;

namespace Fujify.ViewModels
{
    /// <summary>
    /// Thin forwarding surface for the sections controller. Accordion,
    /// inspector and mobile-layout state, commands and notifications live in
    /// <see cref="EditorSectionsController"/>; the members stay on the view
    /// model so compiled AXAML bindings and tests keep their names.
    /// </summary>
    public sealed partial class PhotoEditorViewModel : ViewModelBase, IEditorSectionsHost
    {
        private readonly EditorSectionsController _sections;

        public static class SectionKeys
        {
            public const string FilmSimulation = "FilmSimulation";
            public const string RecipeWhiteBalance = "RecipeWhiteBalance";
            public const string RecipeToneEffects = "RecipeToneEffects";
            public const string WhiteBalance = "WhiteBalance";
            public const string Tone = "Tone";
            public const string ColorEffects = "ColorEffects";
            public const string ToneCurve = "ToneCurve";
            public const string HslMixer = "HslMixer";
            public const string PointColor = "PointColor";
            public const string ColorGrading = "ColorGrading";
            public const string Calibration = "Calibration";
            public const string Detail = "Detail";
            public const string CropQuick = "CropQuick";
            public const string LensCorrection = "LensCorrection";
            public const string Transform = "Transform";

            /// <summary>
            /// Every accordion section key. <see cref="EditorSectionRegistry"/>
            /// describes where each one is hosted; a test keeps the two in
            /// sync so a new key cannot exist without a host entry.
            /// </summary>
            public static readonly IReadOnlyList<string> All =
            [
                FilmSimulation, RecipeWhiteBalance, RecipeToneEffects,
                WhiteBalance, Tone, ColorEffects, ToneCurve, HslMixer, PointColor,
                ColorGrading, Calibration, Detail, CropQuick, LensCorrection, Transform
            ];
        }

        public const double MinInspectorWidth = 248.0;
        public const double MaxInspectorWidth = 520.0;
        public const double DefaultInspectorWidth = 288.0;

        private void OnSectionsPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (!string.IsNullOrEmpty(e.PropertyName))
            {
                OnPropertyChanged(e.PropertyName);
            }
        }

        private void InitSectionCommands() => _sections.InitSectionCommands();

        public bool IsRecipesSectionExpanded
        {
            get => _sections.IsRecipesSectionExpanded;
            set => _sections.IsRecipesSectionExpanded = value;
        }

        public double InspectorWidth
        {
            get => _sections.InspectorWidth;
            set => _sections.InspectorWidth = value;
        }

        public bool IsFilmstripExpanded
        {
            get => _sections.IsFilmstripExpanded;
            set => _sections.IsFilmstripExpanded = value;
        }

        public bool IsFilmstripContentVisible => _sections.IsFilmstripContentVisible;
        public string FilmstripFoldGlyph => _sections.FilmstripFoldGlyph;

        public bool IsSoloAccordionMode
        {
            get => _sections.IsSoloAccordionMode;
            set => _sections.IsSoloAccordionMode = value;
        }

        public bool IsFilmSimSectionExpanded
        {
            get => _sections.IsFilmSimSectionExpanded;
            set => _sections.IsFilmSimSectionExpanded = value;
        }

        public bool IsRecipeWbSectionExpanded
        {
            get => _sections.IsRecipeWbSectionExpanded;
            set => _sections.IsRecipeWbSectionExpanded = value;
        }

        public bool IsRecipeToneSectionExpanded
        {
            get => _sections.IsRecipeToneSectionExpanded;
            set => _sections.IsRecipeToneSectionExpanded = value;
        }

        public bool IsWbSectionExpanded
        {
            get => _sections.IsWbSectionExpanded;
            set => _sections.IsWbSectionExpanded = value;
        }

        public bool IsToneSectionExpanded
        {
            get => _sections.IsToneSectionExpanded;
            set => _sections.IsToneSectionExpanded = value;
        }

        public bool IsColorEffectsSectionExpanded
        {
            get => _sections.IsColorEffectsSectionExpanded;
            set => _sections.IsColorEffectsSectionExpanded = value;
        }

        public bool IsToneCurveSectionExpanded
        {
            get => _sections.IsToneCurveSectionExpanded;
            set => _sections.IsToneCurveSectionExpanded = value;
        }

        public bool IsHslSectionExpanded
        {
            get => _sections.IsHslSectionExpanded;
            set => _sections.IsHslSectionExpanded = value;
        }

        public bool IsPointColorSectionExpanded
        {
            get => _sections.IsPointColorSectionExpanded;
            set => _sections.IsPointColorSectionExpanded = value;
        }

        public bool IsGradingSectionExpanded
        {
            get => _sections.IsGradingSectionExpanded;
            set => _sections.IsGradingSectionExpanded = value;
        }

        public bool IsCalibrationSectionExpanded
        {
            get => _sections.IsCalibrationSectionExpanded;
            set => _sections.IsCalibrationSectionExpanded = value;
        }

        public bool IsDetailSectionExpanded
        {
            get => _sections.IsDetailSectionExpanded;
            set => _sections.IsDetailSectionExpanded = value;
        }

        public bool IsCropQuickSectionExpanded
        {
            get => _sections.IsCropQuickSectionExpanded;
            set => _sections.IsCropQuickSectionExpanded = value;
        }

        public bool IsLensCorrectionSectionExpanded
        {
            get => _sections.IsLensCorrectionSectionExpanded;
            set => _sections.IsLensCorrectionSectionExpanded = value;
        }

        public bool IsTransformSectionExpanded
        {
            get => _sections.IsTransformSectionExpanded;
            set => _sections.IsTransformSectionExpanded = value;
        }

        public bool HasAnySectionExpanded => _sections.HasAnySectionExpanded;
        public string FoldAllButtonLabel => _sections.FoldAllButtonLabel;

        public ICommand ToggleFilmstripCommand => _sections.ToggleFilmstripCommand;
        public ICommand ToggleSectionCommand => _sections.ToggleSectionCommand;
        public ICommand ToggleFoldAllSectionsCommand => _sections.ToggleFoldAllSectionsCommand;

        ISettingsService? IEditorSectionsHost.SettingsService => _settingsService;
        EditorPhotoItem? IEditorSectionsHost.SelectedPhoto => SelectedPhoto;
        bool IEditorSectionsHost.HasPhotos => HasPhotos;
        bool IEditorSectionsHost.HasSelectedPhoto => HasSelectedPhoto;
        bool IEditorSectionsHost.IsDecoding => IsDecoding;
        EditorControlAvailability IEditorSectionsHost.Controls => Controls;
        bool IEditorSectionsHost.CanUseRetouch => CanUseRetouch;
        bool IEditorSectionsHost.CanUseMasks => CanUseMasks;
        bool IEditorSectionsHost.SupportsRedEye => SupportsRedEye;
        bool IEditorSectionsHost.IsFullEditorMode => IsFullEditorMode;
        bool IEditorSectionsHost.IsFilmRecipeMode => IsFilmRecipeMode;
        bool IEditorSectionsHost.IsFilmBrowserExpanded
        {
            get => IsFilmBrowserExpanded;
            set => IsFilmBrowserExpanded = value;
        }
        EditorWorkMode IEditorSectionsHost.WorkMode
        {
            get => WorkMode;
            set => WorkMode = value;
        }
        bool IEditorSectionsHost.IsCropMode
        {
            get => IsCropMode;
            set => IsCropMode = value;
        }
        bool IEditorSectionsHost.IsMaskMode
        {
            get => IsMaskMode;
            set => IsMaskMode = value;
        }
        bool IEditorSectionsHost.IsSpotMode
        {
            get => IsSpotMode;
            set => IsSpotMode = value;
        }
        bool IEditorSectionsHost.IsRedEyeMode
        {
            get => IsRedEyeMode;
            set => IsRedEyeMode = value;
        }
        void IEditorSectionsHost.ScheduleDebouncedFullSettle(int delayMs) => ScheduleDebouncedFullSettle(delayMs);
        void IEditorSectionsHost.NotifyActiveEditorPresetChanged() => OnPropertyChanged(nameof(HasActiveEditorPreset));
    }
}

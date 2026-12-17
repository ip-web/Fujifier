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
using System.Linq;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;

namespace Fujify.ViewModels
{
    public sealed partial class PhotoEditorViewModel
    {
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
        }

        private static readonly string[] FullEditorAccordionKeys =
        [
            SectionKeys.FilmSimulation,
            SectionKeys.WhiteBalance,
            SectionKeys.Tone,
            SectionKeys.ColorEffects,
            SectionKeys.ToneCurve,
            SectionKeys.HslMixer,
            SectionKeys.PointColor,
            SectionKeys.ColorGrading,
            SectionKeys.Calibration,
            SectionKeys.Detail,
            SectionKeys.CropQuick,
            SectionKeys.LensCorrection,
            SectionKeys.Transform
        ];

        private readonly HashSet<string> _expandedSections = new(StringComparer.Ordinal)
        {
            SectionKeys.FilmSimulation,
            SectionKeys.RecipeWhiteBalance,
            SectionKeys.RecipeToneEffects,
            SectionKeys.WhiteBalance,
            SectionKeys.Tone,
            SectionKeys.ColorEffects
        };

        public const double MinInspectorWidth = 248.0;
        public const double MaxInspectorWidth = 520.0;
        public const double DefaultInspectorWidth = 288.0;

        private double _inspectorWidth = DefaultInspectorWidth;
        public double InspectorWidth
        {
            get => _inspectorWidth;
            set
            {
                double clamped = double.IsFinite(value)
                    ? Math.Clamp(value, MinInspectorWidth, MaxInspectorWidth)
                    : DefaultInspectorWidth;
                if (SetProperty(ref _inspectorWidth, clamped))
                {
                    if (_settingsService != null)
                    {
                        _settingsService.Settings.EditorInspectorWidth = clamped;
                        _settingsService.Save();
                    }
                }
            }
        }

        private bool _isFilmstripExpanded = true;
        public bool IsFilmstripExpanded
        {
            get => _isFilmstripExpanded;
            set
            {
                if (SetProperty(ref _isFilmstripExpanded, value))
                {
                    if (_settingsService != null)
                    {
                        _settingsService.Settings.EditorFilmstripExpanded = value;
                        _settingsService.Save();
                    }
                    OnPropertyChanged(nameof(IsFilmstripContentVisible));
                    OnPropertyChanged(nameof(FilmstripFoldGlyph));
                }
            }
        }

        public bool IsFilmstripContentVisible => HasPhotos && IsFilmstripExpanded;
        public string FilmstripFoldGlyph => IsFilmstripExpanded ? "▾" : "▴";

        private bool _isSoloAccordionMode;
        public bool IsSoloAccordionMode
        {
            get => _isSoloAccordionMode;
            set
            {
                if (SetProperty(ref _isSoloAccordionMode, value) && _settingsService != null)
                {
                    _settingsService.Settings.EditorSoloAccordionMode = value;
                    _settingsService.Save();
                }
            }
        }

        public bool IsFilmSimSectionExpanded
        {
            get => _expandedSections.Contains(SectionKeys.FilmSimulation);
            set => SetSectionExpanded(SectionKeys.FilmSimulation, value);
        }

        public bool IsRecipeWbSectionExpanded
        {
            get => _expandedSections.Contains(SectionKeys.RecipeWhiteBalance);
            set => SetSectionExpanded(SectionKeys.RecipeWhiteBalance, value);
        }

        public bool IsRecipeToneSectionExpanded
        {
            get => _expandedSections.Contains(SectionKeys.RecipeToneEffects);
            set => SetSectionExpanded(SectionKeys.RecipeToneEffects, value);
        }

        public bool IsWbSectionExpanded
        {
            get => _expandedSections.Contains(SectionKeys.WhiteBalance);
            set => SetSectionExpanded(SectionKeys.WhiteBalance, value);
        }

        public bool IsToneSectionExpanded
        {
            get => _expandedSections.Contains(SectionKeys.Tone);
            set => SetSectionExpanded(SectionKeys.Tone, value);
        }

        public bool IsColorEffectsSectionExpanded
        {
            get => _expandedSections.Contains(SectionKeys.ColorEffects);
            set => SetSectionExpanded(SectionKeys.ColorEffects, value);
        }

        public bool IsToneCurveSectionExpanded
        {
            get => _expandedSections.Contains(SectionKeys.ToneCurve);
            set => SetSectionExpanded(SectionKeys.ToneCurve, value);
        }

        public bool IsHslSectionExpanded
        {
            get => _expandedSections.Contains(SectionKeys.HslMixer);
            set => SetSectionExpanded(SectionKeys.HslMixer, value);
        }

        public bool IsPointColorSectionExpanded
        {
            get => _expandedSections.Contains(SectionKeys.PointColor);
            set => SetSectionExpanded(SectionKeys.PointColor, value);
        }

        public bool IsGradingSectionExpanded
        {
            get => _expandedSections.Contains(SectionKeys.ColorGrading);
            set => SetSectionExpanded(SectionKeys.ColorGrading, value);
        }

        public bool IsCalibrationSectionExpanded
        {
            get => _expandedSections.Contains(SectionKeys.Calibration);
            set => SetSectionExpanded(SectionKeys.Calibration, value);
        }

        public bool IsDetailSectionExpanded
        {
            get => _expandedSections.Contains(SectionKeys.Detail);
            set => SetSectionExpanded(SectionKeys.Detail, value);
        }

        public bool IsCropQuickSectionExpanded
        {
            get => _expandedSections.Contains(SectionKeys.CropQuick);
            set => SetSectionExpanded(SectionKeys.CropQuick, value);
        }

        public bool IsLensCorrectionSectionExpanded
        {
            get => _expandedSections.Contains(SectionKeys.LensCorrection);
            set => SetSectionExpanded(SectionKeys.LensCorrection, value);
        }

        public bool IsTransformSectionExpanded
        {
            get => _expandedSections.Contains(SectionKeys.Transform);
            set => SetSectionExpanded(SectionKeys.Transform, value);
        }

        public bool HasAnySectionExpanded => FullEditorAccordionKeys.Any(k => _expandedSections.Contains(k)) ||
                                             _expandedSections.Contains(SectionKeys.RecipeWhiteBalance) ||
                                             _expandedSections.Contains(SectionKeys.RecipeToneEffects) ||
                                             IsRecipesSectionExpanded;

        public string FoldAllButtonLabel => HasAnySectionExpanded ? "Fold All" : "Expand";

        public ICommand ToggleFilmstripCommand { get; private set; } = null!;
        public ICommand ToggleSectionCommand { get; private set; } = null!;
        public ICommand ToggleFoldAllSectionsCommand { get; private set; } = null!;

        private void InitSectionCommands()
        {
            if (_settingsService != null)
            {
                var s = _settingsService.Settings;
                _inspectorWidth = double.IsFinite(s.EditorInspectorWidth) && s.EditorInspectorWidth > 0
                    ? Math.Clamp(s.EditorInspectorWidth, MinInspectorWidth, MaxInspectorWidth)
                    : DefaultInspectorWidth;
                _isFilmstripExpanded = s.EditorFilmstripExpanded;
                _isSoloAccordionMode = s.EditorSoloAccordionMode;
                if (s.HasSavedEditorSections && s.EditorExpandedSections != null)
                {
                    _expandedSections.Clear();
                    foreach (var k in s.EditorExpandedSections)
                    {
                        if (!string.IsNullOrWhiteSpace(k)) _expandedSections.Add(k);
                    }
                }
            }

            ToggleFilmstripCommand = new RelayCommand(() => IsFilmstripExpanded = !IsFilmstripExpanded);
            InitMobileTabCommands();
            ToggleSectionCommand = new RelayCommand<string>(key =>
            {
                if (!string.IsNullOrWhiteSpace(key))
                {
                    SetSectionExpanded(key, !_expandedSections.Contains(key));
                }
            });
            ToggleFoldAllSectionsCommand = new RelayCommand(() =>
            {
                if (HasAnySectionExpanded)
                {
                    _expandedSections.Clear();
                    if (IsRecipesSectionExpanded) IsRecipesSectionExpanded = false;
                }
                else
                {
                    foreach (var k in FullEditorAccordionKeys) _expandedSections.Add(k);
                    _expandedSections.Add(SectionKeys.RecipeWhiteBalance);
                    _expandedSections.Add(SectionKeys.RecipeToneEffects);
                    IsRecipesSectionExpanded = true;
                }
                PersistAndRaiseSections();
            });
        }

        private void SetSectionExpanded(string key, bool expanded)
        {
            bool currently = _expandedSections.Contains(key);
            if (currently == expanded) return;

            if (expanded)
            {
                if (_isSoloAccordionMode)
                {
                    foreach (var k in FullEditorAccordionKeys)
                    {
                        if (!string.Equals(k, key, StringComparison.Ordinal))
                        {
                            _expandedSections.Remove(k);
                        }
                    }
                    if (!string.Equals(key, SectionKeys.FilmSimulation, StringComparison.Ordinal))
                    {
                        // Keep solo clean within Full Editor accordion set
                    }
                }
                _expandedSections.Add(key);
            }
            else
            {
                _expandedSections.Remove(key);
            }

            PersistAndRaiseSections();
        }

        private void PersistAndRaiseSections()
        {
            if (_settingsService != null)
            {
                var s = _settingsService.Settings;
                s.HasSavedEditorSections = true;
                s.EditorExpandedSections = _expandedSections.ToList();
                _settingsService.Save();
            }

            OnPropertyChanged(nameof(IsFilmSimSectionExpanded));
            OnPropertyChanged(nameof(IsRecipeWbSectionExpanded));
            OnPropertyChanged(nameof(IsRecipeToneSectionExpanded));
            OnPropertyChanged(nameof(IsWbSectionExpanded));
            OnPropertyChanged(nameof(IsToneSectionExpanded));
            OnPropertyChanged(nameof(IsColorEffectsSectionExpanded));
            OnPropertyChanged(nameof(IsToneCurveSectionExpanded));
            OnPropertyChanged(nameof(IsHslSectionExpanded));
            OnPropertyChanged(nameof(IsPointColorSectionExpanded));
            OnPropertyChanged(nameof(IsGradingSectionExpanded));
            OnPropertyChanged(nameof(IsCalibrationSectionExpanded));
            OnPropertyChanged(nameof(IsDetailSectionExpanded));
            OnPropertyChanged(nameof(IsCropQuickSectionExpanded));
            OnPropertyChanged(nameof(IsLensCorrectionSectionExpanded));
            OnPropertyChanged(nameof(IsTransformSectionExpanded));
            OnPropertyChanged(nameof(HasAnySectionExpanded));
            OnPropertyChanged(nameof(FoldAllButtonLabel));
        }
    }
}

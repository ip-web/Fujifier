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

        private bool _isInspectorExpanded = true;
        public bool IsInspectorExpanded
        {
            get => _isInspectorExpanded;
            set
            {
                if (SetProperty(ref _isInspectorExpanded, true))
                {
                    OnPropertyChanged(nameof(InspectorFoldGlyph));
                }
            }
        }

        public string InspectorFoldGlyph => "▸";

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

        public ICommand ToggleInspectorCommand { get; private set; } = null!;
        public ICommand ToggleFilmstripCommand { get; private set; } = null!;
        public ICommand ToggleSectionCommand { get; private set; } = null!;
        public ICommand ToggleFoldAllSectionsCommand { get; private set; } = null!;

        private void InitSectionCommands()
        {
            if (_settingsService != null)
            {
                var s = _settingsService.Settings;
                _isInspectorExpanded = true;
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

            ToggleInspectorCommand = new RelayCommand(() => IsInspectorExpanded = !IsInspectorExpanded);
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

        // ==================== LIGHTROOM MOBILE LAYOUT & BOTTOM TOOL TABS ====================

        private bool _isMobileLayout = OperatingSystem.IsAndroid() || OperatingSystem.IsIOS();
        public bool IsMobileLayout
        {
            get => _isMobileLayout;
            set
            {
                if (SetProperty(ref _isMobileLayout, value))
                {
                    if (!value)
                    {
                        _isMobileOverflowOpen = false;
                        _isMobileCurveEditorOpen = false;
                        OnPropertyChanged(nameof(IsMobileOverflowOpen));
                        OnPropertyChanged(nameof(IsMobileCurveEditorOpen));
                    }
                    RaiseMobileLayoutProperties();
                }
            }
        }

        public bool IsDesktopLayout => !IsMobileLayout;
        public bool IsDesktopHistogramVisible => IsDesktopLayout && IsFullEditorMode;

        private bool _isMobileDrawerOpen;
        public bool IsMobileDrawerOpen
        {
            get => _isMobileDrawerOpen;
            set
            {
                if (SetProperty(ref _isMobileDrawerOpen, value))
                {
                    RaiseMobileLayoutProperties();
                }
            }
        }

        private string _activeMobileTab = "Film";
        public string ActiveMobileTab
        {
            get => _activeMobileTab;
            set
            {
                if (SetProperty(ref _activeMobileTab, value))
                {
                    RaiseMobileLayoutProperties();
                }
            }
        }

        private bool _isMobileOverflowOpen;
        public bool IsMobileOverflowOpen
        {
            get => _isMobileOverflowOpen;
            set => SetProperty(ref _isMobileOverflowOpen, value);
        }

        private bool _isMobileHistogramVisible;
        public bool IsMobileHistogramVisible
        {
            get => _isMobileHistogramVisible;
            set
            {
                if (SetProperty(ref _isMobileHistogramVisible, value))
                {
                    OnPropertyChanged(nameof(ShowMobileFloatingHistogram));
                    if (value && SelectedPhoto != null && !IsDecoding)
                    {
                        ScheduleDebouncedFullSettle(delayMs: 10);
                    }
                }
            }
        }

        private bool _isMobileCurveEditorOpen;
        public bool IsMobileCurveEditorOpen
        {
            get => _isMobileCurveEditorOpen;
            set
            {
                if (SetProperty(ref _isMobileCurveEditorOpen, value))
                {
                    OnPropertyChanged(nameof(IsInspectorContainerVisible));
                    OnPropertyChanged(nameof(IsFilmstripBarVisible));
                }
            }
        }

        public bool IsInlineToneCurveVisible => !IsMobileLayout;
        public bool IsInspectorContainerVisible => (!IsMobileLayout || IsMobileDrawerOpen) && !IsMobileCurveEditorOpen;
        public bool IsFilmstripBarVisible => HasPhotos && !(IsMobileLayout && (IsMobileDrawerOpen || IsMobileCurveEditorOpen));
        public bool ShowMobileFloatingHistogram => IsMobileLayout && HasSelectedPhoto && IsMobileHistogramVisible;

        public bool IsMobileTabFilm => IsMobileDrawerOpen && ActiveMobileTab == "Film";
        public bool IsMobileTabCrop => IsMobileDrawerOpen && ActiveMobileTab == "Crop";
        public bool IsMobileTabLight => IsMobileDrawerOpen && ActiveMobileTab == "Light";
        public bool IsMobileTabColor => IsMobileDrawerOpen && ActiveMobileTab == "Color";
        public bool IsMobileTabEffects => IsMobileDrawerOpen && ActiveMobileTab == "Effects";
        public bool IsMobileTabDetail => IsMobileDrawerOpen && ActiveMobileTab == "Detail";
        public bool IsMobileTabGrading => IsMobileDrawerOpen && ActiveMobileTab == "Grading";
        public bool IsMobileTabOptics => IsMobileDrawerOpen && ActiveMobileTab == "Optics";
        public bool IsMobileTabMask => IsMobileDrawerOpen && ActiveMobileTab == "Mask";
        public bool IsMobileTabHeal => IsMobileDrawerOpen && ActiveMobileTab == "Heal";

        public bool IsFilmOrRecipesBlockVisible => !IsMobileLayout || ActiveMobileTab == "Film";
        public bool IsFilmRecipesPanelVisible => IsFilmOrRecipesBlockVisible && IsFilmRecipeMode;
        public bool IsEditorPresetsPanelVisible => IsFilmOrRecipesBlockVisible && IsFullEditorMode;
        public bool IsDesktopCropCardVisible => IsCropMode && (!IsMobileLayout || ActiveMobileTab == "Crop");
        public bool IsDesktopMaskCardVisible => IsMaskMode && (!IsMobileLayout || ActiveMobileTab == "Mask");
        public bool IsDesktopSpotCardVisible => IsSpotMode && (!IsMobileLayout || ActiveMobileTab == "Heal");
        public bool IsDesktopRedEyeCardVisible => IsRedEyeMode && (!IsMobileLayout || ActiveMobileTab == "Heal");
        public bool IsHealSubModeBarVisible => IsMobileLayout && ActiveMobileTab == "Heal";
        public bool IsEditToolActive => !IsCropMode && !IsSpotMode && !IsRedEyeMode && !IsMaskMode;

        public bool IsFullEditorWbVisible => !IsMobileLayout || ActiveMobileTab == "Color";
        public bool IsFullEditorToneVisible => !IsMobileLayout || ActiveMobileTab == "Light";
        public bool IsFullEditorToneCurveVisible => !IsMobileLayout || ActiveMobileTab == "Light";
        public bool IsFullEditorColorEffectsVisible => !IsMobileLayout || ActiveMobileTab == "Color" || ActiveMobileTab == "Effects";
        public bool IsFullEditorHslMixerVisible => !IsMobileLayout || ActiveMobileTab == "Color";
        public bool IsFullEditorPointColorVisible => !IsMobileLayout || ActiveMobileTab == "Color";
        public bool IsFullEditorGradingVisible => !IsMobileLayout || ActiveMobileTab == "Grading";
        public bool IsFullEditorCalibrationVisible => !IsMobileLayout || ActiveMobileTab == "Grading";
        public bool IsFullEditorDetailVisible => !IsMobileLayout || ActiveMobileTab == "Detail";
        public bool IsFullEditorCropQuickVisible => !IsCropMode && !IsMobileLayout;
        public bool IsFullEditorLensBlurVisible => !IsMobileLayout || ActiveMobileTab == "Optics";
        public bool IsFullEditorLensCorrectionVisible => !IsMobileLayout || ActiveMobileTab == "Optics";
        public bool IsFullEditorTransformVisible => !IsMobileLayout || ActiveMobileTab == "Optics";
        public bool IsRecipeWbBlockVisible => !IsMobileLayout || ActiveMobileTab == "Color";
        public bool IsRecipeToneBlockVisible => !IsMobileLayout || ActiveMobileTab == "Light" || ActiveMobileTab == "Effects" || ActiveMobileTab == "Detail";

        public ICommand SelectMobileTabCommand { get; private set; } = null!;
        public ICommand CloseMobileDrawerCommand { get; private set; } = null!;
        public ICommand OpenMobileCurveEditorCommand { get; private set; } = null!;
        public ICommand CloseMobileCurveEditorCommand { get; private set; } = null!;
        public ICommand ToggleMobileOverflowCommand { get; private set; } = null!;
        public ICommand ToggleMobileHistogramCommand { get; private set; } = null!;
        public ICommand SwitchHealSubModeCommand { get; private set; } = null!;
        public ICommand ActivateEditorToolCommand { get; private set; } = null!;

        private void InitMobileTabCommands()
        {
            SelectMobileTabCommand = new RelayCommand<string>(tab =>
            {
                if (!string.IsNullOrWhiteSpace(tab))
                {
                    SelectMobileTab(tab);
                }
            });
            CloseMobileDrawerCommand = new RelayCommand(() =>
            {
                IsMobileCurveEditorOpen = false;
                IsMobileDrawerOpen = false;
                if (IsCropMode) IsCropMode = false;
                if (IsMaskMode) IsMaskMode = false;
                if (IsSpotMode) IsSpotMode = false;
                if (IsRedEyeMode) IsRedEyeMode = false;
            });
            OpenMobileCurveEditorCommand = new RelayCommand(() =>
            {
                if (!HasSelectedPhoto) return;
                IsMobileOverflowOpen = false;
                IsMobileCurveEditorOpen = true;
            });
            CloseMobileCurveEditorCommand = new RelayCommand(() =>
            {
                IsMobileCurveEditorOpen = false;
            });
            ToggleMobileOverflowCommand = new RelayCommand(() => IsMobileOverflowOpen = !IsMobileOverflowOpen);
            ToggleMobileHistogramCommand = new RelayCommand(() => IsMobileHistogramVisible = !IsMobileHistogramVisible);
            SwitchHealSubModeCommand = new RelayCommand<string>(mode =>
            {
                if (string.Equals(mode, "RedEye", StringComparison.OrdinalIgnoreCase))
                {
                    IsRedEyeMode = true;
                }
                else
                {
                    IsSpotMode = true;
                }
            });
            // No CanExecute here: it would be cached until a notification the
            // VM never raises, leaving the strip disabled after a photo loads.
            // The strip buttons carry their own IsEnabled bindings.
            ActivateEditorToolCommand = new RelayCommand<string>(ActivateEditorTool);
        }

        /// <summary>
        /// The right-sidebar tool strip: Edit returns to the main sliders,
        /// the four tools activate their mode (whose setter closes the other
        /// tool and opens its own card).
        /// </summary>
        public void ActivateEditorTool(string? tool)
        {
            switch (tool)
            {
                case "Edit":
                    ExitInteractiveToolModesForSliders();
                    break;
                case "Crop":
                    if (!HasSelectedPhoto) return;
                    IsCropMode = true;
                    break;
                case "Heal":
                    if (!CanUseRetouch) return;
                    IsSpotMode = true;
                    break;
                case "RedEye":
                    if (!CanUseRetouch || !SupportsRedEye) return;
                    IsRedEyeMode = true;
                    break;
                case "Mask":
                    if (!CanUseMasks) return;
                    IsMaskMode = true;
                    break;
            }
        }

        public void SelectMobileTab(string tab)
        {
            if (string.IsNullOrWhiteSpace(tab)) return;
            IsMobileOverflowOpen = false;
            IsMobileCurveEditorOpen = false;

            if (IsMobileDrawerOpen && string.Equals(ActiveMobileTab, tab, StringComparison.Ordinal))
            {
                IsMobileDrawerOpen = false;
                if (tab == "Crop" && IsCropMode) IsCropMode = false;
                if (tab == "Mask" && IsMaskMode) IsMaskMode = false;
                if (tab == "Heal" && (IsSpotMode || IsRedEyeMode))
                {
                    IsSpotMode = false;
                    IsRedEyeMode = false;
                }
                return;
            }

            ActiveMobileTab = tab;
            IsMobileDrawerOpen = true;

            switch (tab)
            {
                case "Film":
                    if (IsCropMode) IsCropMode = false;
                    if (IsMaskMode) IsMaskMode = false;
                    if (IsSpotMode) IsSpotMode = false;
                    if (IsRedEyeMode) IsRedEyeMode = false;
                    _expandedSections.Add(SectionKeys.FilmSimulation);
                    PersistAndRaiseSections();
                    break;
                case "Crop":
                    if (HasSelectedPhoto && !IsCropMode) IsCropMode = true;
                    break;
                case "Mask":
                    if (!Controls.MasksEnabled) return;
                    if (HasSelectedPhoto && !IsMaskMode) IsMaskMode = true;
                    break;
                case "Heal":
                    if (!Controls.RetouchEnabled) return;
                    if (HasSelectedPhoto && !IsSpotMode && !IsRedEyeMode) IsSpotMode = true;
                    break;
                case "Light":
                    ExitInteractiveToolModesForSliders();
                    _expandedSections.Add(SectionKeys.Tone);
                    _expandedSections.Add(SectionKeys.ToneCurve);
                    _expandedSections.Add(SectionKeys.RecipeToneEffects);
                    PersistAndRaiseSections();
                    break;
                case "Color":
                    ExitInteractiveToolModesForSliders();
                    _expandedSections.Add(SectionKeys.WhiteBalance);
                    _expandedSections.Add(SectionKeys.ColorEffects);
                    _expandedSections.Add(SectionKeys.HslMixer);
                    _expandedSections.Add(SectionKeys.PointColor);
                    _expandedSections.Add(SectionKeys.RecipeWhiteBalance);
                    PersistAndRaiseSections();
                    break;
                case "Effects":
                    ExitInteractiveToolModesForSliders();
                    _expandedSections.Add(SectionKeys.ColorEffects);
                    _expandedSections.Add(SectionKeys.RecipeToneEffects);
                    PersistAndRaiseSections();
                    break;
                case "Detail":
                    ExitInteractiveToolModesForSliders();
                    _expandedSections.Add(SectionKeys.Detail);
                    _expandedSections.Add(SectionKeys.RecipeToneEffects);
                    PersistAndRaiseSections();
                    break;
                case "Grading":
                    ExitInteractiveToolModesForSliders();
                    if (IsFilmRecipeMode) WorkMode = EditorWorkMode.FullEditor;
                    _expandedSections.Add(SectionKeys.ColorGrading);
                    _expandedSections.Add(SectionKeys.Calibration);
                    PersistAndRaiseSections();
                    break;
                case "Optics":
                    ExitInteractiveToolModesForSliders();
                    if (IsFilmRecipeMode) WorkMode = EditorWorkMode.FullEditor;
                    _expandedSections.Add(SectionKeys.LensCorrection);
                    _expandedSections.Add(SectionKeys.Transform);
                    PersistAndRaiseSections();
                    break;
            }
        }

        private void ExitInteractiveToolModesForSliders()
        {
            if (IsCropMode) IsCropMode = false;
            if (IsMaskMode) IsMaskMode = false;
            if (IsSpotMode) IsSpotMode = false;
            if (IsRedEyeMode) IsRedEyeMode = false;
        }

        internal void NotifyToolModeActivatedForMobile(string tab)
        {
            if (!IsMobileLayout) return;
            ActiveMobileTab = tab;
            IsMobileDrawerOpen = true;
        }

        /// <summary>
        /// The tool cards and the tool strip bind to computed visibility
        /// properties. Every tool-mode change must raise them: the setters
        /// used to notify only through the "other tool switched off" branch,
        /// so activating a tool from Edit never refreshed its card.
        /// </summary>
        internal void RaiseToolVisibilityProperties()
        {
            OnPropertyChanged(nameof(IsDesktopCropCardVisible));
            OnPropertyChanged(nameof(IsDesktopMaskCardVisible));
            OnPropertyChanged(nameof(IsDesktopSpotCardVisible));
            OnPropertyChanged(nameof(IsDesktopRedEyeCardVisible));
            OnPropertyChanged(nameof(IsHealSubModeBarVisible));
            OnPropertyChanged(nameof(IsFullEditorCropQuickVisible));
            OnPropertyChanged(nameof(IsEditToolActive));
        }

        private void RaiseMobileLayoutProperties()
        {
            OnPropertyChanged(nameof(IsDesktopLayout));
            OnPropertyChanged(nameof(IsInlineToneCurveVisible));
            OnPropertyChanged(nameof(IsDesktopHistogramVisible));
            OnPropertyChanged(nameof(IsInspectorContainerVisible));
            OnPropertyChanged(nameof(IsFilmstripBarVisible));
            OnPropertyChanged(nameof(ShowMobileFloatingHistogram));
            OnPropertyChanged(nameof(IsMobileTabFilm));
            OnPropertyChanged(nameof(IsMobileTabCrop));
            OnPropertyChanged(nameof(IsMobileTabLight));
            OnPropertyChanged(nameof(IsMobileTabColor));
            OnPropertyChanged(nameof(IsMobileTabEffects));
            OnPropertyChanged(nameof(IsMobileTabDetail));
            OnPropertyChanged(nameof(IsMobileTabGrading));
            OnPropertyChanged(nameof(IsMobileTabOptics));
            OnPropertyChanged(nameof(IsMobileTabMask));
            OnPropertyChanged(nameof(IsMobileTabHeal));
            OnPropertyChanged(nameof(IsFilmOrRecipesBlockVisible));
            OnPropertyChanged(nameof(IsFilmRecipesPanelVisible));
            OnPropertyChanged(nameof(IsEditorPresetsPanelVisible));
            OnPropertyChanged(nameof(HasActiveEditorPreset));
            RaiseToolVisibilityProperties();
            OnPropertyChanged(nameof(IsFullEditorWbVisible));
            OnPropertyChanged(nameof(IsFullEditorToneVisible));
            OnPropertyChanged(nameof(IsFullEditorToneCurveVisible));
            OnPropertyChanged(nameof(IsFullEditorColorEffectsVisible));
            OnPropertyChanged(nameof(IsFullEditorHslMixerVisible));
            OnPropertyChanged(nameof(IsFullEditorPointColorVisible));
            OnPropertyChanged(nameof(IsFullEditorGradingVisible));
            OnPropertyChanged(nameof(IsFullEditorCalibrationVisible));
            OnPropertyChanged(nameof(IsFullEditorDetailVisible));
            OnPropertyChanged(nameof(IsFullEditorCropQuickVisible));
            OnPropertyChanged(nameof(IsFullEditorLensBlurVisible));
            OnPropertyChanged(nameof(IsFullEditorLensCorrectionVisible));
            OnPropertyChanged(nameof(IsFullEditorTransformVisible));
            OnPropertyChanged(nameof(IsRecipeWbBlockVisible));
            OnPropertyChanged(nameof(IsRecipeToneBlockVisible));
        }
    }
}

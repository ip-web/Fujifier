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
using Fujify.Services;
using Keys = Fujify.ViewModels.PhotoEditorViewModel.SectionKeys;

namespace Fujify.ViewModels
{
    /// <summary>
    /// Narrow host contract the sections controller needs from
    /// <see cref="PhotoEditorViewModel"/>. It exposes only the editor state the
    /// accordion and mobile-layout logic reads or writes, so the controller can
    /// be reasoned about without dragging the whole editor view model along.
    /// </summary>
    public interface IEditorSectionsHost
    {
        ISettingsService? SettingsService { get; }
        EditorPhotoItem? SelectedPhoto { get; }
        bool HasPhotos { get; }
        bool HasSelectedPhoto { get; }
        bool IsDecoding { get; }
        EditorControlAvailability Controls { get; }
        bool CanUseRetouch { get; }
        bool CanUseMasks { get; }
        bool SupportsRedEye { get; }
        bool IsFullEditorMode { get; }
        bool IsFilmRecipeMode { get; }
        bool IsFilmBrowserExpanded { get; set; }
        EditorWorkMode WorkMode { get; set; }
        bool IsCropMode { get; set; }
        bool IsMaskMode { get; set; }
        bool IsSpotMode { get; set; }
        bool IsRedEyeMode { get; set; }
        void ScheduleDebouncedFullSettle(int delayMs);
        void NotifyActiveEditorPresetChanged();
    }

    /// <summary>
    /// Owns the editor's accordion/inspector section state and the Lightroom
    /// mobile layout, bottom tool tabs and their commands. The view model keeps
    /// thin forwarding members so existing AXAML bindings and tests keep
    /// working while this class owns the behavior.
    /// </summary>
    public sealed class EditorSectionsController : ViewModelBase
    {
        private readonly IEditorSectionsHost _host;

        public EditorSectionsController(IEditorSectionsHost host)
        {
            _host = host;
        }

        // The key vocabulary and the public width limits stay on the view model
        // (external code references PhotoEditorViewModel.SectionKeys and the
        // constants); these aliases keep the moved logic readable without
        // duplicating the values.
        private const double MinInspectorWidth = PhotoEditorViewModel.MinInspectorWidth;
        private const double MaxInspectorWidth = PhotoEditorViewModel.MaxInspectorWidth;
        private const double DefaultInspectorWidth = PhotoEditorViewModel.DefaultInspectorWidth;

        private static readonly IReadOnlyList<string> FullEditorAccordionKeys =
            EditorSectionRegistry.All
                .Where(d => d.Accordion == EditorAccordionGroup.FullEditor)
                .Select(d => d.Key)
                .ToList();

        private static readonly IReadOnlyList<string> RecipeAccordionKeys =
            EditorSectionRegistry.All
                .Where(d => d.Accordion == EditorAccordionGroup.Recipe)
                .Select(d => d.Key)
                .ToList();

        private readonly HashSet<string> _expandedSections = new(
            EditorSectionRegistry.All.Where(d => d.StartsExpanded).Select(d => d.Key),
            StringComparer.Ordinal);

        private bool _isRecipesSectionExpanded = true;
        public bool IsRecipesSectionExpanded
        {
            get => _isRecipesSectionExpanded;
            set
            {
                if (SetProperty(ref _isRecipesSectionExpanded, value))
                {
                    OnPropertyChanged(nameof(HasAnySectionExpanded));
                    OnPropertyChanged(nameof(FoldAllButtonLabel));
                }
            }
        }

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
                    if (_host.SettingsService != null)
                    {
                        _host.SettingsService.Settings.EditorInspectorWidth = clamped;
                        _host.SettingsService.Save();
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
                    if (_host.SettingsService != null)
                    {
                        _host.SettingsService.Settings.EditorFilmstripExpanded = value;
                        _host.SettingsService.Save();
                    }
                    OnPropertyChanged(nameof(IsFilmstripContentVisible));
                    OnPropertyChanged(nameof(FilmstripFoldGlyph));
                }
            }
        }

        public bool IsFilmstripContentVisible => _host.HasPhotos && IsFilmstripExpanded;
        public string FilmstripFoldGlyph => IsFilmstripExpanded ? "▾" : "▴";

        private bool _isSoloAccordionMode;
        public bool IsSoloAccordionMode
        {
            get => _isSoloAccordionMode;
            set
            {
                if (SetProperty(ref _isSoloAccordionMode, value) && _host.SettingsService != null)
                {
                    _host.SettingsService.Settings.EditorSoloAccordionMode = value;
                    _host.SettingsService.Save();
                }
            }
        }

        public bool IsFilmSimSectionExpanded
        {
            get => _expandedSections.Contains(Keys.FilmSimulation);
            set => SetSectionExpanded(Keys.FilmSimulation, value);
        }

        public bool IsRecipeWbSectionExpanded
        {
            get => _expandedSections.Contains(Keys.RecipeWhiteBalance);
            set => SetSectionExpanded(Keys.RecipeWhiteBalance, value);
        }

        public bool IsRecipeToneSectionExpanded
        {
            get => _expandedSections.Contains(Keys.RecipeToneEffects);
            set => SetSectionExpanded(Keys.RecipeToneEffects, value);
        }

        public bool IsWbSectionExpanded
        {
            get => _expandedSections.Contains(Keys.WhiteBalance);
            set => SetSectionExpanded(Keys.WhiteBalance, value);
        }

        public bool IsToneSectionExpanded
        {
            get => _expandedSections.Contains(Keys.Tone);
            set => SetSectionExpanded(Keys.Tone, value);
        }

        public bool IsColorEffectsSectionExpanded
        {
            get => _expandedSections.Contains(Keys.ColorEffects);
            set => SetSectionExpanded(Keys.ColorEffects, value);
        }

        public bool IsToneCurveSectionExpanded
        {
            get => _expandedSections.Contains(Keys.ToneCurve);
            set => SetSectionExpanded(Keys.ToneCurve, value);
        }

        public bool IsHslSectionExpanded
        {
            get => _expandedSections.Contains(Keys.HslMixer);
            set => SetSectionExpanded(Keys.HslMixer, value);
        }

        public bool IsPointColorSectionExpanded
        {
            get => _expandedSections.Contains(Keys.PointColor);
            set => SetSectionExpanded(Keys.PointColor, value);
        }

        public bool IsGradingSectionExpanded
        {
            get => _expandedSections.Contains(Keys.ColorGrading);
            set => SetSectionExpanded(Keys.ColorGrading, value);
        }

        public bool IsCalibrationSectionExpanded
        {
            get => _expandedSections.Contains(Keys.Calibration);
            set => SetSectionExpanded(Keys.Calibration, value);
        }

        public bool IsDetailSectionExpanded
        {
            get => _expandedSections.Contains(Keys.Detail);
            set => SetSectionExpanded(Keys.Detail, value);
        }

        public bool IsCropQuickSectionExpanded
        {
            get => _expandedSections.Contains(Keys.CropQuick);
            set => SetSectionExpanded(Keys.CropQuick, value);
        }

        public bool IsLensCorrectionSectionExpanded
        {
            get => _expandedSections.Contains(Keys.LensCorrection);
            set => SetSectionExpanded(Keys.LensCorrection, value);
        }

        public bool IsTransformSectionExpanded
        {
            get => _expandedSections.Contains(Keys.Transform);
            set => SetSectionExpanded(Keys.Transform, value);
        }

        public bool HasAnySectionExpanded =>
            FullEditorAccordionKeys.Any(k => _expandedSections.Contains(k)) ||
            RecipeAccordionKeys.Any(k => _expandedSections.Contains(k)) ||
            IsRecipesSectionExpanded;

        public string FoldAllButtonLabel => HasAnySectionExpanded ? "Fold All" : "Expand";

        public ICommand ToggleFilmstripCommand { get; private set; } = null!;
        public ICommand ToggleSectionCommand { get; private set; } = null!;
        public ICommand ToggleFoldAllSectionsCommand { get; private set; } = null!;

        public void InitSectionCommands()
        {
            if (_host.SettingsService != null)
            {
                var s = _host.SettingsService.Settings;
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
                    foreach (var k in RecipeAccordionKeys) _expandedSections.Add(k);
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
                    if (!string.Equals(key, Keys.FilmSimulation, StringComparison.Ordinal))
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
            if (_host.SettingsService != null)
            {
                var s = _host.SettingsService.Settings;
                s.HasSavedEditorSections = true;
                s.EditorExpandedSections = _expandedSections.ToList();
                _host.SettingsService.Save();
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
                    else
                    {
                        NormalizeActiveMobileTab();
                        EnsureFilmBrowserExpanded();
                    }
                    RaiseMobileLayoutProperties();
                }
            }
        }

        public bool IsDesktopLayout => !IsMobileLayout;
        public bool IsDesktopHistogramVisible => IsDesktopLayout && _host.IsFullEditorMode;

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

        private string _activeMobileTab = EditorMobileTabs.Film;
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
                    if (value && _host.SelectedPhoto != null && !_host.IsDecoding)
                    {
                        _host.ScheduleDebouncedFullSettle(10);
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
        public bool IsFilmstripBarVisible => _host.HasPhotos && !(IsMobileLayout && (IsMobileDrawerOpen || IsMobileCurveEditorOpen));
        public bool ShowMobileFloatingHistogram => IsMobileLayout && _host.HasSelectedPhoto && IsMobileHistogramVisible;

        public bool IsMobileTabFilm => IsMobileTabActive(EditorMobileTabs.Film);
        public bool IsMobileTabCrop => IsMobileTabActive(EditorMobileTabs.Crop);
        public bool IsMobileTabLight => IsMobileTabActive(EditorMobileTabs.Light);
        public bool IsMobileTabColor => IsMobileTabActive(EditorMobileTabs.Color);
        public bool IsMobileTabEffects => IsMobileTabActive(EditorMobileTabs.Effects);
        public bool IsMobileTabDetail => IsMobileTabActive(EditorMobileTabs.Detail);
        public bool IsMobileTabGrading => IsMobileTabActive(EditorMobileTabs.Grading);
        public bool IsMobileTabOptics => IsMobileTabActive(EditorMobileTabs.Optics);
        public bool IsMobileTabMask => IsMobileTabActive(EditorMobileTabs.Mask);
        public bool IsMobileTabHeal => IsMobileTabActive(EditorMobileTabs.Heal);

        private bool IsMobileTabActive(string tab) =>
            IsMobileDrawerOpen && string.Equals(ActiveMobileTab, tab, StringComparison.Ordinal);

        // Effects and Detail are the only tabs whose availability changes with
        // the mode, so they are the only rail buttons with an IsVisible binding.
        public bool IsMobileTabEffectsAvailable =>
            EditorMobileTabs.IsAvailable(EditorMobileTabs.Effects, CurrentMode);
        public bool IsMobileTabDetailAvailable =>
            EditorMobileTabs.IsAvailable(EditorMobileTabs.Detail, CurrentMode);

        public bool IsFilmOrRecipesBlockVisible => IsSectionVisible(EditorSectionRegistry.FilmSimulation);
        public bool IsFilmRecipesPanelVisible => IsSectionVisible(EditorSectionRegistry.SavedRecipes);
        public bool IsEditorPresetsPanelVisible => IsSectionVisible(EditorSectionRegistry.SavedPresets);
        public bool IsDesktopCropCardVisible => _host.IsCropMode && (!IsMobileLayout || ActiveMobileTab == EditorMobileTabs.Crop);
        public bool IsDesktopMaskCardVisible => _host.IsMaskMode && (!IsMobileLayout || ActiveMobileTab == EditorMobileTabs.Mask);
        public bool IsDesktopSpotCardVisible => _host.IsSpotMode && (!IsMobileLayout || ActiveMobileTab == EditorMobileTabs.Heal);
        public bool IsDesktopRedEyeCardVisible => _host.IsRedEyeMode && (!IsMobileLayout || ActiveMobileTab == EditorMobileTabs.Heal);
        public bool IsHealSubModeBarVisible => IsMobileLayout && ActiveMobileTab == EditorMobileTabs.Heal;
        public bool IsEditToolActive => !_host.IsCropMode && !_host.IsSpotMode && !_host.IsRedEyeMode && !_host.IsMaskMode;

        public bool IsFullEditorWbVisible => IsSectionVisible(EditorSectionRegistry.WhiteBalance);
        public bool IsFullEditorToneVisible => IsSectionVisible(EditorSectionRegistry.Tone);
        public bool IsFullEditorToneCurveVisible => IsSectionVisible(EditorSectionRegistry.ToneCurve);
        public bool IsFullEditorColorEffectsVisible => IsSectionVisible(EditorSectionRegistry.ColorEffects);
        public bool IsFullEditorHslMixerVisible => IsSectionVisible(EditorSectionRegistry.HslMixer);
        public bool IsFullEditorPointColorVisible => IsSectionVisible(EditorSectionRegistry.PointColor);
        public bool IsFullEditorGradingVisible => IsSectionVisible(EditorSectionRegistry.ColorGrading);
        public bool IsFullEditorCalibrationVisible => IsSectionVisible(EditorSectionRegistry.Calibration);
        public bool IsFullEditorDetailVisible => IsSectionVisible(EditorSectionRegistry.Detail);
        public bool IsFullEditorCropQuickVisible =>
            !_host.IsCropMode && IsSectionVisible(EditorSectionRegistry.CropQuick);
        public bool IsFullEditorLensCorrectionVisible => IsSectionVisible(EditorSectionRegistry.LensCorrection);
        public bool IsFullEditorTransformVisible => IsSectionVisible(EditorSectionRegistry.Transform);
        public bool IsRecipeWbBlockVisible => IsSectionVisible(EditorSectionRegistry.RecipeWhiteBalance);
        public bool IsRecipeToneBlockVisible => IsSectionVisible(EditorSectionRegistry.RecipeToneEffects);

        /// <summary>
        /// The compact Film combo and the thumbnail browser select the same
        /// films. On mobile in recipe mode only the browser is shown (it is
        /// expanded when that context opens), so the Film tab has one picker.
        /// </summary>
        public bool IsFilmComboVisible => !(IsMobileLayout && _host.IsFilmRecipeMode);

        private EditorWorkMode CurrentMode =>
            _host.IsFilmRecipeMode ? EditorWorkMode.FilmRecipe : EditorWorkMode.FullEditor;

        private bool IsSectionVisible(string key) =>
            EditorSectionRegistry.IsSectionVisible(key, CurrentMode, IsMobileLayout, ActiveMobileTab);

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
                if (_host.IsCropMode) _host.IsCropMode = false;
                if (_host.IsMaskMode) _host.IsMaskMode = false;
                if (_host.IsSpotMode) _host.IsSpotMode = false;
                if (_host.IsRedEyeMode) _host.IsRedEyeMode = false;
            });
            OpenMobileCurveEditorCommand = new RelayCommand(() =>
            {
                if (!_host.HasSelectedPhoto) return;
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
                    _host.IsRedEyeMode = true;
                }
                else
                {
                    _host.IsSpotMode = true;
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
                case EditorToolKeys.Edit:
                    ExitInteractiveToolModesForSliders();
                    break;
                case EditorToolKeys.Crop:
                    if (!_host.HasSelectedPhoto) return;
                    _host.IsCropMode = true;
                    break;
                case EditorToolKeys.Heal:
                    if (!_host.CanUseRetouch) return;
                    _host.IsSpotMode = true;
                    break;
                case EditorToolKeys.RedEye:
                    if (!_host.CanUseRetouch || !_host.SupportsRedEye) return;
                    _host.IsRedEyeMode = true;
                    break;
                case EditorToolKeys.Mask:
                    if (!_host.CanUseMasks) return;
                    _host.IsMaskMode = true;
                    break;
            }
        }

        public void SelectMobileTab(string tab)
        {
            if (string.IsNullOrWhiteSpace(tab)) return;
            if (!EditorMobileTabs.IsAvailable(tab, CurrentMode)) return;
            IsMobileOverflowOpen = false;
            IsMobileCurveEditorOpen = false;

            if (IsMobileDrawerOpen && string.Equals(ActiveMobileTab, tab, StringComparison.Ordinal))
            {
                IsMobileDrawerOpen = false;
                if (tab == EditorMobileTabs.Crop && _host.IsCropMode) _host.IsCropMode = false;
                if (tab == EditorMobileTabs.Mask && _host.IsMaskMode) _host.IsMaskMode = false;
                if (tab == EditorMobileTabs.Heal && (_host.IsSpotMode || _host.IsRedEyeMode))
                {
                    _host.IsSpotMode = false;
                    _host.IsRedEyeMode = false;
                }
                return;
            }

            ActiveMobileTab = tab;
            IsMobileDrawerOpen = true;

            switch (tab)
            {
                case EditorMobileTabs.Film:
                    if (_host.IsCropMode) _host.IsCropMode = false;
                    if (_host.IsMaskMode) _host.IsMaskMode = false;
                    if (_host.IsSpotMode) _host.IsSpotMode = false;
                    if (_host.IsRedEyeMode) _host.IsRedEyeMode = false;
                    _expandedSections.Add(Keys.FilmSimulation);
                    PersistAndRaiseSections();
                    break;
                case EditorMobileTabs.Crop:
                    if (_host.HasSelectedPhoto && !_host.IsCropMode) _host.IsCropMode = true;
                    break;
                case EditorMobileTabs.Mask:
                    if (!_host.Controls.MasksEnabled) return;
                    if (_host.HasSelectedPhoto && !_host.IsMaskMode) _host.IsMaskMode = true;
                    break;
                case EditorMobileTabs.Heal:
                    if (!_host.Controls.RetouchEnabled) return;
                    if (_host.HasSelectedPhoto && !_host.IsSpotMode && !_host.IsRedEyeMode) _host.IsSpotMode = true;
                    break;
                case EditorMobileTabs.Light:
                    ExitInteractiveToolModesForSliders();
                    _expandedSections.Add(Keys.Tone);
                    _expandedSections.Add(Keys.ToneCurve);
                    _expandedSections.Add(Keys.RecipeToneEffects);
                    PersistAndRaiseSections();
                    break;
                case EditorMobileTabs.Color:
                    ExitInteractiveToolModesForSliders();
                    _expandedSections.Add(Keys.WhiteBalance);
                    _expandedSections.Add(Keys.ColorEffects);
                    _expandedSections.Add(Keys.HslMixer);
                    _expandedSections.Add(Keys.PointColor);
                    _expandedSections.Add(Keys.RecipeWhiteBalance);
                    PersistAndRaiseSections();
                    break;
                case EditorMobileTabs.Effects:
                    ExitInteractiveToolModesForSliders();
                    _expandedSections.Add(Keys.ColorEffects);
                    _expandedSections.Add(Keys.RecipeToneEffects);
                    PersistAndRaiseSections();
                    break;
                case EditorMobileTabs.Detail:
                    ExitInteractiveToolModesForSliders();
                    _expandedSections.Add(Keys.Detail);
                    _expandedSections.Add(Keys.RecipeToneEffects);
                    PersistAndRaiseSections();
                    break;
                case EditorMobileTabs.Grading:
                    ExitInteractiveToolModesForSliders();
                    if (_host.IsFilmRecipeMode) _host.WorkMode = EditorWorkMode.FullEditor;
                    _expandedSections.Add(Keys.ColorGrading);
                    _expandedSections.Add(Keys.Calibration);
                    PersistAndRaiseSections();
                    break;
                case EditorMobileTabs.Optics:
                    ExitInteractiveToolModesForSliders();
                    if (_host.IsFilmRecipeMode) _host.WorkMode = EditorWorkMode.FullEditor;
                    _expandedSections.Add(Keys.LensCorrection);
                    _expandedSections.Add(Keys.Transform);
                    PersistAndRaiseSections();
                    break;
            }
        }

        /// <summary>
        /// Keeps the active tab inside the current mode's rail and, on mobile
        /// in recipe mode, opens the film browser so hiding the compact combo
        /// never hides the only film picker.
        /// </summary>
        internal void OnEditorModeChanged()
        {
            NormalizeActiveMobileTab();
            EnsureFilmBrowserExpanded();
            RaiseMobileLayoutProperties();
        }

        internal void NormalizeActiveMobileTab()
        {
            if (EditorMobileTabs.IsAvailable(ActiveMobileTab, CurrentMode)) return;
            ActiveMobileTab = ActiveMobileTab is EditorMobileTabs.Effects or EditorMobileTabs.Detail
                ? EditorMobileTabs.Light
                : EditorMobileTabs.Film;
        }

        private void EnsureFilmBrowserExpanded()
        {
            if (IsMobileLayout && _host.IsFilmRecipeMode && !_host.IsFilmBrowserExpanded)
            {
                _host.IsFilmBrowserExpanded = true;
            }
        }

        private void ExitInteractiveToolModesForSliders()
        {
            if (_host.IsCropMode) _host.IsCropMode = false;
            if (_host.IsMaskMode) _host.IsMaskMode = false;
            if (_host.IsSpotMode) _host.IsSpotMode = false;
            if (_host.IsRedEyeMode) _host.IsRedEyeMode = false;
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

        internal void RaiseMobileLayoutProperties()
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
            OnPropertyChanged(nameof(IsMobileTabEffectsAvailable));
            OnPropertyChanged(nameof(IsMobileTabDetailAvailable));
            OnPropertyChanged(nameof(IsFilmOrRecipesBlockVisible));
            OnPropertyChanged(nameof(IsFilmRecipesPanelVisible));
            OnPropertyChanged(nameof(IsEditorPresetsPanelVisible));
            OnPropertyChanged(nameof(IsFilmComboVisible));
            _host.NotifyActiveEditorPresetChanged();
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
            OnPropertyChanged(nameof(IsFullEditorLensCorrectionVisible));
            OnPropertyChanged(nameof(IsFullEditorTransformVisible));
            OnPropertyChanged(nameof(IsRecipeWbBlockVisible));
            OnPropertyChanged(nameof(IsRecipeToneBlockVisible));
        }
    }
}

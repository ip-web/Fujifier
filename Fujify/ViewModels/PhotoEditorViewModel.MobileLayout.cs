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

using System.Windows.Input;

namespace Fujify.ViewModels
{
    /// <summary>
    /// Thin forwarding surface for the mobile layout owned by
    /// <see cref="EditorSectionsController"/>. The members stay on the view
    /// model so compiled AXAML bindings, the view code-behind and tests keep
    /// their names.
    /// </summary>
    public sealed partial class PhotoEditorViewModel
    {
        public bool IsMobileLayout
        {
            get => _sections.IsMobileLayout;
            set => _sections.IsMobileLayout = value;
        }

        public bool IsDesktopLayout => _sections.IsDesktopLayout;
        public bool IsDesktopHistogramVisible => _sections.IsDesktopHistogramVisible;

        public bool IsMobileDrawerOpen
        {
            get => _sections.IsMobileDrawerOpen;
            set => _sections.IsMobileDrawerOpen = value;
        }

        public string ActiveMobileTab
        {
            get => _sections.ActiveMobileTab;
            set => _sections.ActiveMobileTab = value;
        }

        public bool IsMobileOverflowOpen
        {
            get => _sections.IsMobileOverflowOpen;
            set => _sections.IsMobileOverflowOpen = value;
        }

        public bool IsMobileHistogramVisible
        {
            get => _sections.IsMobileHistogramVisible;
            set => _sections.IsMobileHistogramVisible = value;
        }

        public bool IsMobileCurveEditorOpen
        {
            get => _sections.IsMobileCurveEditorOpen;
            set => _sections.IsMobileCurveEditorOpen = value;
        }

        public bool IsInlineToneCurveVisible => _sections.IsInlineToneCurveVisible;
        public bool IsInspectorContainerVisible => _sections.IsInspectorContainerVisible;
        public bool IsFilmstripBarVisible => _sections.IsFilmstripBarVisible;
        public bool ShowMobileFloatingHistogram => _sections.ShowMobileFloatingHistogram;

        public bool IsMobileTabFilm => _sections.IsMobileTabFilm;
        public bool IsMobileTabCrop => _sections.IsMobileTabCrop;
        public bool IsMobileTabLight => _sections.IsMobileTabLight;
        public bool IsMobileTabColor => _sections.IsMobileTabColor;
        public bool IsMobileTabEffects => _sections.IsMobileTabEffects;
        public bool IsMobileTabDetail => _sections.IsMobileTabDetail;
        public bool IsMobileTabGrading => _sections.IsMobileTabGrading;
        public bool IsMobileTabOptics => _sections.IsMobileTabOptics;
        public bool IsMobileTabMask => _sections.IsMobileTabMask;
        public bool IsMobileTabHeal => _sections.IsMobileTabHeal;

        public bool IsMobileTabEffectsAvailable => _sections.IsMobileTabEffectsAvailable;
        public bool IsMobileTabDetailAvailable => _sections.IsMobileTabDetailAvailable;

        public bool IsFilmOrRecipesBlockVisible => _sections.IsFilmOrRecipesBlockVisible;
        public bool IsFilmRecipesPanelVisible => _sections.IsFilmRecipesPanelVisible;
        public bool IsEditorPresetsPanelVisible => _sections.IsEditorPresetsPanelVisible;
        public bool IsFilmComboVisible => _sections.IsFilmComboVisible;
        public bool IsDesktopCropCardVisible => _sections.IsDesktopCropCardVisible;
        public bool IsDesktopMaskCardVisible => _sections.IsDesktopMaskCardVisible;
        public bool IsDesktopSpotCardVisible => _sections.IsDesktopSpotCardVisible;
        public bool IsDesktopRedEyeCardVisible => _sections.IsDesktopRedEyeCardVisible;
        public bool IsHealSubModeBarVisible => _sections.IsHealSubModeBarVisible;
        public bool IsEditToolActive => _sections.IsEditToolActive;

        public bool IsFullEditorWbVisible => _sections.IsFullEditorWbVisible;
        public bool IsFullEditorToneVisible => _sections.IsFullEditorToneVisible;
        public bool IsFullEditorToneCurveVisible => _sections.IsFullEditorToneCurveVisible;
        public bool IsFullEditorColorEffectsVisible => _sections.IsFullEditorColorEffectsVisible;
        public bool IsFullEditorHslMixerVisible => _sections.IsFullEditorHslMixerVisible;
        public bool IsFullEditorPointColorVisible => _sections.IsFullEditorPointColorVisible;
        public bool IsFullEditorGradingVisible => _sections.IsFullEditorGradingVisible;
        public bool IsFullEditorCalibrationVisible => _sections.IsFullEditorCalibrationVisible;
        public bool IsFullEditorDetailVisible => _sections.IsFullEditorDetailVisible;
        public bool IsFullEditorCropQuickVisible => _sections.IsFullEditorCropQuickVisible;
        public bool IsFullEditorLensCorrectionVisible => _sections.IsFullEditorLensCorrectionVisible;
        public bool IsFullEditorTransformVisible => _sections.IsFullEditorTransformVisible;
        public bool IsRecipeWbBlockVisible => _sections.IsRecipeWbBlockVisible;
        public bool IsRecipeToneBlockVisible => _sections.IsRecipeToneBlockVisible;

        public ICommand SelectMobileTabCommand => _sections.SelectMobileTabCommand;
        public ICommand CloseMobileDrawerCommand => _sections.CloseMobileDrawerCommand;
        public ICommand OpenMobileCurveEditorCommand => _sections.OpenMobileCurveEditorCommand;
        public ICommand CloseMobileCurveEditorCommand => _sections.CloseMobileCurveEditorCommand;
        public ICommand ToggleMobileOverflowCommand => _sections.ToggleMobileOverflowCommand;
        public ICommand ToggleMobileHistogramCommand => _sections.ToggleMobileHistogramCommand;
        public ICommand SwitchHealSubModeCommand => _sections.SwitchHealSubModeCommand;
        public ICommand ActivateEditorToolCommand => _sections.ActivateEditorToolCommand;

        public void ActivateEditorTool(string? tool) => _sections.ActivateEditorTool(tool);

        public void SelectMobileTab(string tab) => _sections.SelectMobileTab(tab);

        internal void NotifyToolModeActivatedForMobile(string tab) => _sections.NotifyToolModeActivatedForMobile(tab);

        internal void RaiseToolVisibilityProperties() => _sections.RaiseToolVisibilityProperties();

        private void RaiseMobileLayoutProperties() => _sections.RaiseMobileLayoutProperties();
    }
}

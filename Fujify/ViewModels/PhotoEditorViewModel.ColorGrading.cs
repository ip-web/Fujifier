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
using Fujify.Services.PhotoEditor;

namespace Fujify.ViewModels
{
    public enum ColorGradingTab
    {
        ThreeWay,
        Shadows,
        Midtones,
        Highlights,
        Global
    }

    public sealed partial class PhotoEditorViewModel
    {
        // ---- 3-Way + Global Color Grading Wheels ----

        private ColorGradingTab _activeGradingTab = ColorGradingTab.ThreeWay;
        public ColorGradingTab ActiveGradingTab
        {
            get => _activeGradingTab;
            set
            {
                if (SetProperty(ref _activeGradingTab, value))
                {
                    OnPropertyChanged(nameof(IsGradingThreeWay));
                    OnPropertyChanged(nameof(IsGradingShadows));
                    OnPropertyChanged(nameof(IsGradingMidtones));
                    OnPropertyChanged(nameof(IsGradingHighlights));
                    OnPropertyChanged(nameof(IsGradingGlobal));
                    OnPropertyChanged(nameof(IsGradingSingleWheel));
                    OnPropertyChanged(nameof(SingleGradingWheelHue));
                    OnPropertyChanged(nameof(SingleGradingWheelSat));
                    OnPropertyChanged(nameof(SingleGradingWheelLum));
                }
            }
        }
        public bool IsGradingThreeWay => ActiveGradingTab == ColorGradingTab.ThreeWay;
        public bool IsGradingShadows => ActiveGradingTab == ColorGradingTab.Shadows;
        public bool IsGradingMidtones => ActiveGradingTab == ColorGradingTab.Midtones;
        public bool IsGradingHighlights => ActiveGradingTab == ColorGradingTab.Highlights;
        public bool IsGradingGlobal => ActiveGradingTab == ColorGradingTab.Global;
        public bool IsGradingSingleWheel => ActiveGradingTab != ColorGradingTab.ThreeWay;

        public float ShadowsWheelHue
        {
            get => CurrentEdit.ColorGrading.Shadows.Hue;
            set => UpdateWheel(w => w with { Hue = WrapHueDeg(value) }, (g, w) => g.Shadows = w, g => g.Shadows, nameof(ShadowsWheelHue));
        }
        public float ShadowsWheelSat
        {
            get => CurrentEdit.ColorGrading.Shadows.Saturation;
            set => UpdateWheel(w => w with { Saturation = Math.Clamp(value, 0f, 100f) }, (g, w) => g.Shadows = w, g => g.Shadows, nameof(ShadowsWheelSat));
        }
        public float ShadowsWheelLum
        {
            get => CurrentEdit.ColorGrading.Shadows.Luminance;
            set => UpdateWheel(w => w with { Luminance = Math.Clamp(value, -100f, 100f) }, (g, w) => g.Shadows = w, g => g.Shadows, nameof(ShadowsWheelLum));
        }

        public float MidtonesWheelHue
        {
            get => CurrentEdit.ColorGrading.Midtones.Hue;
            set => UpdateWheel(w => w with { Hue = WrapHueDeg(value) }, (g, w) => g.Midtones = w, g => g.Midtones, nameof(MidtonesWheelHue));
        }
        public float MidtonesWheelSat
        {
            get => CurrentEdit.ColorGrading.Midtones.Saturation;
            set => UpdateWheel(w => w with { Saturation = Math.Clamp(value, 0f, 100f) }, (g, w) => g.Midtones = w, g => g.Midtones, nameof(MidtonesWheelSat));
        }
        public float MidtonesWheelLum
        {
            get => CurrentEdit.ColorGrading.Midtones.Luminance;
            set => UpdateWheel(w => w with { Luminance = Math.Clamp(value, -100f, 100f) }, (g, w) => g.Midtones = w, g => g.Midtones, nameof(MidtonesWheelLum));
        }

        public float HighlightsWheelHue
        {
            get => CurrentEdit.ColorGrading.Highlights.Hue;
            set => UpdateWheel(w => w with { Hue = WrapHueDeg(value) }, (g, w) => g.Highlights = w, g => g.Highlights, nameof(HighlightsWheelHue));
        }
        public float HighlightsWheelSat
        {
            get => CurrentEdit.ColorGrading.Highlights.Saturation;
            set => UpdateWheel(w => w with { Saturation = Math.Clamp(value, 0f, 100f) }, (g, w) => g.Highlights = w, g => g.Highlights, nameof(HighlightsWheelSat));
        }
        public float HighlightsWheelLum
        {
            get => CurrentEdit.ColorGrading.Highlights.Luminance;
            set => UpdateWheel(w => w with { Luminance = Math.Clamp(value, -100f, 100f) }, (g, w) => g.Highlights = w, g => g.Highlights, nameof(HighlightsWheelLum));
        }

        public float GlobalWheelHue
        {
            get => CurrentEdit.ColorGrading.Global.Hue;
            set => UpdateWheel(w => w with { Hue = WrapHueDeg(value) }, (g, w) => g.Global = w, g => g.Global, nameof(GlobalWheelHue));
        }
        public float GlobalWheelSat
        {
            get => CurrentEdit.ColorGrading.Global.Saturation;
            set => UpdateWheel(w => w with { Saturation = Math.Clamp(value, 0f, 100f) }, (g, w) => g.Global = w, g => g.Global, nameof(GlobalWheelSat));
        }
        public float GlobalWheelLum
        {
            get => CurrentEdit.ColorGrading.Global.Luminance;
            set => UpdateWheel(w => w with { Luminance = Math.Clamp(value, -100f, 100f) }, (g, w) => g.Global = w, g => g.Global, nameof(GlobalWheelLum));
        }

        public float SingleGradingWheelHue
        {
            get => ActiveGradingTab switch
            {
                ColorGradingTab.Shadows => ShadowsWheelHue,
                ColorGradingTab.Midtones => MidtonesWheelHue,
                ColorGradingTab.Highlights => HighlightsWheelHue,
                _ => GlobalWheelHue
            };
            set
            {
                switch (ActiveGradingTab)
                {
                    case ColorGradingTab.Shadows: ShadowsWheelHue = value; break;
                    case ColorGradingTab.Midtones: MidtonesWheelHue = value; break;
                    case ColorGradingTab.Highlights: HighlightsWheelHue = value; break;
                    case ColorGradingTab.Global: GlobalWheelHue = value; break;
                }
            }
        }

        public float SingleGradingWheelSat
        {
            get => ActiveGradingTab switch
            {
                ColorGradingTab.Shadows => ShadowsWheelSat,
                ColorGradingTab.Midtones => MidtonesWheelSat,
                ColorGradingTab.Highlights => HighlightsWheelSat,
                _ => GlobalWheelSat
            };
            set
            {
                switch (ActiveGradingTab)
                {
                    case ColorGradingTab.Shadows: ShadowsWheelSat = value; break;
                    case ColorGradingTab.Midtones: MidtonesWheelSat = value; break;
                    case ColorGradingTab.Highlights: HighlightsWheelSat = value; break;
                    case ColorGradingTab.Global: GlobalWheelSat = value; break;
                }
            }
        }

        public float SingleGradingWheelLum
        {
            get => ActiveGradingTab switch
            {
                ColorGradingTab.Shadows => ShadowsWheelLum,
                ColorGradingTab.Midtones => MidtonesWheelLum,
                ColorGradingTab.Highlights => HighlightsWheelLum,
                _ => GlobalWheelLum
            };
            set
            {
                switch (ActiveGradingTab)
                {
                    case ColorGradingTab.Shadows: ShadowsWheelLum = value; break;
                    case ColorGradingTab.Midtones: MidtonesWheelLum = value; break;
                    case ColorGradingTab.Highlights: HighlightsWheelLum = value; break;
                    case ColorGradingTab.Global: GlobalWheelLum = value; break;
                }
            }
        }

        public float GradingBlending
        {
            get => CurrentEdit.ColorGrading.Blending;
            set => UpdateEditParam(p => p.ColorGrading.Blending = Math.Clamp(value, 0f, 100f), nameof(GradingBlending));
        }

        public float GradingBalance
        {
            get => CurrentEdit.ColorGrading.Balance;
            set => UpdateEditParam(p => p.ColorGrading.Balance = Math.Clamp(value, -100f, 100f), nameof(GradingBalance));
        }

        private static float WrapHueDeg(float h)
        {
            float m = h % 360f;
            return m < 0f ? m + 360f : m;
        }

        private void UpdateWheel(
            Func<GradingWheel, GradingWheel> transform,
            Action<ColorGradingSettings, GradingWheel> writeBack,
            Func<ColorGradingSettings, GradingWheel> read,
            string propName)
        {
            UpdateEditParam(p => writeBack(p.ColorGrading, transform(read(p.ColorGrading))), propName);
            OnPropertyChanged(nameof(SingleGradingWheelHue));
            OnPropertyChanged(nameof(SingleGradingWheelSat));
            OnPropertyChanged(nameof(SingleGradingWheelLum));
        }

        private void ExecuteResetGrading()
        {
            if (SelectedPhoto == null) return;
            RecordUndoBeforeMutation(nameof(ExecuteResetGrading), discrete: true);
            CurrentEdit.ColorGrading.Reset();
            RaiseGradingBindings();
            ScheduleRender(immediate: false, skipDebounce: true);
        }

        private void RaiseGradingBindings()
        {
            OnPropertyChanged(nameof(ShadowsWheelHue));
            OnPropertyChanged(nameof(ShadowsWheelSat));
            OnPropertyChanged(nameof(ShadowsWheelLum));
            OnPropertyChanged(nameof(MidtonesWheelHue));
            OnPropertyChanged(nameof(MidtonesWheelSat));
            OnPropertyChanged(nameof(MidtonesWheelLum));
            OnPropertyChanged(nameof(HighlightsWheelHue));
            OnPropertyChanged(nameof(HighlightsWheelSat));
            OnPropertyChanged(nameof(HighlightsWheelLum));
            OnPropertyChanged(nameof(GlobalWheelHue));
            OnPropertyChanged(nameof(GlobalWheelSat));
            OnPropertyChanged(nameof(GlobalWheelLum));
            OnPropertyChanged(nameof(SingleGradingWheelHue));
            OnPropertyChanged(nameof(SingleGradingWheelSat));
            OnPropertyChanged(nameof(SingleGradingWheelLum));
            OnPropertyChanged(nameof(GradingBlending));
            OnPropertyChanged(nameof(GradingBalance));
        }
    }
}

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

namespace Fujify.ViewModels
{
    public enum HslMixerChannel
    {
        Hue,
        Saturation,
        Luminance
    }

    public sealed partial class PhotoEditorViewModel
    {
        // ---- 8-Band HSL Color Mixer ----

        private HslMixerChannel _activeMixerChannel = HslMixerChannel.Saturation;
        public HslMixerChannel ActiveMixerChannel
        {
            get => _activeMixerChannel;
            set
            {
                if (SetProperty(ref _activeMixerChannel, value))
                {
                    RaiseMixerBandBindings();
                    OnPropertyChanged(nameof(IsMixerHue));
                    OnPropertyChanged(nameof(IsMixerSat));
                    OnPropertyChanged(nameof(IsMixerLum));
                }
            }
        }
        public bool IsMixerHue => ActiveMixerChannel == HslMixerChannel.Hue;
        public bool IsMixerSat => ActiveMixerChannel == HslMixerChannel.Saturation;
        public bool IsMixerLum => ActiveMixerChannel == HslMixerChannel.Luminance;

        private float GetMixerBandValue(int idx)
        {
            var band = CurrentEdit.ColorMixer.GetBand(idx);
            return ActiveMixerChannel switch
            {
                HslMixerChannel.Hue => band.Hue,
                HslMixerChannel.Saturation => band.Saturation,
                _ => band.Luminance
            };
        }

        private void SetMixerBandValue(int idx, float val, string propName)
        {
            float clamped = Math.Clamp(val, -100f, 100f);
            UpdateEditParam(p =>
            {
                var band = p.ColorMixer.GetBand(idx);
                band = ActiveMixerChannel switch
                {
                    HslMixerChannel.Hue => band with { Hue = clamped },
                    HslMixerChannel.Saturation => band with { Saturation = clamped },
                    _ => band with { Luminance = clamped }
                };
                p.ColorMixer.SetBand(idx, band);
            }, propName);
        }

        public float MixerRed { get => GetMixerBandValue(0); set => SetMixerBandValue(0, value, nameof(MixerRed)); }
        public float MixerOrange { get => GetMixerBandValue(1); set => SetMixerBandValue(1, value, nameof(MixerOrange)); }
        public float MixerYellow { get => GetMixerBandValue(2); set => SetMixerBandValue(2, value, nameof(MixerYellow)); }
        public float MixerGreen { get => GetMixerBandValue(3); set => SetMixerBandValue(3, value, nameof(MixerGreen)); }
        public float MixerAqua { get => GetMixerBandValue(4); set => SetMixerBandValue(4, value, nameof(MixerAqua)); }
        public float MixerBlue { get => GetMixerBandValue(5); set => SetMixerBandValue(5, value, nameof(MixerBlue)); }
        public float MixerPurple { get => GetMixerBandValue(6); set => SetMixerBandValue(6, value, nameof(MixerPurple)); }
        public float MixerMagenta { get => GetMixerBandValue(7); set => SetMixerBandValue(7, value, nameof(MixerMagenta)); }

        private void ExecuteResetMixer()
        {
            if (SelectedPhoto == null) return;
            RecordUndoBeforeMutation(nameof(ExecuteResetMixer), discrete: true);
            CurrentEdit.ColorMixer.Reset();
            RaiseMixerBandBindings();
            ScheduleRender(immediate: false, skipDebounce: true);
        }

        private void RaiseMixerBandBindings()
        {
            OnPropertyChanged(nameof(MixerRed));
            OnPropertyChanged(nameof(MixerOrange));
            OnPropertyChanged(nameof(MixerYellow));
            OnPropertyChanged(nameof(MixerGreen));
            OnPropertyChanged(nameof(MixerAqua));
            OnPropertyChanged(nameof(MixerBlue));
            OnPropertyChanged(nameof(MixerPurple));
            OnPropertyChanged(nameof(MixerMagenta));
        }
    }
}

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
using System.Linq;
using System.Runtime.InteropServices;
using CommunityToolkit.Mvvm.ComponentModel;
using Fujify.Services.PhotoEditor;

namespace Fujify.ViewModels
{
    public sealed class PointColorSwatchViewModel : ObservableObject
    {
        public PointColorTarget Model { get; }
        public string Id => Model.Id;
        public string SwatchHex => Model.SwatchHex;

        private bool _isSelected;
        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }

        public PointColorSwatchViewModel(PointColorTarget model)
        {
            Model = model;
        }
    }

    public sealed partial class PhotoEditorViewModel
    {
        // ---- Point Color ----

        private bool _isPickingPointColor;
        public bool IsPickingPointColor
        {
            get => _isPickingPointColor;
            set => SetProperty(ref _isPickingPointColor, value);
        }

        private bool _visualizePointColorRange;
        public bool VisualizePointColorRange
        {
            get => _visualizePointColorRange;
            set
            {
                if (SetProperty(ref _visualizePointColorRange, value))
                {
                    // The point-colour preview changes what a frame shows.
                    ResetViewportPresentationEpoch();
                    ScheduleRender(immediate: false, skipDebounce: true);
                }
            }
        }

        private PointColorSwatchViewModel? _selectedPointColorSwatch;
        public PointColorSwatchViewModel? SelectedPointColorSwatch
        {
            get => _selectedPointColorSwatch;
            set
            {
                if (SetProperty(ref _selectedPointColorSwatch, value))
                {
                    if (VisualizePointColorRange)
                    {
                        ResetViewportPresentationEpoch();
                    }
                    foreach (var sw in PointColorSwatches)
                    {
                        sw.IsSelected = ReferenceEquals(sw, value);
                    }
                    OnPropertyChanged(nameof(HasSelectedPointColor));
                    RaiseSelectedPointColorBindings();
                    NotifyColorAndDetailCommandStates();
                    if (VisualizePointColorRange)
                    {
                        ScheduleRender(immediate: false, skipDebounce: true);
                    }
                }
            }
        }

        public bool HasPointColors => PointColorSwatches.Count > 0;
        public bool HasSelectedPointColor => SelectedPointColorSwatch != null;

        public float SelectedPointHueShift
        {
            get => SelectedPointColorSwatch?.Model.HueShift ?? 0f;
            set => UpdateSelectedPointColor(t => t.HueShift = Math.Clamp(value, -100f, 100f), nameof(SelectedPointHueShift));
        }

        public float SelectedPointSatShift
        {
            get => SelectedPointColorSwatch?.Model.SatShift ?? 0f;
            set => UpdateSelectedPointColor(t => t.SatShift = Math.Clamp(value, -100f, 100f), nameof(SelectedPointSatShift));
        }

        public float SelectedPointLumShift
        {
            get => SelectedPointColorSwatch?.Model.LumShift ?? 0f;
            set => UpdateSelectedPointColor(t => t.LumShift = Math.Clamp(value, -100f, 100f), nameof(SelectedPointLumShift));
        }

        public float SelectedPointVariance
        {
            get => SelectedPointColorSwatch?.Model.Variance ?? 0f;
            set => UpdateSelectedPointColor(t => t.Variance = Math.Clamp(value, -100f, 100f), nameof(SelectedPointVariance));
        }

        public float SelectedPointRange
        {
            get => SelectedPointColorSwatch?.Model.Range ?? 50f;
            set => UpdateSelectedPointColor(t => t.Range = Math.Clamp(value, 0f, 100f), nameof(SelectedPointRange));
        }

        public float SelectedPointHueRange
        {
            get => SelectedPointColorSwatch?.Model.HueRange ?? 50f;
            set => UpdateSelectedPointColor(t => t.HueRange = Math.Clamp(value, 0f, 100f), nameof(SelectedPointHueRange));
        }

        public float SelectedPointSatRange
        {
            get => SelectedPointColorSwatch?.Model.SatRange ?? 50f;
            set => UpdateSelectedPointColor(t => t.SatRange = Math.Clamp(value, 0f, 100f), nameof(SelectedPointSatRange));
        }

        public float SelectedPointLumRange
        {
            get => SelectedPointColorSwatch?.Model.LumRange ?? 50f;
            set => UpdateSelectedPointColor(t => t.LumRange = Math.Clamp(value, 0f, 100f), nameof(SelectedPointLumRange));
        }

        private void UpdateSelectedPointColor(Action<PointColorTarget> mutator, string propName)
        {
            if (SelectedPhoto == null || SelectedPointColorSwatch == null) return;
            RecordUndoBeforeMutation($"PointColor:{SelectedPointColorSwatch.Id}:{propName}");
            mutator(SelectedPointColorSwatch.Model);
            OnPropertyChanged(propName);
            ScheduleRender();
        }

        public bool TryPickPointColorAtNormalizedCanvas(float nx, float ny)
        {
            if (!IsPickingPointColor || SelectedPhoto == null) return false;
            var bmp = PreviewBitmap;
            if (bmp == null) return false;

            int px = Math.Clamp((int)(nx * bmp.PixelSize.Width), 0, Math.Max(0, bmp.PixelSize.Width - 1));
            int py = Math.Clamp((int)(ny * bmp.PixelSize.Height), 0, Math.Max(0, bmp.PixelSize.Height - 1));

            float sr = 0.5f, sg = 0.5f, sb = 0.5f;
            using (var fb = bmp.Lock())
            {
                byte[] pxBgRa = new byte[4];
                Marshal.Copy(fb.Address + py * fb.RowBytes + px * 4, pxBgRa, 0, 4);
                sb = pxBgRa[0] / 255f;
                sg = pxBgRa[1] / 255f;
                sr = pxBgRa[2] / 255f;
            }

            AddPointColorSample(sr, sg, sb);
            IsPickingPointColor = false;
            return true;
        }

        public void AddPointColorSample(float sr, float sg, float sb)
        {
            if (SelectedPhoto == null) return;
            RecordUndoBeforeMutation(nameof(AddPointColorSample), discrete: true);
            if (CurrentEdit.PointColors.Count >= 8)
            {
                CurrentEdit.PointColors.RemoveAt(0);
            }
            var target = OkLabColorMath.SampleSrgbToPointColorTarget(sr, sg, sb);
            CurrentEdit.PointColors.Add(target);
            RefreshPointColorSwatches(target.Id);
            StatusMessage = $"Sampled color {target.SwatchHex} ({target.HueDeg:F0}°).";
        }

        private void ExecuteRemoveSelectedPointColor()
        {
            if (SelectedPhoto == null || SelectedPointColorSwatch == null) return;
            RecordUndoBeforeMutation(nameof(ExecuteRemoveSelectedPointColor), discrete: true);
            string id = SelectedPointColorSwatch.Id;
            CurrentEdit.PointColors.RemoveAll(t => string.Equals(t.Id, id, StringComparison.Ordinal));
            RefreshPointColorSwatches();
            ScheduleRender(immediate: false, skipDebounce: true);
        }

        private void ExecuteResetPointColors()
        {
            if (SelectedPhoto == null || CurrentEdit.PointColors.Count == 0) return;
            RecordUndoBeforeMutation(nameof(ExecuteResetPointColors), discrete: true);
            CurrentEdit.PointColors.Clear();
            RefreshPointColorSwatches();
            ScheduleRender(immediate: false, skipDebounce: true);
        }

        private void RefreshPointColorSwatches(string? selectId = null)
        {
            string? targetId = selectId ?? SelectedPointColorSwatch?.Id;
            PointColorSwatches.Clear();
            foreach (var pc in CurrentEdit.PointColors)
            {
                PointColorSwatches.Add(new PointColorSwatchViewModel(pc));
            }
            SelectedPointColorSwatch = PointColorSwatches.FirstOrDefault(s => string.Equals(s.Id, targetId, StringComparison.Ordinal))
                                       ?? PointColorSwatches.LastOrDefault();
            OnPropertyChanged(nameof(HasPointColors));
            NotifyColorAndDetailCommandStates();
        }

        private void RaiseSelectedPointColorBindings()
        {
            OnPropertyChanged(nameof(SelectedPointHueShift));
            OnPropertyChanged(nameof(SelectedPointSatShift));
            OnPropertyChanged(nameof(SelectedPointLumShift));
            OnPropertyChanged(nameof(SelectedPointVariance));
            OnPropertyChanged(nameof(SelectedPointRange));
            OnPropertyChanged(nameof(SelectedPointHueRange));
            OnPropertyChanged(nameof(SelectedPointSatRange));
            OnPropertyChanged(nameof(SelectedPointLumRange));
        }

        internal PointColorTarget? GetVisualizePointColorTarget() =>
            VisualizePointColorRange ? SelectedPointColorSwatch?.Model : null;
    }
}

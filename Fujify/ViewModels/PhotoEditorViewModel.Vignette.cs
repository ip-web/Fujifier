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
    public sealed partial class PhotoEditorViewModel
    {
        public float VignetteMidpoint
        {
            get => CurrentEdit.VignetteMidpoint;
            set => UpdateEditParam(p => p.VignetteMidpoint = Math.Clamp(value, 0f, 100f), nameof(VignetteMidpoint));
        }

        public float VignetteRoundness
        {
            get => CurrentEdit.VignetteRoundness;
            set => UpdateEditParam(p => p.VignetteRoundness = Math.Clamp(value, -100f, 100f), nameof(VignetteRoundness));
        }

        public float VignetteFeather
        {
            get => CurrentEdit.VignetteFeather;
            set => UpdateEditParam(p => p.VignetteFeather = Math.Clamp(value, 0f, 100f), nameof(VignetteFeather));
        }

        public float VignetteHighlights
        {
            get => CurrentEdit.VignetteHighlights;
            set => UpdateEditParam(p => p.VignetteHighlights = Math.Clamp(value, 0f, 100f), nameof(VignetteHighlights));
        }

        public VignetteStyle VignetteStyle
        {
            get => CurrentEdit.VignetteStyle;
            set
            {
                if (CurrentEdit.VignetteStyle != value)
                {
                    RecordUndoBeforeMutation(nameof(VignetteStyle), discrete: true);
                    CurrentEdit.VignetteStyle = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(IsVignetteHighlightPriority));
                    OnPropertyChanged(nameof(IsVignetteColorPriority));
                    OnPropertyChanged(nameof(IsVignettePaintOverlay));
                    ScheduleRender();
                }
            }
        }
        public bool IsVignetteHighlightPriority => VignetteStyle == VignetteStyle.HighlightPriority;
        public bool IsVignetteColorPriority => VignetteStyle == VignetteStyle.ColorPriority;
        public bool IsVignettePaintOverlay => VignetteStyle == VignetteStyle.PaintOverlay;
        public bool HasVignetteEnabled => MathF.Abs(Vignette) > 0.05f;
    }
}

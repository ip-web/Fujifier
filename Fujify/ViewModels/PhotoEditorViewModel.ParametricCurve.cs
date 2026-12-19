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
    public sealed partial class PhotoEditorViewModel
    {
        // ---- Parametric Tone Curve ----

        public float ParametricHighlights
        {
            get => CurrentEdit.ParametricCurve.Highlights;
            set => UpdateEditParam(p => p.ParametricCurve.Highlights = Math.Clamp(value, -100f, 100f), nameof(ParametricHighlights));
        }

        public float ParametricLights
        {
            get => CurrentEdit.ParametricCurve.Lights;
            set => UpdateEditParam(p => p.ParametricCurve.Lights = Math.Clamp(value, -100f, 100f), nameof(ParametricLights));
        }

        public float ParametricDarks
        {
            get => CurrentEdit.ParametricCurve.Darks;
            set => UpdateEditParam(p => p.ParametricCurve.Darks = Math.Clamp(value, -100f, 100f), nameof(ParametricDarks));
        }

        public float ParametricShadows
        {
            get => CurrentEdit.ParametricCurve.Shadows;
            set => UpdateEditParam(p => p.ParametricCurve.Shadows = Math.Clamp(value, -100f, 100f), nameof(ParametricShadows));
        }

        private void RaiseParametricCurveBindings()
        {
            OnPropertyChanged(nameof(ParametricHighlights));
            OnPropertyChanged(nameof(ParametricLights));
            OnPropertyChanged(nameof(ParametricDarks));
            OnPropertyChanged(nameof(ParametricShadows));
        }
    }
}

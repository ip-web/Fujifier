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
    /// <summary>
    /// GreyCard's capture sharpening: the deconvolution the engine runs in
    /// the develop, before the photo's detail controls. Radius, iterations
    /// and threshold only act when their auto switches are off.
    /// </summary>
    public sealed partial class PhotoEditorViewModel
    {
        public bool GreyCardCaptureSharpenEnabled
        {
            get => CurrentEdit.GreyCardCaptureSharpenEnabled;
            set => UpdateEditParam(
                p => p.GreyCardCaptureSharpenEnabled = value,
                nameof(GreyCardCaptureSharpenEnabled));
        }

        public bool GreyCardCaptureSharpenAutoRadius
        {
            get => CurrentEdit.GreyCardCaptureSharpenAutoRadius;
            set
            {
                UpdateEditParam(
                    p => p.GreyCardCaptureSharpenAutoRadius = value,
                    nameof(GreyCardCaptureSharpenAutoRadius));
                OnPropertyChanged(nameof(ShowGreyCardCaptureSharpenAdvanced));
                OnPropertyChanged(nameof(ShowGreyCardCaptureSharpenRadius));
            }
        }

        public float GreyCardCaptureSharpenRadius
        {
            get => CurrentEdit.GreyCardCaptureSharpenRadius;
            set => UpdateEditParam(
                p => p.GreyCardCaptureSharpenRadius = Math.Clamp(value, 0.4f, 2f),
                nameof(GreyCardCaptureSharpenRadius));
        }

        public float GreyCardCaptureSharpenIterations
        {
            get => CurrentEdit.GreyCardCaptureSharpenIterations;
            set => UpdateEditParam(
                p => p.GreyCardCaptureSharpenIterations = (int)Math.Clamp(value, 1f, 20f),
                nameof(GreyCardCaptureSharpenIterations));
        }

        public bool GreyCardCaptureSharpenAutoThreshold
        {
            get => CurrentEdit.GreyCardCaptureSharpenAutoThreshold;
            set
            {
                UpdateEditParam(
                    p => p.GreyCardCaptureSharpenAutoThreshold = value,
                    nameof(GreyCardCaptureSharpenAutoThreshold));
                OnPropertyChanged(nameof(ShowGreyCardCaptureSharpenAdvanced));
                OnPropertyChanged(nameof(ShowGreyCardCaptureSharpenThreshold));
            }
        }

        public float GreyCardCaptureSharpenThreshold
        {
            get => CurrentEdit.GreyCardCaptureSharpenThreshold;
            set => UpdateEditParam(
                p => p.GreyCardCaptureSharpenThreshold = Math.Clamp(value, 0f, 100f),
                nameof(GreyCardCaptureSharpenThreshold));
        }

        /// <summary>
        /// The advanced reveal: the radius, iterations and threshold rows
        /// appear only when at least one auto switch is off.
        /// </summary>
        public bool ShowGreyCardCaptureSharpenAdvanced =>
            !CurrentEdit.GreyCardCaptureSharpenAutoRadius ||
            !CurrentEdit.GreyCardCaptureSharpenAutoThreshold;

        public bool ShowGreyCardCaptureSharpenRadius =>
            !CurrentEdit.GreyCardCaptureSharpenAutoRadius;

        public bool ShowGreyCardCaptureSharpenThreshold =>
            !CurrentEdit.GreyCardCaptureSharpenAutoThreshold;

        private void RaiseGreyCardCaptureSharpenBindings()
        {
            OnPropertyChanged(nameof(GreyCardCaptureSharpenEnabled));
            OnPropertyChanged(nameof(GreyCardCaptureSharpenAutoRadius));
            OnPropertyChanged(nameof(GreyCardCaptureSharpenRadius));
            OnPropertyChanged(nameof(GreyCardCaptureSharpenIterations));
            OnPropertyChanged(nameof(GreyCardCaptureSharpenAutoThreshold));
            OnPropertyChanged(nameof(GreyCardCaptureSharpenThreshold));
            OnPropertyChanged(nameof(ShowGreyCardCaptureSharpenAdvanced));
            OnPropertyChanged(nameof(ShowGreyCardCaptureSharpenRadius));
            OnPropertyChanged(nameof(ShowGreyCardCaptureSharpenThreshold));
        }
    }
}

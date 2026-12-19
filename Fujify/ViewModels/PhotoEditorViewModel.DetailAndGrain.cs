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
        // ---- Texture & Expanded Vignette ----

        public float Texture
        {
            get => CurrentEdit.Texture;
            set => UpdateEditParam(p => p.Texture = Math.Clamp(value, -100f, 100f), nameof(Texture));
        }

        public float Structure
        {
            get => CurrentEdit.Structure;
            set => UpdateEditParam(p => p.Structure = Math.Clamp(value, -100f, 100f), nameof(Structure));
        }

        public float Defringe
        {
            get => CurrentEdit.Defringe;
            set => UpdateEditParam(p => p.Defringe = Math.Clamp(value, 0f, 100f), nameof(Defringe));
        }

        // ---- Granular Sharpening, Noise Reduction & Grain ----

        public float SharpenRadius
        {
            get => CurrentEdit.SharpenRadius;
            set => UpdateEditParam(p => p.SharpenRadius = Math.Clamp(value, 0.5f, 3.0f), nameof(SharpenRadius));
        }

        public float SharpenDetail
        {
            get => CurrentEdit.SharpenDetail;
            set => UpdateEditParam(p => p.SharpenDetail = Math.Clamp(value, 0f, 100f), nameof(SharpenDetail));
        }

        public float SharpenMasking
        {
            get => CurrentEdit.SharpenMasking;
            set => UpdateEditParam(p => p.SharpenMasking = Math.Clamp(value, 0f, 100f), nameof(SharpenMasking));
        }

        public float NoiseReductionDetail
        {
            get => CurrentEdit.NoiseReductionDetail;
            set => UpdateEditParam(p => p.NoiseReductionDetail = Math.Clamp(value, 0f, 100f), nameof(NoiseReductionDetail));
        }

        public float NoiseReductionContrast
        {
            get => CurrentEdit.NoiseReductionContrast;
            set => UpdateEditParam(p => p.NoiseReductionContrast = Math.Clamp(value, 0f, 100f), nameof(NoiseReductionContrast));
        }

        public float ColorNoiseReduction
        {
            get => CurrentEdit.ColorNoiseReduction;
            set => UpdateEditParam(p => p.ColorNoiseReduction = Math.Clamp(value, 0f, 100f), nameof(ColorNoiseReduction));
        }

        public float ColorNoiseReductionDetail
        {
            get => CurrentEdit.ColorNoiseReductionDetail;
            set => UpdateEditParam(p => p.ColorNoiseReductionDetail = Math.Clamp(value, 0f, 100f), nameof(ColorNoiseReductionDetail));
        }

        public float ColorNoiseReductionSmoothness
        {
            get => CurrentEdit.ColorNoiseReductionSmoothness;
            set => UpdateEditParam(p => p.ColorNoiseReductionSmoothness = Math.Clamp(value, 0f, 100f), nameof(ColorNoiseReductionSmoothness));
        }

        public bool RemoveHotPixels
        {
            get => CurrentEdit.RemoveHotPixels;
            set => UpdateEditParam(p => p.RemoveHotPixels = value, nameof(RemoveHotPixels));
        }

        public float GrainAmount
        {
            get => CurrentEdit.GrainAmount;
            set => UpdateEditParam(p =>
            {
                float clamped = Math.Clamp(value, 0f, 100f);
                p.GrainAmount = clamped;
                p.Grain = clamped <= 0.5f ? EffectStrength.Off : clamped < 48f ? EffectStrength.Weak : EffectStrength.Strong;
            }, nameof(GrainAmount));
        }

        public float GrainSizeNumeric
        {
            get => CurrentEdit.GrainSizeNumeric;
            set => UpdateEditParam(p =>
            {
                float clamped = Math.Clamp(value, 0f, 100f);
                p.GrainSizeNumeric = clamped;
                p.GrainSize = clamped >= 50f ? GrainSizeOption.Large : GrainSizeOption.Small;
            }, nameof(GrainSizeNumeric));
        }

        public float GrainRoughness
        {
            get => CurrentEdit.GrainRoughness;
            set => UpdateEditParam(p => p.GrainRoughness = Math.Clamp(value, 0f, 100f), nameof(GrainRoughness));
        }
    }
}

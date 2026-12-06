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
    /// The optical finish: highlight diffusion, halation, bleach bypass
    /// and fade, laid on the display-referred picture after the tone and
    /// color stages and before the grain. Both engines read the same
    /// RawEditParameters fields; GreyCard maps them onto its native
    /// finish.
    /// </summary>
    public sealed partial class PhotoEditorViewModel
    {
        public float HighlightDiffusion
        {
            get => CurrentEdit.HighlightDiffusion;
            set => UpdateEditParam(
                p => p.HighlightDiffusion = Math.Clamp(value, 0f, 100f),
                nameof(HighlightDiffusion));
        }

        public float Halation
        {
            get => CurrentEdit.Halation;
            set => UpdateEditParam(
                p => p.Halation = Math.Clamp(value, 0f, 100f),
                nameof(Halation));
        }

        public float BleachBypass
        {
            get => CurrentEdit.BleachBypass;
            set => UpdateEditParam(
                p => p.BleachBypass = Math.Clamp(value, 0f, 100f),
                nameof(BleachBypass));
        }

        public float Fade
        {
            get => CurrentEdit.Fade;
            set => UpdateEditParam(
                p => p.Fade = Math.Clamp(value, 0f, 100f),
                nameof(Fade));
        }
    }
}
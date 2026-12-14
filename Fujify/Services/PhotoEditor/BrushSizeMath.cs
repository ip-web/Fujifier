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
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 * GNU General Public License for more details.
 *
 * You should have received a copy of the GNU General Public License
 * along with this program.  If not, see <https://www.gnu.org/licenses/>.
 */

using System;

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// S54: the heal brush radius the slider stands for, in image pixels.
    /// The UI slider is 0..100 and the mapping is quadratic so a quarter
    /// of the travel covers the few-pixel radii a dust spot needs; the
    /// maximum of a 500 px radius is a 1000 px wide brush. The spot itself
    /// still stores its radius as a fraction of the plane's long edge
    /// (SpotCoordinateMapper), which is unchanged.
    /// </summary>
    public static class BrushSizeMapping
    {
        public const float MinPixels = 2f;
        public const float MaxPixels = 500f;
        public const float DefaultPixels = 35f;
        public const float MinSlider = 0f;
        public const float MaxSlider = 100f;

        public static float SliderToPixels(float slider)
        {
            float t = Math.Clamp((slider - MinSlider) / (MaxSlider - MinSlider), 0f, 1f);
            return MinPixels + (MaxPixels - MinPixels) * t * t;
        }

        public static float PixelsToSlider(float pixels)
        {
            float p = Math.Clamp(pixels, MinPixels, MaxPixels);
            return MinSlider +
                (MaxSlider - MinSlider) * MathF.Sqrt((p - MinPixels) / (MaxPixels - MinPixels));
        }

        public static float DefaultSlider => PixelsToSlider(DefaultPixels);
    }

    /// <summary>
    /// S54: the shared right-button brush resize gesture. A press records
    /// the start point and the current slider value; each move maps the
    /// horizontal screen travel, divided by the viewport zoom so the
    /// gesture follows the image, onto slider units. Heal and mask brushes
    /// both drive their own slider through this one session.
    /// </summary>
    public sealed class BrushSizeDrag
    {
        /// <summary>Slider units gained per image pixel dragged right.</summary>
        public const float SensitivityPerImagePixel = 0.5f;

        private readonly double _startScreenX;

        public float StartValue { get; }

        public BrushSizeDrag(double startScreenX, float startValue)
        {
            _startScreenX = startScreenX;
            StartValue = startValue;
        }

        public float DragTo(double screenX, double zoom, float minValue, float maxValue)
        {
            double scale = zoom > 0.05 ? zoom : 1.0;
            double delta = (screenX - _startScreenX) / scale * SensitivityPerImagePixel;
            return Math.Clamp(StartValue + (float)delta, minValue, maxValue);
        }
    }
}

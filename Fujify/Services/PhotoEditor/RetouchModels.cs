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
using System.Collections.Generic;
using System.Linq;

namespace Fujify.Services.PhotoEditor
{
    public enum SpotMode
    {
        Remove,
        Heal,
        Clone,
        Fill
    }

    public sealed class SpotAdjustment
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public SpotMode Mode { get; set; } = SpotMode.Remove;
        public List<MaskStrokePoint> Points { get; set; } = [];
        public float Size { get; set; } = 0.020f; // fraction of long edge
        public float Feather { get; set; } = 35f; // 0..100
        public float Opacity { get; set; } = 100f; // 0..100
        public float? SourceOffsetX { get; set; }
        public float? SourceOffsetY { get; set; }

        public SpotAdjustment Clone() => new()
        {
            Id = Id,
            Mode = Mode,
            Points = new List<MaskStrokePoint>(Points),
            Size = Size,
            Feather = Feather,
            Opacity = Opacity,
            SourceOffsetX = SourceOffsetX,
            SourceOffsetY = SourceOffsetY
        };
    }

    public sealed class RedEyeCorrection
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public float CenterX { get; set; }
        public float CenterY { get; set; }
        public float RadiusX { get; set; } = 0.025f;
        public float RadiusY { get; set; } = 0.025f;
        public float PupilSize { get; set; } = 50f; // 0..100
        public float Darken { get; set; } = 55f; // 0..100
        public bool IsPetEye { get; set; }
        public bool AddCatchlight { get; set; } = true;
        public float CatchlightOffsetX { get; set; } = -0.32f;
        public float CatchlightOffsetY { get; set; } = -0.32f;

        public RedEyeCorrection Clone() => (RedEyeCorrection)MemberwiseClone();
    }

    public enum FocusShape
    {
        Auto,
        Round,
        Wide,
        Tall
    }

    public sealed class LensBlurSettings
    {
        public bool Enabled { get; set; }
        public float Amount { get; set; } = 50f; // 0..100
        public float Boost { get; set; } = 25f; // 0..100
        public float Transition { get; set; } = 45f; // 0..100
        public FocusShape Shape { get; set; } = FocusShape.Auto;
        public float FocusX { get; set; } = 0.5f;
        public float FocusY { get; set; } = 0.5f;
        public float FocusRadius { get; set; } = 0.25f;
        public string? FocusMaskId { get; set; }
        public List<MaskBrushStroke> FocusStrokes { get; set; } = [];
        public List<MaskBrushStroke> BlurStrokes { get; set; } = [];

        public LensBlurSettings Clone() => new()
        {
            Enabled = Enabled,
            Amount = Amount,
            Boost = Boost,
            Transition = Transition,
            Shape = Shape,
            FocusX = FocusX,
            FocusY = FocusY,
            FocusRadius = FocusRadius,
            FocusMaskId = FocusMaskId,
            FocusStrokes = FocusStrokes.Select(s => s.Clone()).ToList(),
            BlurStrokes = BlurStrokes.Select(s => s.Clone()).ToList()
        };

        public void Reset()
        {
            Enabled = false;
            Amount = 50f;
            Boost = 25f;
            Transition = 45f;
            Shape = FocusShape.Auto;
            FocusX = 0.5f;
            FocusY = 0.5f;
            FocusRadius = 0.25f;
            FocusMaskId = null;
            FocusStrokes.Clear();
            BlurStrokes.Clear();
        }
    }
}
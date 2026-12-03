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

namespace Fujify.Services.PhotoEditor
{
    public enum ExportColorSpace
    {
        Srgb,
        DisplayP3,
        AdobeRgb,
        Rec2020,
        ProPhoto
    }

    public enum OutputSharpeningLevel
    {
        Off,
        Low,
        Standard,
        High
    }

    public sealed record PhotoExportSettings
    {
        public PhotoExportFormat Format { get; init; } = PhotoExportFormat.Jpeg;
        public int Quality { get; init; } = 95;
        public int LongEdge { get; init; }
        public ExportColorSpace ColorSpace { get; init; } = ExportColorSpace.Srgb;
        public OutputSharpeningLevel OutputSharpening { get; init; } = OutputSharpeningLevel.Standard;
        public bool EmbedProfile { get; init; } = true;
        public bool UltraHdr { get; init; }
        public string? Author { get; init; }

        public double OutputSharpenSigma => OutputSharpening switch
        {
            OutputSharpeningLevel.Low => 0.45,
            OutputSharpeningLevel.Standard => 0.55,
            OutputSharpeningLevel.High => 0.65,
            _ => 0.0
        };
    }
}
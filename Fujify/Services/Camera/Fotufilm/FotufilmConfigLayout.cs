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

namespace Fujify.Services.Camera.Fotufilm
{
    /// <summary>
    /// The packed configuration slots and feature bits the preview composer reads. Mirrors the
    /// subset of the vendored `FOTUFILM_CONFIG_*` enum and feature flags used by Photon's GLSL
    /// stages (FotufilmConfigLayout.h / FotufilmConfigLayout.kt, Apache-2.0).
    /// </summary>
    internal static class FotufilmConfigLayout
    {
        // Curves.h / Couplers.h / Development.h
        public const int Curves = 0;                    // 3 x 6 analytic primary curve parameters
        public const int Coupler = 21;                  // 3 x 3 coupler inhibition rows
        public const int Paper = 33;                    // green paper curve (6)
        public const int Masking = 39;                  // 3 per-layer paper masking scales
        public const int CouplerScale = 58;
        public const int ExposureGain = 61;
        public const int PaperMidpoint = 62;            // green paper mid-point log exposure
        public const int CouplerWarp = 66;              // 3 x 128 release-warp samples
        public const int WhiteBalance = 450;            // 3
        public const int Highlights = 453;
        public const int Shadows = 454;
        public const int Saturation = 455;
        public const int Vibrance = 456;
        public const int GradeLift = 470;               // 3
        public const int GradeGain = 473;               // 3
        public const int GradeInvGamma = 476;           // 3
        public const int FrameWidth = 479;
        public const int FrameHeight = 480;
        public const int ToneGridWidth = 481;
        public const int ToneGridHeight = 482;
        public const int ToneGridA = 483;               // 64 x 64
        public const int ToneGridB = 4579;              // 64 x 64
        public const int GradeSpace = 8676;             // 1 = encoded grading space
        public const int PaperRed = 8683;               // 6
        public const int PaperBlue = 8689;              // 6
        public const int PaperMidpointRed = 8695;
        public const int PaperMidpointBlue = 8696;
        public const int DonorCurve = 8743;             // 6
        public const int DonorRelease = 8749;           // 3
        public const int CurveSecondary = 8764;         // 3 x 5 secondary curve components
        public const int CouplerReleaseGamma = 8788;    // 3
        public const int DonorReleaseGamma = 8791;
        public const int DevelopComplement = 8795;      // 1 for reversal stocks
        public const int SampledCurves = 8804;          // 3 x (1 + 3 x 1024)
        public const int RecordInput = 18029;
        public const int CameraPreflash = 18032;
        public const int PrinterPreflash = 18033;
        public const int HdrRange = 18225;              // knee, curvature
        public const int PrintFinish = 18236;           // 7 packed offsets from neutral

        public const int SampledCurveMaxSamples = 1024;
        public const int SampledCurveStride = 1 + 3 * SampledCurveMaxSamples;

        // Feature bits (include/FotufilmHalide.h, as packed by the vendored core).
        public const int FrameFlare = 1 << 0;
        public const int FrameMtf = 1 << 1;
        public const int FrameHalation = 1 << 2;
        public const int FrameCouplers = 1 << 3;
        public const int FrameAdjacency = 1 << 4;
        public const int FrameGrain = 1 << 5;
        public const int FrameReversal = 1 << 6;
        public const int FrameMonochrome = 1 << 7;
        public const int FrameMtfLuma = 1 << 9;
        public const int FrameCouplerDiffusion = 1 << 10;
        public const int FrameGrainMottle = 1 << 16;
        public const int FramePrintMtf = 1 << 17;
        public const int FrameDonorLayer = 1 << 27;
        public const int FrameNoFilm = 1 << 29;
    }
}
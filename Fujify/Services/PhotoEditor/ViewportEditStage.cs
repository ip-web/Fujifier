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
    /// <summary>Which part of the render pipeline an edit change touches.
    /// A finish-only change reuses the developed, uploaded viewport source;
    /// a develop-affecting change invalidates it and needs a re-develop.</summary>
    internal enum ViewportEditStage
    {
        /// <summary>No field the developed source depends on changed: tone,
        /// colour, curves, grading, vignette, grain, film look, and so on.
        /// The viewport can draw it from its warm source.</summary>
        FinishOnly = 0,

        /// <summary>A field the developed source depends on changed: white
        /// balance, detail stages, sharpening, noise, lens correction,
        /// geometry or retouch. The source must be developed again.</summary>
        DevelopAffecting = 1
    }

    /// <summary>The edit fields a viewport source is developed from. This is
    /// the one list both the host's warm check and the drag routing read, so
    /// "is this frame finish-only" cannot drift from "does the slot stay
    /// warm".</summary>
    internal static class ViewportEditKeys
    {
        /// <summary>The develop the source holds: white balance, the detail
        /// stages `develop_working` runs, capture sharpening, noise,
        /// lens correction, geometry and the retouch that acts on it.
        /// Finish-only changes keep the uploaded source.</summary>
        internal static string DevelopKey(RawEditParameters e)
        {
            ArgumentNullException.ThrowIfNull(e);
            return string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"{e.WhiteBalance}|{e.TemperatureKelvin:F2}|{e.Tint:F2}|{e.WbShiftRed}|{e.WbShiftBlue}|" +
                $"{e.MonoFilter}|" +
                $"{e.Clarity:F2}|{e.Texture:F2}|{e.Structure:F2}|{e.Dehaze:F2}|{e.Defringe:F2}|" +
                $"{e.NoiseReduction:F2}|{e.NoiseReductionDetail:F2}|{e.NoiseReductionContrast:F2}|" +
                $"{e.ColorNoiseReduction:F2}|{e.ColorNoiseReductionDetail:F2}|{e.ColorNoiseReductionSmoothness:F2}|" +
                $"{e.GreyCardNoiseEnabled}|{e.GreyCardNoiseStrength:F3}|" +
                $"{e.RemoveHotPixels}|{e.Sharpness:F2}|" +
                $"{e.GreyCardSharpenAmount:F2}|{e.GreyCardSharpenRadius:F2}|{e.GreyCardSharpenThreshold:F2}|" +
                $"{e.GreyCardCaptureSharpenEnabled}|{e.GreyCardCaptureSharpenAutoRadius}|" +
                $"{e.GreyCardCaptureSharpenRadius:F2}|{e.GreyCardCaptureSharpenIterations}|" +
                $"{e.GreyCardCaptureSharpenAutoThreshold}|{e.GreyCardCaptureSharpenThreshold:F2}|" +
                $"{e.LensCorrectionMode}|{e.LensProfileMaker}|{e.LensProfileModel}|{e.LensLcpFile}|" +
                $"{e.LensCropFactor:F3}|{e.LensFocalLengthMm:F2}|{e.LensAperture:F2}|" +
                $"{e.LensFixDistortion}|{e.LensFixChromaticAberration}|{e.LensFixVignetting}|" +
                $"{e.LensDistortionAmount:F2}|{e.LensVignetteAmount:F2}|" +
                $"{e.LensManualDistortion:F2}|{e.LensManualCaRed:F2}|{e.LensManualCaBlue:F2}|{e.LensManualVignette:F2}|" +
                $"{e.LensConstrainCrop}|" +
                $"{e.Rotation90Steps}|{e.FlipHorizontal}|{e.FlipVertical}|{e.StraightenAngleDeg:F3}|" +
                $"{e.PerspectiveVertical:F2}|{e.PerspectiveHorizontal:F2}|{e.PerspectiveRotate:F2}|" +
                $"{e.PerspectiveAspect:F2}|{e.PerspectiveScale:F2}|{e.PerspectiveOffsetX:F2}|" +
                $"{e.PerspectiveOffsetY:F2}|{e.CropLeft:F4}|{e.CropTop:F4}|{e.CropWidth:F4}|{e.CropHeight:F4}|" +
                $"{e.LensBlur.Enabled}|{e.LensBlur.Amount:F2}|{e.LensBlur.Boost:F2}|{e.LensBlur.Transition:F2}|" +
                $"{e.LensBlur.Shape}|{e.LensBlur.FocusX:F3}|{e.LensBlur.FocusY:F3}|{e.LensBlur.FocusRadius:F3}|" +
                $"{e.LensBlur.FocusMaskId}|{e.LensBlur.FocusStrokes.Count}|{e.LensBlur.BlurStrokes.Count}|" +
                $"{ListKey(e.Spots)}|{ListKey(e.RedEyes)}");
        }

        private static string ListKey<T>(System.Collections.Generic.IReadOnlyList<T>? list) =>
            list == null || list.Count == 0
                ? "0"
                : System.Text.Json.JsonSerializer.Serialize(list);
    }

    /// <summary>Classifies an edit change for the interactive viewport route:
    /// a finish-only change is drawn by the host from its warm source, a
    /// develop-affecting one keeps the CPU draft (or a host warm) path.</summary>
    internal static class ViewportStageClassifier
    {
        /// <summary>The stage a change from <paramref name="previous"/> to
        /// <paramref name="next"/> affects. An identical edit classifies as
        /// finish-only: no develop field changed.</summary>
        internal static ViewportEditStage Classify(
            RawEditParameters previous, RawEditParameters next)
        {
            ArgumentNullException.ThrowIfNull(previous);
            ArgumentNullException.ThrowIfNull(next);
            return string.Equals(
                ViewportEditKeys.DevelopKey(previous),
                ViewportEditKeys.DevelopKey(next),
                StringComparison.Ordinal)
                ? ViewportEditStage.FinishOnly
                : ViewportEditStage.DevelopAffecting;
        }

        internal static bool IsFinishOnly(
            RawEditParameters previous, RawEditParameters next) =>
            Classify(previous, next) == ViewportEditStage.FinishOnly;

        /// <summary>The routing rule for one interactive frame: the host may
        /// draw it only when the change is finish-only, the host is up, the
        /// finish is GPU-compatible and no view/image gate refuses it.</summary>
        internal static bool ShouldRouteInteractiveFrameToHost(
            ViewportEditStage stage,
            bool hostAvailable,
            bool finishCompatible,
            string? gateReason) =>
            stage == ViewportEditStage.FinishOnly &&
            hostAvailable &&
            finishCompatible &&
            gateReason == null;
    }
}

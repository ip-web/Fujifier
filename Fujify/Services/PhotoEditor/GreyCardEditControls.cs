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

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// The controls the GreyCard preview honors today. A group is
    /// supported only when the edit mapper writes it and the finish
    /// reads it; everything else is named so the view can disable it
    /// and say why instead of silently ignoring the slider.
    /// </summary>
    internal static class GreyCardEditControls
    {
        private static readonly RenderEngineControls _controls = Build();

        public static RenderEngineControls Controls => _controls;

        private static RenderEngineControls Build() => RenderEngineControls.Create(group => group switch
        {
            EditControlGroup.Light => Supported(group,
                "Exposure and the scene tone sliders map to GreyCard's scene tone."),
            EditControlGroup.WhiteBalance => Supported(group,
                "As-shot and custom temperature/tint map to GreyCard's white balance."),
            EditControlGroup.ColorGlobal => Supported(group,
                "Global saturation and vibrance map to GreyCard's scene Oklab pass."),
            EditControlGroup.ColorMixer => Approximate(group,
                "Hue and saturation map; band luminance is a ±1 stop approximation of Fujify's Oklab L."),
            EditControlGroup.FilmSimulation => Supported(group,
                "Official Fujifilm LUTs only; the cube is verified by SHA-256."),
            EditControlGroup.Geometry => Supported(group,
                "Crop, quarter turns and flips map to GreyCard geometry."),
            EditControlGroup.WbFineShift => Unsupported(group,
                "GreyCard has no Fujifilm R/B white-balance shift; only temperature and tint are sent."),
            EditControlGroup.DynamicRange => Unsupported(group,
                "GreyCard has no dynamic-range control; the DR setting is not sent."),
            EditControlGroup.Detail => Supported(group,
                "Texture, clarity and structure map to GreyCard's scene-linear local-contrast bands."),
            EditControlGroup.Defringe => Approximate(group,
                "One amount drives both of GreyCard's hue windows; radius, threshold and window widths stay at their defaults."),
            EditControlGroup.Sharpen => Approximate(group,
                "Amount, radius and masking map to GreyCard's display-referred output unsharp mask; halos differ from Fujify's scene-light sharpening."),
            EditControlGroup.SharpenDetail => Unsupported(group,
                "GreyCard's unsharp mask has no detail/level control; the value is not sent."),
            EditControlGroup.NoiseReduction => Approximate(group,
                "The luminance amount maps to the profiled denoiser's strength; there is no detail or contrast control."),
            EditControlGroup.NoiseDetail => Unsupported(group,
                "GreyCard's profiled denoiser has no separate detail or contrast controls."),
            EditControlGroup.ColorNoise => Unsupported(group,
                "GreyCard's profiled denoiser has no separate colour strength; chroma follows its one strength."),
            EditControlGroup.HotPixels => Unsupported(group,
                "The FFI preview has no hot-pixel switch."),
            EditControlGroup.Dehaze => Unsupported(group,
                "Dehaze is not mapped to a GreyCard stage."),
            EditControlGroup.ColorChrome => Unsupported(group,
                "Color Chrome and FX Blue are not mapped."),
            EditControlGroup.ToneCurve => Approximate(group,
                "Point and parametric curves map to GreyCard's post-LUT curves; a master and a channel both set are ordered differently."),
            EditControlGroup.PointColor => Unsupported(group,
                "Point color is not implemented on GreyCard."),
            EditControlGroup.ColorGrading => Unsupported(group,
                "Color grading is not implemented on GreyCard."),
            EditControlGroup.Calibration => Unsupported(group,
                "Camera calibration is not implemented on GreyCard."),
            EditControlGroup.Grayscale => Unsupported(group,
                "Black-and-white conversion and the grayscale mixer are not mapped."),
            EditControlGroup.CustomLut => Unsupported(group,
                "GreyCard preview applies official film LUTs only; a custom LUT is not sent."),
            EditControlGroup.MonoFilter => Unsupported(group,
                "ACROS color filters are not mapped."),
            EditControlGroup.Vignette => Approximate(group,
                "Post-LUT vignette maps to GreyCard's display exposure falloff; amount becomes stops, and style and highlight protection have no equivalent."),
            EditControlGroup.Grain => Approximate(group,
                "Post-LUT grain maps to GreyCard's cubic crystals; amount, size and roughness are monotonic, and tabular grain has no equivalent."),
            EditControlGroup.OpticalEffects => Unsupported(group,
                "Diffusion, halation, bleach bypass and fade are not implemented on GreyCard."),
            EditControlGroup.GeometryFine => Unsupported(group,
                "Straighten, upright and perspective are not mapped to GreyCard geometry."),
            EditControlGroup.LensCorrection => Unsupported(group,
                "Fujify's lens-correction controls are not mapped; GreyCard applies the file's own lens profile."),
            EditControlGroup.Masks => Unsupported(group,
                "Local masks are Fujify-only."),
            EditControlGroup.Retouch => Unsupported(group,
                "Spot removal, healing, clone and red-eye are Fujify-only."),
            EditControlGroup.LensBlur => Unsupported(group,
                "Disc bokeh lens blur is Fujify-only."),
            _ => Unsupported(group, "Not mapped.")
        });

        private static EditControlCapability Supported(EditControlGroup group, string reason) =>
            new(group, EditControlSupport.Supported, reason);

        private static EditControlCapability Unsupported(EditControlGroup group, string reason) =>
            new(group, EditControlSupport.Unsupported, reason);

        private static EditControlCapability Approximate(EditControlGroup group, string reason) =>
            new(group, EditControlSupport.Approximate, reason);
    }
}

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
                "Official Fujifilm LUTs are SHA-256-verified; custom .cube LUTs are resampled to GreyCard's F-Log2 finish."),
            EditControlGroup.Geometry => Supported(group,
                "Crop, quarter turns and flips map to GreyCard geometry."),
            EditControlGroup.WbFineShift => Unsupported(group,
                "GreyCard's raw white balance is as-shot or temperature/tint; its as-shot offset is read only on pictures, so Fujify's R/B shift is not sent."),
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
                "GreyCard's profiled denoiser has no separate detail or contrast controls; its wavelet threshold is one strength."),
            EditControlGroup.ColorNoise => Unsupported(group,
                "GreyCard's profiled denoiser has no colour-NR edit field; chroma is a fixed multiplier on the one strength."),
            EditControlGroup.HotPixels => Unsupported(group,
                "GreyCard's hot-pixel repair is a develop-time switch, not an edit field; the preview's develop is made once per open, so Fujify's toggle cannot reach it."),
            EditControlGroup.Dehaze => Approximate(group,
                "GreyCard's dark-channel haze removal runs in the scene develop before the Fujifilm finish; Fujify's runs after the LUT, so the amount maps 1:1 but the picture differs."),
            EditControlGroup.ColorChrome => Approximate(group,
                "Color Chrome and FX Blue map to a chroma-density op on the display-encoded LUT output, before the curves; the constants are Fujify's."),
            EditControlGroup.ToneCurve => Approximate(group,
                "Point and parametric curves map to GreyCard's post-LUT curves; a master and a channel both set are ordered differently."),
            EditControlGroup.PointColor => Unsupported(group,
                "Point color is not implemented on GreyCard."),
            EditControlGroup.ColorGrading => Approximate(group,
                "Shadows, midtones and highlights map to GreyCard's three wheels; the global wheel, per-wheel luminance and blend width have no GreyCard field."),
            EditControlGroup.Calibration => Unsupported(group,
                "GreyCard's camera profile is the file's own calibration; there is no per-primary Lightroom-style calibration stage."),
            EditControlGroup.Grayscale => Approximate(group,
                "Conversion and the eight band weights map to GreyCard's black and white; its band gain is in stops rather than Oklab L steps, so the strength differs."),
            EditControlGroup.CustomLut => Approximate(group,
                "A custom .cube LUT is resampled to GreyCard's F-Log2 input and gamma-2.2 output; the strength blends to neutral."),
            EditControlGroup.MonoFilter => Approximate(group,
                "The ACROS Red/Yellow/Green filter maps to a scene-linear gain before F-Log2; it applies only with the ACROS LUT, as in Fujify."),
            EditControlGroup.Vignette => Approximate(group,
                "Post-LUT vignette maps to GreyCard's display exposure falloff; amount becomes stops, and style and highlight protection have no equivalent."),
            EditControlGroup.Grain => Approximate(group,
                "Post-LUT grain maps to GreyCard's cubic crystals; amount, size and roughness are monotonic, and tabular grain has no equivalent."),
            EditControlGroup.OpticalEffects => Unsupported(group,
                "Diffusion, halation, bleach bypass and fade are not implemented on GreyCard."),
            EditControlGroup.GeometryFine => Unsupported(group,
                "Automatic upright, guided lines, rotate, aspect, scale and offset are not mapped; straighten and the vertical/horizontal keystone are."),
            EditControlGroup.GeometryKeystone => Approximate(group,
                "Straighten maps to GreyCard's fine angle and vertical/horizontal keystone to its camera tilt; the tilt is converted for the frame's shape, and the centre alignment under a strong keystone differs."),
            EditControlGroup.LensCorrection => Approximate(group,
                "GreyCard's lensfun profile corrections: an exact or body-derived match applies automatically, an approximate name is offered in the picker and applied only when accepted."),
            EditControlGroup.Masks => Supported(group,
                "Local masks map to GreyCard's finish locals; components GreyCard cannot carry are named in the mask panel."),
            EditControlGroup.Retouch => Unsupported(group,
                "Spot removal, healing, clone and red-eye are Fujify-only."),
            EditControlGroup.LensBlur => Unsupported(group,
                "Disc bokeh lens blur is Fujify-only."),
            _ => Unsupported(group, "Not mapped.")
        }, nativeDetailControls: true);

        private static EditControlCapability Supported(EditControlGroup group, string reason) =>
            new(group, EditControlSupport.Supported, reason);

        private static EditControlCapability Unsupported(EditControlGroup group, string reason) =>
            new(group, EditControlSupport.Unsupported, reason);

        private static EditControlCapability Approximate(EditControlGroup group, string reason) =>
            new(group, EditControlSupport.Approximate, reason);
    }
}

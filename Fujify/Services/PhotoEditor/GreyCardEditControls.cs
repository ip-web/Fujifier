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
                "As-shot and custom temperature/tint map to GreyCard's white balance; the Fujifilm R/B fine shift becomes a custom target."),
            EditControlGroup.ColorGlobal => Supported(group,
                "Global saturation and vibrance map to GreyCard's scene Oklab pass."),
            EditControlGroup.ColorMixer => Approximate(group,
                "Hue and saturation map; band luminance is a ±1 stop approximation of Fujify's Oklab L."),
            EditControlGroup.FilmSimulation => Supported(group,
                "Official Fujifilm LUTs are SHA-256-verified; custom .cube LUTs are resampled to GreyCard's F-Log2 finish."),
            EditControlGroup.Geometry => Supported(group,
                "Crop, quarter turns and flips map to GreyCard geometry."),
            EditControlGroup.WbFineShift => Supported(group,
                "The Fujifilm R/B fine shift maps to GreyCard's white balance as a custom target from the as-shot or preset temperature/tint."),
            EditControlGroup.DynamicRange => Supported(group,
                "Dynamic range maps to GreyCard's continuous 100–400 highlight shoulder; a DR200/400 recipe is inherited until the slider is moved."),
            EditControlGroup.Detail => Supported(group,
                "Texture, clarity and structure map to GreyCard's scene-linear local-contrast bands."),
            EditControlGroup.Defringe => Approximate(group,
                "One amount drives both of GreyCard's hue windows; radius, threshold and window widths stay at their defaults."),
            EditControlGroup.Sharpen => Approximate(group,
                "GreyCard uses its own output sharpening; the Fujify amount, radius and masking are kept but not applied."),
            EditControlGroup.SharpenDetail => Unsupported(group,
                "Sharpen detail is not available with the GreyCard engine."),
            EditControlGroup.NoiseReduction => Approximate(group,
                "GreyCard uses its own profiled strength; the Fujify luminance amount is kept but not applied."),
            EditControlGroup.NoiseDetail => Unsupported(group,
                "Noise detail and contrast are not available with the GreyCard engine."),
            EditControlGroup.ColorNoise => Unsupported(group,
                "Colour noise reduction is not available with the GreyCard engine; its profiled strength is one control."),
            EditControlGroup.HotPixels => Unsupported(group,
                "Hot-pixel repair is always on in the GreyCard engine; the toggle is not available."),
            EditControlGroup.Dehaze => Approximate(group,
                "GreyCard's dark-channel haze removal runs in the scene develop before the Fujifilm finish; Fujify's runs after the LUT, so the amount maps 1:1 but the picture differs."),
            EditControlGroup.ColorChrome => Approximate(group,
                "Color Chrome and FX Blue map to a chroma-density op on the display-encoded LUT output, before the curves; the constants are Fujify's."),
            EditControlGroup.ToneCurve => Approximate(group,
                "Point and parametric curves map to GreyCard's post-LUT curves; a master and a channel both set are ordered differently."),
            EditControlGroup.PointColor => Supported(group,
                "Point color maps to GreyCard's OkLCh targeted stage after the look table, before the vignette; the sampled target and the four ranges keep Fujify's formula."),
            EditControlGroup.ColorGrading => Approximate(group,
                "Shadows, midtones and highlights map to GreyCard's three wheels; the global wheel, per-wheel luminance and blend width have no GreyCard field."),
            EditControlGroup.Calibration => Supported(group,
                "Camera calibration maps to GreyCard's scene-linear sRGB primary matrix and shadow tint, before the Oklab pass and the scene tone."),
            EditControlGroup.Grayscale => Approximate(group,
                "Conversion and the eight band weights map to GreyCard's black and white; its band gain is in stops rather than Oklab L steps, so the strength differs."),
            EditControlGroup.CustomLut => Approximate(group,
                "A custom .cube LUT is resampled to GreyCard's F-Log2 input and gamma-2.2 output; the strength blends to neutral."),
            EditControlGroup.MonoFilter => Approximate(group,
                "The ACROS Red/Yellow/Green filter maps to a scene-linear gain before F-Log2; it applies only with the ACROS LUT, as in Fujify."),
            EditControlGroup.Vignette => Approximate(group,
                "Post-LUT vignette maps to GreyCard's display exposure falloff; amount becomes stops, and style and highlight protection have no equivalent."),
            EditControlGroup.Grain => Approximate(group,
                "GreyCard uses its own grain amount, size, roughness and kind; the Fujify grain sliders are kept but not applied."),
            EditControlGroup.OpticalEffects => Supported(group,
                "Diffusion, halation, bleach bypass and fade map to GreyCard's optical finish, after the look table and before the grain."),
            EditControlGroup.GeometryFine => Unsupported(group,
                "Automatic upright, guided lines, rotate, aspect, scale and offset are not mapped; straighten and the vertical/horizontal keystone are."),
            EditControlGroup.GeometryKeystone => Approximate(group,
                "Straighten maps to GreyCard's fine angle and vertical/horizontal keystone to its camera tilt; the tilt is converted for the frame's shape, and the centre alignment under a strong keystone differs."),
            EditControlGroup.LensCorrection => Approximate(group,
                "GreyCard's lensfun profile corrections: an exact or body-derived match applies automatically, an approximate name is offered in the picker and applied only when accepted."),
            EditControlGroup.Masks => Supported(group,
                "Local masks map to GreyCard's finish locals; components GreyCard cannot carry are named in the mask panel."),
            EditControlGroup.Retouch => Supported(group,
                "Spot removal, healing, clone, fill and red-eye map to GreyCard's retouch."),
            EditControlGroup.LensBlur => Unsupported(group,
                "Disc bokeh lens blur is not available with the GreyCard engine."),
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

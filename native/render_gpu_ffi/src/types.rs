/*
 * This file is part of Fujify.
 * Copyright (C) 2024 Isidore Paulin contact@ipweb.dev
 * GPL-3.0-or-later
 */

use bytemuck::{Pod, Zeroable};

#[repr(C)]
#[derive(Clone, Copy, Debug, Pod, Zeroable)]
pub struct NativeGpuUniforms {
    // Viewport & ROI mapping (in pixels / normalized coords)
    pub view_rect: [f32; 4],        // x, y, w, h of full image inside swapchain pixels
    pub swap_params: [f32; 4],      // x: swap_w, y: swap_h, z: is_roi_pass (0 or 1), w: lut1d_has_data
    pub img_size: [f32; 4],         // x: tex_w, y: tex_h, z: full_w, w: full_h
    pub roi_norm_rect: [f32; 4],    // x, y, w, h in [0..1] full-image space
    pub roi_pixel_offset: [f32; 4], // x, y in full-image pixels, z/w unused

    // Stage A: White Balance, Exposure, ACROS Filter, Scene Tone & DR
    pub wb_row0: [f32; 4],          // xyz + padding
    pub wb_row1: [f32; 4],          // xyz + padding
    pub wb_row2: [f32; 4],          // xyz + padding
    pub exposure_acros: [f32; 4],   // x: exposure_gain, yzw: acros rgb gains
    pub scene_params: [f32; 4],     // x: has_contrast, y: contrast_slope, z: has_shadows, w: shadow_strength
    pub tone_flags: [f32; 4],       // x: has_high_curve, y: high_last_slope, z: dr_k, w: mode (0=Neut,1=FLog2,2=FLog2Lut,3=SrgbLut)
    pub lut_params: [f32; 4],       // x: lut_size, y: lut_cols, z: lut_blend, w: needs_hue_pres

    // Stage B/C: Display Tone, Curves, Mixer, Color Chrome, Saturation/Vibrance
    pub display_flags: [f32; 4],    // x: has_disp_tone, y: has_curves, z: has_mixer, w: has_sat_vib
    pub color_params: [f32; 4],     // x: sat_mult, y: vib_amt, z: chrome_str, w: blue_str

    // Detail, Vignette & Grain
    pub detail_params: [f32; 4],    // x: has_detail, y: tex_strength, z: clar_amt, w: shp_gain
    pub shp_params: [f32; 4],       // x: shp_limit, y: shp_mask_norm, z/w unused
    pub vig_params: [f32; 4],       // x: vig_amt, y: vig_start, z: vig_inv_width, w: vig_aspect_mix
    pub vig_params2: [f32; 4],      // x: vig_power, y: vig_hl, z: vig_style, w: ref_aspect
    pub grain_params: [f32; 4],     // x: grain_amt_norm, y: grain_freq, z: grain_fine_w, w: grain_coarse_w

    // Point Color (up to 4 slots)
    pub pt_header: [f32; 4],        // x: count (0..4)
    pub pt_a: [[f32; 4]; 4],        // h_rad, c, l, dh
    pub pt_b: [[f32; 4]; 4],        // sat, dl, var, wh
    pub pt_c: [[f32; 4]; 4],        // wc, wl, 0, 0

    // Color Grading
    pub grade_shd: [f32; 4],        // a, b, lum, has_grading
    pub grade_mid: [f32; 4],        // a, b, lum, 0
    pub grade_hlt: [f32; 4],        // a, b, lum, 0
    pub grade_glb: [f32; 4],        // a, b, lum, 0
    pub grade_blend_bal: [f32; 4],  // x: blending, y: balance
}

#[repr(C)]
#[derive(Clone, Copy, Debug, Pod, Zeroable)]
pub struct BlurUniforms {
    pub width: u32,
    pub height: u32,
    pub rad_tex: i32,
    pub rad_clar: i32,
    pub rad_shp: i32,
    pub _pad0: u32,
    pub _pad1: u32,
    pub _pad2: u32,
}

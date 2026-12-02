/*
 * This file is part of Fujify.
 * Copyright (C) 2024 Isidore Paulin contact@ipweb.dev
 * GPL-3.0-or-later
 */

pub const COMPUTE_DETAIL_WGSL: &str = r#"
struct BlurParams {
    width: u32,
    height: u32,
    rad_tex: i32,
    rad_clar: i32,
    rad_shp: i32,
    _pad0: u32,
    _pad1: u32,
    _pad2: u32,
};

@group(0) @binding(0) var src_tex: texture_2d<f32>;
@group(0) @binding(1) var<storage, read_write> log_buf: array<f32>;
@group(0) @binding(2) var<storage, read_write> h_buf: array<vec4<f32>>;
@group(0) @binding(3) var dst_detail: texture_storage_2d<rgba16float, write>;
@group(0) @binding(4) var<uniform> bp: BlurParams;

@compute @workgroup_size(16, 16, 1)
fn log_luma_main(@builtin(global_invocation_id) gid: vec3<u32>) {
    if (gid.x >= bp.width || gid.y >= bp.height) {
        return;
    }
    let rgb = max(textureLoad(src_tex, vec2<i32>(i32(gid.x), i32(gid.y)), 0).rgb, vec3<f32>(0.0));
    let lum = dot(rgb, vec3<f32>(0.2126, 0.7152, 0.0722));
    let idx = gid.y * bp.width + gid.x;
    log_buf[idx] = log2(max(1e-4, lum));
}

@compute @workgroup_size(64, 1, 1)
fn blur_h_main(@builtin(global_invocation_id) gid: vec3<u32>) {
    let y = gid.y;
    if (y >= bp.height || gid.x >= bp.width) {
        return;
    }
    let x = i32(gid.x);
    let w = i32(bp.width);
    let row = i32(y) * w;

    var sum_t = 0.0;
    var sum_c = 0.0;
    var sum_s = 0.0;

    if (bp.rad_tex > 0) {
        let rt = bp.rad_tex;
        for (var dx = -rt; dx <= rt; dx++) {
            let sx = clamp(x + dx, 0, w - 1);
            sum_t += log_buf[u32(row + sx)];
        }
        sum_t /= f32(rt * 2 + 1);
    }
    if (bp.rad_clar > 0) {
        let rc = bp.rad_clar;
        for (var dx = -rc; dx <= rc; dx++) {
            let sx = clamp(x + dx, 0, w - 1);
            sum_c += log_buf[u32(row + sx)];
        }
        sum_c /= f32(rc * 2 + 1);
    }
    if (bp.rad_shp > 0) {
        let rs = bp.rad_shp;
        for (var dx = -rs; dx <= rs; dx++) {
            let sx = clamp(x + dx, 0, w - 1);
            sum_s += log_buf[u32(row + sx)];
        }
        sum_s /= f32(rs * 2 + 1);
    }

    h_buf[gid.y * bp.width + gid.x] = vec4<f32>(sum_t, sum_c, sum_s, 0.0);
}

@compute @workgroup_size(16, 16, 1)
fn blur_v_main(@builtin(global_invocation_id) gid: vec3<u32>) {
    if (gid.x >= bp.width || gid.y >= bp.height) {
        return;
    }
    let x = i32(gid.x);
    let y = i32(gid.y);
    let w = i32(bp.width);
    let h = i32(bp.height);
    let l0 = log_buf[gid.y * bp.width + gid.x];

    var det_t = 0.0;
    var det_c = 0.0;
    var det_s = 0.0;

    if (bp.rad_tex > 0) {
        let rt = bp.rad_tex;
        var st = 0.0;
        for (var dy = -rt; dy <= rt; dy++) {
            let sy = clamp(y + dy, 0, h - 1);
            st += h_buf[u32(sy * w + x)].x;
        }
        det_t = l0 - (st / f32(rt * 2 + 1));
    }
    if (bp.rad_clar > 0) {
        let rc = bp.rad_clar;
        var sc = 0.0;
        for (var dy = -rc; dy <= rc; dy++) {
            let sy = clamp(y + dy, 0, h - 1);
            sc += h_buf[u32(sy * w + x)].y;
        }
        det_c = l0 - (sc / f32(rc * 2 + 1));
    }
    if (bp.rad_shp > 0) {
        let rs = bp.rad_shp;
        var ss = 0.0;
        for (var dy = -rs; dy <= rs; dy++) {
            let sy = clamp(y + dy, 0, h - 1);
            ss += h_buf[u32(sy * w + x)].z;
        }
        det_s = l0 - (ss / f32(rs * 2 + 1));
    }

    textureStore(dst_detail, vec2<i32>(x, y), vec4<f32>(det_t, det_c, det_s, 1.0));
}
"#;

pub const PREVIEW_WGSL: &str = r#"
struct Uniforms {
    view_rect: vec4<f32>,
    swap_params: vec4<f32>,
    img_size: vec4<f32>,
    roi_norm_rect: vec4<f32>,
    roi_pixel_offset: vec4<f32>,

    wb_row0: vec4<f32>,
    wb_row1: vec4<f32>,
    wb_row2: vec4<f32>,
    exposure_acros: vec4<f32>,
    scene_params: vec4<f32>,
    tone_flags: vec4<f32>,
    lut_params: vec4<f32>,

    display_flags: vec4<f32>,
    color_params: vec4<f32>,

    detail_params: vec4<f32>,
    shp_params: vec4<f32>,
    vig_params: vec4<f32>,
    vig_params2: vec4<f32>,
    grain_params: vec4<f32>,

    pt_header: vec4<f32>,
    pt_a: array<vec4<f32>, 4>,
    pt_b: array<vec4<f32>, 4>,
    pt_c: array<vec4<f32>, 4>,

    grade_shd: vec4<f32>,
    grade_mid: vec4<f32>,
    grade_hlt: vec4<f32>,
    grade_glb: vec4<f32>,
    grade_blend_bal: vec4<f32>,
};

@group(0) @binding(0) var<uniform> u: Uniforms;
@group(0) @binding(1) var samp: sampler;
@group(0) @binding(2) var t_base: texture_2d<f32>;
@group(0) @binding(3) var t_detail: texture_2d<f32>;
@group(0) @binding(4) var t_lut1d: texture_2d<f32>;
@group(0) @binding(5) var t_filmlut: texture_2d<f32>;

struct VsOut {
    @builtin(position) pos: vec4<f32>,
    @location(0) uv: vec2<f32>,
};

@vertex
fn vs_main(@builtin(vertex_index) vid: u32) -> VsOut {
    var corners = array<vec2<f32>, 6>(
        vec2<f32>(0.0, 0.0),
        vec2<f32>(1.0, 0.0),
        vec2<f32>(0.0, 1.0),
        vec2<f32>(0.0, 1.0),
        vec2<f32>(1.0, 0.0),
        vec2<f32>(1.0, 1.0),
    );
    let unit_uv = corners[vid];
    let rect_xy = u.view_rect.xy + u.roi_norm_rect.xy * u.view_rect.zw;
    let rect_wh = u.roi_norm_rect.zw * u.view_rect.zw;
    let px = rect_xy + unit_uv * rect_wh;
    let swap_wh = max(u.swap_params.xy, vec2<f32>(1.0, 1.0));
    let ndc_x = (px.x / swap_wh.x) * 2.0 - 1.0;
    let ndc_y = 1.0 - (px.y / swap_wh.y) * 2.0;

    var out: VsOut;
    out.pos = vec4<f32>(ndc_x, ndc_y, 0.0, 1.0);
    out.uv = unit_uv;
    return out;
}

fn smooth01(v: f32) -> f32 {
    let t = clamp(v, 0.0, 1.0);
    return t * t * (3.0 - 2.0 * t);
}

fn lin_to_srgb(c_in: vec3<f32>) -> vec3<f32> {
    let c = max(c_in, vec3<f32>(0.0));
    let lo = c * 12.92;
    let hi = 1.055 * pow(max(c, vec3<f32>(0.0031308)), vec3<f32>(1.0 / 2.4)) - 0.055;
    return select(hi, lo, c <= vec3<f32>(0.0031308));
}

fn srgb_to_lin(c_in: vec3<f32>) -> vec3<f32> {
    let c = clamp(c_in, vec3<f32>(0.0), vec3<f32>(1.0));
    let lo = c / 12.92;
    let hi = pow((c + 0.055) / 1.055, vec3<f32>(2.4));
    return select(hi, lo, c <= vec3<f32>(0.04045));
}

fn lin_to_fgamut(c: vec3<f32>) -> vec3<f32> {
    return max(vec3<f32>(0.0), vec3<f32>(
        0.627403896 * c.r + 0.329283038 * c.g + 0.043313066 * c.b,
        0.069097289 * c.r + 0.919540395 * c.g + 0.011362316 * c.b,
        0.016391439 * c.r + 0.088013308 * c.g + 0.895595253 * c.b
    ));
}

fn encode_flog2(c: vec3<f32>) -> vec3<f32> {
    let x = max(c, vec3<f32>(0.0));
    let lo = 8.799461 * x + 0.092864;
    let cc_log10 = 0.245281 * 0.30102999566;
    let hi = cc_log10 * log2(max(5.555556 * x + 0.064829, vec3<f32>(1e-6))) + 0.384316;
    return clamp(select(hi, lo, x < vec3<f32>(0.000889)), vec3<f32>(0.0), vec3<f32>(1.0));
}

fn sample_lut1d(norm_x: f32, row_idx: f32) -> vec4<f32> {
    let u_coord = (0.5 + clamp(norm_x, 0.0, 1.0) * 1024.0) / 1025.0;
    let v_coord = (row_idx + 0.5) / 4.0;
    return textureSampleLevel(t_lut1d, samp, vec2<f32>(u_coord, v_coord), 0.0);
}

fn apply_scene_tone(c_in: vec3<f32>) -> vec3<f32> {
    var c = c_in;
    if (u.scene_params.x > 0.5 || u.scene_params.z > 0.5 || u.tone_flags.x > 0.5) {
        let lum = dot(c, vec3<f32>(0.2126, 0.7152, 0.0722));
        if (lum > 1e-6) {
            var ev = log2(lum / 0.18);
            if (u.scene_params.x > 0.5) {
                ev *= u.scene_params.y;
            }
            if (u.scene_params.z > 0.5 && ev < 0.5) {
                let sw = clamp((0.5 - ev) / 4.5, 0.0, 1.0);
                ev += u.scene_params.w * 1.65 * sw * sqrt(sw);
            }
            if (u.tone_flags.x > 0.5 && ev > 0.0) {
                var mapped = sample_lut1d(ev / 32.0, 0.0).r;
                if (ev > 32.0) {
                    mapped += (ev - 32.0) * u.tone_flags.y;
                }
                ev = mapped;
            }
            let scale = exp2(ev) * 0.18 / lum;
            c = max(vec3<f32>(0.0), c * scale);
        }
    }
    if (u.tone_flags.z > 0.0) {
        let drk = u.tone_flags.z;
        let ex = max(c - vec3<f32>(0.18), vec3<f32>(0.0));
        c = select(c, vec3<f32>(0.18) + ex / (vec3<f32>(1.0) + drk * ex), c > vec3<f32>(0.18));
    }
    return c;
}

fn sample_film_lut3d(p_in: vec3<f32>) -> vec3<f32> {
    let n = u.lut_params.x;
    let cols = max(u.lut_params.y, 1.0);
    let inv_cols = 1.0 / cols;
    let atlas_dims = vec2<f32>(textureDimensions(t_filmlut, 0));
    let p = clamp(p_in, vec3<f32>(0.0), vec3<f32>(1.0));
    let nm1 = n - 1.0;
    let bz = p.b * nm1;
    let b0 = floor(bz);
    let b1 = min(b0 + 1.0, nm1);
    let bf = bz - b0;

    let rx = p.r * nm1 + 0.5;
    let gy = p.g * nm1 + 0.5;

    let row0 = floor(b0 * inv_cols);
    let col0 = b0 - row0 * cols;
    let row1 = floor(b1 * inv_cols);
    let col1 = b1 - row1 * cols;

    let uv0 = vec2<f32>(col0 * n + rx, row0 * n + gy) / atlas_dims;
    let uv1 = vec2<f32>(col1 * n + rx, row1 * n + gy) / atlas_dims;

    let s0 = textureSampleLevel(t_filmlut, samp, uv0, 0.0).rgb;
    let s1 = textureSampleLevel(t_filmlut, samp, uv1, 0.0).rgb;
    return clamp(mix(s0, s1, bf), vec3<f32>(0.0), vec3<f32>(1.0));
}

fn preserve_film_hue(f_ref: vec3<f32>, adj: vec3<f32>) -> vec3<f32> {
    let luma_w = vec3<f32>(0.2126, 0.7152, 0.0722);
    let y = dot(f_ref, luma_w);
    let tgt_y = clamp(dot(adj, luma_w), 0.0, 1.0);
    let chroma = f_ref - vec3<f32>(y);
    let ref_min = min(f_ref.r, min(f_ref.g, f_ref.b));
    let ref_max = max(f_ref.r, max(f_ref.g, f_ref.b));
    var gain = tgt_y / max(y, 1e-6);
    gain = min(gain, tgt_y / max(y - ref_min, 1e-6));
    gain = min(gain, (1.0 - tgt_y) / max(ref_max - y, 1e-6));
    let st = vec3<f32>(tgt_y) + gain * chroma;
    let rec_w = smooth01((ref_max - 0.85) / 0.15);
    return clamp(mix(st, adj, rec_w), vec3<f32>(0.0), vec3<f32>(1.0));
}

fn linear_srgb_to_oklab(rgb: vec3<f32>) -> vec3<f32> {
    let l = 0.4122214708 * rgb.r + 0.5363325363 * rgb.g + 0.0514459929 * rgb.b;
    let m = 0.2119034982 * rgb.r + 0.6806995451 * rgb.g + 0.1073969566 * rgb.b;
    let s = 0.0883024619 * rgb.r + 0.2817188376 * rgb.g + 0.6299787005 * rgb.b;
    let l_ = select(0.0, pow(l, 1.0 / 3.0), l > 1e-8);
    let m_ = select(0.0, pow(m, 1.0 / 3.0), m > 1e-8);
    let s_ = select(0.0, pow(s, 1.0 / 3.0), s > 1e-8);
    return vec3<f32>(
        0.2104542553 * l_ + 0.7936177850 * m_ - 0.0040720468 * s_,
        1.9779984951 * l_ - 2.4285922050 * m_ + 0.4505937099 * s_,
        0.0259040371 * l_ + 0.7827717662 * m_ - 0.8086757660 * s_
    );
}

fn oklab_to_linear_srgb(lab: vec3<f32>) -> vec3<f32> {
    let l_ = lab.x + 0.3963377774 * lab.y + 0.2158037573 * lab.z;
    let m_ = lab.x - 0.1055613458 * lab.y - 0.0638541728 * lab.z;
    let s_ = lab.x - 0.0894841775 * lab.y - 1.2914855480 * lab.z;
    let l = l_ * l_ * l_;
    let m = m_ * m_ * m_;
    let s = s_ * s_ * s_;
    return max(vec3<f32>(0.0), vec3<f32>(
        4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s,
        -1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s,
        -0.0041960863 * l - 0.7034186147 * m + 1.7076147010 * s
    ));
}

fn wrap_angle(a: f32) -> f32 {
    let pi = 3.14159265359;
    let two_pi = 6.28318530718;
    return a - two_pi * floor((a + pi) / two_pi);
}

fn eval_pt_weight(l: f32, c: f32, h: f32, p_a: vec4<f32>, p_b: vec4<f32>, p_c: vec4<f32>) -> f32 {
    let h_rad = p_a.x;
    let tgt_c = p_a.y;
    let tgt_l = p_a.z;
    let wh = p_b.w;
    let wc = p_c.x;
    let wl = p_c.y;
    let w_hue = select(
        (1.0 - smooth01((abs(wrap_angle(h - h_rad)) - 0.5 * wh) / max(0.001, 0.5 * wh))) * smooth01((c - 0.005) / 0.015),
        smooth01(1.0 - c / max(0.05, wc)),
        tgt_c < 0.02
    );
    let w_ch = 1.0 - smooth01((abs(c - tgt_c) - 0.5 * wc) / max(0.001, 0.5 * wc));
    let w_lu = 1.0 - smooth01((abs(l - tgt_l) - 0.5 * wl) / max(0.001, 0.5 * wl));
    return clamp(w_hue * w_ch * w_lu, 0.0, 1.0);
}

fn hash21(p_in: vec2<f32>, salt: f32) -> f32 {
    var p = fract(p_in * vec2<f32>(123.34, 456.21) + vec2<f32>(salt * 0.137));
    p += vec2<f32>(dot(p, p + vec2<f32>(45.32)));
    return fract(p.x * p.y) - 0.5;
}

fn value_noise(p: vec2<f32>, salt: f32) -> f32 {
    let i = floor(p);
    let f = fract(p);
    let uu = f * f * (vec2<f32>(3.0) - 2.0 * f);
    let a = hash21(i, salt);
    let b = hash21(i + vec2<f32>(1.0, 0.0), salt);
    let c = hash21(i + vec2<f32>(0.0, 1.0), salt);
    let d = hash21(i + vec2<f32>(1.0, 1.0), salt);
    return mix(mix(a, b, uu.x), mix(c, d, uu.x), uu.y);
}

@fragment
fn fs_main(in: VsOut) -> @location(0) vec4<f32> {
    let base_lin = max(textureSampleLevel(t_base, samp, in.uv, 0.0).rgb, vec3<f32>(0.0));
    let c_wb = max(vec3<f32>(0.0), vec3<f32>(
        dot(u.wb_row0.xyz, base_lin),
        dot(u.wb_row1.xyz, base_lin),
        dot(u.wb_row2.xyz, base_lin)
    ));
    let c_ref_lin = c_wb * u.exposure_acros.x * u.exposure_acros.yzw;
    let c_adj_lin = apply_scene_tone(c_ref_lin);

    var rgb: vec3<f32>;
    let mode = u.tone_flags.w;
    if (mode < 0.5) {
        rgb = clamp(lin_to_srgb(c_adj_lin), vec3<f32>(0.0), vec3<f32>(1.0));
    } else if (mode < 1.5) {
        rgb = encode_flog2(lin_to_fgamut(c_adj_lin));
    } else if (mode < 2.5) {
        rgb = sample_film_lut3d(encode_flog2(lin_to_fgamut(c_adj_lin)));
        if (u.lut_params.w > 0.5) {
            var ref_dr = c_ref_lin;
            if (u.tone_flags.z > 0.0) {
                let drk = u.tone_flags.z;
                let ex = max(ref_dr - vec3<f32>(0.18), vec3<f32>(0.0));
                ref_dr = select(ref_dr, vec3<f32>(0.18) + ex / (vec3<f32>(1.0) + drk * ex), ref_dr > vec3<f32>(0.18));
            }
            let f_ref = sample_film_lut3d(encode_flog2(lin_to_fgamut(ref_dr)));
            rgb = preserve_film_hue(f_ref, rgb);
        }
        if (u.lut_params.z < 0.999) {
            let neut = clamp(lin_to_srgb(c_adj_lin), vec3<f32>(0.0), vec3<f32>(1.0));
            rgb = mix(neut, rgb, u.lut_params.z);
        }
    } else {
        let sr = clamp(lin_to_srgb(c_adj_lin), vec3<f32>(0.0), vec3<f32>(1.0));
        rgb = sample_film_lut3d(sr);
        if (u.lut_params.z < 0.999) {
            rgb = mix(sr, rgb, u.lut_params.z);
        }
    }

    let luma_w = vec3<f32>(0.2126, 0.7152, 0.0722);

    if (u.display_flags.x > 0.5) {
        let pc = vec3<f32>(
            sample_lut1d(rgb.r, 1.0).r,
            sample_lut1d(rgb.g, 1.0).r,
            sample_lut1d(rgb.b, 1.0).r
        );
        let lum = dot(rgb, luma_w);
        var l_rgb: vec3<f32>;
        if (lum > 1e-5) {
            let t_lum = sample_lut1d(lum, 1.0).r;
            l_rgb = clamp(rgb * (t_lum / lum), vec3<f32>(0.0), vec3<f32>(1.0));
        } else {
            l_rgb = vec3<f32>(sample_lut1d(0.0, 1.0).r);
        }
        rgb = clamp(mix(l_rgb, pc, 0.55), vec3<f32>(0.0), vec3<f32>(1.0));
    }

    if (u.display_flags.y > 0.5) {
        rgb = vec3<f32>(
            sample_lut1d(rgb.r, 2.0).r,
            sample_lut1d(rgb.g, 2.0).g,
            sample_lut1d(rgb.b, 2.0).b
        );
    }

    let has_chrome = u.color_params.z > 0.0 || u.color_params.w > 0.0;
    let has_oklab = u.display_flags.z > 0.5 || u.pt_header.x > 0.5 || u.grade_shd.w > 0.5;
    if (has_chrome || has_oklab || u.display_flags.w > 0.5) {
        if (u.color_params.z > 0.0) {
            let hi = max(rgb.r, max(rgb.g, rgb.b));
            let lo = min(rgb.r, min(rgb.g, rgb.b));
            let chroma = hi - lo;
            if (chroma > 1e-6) {
                let sat = select(0.0, clamp(chroma / hi, 0.0, 1.0), hi > 1e-6);
                let lum = dot(rgb, luma_w);
                let hue = clamp((max(rgb.r, rgb.g) - rgb.b) / chroma, 0.0, 1.0);
                let mask = pow(max(sat, 1e-6), 1.09437) * hue;
                let density = 0.153686 * mask;
                let tgt_lum = lum * (1.0 - density);
                var gain = 1.0 - density + mask * (1.0 - sat);
                if (lum - lo > 1e-6) { gain = min(gain, tgt_lum / (lum - lo)); }
                if (hi - lum > 1e-6) { gain = min(gain, (1.0 - tgt_lum) / (hi - lum)); }
                let sc = vec3<f32>(tgt_lum) + gain * (rgb - vec3<f32>(lum));
                rgb = clamp(mix(rgb, sc, u.color_params.z), vec3<f32>(0.0), vec3<f32>(1.0));
            }
        }
        if (u.color_params.w > 0.0) {
            let hi2 = max(rgb.r, max(rgb.g, rgb.b));
            let lo2 = min(rgb.r, min(rgb.g, rgb.b));
            let ch2 = hi2 - lo2;
            if (ch2 > 1e-6) {
                let sat2 = select(0.0, clamp(ch2 / hi2, 0.0, 1.0), hi2 > 1e-6);
                let hue_b = clamp((rgb.b - max(rgb.r, rgb.g)) / ch2, 0.0, 1.0);
                let mask_b = pow(max(sat2, 1e-6), 1.324) * pow(max(hue_b, 1e-6), 0.370);
                let lum2 = dot(rgb, luma_w);
                rgb = clamp(rgb - vec3<f32>(u.color_params.w * 0.691 * mask_b * lum2), vec3<f32>(0.0), vec3<f32>(1.0));
            }
        }

        if (has_oklab) {
            let lab = linear_srgb_to_oklab(srgb_to_lin(rgb));
            var l_ok = lab.x;
            var a_ok = lab.y;
            var b_ok = lab.z;
            var c_ok = length(vec2<f32>(a_ok, b_ok));
            var h_ok = select(0.0, atan2(b_ok, a_ok), abs(a_ok) + abs(b_ok) > 1e-6);

            if (u.display_flags.z > 0.5 && c_ok > 1e-4) {
                let h_norm = clamp((h_ok + 3.14159265359) * 0.15915494309, 0.0, 1.0);
                let m_adj = sample_lut1d(h_norm, 3.0).rgb;
                let chroma_w = min(1.0, c_ok / 0.12);
                h_ok += m_adj.r;
                c_ok = max(0.0, c_ok * max(0.0, 1.0 + m_adj.g));
                l_ok = clamp(l_ok + m_adj.b * chroma_w * sqrt(max(0.05, l_ok)), 0.0, 1.2);
                a_ok = c_ok * cos(h_ok);
                b_ok = c_ok * sin(h_ok);
            }

            let pt_n = i32(u.pt_header.x + 0.5);
            if (pt_n > 0) {
                var add_dh = 0.0;
                var mul_ds = 0.0;
                var add_dl = 0.0;
                for (var pi = 0; pi < 4; pi++) {
                    if (pi >= pt_n) { break; }
                    let w = eval_pt_weight(l_ok, c_ok, h_ok, u.pt_a[pi], u.pt_b[pi], u.pt_c[pi]);
                    add_dh += u.pt_a[pi].w * w;
                    mul_ds += u.pt_b[pi].x * w;
                    add_dl += u.pt_b[pi].y * w;
                }
                h_ok += add_dh;
                c_ok = max(0.0, c_ok * max(0.0, 1.0 + clamp(mul_ds, -1.0, 2.0)));
                l_ok = clamp(l_ok + add_dl * min(1.0, max(0.15, c_ok / 0.10)), 0.0, 1.2);
                a_ok = c_ok * cos(h_ok);
                b_ok = c_ok * sin(h_ok);
            }

            if (u.grade_shd.w > 0.5) {
                let mid = 0.5 - u.grade_blend_bal.y * 0.25;
                let width = 0.15 + u.grade_blend_bal.x * 0.50;
                let ws = 1.0 - smooth01((l_ok - (mid - width)) / max(0.001, 1.25 * width));
                let wh = smooth01((l_ok - (mid - width * 0.25)) / max(0.001, 1.25 * width));
                let wm = max(0.0, 1.0 - ws - wh);
                let tone_soft = smooth01(l_ok / 0.06) * (1.0 - smooth01((l_ok - 0.92) / 0.08));
                let ab_shift = u.grade_shd.xy * ws + u.grade_mid.xy * wm + u.grade_hlt.xy * wh + u.grade_glb.xy;
                a_ok += ab_shift.x * tone_soft;
                b_ok += ab_shift.y * tone_soft;
                let l_shift = (u.grade_shd.z * ws + u.grade_mid.z * wm + u.grade_hlt.z * wh + u.grade_glb.z) * (l_ok * (1.0 - l_ok) * 3.0 + 0.12);
                l_ok = clamp(l_ok + l_shift, 0.0, 1.2);
            }

            rgb = clamp(lin_to_srgb(oklab_to_linear_srgb(vec3<f32>(l_ok, a_ok, b_ok))), vec3<f32>(0.0), vec3<f32>(1.0));
        }

        if (u.display_flags.w > 0.5) {
            let lum = dot(rgb, luma_w);
            var eff_sat = u.color_params.x;
            let vib = u.color_params.y;
            if (abs(vib) > 0.001) {
                let mx = max(rgb.r, max(rgb.g, rgb.b));
                let mn = min(rgb.r, min(rgb.g, rgb.b));
                let chroma = mx - mn;
                let cur_sat = select(0.0, chroma / mx, mx > 1e-5);
                let low = 1.0 - cur_sat;
                var weight = low * low * 1.35;
                if (vib > 0.0 && chroma > 1e-4) {
                    var hue_unit = 4.0 + (rgb.r - rgb.g) / chroma;
                    if (rgb.r >= rgb.g && rgb.r >= rgb.b) {
                        hue_unit = (rgb.g - rgb.b) / chroma;
                    } else if (rgb.g >= rgb.r && rgb.g >= rgb.b) {
                        hue_unit = 2.0 + (rgb.b - rgb.r) / chroma;
                    }
                    if (hue_unit < 0.0) { hue_unit += 6.0; }
                    var d_hue = abs(hue_unit - 0.417);
                    if (d_hue > 3.0) { d_hue = 6.0 - d_hue; }
                    weight *= (1.0 - 0.58 * exp(-(d_hue * d_hue) / 0.20));
                }
                eff_sat += vib * weight;
            }
            eff_sat = max(0.0, eff_sat);
            rgb = clamp(mix(vec3<f32>(lum), rgb, eff_sat), vec3<f32>(0.0), vec3<f32>(1.0));
        }
    }

    if (u.detail_params.x > 0.5) {
        let det_log = textureSampleLevel(t_detail, samp, in.uv, 0.0).rgb;
        if (abs(u.detail_params.y) > 0.005) {
            let lum = dot(rgb, luma_w);
            let det = det_log.r * (0.07 + 0.19 * lum) * min(1.0, lum * 8.0);
            let tame = 1.0 - 0.60 * smooth01((abs(det) - 0.06) / 0.22);
            let delta = clamp(det, -0.25, 0.25) * u.detail_params.y * 0.85 * tame;
            rgb = clamp(rgb + vec3<f32>(delta), vec3<f32>(0.0), vec3<f32>(1.0));
        }
        if (abs(u.detail_params.z) > 0.003) {
            let lum = dot(rgb, luma_w);
            let det = clamp(det_log.g * (0.07 + 0.19 * lum) * min(1.0, lum * 8.0), -0.35, 0.35);
            let env = 0.35 + 0.65 * clamp(4.0 * lum * (1.0 - lum), 0.0, 1.0);
            rgb = clamp(rgb + vec3<f32>(det * u.detail_params.z * env), vec3<f32>(0.0), vec3<f32>(1.0));
        }
        if (u.detail_params.w > 0.001) {
            let lum = dot(rgb, luma_w);
            let det = det_log.b * (0.07 + 0.19 * lum) * min(1.0, lum * 8.0);
            let abs_det = abs(det);
            let mask_w = select(1.0, smooth01((abs_det - u.shp_params.y * 0.045) / 0.040), u.shp_params.y > 0.005);
            if (mask_w > 1e-4) {
                let clipped = det / (1.0 + abs_det / max(1e-4, u.shp_params.x));
                rgb = clamp(rgb + vec3<f32>(clipped * u.detail_params.w * mask_w), vec3<f32>(0.0), vec3<f32>(1.0));
            }
        }
    }

    if (abs(u.vig_params.x) > 0.001) {
        let full_norm = u.roi_norm_rect.xy + in.uv * u.roi_norm_rect.zw;
        let uv = full_norm * 2.0 - vec2<f32>(1.0);
        let aspect = u.vig_params2.w;
        let vig_sx = 1.0 + (aspect - 1.0) * u.vig_params.w;
        let vig_sy = 1.0 + (1.0 / max(0.05, aspect) - 1.0) * u.vig_params.w;
        let vig_max_s = max(vig_sx, vig_sy);
        let sx = max(1.0, vig_sx) / vig_max_s;
        let sy = max(1.0, vig_sy) / vig_max_s;
        let pwr = u.vig_params2.x;
        let ax = abs(uv.x * sx);
        let ay = abs(uv.y * sy);
        let dist = select(
            pow(max(pow(max(ax, 1e-6), pwr) + pow(max(ay, 1e-6), pwr), 1e-6), 1.0 / pwr),
            sqrt(ax * ax + ay * ay),
            pwr == 2.0
        );
        let t = smooth01((dist - u.vig_params.y) * u.vig_params.z);
        if (t > 1e-4) {
            let vig_amt = u.vig_params.x;
            if (vig_amt < 0.0) {
                var f = 1.0 + vig_amt * t;
                let style = u.vig_params2.z;
                if (style < 0.5 && u.vig_params2.y > 0.001) {
                    let v_lum = dot(rgb, luma_w);
                    f += (1.0 - f) * u.vig_params2.y * smooth01((v_lum - 0.45) / 0.55);
                }
                if (style > 1.5) {
                    rgb = clamp(rgb * max(0.0, 1.0 - (-vig_amt) * t), vec3<f32>(0.0), vec3<f32>(1.0));
                } else if (style > 0.5) {
                    let c_scale = max(0.0, f);
                    let v_lum = dot(rgb, luma_w);
                    let lift_c = 1.0 + (1.0 - c_scale) * 0.25;
                    let nl = v_lum * c_scale;
                    rgb = clamp(vec3<f32>(nl) + (rgb - vec3<f32>(v_lum)) * c_scale * lift_c, vec3<f32>(0.0), vec3<f32>(1.0));
                } else {
                    rgb = clamp(rgb * f, vec3<f32>(0.0), vec3<f32>(1.0));
                }
            } else {
                rgb = clamp(rgb + (vec3<f32>(1.0) - rgb) * (vig_amt * t * 0.85), vec3<f32>(0.0), vec3<f32>(1.0));
            }
        }
    }

    if (u.grain_params.x > 0.001) {
        let lum = dot(rgb, luma_w);
        let vis = smooth01(lum / 0.08) * smooth01((1.0 - lum) / 0.08);
        if (vis > 1e-4) {
            let px_coord = in.uv * u.img_size.xy;
            let gp = (u.roi_pixel_offset.xy + px_coord) * u.grain_params.y;
            let n_coarse = value_noise(gp * 0.75, 11.0);
            let n_fine = value_noise(gp * 1.85, 37.0);
            let n = (n_coarse * u.grain_params.w + n_fine * u.grain_params.z) * 1.85;
            rgb = clamp(rgb + vec3<f32>(u.grain_params.x * vis * n), vec3<f32>(0.0), vec3<f32>(1.0));
        }
    }

    return vec4<f32>(rgb, 1.0);
}
"#;

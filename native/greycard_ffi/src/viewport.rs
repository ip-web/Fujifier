// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright 2024 Fujifier Project / Isidore Paulin
//
// V1.4: the GPU viewport behind ABI 6. A caller hands over the
// CPU-developed picture at the display size (or a 100 % ROI tile), the
// engine's edit names the finish, and the viewport draws it 1:1 into a
// caller-owned RGBA8 buffer. No window handle is involved: the frame is
// read back, so a caller can wrap it in whatever it shows pictures in.
//
// The device is the viewport's own, made once per viewport. Every entry
// point catches a panic, and a device lost comes back as an error, as
// the rest of this ABI does.

use std::ffi::c_char;
use std::panic::{catch_unwind, AssertUnwindSafe};

use greycard_core::image::WorkingImage;
use greycard_gpu::wgpu as gpu;
use greycard_render::finish::{Baseline, Source};
use greycard_render::halves::Halves;
use greycard_viewport::render::{Renderer, View};

use crate::{set_error, GcEngine, GC_ABI_VERSION, GC_ERR_INVALID_ARGUMENT, GC_ERR_IO};

/// `GC_ERR_NOT_IMPLEMENTED`: no adapter, or the shader did not compile.
pub const GC_ERR_VIEWPORT_UNAVAILABLE: i32 = 2;

/// `GcViewportCapsRequest::flags`: ask for the software adapter, so a
/// test can hold the fallback to what a device without a working GPU
/// says.
pub const GC_VIEWPORT_FORCE_SOFTWARE: u32 = 1;

/// The control groups the viewport draws live while a slider moves.
pub const GC_VIEWPORT_LIVE_EXPOSURE: u32 = 1 << 0;
pub const GC_VIEWPORT_LIVE_TONE: u32 = 1 << 1;
pub const GC_VIEWPORT_LIVE_WHITE_BALANCE: u32 = 1 << 2;
pub const GC_VIEWPORT_LIVE_COLOR: u32 = 1 << 3;
pub const GC_VIEWPORT_LIVE_MIXER: u32 = 1 << 4;
pub const GC_VIEWPORT_LIVE_CURVES: u32 = 1 << 5;
pub const GC_VIEWPORT_LIVE_GRADING: u32 = 1 << 6;
pub const GC_VIEWPORT_LIVE_BW: u32 = 1 << 7;
pub const GC_VIEWPORT_LIVE_VIGNETTE: u32 = 1 << 8;
pub const GC_VIEWPORT_LIVE_GRAIN: u32 = 1 << 9;
pub const GC_VIEWPORT_LIVE_GEOMETRY: u32 = 1 << 10;
pub const GC_VIEWPORT_LIVE_OUTPUT_SHARPEN: u32 = 1 << 11;
/// Color Chrome and FX Blue ride the shader's Fujifilm stage on the
/// encoded LUT output, so a drag draws them live.
pub const GC_VIEWPORT_LIVE_COLOR_CHROME: u32 = 1 << 12;
pub const GC_VIEWPORT_LIVE_CONTROLS: u32 = GC_VIEWPORT_LIVE_EXPOSURE
    | GC_VIEWPORT_LIVE_TONE
    | GC_VIEWPORT_LIVE_WHITE_BALANCE
    | GC_VIEWPORT_LIVE_COLOR
    | GC_VIEWPORT_LIVE_MIXER
    | GC_VIEWPORT_LIVE_CURVES
    | GC_VIEWPORT_LIVE_GRADING
    | GC_VIEWPORT_LIVE_BW
    | GC_VIEWPORT_LIVE_VIGNETTE
    | GC_VIEWPORT_LIVE_GRAIN
    | GC_VIEWPORT_LIVE_GEOMETRY
    | GC_VIEWPORT_LIVE_OUTPUT_SHARPEN
    | GC_VIEWPORT_LIVE_COLOR_CHROME;

/// The control groups that wait for the CPU: the last cached detail
/// result is frozen during the drag and refreshed on release.
pub const GC_VIEWPORT_FROZEN_TEXTURE: u32 = 1 << 0;
pub const GC_VIEWPORT_FROZEN_CLARITY: u32 = 1 << 1;
pub const GC_VIEWPORT_FROZEN_STRUCTURE: u32 = 1 << 2;
pub const GC_VIEWPORT_FROZEN_DEHAZE: u32 = 1 << 3;
pub const GC_VIEWPORT_FROZEN_DEFRINGE: u32 = 1 << 4;
pub const GC_VIEWPORT_FROZEN_DENOISE: u32 = 1 << 5;
pub const GC_VIEWPORT_FROZEN_HOT_PIXELS: u32 = 1 << 6;
pub const GC_VIEWPORT_FROZEN_CAPTURE_SHARPEN: u32 = 1 << 7;
pub const GC_VIEWPORT_FROZEN_LENS: u32 = 1 << 8;
pub const GC_VIEWPORT_FROZEN_MASKS: u32 = 1 << 9;
pub const GC_VIEWPORT_FROZEN_RETOUCH: u32 = 1 << 10;
/// The ACROS colour filter is part of the develop, not the shader:
/// the drag keeps the last developed source and the release pass
/// refreshes it.
pub const GC_VIEWPORT_FROZEN_ACROS: u32 = 1 << 11;
pub const GC_VIEWPORT_FROZEN_CONTROLS: u32 = GC_VIEWPORT_FROZEN_TEXTURE
    | GC_VIEWPORT_FROZEN_CLARITY
    | GC_VIEWPORT_FROZEN_STRUCTURE
    | GC_VIEWPORT_FROZEN_DEHAZE
    | GC_VIEWPORT_FROZEN_DEFRINGE
    | GC_VIEWPORT_FROZEN_DENOISE
    | GC_VIEWPORT_FROZEN_HOT_PIXELS
    | GC_VIEWPORT_FROZEN_CAPTURE_SHARPEN
    | GC_VIEWPORT_FROZEN_LENS
    | GC_VIEWPORT_FROZEN_MASKS
    | GC_VIEWPORT_FROZEN_RETOUCH
    | GC_VIEWPORT_FROZEN_ACROS;

#[repr(C)]
pub struct GcViewportCapsRequest {
    pub struct_size: u32,
    pub abi_version: u32,
    pub flags: u32,
    pub reserved: u32,
}

#[repr(C)]
pub struct GcViewportCaps {
    pub struct_size: u32,
    pub abi_version: u32,
    /// A device and queue were made.
    pub adapter_present: u32,
    /// The adapter's limits hold the viewport's textures and buffers.
    pub limits_adequate: u32,
    /// `viewport.wgsl` and its passes compiled.
    pub shader_compiled: u32,
    pub reserved: u32,
    pub max_texture_2d: u32,
    pub max_texture_3d: u32,
    pub max_bind_group_bindings: u32,
    pub max_storage_buffers: u32,
    /// The control groups a drag draws live, and the ones that wait for
    /// the CPU (`GC_VIEWPORT_LIVE_*` and `GC_VIEWPORT_FROZEN_*`): the
    /// split the host binds its controls to, not a platform check.
    pub live_controls: u32,
    pub frozen_controls: u32,
    pub adapter_name: [u8; 128],
    pub backend: [u8; 32],
}

#[repr(C)]
pub struct GcViewportSource {
    pub struct_size: u32,
    pub abi_version: u32,
    pub width: u32,
    pub height: u32,
    /// 0 the display-size picture, 1 a 100 % ROI tile.
    pub role: u32,
    pub reserved: u32,
}

#[repr(C)]
pub struct GcViewportView {
    pub struct_size: u32,
    pub abi_version: u32,
    pub target_width: u32,
    pub target_height: u32,
    /// Target pixels a source pixel; 0 or negative reads as 1.
    pub zoom: f32,
    /// Target pixels of the frame's center.
    pub center_x: f32,
    pub center_y: f32,
    pub reserved: u32,
}

#[repr(C)]
pub struct GcViewportInfo {
    pub struct_size: u32,
    pub abi_version: u32,
    pub required_size: u64,
    pub width: u32,
    pub height: u32,
    pub stride: u32,
    pub format: u32,
}

#[repr(C)]
pub struct GcViewportMemory {
    pub struct_size: u32,
    pub abi_version: u32,
    pub source_bytes: u64,
    pub target_bytes: u64,
    pub lut_bytes: u64,
    pub transfer_bytes: u64,
    pub total_bytes: u64,
}

/// What a viewport holds: its own device, the renderer with the picture
/// and the tables resident, and the view it last drew.
pub struct GcViewport {
    /// The device and queue live on inside the renderer.
    renderer: Renderer,
    source: Option<(u32, u32)>,
    target: (u32, u32),
    zoom: f32,
    center: (f32, f32),
    /// The Fujifilm table's nodes in the last draw, 0 when it named none.
    lut_nodes: u32,
}

fn write_name<const N: usize>(dst: &mut [u8; N], value: &str) {
    let bytes = value.as_bytes();
    let n = bytes.len().min(N - 1);
    dst[..n].copy_from_slice(&bytes[..n]);
    dst[n] = 0;
}

fn device_of(force_fallback: bool) -> Result<(gpu::Device, gpu::Queue, String, String), String> {
    let instance = greycard_gpu::instance();
    let adapter = pollster::block_on(instance.request_adapter(&gpu::RequestAdapterOptions {
        power_preference: gpu::PowerPreference::HighPerformance,
        force_fallback_adapter: force_fallback,
        ..Default::default()
    }))
    .map_err(|e| format!("no GPU adapter: {e}"))?;
    let info = adapter.get_info();
    let (device, queue) = pollster::block_on(adapter.request_device(&gpu::DeviceDescriptor {
        label: Some("fujify viewport"),
        ..Default::default()
    }))
    .map_err(|e| format!("request device: {e}"))?;
    Ok((device, queue, info.name, format!("{:?}", info.backend)))
}

/// Build the renderer under error scopes, so a shader that will not
/// compile comes back as an error rather than the device's panic.
fn renderer_of(device: &gpu::Device, queue: &gpu::Queue) -> Result<Renderer, String> {
    let validation = device.push_error_scope(gpu::ErrorFilter::Validation);
    let memory = device.push_error_scope(gpu::ErrorFilter::OutOfMemory);
    let internal = device.push_error_scope(gpu::ErrorFilter::Internal);
    let built = catch_unwind(AssertUnwindSafe(|| Renderer::new(device, queue)));
    let caught = [
        pollster::block_on(internal.pop()),
        pollster::block_on(memory.pop()),
        pollster::block_on(validation.pop()),
    ]
    .into_iter()
    .flatten()
    .next();
    match (built, caught) {
        (_, Some(error)) => Err(format!("viewport pipeline: {error}")),
        (Err(_), None) => Err("viewport pipeline: panicked".into()),
        (Ok(renderer), None) => Ok(renderer),
    }
}

fn view_of(viewport: &GcViewport, engine: &GcEngine) -> View {
    let (edit, fujifilm, base_lift) = crate::preview::current(engine);
    let (sw, sh) = viewport.source.unwrap_or((1, 1));
    let mut view = View::with_look(&edit);
    view.source = Source::Scene(Baseline::of_stops(0.0));
    // Fujify's absolute exposure (its base lift) is the light's
    // exposure, as `preview::build_baked` adds it for the CPU finish.
    view.light.exposure += base_lift;
    // The source is the developed display picture already: no geometry
    // or white balance is applied again, and the display curve is the
    // per-channel one the Fujifilm stage takes the place of.
    view.center = viewport.center;
    view.plane = (sw as f32, sh as f32);
    view.frame_size = (sw as f32, sh as f32);
    view.frame_origin = (0.0, 0.0);
    view.zoom = viewport.zoom;
    view.pixel = 1.0 / viewport.zoom.max(1e-6);
    view.display_curve = greycard_edit::DisplayCurve::Channels;
    view.fujifilm = crate::preview::fujifilm_finish(engine, fujifilm);
    view
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_viewport_capability(
    request: *const GcViewportCapsRequest,
    out: *mut GcViewportCaps,
    error: *mut c_char,
    error_len: usize,
) -> i32 {
    let result = catch_unwind(AssertUnwindSafe(|| {
        if out.is_null() {
            unsafe { set_error(error, error_len, "out is null") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        let (flags, abi_ok) = if request.is_null() {
            (0u32, true)
        } else {
            let r = unsafe { &*request };
            (r.flags, r.abi_version == GC_ABI_VERSION)
        };
        if !abi_ok {
            unsafe { set_error(error, error_len, "unsupported ABI version") };
            return crate::GC_ERR_ABI;
        }
        let mut caps = GcViewportCaps {
            struct_size: std::mem::size_of::<GcViewportCaps>() as u32,
            abi_version: GC_ABI_VERSION,
            adapter_present: 0,
            limits_adequate: 0,
            shader_compiled: 0,
            reserved: 0,
            max_texture_2d: 0,
            max_texture_3d: 0,
            max_bind_group_bindings: 0,
            max_storage_buffers: 0,
            live_controls: GC_VIEWPORT_LIVE_CONTROLS,
            frozen_controls: GC_VIEWPORT_FROZEN_CONTROLS,
            adapter_name: [0; 128],
            backend: [0; 32],
        };
        write_name(&mut caps.adapter_name, "none");
        match device_of(flags & GC_VIEWPORT_FORCE_SOFTWARE != 0) {
            Ok((device, queue, name, backend)) => {
                let limits = device.limits();
                caps.adapter_present = 1;
                caps.max_texture_2d = limits.max_texture_dimension_2d;
                caps.max_texture_3d = limits.max_texture_dimension_3d;
                caps.max_bind_group_bindings = limits.max_bindings_per_bind_group;
                caps.max_storage_buffers = limits.max_storage_buffers_per_shader_stage;
                caps.limits_adequate = u32::from(
                    limits.max_texture_dimension_2d >= 2048
                        && limits.max_texture_dimension_3d >= 65
                        && limits.max_storage_buffers_per_shader_stage >= 5
                        && limits.max_uniform_buffer_binding_size >= 4096,
                );
                write_name(&mut caps.adapter_name, &name);
                write_name(&mut caps.backend, &backend);
                match renderer_of(&device, &queue) {
                    Ok(_) => caps.shader_compiled = 1,
                    Err(e) => unsafe { set_error(error, error_len, &e) },
                }
            }
            Err(e) => unsafe { set_error(error, error_len, &e) },
        }
        unsafe { *out = caps };
        crate::GC_OK
    }));
    result.unwrap_or_else(|_| {
        unsafe { set_error(error, error_len, "panic in gc_viewport_capability") };
        crate::GC_ERR_PANIC
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_viewport_create(
    engine: *mut GcEngine,
    out: *mut *mut GcViewport,
    error: *mut c_char,
    error_len: usize,
) -> i32 {
    let result = catch_unwind(AssertUnwindSafe(|| {
        if out.is_null() {
            unsafe { set_error(error, error_len, "out is null") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        let _ = engine;
        let (device, queue, _name, _backend) = match device_of(false) {
            Ok(d) => d,
            Err(e) => {
                unsafe { set_error(error, error_len, &e) };
                return GC_ERR_VIEWPORT_UNAVAILABLE;
            }
        };
        let renderer = match renderer_of(&device, &queue) {
            Ok(r) => r,
            Err(e) => {
                unsafe { set_error(error, error_len, &e) };
                return GC_ERR_VIEWPORT_UNAVAILABLE;
            }
        };
        let viewport = Box::new(GcViewport {
            renderer,
            source: None,
            target: (1, 1),
            zoom: 1.0,
            center: (0.0, 0.0),
            lut_nodes: 0,
        });
        unsafe { *out = Box::into_raw(viewport) };
        crate::GC_OK
    }));
    result.unwrap_or_else(|_| {
        unsafe { set_error(error, error_len, "panic in gc_viewport_create") };
        crate::GC_ERR_PANIC
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_viewport_destroy(viewport: *mut GcViewport) {
    if !viewport.is_null() {
        unsafe { drop(Box::from_raw(viewport)) };
    }
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_viewport_set_source(
    viewport: *mut GcViewport,
    desc: *const GcViewportSource,
    rgb: *const f32,
    len: usize,
    error: *mut c_char,
    error_len: usize,
) -> i32 {
    let result = catch_unwind(AssertUnwindSafe(|| {
        if viewport.is_null() || desc.is_null() || rgb.is_null() {
            unsafe { set_error(error, error_len, "viewport, desc or rgb is null") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        let d = unsafe { &*desc };
        if d.abi_version != GC_ABI_VERSION {
            unsafe { set_error(error, error_len, "unsupported ABI version") };
            return crate::GC_ERR_ABI;
        }
        if d.width == 0 || d.height == 0 {
            unsafe { set_error(error, error_len, "source size must be non-zero") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        let required = d.width as usize * d.height as usize * 3;
        if len < required {
            unsafe { set_error(error, error_len, "source buffer is too small") };
            return crate::GC_ERR_BUFFER_TOO_SMALL;
        }
        let data = unsafe { std::slice::from_raw_parts(rgb, required) }.to_vec();
        let image = match WorkingImage::from_data(d.width as usize, d.height as usize, data) {
            Ok(i) => i,
            Err(e) => {
                unsafe { set_error(error, error_len, &e.to_string()) };
                return GC_ERR_INVALID_ARGUMENT;
            }
        };
        let viewport = unsafe { &mut *viewport };
        viewport.renderer.upload(&Halves::from_image(&image, None));
        viewport.source = Some((d.width, d.height));
        viewport.target = (d.width, d.height);
        viewport.zoom = 1.0;
        viewport.center = (d.width as f32 / 2.0, d.height as f32 / 2.0);
        unsafe { set_error(error, error_len, "") };
        crate::GC_OK
    }));
    result.unwrap_or_else(|_| {
        unsafe { set_error(error, error_len, "panic in gc_viewport_set_source") };
        crate::GC_ERR_PANIC
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_viewport_set_view(
    viewport: *mut GcViewport,
    desc: *const GcViewportView,
    error: *mut c_char,
    error_len: usize,
) -> i32 {
    let result = catch_unwind(AssertUnwindSafe(|| {
        if viewport.is_null() || desc.is_null() {
            unsafe { set_error(error, error_len, "viewport or desc is null") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        let d = unsafe { &*desc };
        if d.abi_version != GC_ABI_VERSION {
            unsafe { set_error(error, error_len, "unsupported ABI version") };
            return crate::GC_ERR_ABI;
        }
        if d.target_width == 0 || d.target_height == 0 {
            unsafe { set_error(error, error_len, "target size must be non-zero") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        let viewport = unsafe { &mut *viewport };
        viewport.target = (d.target_width, d.target_height);
        viewport.zoom = if d.zoom.is_finite() && d.zoom > 0.0 {
            d.zoom
        } else {
            1.0
        };
        viewport.center = (
            if d.center_x.is_finite() {
                d.center_x
            } else {
                viewport.source.map_or(0.5, |(w, _)| w as f32 / 2.0)
            },
            if d.center_y.is_finite() {
                d.center_y
            } else {
                viewport.source.map_or(0.5, |(_, h)| h as f32 / 2.0)
            },
        );
        crate::GC_OK
    }));
    result.unwrap_or_else(|_| {
        unsafe { set_error(error, error_len, "panic in gc_viewport_set_view") };
        crate::GC_ERR_PANIC
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_viewport_render(
    viewport: *mut GcViewport,
    engine: *mut GcEngine,
    dst: *mut u8,
    dst_len: usize,
    out_info: *mut GcViewportInfo,
    error: *mut c_char,
    error_len: usize,
) -> i32 {
    let result = catch_unwind(AssertUnwindSafe(|| {
        if viewport.is_null() || engine.is_null() {
            unsafe { set_error(error, error_len, "viewport or engine is null") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        let viewport = unsafe { &mut *viewport };
        let Some((sw, sh)) = viewport.source else {
            unsafe { set_error(error, error_len, "no source has been set") };
            return GC_ERR_INVALID_ARGUMENT;
        };
        let (tw, th) = viewport.target;
        let required = tw as u64 * th as u64 * 4;
        let info = GcViewportInfo {
            struct_size: std::mem::size_of::<GcViewportInfo>() as u32,
            abi_version: GC_ABI_VERSION,
            required_size: required,
            width: tw,
            height: th,
            stride: tw * 4,
            format: 1, // RGBA8
        };
        if !out_info.is_null() {
            unsafe { *out_info = info };
        }
        if dst.is_null() {
            unsafe { set_error(error, error_len, "destination buffer is null") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        if (dst_len as u64) < required {
            unsafe { set_error(error, error_len, "destination buffer is too small") };
            return crate::GC_ERR_BUFFER_TOO_SMALL;
        }
        let engine = unsafe { &*engine };
        let view = view_of(viewport, engine);
        viewport.lut_nodes = view
            .fujifilm
            .as_ref()
            .map_or(0, |f| f.lut().size as u32);
        let _ = (sw, sh);
        let (target, _) = viewport.renderer.render(tw, th, &view);
        let frame = match viewport.renderer.read_back(&target) {
            Ok(f) => f,
            Err(e) => {
                unsafe { set_error(error, error_len, &format!("viewport read back: {e}")) };
                return GC_ERR_IO;
            }
        };
        let bytes = frame.as_raw();
        unsafe {
            std::ptr::copy_nonoverlapping(bytes.as_ptr(), dst, bytes.len());
        }
        crate::GC_OK
    }));
    result.unwrap_or_else(|_| {
        unsafe { set_error(error, error_len, "panic in gc_viewport_render") };
        crate::GC_ERR_PANIC
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_viewport_memory(
    viewport: *mut GcViewport,
    out: *mut GcViewportMemory,
) -> i32 {
    let result = catch_unwind(AssertUnwindSafe(|| {
        if viewport.is_null() || out.is_null() {
            return GC_ERR_INVALID_ARGUMENT;
        }
        let viewport = unsafe { &*viewport };
        let source_bytes = viewport
            .source
            .map_or(0, |(w, h)| w as u64 * h as u64 * 8);
        let target_bytes = viewport.target.0 as u64 * viewport.target.1 as u64 * 4;
        let lut_bytes = if viewport.lut_nodes == 0 {
            0
        } else {
            let n = viewport.lut_nodes as u64;
            n * n * n * 16
        };
        let transfer_bytes =
            3 * (greycard_render::fujifilm::TRANSFER_TABLE_SIZE as u64 + 1) * 4;
        unsafe {
            *out = GcViewportMemory {
                struct_size: std::mem::size_of::<GcViewportMemory>() as u32,
                abi_version: GC_ABI_VERSION,
                source_bytes,
                target_bytes,
                lut_bytes,
                transfer_bytes,
                total_bytes: source_bytes + target_bytes + lut_bytes + transfer_bytes,
            }
        };
        crate::GC_OK
    }));
    result.unwrap_or(crate::GC_ERR_PANIC)
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::{gc_abi_version, gc_debug_finish, gc_edit_set_json, gc_engine_create,
        gc_engine_destroy, gc_lut_set, GcDebugImageDesc, GcDebugImageInfo};

    fn error_text(buffer: &[u8]) -> String {
        let len = buffer.iter().position(|b| *b == 0).unwrap_or(buffer.len());
        String::from_utf8_lossy(&buffer[..len]).into_owned()
    }

    fn cube_17() -> String {
        let n = 17usize;
        let max = (n - 1) as f32;
        let mut text = format!("LUT_3D_SIZE {n}\n");
        for b in 0..n {
            for g in 0..n {
                for r in 0..n {
                    let (r, g, b) = (r as f32 / max, g as f32 / max, b as f32 / max);
                    text.push_str(&format!(
                        "{:.6} {:.6} {:.6}\n",
                        0.15 + 0.8 * (0.7 * r + 0.2 * g + 0.1 * b),
                        0.10 + 0.85 * (0.2 * r + 0.6 * g + 0.2 * b),
                        0.05 + 0.9 * (0.1 * r + 0.3 * g + 0.6 * b)
                    ));
                }
            }
        }
        text
    }

    fn scene(w: usize, h: usize) -> Vec<f32> {
        let mut data = Vec::with_capacity(w * h * 3);
        for y in 0..h {
            for x in 0..w {
                let u = (x as f32 + 0.5) / w as f32;
                let v = (y as f32 + 0.5) / h as f32;
                let t = u * std::f32::consts::TAU;
                let base = 0.02 + 0.85 * v;
                data.extend_from_slice(&[
                    base * (0.55 + 0.45 * t.cos()),
                    base * (0.55 + 0.45 * (t + 2.1).cos()),
                    base * (0.55 + 0.45 * (t + 4.2).cos()),
                ]);
            }
        }
        // The GPU holds the picture in half floats; the CPU reference
        // is handed the same rounding, so the two implementations are
        // what is compared.
        data.into_iter()
            .map(|v| half::f16::from_f32(v).to_f32())
            .collect()
    }

    fn capabilities(force_software: bool) -> (u32, u32, u32, String) {
        let request = GcViewportCapsRequest {
            struct_size: std::mem::size_of::<GcViewportCapsRequest>() as u32,
            abi_version: GC_ABI_VERSION,
            flags: if force_software { GC_VIEWPORT_FORCE_SOFTWARE } else { 0 },
            reserved: 0,
        };
        let mut caps = GcViewportCaps {
            struct_size: 0,
            abi_version: 0,
            adapter_present: 0,
            limits_adequate: 0,
            shader_compiled: 0,
            reserved: 0,
            max_texture_2d: 0,
            max_texture_3d: 0,
            max_bind_group_bindings: 0,
            max_storage_buffers: 0,
            live_controls: GC_VIEWPORT_LIVE_CONTROLS,
            frozen_controls: GC_VIEWPORT_FROZEN_CONTROLS,
            adapter_name: [0; 128],
            backend: [0; 32],
        };
        let mut error = [0u8; 512];
        let code = unsafe {
            gc_viewport_capability(&request, &mut caps, error.as_mut_ptr().cast(), error.len())
        };
        assert_eq!(code, crate::GC_OK, "capability: {}", error_text(&error));
        assert_eq!(caps.live_controls.count_ones(), 13, "the live controls");
        assert_eq!(caps.frozen_controls.count_ones(), 12, "the frozen controls");
        let end = caps.adapter_name.iter().position(|b| *b == 0).unwrap_or(128);
        let name = String::from_utf8_lossy(&caps.adapter_name[..end]).into_owned();
        (caps.adapter_present, caps.limits_adequate, caps.shader_compiled, name)
    }

    /// The CPU finish on a synthetic picture, with no viewport at all:
    /// the draft path a device without a working GPU keeps.
    fn cpu_finish_still_works() {
        let mut error = [0u8; 512];
        let mut engine: *mut crate::GcEngine = std::ptr::null_mut();
        assert_eq!(
            unsafe {
                gc_engine_create(
                    std::ptr::null(),
                    &mut engine,
                    error.as_mut_ptr().cast(),
                    error.len(),
                )
            },
            crate::GC_OK,
            "{}",
            error_text(&error)
        );
        let (w, h) = (16usize, 12usize);
        let source = scene(w, h);
        let desc = GcDebugImageDesc {
            struct_size: std::mem::size_of::<GcDebugImageDesc>() as u32,
            abi_version: GC_ABI_VERSION,
            width: w as u32,
            height: h as u32,
            roi_x: 0,
            roi_y: 0,
            roi_width: 0,
            roi_height: 0,
            format: 2,
            reserved: 0,
        };
        let mut info = GcDebugImageInfo {
            struct_size: 0,
            abi_version: 0,
            required_size: 0,
            width: 0,
            height: 0,
            stride: 0,
            format: 0,
        };
        let mut cpu = vec![0f32; w * h * 3];
        assert_eq!(
            unsafe {
                gc_debug_finish(
                    engine,
                    &desc,
                    source.as_ptr(),
                    source.len(),
                    cpu.as_mut_ptr(),
                    cpu.len(),
                    &mut info,
                    error.as_mut_ptr().cast(),
                    error.len(),
                )
            },
            crate::GC_OK,
            "CPU finish: {}",
            error_text(&error)
        );
        unsafe { gc_engine_destroy(engine) };
    }

    #[test]
    fn the_abi_and_the_fallback_are_honest() {
        assert_eq!(gc_abi_version(), crate::GC_ABI_VERSION);
        let (present, _adequate, compiled, name) = capabilities(false);
        eprintln!("viewport capability: adapter {present} {name}, shader {compiled}");
        let (sw_present, _sw_adequate, sw_compiled, sw_name) = capabilities(true);
        eprintln!(
            "software adapter: present {sw_present} {sw_name}, shader {sw_compiled}"
        );
        let mut viewport: *mut GcViewport = std::ptr::null_mut();
        let mut error = [0u8; 512];
        let code = unsafe {
            gc_viewport_create(
                std::ptr::null_mut(),
                &mut viewport,
                error.as_mut_ptr().cast(),
                error.len(),
            )
        };
        if present == 0 || compiled == 0 {
            assert_eq!(code, GC_ERR_VIEWPORT_UNAVAILABLE, "{}", error_text(&error));
            cpu_finish_still_works();
            eprintln!(
                "SKIPPED: no usable viewport adapter ({}); gc_viewport_create refused \
                 with '{}' and the CPU finish still works",
                if present == 0 { "no adapter" } else { "shader did not compile" },
                error_text(&error)
            );
        } else {
            assert_eq!(code, crate::GC_OK, "{}", error_text(&error));
            if !viewport.is_null() {
                unsafe { gc_viewport_destroy(viewport) };
            }
        }
    }

    #[test]
    fn a_render_is_the_cpu_finish_to_one_code() {
        let (present, _adequate, compiled, _name) = capabilities(false);
        if present == 0 || compiled == 0 {
            eprintln!("SKIPPED: no usable viewport adapter");
            return;
        }
        let mut error = [0u8; 512];
        let mut engine: *mut crate::GcEngine = std::ptr::null_mut();
        let code = unsafe {
            gc_engine_create(
                std::ptr::null(),
                &mut engine,
                error.as_mut_ptr().cast(),
                error.len(),
            )
        };
        assert_eq!(code, crate::GC_OK, "{}", error_text(&error));
        let cube = cube_17();
        let code = unsafe {
            gc_lut_set(engine, 2, cube.as_ptr(), cube.len(), error.as_mut_ptr().cast(), error.len())
        };
        assert_eq!(code, crate::GC_OK, "LUT: {}", error_text(&error));

        let mut edit = greycard_edit::Edit::default();
        edit.light.exposure = 0.4;
        edit.light.tone.contrast = 1.1;
        edit.light.tone.highlights = -0.4;
        edit.color.saturation = 0.25;
        edit.curves.rgb = vec![[0.0, 0.0], [0.5, 0.54], [1.0, 1.0]];
        edit.vignette.amount = -0.5;
        edit.grain.amount = 0.4;
        edit.output_sharpen.enabled = true;
        edit.output_sharpen.amount = 0.6;
        let mut json = edit.to_json();
        json.pop();
        json.push_str(
            ",\"fujifilm\":{\"lut_kind\":2,\"strength\":1.0,\"preserve_hue\":true,\
             \"color_chrome\":{\"strength\":0.437,\"fx_blue\":1.0}}}",
        );
        let code = unsafe {
            gc_edit_set_json(
                engine,
                json.as_ptr().cast(),
                json.len(),
                error.as_mut_ptr().cast(),
                error.len(),
            )
        };
        assert_eq!(code, crate::GC_OK, "edit: {}", error_text(&error));

        let (w, h) = (64usize, 48usize);
        let source = scene(w, h);
        let desc = GcDebugImageDesc {
            struct_size: std::mem::size_of::<GcDebugImageDesc>() as u32,
            abi_version: GC_ABI_VERSION,
            width: w as u32,
            height: h as u32,
            roi_x: 0,
            roi_y: 0,
            roi_width: 0,
            roi_height: 0,
            format: 2,
            reserved: 0,
        };
        let mut info = GcDebugImageInfo {
            struct_size: 0,
            abi_version: 0,
            required_size: 0,
            width: 0,
            height: 0,
            stride: 0,
            format: 0,
        };
        let mut cpu = vec![0f32; w * h * 3];
        let code = unsafe {
            gc_debug_finish(
                engine,
                &desc,
                source.as_ptr(),
                source.len(),
                cpu.as_mut_ptr(),
                cpu.len(),
                &mut info,
                error.as_mut_ptr().cast(),
                error.len(),
            )
        };
        assert_eq!(code, crate::GC_OK, "finish: {}", error_text(&error));

        let mut viewport: *mut GcViewport = std::ptr::null_mut();
        let code = unsafe {
            gc_viewport_create(engine, &mut viewport, error.as_mut_ptr().cast(), error.len())
        };
        assert_eq!(code, crate::GC_OK, "create: {}", error_text(&error));
        let src = GcViewportSource {
            struct_size: std::mem::size_of::<GcViewportSource>() as u32,
            abi_version: GC_ABI_VERSION,
            width: w as u32,
            height: h as u32,
            role: 0,
            reserved: 0,
        };
        let code = unsafe {
            gc_viewport_set_source(
                viewport,
                &src,
                source.as_ptr(),
                source.len(),
                error.as_mut_ptr().cast(),
                error.len(),
            )
        };
        assert_eq!(code, crate::GC_OK, "source: {}", error_text(&error));
        let mut pixels = vec![0u8; w * h * 4];
        let mut out = GcViewportInfo {
            struct_size: 0,
            abi_version: 0,
            required_size: 0,
            width: 0,
            height: 0,
            stride: 0,
            format: 0,
        };
        let code = unsafe {
            gc_viewport_render(
                viewport,
                engine,
                pixels.as_mut_ptr(),
                pixels.len(),
                &mut out,
                error.as_mut_ptr().cast(),
                error.len(),
            )
        };
        assert_eq!(code, crate::GC_OK, "render: {}", error_text(&error));
        assert_eq!(out.required_size, (w * h * 4) as u64);

        let mut memory = GcViewportMemory {
            struct_size: 0,
            abi_version: 0,
            source_bytes: 0,
            target_bytes: 0,
            lut_bytes: 0,
            transfer_bytes: 0,
            total_bytes: 0,
        };
        assert_eq!(unsafe { gc_viewport_memory(viewport, &mut memory) }, crate::GC_OK);
        eprintln!(
            "viewport memory: source {} B, target {} B, LUT {} B, tables {} B",
            memory.source_bytes, memory.target_bytes, memory.lut_bytes, memory.transfer_bytes
        );
        assert!(memory.lut_bytes > 0);

        let mut max = 0i32;
        let mut sum = 0i64;
        for i in 0..w * h {
            for k in 0..3 {
                let code = (cpu[i * 3 + k].clamp(0.0, 1.0) * 255.0 + 0.5) as u8;
                let d = (pixels[i * 4 + k] as i32 - code as i32).abs();
                max = max.max(d);
                sum += d as i64;
            }
        }
        eprintln!(
            "viewport against gc_debug_finish: max {max} codes, mean {:.3}",
            sum as f64 / (w * h * 3) as f64
        );
        unsafe {
            gc_viewport_destroy(viewport);
            gc_engine_destroy(engine);
        }
        assert!(max <= 1, "viewport differs from the CPU finish by {max} codes");
    }
}


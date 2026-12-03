// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright 2024 Fujifier Project / Isidore Paulin
//
// S10 skeleton: open + metadata only. Rendering is deliberately not
// implemented yet. The boundary is zero-copy for caller buffers: preview
// pixels are written into the caller's buffer, never into an internal copy.

use std::collections::HashMap;
use std::ffi::{c_char, c_void, CStr};
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::path::PathBuf;
use std::sync::{Arc, Mutex};

use greycard_core::color::{
    profile_from_calibrations, profile_from_frame, resolve_white_balance, Profile,
};
use greycard_core::decode::decode_path_with_metadata;
use greycard_core::develop::DevelopSettings;
use greycard_core::develop::reduced::develop_reduced_by;
use greycard_core::image::WorkingImage;
use greycard_core::raw::{Calibration, Orientation, RawFrame, Samples, SensorLayout};
use greycard_core::{CameraProfile, TempTint, WhiteBalance, WhitePoint};
use greycard_edit::Edit;
use greycard_render::fujifilm::{FujifilmFinish, Lut3D, encode_flog2};

mod debug_stage;
mod preview;

pub const GC_ABI_VERSION: u32 = 1;
pub const GC_PING: i32 = 0x5049_4E47;

pub const GC_OK: i32 = 0;
pub const GC_ERR_INVALID_ARGUMENT: i32 = 1;
pub const GC_ERR_NOT_IMPLEMENTED: i32 = 2;
pub const GC_ERR_BUFFER_TOO_SMALL: i32 = 3;
pub const GC_ERR_PANIC: i32 = 4;
pub const GC_ERR_IO: i32 = 5;
pub const GC_ERR_ABI: i32 = 6;

pub const GC_PIXEL_BGRA8: u32 = 1;
/// Diagnostic only (S14): interleaved f32 RGB in the working space,
/// linear Rec.2020.
pub const GC_PIXEL_F32_RGB_LINEAR_WORKING: u32 = 2;
/// Diagnostic only (S14): interleaved f32 RGB, sRGB encoded.
pub const GC_PIXEL_F32_RGB_SRGB: u32 = 3;

/// S22: the default cap on a full open's detail-stage cache. One 24 MP
/// working picture (288 MB) fits; a 45 MP one (1.08 GB) does not and is
/// not kept.
pub const GC_DEFAULT_DETAIL_CACHE_BUDGET_BYTES: u64 = 512 * 1024 * 1024;

#[repr(C)]
pub struct GcEngineOptions {
    pub struct_size: u32,
    pub abi_version: u32,
    pub flags: u32,
    pub reserved: u32,
}

#[repr(C)]
pub struct GcOpenOptions {
    pub struct_size: u32,
    pub abi_version: u32,
    pub max_edge: u32,
    pub decode_full: u32,
    pub display_edge: u32,
    pub reserved: u32,
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct GcImageInfo {
    pub struct_size: u32,
    pub abi_version: u32,
    pub full_width: u32,
    pub full_height: u32,
    pub display_width: u32,
    pub display_height: u32,
    pub orientation: u32,
    pub is_monochrome: u32,
    pub has_full_resolution: u32,
    pub baseline_exposure: f32,
    pub as_shot_kelvin: f32,
    pub as_shot_tint: f32,
    pub make: [u8; 64],
    pub model: [u8; 64],
}

#[repr(C)]
pub struct GcPreviewDesc {
    pub struct_size: u32,
    pub abi_version: u32,
    pub target_width: u32,
    pub target_height: u32,
    pub roi_x: u32,
    pub roi_y: u32,
    pub roi_width: u32,
    pub roi_height: u32,
    pub format: u32,
    pub generation: u64,
}

#[repr(C)]
pub struct GcPreviewInfo {
    pub struct_size: u32,
    pub abi_version: u32,
    pub required_size: u64,
    pub width: u32,
    pub height: u32,
    pub stride: u32,
    pub format: u32,
}

/// Diagnostic only (S14): a crop of the linear working picture, or a
/// synthetic linear picture to finish. `width`/`height` are the source
/// size for a finish and are ignored for a linear read.
#[repr(C)]
pub struct GcDebugImageDesc {
    pub struct_size: u32,
    pub abi_version: u32,
    pub width: u32,
    pub height: u32,
    pub roi_x: u32,
    pub roi_y: u32,
    pub roi_width: u32,
    pub roi_height: u32,
    pub format: u32,
    pub reserved: u32,
}

#[repr(C)]
pub struct GcDebugImageInfo {
    pub struct_size: u32,
    pub abi_version: u32,
    pub required_size: u64,
    pub width: u32,
    pub height: u32,
    pub stride: u32,
    pub format: u32,
}

pub type GcProgressFn =
    Option<unsafe extern "C" fn(stage: *const c_char, fraction: f32, user: *mut c_void)>;

#[repr(C)]
pub struct GcExportDesc {
    pub struct_size: u32,
    pub abi_version: u32,
    pub raw_path: *const c_char,
    pub output_path: *const c_char,
    pub format: u32,
    pub quality: u32,
    pub progress: GcProgressFn,
    pub user: *mut c_void,
}

pub struct GcEngine {
    edit: Mutex<Option<Edit>>,
    /// Parsed LUTs by the caller's kind. The C# side verifies the
    /// official files' SHA-256 and hands the bytes over; Rust never
    /// touches the disk for them.
    luts: Mutex<HashMap<u32, Arc<Lut3D>>>,
    /// The Fujifilm block of the edit JSON beside GreyCard's own fields.
    fujifilm: Mutex<preview::FujifilmRequest>,
    /// Fujify's base lift, the exposure its edit's zero stands for.
    base_lift: Mutex<f32>,
    /// Diagnostic only (S20): a camera profile to develop with in place of
    /// the file's own calibrations. The app never sets it.
    profile_override: Mutex<Option<Arc<Profile>>>,
    /// S22: the most bytes a full open's detail-stage cache may hold.
    /// Zero disables the cache; an entry over the budget is not kept.
    detail_budget: Mutex<u64>,
    generation: Mutex<u64>,
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct GcFujifilmParams {
    pub struct_size: u32,
    pub abi_version: u32,
    pub strength: f32,
    /// Bit 0: keep the reference hue (`PreserveFilmHue`).
    pub flags: u32,
    /// Stops added before F-Log2; zero is the S12 anchor.
    pub exposure_ev: f32,
    pub reserved: u32,
}

pub const GC_FUJIFILM_PRESERVE_HUE: u32 = 1;

/// What an open image holds. A full open keeps the decoded mosaic; a
/// reduced open develops it once, binned, and keeps only the working-space
/// picture, so a mobile preview never holds the full frame; a metadata
/// open keeps neither.
pub enum GcImageData {
    Full(RawFrame),
    Reduced {
        image: Arc<WorkingImage>,
        /// The white balance the stored picture was developed at.
        base: WhiteBalance,
        /// The frame's camera profile, kept so a later white balance can be
        /// resolved without the frame.
        profile: Option<Arc<CameraProfile>>,
        as_shot_gains: [f32; 3],
    },
    Metadata,
}

/// The full open's develop, made once and kept: a finish-only edit
/// reuses it instead of demosaicing again.
pub struct CachedDevelop {
    pub image: Arc<WorkingImage>,
    pub base: WhiteBalance,
    pub profile: Option<Arc<CameraProfile>>,
}

pub struct GcImage {
    data: GcImageData,
    info: GcImageInfo,
    developed: Mutex<Option<CachedDevelop>>,
    /// S22: the detail-stage result for one edit key on a full open.
    detail_cache: Mutex<Option<preview::DetailCacheEntry>>,
    detail_stats: Mutex<preview::DetailCacheStats>,
}

unsafe fn set_error(buf: *mut c_char, len: usize, msg: &str) {
    if buf.is_null() || len == 0 {
        return;
    }
    let bytes = msg.as_bytes();
    let n = bytes.len().min(len - 1);
    unsafe {
        std::ptr::copy_nonoverlapping(bytes.as_ptr(), buf as *mut u8, n);
        *buf.add(n) = 0;
    }
}

unsafe fn c_path(ptr: *const c_char) -> Option<PathBuf> {
    if ptr.is_null() {
        return None;
    }
    let s = unsafe { CStr::from_ptr(ptr) }.to_str().ok()?;
    Some(PathBuf::from(s))
}

fn write_name(dst: &mut [u8; 64], value: &str) {
    let bytes = value.as_bytes();
    let n = bytes.len().min(dst.len() - 1);
    dst[..n].copy_from_slice(&bytes[..n]);
    dst[n] = 0;
}

fn display_size(frame: &RawFrame) -> (usize, usize) {
    let (raw_w, raw_h) = match frame.crop {
        Some(r) => (r.width, r.height),
        None => (frame.width, frame.height),
    };
    match frame.orientation {
        Orientation::Transpose
        | Orientation::Rotate90
        | Orientation::Transverse
        | Orientation::Rotate270 => (raw_h, raw_w),
        _ => (raw_w, raw_h),
    }
}

fn as_shot_temp_tint(frame: &RawFrame) -> Option<TempTint> {
    let profile = profile_from_frame(frame).ok()?;
    resolve_white_balance(frame, &profile, WhitePoint::AsShot)
        .ok()
        .map(|wb| wb.temp_tint)
}

fn image_info(
    frame: &RawFrame,
    temp_tint: Option<TempTint>,
    display_override: Option<(u32, u32)>,
) -> GcImageInfo {
    let (full_w, full_h) = display_size(frame);
    let (display_w, display_h) = display_override.unwrap_or((full_w as u32, full_h as u32));
    let mut info = GcImageInfo {
        struct_size: std::mem::size_of::<GcImageInfo>() as u32,
        abi_version: GC_ABI_VERSION,
        full_width: full_w as u32,
        full_height: full_h as u32,
        display_width: display_w,
        display_height: display_h,
        orientation: frame.orientation.to_exif() as u32,
        is_monochrome: matches!(frame.layout, SensorLayout::Monochrome) as u32,
        has_full_resolution: 1,
        baseline_exposure: frame.dng.baseline_exposure.unwrap_or(0.0),
        as_shot_kelvin: temp_tint.map_or(0.0, |t| t.cct as f32),
        as_shot_tint: temp_tint.map_or(0.0, |t| t.duv as f32),
        make: [0; 64],
        model: [0; 64],
    };
    write_name(&mut info.make, &frame.make);
    write_name(&mut info.model, &frame.model);
    info
}

#[unsafe(no_mangle)]
pub extern "C" fn gc_abi_version() -> u32 {
    GC_ABI_VERSION
}

#[unsafe(no_mangle)]
pub extern "C" fn gc_ping() -> i32 {
    GC_PING
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_engine_create(
    options: *const GcEngineOptions,
    out_engine: *mut *mut GcEngine,
    error: *mut c_char,
    error_len: usize,
) -> i32 {
    let result = catch_unwind(AssertUnwindSafe(|| {
        if out_engine.is_null() {
            unsafe { set_error(error, error_len, "out_engine is null") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        if !options.is_null() {
            let o = unsafe { &*options };
            if o.abi_version != GC_ABI_VERSION {
                unsafe { set_error(error, error_len, "unsupported ABI version") };
                return GC_ERR_ABI;
            }
            if o.struct_size < std::mem::size_of::<GcEngineOptions>() as u32 {
                unsafe { set_error(error, error_len, "engine options struct is too small") };
                return GC_ERR_ABI;
            }
        }
        let engine = Box::new(GcEngine {
            edit: Mutex::new(None),
            luts: Mutex::new(HashMap::new()),
            fujifilm: Mutex::new(preview::FujifilmRequest::default()),
            base_lift: Mutex::new(0.0),
            profile_override: Mutex::new(None),
            detail_budget: Mutex::new(GC_DEFAULT_DETAIL_CACHE_BUDGET_BYTES),
            generation: Mutex::new(0),
        });
        unsafe { *out_engine = Box::into_raw(engine) };
        GC_OK
    }));
    result.unwrap_or_else(|_| {
        unsafe { set_error(error, error_len, "panic in gc_engine_create") };
        GC_ERR_PANIC
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_engine_destroy(engine: *mut GcEngine) {
    if !engine.is_null() {
        unsafe { drop(Box::from_raw(engine)) };
    }
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_edit_set_json(
    engine: *mut GcEngine,
    json: *const c_char,
    json_len: usize,
    error: *mut c_char,
    error_len: usize,
) -> i32 {
    let result = catch_unwind(AssertUnwindSafe(|| {
        if engine.is_null() || json.is_null() {
            unsafe { set_error(error, error_len, "engine or json is null") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        let bytes = unsafe { std::slice::from_raw_parts(json as *const u8, json_len) };
        let text = match std::str::from_utf8(bytes) {
            Ok(s) => s,
            Err(_) => {
                unsafe { set_error(error, error_len, "edit JSON is not UTF-8") };
                return GC_ERR_INVALID_ARGUMENT;
            }
        };
        match Edit::from_json(text) {
            Ok(edit) => {
                let (fujifilm, base_lift) = match serde_json::from_str::<serde_json::Value>(text) {
                    Ok(value) => preview::parse_fujifilm(&value),
                    Err(_) => (preview::FujifilmRequest::default(), 0.0),
                };
                let engine = unsafe { &*engine };
                *engine.edit.lock().unwrap_or_else(|e| e.into_inner()) = Some(edit);
                *engine.fujifilm.lock().unwrap_or_else(|e| e.into_inner()) = fujifilm;
                *engine.base_lift.lock().unwrap_or_else(|e| e.into_inner()) = base_lift;
                GC_OK
            }
            Err(e) => {
                unsafe { set_error(error, error_len, &format!("invalid edit JSON: {e}")) };
                GC_ERR_INVALID_ARGUMENT
            }
        }
    }));
    result.unwrap_or_else(|_| {
        unsafe { set_error(error, error_len, "panic in gc_edit_set_json") };
        GC_ERR_PANIC
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_image_open(
    engine: *mut GcEngine,
    path: *const c_char,
    options: *const GcOpenOptions,
    out_image: *mut *mut GcImage,
    out_info: *mut GcImageInfo,
    error: *mut c_char,
    error_len: usize,
) -> i32 {
    let result = catch_unwind(AssertUnwindSafe(|| {
        if engine.is_null() || out_image.is_null() {
            unsafe { set_error(error, error_len, "engine or out_image is null") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        if !options.is_null() {
            let o = unsafe { &*options };
            if o.abi_version != GC_ABI_VERSION {
                unsafe { set_error(error, error_len, "unsupported ABI version") };
                return GC_ERR_ABI;
            }
            if o.struct_size < std::mem::size_of::<GcOpenOptions>() as u32 {
                unsafe { set_error(error, error_len, "open options struct is too small") };
                return GC_ERR_ABI;
            }
        }
        let Some(path) = (unsafe { c_path(path) }) else {
            unsafe { set_error(error, error_len, "path is null or not UTF-8") };
            return GC_ERR_INVALID_ARGUMENT;
        };
        let (decode_full, max_edge) = if options.is_null() {
            (false, 0u32)
        } else {
            let o = unsafe { &*options };
            (o.decode_full != 0, o.max_edge)
        };
        match decode_path_with_metadata(&path) {
            Ok((frame, _metadata)) => {
                let temp_tint = as_shot_temp_tint(&frame);
                let (full_w, full_h) = display_size(&frame);
                let long_edge = full_w.max(full_h) as u32;
                // A zero max edge with no full decode asks for the metadata
                // alone. A max edge at or over the long edge keeps the frame
                // whole. Below it, the frame is developed once, binned far
                // enough to fit, and dropped: what a mobile preview holds is
                // the binned picture, not the mosaic.
                let mut info = image_info(&frame, temp_tint, None);
                let data = if decode_full || (max_edge > 0 && max_edge >= long_edge) {
                    GcImageData::Full(frame)
                } else if max_edge == 0 {
                    // Metadata alone: the frame is dropped, nothing is held.
                    info.has_full_resolution = 0;
                    GcImageData::Metadata
                } else {
                    // The binned picture is interleaved f32 RGB: twelve bytes a
                    // pixel. It only saves memory over the frame's own samples
                    // (two bytes a photosite for a u16 mosaic) from a bin of
                    // three up, so the edge fit is raised to that.
                    let bytes_per_sample = match &frame.samples {
                        Samples::U16(_) => 2.0f64,
                        Samples::F32(_) => 4.0f64,
                    };
                    let memory_bin = (12.0 / bytes_per_sample).sqrt().ceil() as u32;
                    let bin = long_edge.div_ceil(max_edge).max(memory_bin).max(2) as usize;
                    let engine_ref = unsafe { &*engine };
                    let settings = DevelopSettings {
                        profile: engine_ref
                            .profile_override
                            .lock()
                            .unwrap_or_else(|e| e.into_inner())
                            .clone(),
                        ..DevelopSettings::default()
                    };
                    match develop_reduced_by(&frame, &settings, None, bin) {
                        Ok(reduced) => {
                            let developed = reduced.developed;
                            let as_shot_gains = developed.white_balance.coefficients_f32();
                            let image = developed.image;
                            let size = (image.width as u32, image.height as u32);
                            let profile = profile_from_frame(&frame).ok().map(Arc::new);
                            let info = GcImageInfo {
                                has_full_resolution: 0,
                                display_width: size.0,
                                display_height: size.1,
                                ..image_info(&frame, temp_tint, None)
                            };
                            if !out_info.is_null() {
                                unsafe { *out_info = info };
                            }
                            let image = GcImage {
                                data: GcImageData::Reduced {
                                    image: Arc::new(image),
                                    base: developed.white_balance,
                                    profile,
                                    as_shot_gains,
                                },
                                info,
                                developed: Mutex::new(None),
                                detail_cache: Mutex::new(None),
                                detail_stats: Mutex::new(preview::DetailCacheStats::default()),
                            };
                            unsafe { *out_image = Box::into_raw(Box::new(image)) };
                            return GC_OK;
                        }
                        Err(e) => {
                            unsafe {
                                set_error(error, error_len, &format!("reduced develop failed: {e}"))
                            };
                            return GC_ERR_IO;
                        }
                    }
                };
                if !out_info.is_null() {
                    unsafe { *out_info = info };
                }
                let image = Box::new(GcImage {
                    data,
                    info,
                    developed: Mutex::new(None),
                    detail_cache: Mutex::new(None),
                    detail_stats: Mutex::new(preview::DetailCacheStats::default()),
                });
                unsafe { *out_image = Box::into_raw(image) };
                GC_OK
            }
            Err(e) => {
                unsafe { set_error(error, error_len, &format!("decode failed: {e}")) };
                GC_ERR_IO
            }
        }
    }));
    result.unwrap_or_else(|_| {
        unsafe { set_error(error, error_len, "panic in gc_image_open") };
        GC_ERR_PANIC
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_image_release(image: *mut GcImage) {
    if !image.is_null() {
        unsafe { drop(Box::from_raw(image)) };
    }
}

/// Bytes an open image holds: its decoded mosaic, its binned working
/// picture, or nothing for a metadata open. Lets a caller measure what a
/// reduced open saves without trusting a process counter.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_image_memory(image: *mut GcImage) -> u64 {
    if image.is_null() {
        return 0;
    }
    let image = unsafe { &*image };
    let cached = image
        .developed
        .lock()
        .unwrap_or_else(|e| e.into_inner())
        .as_ref()
        .map_or(0u64, |c| {
            (c.image.data.capacity() * std::mem::size_of::<f32>()) as u64
        });
    let cached_detail = image
        .detail_cache
        .lock()
        .unwrap_or_else(|e| e.into_inner())
        .as_ref()
        .map_or(0u64, |c| {
            (c.image.data.capacity() * std::mem::size_of::<f32>()) as u64
        });
    match &image.data {
        GcImageData::Full(frame) => {
            let mosaic = match &frame.samples {
                Samples::U16(v) => (v.capacity() * std::mem::size_of::<u16>()) as u64,
                Samples::F32(v) => (v.capacity() * std::mem::size_of::<f32>()) as u64,
            };
            mosaic + cached + cached_detail
        }
        GcImageData::Reduced { image, .. } => {
            (image.data.capacity() * std::mem::size_of::<f32>()) as u64 + cached + cached_detail
        }
        GcImageData::Metadata => 0,
    }
}

/// S22: the most bytes the detail-stage cache may hold. Zero disables
/// it; an entry larger than the budget is not kept. Defaults to 512 MB.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_set_detail_budget(engine: *mut GcEngine, bytes: u64) -> i32 {
    if engine.is_null() {
        return GC_ERR_INVALID_ARGUMENT;
    }
    let engine_ref = unsafe { &*engine };
    *engine_ref
        .detail_budget
        .lock()
        .unwrap_or_else(|e| e.into_inner()) = bytes;
    GC_OK
}

/// S22 diagnostic: the detail cache's held bytes and its hit/miss
/// counts, plus the engine's budget.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_image_detail_cache_info(
    engine: *mut GcEngine,
    image: *mut GcImage,
    out_bytes: *mut u64,
    out_hits: *mut u64,
    out_misses: *mut u64,
    out_budget: *mut u64,
) -> i32 {
    if engine.is_null() || image.is_null() {
        return GC_ERR_INVALID_ARGUMENT;
    }
    let engine_ref = unsafe { &*engine };
    let image_ref = unsafe { &*image };
    let bytes = image_ref
        .detail_cache
        .lock()
        .unwrap_or_else(|e| e.into_inner())
        .as_ref()
        .map_or(0u64, |c| {
            (c.image.data.capacity() * std::mem::size_of::<f32>()) as u64
        });
    let stats = image_ref
        .detail_stats
        .lock()
        .unwrap_or_else(|e| e.into_inner());
    if !out_bytes.is_null() {
        unsafe { *out_bytes = bytes };
    }
    if !out_hits.is_null() {
        unsafe { *out_hits = stats.hits };
    }
    if !out_misses.is_null() {
        unsafe { *out_misses = stats.misses };
    }
    if !out_budget.is_null() {
        unsafe {
            *out_budget = *engine_ref
                .detail_budget
                .lock()
                .unwrap_or_else(|e| e.into_inner());
        }
    }
    GC_OK
}

/// Diagnostic only (S20): develop with a camera profile supplied by the
/// caller in place of the file's calibrations. `xyz_to_camera` is DNG's
/// `ColorMatrix` (XYZ to camera, row-major). The app never calls this.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_debug_profile_set(
    engine: *mut GcEngine,
    xyz_to_camera: *const f64,
    forward: *const f64,
    illuminant: u32,
    error: *mut c_char,
    error_len: usize,
) -> i32 {
    let result = catch_unwind(AssertUnwindSafe(|| {
        if engine.is_null() || xyz_to_camera.is_null() {
            unsafe { set_error(error, error_len, "engine or matrix is null") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        let m = unsafe { std::slice::from_raw_parts(xyz_to_camera, 9) };
        if !m.iter().all(|v| v.is_finite()) {
            unsafe { set_error(error, error_len, "matrix has a non-finite entry") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        let color_matrix: Vec<f32> = m.iter().map(|&v| v as f32).collect();
        let forward_matrix = if forward.is_null() {
            None
        } else {
            let f = unsafe { std::slice::from_raw_parts(forward, 9) };
            if !f.iter().all(|v| v.is_finite()) {
                unsafe { set_error(error, error_len, "forward matrix has a non-finite entry") };
                return GC_ERR_INVALID_ARGUMENT;
            }
            Some(f.iter().map(|&v| v as f32).collect())
        };
        let calibration = Calibration {
            illuminant: illuminant as u16,
            color_matrix,
            forward_matrix,
        };
        match profile_from_calibrations(&[calibration]) {
            Ok(camera) => {
                let engine_ref = unsafe { &*engine };
                *engine_ref
                    .profile_override
                    .lock()
                    .unwrap_or_else(|e| e.into_inner()) = Some(Arc::new(Profile::embedded(camera)));
                GC_OK
            }
            Err(e) => {
                unsafe { set_error(error, error_len, &format!("profile: {e}")) };
                GC_ERR_INVALID_ARGUMENT
            }
        }
    }));
    result.unwrap_or_else(|_| {
        unsafe { set_error(error, error_len, "panic in gc_debug_profile_set") };
        GC_ERR_PANIC
    })
}

/// Diagnostic only (S20): drop the override and develop with the file's
/// own calibrations again.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_debug_profile_clear(engine: *mut GcEngine) {
    if !engine.is_null() {
        let engine_ref = unsafe { &*engine };
        *engine_ref
            .profile_override
            .lock()
            .unwrap_or_else(|e| e.into_inner()) = None;
    }
}

/// Diagnostic only (S20): the calibrations the file carries, as JSON:
/// `{"calibrations":[{"illuminant":21,"color_matrix":[...]}]}`. A full
/// open keeps the frame; a reduced open does not and reports an error.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_debug_camera_profile_json(
    image: *mut GcImage,
    dst: *mut c_char,
    dst_len: usize,
    out_len: *mut usize,
    error: *mut c_char,
    error_len: usize,
) -> i32 {
    let result = catch_unwind(AssertUnwindSafe(|| {
        if image.is_null() {
            unsafe { set_error(error, error_len, "image is null") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        let image_ref = unsafe { &*image };
        let GcImageData::Full(frame) = &image_ref.data else {
            unsafe { set_error(error, error_len, "profile dump needs a full open") };
            return GC_ERR_INVALID_ARGUMENT;
        };
        let calibrations: Vec<serde_json::Value> = frame
            .calibrations
            .iter()
            .map(|c| {
                serde_json::json!({
                    "illuminant": c.illuminant,
                    "color_matrix": c.color_matrix,
                    "forward_matrix": c.forward_matrix,
                })
            })
            .collect();
        let value = serde_json::json!({
            "make": frame.make,
            "model": frame.model,
            "calibrations": calibrations,
        });
        let bytes = serde_json::to_vec(&value).unwrap_or_default();
        if !out_len.is_null() {
            unsafe { *out_len = bytes.len() };
        }
        if dst.is_null() || dst_len < bytes.len() {
            return GC_ERR_BUFFER_TOO_SMALL;
        }
        unsafe {
            std::ptr::copy_nonoverlapping(bytes.as_ptr(), dst as *mut u8, bytes.len());
        }
        GC_OK
    }));
    result.unwrap_or_else(|_| {
        unsafe { set_error(error, error_len, "panic in gc_debug_camera_profile_json") };
        GC_ERR_PANIC
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_preview(
    engine: *mut GcEngine,
    image: *mut GcImage,
    desc: *const GcPreviewDesc,
    dst: *mut u8,
    dst_len: usize,
    out_info: *mut GcPreviewInfo,
    error: *mut c_char,
    error_len: usize,
) -> i32 {
    let result = catch_unwind(AssertUnwindSafe(|| {
        if engine.is_null() || image.is_null() || desc.is_null() {
            unsafe { set_error(error, error_len, "engine, image or desc is null") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        let image_ref = unsafe { &*image };
        match &image_ref.data {
            GcImageData::Full(frame) => {
                let _ = (frame.width, frame.height, image_ref.info.full_width);
            }
            GcImageData::Reduced { image, .. } => {
                let _ = (image.width, image.height, image_ref.info.full_width);
            }
            GcImageData::Metadata => {
                let _ = image_ref.info.full_width;
            }
        }
        let d = unsafe { &*desc };
        if d.abi_version != GC_ABI_VERSION {
            unsafe { set_error(error, error_len, "unsupported ABI version") };
            return GC_ERR_ABI;
        }
        if d.struct_size < std::mem::size_of::<GcPreviewDesc>() as u32 {
            unsafe { set_error(error, error_len, "preview desc struct is too small") };
            return GC_ERR_ABI;
        }
        if d.target_width == 0 || d.target_height == 0 {
            unsafe { set_error(error, error_len, "target size must be non-zero") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        let required = (d.target_width as u64)
            .saturating_mul(d.target_height as u64)
            .saturating_mul(4);
        let info = GcPreviewInfo {
            struct_size: std::mem::size_of::<GcPreviewInfo>() as u32,
            abi_version: GC_ABI_VERSION,
            required_size: required,
            width: d.target_width,
            height: d.target_height,
            stride: d.target_width.saturating_mul(4),
            format: GC_PIXEL_BGRA8,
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
            return GC_ERR_BUFFER_TOO_SMALL;
        }
        if d.format != 0 && d.format != GC_PIXEL_BGRA8 {
            unsafe { set_error(error, error_len, "unsupported pixel format") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        let image_ref = unsafe { &*image };
        let engine_ref = unsafe { &*engine };
        match preview::render(
            engine_ref,
            image_ref,
            (d.target_width, d.target_height),
            (d.roi_x, d.roi_y, d.roi_width, d.roi_height),
        ) {
            Ok(bytes) => {
                debug_assert_eq!(bytes.len() as u64, required);
                unsafe {
                    std::ptr::copy_nonoverlapping(bytes.as_ptr(), dst, bytes.len());
                }
                GC_OK
            }
            Err(e) => {
                unsafe { set_error(error, error_len, &e) };
                GC_ERR_IO
            }
        }
    }));
    result.unwrap_or_else(|_| {
        unsafe { set_error(error, error_len, "panic in gc_preview") };
        GC_ERR_PANIC
    })
}

/// Diagnostic only (S14): the developed linear working-space picture
/// (optionally a crop in full-image coordinates), interleaved f32 RGB.
/// Not used by the app; it exists so decode isolation can compare the
/// same stage the preview develops.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_debug_linear(
    engine: *mut GcEngine,
    image: *mut GcImage,
    desc: *const GcDebugImageDesc,
    dst: *mut u8,
    dst_len: usize,
    out_info: *mut GcDebugImageInfo,
    error: *mut c_char,
    error_len: usize,
) -> i32 {
    let result = catch_unwind(AssertUnwindSafe(|| {
        if engine.is_null() || image.is_null() || desc.is_null() {
            unsafe { set_error(error, error_len, "engine, image or desc is null") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        let d = unsafe { &*desc };
        if d.abi_version != GC_ABI_VERSION {
            unsafe { set_error(error, error_len, "unsupported ABI version") };
            return GC_ERR_ABI;
        }
        if d.struct_size < std::mem::size_of::<GcDebugImageDesc>() as u32 {
            unsafe { set_error(error, error_len, "debug desc struct is too small") };
            return GC_ERR_ABI;
        }
        if d.format != 0 && d.format != GC_PIXEL_F32_RGB_LINEAR_WORKING {
            unsafe { set_error(error, error_len, "unsupported pixel format") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        let engine_ref = unsafe { &*engine };
        let image_ref = unsafe { &*image };
        match preview::debug_linear(
            engine_ref,
            image_ref,
            (d.roi_x, d.roi_y, d.roi_width, d.roi_height),
            d.reserved & 1 != 0,
        ) {
            Ok((width, height, pixels)) => {
                let stride = (width as u64 * 3 * 4) as u32;
                let required = (width as u64) * (height as u64) * 3 * 4;
                let info = GcDebugImageInfo {
                    struct_size: std::mem::size_of::<GcDebugImageInfo>() as u32,
                    abi_version: GC_ABI_VERSION,
                    required_size: required,
                    width: width as u32,
                    height: height as u32,
                    stride,
                    format: GC_PIXEL_F32_RGB_LINEAR_WORKING,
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
                    return GC_ERR_BUFFER_TOO_SMALL;
                }
                unsafe {
                    std::ptr::copy_nonoverlapping(
                        pixels.as_ptr() as *const u8,
                        dst,
                        pixels.len() * std::mem::size_of::<f32>(),
                    );
                }
                GC_OK
            }
            Err(e) => {
                unsafe { set_error(error, error_len, &e) };
                GC_ERR_IO
            }
        }
    }));
    result.unwrap_or_else(|_| {
        unsafe { set_error(error, error_len, "panic in gc_debug_linear") };
        GC_ERR_PANIC
    })
}

/// Diagnostic only (S14): GreyCard's finish over a caller-owned linear
/// working-space picture, sRGB-encoded f32 RGB out. No develop and no
/// resize, so a synthetic picture reaches the same finish the preview
/// uses.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_debug_finish(
    engine: *mut GcEngine,
    desc: *const GcDebugImageDesc,
    src: *const f32,
    src_len: usize,
    dst: *mut f32,
    dst_len: usize,
    out_info: *mut GcDebugImageInfo,
    error: *mut c_char,
    error_len: usize,
) -> i32 {
    let result = catch_unwind(AssertUnwindSafe(|| {
        if engine.is_null() || desc.is_null() || src.is_null() {
            unsafe { set_error(error, error_len, "engine, desc or source is null") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        let d = unsafe { &*desc };
        if d.abi_version != GC_ABI_VERSION {
            unsafe { set_error(error, error_len, "unsupported ABI version") };
            return GC_ERR_ABI;
        }
        if d.struct_size < std::mem::size_of::<GcDebugImageDesc>() as u32 {
            unsafe { set_error(error, error_len, "debug desc struct is too small") };
            return GC_ERR_ABI;
        }
        if d.width == 0 || d.height == 0 {
            unsafe { set_error(error, error_len, "source size must be non-zero") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        if d.format != 0 && d.format != GC_PIXEL_F32_RGB_LINEAR_WORKING {
            unsafe { set_error(error, error_len, "unsupported source format") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        let required = (d.width as u64) * (d.height as u64) * 3;
        if (src_len as u64) < required {
            unsafe { set_error(error, error_len, "source buffer is too small") };
            return GC_ERR_BUFFER_TOO_SMALL;
        }
        let info = GcDebugImageInfo {
            struct_size: std::mem::size_of::<GcDebugImageInfo>() as u32,
            abi_version: GC_ABI_VERSION,
            required_size: required * 4,
            width: d.width,
            height: d.height,
            stride: d.width.saturating_mul(3 * 4),
            format: GC_PIXEL_F32_RGB_SRGB,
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
            return GC_ERR_BUFFER_TOO_SMALL;
        }
        let input = unsafe { std::slice::from_raw_parts(src, required as usize) };
        let engine_ref = unsafe { &*engine };
        match preview::debug_finish(engine_ref, d.width as usize, d.height as usize, input) {
            Ok(out) => {
                unsafe {
                    std::ptr::copy_nonoverlapping(
                        out.as_ptr(),
                        dst,
                        out.len(),
                    );
                }
                GC_OK
            }
            Err(e) => {
                unsafe { set_error(error, error_len, &e) };
                GC_ERR_IO
            }
        }
    }));
    result.unwrap_or_else(|_| {
        unsafe { set_error(error, error_len, "panic in gc_debug_finish") };
        GC_ERR_PANIC
    })
}

/// Diagnostic only (S19): one develop stage over a caller-owned
/// interleaved f32 RGB working-space buffer. Stage 0 is a copy baseline
/// for the stages that take a WorkingImage. The app never calls this.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_debug_stage(
    desc: *const debug_stage::GcDebugStageDesc,
    buffer: *mut f32,
    len: usize,
    error: *mut c_char,
    error_len: usize,
) -> i32 {
    let result = catch_unwind(AssertUnwindSafe(|| {
        if desc.is_null() || buffer.is_null() {
            unsafe { set_error(error, error_len, "desc or buffer is null") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        let d = unsafe { &*desc };
        if d.abi_version != GC_ABI_VERSION {
            unsafe { set_error(error, error_len, "unsupported ABI version") };
            return GC_ERR_ABI;
        }
        if d.struct_size < std::mem::size_of::<debug_stage::GcDebugStageDesc>() as u32 {
            unsafe { set_error(error, error_len, "debug stage desc is too small") };
            return GC_ERR_ABI;
        }
        let slice = unsafe { std::slice::from_raw_parts_mut(buffer, len) };
        match debug_stage::apply_stage(d, slice) {
            Ok(()) => GC_OK,
            Err(e) => {
                unsafe { set_error(error, error_len, &e) };
                GC_ERR_INVALID_ARGUMENT
            }
        }
    }));
    result.unwrap_or_else(|_| {
        unsafe { set_error(error, error_len, "panic in gc_debug_stage") };
        GC_ERR_PANIC
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_export(
    _engine: *mut GcEngine,
    _image: *mut GcImage,
    _desc: *const GcExportDesc,
    error: *mut c_char,
    error_len: usize,
) -> i32 {
    unsafe { set_error(error, error_len, "export is not implemented") };
    GC_ERR_NOT_IMPLEMENTED
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_scopes(
    _engine: *mut GcEngine,
    _bgra: *const u8,
    _width: u32,
    _height: u32,
    _kind: u32,
    _out_bins: *mut u32,
    _out_len: usize,
    error: *mut c_char,
    error_len: usize,
) -> i32 {
    unsafe { set_error(error, error_len, "scopes are not implemented") };
    GC_ERR_NOT_IMPLEMENTED
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_cancel(engine: *mut GcEngine, generation: u64) {
    if !engine.is_null() {
        let engine = unsafe { &*engine };
        *engine.generation.lock().unwrap_or_else(|e| e.into_inner()) = generation;
    }
}

/// Parse and cache a `.cube` table under `kind`. The caller owns the
/// bytes and the verification of official files; the table is kept for
/// the life of the engine.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_lut_set(
    engine: *mut GcEngine,
    kind: u32,
    bytes: *const u8,
    len: usize,
    error: *mut c_char,
    error_len: usize,
) -> i32 {
    let result = catch_unwind(AssertUnwindSafe(|| {
        if engine.is_null() || bytes.is_null() {
            unsafe { set_error(error, error_len, "engine or LUT bytes is null") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        let data = unsafe { std::slice::from_raw_parts(bytes, len) };
        match Lut3D::parse_cube(data) {
            Ok(lut) => {
                let engine = unsafe { &*engine };
                engine
                    .luts
                    .lock()
                    .unwrap_or_else(|e| e.into_inner())
                    .insert(kind, Arc::new(lut));
                GC_OK
            }
            Err(e) => {
                unsafe { set_error(error, error_len, &format!("invalid LUT: {e}")) };
                GC_ERR_INVALID_ARGUMENT
            }
        }
    }));
    result.unwrap_or_else(|_| {
        unsafe { set_error(error, error_len, "panic in gc_lut_set") };
        GC_ERR_PANIC
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_lut_clear(engine: *mut GcEngine, kind: u32) {
    if !engine.is_null() {
        let engine = unsafe { &*engine };
        engine
            .luts
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .remove(&kind);
    }
}

/// Run the whole Fujifilm finish — F-Log2, the cached LUT, gamma-2.2 to
/// sRGB, back to linear Rec.2020, strength and hue preservation — over
/// a caller-owned interleaved f32 buffer, in place. No develop runs:
/// what lets the stage be tested on its own.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_fujifilm_apply(
    engine: *mut GcEngine,
    kind: u32,
    params: *const GcFujifilmParams,
    rgb: *mut f32,
    len: usize,
    error: *mut c_char,
    error_len: usize,
) -> i32 {
    let result = catch_unwind(AssertUnwindSafe(|| {
        if engine.is_null() || params.is_null() || rgb.is_null() {
            unsafe { set_error(error, error_len, "engine, params or buffer is null") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        if len % 3 != 0 {
            unsafe { set_error(error, error_len, "buffer length is not a whole number of RGB pixels") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        let p = unsafe { &*params };
        if p.abi_version != GC_ABI_VERSION {
            unsafe { set_error(error, error_len, "unsupported ABI version") };
            return GC_ERR_ABI;
        }
        if p.struct_size < std::mem::size_of::<GcFujifilmParams>() as u32 {
            unsafe { set_error(error, error_len, "fujifilm params struct is too small") };
            return GC_ERR_ABI;
        }
        let lut = {
            let engine = unsafe { &*engine };
            let luts = engine.luts.lock().unwrap_or_else(|e| e.into_inner());
            match luts.get(&kind) {
                Some(lut) => Arc::clone(lut),
                None => {
                    unsafe { set_error(error, error_len, "no LUT cached for this kind") };
                    return GC_ERR_INVALID_ARGUMENT;
                }
            }
        };
        let finish = FujifilmFinish::new(lut, p.strength, p.flags & GC_FUJIFILM_PRESERVE_HUE != 0);
        let gain = 2f32.powf(p.exposure_ev);
        let buffer = unsafe { std::slice::from_raw_parts_mut(rgb, len) };
        for px in buffer.chunks_exact_mut(3) {
            let scene = [px[0] * gain, px[1] * gain, px[2] * gain];
            let out = finish.pixel(scene, None);
            px.copy_from_slice(&out);
        }
        GC_OK
    }));
    result.unwrap_or_else(|_| {
        unsafe { set_error(error, error_len, "panic in gc_fujifilm_apply") };
        GC_ERR_PANIC
    })
}

/// The F-Log2 OETF over a caller-owned buffer, in place, for the grid
/// agreement test against the C# oracle. Negatives clamp to zero and
/// nothing clamps above one.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_flog2_encode(
    values: *mut f32,
    len: usize,
    error: *mut c_char,
    error_len: usize,
) -> i32 {
    let result = catch_unwind(AssertUnwindSafe(|| {
        if values.is_null() {
            unsafe { set_error(error, error_len, "buffer is null") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        let buffer = unsafe { std::slice::from_raw_parts_mut(values, len) };
        for v in buffer.iter_mut() {
            *v = encode_flog2(*v);
        }
        GC_OK
    }));
    result.unwrap_or_else(|_| {
        unsafe { set_error(error, error_len, "panic in gc_flog2_encode") };
        GC_ERR_PANIC
    })
}
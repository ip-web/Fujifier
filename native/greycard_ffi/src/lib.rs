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
use greycard_core::decode::{RawMetadata, decode_path_with_metadata};
use greycard_core::develop::DevelopSettings;
use greycard_core::develop::reduced::develop_reduced_by;
use greycard_core::image::WorkingImage;
use greycard_core::raw::{Calibration, Orientation, RawFrame, Samples, SensorLayout};
use greycard_core::{CameraProfile, TempTint, WhiteBalance, WhitePoint};
use greycard_edit::Edit;
use greycard_render::export::{self, Format, Metadata, Sharpen, Space};
use greycard_render::fujifilm::{FujifilmFinish, Lut3D, encode_flog2};

mod crop;
mod debug_stage;
mod preview;

/// S28 bumps the ABI: the export descriptor carries the user's author
/// and copyright and the native writers carry the source's metadata.
pub const GC_ABI_VERSION: u32 = 4;
pub const GC_PING: i32 = 0x5049_4E47;

pub const GC_OK: i32 = 0;
pub const GC_ERR_INVALID_ARGUMENT: i32 = 1;
pub const GC_ERR_NOT_IMPLEMENTED: i32 = 2;
pub const GC_ERR_BUFFER_TOO_SMALL: i32 = 3;
pub const GC_ERR_PANIC: i32 = 4;
pub const GC_ERR_IO: i32 = 5;
pub const GC_ERR_ABI: i32 = 6;
pub const GC_ERR_CANCELLED: i32 = 7;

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

/// S26 export formats. JPEG, PNG, TIFF 16-bit and TIFF 8-bit are written
/// to `output_path` by GreyCard; RGB16 and RGBA16 are written into the
/// caller's `dst_pixels` for the C# encoders (HEIC, UltraHDR).
pub const GC_EXPORT_JPEG: u32 = 0;
pub const GC_EXPORT_PNG: u32 = 1;
pub const GC_EXPORT_TIFF16: u32 = 2;
pub const GC_EXPORT_TIFF8: u32 = 3;
pub const GC_EXPORT_RGB16: u32 = 100;
pub const GC_EXPORT_RGBA16: u32 = 101;

/// Output spaces, the five the export offers, in the C# enum's order.
pub const GC_SPACE_SRGB: u32 = 0;
pub const GC_SPACE_DISPLAY_P3: u32 = 1;
pub const GC_SPACE_ADOBE_RGB: u32 = 2;
pub const GC_SPACE_REC2020: u32 = 3;
pub const GC_SPACE_PROPHOTO: u32 = 4;

/// Output sharpening levels.
pub const GC_SHARPEN_OFF: u32 = 0;
pub const GC_SHARPEN_LOW: u32 = 1;
pub const GC_SHARPEN_STANDARD: u32 = 2;
pub const GC_SHARPEN_HIGH: u32 = 3;

/// Bit 0: write the space's ICC profile into the file. Bit 1: allow
/// eight-bit dither (a JPEG is still only dithered at quality 95 and
/// above, as GreyCard's own rule).
pub const GC_EXPORT_EMBED_PROFILE: u32 = 1;
pub const GC_EXPORT_DITHER: u32 = 2;

#[repr(C)]
pub struct GcExportDesc {
    pub struct_size: u32,
    pub abi_version: u32,
    /// Unused when `image` is a full open; kept for a future path-only
    /// export and for the source name in the file's account of itself.
    pub raw_path: *const c_char,
    /// The destination in a path format; null in a pixel format.
    pub output_path: *const c_char,
    pub format: u32,
    /// JPEG quality, 1 to 100.
    pub quality: u32,
    /// The long side in pixels; zero is the picture's own size.
    pub long_edge: u32,
    pub space: u32,
    pub sharpen: u32,
    /// [`GC_EXPORT_EMBED_PROFILE`] | [`GC_EXPORT_DITHER`].
    pub flags: u32,
    /// The caller's request id. `gc_cancel(engine, g)` stops an export
    /// whose id is `g` or lower.
    pub generation: u64,
    pub progress: GcProgressFn,
    pub user: *mut c_void,
    /// The caller's buffer for a pixel format; null to ask its size.
    pub dst_pixels: *mut u8,
    pub dst_len: usize,
    pub reserved: u32,
    /// S28: the user's author and copyright, over the source's. Null
    /// keeps the source's own tags.
    pub author: *const c_char,
    pub copyright: *const c_char,
}

#[repr(C)]
pub struct GcExportInfo {
    pub struct_size: u32,
    pub abi_version: u32,
    pub required_size: u64,
    pub width: u32,
    pub height: u32,
    pub stride: u32,
    pub format: u32,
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
    /// S26: exports with an id at or below this are cancelled.
    cancel_generation: Mutex<u64>,
    /// S27: whether a full open's uncached ROI render cuts the mosaic.
    crop_develop: Mutex<bool>,
    /// Diagnostic (S27): whether the develop runs CA correction and hot
    /// pixel repair. On by default; the seam study turns them off to
    /// isolate the crop's border from the global measurements.
    develop_ca: Mutex<bool>,
    develop_hot: Mutex<bool>,
    /// Diagnostic (S27): whether highlight reconstruction runs.
    develop_highlights: Mutex<bool>,
    /// Diagnostic (S27): pin the dual demosaic's threshold to zero (the
    /// detail demosaic alone), so the frame-global threshold of the
    /// full develop and of a crop cannot differ.
    develop_dual_fixed: Mutex<bool>,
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
    /// Color Chrome strength (already × 0.437), after the LUT blend.
    pub color_chrome: f32,
    /// FX Blue strength, after Color Chrome.
    pub fx_blue: f32,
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

/// S27: the full frame prepared once — levels, white balance, hot
/// pixels, CA correction, highlight reconstruction, noise — so a crop
/// demosaics its own region with the whole frame's measurements.
pub struct GcImage {
    data: GcImageData,
    info: GcImageInfo,
    developed: Mutex<Option<CachedDevelop>>,
    /// S22: the detail-stage result for one edit key on a full open.
    detail_cache: Mutex<Option<preview::DetailCacheEntry>>,
    detail_stats: Mutex<preview::DetailCacheStats>,
    /// S27: the prepared full frame, when a crop needed it.
    prepared: Mutex<Option<Arc<greycard_core::develop::Prepared>>>,
    /// S30: the prepared cache's held bytes, hits, misses and evictions.
    prepared_stats: Mutex<crop::PreparedCacheStats>,
    /// S28: what the source file said about itself, for an export's
    /// EXIF and XMP.
    metadata: Option<Box<RawMetadata>>,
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

unsafe fn c_text(ptr: *const c_char) -> Option<String> {
    if ptr.is_null() {
        return None;
    }
    unsafe { CStr::from_ptr(ptr) }
        .to_str()
        .ok()
        .map(str::to_owned)
}

/// S28: the source's rights, overridden by the export descriptor's.
fn export_rights(author: *const c_char, copyright: *const c_char) -> greycard_core::exif::Rights {
    let author = unsafe { c_text(author) }.unwrap_or_default();
    let copyright = unsafe { c_text(copyright) }.unwrap_or_default();
    greycard_core::exif::Rights::new(&author, &copyright)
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

/// S29: the source fingerprint embedded by build.rs. C# compares it
/// with the checked-in FINGERPRINT.txt so a stale library fails.
static GC_SOURCE_FINGERPRINT_C: &[u8] = concat!(env!("GC_SOURCE_FINGERPRINT"), "\0").as_bytes();

#[unsafe(no_mangle)]
pub extern "C" fn gc_build_fingerprint() -> *const c_char {
    GC_SOURCE_FINGERPRINT_C.as_ptr().cast()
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
            cancel_generation: Mutex::new(0),
            crop_develop: Mutex::new(true),
            develop_ca: Mutex::new(true),
            develop_hot: Mutex::new(true),
            develop_highlights: Mutex::new(true),
            develop_dual_fixed: Mutex::new(false),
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
            Ok((frame, metadata)) => {
                let metadata = Some(Box::new(metadata));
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
                                prepared: Mutex::new(None),
                                prepared_stats: Mutex::new(crop::PreparedCacheStats::default()),
                                metadata: metadata.clone(),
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
                                prepared: Mutex::new(None),
                    prepared_stats: Mutex::new(crop::PreparedCacheStats::default()),
                    metadata,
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
    let prepared = image
        .prepared
        .lock()
        .unwrap_or_else(|e| e.into_inner())
        .as_ref()
        .map_or(0u64, |p| {
            (p.samples.capacity() * std::mem::size_of::<f32>()) as u64
        });
    match &image.data {
        GcImageData::Full(frame) => {
            let mosaic = match &frame.samples {
                Samples::U16(v) => (v.capacity() * std::mem::size_of::<u16>()) as u64,
                Samples::F32(v) => (v.capacity() * std::mem::size_of::<f32>()) as u64,
            };
            mosaic + cached + cached_detail + prepared
        }
        GcImageData::Reduced { image, .. } => {
            (image.data.capacity() * std::mem::size_of::<f32>()) as u64
                + cached
                + cached_detail
                + prepared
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

/// S27: whether a full open's ROI render cuts the mosaic when the
/// develop or detail cache does not serve it. On by default; the
/// timing test turns it off for the full-frame comparison.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_set_crop_develop(engine: *mut GcEngine, on: u32) -> i32 {
    if engine.is_null() {
        return GC_ERR_INVALID_ARGUMENT;
    }
    let engine_ref = unsafe { &*engine };
    *engine_ref
        .crop_develop
        .lock()
        .unwrap_or_else(|e| e.into_inner()) = on != 0;
    GC_OK
}

/// Diagnostic (S27): turn chromatic-aberration correction and hot-pixel
/// repair on or off for both develop paths, to isolate a crop's border
/// from the global measurements. The app never calls this.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_debug_develop_stages(
    engine: *mut GcEngine,
    ca: u32,
    hot: u32,
    highlights: u32,
    dual_fixed: u32,
) -> i32 {
    if engine.is_null() {
        return GC_ERR_INVALID_ARGUMENT;
    }
    let engine_ref = unsafe { &*engine };
    *engine_ref
        .develop_ca
        .lock()
        .unwrap_or_else(|e| e.into_inner()) = ca != 0;
    *engine_ref
        .develop_hot
        .lock()
        .unwrap_or_else(|e| e.into_inner()) = hot != 0;
    *engine_ref
        .develop_highlights
        .lock()
        .unwrap_or_else(|e| e.into_inner()) = highlights != 0;
    *engine_ref
        .develop_dual_fixed
        .lock()
        .unwrap_or_else(|e| e.into_inner()) = dual_fixed != 0;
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

/// S30: the prepared-mosaic cache's held bytes, hits, misses, evictions
/// and the engine's budget.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_image_prepared_cache_info(
    engine: *mut GcEngine,
    image: *mut GcImage,
    out_bytes: *mut u64,
    out_hits: *mut u64,
    out_misses: *mut u64,
    out_evictions: *mut u64,
    out_budget: *mut u64,
) -> i32 {
    if engine.is_null() || image.is_null() {
        return GC_ERR_INVALID_ARGUMENT;
    }
    let engine_ref = unsafe { &*engine };
    let image_ref = unsafe { &*image };
    let stats = image_ref
        .prepared_stats
        .lock()
        .unwrap_or_else(|e| e.into_inner());
    if !out_bytes.is_null() {
        unsafe { *out_bytes = stats.bytes };
    }
    if !out_hits.is_null() {
        unsafe { *out_hits = stats.hits };
    }
    if !out_misses.is_null() {
        unsafe { *out_misses = stats.misses };
    }
    if !out_evictions.is_null() {
        unsafe { *out_evictions = stats.evictions };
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

/// Diagnostic only (S27): the crop develop's linear region, in
/// full-image working coordinates, for the seam check against
/// `gc_debug_linear`. The app never calls this.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_debug_develop_crop(
    engine: *mut GcEngine,
    image: *mut GcImage,
    roi_x: u32,
    roi_y: u32,
    roi_w: u32,
    roi_h: u32,
    dst: *mut u8,
    dst_len: usize,
    out_info: *mut GcDebugImageInfo,
    error: *mut c_char,
    error_len: usize,
) -> i32 {
    let result = catch_unwind(AssertUnwindSafe(|| {
        if engine.is_null() || image.is_null() {
            unsafe { set_error(error, error_len, "engine or image is null") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        if roi_w == 0 || roi_h == 0 {
            unsafe { set_error(error, error_len, "ROI size must be non-zero") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        let engine_ref = unsafe { &*engine };
        let image_ref = unsafe { &*image };
        let (edit, _, _) = preview::current(engine_ref);
        let region = match crate::crop::develop_crop(
            engine_ref,
            image_ref,
            &edit,
            roi_x as usize,
            roi_y as usize,
            roi_w as usize,
            roi_h as usize,
        ) {
            Ok(r) => r,
            Err(e) => {
                unsafe { set_error(error, error_len, &e) };
                return GC_ERR_IO;
            }
        };
        let width = region.width;
        let height = region.height;
        let required = (width as u64) * (height as u64) * 3 * 4;
        if !out_info.is_null() {
            unsafe {
                *out_info = GcDebugImageInfo {
                    struct_size: std::mem::size_of::<GcDebugImageInfo>() as u32,
                    abi_version: GC_ABI_VERSION,
                    required_size: required,
                    width: width as u32,
                    height: height as u32,
                    stride: (width as u64 * 3 * 4) as u32,
                    format: GC_PIXEL_F32_RGB_LINEAR_WORKING,
                };
            }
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
                region.data.as_ptr() as *const u8,
                dst,
                region.data.len() * std::mem::size_of::<f32>(),
            );
        }
        GC_OK
    }));
    result.unwrap_or_else(|_| {
        unsafe { set_error(error, error_len, "panic in gc_debug_develop_crop") };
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

/// S28: the EXIF packet for a pixel export (HEIC, UltraHDR), built from
/// the source file's metadata exactly as `gc_export`'s path formats do.
/// The bytes are a TIFF structure, without the JPEG `Exif\0\0` header.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_export_metadata_packet(
    image: *mut GcImage,
    width: u32,
    height: u32,
    srgb: u32,
    author: *const c_char,
    copyright: *const c_char,
    dst: *mut u8,
    dst_len: usize,
    out_len: *mut usize,
    error: *mut c_char,
    error_len: usize,
) -> i32 {
    let result = catch_unwind(AssertUnwindSafe(|| {
        if image.is_null() || out_len.is_null() {
            unsafe { set_error(error, error_len, "image or out_len is null") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        let image_ref = unsafe { &*image };
        let rights = export_rights(author, copyright);
        let packet = match image_ref.metadata.as_deref() {
            Some(metadata) => {
                let provenance = greycard_core::exif::Provenance {
                    metadata,
                    software: concat!("greycard_ffi ", env!("CARGO_PKG_VERSION")),
                    width,
                    height,
                    srgb: srgb != 0,
                    written: Some(std::time::SystemTime::now()),
                    source_name: None,
                    output: None,
                    edit: None,
                    rights: &rights,
                };
                match greycard_core::exif::payload(&provenance) {
                    Ok(bytes) => bytes,
                    Err(e) => {
                        unsafe { set_error(error, error_len, &format!("metadata: {e}")) };
                        return GC_ERR_IO;
                    }
                }
            }
            None if !rights.is_empty() => {
                match greycard_core::exif::rights_payload(&rights) {
                    Ok(Some(bytes)) => bytes,
                    Ok(None) => Vec::new(),
                    Err(e) => {
                        unsafe { set_error(error, error_len, &format!("metadata: {e}")) };
                        return GC_ERR_IO;
                    }
                }
            }
            None => Vec::new(),
        };
        unsafe { *out_len = packet.len() };
        if dst.is_null() || dst_len < packet.len() {
            unsafe { set_error(error, error_len, "destination buffer is too small") };
            return GC_ERR_BUFFER_TOO_SMALL;
        }
        unsafe { std::ptr::copy_nonoverlapping(packet.as_ptr(), dst, packet.len()) };
        GC_OK
    }));
    result.unwrap_or_else(|_| {
        unsafe { set_error(error, error_len, "panic in gc_export_metadata_packet") };
        GC_ERR_PANIC
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_export(
    engine: *mut GcEngine,
    image: *mut GcImage,
    desc: *const GcExportDesc,
    out_info: *mut GcExportInfo,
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
        if d.struct_size < std::mem::size_of::<GcExportDesc>() as u32 {
            unsafe { set_error(error, error_len, "export desc struct is too small") };
            return GC_ERR_ABI;
        }
        let engine_ref = unsafe { &*engine };
        let image_ref = unsafe { &*image };
        if !matches!(image_ref.data, GcImageData::Full(_)) {
            unsafe { set_error(error, error_len, "export needs a full-resolution open") };
            return GC_ERR_INVALID_ARGUMENT;
        }

        let pixel_format = d.format == GC_EXPORT_RGB16 || d.format == GC_EXPORT_RGBA16;
        let format = match d.format {
            GC_EXPORT_JPEG => Format::Jpeg,
            GC_EXPORT_PNG => Format::Png,
            GC_EXPORT_TIFF16 => Format::Tiff,
            GC_EXPORT_TIFF8 => Format::Tiff8,
            // A pixel export is the 16-bit finish's samples.
            GC_EXPORT_RGB16 | GC_EXPORT_RGBA16 => Format::Tiff,
            _ => {
                unsafe { set_error(error, error_len, "unsupported export format") };
                return GC_ERR_INVALID_ARGUMENT;
            }
        };
        let space = match d.space {
            GC_SPACE_SRGB => Space::Srgb,
            GC_SPACE_DISPLAY_P3 => Space::DisplayP3,
            GC_SPACE_ADOBE_RGB => Space::AdobeRgb,
            GC_SPACE_REC2020 => Space::Rec2020,
            GC_SPACE_PROPHOTO => Space::ProPhotoRgb,
            _ => {
                unsafe { set_error(error, error_len, "unsupported colour space") };
                return GC_ERR_INVALID_ARGUMENT;
            }
        };
        let sharpen = match d.sharpen {
            GC_SHARPEN_OFF => Sharpen::Off,
            GC_SHARPEN_LOW => Sharpen::Low,
            GC_SHARPEN_STANDARD => Sharpen::Standard,
            GC_SHARPEN_HIGH => Sharpen::High,
            _ => {
                unsafe { set_error(error, error_len, "unsupported sharpen level") };
                return GC_ERR_INVALID_ARGUMENT;
            }
        };
        let output_path = if pixel_format {
            None
        } else {
            match unsafe { c_path(d.output_path) } {
                Some(p) => Some(p),
                None => {
                    unsafe { set_error(error, error_len, "output_path is null or not UTF-8") };
                    return GC_ERR_INVALID_ARGUMENT;
                }
            }
        };

        let (edit, fujifilm, base_lift) = preview::current(engine_ref);
        let generation = d.generation;

        let progress = |stage: &str, fraction: f32| {
            if let Some(f) = d.progress {
                if let Ok(name) = std::ffi::CString::new(stage) {
                    unsafe { f(name.as_ptr(), fraction, d.user) };
                }
            }
        };
        let cancelled = || -> bool {
            if generation == 0 {
                return false;
            }
            let at = *engine_ref
                .cancel_generation
                .lock()
                .unwrap_or_else(|e| e.into_inner());
            generation <= at
        };
        if cancelled() {
            return GC_ERR_CANCELLED;
        }
        progress("decode", 0.02);
        // S30: the export does not use the crop's prepared mosaic.
        crop::release_prepared(image_ref);
        let prepared = match preview::prepare_working(engine_ref, image_ref, &edit) {
            Ok(p) => p,
            Err(e) => {
                unsafe { set_error(error, error_len, &e) };
                return GC_ERR_IO;
            }
        };
        progress("develop", 0.25);
        if cancelled() {
            return GC_ERR_CANCELLED;
        }
        let baked = match preview::build_baked(engine_ref, &edit, fujifilm, base_lift) {
            Ok(b) => b,
            Err(e) => {
                unsafe { set_error(error, error_len, &e) };
                return GC_ERR_IO;
            }
        };
        let picture = prepared.image();
        let frame = preview::frame_closure(&edit, picture.width, picture.height);
        let settings = export::Settings {
            format,
            quality: d.quality.clamp(1, 100) as u8,
            long_edge: (d.long_edge > 0).then_some(d.long_edge),
            space: space.into(),
            embed_profile: d.flags & GC_EXPORT_EMBED_PROFILE != 0,
            sharpen,
            metadata: Metadata::All,
            dither: d.flags & GC_EXPORT_DITHER != 0,
            ..export::Settings::default()
        };
        let mut hook = |stage: &'static str, fraction: f32| -> bool {
            progress(stage, 0.25 + fraction * 0.70);
            !cancelled()
        };
        let rendered = match export::render_finish_first(picture, &baked, &settings, frame, &mut hook)
        {
            Ok(r) => r,
            Err(e) if e.to_string().contains("cancelled") => return GC_ERR_CANCELLED,
            Err(e) => {
                unsafe { set_error(error, error_len, &format!("export: {e}")) };
                return GC_ERR_IO;
            }
        };
        if cancelled() {
            return GC_ERR_CANCELLED;
        }

        if let Some(path) = output_path {
            let source_name = unsafe { c_path(d.raw_path) }
                .and_then(|p| p.file_name().map(|n| n.to_string_lossy().into_owned()));
            let origin = export::Origin {
                source_name,
                edit: None,
                said: export_rights(d.author, d.copyright),
            };
            if let Err(e) = export::write(
                &rendered,
                &settings,
                &path,
                image_ref.metadata.as_deref(),
                &origin,
            ) {
                unsafe { set_error(error, error_len, &format!("write: {e}")) };
                return GC_ERR_IO;
            }
            progress("encode", 1.0);
            if !out_info.is_null() {
                unsafe {
                    *out_info = GcExportInfo {
                        struct_size: std::mem::size_of::<GcExportInfo>() as u32,
                        abi_version: GC_ABI_VERSION,
                        required_size: 0,
                        width: rendered.width,
                        height: rendered.height,
                        stride: 0,
                        format: d.format,
                    }
                };
            }
            return GC_OK;
        }

        // A pixel export: 16-bit RGB or RGBA into the caller's buffer.
        let export::Pixels::Sixteen(samples) = &rendered.pixels else {
            unsafe { set_error(error, error_len, "a pixel export must be sixteen bits") };
            return GC_ERR_IO;
        };
        let (w, h) = (rendered.width as usize, rendered.height as usize);
        let channels = if d.format == GC_EXPORT_RGBA16 { 4 } else { 3 };
        if samples.len() != w * h * 3 {
            unsafe { set_error(error, error_len, "a pixel export must be colour") };
            return GC_ERR_IO;
        }
        let required = (w as u64) * (h as u64) * channels as u64 * 2;
        if !out_info.is_null() {
            unsafe {
                *out_info = GcExportInfo {
                    struct_size: std::mem::size_of::<GcExportInfo>() as u32,
                    abi_version: GC_ABI_VERSION,
                    required_size: required,
                    width: rendered.width,
                    height: rendered.height,
                    stride: (rendered.width * channels as u32) * 2,
                    format: d.format,
                }
            };
        }
        if d.dst_pixels.is_null() || (d.dst_len as u64) < required {
            unsafe { set_error(error, error_len, "destination buffer is too small") };
            return GC_ERR_BUFFER_TOO_SMALL;
        }
        let dst = unsafe { std::slice::from_raw_parts_mut(d.dst_pixels, required as usize) };
        if channels == 3 {
            for (i, v) in samples.iter().enumerate() {
                let at = i * 2;
                dst[at..at + 2].copy_from_slice(&v.to_le_bytes());
            }
        } else {
            for px in 0..w * h {
                for c in 0..3 {
                    let at = (px * 4 + c) * 2;
                    dst[at..at + 2].copy_from_slice(&samples[px * 3 + c].to_le_bytes());
                }
                let at = (px * 4 + 3) * 2;
                dst[at..at + 2].copy_from_slice(&u16::MAX.to_le_bytes());
            }
        }
        progress("encode", 1.0);
        GC_OK
    }));
    result.unwrap_or_else(|_| {
        unsafe { set_error(error, error_len, "panic in gc_export") };
        GC_ERR_PANIC
    })
}

/// Diagnostic only (S26): the export rail over a caller-owned f32 RGB
/// picture, so the finish-first order and the post-finish stages can be
/// measured without a RAW. `linear_srgb` 1 treats the picture as linear
/// sRGB and runs only the resize/sharpen/convert/quantize half (the
/// rail both engines share); 0 treats it as the working space and runs
/// the finish first. The app never calls this.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_debug_export_linear(
    engine: *mut GcEngine,
    desc: *const GcExportDesc,
    width: u32,
    height: u32,
    src: *const f32,
    src_len: usize,
    linear_srgb: u32,
    out_info: *mut GcExportInfo,
    error: *mut c_char,
    error_len: usize,
) -> i32 {
    let result = catch_unwind(AssertUnwindSafe(|| {
        if engine.is_null() || desc.is_null() || src.is_null() {
            unsafe { set_error(error, error_len, "engine, desc or source is null") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        if width == 0 || height == 0 {
            unsafe { set_error(error, error_len, "source size must be non-zero") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        let d = unsafe { &*desc };
        if d.abi_version != GC_ABI_VERSION
            || d.struct_size < std::mem::size_of::<GcExportDesc>() as u32
        {
            unsafe { set_error(error, error_len, "unsupported export desc") };
            return GC_ERR_ABI;
        }
        let required = (width as u64) * (height as u64) * 3;
        if (src_len as u64) < required {
            unsafe { set_error(error, error_len, "source buffer is too small") };
            return GC_ERR_BUFFER_TOO_SMALL;
        }
        let pixel_format = d.format == GC_EXPORT_RGB16 || d.format == GC_EXPORT_RGBA16;
        let format = match d.format {
            GC_EXPORT_JPEG => Format::Jpeg,
            GC_EXPORT_PNG => Format::Png,
            GC_EXPORT_TIFF16 => Format::Tiff,
            GC_EXPORT_TIFF8 => Format::Tiff8,
            GC_EXPORT_RGB16 | GC_EXPORT_RGBA16 => Format::Tiff,
            _ => {
                unsafe { set_error(error, error_len, "unsupported export format") };
                return GC_ERR_INVALID_ARGUMENT;
            }
        };
        let space = match d.space {
            GC_SPACE_SRGB => Space::Srgb,
            GC_SPACE_DISPLAY_P3 => Space::DisplayP3,
            GC_SPACE_ADOBE_RGB => Space::AdobeRgb,
            GC_SPACE_REC2020 => Space::Rec2020,
            GC_SPACE_PROPHOTO => Space::ProPhotoRgb,
            _ => {
                unsafe { set_error(error, error_len, "unsupported colour space") };
                return GC_ERR_INVALID_ARGUMENT;
            }
        };
        let sharpen = match d.sharpen {
            GC_SHARPEN_OFF => Sharpen::Off,
            GC_SHARPEN_LOW => Sharpen::Low,
            GC_SHARPEN_STANDARD => Sharpen::Standard,
            GC_SHARPEN_HIGH => Sharpen::High,
            _ => {
                unsafe { set_error(error, error_len, "unsupported sharpen level") };
                return GC_ERR_INVALID_ARGUMENT;
            }
        };
        let output_path = if pixel_format {
            None
        } else {
            match unsafe { c_path(d.output_path) } {
                Some(p) => Some(p),
                None => {
                    unsafe { set_error(error, error_len, "output_path is null or not UTF-8") };
                    return GC_ERR_INVALID_ARGUMENT;
                }
            }
        };
        let settings = export::Settings {
            format,
            quality: d.quality.clamp(1, 100) as u8,
            long_edge: (d.long_edge > 0).then_some(d.long_edge),
            space: space.into(),
            embed_profile: d.flags & GC_EXPORT_EMBED_PROFILE != 0,
            sharpen,
            metadata: Metadata::All,
            dither: d.flags & GC_EXPORT_DITHER != 0,
            ..export::Settings::default()
        };
        let engine_ref = unsafe { &*engine };
        let generation = d.generation;
        let cancelled = || -> bool {
            if generation == 0 {
                return false;
            }
            let at = *engine_ref
                .cancel_generation
                .lock()
                .unwrap_or_else(|e| e.into_inner());
            generation <= at
        };
        if cancelled() {
            return GC_ERR_CANCELLED;
        }
        let pixels = unsafe { std::slice::from_raw_parts(src, required as usize) };
        let working = match WorkingImage::from_data(width as usize, height as usize, pixels.to_vec()) {
            Ok(w) => w,
            Err(e) => {
                unsafe { set_error(error, error_len, &e.to_string()) };
                return GC_ERR_INVALID_ARGUMENT;
            }
        };
        let mut hook = |stage: &'static str, fraction: f32| -> bool {
            if let Some(f) = d.progress {
                if let Ok(name) = std::ffi::CString::new(stage) {
                    unsafe { f(name.as_ptr(), fraction, d.user) };
                }
            }
            !cancelled()
        };
        let rendered = if linear_srgb != 0 {
            export::render_from_linear(working, &settings, &mut hook)
        } else {
            let (edit, fujifilm, base_lift) = preview::current(engine_ref);
            let baked = match preview::build_baked(engine_ref, &edit, fujifilm, base_lift) {
                Ok(b) => b,
                Err(e) => {
                    unsafe { set_error(error, error_len, &e) };
                    return GC_ERR_IO;
                }
            };
            let frame = preview::frame_closure(&edit, working.width, working.height);
            export::render_finish_first(&working, &baked, &settings, frame, &mut hook)
        };
        let rendered = match rendered {
            Ok(r) => r,
            Err(e) if e.to_string().contains("cancelled") => return GC_ERR_CANCELLED,
            Err(e) => {
                unsafe { set_error(error, error_len, &format!("export: {e}")) };
                return GC_ERR_IO;
            }
        };
        if cancelled() {
            return GC_ERR_CANCELLED;
        }
        if let Some(path) = output_path {
            let origin = export::Origin {
                source_name: None,
                edit: None,
                said: export_rights(d.author, d.copyright),
            };
            if let Err(e) = export::write(&rendered, &settings, &path, None, &origin) {
                unsafe { set_error(error, error_len, &format!("write: {e}")) };
                return GC_ERR_IO;
            }
            if !out_info.is_null() {
                unsafe {
                    *out_info = GcExportInfo {
                        struct_size: std::mem::size_of::<GcExportInfo>() as u32,
                        abi_version: GC_ABI_VERSION,
                        required_size: 0,
                        width: rendered.width,
                        height: rendered.height,
                        stride: 0,
                        format: d.format,
                    }
                };
            }
            return GC_OK;
        }
        let export::Pixels::Sixteen(samples) = &rendered.pixels else {
            unsafe { set_error(error, error_len, "a pixel export must be sixteen bits") };
            return GC_ERR_IO;
        };
        let (w, h) = (rendered.width as usize, rendered.height as usize);
        let channels = if d.format == GC_EXPORT_RGBA16 { 4 } else { 3 };
        let required = (w as u64) * (h as u64) * channels as u64 * 2;
        if !out_info.is_null() {
            unsafe {
                *out_info = GcExportInfo {
                    struct_size: std::mem::size_of::<GcExportInfo>() as u32,
                    abi_version: GC_ABI_VERSION,
                    required_size: required,
                    width: rendered.width,
                    height: rendered.height,
                    stride: (rendered.width * channels as u32) * 2,
                    format: d.format,
                }
            };
        }
        if d.dst_pixels.is_null() || (d.dst_len as u64) < required {
            unsafe { set_error(error, error_len, "destination buffer is too small") };
            return GC_ERR_BUFFER_TOO_SMALL;
        }
        let dst = unsafe { std::slice::from_raw_parts_mut(d.dst_pixels, required as usize) };
        for (i, v) in samples.iter().enumerate() {
            let px = i / 3;
            let c = i % 3;
            let at = (px * channels + c) * 2;
            dst[at..at + 2].copy_from_slice(&v.to_le_bytes());
        }
        if channels == 4 {
            for px in 0..w * h {
                let at = (px * 4 + 3) * 2;
                dst[at..at + 2].copy_from_slice(&u16::MAX.to_le_bytes());
            }
        }
        GC_OK
    }));
    result.unwrap_or_else(|_| {
        unsafe { set_error(error, error_len, "panic in gc_debug_export_linear") };
        GC_ERR_PANIC
    })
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
        let mut at = engine
            .cancel_generation
            .lock()
            .unwrap_or_else(|e| e.into_inner());
        *at = (*at).max(generation);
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
        let finish = FujifilmFinish::new(lut, p.strength, p.flags & GC_FUJIFILM_PRESERVE_HUE != 0)
            .with_color_chrome(p.color_chrome, p.fx_blue);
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
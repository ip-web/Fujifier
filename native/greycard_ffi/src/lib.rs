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
use greycard_lens::Database;
use greycard_render::export::{self, Format, Metadata, Sharpen, Space};
use greycard_render::fujifilm::{FujifilmFinish, Lut3D, encode_flog2};

mod crop;
mod debug_stage;
mod fill;
pub mod mask;
mod redeye;
mod preview;
pub mod viewport;

/// S28 added the export descriptor's author and copyright; S-L2 added
/// the lens database and controls (ABI 5); the GPU viewport adds its
/// six exports as ABI 6 and the V2 plan (ABI 7); M2 adds the mask
/// list (ABI 8); S43 adds the dirty-region update (ABI 9); S50 makes
/// the diagnostic finish's source and destination lengths bytes, as
/// its info already advertised (ABI 10).
pub const GC_ABI_VERSION: u32 = 10;
pub const GC_PING: i32 = 0x5049_4E47;

pub const GC_OK: i32 = 0;
pub const GC_ERR_INVALID_ARGUMENT: i32 = 1;
pub const GC_ERR_NOT_IMPLEMENTED: i32 = 2;
pub const GC_ERR_BUFFER_TOO_SMALL: i32 = 3;
pub const GC_ERR_PANIC: i32 = 4;
pub const GC_ERR_IO: i32 = 5;
pub const GC_ERR_ABI: i32 = 6;
pub const GC_ERR_CANCELLED: i32 = 7;
/// S43: the dirty-region rail cannot serve this request; the caller
/// renders the whole frame (the viewport keeps 8 and 9).
pub const GC_ERR_REGION_FALLBACK: i32 = 10;

/// S50: a cancellation seen through a progress hook. An export's error
/// is then classified by what the hook answered, not by matching the
/// error's text.
#[derive(Default)]
struct CancelFlag(std::sync::atomic::AtomicBool);

impl CancelFlag {
    fn new() -> Self {
        Self::default()
    }

    /// Records a cancelled answer and returns whether the hook may go on.
    fn check(&self, cancelled: bool) -> bool {
        if cancelled {
            self.0
                .store(true, std::sync::atomic::Ordering::Relaxed);
        }
        !cancelled
    }

    fn was_cancelled(&self) -> bool {
        self.0.load(std::sync::atomic::Ordering::Relaxed)
    }
}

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
    /// S-L2: the lensfun database, parsed once from the app's verified
    /// snapshot directory, and the folder of Adobe `.lcp` profiles.
    database: Mutex<Option<Arc<Database>>>,
    profile_dir: Mutex<Option<PathBuf>>,
    generation: Mutex<u64>,
    /// M2: the local adjustments (masks) at the engine's current edit.
    /// The default engine ignores them; the GreyCard path reads them.
    masks: Mutex<Option<mask::MaskSet>>,
    /// M2: the painted brush rasters, keyed by the mask set's hash and
    /// the frame's aspect, so a preview drag repaints none.
    mask_cache: Mutex<Option<(u64, u32, Arc<preview::MaskViewData>)>>,
    /// S49: the edit JSON's red-eye block, beside GreyCard's own fields.
    /// Empty unless the app asked for corrections.
    red_eyes: Mutex<Vec<redeye::RedEye>>,
}

impl GcEngine {
    /// A bare engine for the Rust tests: no edit, no LUT, no image.
    #[cfg(test)]
    pub(crate) fn for_test() -> Self {
        Self {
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
            database: Mutex::new(None),
            profile_dir: Mutex::new(None),
            generation: Mutex::new(0),
            masks: Mutex::new(None),
            mask_cache: Mutex::new(None),
            red_eyes: Mutex::new(Vec::new()),
        }
    }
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
    /// S-L2: the body and shot the file records, kept even when a
    /// reduced open drops the frame, so the lens database can resolve.
    identity: preview::LensIdentity,
    developed: Mutex<Option<CachedDevelop>>,
    /// S22: the detail-stage result for one edit key on a full open.
    detail_cache: Mutex<Option<preview::DetailCacheEntry>>,
    detail_stats: Mutex<preview::DetailCacheStats>,
    /// S27: the prepared full frame, when a crop needed it.
    prepared: Mutex<Option<Arc<greycard_core::develop::Prepared>>>,
    /// S30: the prepared cache's held bytes, hits, misses and evictions.
    prepared_stats: Mutex<crop::PreparedCacheStats>,
    /// S43: the whole-frame develop before the retouch, with what the
    /// stages after it measured; the dirty-region rail's base.
    retouch_base: Mutex<Option<preview::RetouchBaseCache>>,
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

/// The film effects this build can render, one bit each: halation,
/// diffusion, and the white-balance crossover.
pub const GC_FILM_HALATION: u32 = 1;
pub const GC_FILM_DIFFUSION: u32 = 2;
pub const GC_FILM_WB_CROSSOVER: u32 = 4;
/// Every film effect this build knows.
pub const GC_FILM_EFFECTS: u32 = GC_FILM_HALATION | GC_FILM_DIFFUSION | GC_FILM_WB_CROSSOVER;

/// What this build renders of the film effects, as bits
/// ([`GC_FILM_EFFECTS`]).
///
/// The ABI version is unchanged: this is an additive export with no
/// struct or signature change, and the parameters themselves travel in
/// the edit JSON as the `film` section of the edit schema.
#[unsafe(no_mangle)]
pub extern "C" fn gc_film_effects_capability() -> u32 {
    GC_FILM_EFFECTS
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
            database: Mutex::new(None),
            profile_dir: Mutex::new(None),
            generation: Mutex::new(0),
            masks: Mutex::new(None),
            mask_cache: Mutex::new(None),
            red_eyes: Mutex::new(Vec::new()),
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
                let (fujifilm, base_lift, red_eyes) =
                    match serde_json::from_str::<serde_json::Value>(text) {
                        Ok(value) => {
                            let (fujifilm, base_lift) = preview::parse_fujifilm(&value);
                            (fujifilm, base_lift, redeye::parse(&value))
                        }
                        Err(_) => (preview::FujifilmRequest::default(), 0.0, Vec::new()),
                    };
                let engine = unsafe { &*engine };
                *engine.edit.lock().unwrap_or_else(|e| e.into_inner()) = Some(edit);
                *engine.fujifilm.lock().unwrap_or_else(|e| e.into_inner()) = fujifilm;
                *engine.base_lift.lock().unwrap_or_else(|e| e.into_inner()) = base_lift;
                *engine.red_eyes.lock().unwrap_or_else(|e| e.into_inner()) = red_eyes;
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

/// M2: set the engine's local adjustments (masks) from a serialized
/// mask set (version 1, the design's schema). Invalid JSON, an
/// unsupported version or an unknown shape kind is rejected with a
/// message; the default engine ignores the set.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_masks_set_json(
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
                unsafe { set_error(error, error_len, "mask JSON is not UTF-8") };
                return GC_ERR_INVALID_ARGUMENT;
            }
        };
        match mask::MaskSet::from_json(text) {
            Ok(set) => {
                let engine = unsafe { &*engine };
                *engine.masks.lock().unwrap_or_else(|e| e.into_inner()) = Some(set);
                // The painted rasters are keyed by the set's hash; drop
                // the old view rather than hold a set no one reads.
                *engine.mask_cache.lock().unwrap_or_else(|e| e.into_inner()) = None;
                GC_OK
            }
            Err(e) => {
                unsafe { set_error(error, error_len, &e) };
                GC_ERR_INVALID_ARGUMENT
            }
        }
    }));
    result.unwrap_or_else(|_| {
        unsafe { set_error(error, error_len, "panic in gc_masks_set_json") };
        GC_ERR_PANIC
    })
}

/// M2: clear the masks, the no-mask path.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_masks_clear(engine: *mut GcEngine) -> i32 {
    if engine.is_null() {
        return GC_ERR_INVALID_ARGUMENT;
    }
    let engine = unsafe { &*engine };
    *engine.masks.lock().unwrap_or_else(|e| e.into_inner()) = None;
    *engine.mask_cache.lock().unwrap_or_else(|e| e.into_inner()) = None;
    GC_OK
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
                let identity = preview::LensIdentity::of(&frame);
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
                                identity: identity.clone(),
                                developed: Mutex::new(None),
                                detail_cache: Mutex::new(None),
                                detail_stats: Mutex::new(preview::DetailCacheStats::default()),
                                prepared: Mutex::new(None),
                                prepared_stats: Mutex::new(crop::PreparedCacheStats::default()),
                                retouch_base: Mutex::new(None),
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
                    identity,
                    developed: Mutex::new(None),
                    detail_cache: Mutex::new(None),
                    detail_stats: Mutex::new(preview::DetailCacheStats::default()),
                    prepared: Mutex::new(None),
                    prepared_stats: Mutex::new(crop::PreparedCacheStats::default()),
                    retouch_base: Mutex::new(None),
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

/// S43: a dirty region of the current edit's develop, from the cached
/// whole-frame develop before the retouch. The ROI is in canvas pixels
/// and the target must be its own size. A request the region rail
/// cannot serve answers [`GC_ERR_REGION_FALLBACK`] with a reason, and
/// the caller renders the whole frame.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_preview_region(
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
        if !out_info.is_null() {
            unsafe {
                *out_info = GcPreviewInfo {
                    struct_size: std::mem::size_of::<GcPreviewInfo>() as u32,
                    abi_version: GC_ABI_VERSION,
                    required_size: required,
                    width: d.target_width,
                    height: d.target_height,
                    stride: d.target_width.saturating_mul(4),
                    format: GC_PIXEL_BGRA8,
                }
            };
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
        match preview::render_retouch_region(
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
            Err(preview::RegionError::Fallback(reason)) => {
                unsafe { set_error(error, error_len, reason) };
                GC_ERR_REGION_FALLBACK
            }
            Err(preview::RegionError::Failed(e)) => {
                unsafe { set_error(error, error_len, &e) };
                GC_ERR_IO
            }
        }
    }));
    result.unwrap_or_else(|_| {
        unsafe { set_error(error, error_len, "panic in gc_preview_region") };
        GC_ERR_PANIC
    })
}

/// S43: release the whole-frame base the dirty-region rail keeps.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_retouch_cache_clear(
    _engine: *mut GcEngine,
    image: *mut GcImage,
) -> i32 {
    if image.is_null() {
        return GC_ERR_INVALID_ARGUMENT;
    }
    let image_ref = unsafe { &*image };
    preview::clear_retouch_base(image_ref);
    GC_OK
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
        let (region, _white) = match crate::crop::develop_crop(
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
    src_len_bytes: usize,
    dst: *mut f32,
    dst_len_bytes: usize,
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
        // S50: the lengths and the info are bytes, matching gc_debug_linear
        // and the interleaved f32 RGB the buffer holds.
        let Some(stride) = d.width.checked_mul(3 * 4) else {
            unsafe { set_error(error, error_len, "image width overflows the stride") };
            return GC_ERR_INVALID_ARGUMENT;
        };
        let Some(required) = (d.width as u64)
            .checked_mul(d.height as u64)
            .and_then(|pixels| pixels.checked_mul(3 * 4))
        else {
            unsafe { set_error(error, error_len, "image size overflows") };
            return GC_ERR_INVALID_ARGUMENT;
        };
        let info = GcDebugImageInfo {
            struct_size: std::mem::size_of::<GcDebugImageInfo>() as u32,
            abi_version: GC_ABI_VERSION,
            required_size: required,
            width: d.width,
            height: d.height,
            stride,
            format: GC_PIXEL_F32_RGB_SRGB,
        };
        if !out_info.is_null() {
            unsafe { *out_info = info };
        }
        if (src_len_bytes as u64) < required {
            unsafe { set_error(error, error_len, "source buffer is too small") };
            return GC_ERR_BUFFER_TOO_SMALL;
        }
        if dst.is_null() {
            unsafe { set_error(error, error_len, "destination buffer is null") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        if (dst_len_bytes as u64) < required {
            unsafe { set_error(error, error_len, "destination buffer is too small") };
            return GC_ERR_BUFFER_TOO_SMALL;
        }
        // The size check above keeps this within the caller's buffer.
        let elements = (required / std::mem::size_of::<f32>() as u64) as usize;
        let input = unsafe { std::slice::from_raw_parts(src, elements) };
        let engine_ref = unsafe { &*engine };
        match preview::debug_finish(engine_ref, d.width as usize, d.height as usize, input) {
            Ok(out) => {
                if (out.len() as u64) * std::mem::size_of::<f32>() as u64 > dst_len_bytes as u64 {
                    unsafe { set_error(error, error_len, "destination buffer is too small") };
                    return GC_ERR_BUFFER_TOO_SMALL;
                }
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
        let cancelled_by_hook = CancelFlag::new();
        let mut hook = |stage: &'static str, fraction: f32| -> bool {
            progress(stage, 0.25 + fraction * 0.70);
            cancelled_by_hook.check(cancelled())
        };
        // M2: masks ride the finish as locals; the no-mask rail keeps
        // the vendored `render_finish_first` untouched.
        let mut locals = prepared
            .masks
            .as_ref()
            .map(|v| mask::convert::locals(&v.set, prepared.white.as_ref(), &v.rasters))
            .unwrap_or_default();
        mask::convert::refine_locals(
            &mut locals,
            &prepared.source,
            prepared.source.height as f32 / prepared.source.width.max(1) as f32,
            baked.light.exposure,
            baked.light.exposure,
        );
        let rendered = if locals.is_empty() {
            let frame = preview::frame_closure(&edit, picture.width, picture.height);
            export::render_finish_first(picture, &baked, &settings, frame, &mut hook)
                .map_err(|e| e.to_string())
        } else {
            preview::export_finish_first_masked(
                &edit,
                &baked,
                picture,
                (prepared.source.width, prepared.source.height),
                &locals,
                &settings,
                &mut hook,
            )
        };
        let rendered = match rendered {
            Ok(r) => r,
            Err(_) if cancelled_by_hook.was_cancelled() => return GC_ERR_CANCELLED,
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
        let cancelled_by_hook = CancelFlag::new();
        let mut hook = |stage: &'static str, fraction: f32| -> bool {
            if let Some(f) = d.progress {
                if let Ok(name) = std::ffi::CString::new(stage) {
                    unsafe { f(name.as_ptr(), fraction, d.user) };
                }
            }
            cancelled_by_hook.check(cancelled())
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
            Err(_) if cancelled_by_hook.was_cancelled() => return GC_ERR_CANCELLED,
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
}/// S-L2: the counts a loaded lensfun snapshot reports, checked against
/// the app's manifest.
#[repr(C)]
#[derive(Clone, Copy)]
pub struct GcLensDbInfo {
    pub struct_size: u32,
    pub abi_version: u32,
    pub cameras: u32,
    pub lenses: u32,
    pub mounts: u32,
}

/// S-L2: the lens section's controls, as the edit holds them.
#[repr(C)]
#[derive(Clone, Copy)]
pub struct GcLensCorrectionParams {
    pub struct_size: u32,
    pub abi_version: u32,
    pub enabled: u32,
    pub profile: u32,
    pub distortion: u32,
    pub chromatic_aberration: u32,
    pub vignetting: u32,
    pub auto_scale: u32,
    pub scale: f32,
    /// A `poly3` `k1` set by hand, on top of the profile's.
    pub manual: f32,
    /// Red and blue radius fractions set by hand.
    pub ca_red: f32,
    pub ca_blue: f32,
    pub reserved: u32,
}

/// S-L2: load the verified snapshot directory. A database that does not
/// parse clears any previous one; a stale database must not correct.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_lens_database_set(
    engine: *mut GcEngine,
    dir: *const c_char,
    out_info: *mut GcLensDbInfo,
    error: *mut c_char,
    error_len: usize,
) -> i32 {
    let result = catch_unwind(AssertUnwindSafe(|| {
        if engine.is_null() {
            unsafe { set_error(error, error_len, "engine is null") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        let Some(dir) = (unsafe { c_path(dir) }) else {
            unsafe { set_error(error, error_len, "database directory is null or not UTF-8") };
            return GC_ERR_INVALID_ARGUMENT;
        };
        match Database::load_dir(&dir) {
            Ok(db) => {
                let db = Arc::new(db);
                if !out_info.is_null() {
                    unsafe {
                        *out_info = GcLensDbInfo {
                            struct_size: std::mem::size_of::<GcLensDbInfo>() as u32,
                            abi_version: GC_ABI_VERSION,
                            cameras: db.cameras.len() as u32,
                            lenses: db.lenses.len() as u32,
                            mounts: db.mounts.len() as u32,
                        }
                    };
                }
                let engine = unsafe { &*engine };
                *engine.database.lock().unwrap_or_else(|e| e.into_inner()) = Some(db);
                GC_OK
            }
            Err(e) => {
                let engine = unsafe { &*engine };
                *engine.database.lock().unwrap_or_else(|e| e.into_inner()) = None;
                unsafe { set_error(error, error_len, &format!("lens database: {e}")) };
                GC_ERR_IO
            }
        }
    }));
    result.unwrap_or_else(|_| {
        unsafe { set_error(error, error_len, "panic in gc_lens_database_set") };
        GC_ERR_PANIC
    })
}

/// S-L2: the folder Adobe `.lcp` profiles are listed from and imported
/// into.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_lens_profile_dir_set(
    engine: *mut GcEngine,
    dir: *const c_char,
    error: *mut c_char,
    error_len: usize,
) -> i32 {
    let result = catch_unwind(AssertUnwindSafe(|| {
        if engine.is_null() {
            unsafe { set_error(error, error_len, "engine is null") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        let Some(dir) = (unsafe { c_path(dir) }) else {
            unsafe { set_error(error, error_len, "profile directory is null or not UTF-8") };
            return GC_ERR_INVALID_ARGUMENT;
        };
        if let Err(e) = std::fs::create_dir_all(&dir) {
            unsafe { set_error(error, error_len, &format!("profile directory: {e}")) };
            return GC_ERR_IO;
        }
        let engine = unsafe { &*engine };
        *engine.profile_dir.lock().unwrap_or_else(|e| e.into_inner()) = Some(dir);
        GC_OK
    }));
    result.unwrap_or_else(|_| {
        unsafe { set_error(error, error_len, "panic in gc_lens_profile_dir_set") };
        GC_ERR_PANIC
    })
}

/// Writes a JSON reply, or asks for its size.
unsafe fn write_json(dst: *mut u8, dst_len: usize, out_len: *mut usize, bytes: &[u8]) -> i32 {
    if !out_len.is_null() {
        unsafe { *out_len = bytes.len() };
    }
    if dst.is_null() || dst_len < bytes.len() {
        return GC_ERR_BUFFER_TOO_SMALL;
    }
    unsafe { std::ptr::copy_nonoverlapping(bytes.as_ptr(), dst, bytes.len()) };
    GC_OK
}

fn lens_counts(db: Option<&Database>) -> serde_json::Value {
    match db {
        Some(db) => serde_json::json!({
            "cameras": db.cameras.len(),
            "lenses": db.lenses.len(),
            "mounts": db.mounts.len(),
        }),
        None => serde_json::Value::Null,
    }
}

/// S-L2: what the database makes of the image's file: the body, the
/// lens, the match quality and what the profile carries.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_lens_resolve(
    engine: *mut GcEngine,
    image: *mut GcImage,
    dst: *mut u8,
    dst_len: usize,
    out_len: *mut usize,
    error: *mut c_char,
    error_len: usize,
) -> i32 {
    let result = catch_unwind(AssertUnwindSafe(|| {
        if engine.is_null() || image.is_null() {
            unsafe { set_error(error, error_len, "engine or image is null") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        let engine = unsafe { &*engine };
        let image = unsafe { &*image };
        let db = engine
            .database
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .clone();
        let value = match db.as_deref() {
            None => serde_json::json!({
                "status": "no_database",
                "camera": null,
                "lens": null,
                "from_body": false,
                "quality": "none",
                "offers": { "distortion": false, "chromatic_aberration": false, "vignetting": false },
                "counts": lens_counts(None),
            }),
            Some(db) => {
                let report = preview::resolve_from_file(db, &image.identity);
                let named = image.identity.shot.lens_model.clone();
                // The accepted auto-scale magnification, for the UI and
                // the framing table; none for an approximate name, which
                // the automatic path does not correct.
                let size = (
                    image.info.display_width as usize,
                    image.info.display_height as usize,
                );
                let scale = preview::automatic_correction(db, &image.identity, size)
                    .map(|c| c.scale_for(size.0 as f32, size.1 as f32));
                let status = if report.lens.is_none() {
                    if named.is_none() { "no_lens_name" } else { "not_matched" }
                } else {
                    match report.quality {
                        preview::MatchQuality::Exact => "matched",
                        preview::MatchQuality::Approximate => "approximate",
                        preview::MatchQuality::FromBody => "from_body",
                        preview::MatchQuality::None => "none",
                    }
                };
                serde_json::json!({
                    "status": status,
                    "camera": report.camera,
                    "lens": report.lens,
                    "lens_from_file": named,
                    "from_body": report.quality == preview::MatchQuality::FromBody,
                    "quality": match report.quality {
                        preview::MatchQuality::Exact => "exact",
                        preview::MatchQuality::Approximate => "approximate",
                        preview::MatchQuality::FromBody => "from_body",
                        preview::MatchQuality::None => "none",
                    },
                    "offers": {
                        "distortion": report.offers.0,
                        "chromatic_aberration": report.offers.1,
                        "vignetting": report.offers.2,
                    },
                    "scale": scale,
                    "counts": lens_counts(Some(db)),
                })
            }
        };
        let bytes = serde_json::to_vec(&value).unwrap_or_default();
        unsafe { write_json(dst, dst_len, out_len, &bytes) }
    }));
    result.unwrap_or_else(|_| {
        unsafe { set_error(error, error_len, "panic in gc_lens_resolve") };
        GC_ERR_PANIC
    })
}

/// S-L2: the database's lenses for the image's body, scope 0 on its
/// mounts and 1 for an adapter, plus the Adobe profiles in the profile
/// folder. A camera the database does not know lists none.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_lens_list(
    engine: *mut GcEngine,
    image: *mut GcImage,
    scope: u32,
    dst: *mut u8,
    dst_len: usize,
    out_len: *mut usize,
    error: *mut c_char,
    error_len: usize,
) -> i32 {
    let result = catch_unwind(AssertUnwindSafe(|| {
        if engine.is_null() || image.is_null() {
            unsafe { set_error(error, error_len, "engine or image is null") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        let engine = unsafe { &*engine };
        let image = unsafe { &*image };
        let db = engine
            .database
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .clone();
        let profile_dir = engine
            .profile_dir
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .clone();
        let (make, model, shot, raw) = image.identity.tuple();
        let camera = db.as_deref().and_then(|db| db.camera(make, model));
        let mut lenses = Vec::new();
        if let (Some(db), Some(camera)) = (db.as_deref(), camera) {
            let listed = if scope == 1 {
                db.lenses_off_mount(camera)
            } else {
                db.lenses_for(camera)
            };
            lenses = listed
                .into_iter()
                .map(|l| {
                    serde_json::json!({
                        "name": l.name(),
                        "maker": l.maker_name(),
                        "off_mount": scope == 1,
                        "source": "database",
                        "carries": {
                            "distortion": !l.distortion.is_empty(),
                            "chromatic_aberration": !l.tca.is_empty(),
                            "vignetting": !l.vignetting.is_empty(),
                        },
                    })
                })
                .collect();
        }
        let lcp: Vec<serde_json::Value> = profile_dir
            .as_deref()
            .map(|dir| {
                greycard_lens::lcp::list_in(dir)
                    .into_iter()
                    .map(|row| {
                        serde_json::json!({
                            "name": row.lens,
                            "file": row.file,
                            "source": "lcp",
                            "made_on_this_body": row.made_on(make, model),
                        })
                    })
                    .collect()
            })
            .unwrap_or_default();
        let value = serde_json::json!({
            "camera": camera.map(|c| c.models[0].clone()),
            "scope": if scope == 1 { "off_mount" } else { "on_mount" },
            "lenses": lenses,
            "lcp": lcp,
            "counts": lens_counts(db.as_deref()),
            "shot": {
                "lens_model": shot.lens_model,
                "focal_length": shot.focal_length,
                "f_number": shot.f_number,
                "raw": raw,
            },
        });
        let bytes = serde_json::to_vec(&value).unwrap_or_default();
        unsafe { write_json(dst, dst_len, out_len, &bytes) }
    }));
    result.unwrap_or_else(|_| {
        unsafe { set_error(error, error_len, "panic in gc_lens_list") };
        GC_ERR_PANIC
    })
}

/// S-L2: the lens the edit uses: 0 the file's, 1 one of the database's
/// by name, 2 an Adobe profile by file name in the profile folder.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_lens_set_choice(
    engine: *mut GcEngine,
    kind: u32,
    name: *const c_char,
    error: *mut c_char,
    error_len: usize,
) -> i32 {
    let result = catch_unwind(AssertUnwindSafe(|| {
        if engine.is_null() {
            unsafe { set_error(error, error_len, "engine is null") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        let choice = match kind {
            0 => greycard_edit::LensChoice::FromFile,
            1 => match unsafe { c_text(name) } {
                Some(n) if !n.is_empty() => greycard_edit::LensChoice::Database(n),
                _ => {
                    unsafe { set_error(error, error_len, "a database lens needs a name") };
                    return GC_ERR_INVALID_ARGUMENT;
                }
            },
            2 => match unsafe { c_text(name) } {
                Some(n) if !n.is_empty() => greycard_edit::LensChoice::Lcp(n),
                _ => {
                    unsafe { set_error(error, error_len, "an Adobe profile needs a file name") };
                    return GC_ERR_INVALID_ARGUMENT;
                }
            },
            _ => {
                unsafe { set_error(error, error_len, "lens choice kind must be 0, 1 or 2") };
                return GC_ERR_INVALID_ARGUMENT;
            }
        };
        let engine = unsafe { &*engine };
        let mut slot = engine.edit.lock().unwrap_or_else(|e| e.into_inner());
        let edit = slot.get_or_insert_with(Edit::default);
        edit.lens.chosen = choice;
        GC_OK
    }));
    result.unwrap_or_else(|_| {
        unsafe { set_error(error, error_len, "panic in gc_lens_set_choice") };
        GC_ERR_PANIC
    })
}

/// S-L2: the lens section's switches, manual distortion, aberration,
/// scale and auto-scale.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_lens_set_correction(
    engine: *mut GcEngine,
    params: *const GcLensCorrectionParams,
    error: *mut c_char,
    error_len: usize,
) -> i32 {
    let result = catch_unwind(AssertUnwindSafe(|| {
        if engine.is_null() || params.is_null() {
            unsafe { set_error(error, error_len, "engine or params is null") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        let p = unsafe { &*params };
        if p.struct_size < std::mem::size_of::<GcLensCorrectionParams>() as u32 {
            unsafe { set_error(error, error_len, "lens params struct is too small") };
            return GC_ERR_ABI;
        }
        // GreyCard's own limits: a poly3 k1 of 0.5 and a radius
        // fraction of 0.01.
        const MAX_MANUAL: f32 = 0.5;
        const MAX_MANUAL_CA: f32 = 0.01;
        let engine = unsafe { &*engine };
        let mut slot = engine.edit.lock().unwrap_or_else(|e| e.into_inner());
        let edit = slot.get_or_insert_with(Edit::default);
        let lens = &mut edit.lens;
        lens.enabled = p.enabled != 0;
        lens.profile = p.profile != 0;
        lens.distortion = p.distortion != 0;
        lens.chromatic_aberration = p.chromatic_aberration != 0;
        lens.vignetting = p.vignetting != 0;
        lens.auto_scale = p.auto_scale != 0;
        lens.scale = if p.scale.is_finite() { p.scale.clamp(0.5, 2.0) } else { 1.0 };
        lens.manual = if p.manual.is_finite() { p.manual.clamp(-MAX_MANUAL, MAX_MANUAL) } else { 0.0 };
        lens.ca_red = if p.ca_red.is_finite() { p.ca_red.clamp(-MAX_MANUAL_CA, MAX_MANUAL_CA) } else { 0.0 };
        lens.ca_blue = if p.ca_blue.is_finite() { p.ca_blue.clamp(-MAX_MANUAL_CA, MAX_MANUAL_CA) } else { 0.0 };
        GC_OK
    }));
    result.unwrap_or_else(|_| {
        unsafe { set_error(error, error_len, "panic in gc_lens_set_correction") };
        GC_ERR_PANIC
    })
}

/// S-L2: copies an Adobe `.lcp` into the profile folder after reading
/// it once, and returns the file name an edit stores.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_lens_import_lcp(
    engine: *mut GcEngine,
    source: *const c_char,
    dst: *mut u8,
    dst_len: usize,
    out_len: *mut usize,
    error: *mut c_char,
    error_len: usize,
) -> i32 {
    let result = catch_unwind(AssertUnwindSafe(|| {
        if engine.is_null() {
            unsafe { set_error(error, error_len, "engine is null") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        let Some(source) = (unsafe { c_path(source) }) else {
            unsafe { set_error(error, error_len, "source path is null or not UTF-8") };
            return GC_ERR_INVALID_ARGUMENT;
        };
        let engine = unsafe { &*engine };
        let Some(dir) = engine
            .profile_dir
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .clone()
        else {
            unsafe { set_error(error, error_len, "no profile directory is set") };
            return GC_ERR_IO;
        };
        let Some(file_name) = source.file_name().and_then(|n| n.to_str()) else {
            unsafe { set_error(error, error_len, "source has no file name") };
            return GC_ERR_INVALID_ARGUMENT;
        };
        if !file_name.to_ascii_lowercase().ends_with(".lcp") {
            unsafe { set_error(error, error_len, "not an .lcp profile") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        if greycard_lens::lcp::Lcp::read(&source).is_err() {
            unsafe { set_error(error, error_len, "the file is not a readable Adobe lens profile") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        let target = dir.join(file_name);
        if let Err(e) = std::fs::copy(&source, &target) {
            unsafe { set_error(error, error_len, &format!("import: {e}")) };
            return GC_ERR_IO;
        }
        unsafe { write_json(dst, dst_len, out_len, file_name.as_bytes()) }
    }));
    result.unwrap_or_else(|_| {
        unsafe { set_error(error, error_len, "panic in gc_lens_import_lcp") };
        GC_ERR_PANIC
    })
}
#[cfg(test)]
mod lens_tests {
    use super::preview::{self, LensIdentity, MatchQuality};
    use greycard_core::raw::Shot;
    use greycard_lens::Database;

    fn database() -> Database {
        let mut db = Database::default();
        db.read_xml(
            r#"<?xml version="1.0" encoding="UTF-8"?>
<lensdatabase version="2">
    <camera>
        <maker>Canon</maker>
        <model>Canon EOS R5</model>
        <mount>Canon RF</mount>
        <cropfactor>1.0</cropfactor>
    </camera>
    <lens>
        <maker>Canon</maker>
        <model>Canon RF 85mm F2 MACRO IS STM</model>
        <mount>Canon RF</mount>
        <cropfactor>1.0</cropfactor>
        <calibration>
            <distortion model="poly3" focal="85" k1="-0.001"/>
            <tca model="poly3" focal="85" br="0.0001" vr="1.0001" bb="0" vb="1.0002"/>
            <vignetting model="pa" focal="85" aperture="2" distance="10" k1="-0.3" k2="0.1" k3="0"/>
        </calibration>
    </lens>
    <lens>
        <maker>Sigma</maker>
        <model>Sigma 35mm f/1.4 DG HSM | A</model>
        <mount>Canon RF</mount>
        <cropfactor>1.0</cropfactor>
        <calibration>
            <distortion model="poly3" focal="35" k1="-0.01"/>
        </calibration>
    </lens>
    <camera>
        <maker>Canon</maker>
        <model>Canon PowerShot SX710 HS</model>
        <mount>canonSX710HS</mount>
        <cropfactor>5.6</cropfactor>
    </camera>
    <lens>
        <maker>Canon</maker>
        <model>Canon PowerShot SX710 HS &amp; compatibles, with CHDK's DNG</model>
        <mount>canonSX710HS</mount>
        <cropfactor>5.6</cropfactor>
        <calibration>
            <distortion model="ptlens" focal="5" a="0.03" b="-0.11" c="-0.01"/>
        </calibration>
    </lens>
</lensdatabase>
"#,
        )
        .unwrap();
        db
    }

    fn identity(model: &str, lens: Option<&str>, focal: f32) -> LensIdentity {
        LensIdentity {
            make: "Canon".into(),
            model: model.into(),
            shot: Shot {
                lens_model: lens.map(str::to_string),
                focal_length: Some(focal),
                f_number: Some(2.0),
                ..Default::default()
            },
            raw: true,
            orientation: greycard_core::raw::Orientation::Normal,
        }
    }

    #[test]
    fn a_known_lens_resolves_exactly_and_corrects() {
        let db = database();
        let id = identity("EOS R5", Some("RF85mm F2 MACRO IS STM"), 85.0);
        let report = preview::resolve_from_file(&db, &id);
        assert_eq!(report.camera.as_deref(), Some("Canon EOS R5"));
        assert_eq!(report.lens.as_deref(), Some("Canon RF 85mm F2 MACRO IS STM"));
        assert_eq!(report.quality, MatchQuality::Exact);
        assert!(preview::automatic_correction(&db, &id, (6000, 4000)).is_some());
    }

    #[test]
    fn an_approximate_name_resolves_but_does_not_correct_by_itself() {
        let db = database();
        let id = identity("EOS R5", Some("Sigma 35mm F1.4 DG DN | Art"), 35.0);
        let report = preview::resolve_from_file(&db, &id);
        assert_eq!(report.quality, MatchQuality::Approximate);
        assert_eq!(report.lens.as_deref(), Some("Sigma 35mm f/1.4 DG HSM | A"));
        assert!(preview::automatic_correction(&db, &id, (6000, 4000)).is_none());
    }

    #[test]
    fn a_compact_body_gives_its_fixed_lens() {
        let db = database();
        let id = identity("PowerShot SX710 HS", None, 5.5);
        let report = preview::resolve_from_file(&db, &id);
        assert_eq!(report.quality, MatchQuality::FromBody);
        assert!(report.lens.is_some());
        assert!(preview::automatic_correction(&db, &id, (4608, 3456)).is_some());
    }

    #[test]
    fn bad_database_numbers_do_not_poison_the_correction() {
        let mut db = Database::default();
        db.read_xml(
            r#"<?xml version="1.0" encoding="UTF-8"?>
<lensdatabase version="2">
    <camera>
        <maker>Canon</maker>
        <model>Canon EOS R5</model>
        <mount>Canon RF</mount>
        <cropfactor>0</cropfactor>
    </camera>
    <camera>
        <maker>Canon</maker>
        <model>Canon EOS R6</model>
        <mount>Canon RF</mount>
        <cropfactor>1.6</cropfactor>
    </camera>
    <lens>
        <maker>Canon</maker>
        <model>Canon RF 85mm F2 MACRO IS STM</model>
        <mount>Canon RF</mount>
        <cropfactor>1.0</cropfactor>
        <calibration>
            <distortion model="poly3" focal="NaN" k1="-0.001"/>
            <distortion model="poly3" focal="85" k1="-0.001"/>
            <vignetting model="pa" focal="85" aperture="2" distance="10" k1="-0.3" k2="0.1" k3="0"/>
        </calibration>
    </lens>
    <lens>
        <maker>Sigma</maker>
        <model>Sigma 35mm f/1.4 DG HSM | A</model>
        <mount>Canon RF</mount>
        <cropfactor>inf</cropfactor>
        <calibration>
            <distortion model="poly3" focal="35" k1="-0.01"/>
        </calibration>
    </lens>
</lensdatabase>"#,
        )
        .unwrap();
        // The impossible crop factors refuse their entries; the good
        // ones stay.
        assert_eq!(db.cameras.len(), 1);
        assert_eq!(db.lenses.len(), 1);
        let id = identity("EOS R6", Some("RF85mm F2 MACRO IS STM"), 85.0);
        let c = preview::automatic_correction(&db, &id, (6000, 4000))
            .expect("the good entries still correct");
        for v in [c.radius_scale, c.vignetting_scale] {
            assert!(v.is_finite() && v > 0.0, "{v}");
        }
    }
}

#[cfg(test)]
mod mask_abi_tests {
    use super::*;
    use std::ffi::CString;

    fn set_json() -> CString {
        CString::new(
            r#"{"version":1,"masks":[{"id":1,"mask":{"components":[{"shape":{"kind":"linear","from":[0.0,0.1],"to":[1.0,0.1]}}]},"look":{"exposure":0.3}}]}"#,
        )
        .unwrap()
    }

    fn call(engine: &mut GcEngine, json: &CStr, error: &mut [u8]) -> i32 {
        unsafe {
            gc_masks_set_json(
                engine,
                json.as_ptr(),
                0,
                error.as_mut_ptr().cast(),
                error.len(),
            )
        }
    }

    #[test]
    fn the_mask_abi_sets_and_clears() {
        let mut engine = GcEngine::for_test();
        let json = set_json();
        let mut error = [0u8; 256];
        // A CString's length without the terminator is what the ABI
        // counts; pass it explicitly.
        let code = unsafe {
            gc_masks_set_json(
                &mut engine,
                json.as_ptr(),
                json.as_bytes().len(),
                error.as_mut_ptr().cast(),
                error.len(),
            )
        };
        assert_eq!(code, GC_OK);
        assert!(engine.masks.lock().unwrap().is_some());
        assert_eq!(unsafe { gc_masks_clear(&mut engine) }, GC_OK);
        assert!(engine.masks.lock().unwrap().is_none());
        // A zero length reads no bytes and is invalid JSON.
        let code = call(&mut engine, &json, &mut error);
        assert_eq!(code, GC_ERR_INVALID_ARGUMENT);
        assert!(!set_error_text(&error).is_empty());
    }

    #[test]
    fn the_mask_abi_rejects_a_bad_version_and_a_bad_shape() {
        let mut engine = GcEngine::for_test();
        let mut error = [0u8; 256];
        for bad in [
            r#"{"version":2,"masks":[]}"#,
            r#"{"version":1,"masks":[{"mask":{"components":[{"shape":{"kind":"spiral"}}]}}]}"#,
        ] {
            let json = CString::new(bad).unwrap();
            let code = unsafe {
                gc_masks_set_json(
                    &mut engine,
                    json.as_ptr(),
                    json.as_bytes().len(),
                    error.as_mut_ptr().cast(),
                    error.len(),
                )
            };
            assert_eq!(code, GC_ERR_INVALID_ARGUMENT, "{bad}");
            assert!(!set_error_text(&error).is_empty(), "{bad}");
        }
    }

    fn set_error_text(error: &[u8]) -> String {
        let len = error.iter().position(|b| *b == 0).unwrap_or(error.len());
        String::from_utf8_lossy(&error[..len]).into_owned()
    }
}

#[cfg(test)]
mod debug_finish_abi_tests {
    use super::*;

    fn desc(width: u32, height: u32, abi: u32) -> GcDebugImageDesc {
        GcDebugImageDesc {
            struct_size: std::mem::size_of::<GcDebugImageDesc>() as u32,
            abi_version: abi,
            width,
            height,
            roi_x: 0,
            roi_y: 0,
            roi_width: 0,
            roi_height: 0,
            format: GC_PIXEL_F32_RGB_LINEAR_WORKING,
            reserved: 0,
        }
    }

    fn finish(
        engine: &mut GcEngine,
        desc: &GcDebugImageDesc,
        src: &[f32],
        src_len_bytes: usize,
        dst: &mut [f32],
        dst_len_bytes: usize,
    ) -> (i32, GcDebugImageInfo) {
        let mut info = GcDebugImageInfo {
            struct_size: 0,
            abi_version: 0,
            required_size: 0,
            width: 0,
            height: 0,
            stride: 0,
            format: 0,
        };
        let mut error = [0u8; 256];
        let code = unsafe {
            gc_debug_finish(
                engine,
                desc,
                src.as_ptr(),
                src_len_bytes,
                dst.as_mut_ptr(),
                dst_len_bytes,
                &mut info,
                error.as_mut_ptr().cast(),
                error.len(),
            )
        };
        (code, info)
    }

    #[test]
    fn the_finish_abi_is_ten_and_rejects_nine() {
        let mut engine = GcEngine::for_test();
        let (w, h) = (16u32, 12u32);
        let src = vec![0.25f32; (w * h * 3) as usize];
        let mut dst = vec![0f32; src.len()];
        let bytes = src.len() * std::mem::size_of::<f32>();

        let (code, info) = finish(
            &mut engine,
            &desc(w, h, GC_ABI_VERSION - 1),
            &src,
            bytes,
            &mut dst,
            bytes,
        );
        assert_eq!(code, GC_ERR_ABI);
        assert_eq!(info.required_size, 0);

        let (code, info) = finish(
            &mut engine,
            &desc(w, h, GC_ABI_VERSION),
            &src,
            bytes,
            &mut dst,
            bytes,
        );
        assert_eq!(code, GC_OK);
        assert_eq!(info.abi_version, GC_ABI_VERSION);
        assert_eq!(info.required_size, bytes as u64);
        assert_eq!(info.stride, w * 3 * 4);
        assert_eq!(info.format, GC_PIXEL_F32_RGB_SRGB);
    }

    #[test]
    fn element_lengths_are_rejected_as_bytes() {
        let mut engine = GcEngine::for_test();
        let (w, h) = (4u32, 3u32);
        let elements = (w * h * 3) as usize;
        let src = vec![0.25f32; elements];
        let mut dst = vec![0f32; elements];
        let bytes = elements * std::mem::size_of::<f32>();
        // The old contract was f32 element counts, a quarter of the bytes;
        // the info already advertised bytes.
        let (code, info) = finish(
            &mut engine,
            &desc(w, h, GC_ABI_VERSION),
            &src,
            elements,
            &mut dst,
            bytes,
        );
        assert_eq!(code, GC_ERR_BUFFER_TOO_SMALL);
        assert_eq!(info.required_size, bytes as u64);
        let (code, _) = finish(
            &mut engine,
            &desc(w, h, GC_ABI_VERSION),
            &src,
            bytes,
            &mut dst,
            elements,
        );
        assert_eq!(code, GC_ERR_BUFFER_TOO_SMALL);
    }

    #[test]
    fn the_cancel_flag_classifies_by_the_hook_not_the_error_text() {
        let flag = CancelFlag::new();
        assert!(flag.check(false));
        assert!(!flag.was_cancelled());
        assert!(!flag.check(true));
        assert!(flag.was_cancelled());
    }
}

#[cfg(test)]
mod film_effects_tests {
    use super::*;

    /// Each film effect is one bit of the answer, and the query returns
    /// them all.
    #[test]
    fn the_capability_is_each_bit_once() {
        assert_eq!(gc_film_effects_capability(), GC_FILM_EFFECTS);
        assert_eq!(
            GC_FILM_EFFECTS,
            GC_FILM_HALATION | GC_FILM_DIFFUSION | GC_FILM_WB_CROSSOVER
        );
        let bits = [GC_FILM_HALATION, GC_FILM_DIFFUSION, GC_FILM_WB_CROSSOVER];
        for (i, a) in bits.iter().enumerate() {
            assert_ne!(*a, 0);
            for b in &bits[i + 1..] {
                assert_eq!(a & b, 0, "{a} and {b} share a bit");
            }
        }
    }
}

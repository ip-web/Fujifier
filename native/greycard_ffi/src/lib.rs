// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright 2024 Fujifier Project / Isidore Paulin
//
// S10 skeleton: open + metadata only. Rendering is deliberately not
// implemented yet. The boundary is zero-copy for caller buffers: preview
// pixels are written into the caller's buffer, never into an internal copy.

use std::ffi::{c_char, c_void, CStr};
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::path::PathBuf;
use std::sync::Mutex;

use greycard_core::decode::decode_path_with_metadata;
use greycard_core::raw::{Orientation, RawFrame, SensorLayout};
use greycard_edit::Edit;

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
    generation: Mutex<u64>,
}

pub struct GcImage {
    frame: RawFrame,
    info: GcImageInfo,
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

fn image_info(frame: &RawFrame) -> GcImageInfo {
    let (raw_w, raw_h) = match frame.crop {
        Some(r) => (r.width, r.height),
        None => (frame.width, frame.height),
    };
    let (display_w, display_h) = match frame.orientation {
        Orientation::Transpose
        | Orientation::Rotate90
        | Orientation::Transverse
        | Orientation::Rotate270 => (raw_h, raw_w),
        _ => (raw_w, raw_h),
    };
    let mut info = GcImageInfo {
        struct_size: std::mem::size_of::<GcImageInfo>() as u32,
        abi_version: GC_ABI_VERSION,
        full_width: display_w as u32,
        full_height: display_h as u32,
        display_width: display_w as u32,
        display_height: display_h as u32,
        orientation: frame.orientation.to_exif() as u32,
        is_monochrome: matches!(frame.layout, SensorLayout::Monochrome) as u32,
        has_full_resolution: 1,
        baseline_exposure: frame.dng.baseline_exposure.unwrap_or(0.0),
        as_shot_kelvin: 0.0,
        as_shot_tint: 0.0,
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
                let engine = unsafe { &*engine };
                *engine.edit.lock().unwrap_or_else(|e| e.into_inner()) = Some(edit);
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
        match decode_path_with_metadata(&path) {
            Ok((frame, _metadata)) => {
                let info = image_info(&frame);
                if !out_info.is_null() {
                    unsafe { *out_info = info };
                }
                let image = Box::new(GcImage { frame, info });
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
        let _ = (image_ref.frame.width, image_ref.frame.height, image_ref.info.full_width);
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
        // S10: open and metadata only. The buffer size contract is already
        // exercised; no pixels are written yet.
        unsafe { set_error(error, error_len, "rendering is not implemented") };
        GC_ERR_NOT_IMPLEMENTED
    }));
    result.unwrap_or_else(|_| {
        unsafe { set_error(error, error_len, "panic in gc_preview") };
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
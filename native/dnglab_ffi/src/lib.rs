// SPDX-License-Identifier: LGPL-2.1
// Copyright 2024 Fujifier Project / Isidore Paulin

use std::ffi::CStr;
use std::fs::File;
use std::io::BufWriter;
use std::io::Write;
use std::os::raw::c_char;
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::path::PathBuf;
use std::sync::{Once, OnceLock};
use lensfun::{Database as LensfunDatabase, Lens as LensfunLens, Modifier as LensfunModifier};
use rawler::dng::DngCompression;
use rawler::dng::convert::{ConvertParams, convert_raw_file};
use rawler::decoders::{Orientation, RawDecodeParams, WellKnownIFD, supported_extensions};
use rawler::imgop::{
    chromatic_adaption::adapt_bradford,
    develop::{Intermediate, ProcessingStep, RawDevelop},
    matrix::{IDENTITY_MATRIX_3, multiply, normalize, pseudo_inverse, transform_1d},
    sensor::{
        Demosaic, SensorType,
        bayer::{bilinear::Bilinear4Channel, ppg::PPGDemosaic, superpixel::Superpixel3Channel},
        xtrans::{bilinear::XTransBilinearDemosaic, markesteijn::XTransMarkesteijnDemosaic},
    },
    xyz::{Illuminant, SRGB_TO_XYZ_D65},
};
use rawler::pixarray::{Color2D, PixF32};
use rawler::rawimage::RawPhotometricInterpretation;
use rawler::rawsource::RawSource;
use rawler::tags::DngTag;
use rayon::prelude::*;

#[cfg(not(target_os = "ios"))]
#[global_allocator]
static GLOBAL: mimalloc::MiMalloc = mimalloc::MiMalloc;

static INIT_HOOK: Once = Once::new();

/// The panic payload as one line, whatever type the panicking code used.
fn panic_message(payload: &(dyn std::any::Any + Send)) -> String {
    if let Some(s) = payload.downcast_ref::<&str>() {
        (*s).to_string()
    } else if let Some(s) = payload.downcast_ref::<String>() {
        s.clone()
    } else {
        "non-string panic payload".to_string()
    }
}

/// One concise line per panic: the default hook's multi-thread dump is
/// what the original empty hook suppressed, but suppressing everything
/// also hid the panic from a console or CI log. The message is still
/// caught by catch_unwind and returned in error_msg_buf.
fn panic_notice(info: &std::panic::PanicHookInfo<'_>) -> String {
    match info.location() {
        Some(loc) => format!(
            "dnglab_ffi: panic at {}:{}: {}",
            loc.file(),
            loc.line(),
            panic_message(info.payload())
        ),
        None => format!("dnglab_ffi: panic: {}", panic_message(info.payload())),
    }
}

fn ensure_panic_hook_installed() {
    INIT_HOOK.call_once(|| {
        std::panic::set_hook(Box::new(|info| {
            eprintln!("{}", panic_notice(info));
        }));
    });
}

/// Returns the library version string.
#[unsafe(no_mangle)]
pub extern "C" fn dnglab_version() -> *const c_char {
    c"0.8.0-ffi".as_ptr()
}

/// Checks if an extension (e.g. "raf", "arw", "cr2") is supported by the rawler engine.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn dnglab_is_extension_supported(ext_ptr: *const c_char) -> bool {
    ensure_panic_hook_installed();
    let result = catch_unwind(AssertUnwindSafe(|| {
        if ext_ptr.is_null() {
            return false;
        }
        let ext_str = match unsafe { CStr::from_ptr(ext_ptr) }.to_str() {
            Ok(s) => s.trim_start_matches('.').to_lowercase(),
            Err(_) => return false,
        };

        let supported = supported_extensions();
        supported.iter().any(|&e| e.eq_ignore_ascii_case(&ext_str))
    }));

    result.unwrap_or(false)
}

/// Converts a RAW camera file to DNG using lossless compression.
///
/// Returns:
///   0 on success
///   Non-zero on error (and populates error_msg_buf with a null-terminated message if provided)
#[unsafe(no_mangle)]
pub unsafe extern "C" fn dnglab_convert_file(
    input_path_ptr: *const c_char,
    output_path_ptr: *const c_char,
    embed_raw: bool,
    error_msg_buf: *mut c_char,
    error_msg_buf_len: usize,
) -> i32 {
    unsafe {
        dnglab_convert_file_with_options(
            input_path_ptr,
            output_path_ptr,
            embed_raw,
            true,
            error_msg_buf,
            error_msg_buf_len,
        )
    }
}

/// Converts a RAW camera file to DNG with explicit compression selection.
///
/// Returns:
///   0 on success
///   Non-zero on error (and populates error_msg_buf with a null-terminated message if provided)
#[unsafe(no_mangle)]
pub unsafe extern "C" fn dnglab_convert_file_with_options(
    input_path_ptr: *const c_char,
    output_path_ptr: *const c_char,
    embed_raw: bool,
    lossless_compression: bool,
    error_msg_buf: *mut c_char,
    error_msg_buf_len: usize,
) -> i32 {
    ensure_panic_hook_installed();

    let result = catch_unwind(AssertUnwindSafe(|| {
        if input_path_ptr.is_null() || output_path_ptr.is_null() {
            set_error(error_msg_buf, error_msg_buf_len, "Null pointer passed for input or output path");
            return -1;
        }

        let input_str = match unsafe { CStr::from_ptr(input_path_ptr) }.to_str() {
            Ok(s) => s,
            Err(_) => {
                set_error(error_msg_buf, error_msg_buf_len, "Input path is not valid UTF-8");
                return -2;
            }
        };

        let output_str = match unsafe { CStr::from_ptr(output_path_ptr) }.to_str() {
            Ok(s) => s,
            Err(_) => {
                set_error(error_msg_buf, error_msg_buf_len, "Output path is not valid UTF-8");
                return -3;
            }
        };

        let in_path = PathBuf::from(input_str);
        let out_path = PathBuf::from(output_str);

        if !in_path.exists() {
            set_error(error_msg_buf, error_msg_buf_len, &format!("Input file does not exist: {}", in_path.display()));
            return -4;
        }

        if out_path.exists() {
            if let Err(e) = std::fs::remove_file(&out_path) {
                set_error(error_msg_buf, error_msg_buf_len, &format!("Cannot overwrite existing file {}: {e}", out_path.display()));
                return -5;
            }
        }

        let file = match File::create(&out_path) {
            Ok(f) => f,
            Err(e) => {
                set_error(error_msg_buf, error_msg_buf_len, &format!("Failed to create destination file {}: {e}", out_path.display()));
                return -6;
            }
        };
        let mut writer = BufWriter::new(file);

        let mut params = ConvertParams::default();
        params.embedded = embed_raw;
        params.compression = if lossless_compression {
            DngCompression::Lossless
        } else {
            DngCompression::Uncompressed
        };
        params.software = "Fujifier / DNGLab Native".into();

        match convert_raw_file(&in_path, &mut writer, &params) {
            // D1-003: BufWriter's drop ignores a failed write, so the
            // buffered bytes are flushed and the file synced before the
            // conversion is called a success.
            Ok(_) => match finish_output(&mut writer) {
                Ok(()) => 0,
                Err(e) => {
                    set_error(
                        error_msg_buf,
                        error_msg_buf_len,
                        &format!("Failed to flush destination file {}: {e}", out_path.display()),
                    );
                    drop(writer);
                    let _ = std::fs::remove_file(&out_path);
                    -7
                }
            },
            Err(e) => {
                let err_str = e.to_string();
                if err_str.contains("Unknown camera") || err_str.contains("Couldn't find a decoder") {
                    drop(writer);
                    let _ = std::fs::remove_file(&out_path);
                    if let Some(norm) = try_create_temp_with_normalized_camera(&in_path, &err_str) {
                        let retry_res = (|| -> Result<(), String> {
                            let file = File::create(&out_path).map_err(|e| e.to_string())?;
                            let mut retry_writer = BufWriter::new(file);
                            convert_raw_file(&norm.path, &mut retry_writer, &params).map_err(|e| e.to_string())?;
                            finish_output(&mut retry_writer).map_err(|e| e.to_string())?;
                            Ok(())
                        })();
                        let _ = std::fs::remove_file(&norm.path);
                        if retry_res.is_ok() {
                            if norm.is_5d_minolta {
                                restore_minolta_5d_model(&out_path);
                            }
                            return 0;
                        }
                        // The retry may have left a partial DNG behind.
                        let _ = std::fs::remove_file(&out_path);
                    }
                } else {
                    drop(writer);
                    let _ = std::fs::remove_file(&out_path);
                }

                if err_str.contains("HighEfficency") {
                    set_error(error_msg_buf, error_msg_buf_len, "Nikon High Efficiency (HE/HE*) raw compression uses the proprietary intoPIX TicoRAW codec. Open-source decoders cannot decode it. Please set your camera to 'Lossless compression' RAW.");
                    return -7;
                }

                if err_str.contains("arw6") {
                    set_error(error_msg_buf, error_msg_buf_len, "Sony ARW6 wavelet compression is an experimental format not supported by open-source decoders. Standard Sony Compressed and Lossless Compressed RAW modes are fully supported.");
                    return -7;
                }

                if err_str.contains("PowerShot Pro70") || err_str.contains("PowerShot Pr070") {
                    set_error(error_msg_buf, error_msg_buf_len, "Canon PowerShot Pro70 uses a legacy non-Bayer CYGM sensor which is unsupported for DNG conversion.");
                    return -7;
                }

                set_error(error_msg_buf, error_msg_buf_len, &format!("Raw decode failed: {e}"));
                -7
            }
        }
    }));

    match result {
        Ok(code) => code,
        Err(panic_err) => {
            // Remove incomplete output file on panic
            if !output_path_ptr.is_null() {
                if let Ok(s) = unsafe { CStr::from_ptr(output_path_ptr) }.to_str() {
                    let _ = std::fs::remove_file(s);
                }
            }

            let msg = if let Some(s) = panic_err.downcast_ref::<&str>() {
                format!("Raw decode failed (decoder panic): {s}")
            } else if let Some(s) = panic_err.downcast_ref::<String>() {
                format!("Raw decode failed (decoder panic): {s}")
            } else {
                "Raw decode failed (internal decoder panic)".to_string()
            };

            let is_pro70 = if !input_path_ptr.is_null() {
                if let Ok(s) = unsafe { CStr::from_ptr(input_path_ptr) }.to_str() {
                    let p = std::path::Path::new(s);
                    p.to_string_lossy().to_ascii_lowercase().contains("pro70")
                        || std::fs::read(p).map_or(false, |b| {
                            b.windows(15).any(|w| w == b"PowerShot Pro70" || w == b"PowerShot Pr070")
                        })
                } else {
                    false
                }
            } else {
                false
            };

            if is_pro70 || msg.contains("PowerShot Pro70") || msg.contains("PowerShot Pr070") {
                set_error(
                    error_msg_buf,
                    error_msg_buf_len,
                    "Canon PowerShot Pro70 uses a legacy non-Bayer CYGM sensor which is unsupported for DNG conversion.",
                );
            } else {
                set_error(error_msg_buf, error_msg_buf_len, &msg);
            }
            -99
        }
    }
}

fn set_error(buf: *mut c_char, len: usize, msg: &str) {
    if buf.is_null() || len == 0 {
        return;
    }
    let bytes = msg.as_bytes();
    let copy_len = bytes.len().min(len - 1);
    unsafe {
        std::ptr::copy_nonoverlapping(bytes.as_ptr() as *const c_char, buf, copy_len);
        *buf.add(copy_len) = 0;
    }
}

/// D1-003: flushes the buffered writes and syncs the file, so neither a
/// failed write nor a failed sync is lost with the writer.
fn finish_output(writer: &mut BufWriter<File>) -> std::io::Result<()> {
    checked_finish(writer, |w| w.get_ref().sync_all())
}

fn checked_finish<W: Write>(
    writer: &mut W,
    sync: impl FnOnce(&mut W) -> std::io::Result<()>,
) -> std::io::Result<()> {
    writer.flush()?;
    sync(writer)
}

struct NormalizedCamera {
    path: PathBuf,
    is_5d_minolta: bool,
}

fn replace_bytes_in_place(data: &mut [u8], err_str: &str, err_hint: Option<&str>, target: &[u8], replacement: &[u8]) -> bool {
    if target.is_empty() || replacement.len() != target.len() || data.len() < target.len() {
        return false;
    }
    let hint_matches = err_hint.map_or(false, |h| err_str.contains(h));
    if !hint_matches && !data.windows(target.len()).any(|w| w == target) {
        return false;
    }
    let mut modified = false;
    let mut i = 0;
    while i <= data.len() - target.len() {
        if &data[i..i + target.len()] == target {
            data[i..i + target.len()].copy_from_slice(replacement);
            modified = true;
            i += target.len();
        } else {
            i += 1;
        }
    }
    modified
}

fn try_create_temp_with_normalized_camera(path: &std::path::Path, err_str: &str) -> Option<NormalizedCamera> {
    let mut data = std::fs::read(path).ok()?;
    let mut modified = false;
    let mut is_5d = false;

    let simple_rules: &[(&str, &[u8], &[u8])] = &[
        ("PENTAX Corporation", b"PENTAX Corporation", b"PENTAX\0           "),
        ("Creo/Leaf", b"<tiff:Make>Creo/Leaf</tiff:Make>", b"<tiff:Make>Leaf</tiff:Make>     "),
        ("K2000", b"PENTAX K2000", b"PENTAX K-m  "),
        ("ILME-FX2", b"ILME-FX2", b"ILME-FX3"),
        ("DMC-GM1S", b"DMC-GM1S", b"DMC-GM1\0"),
        ("FZ45", b"DC-FZ45\0", b"DMC-FZ45"),
        ("NIKON 1 S1", b"NIKON 1 S1", b"NIKON 1 J2"),
        ("NIKON 1 J4", b"NIKON 1 J4", b"NIKON 1 V3"),
        ("NIKON D1H", b"NIKON D1H", b"NIKON D1\0"),
        ("P7700", b"COOLPIX P7700", b"COOLPIX P7800"),
        ("DiMAGE 5", b"DiMAGE 5", b"DiMAGE 7"),
        ("EK-GN120", b"EK-GN120", b"NX300\0\0\0"),
    ];

    for (hint, target, replacement) in simple_rules {
        if replace_bytes_in_place(&mut data, err_str, Some(hint), target, replacement) {
            modified = true;
        }
    }

    // Konica Minolta MRW: 5D -> 7D variants (requires restoring 5D name on the resulting DNG)
    let minolta_pairs: [(&[u8], &[u8]); 4] = [
        (b"DYNAX 5D", b"DYNAX 7D"),
        (b"MAXXUM 5D", b"MAXXUM 7D"),
        (b"ALPHA-5 DIGITAL", b"ALPHA-7 DIGITAL"),
        (b"ALPHA SWEET DIGITAL", b"ALPHA-7 DIGITAL    "),
    ];
    for (target, replacement) in minolta_pairs {
        let hint = std::str::from_utf8(target).ok();
        if replace_bytes_in_place(&mut data, err_str, hint, target, replacement) {
            modified = true;
            is_5d = true;
        }
    }

    // SAMSUNG TECHWIN GX-1L -> PENTAX *ist D
    if replace_bytes_in_place(&mut data, err_str, Some("SAMSUNG TECHWIN"), b"SAMSUNG TECHWIN", b"PENTAX\0        ") {
        modified = true;
        replace_bytes_in_place(&mut data, err_str, None, b"GX-1L", b"*istD");
    }

    // HASSELBLAD Lunar -> SONY NEX-7
    if err_str.contains("Lunar") || (err_str.contains("HASSELBLAD") && data.windows(5).any(|w| w == b"Lunar")) {
        if replace_bytes_in_place(&mut data, err_str, Some("HASSELBLAD"), b"HASSELBLAD", b"SONY\0     ") {
            modified = true;
        }
        if replace_bytes_in_place(&mut data, err_str, Some("Lunar"), b"Lunar", b"NEX-7") {
            modified = true;
        }
    }

    if !modified {
        return None;
    }

    let temp_dir = std::env::temp_dir();
    let ext = path.extension().and_then(|e| e.to_str()).unwrap_or("raw");
    let temp_name = format!(
        "fujify_fix_{}_{}.{}",
        std::process::id(),
        std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).ok()?.as_nanos(),
        ext
    );
    let temp_path = temp_dir.join(temp_name);
    std::fs::write(&temp_path, &data).ok()?;
    Some(NormalizedCamera {
        path: temp_path,
        is_5d_minolta: is_5d,
    })
}

fn restore_minolta_5d_model(path: &std::path::Path) {
    if let Ok(mut dng_data) = std::fs::read(path) {
        let pairs: [(&[u8], &[u8]); 3] = [
            (b"DYNAX 7D", b"DYNAX 5D"),
            (b"MAXXUM 7D", b"MAXXUM 5D"),
            (b"ALPHA-7 DIGITAL", b"ALPHA-5 DIGITAL"),
        ];
        let mut fixed = false;
        for (target, replacement) in pairs {
            for i in 0..dng_data.len().saturating_sub(target.len()) {
                if &dng_data[i..i + target.len()] == target {
                    dng_data[i..i + target.len()].copy_from_slice(replacement);
                    fixed = true;
                }
            }
        }
        if fixed {
            let _ = std::fs::write(path, &dng_data);
        }
    }
}

/// Output buffer for `dnglab_decode_linear_rgb`.
/// Pixels are interleaved f32 RGB in unclipped Linear sRGB (D65), already cropped and oriented.
#[repr(C)]
pub struct RawLinearBuffer {
    pub data: *mut f32,
    pub len: usize,
    pub width: u32,
    pub height: u32,
    pub wb_coeffs: [f32; 4],
    pub cam_to_srgb: [f32; 9],
    pub baseline_exposure: f32,
    pub orientation: u16,
    pub is_monochrome: u8,
}

/// Frees the pixel buffer allocated by `dnglab_decode_linear_rgb`.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn dnglab_free_linear_buffer(data_ptr: *mut f32, len: usize) {
    if data_ptr.is_null() || len == 0 {
        return;
    }
    let _ = catch_unwind(AssertUnwindSafe(|| unsafe {
        let slice_ptr = std::ptr::slice_from_raw_parts_mut(data_ptr, len);
        drop(Box::from_raw(slice_ptr));
    }));
}

/// Decodes a RAW file into unclipped Linear sRGB (D65) float32 pixels with highlight recovery,
/// white balance, camera matrix transform, default crop, EXIF orientation, and optional downsampling.
///
/// If `max_edge > 0`, uses fast preview demosaicing when appropriate and resamples the output
/// so `max(width, height) <= max_edge`. Pass `max_edge = 0` for full-resolution export.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn dnglab_decode_linear_rgb(
    input_path_ptr: *const c_char,
    max_edge: u32,
    out_buf: *mut RawLinearBuffer,
    error_msg_buf: *mut c_char,
    error_msg_buf_len: usize,
) -> i32 {
    ensure_panic_hook_installed();

    let result = catch_unwind(AssertUnwindSafe(|| {
        if input_path_ptr.is_null() || out_buf.is_null() {
            set_error(error_msg_buf, error_msg_buf_len, "Null pointer passed to dnglab_decode_linear_rgb");
            return -1;
        }

        let input_str = match unsafe { CStr::from_ptr(input_path_ptr) }.to_str() {
            Ok(s) => s,
            Err(_) => {
                set_error(error_msg_buf, error_msg_buf_len, "Input path is not valid UTF-8");
                return -2;
            }
        };

        let in_path = PathBuf::from(input_str);
        if !in_path.exists() {
            set_error(error_msg_buf, error_msg_buf_len, &format!("Input file does not exist: {}", in_path.display()));
            return -4;
        }

        match decode_linear_rgb_internal(&in_path, max_edge) {
            Ok(buf) => {
                unsafe { *out_buf = buf; }
                0
            }
            Err(err_str) => {
                if err_str.contains("Unknown camera") || err_str.contains("Couldn't find a decoder") {
                    if let Some(norm) = try_create_temp_with_normalized_camera(&in_path, &err_str) {
                        let retry = decode_linear_rgb_internal(&norm.path, max_edge);
                        let _ = std::fs::remove_file(&norm.path);
                        if let Ok(buf) = retry {
                            unsafe { *out_buf = buf; }
                            return 0;
                        }
                    }
                }
                set_error(error_msg_buf, error_msg_buf_len, &err_str);
                -7
            }
        }
    }));

    match result {
        Ok(code) => code,
        Err(panic_err) => {
            let msg = if let Some(s) = panic_err.downcast_ref::<&str>() {
                format!("Raw linear decode failed (decoder panic): {s}")
            } else if let Some(s) = panic_err.downcast_ref::<String>() {
                format!("Raw linear decode failed (decoder panic): {s}")
            } else {
                "Raw linear decode failed (internal decoder panic)".to_string()
            };
            set_error(error_msg_buf, error_msg_buf_len, &msg);
            -99
        }
    }
}

fn decode_linear_rgb_internal(in_path: &std::path::Path, max_edge: u32) -> Result<RawLinearBuffer, String> {
    let rawfile = RawSource::new(in_path).map_err(|e| format!("Raw open failed: {e}"))?;
    let decoder = rawler::get_decoder(&rawfile).map_err(|e| format!("Raw decoder lookup failed: {e}"))?;
    let raw_params = RawDecodeParams { image_index: 0 };

    let mut rawimage = decoder.raw_image(&rawfile, &raw_params, false).map_err(|e| format!("Raw decode failed: {e}"))?;
    let metadata = decoder.raw_metadata(&rawfile, &raw_params).map_err(|e| format!("Metadata read failed: {e}"))?;

    let baseline_exposure = extract_baseline_exposure(decoder.as_ref());
    let orientation = metadata
        .exif
        .orientation
        .map(Orientation::from_u16)
        .filter(|o| *o != Orientation::Unknown)
        .unwrap_or(rawimage.orientation);

    rawimage.apply_scaling().map_err(|e| format!("Scaling failed: {e}"))?;

    let is_preview = max_edge > 0;
    let is_monochrome = if rawimage.is_monochrome() { 1u8 } else { 0u8 };

    let mut wb = if rawimage.wb_coeffs[0].is_nan() || rawimage.wb_coeffs[0] <= 0.0 || rawimage.wb_coeffs[1] <= 0.0 {
        rawimage.neutralwb()
    } else {
        rawimage.wb_coeffs
    };
    let g_wb = if wb[1] > 0.0 && wb[1].is_finite() { wb[1] } else { 1.0 };
    wb = [
        if wb[0].is_finite() && wb[0] > 0.0 { wb[0] / g_wb } else { 1.0 },
        1.0,
        if wb[2].is_finite() && wb[2] > 0.0 { wb[2] / g_wb } else { 1.0 },
        if wb[3].is_finite() && wb[3] > 0.0 { wb[3] / g_wb } else { 1.0 },
    ];

    let cam2rgb = compute_cam_to_srgb(&rawimage);
    let cam_to_srgb_flat = [
        cam2rgb[0][0], cam2rgb[0][1], cam2rgb[0][2],
        cam2rgb[1][0], cam2rgb[1][1], cam2rgb[1][2],
        cam2rgb[2][0], cam2rgb[2][1], cam2rgb[2][2],
    ];

    let mut used_superpixel = false;
    let mut rgb_pixels: Color2D<f32, 3> = match &rawimage.photometric {
        RawPhotometricInterpretation::Cfa(config) => {
            if rawimage.cpp != 1 {
                return Err(format!("Unexpected CFA cpp={}", rawimage.cpp));
            }
            let raw_f32 = PixF32::new_with(rawimage.data.as_f32().into_owned(), rawimage.width, rawimage.height);
            let roi = if rawimage.active_area.is_some() && rawimage.fuji_rotation_width.is_some() {
                raw_f32.rect()
            } else {
                rawimage.active_area.unwrap_or_else(|| raw_f32.rect())
            };

            if config.cfa.is_rgb() && config.sensor == SensorType::Bayer {
                let rgb = if rawimage.fuji_rotation_width.is_some() {
                    let dev = RawDevelop::new_with(&[
                        ProcessingStep::Demosaic,
                        ProcessingStep::FujiRotate,
                        ProcessingStep::CropActiveArea,
                    ]);
                    match dev.develop_intermediate(&rawimage).map_err(|e| format!("SuperCCD demosaic failed: {e}"))? {
                        Intermediate::ThreeColor(c) => c,
                        _ => return Err("Unexpected SuperCCD intermediate format".to_string()),
                    }
                } else if is_preview && (roi.width() / 2) >= (max_edge as usize) {
                    used_superpixel = true;
                    Superpixel3Channel::new().demosaic(&raw_f32, &config.cfa, &config.colors, roi)
                } else {
                    PPGDemosaic::new().demosaic(&raw_f32, &config.cfa, &config.colors, roi)
                };
                apply_highlight_recovery_and_cam2srgb(rgb, &wb, &cam2rgb)
            } else if config.cfa.is_rgb() && config.sensor == SensorType::Xtrans {
                let rgb = if is_preview {
                    XTransBilinearDemosaic::new().demosaic(&raw_f32, &config.cfa, &config.colors, roi)
                } else {
                    XTransMarkesteijnDemosaic::new_pass_1().demosaic(&raw_f32, &config.cfa, &config.colors, roi)
                };
                apply_highlight_recovery_and_cam2srgb(rgb, &wb, &cam2rgb)
            } else if config.cfa.unique_colors() == 4 && config.sensor == SensorType::Bayer {
                let four = Bilinear4Channel::new().demosaic(&raw_f32, &config.cfa, &config.colors, roi);
                convert_4ch_to_srgb(four, &wb, &rawimage)
            } else {
                return Err(format!("Unsupported CFA sensor layout: {:?}", config.sensor));
            }
        }
        RawPhotometricInterpretation::LinearRaw => {
            let f32_data = rawimage.data.as_f32();
            match rawimage.cpp {
                3 => {
                    let mut rgb = Color2D::<f32, 3>::new_with(
                        f32_data.chunks_exact(3).map(|x| [x[0], x[1], x[2]]).collect(),
                        rawimage.width,
                        rawimage.height,
                    );
                    if let Some(active) = rawimage.active_area {
                        rgb = rgb.crop(active);
                    }
                    apply_highlight_recovery_and_cam2srgb(rgb, &wb, &cam2rgb)
                }
                4 => {
                    let mut four = Color2D::<f32, 4>::new_with(
                        f32_data.chunks_exact(4).map(|x| [x[0], x[1], x[2], x[3]]).collect(),
                        rawimage.width,
                        rawimage.height,
                    );
                    if let Some(active) = rawimage.active_area {
                        four = four.crop(active);
                    }
                    convert_4ch_to_srgb(four, &wb, &rawimage)
                }
                1 => {
                    let mut mono = Color2D::<f32, 3>::new_with(
                        f32_data.iter().map(|&v| [v, v, v]).collect(),
                        rawimage.width,
                        rawimage.height,
                    );
                    if let Some(active) = rawimage.active_area {
                        mono = mono.crop(active);
                    }
                    mono
                }
                other => return Err(format!("Unsupported LinearRaw cpp={other}")),
            }
        }
        RawPhotometricInterpretation::BlackIsZero => {
            let f32_data = rawimage.data.as_f32();
            let mut mono = Color2D::<f32, 3>::new_with(
                f32_data.iter().map(|&v| [v, v, v]).collect(),
                rawimage.width,
                rawimage.height,
            );
            if let Some(active) = rawimage.active_area {
                mono = mono.crop(active);
            }
            mono
        }
    };

    // Apply default crop (adapted to active_area and superpixel scale)
    if let Some(mut crop) = rawimage.crop_area.or(rawimage.active_area) {
        if rawimage.photometric != RawPhotometricInterpretation::BlackIsZero {
            if let Some(active_area) = &rawimage.active_area {
                if rawimage.fuji_rotation_width.is_none() {
                    crop = crop.adapt(active_area);
                }
            }
        }
        if used_superpixel {
            crop.scale(0.5);
        }
        if crop.d.w > 0 && crop.d.h > 0 && crop.p.x + crop.d.w <= rgb_pixels.width && crop.p.y + crop.d.h <= rgb_pixels.height {
            if crop.d != rgb_pixels.dim() {
                rgb_pixels = rgb_pixels.crop(crop);
            }
        }
    }

    // Apply EXIF Orientation directly to the pixel buffer
    let (oriented_data, mut out_w, mut out_h) = apply_orientation_to_rgb(&rgb_pixels.data, rgb_pixels.width, rgb_pixels.height, orientation);

    // Optional high-quality area/bilinear downsampling for preview
    let final_data = if max_edge > 0 && (out_w.max(out_h) as u32) > max_edge {
        let scale = max_edge as f64 / (out_w.max(out_h) as f64);
        let dst_w = ((out_w as f64 * scale).round() as usize).max(1);
        let dst_h = ((out_h as f64 * scale).round() as usize).max(1);
        let down = downsample_rgb_area(&oriented_data, out_w, out_h, dst_w, dst_h);
        out_w = dst_w;
        out_h = dst_h;
        down
    } else {
        oriented_data
    };

    let mut flat: Vec<f32> = Vec::with_capacity(final_data.len() * 3);
    for p in &final_data {
        flat.push(p[0]);
        flat.push(p[1]);
        flat.push(p[2]);
    }

    let len = flat.len();
    let boxed: Box<[f32]> = flat.into_boxed_slice();
    let data_ptr = Box::into_raw(boxed) as *mut f32;

    Ok(RawLinearBuffer {
        data: data_ptr,
        len,
        width: out_w as u32,
        height: out_h as u32,
        wb_coeffs: wb,
        cam_to_srgb: cam_to_srgb_flat,
        baseline_exposure,
        orientation: orientation.to_u16(),
        is_monochrome,
    })
}

fn extract_baseline_exposure(decoder: &dyn rawler::decoders::Decoder) -> f32 {
    if let Ok(Some(ifd)) = decoder.ifd(WellKnownIFD::VirtualDngRootTags) {
        if let Some(entry) = ifd.get_entry(DngTag::BaselineExposure) {
            if let Ok(Some(v)) = entry.value.get_f32(0) {
                if v.is_finite() && (-10.0..=10.0).contains(&v) {
                    return v;
                }
            }
        }
    }
    0.0
}

fn compute_cam_to_srgb(rawimage: &rawler::RawImage) -> [[f32; 3]; 3] {
    let mut xyz2cam: [[f32; 3]; 4] = [[0.0; 3]; 4];
    let (illu, matrix) = rawimage
        .color_matrix_find_first([
            Illuminant::D65,
            Illuminant::A,
            Illuminant::B,
            Illuminant::C,
            Illuminant::D50,
            Illuminant::D55,
            Illuminant::D75,
            Illuminant::Daylight,
            Illuminant::Flash,
        ])
        .unwrap_or_else(|| (Illuminant::D65, IDENTITY_MATRIX_3.as_flattened().to_vec()));

    let d65_matrix = if illu == Illuminant::D65 {
        matrix
    } else if matrix.len() == 9 {
        adapt_bradford(&illu, &Illuminant::D65, &transform_1d::<3, 3>(&matrix).unwrap_or(IDENTITY_MATRIX_3))
            .as_flattened()
            .to_vec()
    } else {
        matrix
    };

    let components = (d65_matrix.len() / 3).min(4);
    for i in 0..components {
        for j in 0..3 {
            xyz2cam[i][j] = d65_matrix[i * 3 + j];
        }
    }

    let rgb2cam = normalize(multiply(&xyz2cam, &SRGB_TO_XYZ_D65));
    let inv = pseudo_inverse(rgb2cam);
    [
        [inv[0][0], inv[0][1], inv[0][2]],
        [inv[1][0], inv[1][1], inv[1][2]],
        [inv[2][0], inv[2][1], inv[2][2]],
    ]
}

#[inline(always)]
fn smoothstep(edge0: f32, edge1: f32, x: f32) -> f32 {
    let t = ((x - edge0) / (edge1 - edge0)).clamp(0.0, 1.0);
    t * t * (3.0 - 2.0 * t)
}

fn apply_highlight_recovery_and_cam2srgb(mut cam: Color2D<f32, 3>, wb: &[f32; 4], cam2rgb: &[[f32; 3]; 3]) -> Color2D<f32, 3> {
    // Guard against DNGs (e.g. Samsung/Android Camera2) whose WhiteLevel scaling leaves linear sensor
    // values > 1.0 (e.g. 16x-64x too bright), which would otherwise trigger [0.92..1.22] highlight desaturation
    // across midtones and turn the entire image black-and-white.
    let step = (cam.data.len() / 8192).max(1);
    let mut samples: Vec<f32> = cam
        .data
        .iter()
        .step_by(step)
        .filter_map(|p| {
            let m = p[0].max(p[1]).max(p[2]);
            if m.is_finite() && m > 0.0 { Some(m) } else { None }
        })
        .collect();
    let inv_scale = if !samples.is_empty() {
        samples.sort_by(|a, b| a.total_cmp(b));
        let p99 = samples[(samples.len() - 1) * 99 / 100];
        if p99 > 1.35 {
            let p998 = samples[(samples.len() - 1) * 998 / 1000].max(p99);
            1.0 / p998
        } else {
            1.0
        }
    } else {
        1.0
    };

    // Purely pixel-local, C1-smooth highlight reconstruction in white-balanced sensor space.
    // Eliminates spatial tile/block artifacts and silhouette halos around trees/buildings
    // while preventing magenta/cyan casts when sensor channels clip asymmetrically (e.g. G clips before R/B).
    cam.data.par_iter_mut().for_each(|p| {
        let r_raw = p[0] * inv_scale;
        let g_raw = p[1] * inv_scale;
        let b_raw = p[2] * inv_scale;

        let mut rw = r_raw * wb[0];
        let mut gw = g_raw * wb[1];
        let mut bw = b_raw * wb[2];

        if r_raw > 0.92 || g_raw > 0.92 || b_raw > 0.92 {
            let cr = smoothstep(0.92, 0.995, r_raw);
            let cg = smoothstep(0.92, 0.995, g_raw);
            let cb = smoothstep(0.92, 0.995, b_raw);

            let wr = 1.0 - cr;
            let wg = 1.0 - cg;
            let wb_u = 1.0 - cb;
            let w_sum = wr + wg + wb_u;

            if w_sum > 0.02 {
                // Reference level from remaining unclipped white-balanced channels:
                // lifts clipped channels (e.g. G clipped below R_wb/B_wb) without altering saturated non-clipped hues.
                let ref_w = (wr * rw + wg * gw + wb_u * bw) / w_sum;
                if cr > 0.0 && ref_w > rw {
                    rw += cr * (ref_w.min(rw * 3.0) - rw);
                }
                if cg > 0.0 && ref_w > gw {
                    gw += cg * (ref_w.min(gw * 3.0) - gw);
                }
                if cb > 0.0 && ref_w > bw {
                    bw += cb * (ref_w.min(bw * 3.0) - bw);
                }
            }

            let mut sr = cam2rgb[0][0] * rw + cam2rgb[0][1] * gw + cam2rgb[0][2] * bw;
            let mut sg = cam2rgb[1][0] * rw + cam2rgb[1][1] * gw + cam2rgb[1][2] * bw;
            let mut sb = cam2rgb[2][0] * rw + cam2rgb[2][1] * gw + cam2rgb[2][2] * bw;

            // Smoothly converge blown-out cores only when ALL 3 un-whitebalanced sensor channels approach saturation
            let min_sensor_raw = r_raw.min(g_raw).min(b_raw);
            let max_clip = cr.max(cg).max(cb);
            if max_clip > 0.0 && min_sensor_raw > 0.94 {
                let neut_w = smoothstep(0.94, 1.02, min_sensor_raw) * max_clip;
                let lum = 0.2126 * sr + 0.7152 * sg + 0.0722 * sb;
                sr += neut_w * (lum - sr);
                sg += neut_w * (lum - sg);
                sb += neut_w * (lum - sb);
            }

            *p = [sr, sg, sb];
        } else {
            *p = [
                cam2rgb[0][0] * rw + cam2rgb[0][1] * gw + cam2rgb[0][2] * bw,
                cam2rgb[1][0] * rw + cam2rgb[1][1] * gw + cam2rgb[1][2] * bw,
                cam2rgb[2][0] * rw + cam2rgb[2][1] * gw + cam2rgb[2][2] * bw,
            ];
        }
    });
    cam
}

fn convert_4ch_to_srgb(four: Color2D<f32, 4>, wb: &[f32; 4], rawimage: &rawler::RawImage) -> Color2D<f32, 3> {
    let mut xyz2cam: [[f32; 3]; 4] = [[0.0; 3]; 4];
    let (_, matrix) = rawimage
        .color_matrix_find_first([Illuminant::D65, Illuminant::A, Illuminant::D50, Illuminant::Daylight])
        .unwrap_or_else(|| (Illuminant::D65, IDENTITY_MATRIX_3.as_flattened().to_vec()));
    let components = (matrix.len() / 3).min(4);
    for i in 0..components {
        for j in 0..3 {
            xyz2cam[i][j] = matrix[i * 3 + j];
        }
    }
    let rgb2cam = normalize(multiply(&xyz2cam, &SRGB_TO_XYZ_D65));
    let cam2rgb = pseudo_inverse(rgb2cam);
    let out: Vec<[f32; 3]> = four
        .data
        .par_iter()
        .map(|pix| {
            let c0 = pix[0] * wb[0];
            let c1 = pix[1] * wb[1];
            let c2 = pix[2] * wb[2];
            let c3 = pix[3] * wb[3];
            [
                cam2rgb[0][0] * c0 + cam2rgb[0][1] * c1 + cam2rgb[0][2] * c2 + cam2rgb[0][3] * c3,
                cam2rgb[1][0] * c0 + cam2rgb[1][1] * c1 + cam2rgb[1][2] * c2 + cam2rgb[1][3] * c3,
                cam2rgb[2][0] * c0 + cam2rgb[2][1] * c1 + cam2rgb[2][2] * c2 + cam2rgb[2][3] * c3,
            ]
        })
        .collect();
    Color2D::new_with(out, four.width, four.height)
}

fn apply_orientation_to_rgb(src: &[[f32; 3]], w: usize, h: usize, orientation: Orientation) -> (Vec<[f32; 3]>, usize, usize) {
    let (transpose, flip_h, flip_v) = orientation.to_flips();
    if !transpose && !flip_h && !flip_v {
        return (src.to_vec(), w, h);
    }
    let (dst_w, dst_h) = if transpose { (h, w) } else { (w, h) };
    let mut dst = vec![[0.0f32; 3]; dst_w * dst_h];
    dst.par_chunks_exact_mut(dst_w).enumerate().for_each(|(dy, row)| {
        for (dx, px) in row.iter_mut().enumerate() {
            // Inverse mapping: given destination (dx, dy), compute source (sx, sy).
            // Orientation::to_flips specifies flip before transpose:
            // (x1, y1) = (flip_h ? w-1-sx : sx, flip_v ? h-1-sy : sy), then transpose swaps (x1, y1).
            let (x1, y1) = if transpose { (dy, dx) } else { (dx, dy) };
            let sx = if flip_h { w - 1 - x1 } else { x1 };
            let sy = if flip_v { h - 1 - y1 } else { y1 };
            *px = src[sy * w + sx];
        }
    });
    (dst, dst_w, dst_h)
}

fn downsample_rgb_area(src: &[[f32; 3]], src_w: usize, src_h: usize, dst_w: usize, dst_h: usize) -> Vec<[f32; 3]> {
    let scale_x = src_w as f32 / dst_w as f32;
    let scale_y = src_h as f32 / dst_h as f32;
    let mut dst = vec![[0.0f32; 3]; dst_w * dst_h];

    dst.par_chunks_exact_mut(dst_w).enumerate().for_each(|(dy, row)| {
        let sy0 = (dy as f32 * scale_y).floor() as usize;
        let sy1 = (((dy + 1) as f32 * scale_y).ceil() as usize).min(src_h).max(sy0 + 1);
        for (dx, px) in row.iter_mut().enumerate() {
            let sx0 = (dx as f32 * scale_x).floor() as usize;
            let sx1 = (((dx + 1) as f32 * scale_x).ceil() as usize).min(src_w).max(sx0 + 1);
            let mut sum0 = 0.0f32;
            let mut sum1 = 0.0f32;
            let mut sum2 = 0.0f32;
            let mut count = 0.0f32;
            for sy in sy0..sy1 {
                let srow = &src[sy * src_w..(sy + 1) * src_w];
                for sx in sx0..sx1 {
                    let p = srow[sx];
                    sum0 += p[0];
                    sum1 += p[1];
                    sum2 += p[2];
                    count += 1.0;
                }
            }
            let inv = 1.0 / count.max(1.0);
            *px = [sum0 * inv, sum1 * inv, sum2 * inv];
        }
    });
    dst
}

// ---------------------------------------------------------------------------
// LensFun (Pure-Rust v0.7.0) Automatic & Manual Lens Profile Correction FFI
// ---------------------------------------------------------------------------

static LENSFUN_DB: OnceLock<Result<LensfunDatabase, String>> = OnceLock::new();

fn get_lensfun_db() -> Result<&'static LensfunDatabase, String> {
    LENSFUN_DB
        .get_or_init(|| LensfunDatabase::load_bundled().map_err(|e| format!("Failed to load Lensfun bundled DB: {e}")))
        .as_ref()
        .map_err(|e| e.clone())
}

fn copy_utf8_to_buf(text: &str, out_buf: *mut c_char, out_len: usize) -> i32 {
    if out_buf.is_null() || out_len == 0 {
        return -1;
    }
    let bytes = text.as_bytes();
    let copy_len = bytes.len().min(out_len - 1);
    unsafe {
        std::ptr::copy_nonoverlapping(bytes.as_ptr(), out_buf as *mut u8, copy_len);
        *(out_buf as *mut u8).add(copy_len) = 0;
    }
    copy_len as i32
}

fn infer_fallback_crop_factor(make: &str, model: &str) -> f32 {
    let m = format!("{} {}", make, model).to_lowercase();
    if m.contains("gfx") || m.contains("x1d") || m.contains("x2d") || m.contains("hasselblad") {
        0.79
    } else if m.contains("olympus") || m.contains("om-1") || m.contains("om system") || m.contains("panasonic") || m.contains("lumix") && !m.contains("dc-s") {
        2.0
    } else if m.contains("fujifilm") || m.contains("x-t") || m.contains("x-pro") || m.contains("x-e") || m.contains("x-h") || m.contains("x100") || m.contains("x-m") || m.contains("gr iii") || m.contains("aps-c") {
        1.5
    } else {
        1.0
    }
}

fn strip_make_prefix<'a>(make: &str, model: &'a str) -> &'a str {
    let mk = make.trim();
    if mk.is_empty() {
        return model.trim();
    }
    let m_trim = model.trim();
    if m_trim.len() > mk.len() && m_trim[..mk.len()].eq_ignore_ascii_case(mk) {
        return m_trim[mk.len()..].trim();
    }
    m_trim
}

/// Automatically matches camera + lens against the bundled Lensfun XML database.
/// Writes `matched|cam_maker|cam_model|crop_factor|lens_maker|lens_model` into `out_buf`.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn dnglab_lensfun_match_profile(
    make_ptr: *const c_char,
    model_ptr: *const c_char,
    lens_ptr: *const c_char,
    out_buf: *mut c_char,
    out_buf_len: usize,
) -> i32 {
    ensure_panic_hook_installed();
    let res = catch_unwind(AssertUnwindSafe(|| {
        let db = match get_lensfun_db() {
            Ok(d) => d,
            Err(_) => return copy_utf8_to_buf("0|||1.000||", out_buf, out_buf_len),
        };

        let make = if make_ptr.is_null() { "" } else { unsafe { CStr::from_ptr(make_ptr) }.to_str().unwrap_or("") };
        let raw_model = if model_ptr.is_null() { "" } else { unsafe { CStr::from_ptr(model_ptr) }.to_str().unwrap_or("") };
        let lens_query = if lens_ptr.is_null() { "" } else { unsafe { CStr::from_ptr(lens_ptr) }.to_str().unwrap_or("") };

        let clean_model = strip_make_prefix(make, raw_model);
        let cam_opt = if !clean_model.is_empty() {
            let mut cams = if !make.is_empty() {
                db.find_cameras(Some(make), clean_model)
            } else {
                Vec::new()
            };
            if cams.is_empty() {
                cams = db.find_cameras(None, clean_model);
            }
            if cams.is_empty() && !raw_model.is_empty() {
                cams = db.find_cameras(None, raw_model);
            }
            cams.into_iter().next()
        } else {
            None
        };

        let crop = cam_opt
            .map(|c| if c.crop_factor > 0.1 { c.crop_factor } else { 1.0 })
            .unwrap_or_else(|| infer_fallback_crop_factor(make, raw_model));

        let cam_maker = cam_opt.map(|c| c.maker.as_str()).unwrap_or(make);
        let cam_model = cam_opt.map(|c| c.model.as_str()).unwrap_or(clean_model);

        let lens_opt = if !lens_query.is_empty() {
            let mut lenses = db.find_lenses(cam_opt, lens_query);
            if lenses.is_empty() && cam_opt.is_some() {
                lenses = db.find_lenses(None, lens_query);
            }
            lenses.into_iter().next()
        } else {
            None
        };

        let out_str = if let Some(lens) = lens_opt {
            format!(
                "1|{}|{}|{:.3}|{}|{}",
                cam_maker.replace('|', " "),
                cam_model.replace('|', " "),
                crop,
                lens.maker.replace('|', " "),
                lens.model.replace('|', " ")
            )
        } else {
            format!(
                "0|{}|{}|{:.3}||",
                cam_maker.replace('|', " "),
                cam_model.replace('|', " "),
                crop
            )
        };
        copy_utf8_to_buf(&out_str, out_buf, out_buf_len)
    }));

    res.unwrap_or(-1)
}

/// Searches the bundled Lensfun database for lenses matching `query` (multi-word substring search).
/// Writes lines `maker|model\n...` into `out_buf`.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn dnglab_lensfun_search_lenses(
    query_ptr: *const c_char,
    make_hint_ptr: *const c_char,
    out_buf: *mut c_char,
    out_buf_len: usize,
) -> i32 {
    ensure_panic_hook_installed();
    let res = catch_unwind(AssertUnwindSafe(|| {
        let db = match get_lensfun_db() {
            Ok(d) => d,
            Err(_) => return copy_utf8_to_buf("", out_buf, out_buf_len),
        };

        let query = if query_ptr.is_null() { "" } else { unsafe { CStr::from_ptr(query_ptr) }.to_str().unwrap_or("") };
        let make_hint = if make_hint_ptr.is_null() { "" } else { unsafe { CStr::from_ptr(make_hint_ptr) }.to_str().unwrap_or("") };
        let hint_lower = make_hint.trim().to_lowercase();
        let tokens: Vec<String> = query
            .split_whitespace()
            .map(|t| t.to_lowercase())
            .filter(|t| !t.is_empty())
            .collect();

        let mut matches: Vec<(i32, &LensfunLens)> = Vec::new();
        for lens in &db.lenses {
            if !tokens.is_empty() {
                let hay = format!("{} {}", lens.maker, lens.model).to_lowercase();
                if !tokens.iter().all(|tok| hay.contains(tok)) {
                    continue;
                }
            }
            let mut prio = 0;
            if !hint_lower.is_empty() {
                if lens.maker.to_lowercase().contains(&hint_lower) {
                    prio += 2;
                } else if lens.mounts.iter().any(|m| m.to_lowercase().contains(&hint_lower)) {
                    prio += 1;
                }
            }
            matches.push((prio, lens));
        }

        matches.sort_by(|a, b| b.0.cmp(&a.0).then_with(|| a.1.maker.cmp(&b.1.maker)).then_with(|| a.1.model.cmp(&b.1.model)));

        let mut out = String::new();
        for (_, lens) in matches.into_iter().take(120) {
            let line = format!("{}|{}\n", lens.maker.replace('|', " "), lens.model.replace('|', " "));
            if out.len() + line.len() + 1 >= out_buf_len {
                break;
            }
            out.push_str(&line);
        }
        copy_utf8_to_buf(&out, out_buf, out_buf_len)
    }));

    res.unwrap_or(-1)
}

#[inline(always)]
fn sample_bilinear_channel(src: &[f32], w: usize, h: usize, sx: f32, sy: f32, ch: usize) -> f32 {
    if !sx.is_finite() || !sy.is_finite() {
        return 0.0;
    }
    let cx = sx.clamp(0.0, (w - 1) as f32);
    let cy = sy.clamp(0.0, (h - 1) as f32);
    let x0 = cx.floor() as usize;
    let y0 = cy.floor() as usize;
    let x1 = (x0 + 1).min(w - 1);
    let y1 = (y0 + 1).min(h - 1);
    let fx = cx - x0 as f32;
    let fy = cy - y0 as f32;

    let v00 = src[(y0 * w + x0) * 3 + ch];
    let v10 = src[(y0 * w + x1) * 3 + ch];
    let v01 = src[(y1 * w + x0) * 3 + ch];
    let v11 = src[(y1 * w + x1) * 3 + ch];

    let top = v00 + fx * (v10 - v00);
    let bot = v01 + fx * (v11 - v01);
    top + fy * (bot - top)
}

/// Applies automatic Lensfun profile + manual optical corrections in parallel over linear RGB float32 pixels.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn dnglab_lensfun_apply_correction(
    src_pixels: *const f32,
    width: u32,
    height: u32,
    crop_factor: f32,
    focal_mm: f32,
    aperture: f32,
    lens_maker_ptr: *const c_char,
    lens_model_ptr: *const c_char,
    enable_distortion: bool,
    distortion_amount: f32,
    enable_tca: bool,
    enable_vignetting: bool,
    vignette_amount: f32,
    manual_distortion: f32,
    manual_ca_red: f32,
    manual_ca_blue: f32,
    manual_vignette: f32,
    constrain_crop: bool,
    dst_pixels: *mut f32,
    error_msg_buf: *mut c_char,
    error_msg_buf_len: usize,
) -> i32 {
    ensure_panic_hook_installed();
    let result = catch_unwind(AssertUnwindSafe(|| {
        if src_pixels.is_null() || dst_pixels.is_null() || width < 4 || height < 4 {
            set_error(error_msg_buf, error_msg_buf_len, "Invalid buffer for lens correction");
            return -1;
        }

        let w = width as usize;
        let h = height as usize;
        let total = w * h * 3;
        let src = unsafe { std::slice::from_raw_parts(src_pixels, total) };
        let dst = unsafe { std::slice::from_raw_parts_mut(dst_pixels, total) };

        let lens_maker = if lens_maker_ptr.is_null() { "" } else { unsafe { CStr::from_ptr(lens_maker_ptr) }.to_str().unwrap_or("") };
        let lens_model = if lens_model_ptr.is_null() { "" } else { unsafe { CStr::from_ptr(lens_model_ptr) }.to_str().unwrap_or("") };

        let focal = if focal_mm > 1.0 && focal_mm.is_finite() { focal_mm } else { 35.0 };
        let f_stop = if aperture >= 0.7 && aperture.is_finite() { aperture } else { 4.0 };
        let crop = if crop_factor > 0.1 && crop_factor.is_finite() { crop_factor } else { 1.0 };

        let mut lf_dist_mod: Option<LensfunModifier> = None;
        let mut lf_tca_mod: Option<LensfunModifier> = None;
        let mut lf_vig_mod: Option<LensfunModifier> = None;

        // IE-007: why the automatic profile contributed nothing, as an
        // additive negative code (0 = applied, or nothing requested). The
        // no-op branch below is the only place that returns it, so manual
        // corrections still apply.
        let mut lens_status = 0i32;
        if !lens_model.is_empty() && (enable_distortion || enable_tca || enable_vignetting) {
            let wants_dist = enable_distortion && distortion_amount.abs() > 1e-4;
            let wants_tca = enable_tca;
            let wants_vig = enable_vignetting && vignette_amount.abs() > 1e-4;
            match get_lensfun_db() {
                Ok(db) => {
                    let exact_lens = db
                        .lenses
                        .iter()
                        .find(|l| {
                            (lens_maker.is_empty() || l.maker.eq_ignore_ascii_case(lens_maker))
                                && l.model.eq_ignore_ascii_case(lens_model)
                        })
                        .or_else(|| db.find_lenses(None, lens_model).into_iter().next());

                    match exact_lens {
                        Some(lens) => {
                            let mut applied = false;
                            if wants_dist {
                                let mut m = LensfunModifier::new(lens, focal, crop, width, height, false);
                                if m.enable_distortion_correction(lens) {
                                    lf_dist_mod = Some(m);
                                    applied = true;
                                }
                            }
                            if wants_tca {
                                let mut m = LensfunModifier::new(lens, focal, crop, width, height, false);
                                if m.enable_tca_correction(lens) {
                                    lf_tca_mod = Some(m);
                                    applied = true;
                                }
                            }
                            if wants_vig {
                                let mut m = LensfunModifier::new(lens, focal, crop, width, height, false);
                                if m.enable_vignetting_correction(lens, f_stop, 10.0) {
                                    lf_vig_mod = Some(m);
                                    applied = true;
                                }
                            }
                            if !applied && (wants_dist || wants_tca || wants_vig) {
                                lens_status = -4;
                            }
                        }
                        None => lens_status = -3,
                    }
                }
                Err(_) => lens_status = -2,
            }
        }

        let dist_amt = distortion_amount.clamp(0.0, 2.0);
        let vig_amt = vignette_amount.clamp(0.0, 2.0);
        let has_manual_dist = manual_distortion.abs() > 0.05;
        let has_manual_ca = manual_ca_red.abs() > 0.05 || manual_ca_blue.abs() > 0.05;
        let has_manual_vig = manual_vignette.abs() > 0.05;

        let cx = (w - 1) as f32 * 0.5;
        let cy = (h - 1) as f32 * 0.5;
        let max_r = cx.hypot(cy).max(1.0);
        let inv_max_r2 = 1.0 / (max_r * max_r);
        let k_manual = -manual_distortion * 0.0022;
        let ca_r_scale = 1.0 + manual_ca_red * 0.00018;
        let ca_b_scale = 1.0 + manual_ca_blue * 0.00018;
        let vig_k_manual = manual_vignette * 0.0075;

        let needs_geom = lf_dist_mod.is_some() || lf_tca_mod.is_some() || has_manual_dist || has_manual_ca;

        // Optional Constrain Crop scale factor so distortion warp fills frame without edge borders
        let mut crop_scale = 1.0_f32;
        if constrain_crop && (lf_dist_mod.is_some() || has_manual_dist) {
            let mut min_zoom = 1.0_f32;
            let test_points = [
                (0.0_f32, 0.0_f32), (cx, 0.0), ((w - 1) as f32, 0.0),
                (0.0, cy), ((w - 1) as f32, cy),
                (0.0, (h - 1) as f32), (cx, (h - 1) as f32), ((w - 1) as f32, (h - 1) as f32),
            ];
            let mut single_coord = [0.0_f32; 2];
            for (px, py) in test_points {
                let mut sx = px;
                let mut sy = py;
                if let Some(ref dm) = lf_dist_mod {
                    single_coord[0] = 0.0;
                    single_coord[1] = 0.0;
                    if dm.apply_geometry_distortion(px, py, 1, 1, &mut single_coord)
                        && single_coord[0].is_finite()
                        && single_coord[1].is_finite()
                    {
                        sx = px + dist_amt * (single_coord[0] - px);
                        sy = py + dist_amt * (single_coord[1] - py);
                    }
                }
                if has_manual_dist {
                    let dx = sx - cx;
                    let dy = sy - cy;
                    let r2 = (dx * dx + dy * dy) * inv_max_r2;
                    let fac = (1.0 + k_manual * r2).max(0.2);
                    sx = cx + dx * fac;
                    sy = cy + dy * fac;
                }
                // If mapped sample falls outside [0..w-1, 0..h-1], zoom in proportionally around center
                let rx_req = if sx < 0.0 {
                    (cx - sx) / cx.max(1.0)
                } else if sx > (w - 1) as f32 {
                    (sx - cx) / cx.max(1.0)
                } else {
                    1.0
                };
                let ry_req = if sy < 0.0 {
                    (cy - sy) / cy.max(1.0)
                } else if sy > (h - 1) as f32 {
                    (sy - cy) / cy.max(1.0)
                } else {
                    1.0
                };
                min_zoom = min_zoom.max(rx_req).max(ry_req);
            }
            crop_scale = (1.0 / min_zoom.clamp(1.0, 2.0)) as f32;
        }

        if !needs_geom && lf_vig_mod.is_none() && !has_manual_vig {
            dst.copy_from_slice(src);
            if lens_status != 0 {
                let wanted = if lens_maker.is_empty() {
                    lens_model.to_string()
                } else {
                    format!("{lens_maker} {lens_model}")
                };
                let message = match lens_status {
                    -2 => "Lensfun database is unavailable; automatic lens correction was skipped.".to_string(),
                    -3 => format!("No lensfun profile matched '{wanted}'; automatic lens correction was skipped."),
                    -4 => format!("Lensfun profile '{lens_model}' has no calibration for the requested corrections; automatic lens correction was skipped."),
                    _ => String::new(),
                };
                set_error(error_msg_buf, error_msg_buf_len, &message);
                return lens_status;
            }
            return 0;
        }

        dst.par_chunks_exact_mut(w * 3).enumerate().for_each(|(y, row_out)| {
            let mut dist_coords = if lf_dist_mod.is_some() { vec![0.0_f32; w * 2] } else { Vec::new() };
            let mut tca_coords = if lf_tca_mod.is_some() { vec![0.0_f32; w * 6] } else { Vec::new() };

            let fy_zoomed = cy + (y as f32 - cy) * crop_scale;

            if let Some(ref dm) = lf_dist_mod {
                if (crop_scale - 1.0).abs() > 1e-4 {
                    let mut tmp = [0.0_f32; 2];
                    for x in 0..w {
                        let fx = cx + (x as f32 - cx) * crop_scale;
                        dm.apply_geometry_distortion(fx, fy_zoomed, 1, 1, &mut tmp);
                        dist_coords[2 * x] = tmp[0];
                        dist_coords[2 * x + 1] = tmp[1];
                    }
                } else {
                    dm.apply_geometry_distortion(0.0, y as f32, w, 1, &mut dist_coords);
                }
            }
            if let Some(ref tm) = lf_tca_mod {
                if (crop_scale - 1.0).abs() > 1e-4 {
                    let mut tmp = [0.0_f32; 6];
                    for x in 0..w {
                        let fx = cx + (x as f32 - cx) * crop_scale;
                        tm.apply_subpixel_distortion(fx, fy_zoomed, 1, 1, &mut tmp);
                        tca_coords[6 * x..6 * x + 6].copy_from_slice(&tmp);
                    }
                } else {
                    tm.apply_subpixel_distortion(0.0, y as f32, w, 1, &mut tca_coords);
                }
            }

            if needs_geom {
                for x in 0..w {
                    let fx = cx + (x as f32 - cx) * crop_scale;
                    let fy = fy_zoomed;

                    let (mut gx, mut gy) = if lf_dist_mod.is_some() {
                        let lx = dist_coords[2 * x];
                        let ly = dist_coords[2 * x + 1];
                        if lx.is_finite() && ly.is_finite() {
                            (fx + dist_amt * (lx - fx), fy + dist_amt * (ly - fy))
                        } else {
                            (fx, fy)
                        }
                    } else {
                        (fx, fy)
                    };

                    if has_manual_dist {
                        let dx = gx - cx;
                        let dy = gy - cy;
                        let r2 = (dx * dx + dy * dy) * inv_max_r2;
                        let fac = (1.0 + k_manual * r2).max(0.2);
                        gx = cx + dx * fac;
                        gy = cy + dy * fac;
                    }

                    let (mut rx, mut ry, mut bx, mut by) = (gx, gy, gx, gy);

                    if lf_tca_mod.is_some() {
                        let base = 6 * x;
                        let tr_x = tca_coords[base] - fx;
                        let tr_y = tca_coords[base + 1] - fy;
                        let tb_x = tca_coords[base + 4] - fx;
                        let tb_y = tca_coords[base + 5] - fy;
                        if tr_x.is_finite() && tr_y.is_finite() {
                            rx += tr_x;
                            ry += tr_y;
                        }
                        if tb_x.is_finite() && tb_y.is_finite() {
                            bx += tb_x;
                            by += tb_y;
                        }
                    }

                    if has_manual_ca {
                        rx = cx + (rx - cx) * ca_r_scale;
                        ry = cy + (ry - cy) * ca_r_scale;
                        bx = cx + (bx - cx) * ca_b_scale;
                        by = cy + (by - cy) * ca_b_scale;
                    }

                    let out_off = x * 3;
                    row_out[out_off] = sample_bilinear_channel(src, w, h, rx, ry, 0);
                    row_out[out_off + 1] = sample_bilinear_channel(src, w, h, gx, gy, 1);
                    row_out[out_off + 2] = sample_bilinear_channel(src, w, h, bx, by, 2);
                }
            } else {
                let row_start = y * w * 3;
                row_out.copy_from_slice(&src[row_start..row_start + w * 3]);
            }

            if let Some(ref vm) = lf_vig_mod {
                if (vig_amt - 1.0).abs() <= 1e-3 {
                    vm.apply_color_modification_f32(row_out, 0.0, y as f32, w, 1, 3);
                } else {
                    let mut full_row = row_out.to_vec();
                    if vm.apply_color_modification_f32(&mut full_row, 0.0, y as f32, w, 1, 3) {
                        for i in 0..row_out.len() {
                            row_out[i] += vig_amt * (full_row[i] - row_out[i]);
                        }
                    }
                }
            }

            if has_manual_vig {
                let dy = y as f32 - cy;
                let dy2 = dy * dy;
                for x in 0..w {
                    let dx = x as f32 - cx;
                    let r2 = (dx * dx + dy2) * inv_max_r2;
                    let gain = (1.0 + vig_k_manual * r2 * (0.75 + 0.25 * r2)).max(0.15);
                    let o = x * 3;
                    row_out[o] *= gain;
                    row_out[o + 1] *= gain;
                    row_out[o + 2] *= gain;
                }
            }
        });

        0
    }));

    match result {
        Ok(code) => code,
        Err(_) => {
            set_error(error_msg_buf, error_msg_buf_len, "Lens correction failed (panic)");
            -99
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    struct FailingWrite;

    impl Write for FailingWrite {
        fn write(&mut self, _buf: &[u8]) -> std::io::Result<usize> {
            Err(std::io::Error::other("disk full"))
        }

        fn flush(&mut self) -> std::io::Result<()> {
            Err(std::io::Error::other("disk full"))
        }
    }

    #[test]
    fn a_failed_flush_is_not_lost() {
        let mut writer = FailingWrite;
        let error = checked_finish(&mut writer, |_| Ok(())).unwrap_err();
        assert!(error.to_string().contains("disk full"));
    }

    #[test]
    fn a_failed_sync_is_not_lost() {
        let mut sink: Vec<u8> = Vec::new();
        let error = checked_finish(&mut sink, |_| Err(std::io::Error::other("sync failed")))
            .unwrap_err();
        assert!(error.to_string().contains("sync failed"));
    }

    #[test]
    fn a_panic_payload_becomes_a_message() {
        let payload = catch_unwind(|| panic!("boom")).unwrap_err();
        assert_eq!(panic_message(payload.as_ref()), "boom");
    }
}

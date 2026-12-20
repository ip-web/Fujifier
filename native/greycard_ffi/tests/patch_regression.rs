// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright 2024 Fujifier Project / Isidore Paulin
//
// S29: every vendored patch leaves a marker. If an upstream bump drops
// or rewrites a hunk, the marker disappears and this test fails before
// the C# suite measures a changed engine.

use std::fs;
use std::path::{Path, PathBuf};

fn root() -> PathBuf {
    Path::new(env!("CARGO_MANIFEST_DIR")).join("..").join("..")
}

fn read(relative: &str) -> String {
    let path = root().join(relative);
    fs::read_to_string(&path).unwrap_or_else(|e| panic!("{}: {e}", path.display()))
}

fn patch(name: &str) -> String {
    read(&format!("native/greycard_ffi/patches/{name}"))
}

#[test]
fn patch_0001_blake3_is_pure() {
    let manifest = read("native/vendor/greycard/crates/greycard-edit/Cargo.toml");
    assert!(
        manifest.contains("blake3 = { workspace = true, features = [\"pure\"] }"),
        "0001 lost: greycard-edit must take blake3 with the pure feature"
    );
    assert!(patch("0001-blake3-pure.patch").contains("features = [\"pure\"]"));
}

#[test]
fn patch_0002_gpu_limits_are_clamped() {
    let gpu = read("native/vendor/greycard/crates/greycard-gpu/src/lib.rs");
    for marker in [
        "max_uniform_buffer_binding_size: 65536.min(",
        "max_storage_buffer_binding_size: (128 << 20).min(",
        "max_buffer_size: (256 << 20).min(",
        "max_storage_buffers_per_shader_stage: 8",
    ] {
        assert!(gpu.contains(marker), "0002 lost: {marker}");
    }
    assert!(patch("0002-gpu-limits.patch").contains("65536.min"));
}

#[test]
fn patch_0003_profile_override_exports_remain() {
    let ffi = read("native/greycard_ffi/src/lib.rs");
    for marker in [
        "gc_debug_profile_set",
        "gc_debug_profile_clear",
        "gc_debug_camera_profile_json",
        "profile_override",
    ] {
        assert!(ffi.contains(marker), "0003 lost: {marker}");
    }
    assert!(patch("0003-ffi-profile-override.patch").contains("gc_debug_profile_set"));
}

#[test]
fn patch_0004_finish_first_export_remains() {
    let export = read("native/vendor/greycard/crates/greycard-render/src/export.rs");
    assert!(
        export.contains("pub fn render_finish_first("),
        "0004 lost: render_finish_first"
    );
    assert!(
        export.contains("pub fn render_from_linear("),
        "0004 lost: render_from_linear"
    );
    assert!(
        read("native/greycard_ffi/src/lib.rs").contains("export::render_finish_first"),
        "0004 lost: the FFI no longer uses the finish-first rail"
    );
    assert!(patch("0004-export-finish-first.patch").contains("render_finish_first"));
}

#[test]
fn patch_0005_local_contrast_uses_frame_size() {
    let local = read("native/vendor/greycard/crates/greycard-core/src/develop/local_contrast.rs");
    assert!(
        local.contains("pub fn local_contrast_reaching("),
        "0005 lost: local_contrast_reaching"
    );
    assert!(
        read("native/greycard_ffi/src/preview.rs").contains("local_contrast_reaching"),
        "0005 lost: the detail stages no longer use local_contrast_reaching"
    );
    assert!(
        read("native/greycard_ffi/src/crop.rs").contains("apply_detail_stages_for_frame("),
        "0005 lost: the crop path no longer passes its full-frame size"
    );
    assert!(patch("0005-local-contrast-at-frame-size.patch").contains("local_contrast_reaching"));
}

#[test]
fn patch_0006_vendored_test_scope_and_fixtures() {
    let layering = read("native/vendor/greycard/crates/greycard-core/tests/layering.rs");
    assert!(
        layering.contains("let fuzz = root.join(\"fuzz/Cargo.toml\");"),
        "0006 lost: the layering test must tolerate the absent fuzz workspace"
    );
    assert!(
        layering.contains("fn vendored_subset()"),
        "0006 lost: the architecture/window checks must be gated for the vendored subset"
    );
    assert!(
        read("native/vendor/greycard/crates/greycard-gpu/tests/amaze.rs")
            .contains("GPU AMaZE tolerance varies by adapter"),
        "0006 lost: the adapter-sensitive AMaZE tolerance test must stay documented"
    );
    assert!(
        read("native/vendor/greycard/crates/greycard-gpu/tests/ca.rs")
            .matches("GPU CA tolerance varies by adapter")
            .count() == 3,
        "0006 lost: the adapter-sensitive CA tolerance tests must stay documented"
    );
    for fixture in [
        "native/vendor/greycard/fuzz/corpus/focus_point/seed-cr3-two-in-focus",
        "native/vendor/greycard/fuzz/corpus/join_json/seed-meta-location",
        "native/vendor/greycard/crates/greycard-library/tests/fixtures/rawler-rw2-divide-by-zero.RW2",
    ] {
        assert!(root().join(fixture).is_file(), "missing fuzz fixture {fixture}");
    }
    assert!(patch("0006-vendored-test-scope.patch").contains("fuzz/Cargo.toml"));
}
#[test]
fn patch_0007_scene_controls_remain() {
    let preview = read("native/greycard_ffi/src/preview.rs");
    assert!(
        preview.contains("edit.detail.dehaze_options().is_some()"),
        "0007 lost: dehaze must act in the preview's detail stages"
    );
    assert!(
        preview.contains("dehaze::dehaze(&mut image, &options)"),
        "0007 lost: the dehaze stage must run"
    );
    let debug = read("native/greycard_ffi/src/debug_stage.rs");
    for marker in ["STAGE_DEHAZE", "STAGE_OKLAB_BW", "STAGE_GRADING"] {
        assert!(debug.contains(marker), "0007 lost: {marker}");
    }
    assert!(patch("0007-scene-controls.patch").contains("STAGE_DEHAZE"));
}

#[test]
fn patch_0014_fujifilm_viewport_remains() {
    let shader = read("native/vendor/greycard/crates/greycard-viewport/src/viewport.wgsl");
    for marker in [
        "fn fuji_pixel(",
        "fn fuji_sample_tetrahedral(",
        "fuji_lut",
        "FLOG2_CUT",
        "p.fuji.x > 0.5",
        "fn fuji_apply_color_chrome(",
        "0.153686",
        "0.691",
        "fuji_cc",
    ] {
        assert!(shader.contains(marker), "0014 lost: {marker}");
    }
    let stage = read("native/vendor/greycard/crates/greycard-render/src/fujifilm.rs");
    for marker in [
        "pub fn transfer_tables(",
        "pub fn matrices(",
        "pub fn color_chrome(",
        "TRANSFER_TABLE_SIZE",
    ] {
        assert!(stage.contains(marker), "0014 lost: {marker}");
    }
    assert!(
        read("native/vendor/greycard/crates/greycard-viewport/src/render/fujifilm_tests.rs")
            .contains("max <= 1"),
        "0014 lost: the one-code parity test"
    );
    assert!(patch("0014-fujifilm-viewport.patch").contains("fuji_pixel"));
}

#[test]
fn patch_0015_viewport_abi_remains() {
    let viewport = read("native/greycard_ffi/src/viewport.rs");
    for marker in [
        "gc_viewport_capability",
        "gc_viewport_create",
        "gc_viewport_destroy",
        "gc_viewport_set_source",
        "gc_viewport_set_view",
        "gc_viewport_render",
        "gc_viewport_memory",
        "GC_VIEWPORT_FORCE_SOFTWARE",
        "GC_VIEWPORT_LIVE_COLOR_CHROME",
        "GC_VIEWPORT_FROZEN_ACROS",
    ] {
        assert!(viewport.contains(marker), "0015 lost: {marker}");
    }
    let ffi = read("native/greycard_ffi/src/lib.rs");
    assert!(ffi.contains("pub mod viewport;"), "0015 lost: the module");
    assert!(
        ffi.contains("pub const GC_ABI_VERSION: u32 = 10;"),
        "0015 lost: the ABI, now 10 with the viewport plan, M2's masks, the region rail and the finish's byte lengths"
    );
    assert!(
        read("native/greycard_ffi/src/preview.rs").contains("pub fn fujifilm_finish("),
        "0015 lost: the shared Fujifilm finish"
    );
    assert!(patch("0015-viewport-abi.patch").contains("gc_viewport_capability"));
}

#[test]
fn patch_0016_golden_fixtures_tolerate_crlf() {
    assert!(
        read("native/vendor/greycard/crates/greycard-edit/src/sidecar/golden_tests.rs")
            .contains("GOLDEN.replace(\"\\r\\n\", \"\\n\")"),
        "0016 lost: the sidecar golden's CRLF normalization"
    );
    assert!(
        read("native/vendor/greycard/crates/greycard-edit/src/sparse/tests.rs")
            .contains("GOLDEN_DEFAULTS.replace(\"\\r\\n\", \"\\n\")"),
        "0016 lost: the defaults fixture's CRLF normalization"
    );
    assert!(patch("0016-vendored-golden-crlf.patch").contains("replace"));
}

#[test]
fn patch_0019_brush_planes_remain() {
    assert!(
        read("native/vendor/greycard/crates/greycard-edit/src/brush.rs")
            .contains("pub fn from_planes("),
        "0019 lost: Raster::from_planes"
    );
    assert!(
        read("native/vendor/greycard/crates/greycard-render/src/finish.rs")
            .contains("pub fn decode("),
        "0019 lost: the public finish::decode"
    );
    assert!(patch("0019-brush-planes.patch").contains("from_planes"));
    assert!(patch("0019-brush-planes.patch").contains("pub fn decode("));
}

#[test]
fn patch_0008_geometry_stage_remains() {
    let debug = read("native/greycard_ffi/src/debug_stage.rs");
    assert!(
        debug.contains("STAGE_GEOMETRY"),
        "0008 lost: the geometry diagnostic stage"
    );
    assert!(
        debug.contains("geometry::apply(&image, &g)"),
        "0008 lost: the stage must run the render's own geometry"
    );
    assert!(
        read("native/greycard_ffi/src/preview.rs")
            .contains("roi_region(working.width, working.height, canvas_w, canvas_h, roi)"),
        "0008 lost: the ROI must map against the fitted picture"
    );
    assert!(patch("0008-geometry-stage.patch").contains("STAGE_GEOMETRY"));
}

#[test]
fn patch_0009_acros_filter_remains() {
    let preview = read("native/greycard_ffi/src/preview.rs");
    for marker in [
        "pub mono_filter: u32",
        "pub fn mono_filter_matrix(",
        "apply_mono_filter(&picture, mono_filter)",
        "detail_cache_key(edit, mono_filter)",
    ] {
        assert!(preview.contains(marker), "0009 lost: {marker}");
    }
    assert!(
        read("native/greycard_ffi/src/crop.rs").contains("apply_mono_filter(&picture, mono_filter)"),
        "0009 lost: the crop develop must carry the ACROS filter"
    );
    assert!(patch("0009-acros-filter.patch").contains("mono_filter_matrix"));
}

#[test]
fn patch_0010_color_chrome_finish_remains() {
    let fujifilm = read("native/vendor/greycard/crates/greycard-render/src/fujifilm.rs");
    for marker in [
        "pub fn apply_color_chrome(",
        "0.153_686",
        "0.691",
        "pub fn with_color_chrome(",
        "apply_color_chrome(out, self.color_chrome, self.fx_blue)",
    ] {
        assert!(fujifilm.contains(marker), "0010 lost: {marker}");
    }
    assert!(
        patch("0010-color-chrome-finish.patch").contains("apply_color_chrome"),
        "0010 patch lost its marker"
    );
}

#[test]
fn patch_0011_color_chrome_ffi_remains() {
    let preview = read("native/greycard_ffi/src/preview.rs");
    for marker in [
        "pub color_chrome: f32",
        "pub fx_blue: f32",
        ".with_color_chrome(fujifilm.color_chrome, fujifilm.fx_blue)",
    ] {
        assert!(preview.contains(marker), "0011 lost: {marker}");
    }
    let lib = read("native/greycard_ffi/src/lib.rs");
    assert!(
        lib.contains(".with_color_chrome(p.color_chrome, p.fx_blue)"),
        "0011 lost: the standalone stage must carry Color Chrome"
    );
    assert!(
        patch("0011-color-chrome-ffi.patch").contains("with_color_chrome"),
        "0011 patch lost its marker"
    );
}

#[test]
fn patch_0012_fujifilm_stage_timing_remains() {
    let debug = read("native/greycard_ffi/src/debug_stage.rs");
    for marker in ["STAGE_MONO_FILTER", "STAGE_COLOR_CHROME"] {
        assert!(debug.contains(marker), "0012 lost: {marker}");
    }
    assert!(
        patch("0012-fujifilm-stage-timing.patch").contains("STAGE_COLOR_CHROME"),
        "0012 patch lost its marker"
    );
}

#[test]
fn patch_0013_lens_database_has_no_downloader() {
    let manifest = read("native/vendor/greycard/crates/greycard-lens/Cargo.toml");
    for marker in [
        "default = [\"download\"]",
        "download = [\"dep:ureq\", \"dep:bzip2\", \"dep:tar\"]",
        "ureq = { workspace = true, optional = true }",
    ] {
        assert!(manifest.contains(marker), "0013 lost: {marker}");
    }
    let store = read("native/vendor/greycard/crates/greycard-lens/src/store.rs");
    for marker in [
        "#[cfg(not(feature = \"download\"))]",
        "Err(Error::NoSource)",
        "#[cfg(feature = \"download\")]",
    ] {
        assert!(store.contains(marker), "0013 lost: {marker}");
    }
    let matching = read("native/vendor/greycard/crates/greycard-lens/src/matching.rs");
    assert!(
        matching.contains("fn exact_camera("),
        "0013 lost: the exact body-name comparison"
    );
    assert!(
        matching.contains("an_exact_body_name_beats_a_reordered_token_set"),
        "0013 lost: the D60/60D regression test"
    );
    assert!(
        read("native/greycard_ffi/Cargo.toml")
            .contains("greycard-lens = { path = \"../vendor/greycard/crates/greycard-lens\", default-features = false }"),
        "0013 lost: the FFI must build the crate without the downloader"
    );
    assert!(
        patch("0013-lens-no-downloader.patch").contains("dep:ureq"),
        "0013 patch lost its marker"
    );
}

#[test]
fn patch_0013_lens_ffi_exports_remain() {
    let lib = read("native/greycard_ffi/src/lib.rs");
    for marker in [
        "gc_lens_database_set",
        "gc_lens_resolve",
        "gc_lens_list",
        "gc_lens_set_choice",
        "gc_lens_set_correction",
        "gc_lens_import_lcp",
        "gc_lens_profile_dir_set",
    ] {
        assert!(lib.contains(marker), "0013 lost: {marker}");
    }
    assert!(
        read("native/greycard_ffi/src/preview.rs").contains("pub fn name_is_exact("),
        "0013 lost: name_is_exact"
    );
    assert!(
        read("native/greycard_ffi/src/preview.rs").contains("automatic_correction("),
        "0013 lost: the automatic match gate"
    );
}

#[test]
fn patch_0017_viewport_plan_remains() {
    let viewport = read("native/greycard_ffi/src/viewport.rs");
    for marker in [
        "gc_viewport_adapter_info",
        "gc_viewport_plan",
        "GC_VIEWPORT_MODE_TWO_PASS",
        "GC_VIEWPORT_MODE_SINGLE_PASS",
        "GC_VIEWPORT_VIEW_BLOCKS",
        "fn probe(",
        "fn display_size(",
    ] {
        assert!(viewport.contains(marker), "0017 lost: {marker}");
    }
    assert!(
        read("native/greycard_ffi/src/lib.rs").contains("pub const GC_ABI_VERSION: u32 = 10;"),
        "0017 lost: ABI 10"
    );
    assert!(patch("0017-viewport-plan.patch").contains("gc_viewport_plan"));
}

#[test]
fn patch_0018_viewport_two_pass_remains() {
    let shader = read("native/vendor/greycard/crates/greycard-viewport/src/viewport.wgsl");
    for marker in [
        "fn fs_split(",
        "p.cubic.w > 4.5 && p.cubic.w < 5.5",
    ] {
        assert!(shader.contains(marker), "0018 lost: {marker}");
    }
    let draw = read("native/vendor/greycard/crates/greycard-viewport/src/render/draw.rs");
    for marker in [
        "pub fn render_split(",
        "DrawMode::PassA",
        "Through::AfterDisplay",
        "fn splittable(",
        "pub fn split_a_draws(",
    ] {
        assert!(draw.contains(marker), "0018 lost: {marker}");
    }
    assert!(
        read("native/vendor/greycard/crates/greycard-viewport/src/render/mod.rs")
            .contains("pub const INTERMEDIATE_FORMAT"),
        "0018 lost: the intermediate format"
    );
    assert!(
        read("native/vendor/greycard/crates/greycard-viewport/src/render/split_tests.rs")
            .contains("fn the_two_pass_viewport_is_the_single_pass_over_the_view("),
        "0018 lost: the split regression test"
    );
    assert!(patch("0018-viewport-two-pass.patch").contains("fs_split"));
}

#[test]
fn patch_0020_split_only_viewport_remains() {
    let viewport = read("native/vendor/greycard/crates/greycard-viewport/src/viewport.wgsl");
    for marker in ["// [fs-main-begin]", "// [develop-end]", "// [fs-main-end]"] {
        assert!(viewport.contains(marker), "0020 lost: {marker}");
    }
    let render = read("native/vendor/greycard/crates/greycard-viewport/src/render/mod.rs");
    for marker in ["pub fn new_split(", "fn split_module(", "fn fs_develop"] {
        assert!(render.contains(marker), "0020 lost: {marker}");
    }
    assert!(
        read("native/greycard_ffi/src/viewport.rs").contains("renderer_of_split"),
        "0020 lost: the FFI no longer falls back to the two passes"
    );
    assert!(patch("0020-viewport-split-only.patch").contains("split_module"));
}

#[test]
fn patch_0021_strips_deadline_and_cap_remain() {
    let draw = read("native/vendor/greycard/crates/greycard-viewport/src/render/draw.rs");
    for marker in ["const PASS_A_STRIP", "pub fn read_back_within(", "WaitError::Timeout"] {
        assert!(draw.contains(marker), "0021 lost: {marker}");
    }
    let lost = read("native/vendor/greycard/crates/greycard-viewport/src/lost.rs");
    assert!(lost.contains("pub enum WaitError"), "0021 lost: WaitError");
    assert!(lost.contains("pub fn wait("), "0021 lost: the wait with a deadline");
    let ffi = read("native/greycard_ffi/src/viewport.rs");
    for marker in [
        "GC_ERR_VIEWPORT_TIMEOUT",
        "GC_ERR_VIEWPORT_DEVICE_LOST",
        "GC_VIEWPORT_FRAME_DEADLINE",
        "GC_VIEWPORT_SAFE_INTEGRATED_PIXELS",
        "source_cap_for",
    ] {
        assert!(ffi.contains(marker), "0021 lost: {marker}");
    }
    assert!(patch("0021-viewport-strips-deadline.patch").contains("PASS_A_STRIP"));
}

#[test]
fn patch_0022_optical_finish_remains() {
    let edit = read("native/vendor/greycard/crates/greycard-edit/src/edit.rs");
    for marker in [
        "pub bleach_bypass: f32",
        "pub fade: f32",
        "pub highlight_diffusion: f32",
        "pub halation: f32",
    ] {
        assert!(edit.contains(marker), "0022 lost: {marker}");
    }
    let finish = read("native/vendor/greycard/crates/greycard-render/src/finish.rs");
    for marker in [
        "pub struct Optics",
        "fn optical_pixel(",
        "crate::finish::encode(v.clamp(0.0, 1.0))",
    ] {
        assert!(finish.contains(marker), "0022 lost: {marker}");
    }
    assert!(patch("0022-optical-finish.patch").contains("pub struct Optics"));
}

#[test]
fn patch_0023_retouch_dirty_region_markers_remain() {
    let sharpen = read("native/vendor/greycard/crates/greycard-core/src/develop/sharpen.rs");
    for marker in [
        "pub fn lstar_of",
        "pub fn auto_threshold_of",
        "pub fn sharpen_with_lstar",
    ] {
        assert!(sharpen.contains(marker), "0023 lost: {marker}");
    }
    let retouch = read("native/vendor/greycard/crates/greycard-core/src/develop/retouch.rs");
    for marker in ["pub fn apply_at", "pub fn apply_replacement_at"] {
        assert!(retouch.contains(marker), "0023 lost: {marker}");
    }
    let preview = read("native/greycard_ffi/src/preview.rs");
    for marker in [
        "pub struct RetouchBaseCache",
        "pub fn render_retouch_region",
        "REGION_MAX_FRACTION",
    ] {
        assert!(preview.contains(marker), "0023 lost: {marker}");
    }
    let ffi = read("native/greycard_ffi/src/lib.rs");
    for marker in ["gc_preview_region", "GC_ERR_REGION_FALLBACK"] {
        assert!(ffi.contains(marker), "0023 lost: {marker}");
    }
    assert!(patch("0023-retouch-dirty-region.patch").contains("RetouchBaseCache"));
}

#[test]
fn patch_0024_dynamic_range_markers_remain() {
    let sections = read("native/vendor/greycard/crates/greycard-edit/src/sections.rs");
    assert!(sections.contains("pub dynamic_range: Option<f32>"), "0024 lost");
    let census = read("native/vendor/greycard/crates/greycard-edit/src/sparse/census.rs");
    assert!(census.contains("dynamic_range,"), "0024 lost");
    let finish = read("native/vendor/greycard/crates/greycard-render/src/finish.rs");
    for marker in [
        "fn dynamic_range_pixel(",
        "dynamic_range_pixel(pointed, dr)",
    ] {
        assert!(finish.contains(marker), "0024 lost: {marker}");
    }
    assert!(patch("0024-dynamic-range.patch").contains("dynamic_range_pixel"));
}

#[test]
fn patch_0025_camera_calibration_markers_remain() {
    let edit = read("native/vendor/greycard/crates/greycard-edit/src/edit.rs");
    for marker in [
        "pub calibration: CameraCalibration",
        "pub struct CameraCalibration",
        "pub fn is_neutral(&self) -> bool",
    ] {
        assert!(edit.contains(marker), "0025 lost: {marker}");
    }
    let finish = read("native/vendor/greycard/crates/greycard-render/src/finish.rs");
    for marker in [
        "pub struct CalibrationPlan",
        "fn calibration_matrix(",
        "plan.pixel(c)",
    ] {
        assert!(finish.contains(marker), "0025 lost: {marker}");
    }
    assert!(patch("0025-camera-calibration.patch").contains("CameraCalibration"));
}

#[test]
fn patch_0026_point_color_markers_remain() {
    let edit = read("native/vendor/greycard/crates/greycard-edit/src/edit.rs");
    for marker in [
        "pub point_color: PointColor",
        "pub struct PointColor",
        "pub struct PointSwatch",
    ] {
        assert!(edit.contains(marker), "0026 lost: {marker}");
    }
    let census = read("native/vendor/greycard/crates/greycard-edit/src/sparse/census.rs");
    assert!(census.contains("point_color => point_color_tree"), "0026 lost");
    let finish = read("native/vendor/greycard/crates/greycard-render/src/finish.rs");
    for marker in [
        "pub struct PointColorPlan",
        "fn wrap_angle(",
        "global.point_color",
    ] {
        assert!(finish.contains(marker), "0026 lost: {marker}");
    }
    assert!(patch("0026-point-color.patch").contains("PointColorPlan"));
}

#[test]
fn patch_0027_lens_numbers_are_validated() {
    let db = read("native/vendor/greycard/crates/greycard-lens/src/db.rs");
    for marker in [
        "fn crop_factor(node: &roxmltree::Node) -> Option<f32>",
        "c.is_finite() && (0.1..=100.0).contains(c)",
        "number(&c, \"focal\").filter(|f| *f > 0.0)",
    ] {
        assert!(db.contains(marker), "0027 lost: {marker}");
    }
    let lens = read("native/vendor/greycard/crates/greycard-lens/src/lib.rs");
    for marker in [
        "pub(crate) fn sane(",
        "sane(self.lens.crop_factor / self.crop_factor(), 1.0)",
        "let radius_scale = sane(",
    ] {
        assert!(lens.contains(marker), "0027 lost: {marker}");
    }
    assert!(
        read("native/vendor/greycard/crates/greycard-lens/src/lcp.rs")
            .contains("vignetting_scale: sane(own / crop, 1.0)"),
        "0027 lost: the LCP scales fail safe"
    );
    assert!(patch("0027-lens-number-validation.patch").contains("fn crop_factor("));
}

#[test]
fn patch_0028_pass_a_is_keyed_and_region_limited() {
    let draw = read("native/vendor/greycard/crates/greycard-viewport/src/render/draw.rs");
    for marker in [
        "struct PassARegion",
        "const PASS_A_OVERSCAN_DIV: u32 = 8;",
        "fn pass_a_halo(&self, v: &View) -> u32",
        "vignette: if v.vignette.on_display()",
    ] {
        assert!(draw.contains(marker), "0028 lost: {marker}");
    }
    let state = read("native/vendor/greycard/crates/greycard-viewport/src/render/mod.rs");
    for marker in [
        "develop_gen: u64",
        "split_region: Option<(u32, u32, u32, u32)>",
    ] {
        assert!(state.contains(marker), "0028 lost: {marker}");
    }
    assert!(patch("0028-viewport-pass-a-cache-and-roi.patch").contains("PassARegion"));
}

#[test]
fn patch_0029_bgra_output_and_readback_reuse_remain() {
    let shader = read("native/vendor/greycard/crates/greycard-viewport/src/viewport.wgsl");
    for marker in ["out_bgra: vec4<f32>", "p.out_bgra.x > 0.5", "select(d, d.bgr"] {
        assert!(shader.contains(marker), "0029 lost: {marker}");
    }
    let draw = read("native/vendor/greycard/crates/greycard-viewport/src/render/draw.rs");
    for marker in [
        "pub fn set_out_bgra(",
        "pub fn read_back_into_within(",
        "fn readback_buffer(",
        "fn forget_readback(",
    ] {
        assert!(draw.contains(marker), "0029 lost: {marker}");
    }
    let state = read("native/vendor/greycard/crates/greycard-viewport/src/render/mod.rs");
    assert!(
        state.contains("readback: std::sync::Mutex<Option<(u64, gpu::Buffer)>>"),
        "0029 lost: the persistent read back staging buffer"
    );
    assert!(
        read("native/greycard_ffi/src/viewport.rs").contains("GC_VIEWPORT_PIXEL_FORMAT_BGRA8"),
        "0029 lost: the advertised frame format"
    );
    assert!(
        patch("0029-viewport-bgra-output-and-readback-reuse.patch")
            .contains("read_back_into_within")
    );
}

#[test]
fn patch_0030_film_effects_schema_markers_remain() {
    let edit = read("native/vendor/greycard/crates/greycard-edit/src/edit.rs");
    assert!(edit.contains("pub film: FilmEffects"), "0030 lost: the film field");
    let film = read("native/vendor/greycard/crates/greycard-edit/src/film.rs");
    assert!(film.contains("pub struct FilmEffects"), "0030 lost: FilmEffects");
    let census = read("native/vendor/greycard/crates/greycard-edit/src/sparse/census.rs");
    assert!(census.contains("(\"film\", 21, \"{}\")"), "0030 lost: the census line");
    assert!(
        patch("0030-film-effects-schema.patch").contains("pub struct FilmEffects"),
        "0030 patch lost its marker"
    );
}

#[test]
fn patch_0031_halation_markers_remain() {
    let finish = read("native/vendor/greycard/crates/greycard-render/src/finish.rs");
    for marker in [
        "pub struct FilmPlan",
        "fn film_glow(",
        "fn film_pixel(",
        "fn film_seed(",
    ] {
        assert!(finish.contains(marker), "0031 lost: {marker}");
    }
    let preview = read("native/greycard_ffi/src/preview.rs");
    assert!(
        preview.contains("edit.film.spatial_active()"),
        "0031 lost: the whole-frame gate"
    );
    assert!(
        patch("0031-halation.patch").contains("fn film_glow("),
        "0031 patch lost its marker"
    );
}

#[test]
fn patch_0032_diffusion_markers_remain() {
    let finish = read("native/vendor/greycard/crates/greycard-render/src/finish.rs");
    for marker in [
        "pub diffusion_amount: f32",
        "fn diffusion_seed(",
        "fn fill_diffusion_source(",
        "fn picture_peak(",
        "d_r: Vec<f32>",
        "out = screen_hdr(out, glow.diffusion.map(|v| v * film.diffusion_amount));",
    ] {
        assert!(finish.contains(marker), "0032 lost: {marker}");
    }
    assert!(
        patch("0032-diffusion.patch").contains("fn diffusion_seed("),
        "0032 patch lost its marker"
    );
}

#[test]
fn patch_0033_wb_crossover_markers_remain() {
    let finish = read("native/vendor/greycard/crates/greycard-render/src/finish.rs");
    for marker in [
        "pub wb_amount: f32",
        "pub wb_shadow: f32",
        "pub wb_highlight: f32",
        "fn wb_crossover(",
        "if film.wb_amount > 0.005 {",
    ] {
        assert!(finish.contains(marker), "0033 lost: {marker}");
    }
    assert!(
        patch("0033-wb-crossover.patch").contains("fn wb_crossover("),
        "0033 patch lost its marker"
    );
}

#[test]
fn patch_0034_film_gpu_stage_markers_remain() {
    let shader = read("native/vendor/greycard/crates/greycard-viewport/src/viewport.wgsl");
    for marker in [
        "film_halation: texture_2d<f32>",
        "film_diffusion: texture_2d<f32>",
        "fn film_pixel(",
        "fn film_glow_at(",
        "film_region: vec4<f32>",
    ] {
        assert!(shader.contains(marker), "0034 lost: {marker}");
    }
    let film = read("native/vendor/greycard/crates/greycard-viewport/src/render/film.rs");
    for marker in [
        "struct FilmParams",
        "pub(super) fn sync(",
        "pub(super) fn film_reach(",
        "pub(super) fn release(&mut self)",
    ] {
        assert!(film.contains(marker), "0034 lost: {marker}");
    }
    let passes = read("native/vendor/greycard/crates/greycard-viewport/src/film.wgsl");
    for marker in [
        "fn fs_seed(",
        "fn fs_box_across(",
        "fn fs_box_down(",
        "fn fs_mix(",
    ] {
        assert!(passes.contains(marker), "0034 lost: {marker}");
    }
    let finish = read("native/vendor/greycard/crates/greycard-render/src/finish.rs");
    assert!(
        finish.contains("pub fn glow_radius("),
        "0034 lost: the shared radius kernel"
    );
    let tests = read("native/vendor/greycard/crates/greycard-viewport/src/render/film_tests.rs");
    for marker in [
        "the_gpu_film_is_the_cpu_finish_per_effect_and_case",
        "the_gpu_film_is_the_cpu_finish_at_a_larger_radius",
        "the_crossover_preserves_luminance",
        "the_diffusion_reuse_path_is_the_halations_mask",
        "the_diffusion_clamps_to_the_pictures_peak",
        "film_edits_at_a_fixed_view_reuse_their_planes_and_readback",
    ] {
        assert!(tests.contains(marker), "0034 lost: {marker}");
    }
    assert!(
        finish.contains("pub fn wb_crossover("),
        "0034 lost: the crossover reference the parity test reads"
    );
    assert!(
        read("native/greycard_ffi/src/viewport.rs").contains("pub film_bytes: u64"),
        "0034 lost: the memory report's film bytes"
    );
    assert!(
        patch("0034-film-gpu-stage.patch").contains("fn film_pixel("),
        "0034 patch lost its marker"
    );
}

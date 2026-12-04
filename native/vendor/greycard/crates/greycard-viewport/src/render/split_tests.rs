// V2: the two-pass viewport against the single pass on the same
// device and picture. Pass A holds the develop and the display
// transform at the source's pixels; pass B resamples it and takes the
// rest. At a view whose sampling is exact (1:1, a whole-pixel pan, a
// magnified block) the two are the same arithmetic and must agree to
// the read back's rounding; at a minified or subpixel view the
// composition order differs (the single pass resamples the source
// before the look, the two pass resamples the look after it), so the
// measured worst there is printed and held to a wider bound than the
// parity gate's one code.

use super::*;
use greycard_core::image::WorkingImage;
use greycard_edit::Edit;
use greycard_render::finish::{Baseline, Source};
use greycard_render::fujifilm::{FujifilmFinish, Lut3D};

fn synthetic_table(n: usize) -> Arc<Lut3D> {
    let max = (n - 1) as f32;
    let mut data = Vec::with_capacity(n * n * n * 3);
    for b in 0..n {
        for g in 0..n {
            for r in 0..n {
                let (r, g, b) = (r as f32 / max, g as f32 / max, b as f32 / max);
                data.extend_from_slice(&[
                    0.15 + 0.80 * (0.7 * r + 0.2 * g + 0.1 * b),
                    0.10 + 0.85 * (0.2 * r + 0.6 * g + 0.2 * b),
                    0.05 + 0.90 * (0.1 * r + 0.3 * g + 0.6 * b),
                ]);
            }
        }
    }
    Arc::new(Lut3D { size: n, data })
}

fn scene(w: usize, h: usize) -> WorkingImage {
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
    WorkingImage::from_data(w, h, data).expect("scene size")
}

fn half_rounded(image: &WorkingImage) -> WorkingImage {
    WorkingImage::from_data(
        image.width,
        image.height,
        image
            .data
            .iter()
            .map(|v| half::f16::from_f32(*v).to_f32())
            .collect(),
    )
    .expect("rounded size")
}

fn look_edit() -> Edit {
    let mut edit = Edit::default();
    edit.light.exposure = 0.3;
    edit.light.tone.contrast = 1.12;
    edit.light.tone.highlights = -0.3;
    edit.light.tone.shadows = 0.2;
    edit.color.saturation = 0.2;
    edit.color.vibrance = 0.1;
    edit.curves.rgb = vec![[0.0, 0.0], [0.3, 0.24], [0.6, 0.64], [1.0, 1.0]];
    edit.vignette.amount = -0.5;
    edit.grain.amount = 0.35;
    edit.output_sharpen.enabled = true;
    edit.output_sharpen.amount = 0.5;
    edit
}

fn view_of(image: &WorkingImage, edit: &Edit, fujifilm: Arc<FujifilmFinish>) -> View {
    let (w, h) = (image.width as f32, image.height as f32);
    let mut view = View::with_look(edit);
    view.source = Source::Scene(Baseline::of_stops(0.0));
    view.center = (w / 2.0, h / 2.0);
    view.plane = (w, h);
    view.frame_size = (w, h);
    view.pixel = 1.0;
    view.fujifilm = Some(fujifilm);
    view
}

fn read(renderer: &Renderer, target: &gpu::Texture) -> Vec<[u8; 3]> {
    renderer
        .read_back(target)
        .expect("read back")
        .pixels()
        .map(|p| [p[0], p[1], p[2]])
        .collect()
}

fn worst(a: &[[u8; 3]], b: &[[u8; 3]]) -> (i32, f64) {
    let mut max = 0i32;
    let mut sum = 0i64;
    for (p, q) in a.iter().zip(b.iter()) {
        for k in 0..3 {
            let d = (p[k] as i32 - q[k] as i32).abs();
            max = max.max(d);
            sum += d as i64;
        }
    }
    (max, sum as f64 / (a.len().max(1) * 3) as f64)
}

/// The two passes against the single pass over the same look, on view
/// changes that resample exactly and on ones that do not. Pass A draws
/// once for every view here; a develop change draws it again.
#[test]
fn the_two_pass_viewport_is_the_single_pass_over_the_view() {
    let Some((device, queue)) = crate::testing::device("the two-pass viewport's GPU check") else {
        return;
    };
    let image = half_rounded(&scene(193, 129));
    let (w, h) = (image.width, image.height);
    let lut = synthetic_table(17);
    let fujifilm = Arc::new(
        FujifilmFinish::new(lut, 0.85, true).with_color_chrome(0.437, 0.5),
    );
    let edit = look_edit();
    let base = view_of(&image, &edit, Arc::clone(&fujifilm));

    let mut single = Renderer::new(&device, &queue);
    let mut split = Renderer::new(&device, &queue);
    single.upload(&Halves::from_image(&image, None));
    split.upload(&Halves::from_image(&image, None));

    let exact = |single: &mut Renderer, split: &mut Renderer, name: &str, view: &View| {
        let (st, _) = single.render(w as u32, h as u32, view);
        let some = split.render_split(w as u32, h as u32, view);
        let (sp, _) = some.unwrap_or_else(|| panic!("{name}: the split refused the view"));
        let (max, mean) = worst(&read(single, &st), &read(split, &sp));
        eprintln!("{name}: max {max} codes, mean {mean:.4}");
        assert!(max <= 1, "{name}: two pass differs by {max} codes (mean {mean:.4})");
    };

    exact(&mut single, &mut split, "1:1", &base);
    assert_eq!(split.split_a_draws(), 1, "pass A drew once");

    let panned = View {
        center: (base.center.0 + 7.0, base.center.1 - 5.0),
        ..base.clone()
    };
    exact(&mut single, &mut split, "whole-pixel pan", &panned);
    assert_eq!(split.split_a_draws(), 1, "a pan leaves pass A");

    let zoomed = View {
        zoom: 2.0,
        pixel: 1.0,
        blocks: true,
        center: (base.center.0 + 3.0, base.center.1 + 1.0),
        ..base.clone()
    };
    exact(&mut single, &mut split, "2:1 magnified block", &zoomed);
    assert_eq!(split.split_a_draws(), 1, "a zoom leaves pass A");

    // The views whose sampling is not exact: the order of resampling
    // and of the look differs, so the measured worst is printed and
    // held to a wider bound. They are not the parity gate.
    let loose = |single: &mut Renderer, split: &mut Renderer, name: &str, view: &View, bound: i32| {
        let (st, _) = single.render(w as u32, h as u32, view);
        let some = split.render_split(w as u32, h as u32, view);
        let (sp, _) = some.unwrap_or_else(|| panic!("{name}: the split refused the view"));
        let (max, mean) = worst(&read(single, &st), &read(split, &sp));
        eprintln!("{name}: max {max} codes, mean {mean:.4}");
        assert!(max <= bound, "{name}: two pass differs by {max} codes");
    };
    loose(
        &mut single,
        &mut split,
        "half-pixel pan",
        &View {
            center: (base.center.0 + 0.5, base.center.1 + 0.25),
            ..base.clone()
        },
        6,
    );
    loose(
        &mut single,
        &mut split,
        "2:1 bilinear",
        &View {
            zoom: 2.0,
            pixel: 1.0,
            ..base.clone()
        },
        6,
    );
    loose(
        &mut single,
        &mut split,
        "0.75:1 minified",
        &View {
            zoom: 0.75,
            pixel: 1.0,
            ..base.clone()
        },
        12,
    );
    assert_eq!(split.split_a_draws(), 1, "no view draws pass A again");

    // A develop change draws pass A again and both passes, and still
    // agrees with the single pass to the read back's rounding.
    let mut changed = edit;
    changed.light.exposure += 0.25;
    let next = view_of(&image, &changed, fujifilm);
    exact(&mut single, &mut split, "exposure +0.25", &next);
    assert_eq!(split.split_a_draws(), 2, "a develop change draws pass A");
}

/// A masked, cropped or turned view stays on the single pass: the
/// split refuses it, and the caller's fallback is the one-pass draw.
#[test]
fn a_view_the_split_cannot_take_falls_back() {
    let Some((device, queue)) = crate::testing::device("the two-pass fallback check") else {
        return;
    };
    let image = half_rounded(&scene(65, 49));
    let (w, h) = (image.width, image.height);
    let fujifilm = Arc::new(FujifilmFinish::new(synthetic_table(17), 1.0, false));
    let base = view_of(&image, &Edit::default(), fujifilm);
    let mut split = Renderer::new(&device, &queue);
    split.upload(&Halves::from_image(&image, None));

    let cropped = View {
        frame_origin: (4.0, 3.0),
        frame_size: (40.0, 30.0),
        ..base.clone()
    };
    assert!(split.render_split(w as u32, h as u32, &cropped).is_none());
    let turned = View {
        source_turn: 1,
        ..base.clone()
    };
    assert!(split.render_split(w as u32, h as u32, &turned).is_none());
    // The single pass still draws the same renderer.
    let (target, drawn) = split.render(w as u32, h as u32, &base);
    assert!(drawn);
    assert_eq!(split.read_back(&target).expect("read back").width(), w as u32);
}
/// A renderer built for the two passes alone — the path an Adreno 730
/// takes, whose compiler refuses to link the single-pass stage — draws
/// the same frame as the full renderer, under the limits that device's
/// default device requests (8192 2D, 2048 3D, 8 storage buffers, a
/// 64 KiB uniform binding, a 256 MiB buffer).
#[test]
fn the_split_only_renderer_is_the_full_renderer_s_split() {
    let Some((device, queue)) = crate::testing::device_with(
        "the split-only renderer's GPU check",
        gpu::Limits {
            max_texture_dimension_2d: 8192,
            max_texture_dimension_3d: 2048,
            max_storage_buffers_per_shader_stage: 8,
            max_uniform_buffer_binding_size: 65_536,
            max_buffer_size: 256 << 20,
            ..gpu::Limits::default()
        },
    ) else {
        return;
    };
    let image = half_rounded(&scene(193, 129));
    let (w, h) = (image.width, image.height);
    let fujifilm = Arc::new(
        FujifilmFinish::new(synthetic_table(17), 0.85, true).with_color_chrome(0.437, 0.5),
    );
    let edit = look_edit();
    let view = view_of(&image, &edit, fujifilm);

    let mut full = Renderer::new(&device, &queue);
    let mut only = Renderer::new_split(&device, &queue);
    assert!(full.has_single_pass(), "the full renderer keeps its single pass");
    assert!(!only.has_single_pass(), "the split-only renderer has none");
    full.upload(&Halves::from_image(&image, None));
    only.upload(&Halves::from_image(&image, None));

    let (single, _) = full.render(w as u32, h as u32, &view);
    let (split, _) = full
        .render_split(w as u32, h as u32, &view)
        .expect("the full renderer splits this view");
    let (max, mean) = worst(&read(&full, &single), &read(&full, &split));
    eprintln!("split-only device limits: full single vs split max {max}, mean {mean:.4}");
    assert!(max <= 1, "the split differs by {max} codes");

    let (a, _) = only
        .render_split(w as u32, h as u32, &view)
        .expect("the split-only renderer draws the two passes");
    let (max, mean) = worst(&read(&full, &split), &read(&only, &a));
    eprintln!("split-only vs full split: max {max}, mean {mean:.4}");
    assert!(max <= 1, "the split-only renderer differs by {max} codes");

    // `render` falls back to the two passes on a renderer without the
    // single pass: the same frame is handed back, drawn or cached.
    let (b, _) = only.render(w as u32, h as u32, &view);
    let (max, _) = worst(&read(&full, &split), &read(&only, &b));
    assert!(max <= 1, "the fallback render differs by {max} codes");
}

/// The split-only shader module is the viewport's with `fs_main` cut
/// at its develop marker and renamed: the entry a driver fails to link
/// is never handed over, and the two passes' entries stay.
#[test]
fn the_split_only_shader_module_drops_the_single_pass_entry() {
    let full = include_str!("../viewport.wgsl");
    let split = Renderer::split_module(full);
    assert!(full.contains("fn fs_main"), "the single pass entry is in the source");
    assert!(!split.contains("fn fs_main"), "the split module has no fs_main");
    assert!(split.contains("fn fs_develop"), "the split module cuts pass A");
    assert!(split.contains("fn fs_split"), "the split module keeps pass B");
    assert!(split.contains("fn vs_main"), "the split module keeps the vertex stage");
    assert!(split.contains("return vec4<f32>(c, t4.a);"), "pass A returns the develop");
}

/// A frame taller than one pass-A strip: the strips are the same
/// arithmetic as the single pass over the whole frame.
#[test]
fn the_strips_of_a_tall_frame_are_the_single_pass() {
    let Some((device, queue)) = crate::testing::device("the pass-A strips' GPU check") else {
        return;
    };
    let image = half_rounded(&scene(300, 1100));
    let (w, h) = (image.width, image.height);
    let fujifilm = Arc::new(
        FujifilmFinish::new(synthetic_table(17), 0.85, true).with_color_chrome(0.437, 0.5),
    );
    let edit = look_edit();
    let view = view_of(&image, &edit, fujifilm);
    let mut single = Renderer::new(&device, &queue);
    let mut split = Renderer::new(&device, &queue);
    single.upload(&Halves::from_image(&image, None));
    split.upload(&Halves::from_image(&image, None));
    let (st, _) = single.render(w as u32, h as u32, &view);
    let (sp, _) = split
        .render_split(w as u32, h as u32, &view)
        .expect("the split draws a tall frame");
    assert_eq!(split.split_a_draws(), 1);
    let (max, mean) = worst(&read(&single, &st), &read(&split, &sp));
    eprintln!("tall frame in strips: max {max} codes, mean {mean:.4}");
    assert!(max <= 1, "the strips differ by {max} codes (mean {mean:.4})");
}

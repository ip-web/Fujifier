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

/// A change only pass B reads leaves pass A's intermediate: the look
/// table, the display table and a vignette placed on the display. A
/// change pass A reads draws it again, and so does a new source, which
/// the view cannot tell from the old one.
#[test]
fn a_finish_only_change_leaves_pass_a() {
    let Some((device, queue)) = crate::testing::device("the pass A cache's finish-only check") else {
        return;
    };
    let image = half_rounded(&scene(97, 65));
    let (w, h) = (image.width as u32, image.height as u32);
    let fujifilm = Arc::new(FujifilmFinish::new(synthetic_table(17), 0.85, true));
    let base = view_of(&image, &Edit::default(), fujifilm);
    let mut split = Renderer::new(&device, &queue);
    split.upload(&Halves::from_image(&image, None));
    let draw = |split: &mut Renderer, view: &View| {
        let (_, drawn) = split
            .render_split(w, h, view)
            .expect("the split takes this view");
        assert!(drawn, "the frame was drawn");
    };
    draw(&mut split, &base);
    assert_eq!(split.split_a_draws(), 1);

    // The look table is read below the develop marker.
    let look = lut::Look::new(Arc::new(lut::Lut3d::identity(17)), 0.5).expect("a look");
    split.set_look(Some(&look));
    draw(&mut split, &base);
    assert_eq!(split.split_a_draws(), 1, "the look table is pass B's");

    // So is the display table.
    split.set_display_lut(&Lut3d::identity());
    draw(&mut split, &base);
    assert_eq!(split.split_a_draws(), 1, "the display table is pass B's");

    // And a vignette placed on the display: pass A reads it in the
    // exposure only, and this one is applied after the look table.
    let shown = View {
        vignette: Vignette {
            amount: -0.8,
            place: greycard_edit::vignette::Place::Display,
            ..Vignette::default()
        },
        ..base.clone()
    };
    draw(&mut split, &shown);
    assert_eq!(split.split_a_draws(), 1, "a display-place vignette is pass B's");

    // An exposure move is pass A's: it shapes the color above the marker.
    let exposed = View {
        light: greycard_edit::Light {
            exposure: base.light.exposure + 0.25,
            ..base.light
        },
        ..base.clone()
    };
    draw(&mut split, &exposed);
    assert_eq!(split.split_a_draws(), 2, "an exposure move draws pass A");

    // A new source under the same view is a new develop too: the view
    // alone cannot tell it, so the generation is in the key.
    let darker = half_rounded(&scene(97, 65));
    let mut other = darker.clone();
    for v in other.data.iter_mut() {
        *v *= 0.5;
    }
    split.upload(&Halves::from_image(&other, None));
    draw(&mut split, &base);
    assert_eq!(split.split_a_draws(), 3, "a new source draws pass A");
}

/// At 100 % in a window much smaller than the source, pass A shades the
/// shown source rectangle and its halo, not the source; a small pan stays
/// in that region and a far one does not.
#[test]
fn pass_a_shades_the_shown_region_at_100_percent() {
    let Some((device, queue)) = crate::testing::device("the pass A region's GPU check") else {
        return;
    };
    let image = half_rounded(&scene(320, 240));
    let fujifilm = Arc::new(FujifilmFinish::new(synthetic_table(17), 0.85, true));
    let view = view_of(&image, &Edit::default(), fujifilm);
    let mut split = Renderer::new(&device, &queue);
    split.upload(&Halves::from_image(&image, None));
    let (tw, th) = (80u32, 60u32);
    let (_, drawn) = split
        .render_split(tw, th, &view)
        .expect("the split takes the 100 % view");
    assert!(drawn);
    let (x, y, rw, rh) = split.split_a_region().expect("pass A holds a region");
    eprintln!("100 % region: {x},{y} {rw}x{rh} of 320x240");
    assert!(rw < 320 && rh < 240, "pass A shaded the whole source: {rw}x{rh}");
    // It holds what the window shows, edge to edge.
    let half = (tw as f32 / 2.0, th as f32 / 2.0);
    assert!(x as f32 <= view.center.0 - half.0 && (x + rw) as f32 >= view.center.0 + half.0);
    assert!(y as f32 <= view.center.1 - half.1 && (y + rh) as f32 >= view.center.1 + half.1);

    let draws = split.split_a_draws();
    let small_pan = View {
        center: (view.center.0 + 10.0, view.center.1 - 6.0),
        ..view.clone()
    };
    let _ = split.render_split(tw, th, &small_pan).expect("the split takes the view");
    assert_eq!(split.split_a_draws(), draws, "a small pan stays in the region");

    let far_pan = View {
        center: (view.center.0 + 200.0, view.center.1),
        ..view.clone()
    };
    let _ = split.render_split(tw, th, &far_pan).expect("the split takes the view");
    assert_eq!(split.split_a_draws(), draws + 1, "a far pan leaves the region");
}

/// The region-limited pass A draws the same picture as the full-source
/// one. The full-source reference is the same view into a target large
/// enough that the whole source is shown (no region is taken), the
/// window compared where the two map to the same source position, so
/// pass B reads the same intermediate positions: exact bilinear
/// sampling, the minified footprint, a magnified block and cubic taps,
/// and a region clamped at the source's edges.
#[test]
fn the_region_limited_pass_a_is_the_full_one() {
    let Some((device, queue)) = crate::testing::device("the pass A region parity check") else {
        return;
    };
    let image = half_rounded(&scene(320, 240));
    let (w, h) = (image.width as u32, image.height as u32);
    let fujifilm = Arc::new(FujifilmFinish::new(synthetic_table(17), 0.85, true));
    let base = view_of(&image, &Edit::default(), fujifilm);
    let (tw, th) = (80u32, 60u32);
    // The exact views first, then the resampled ones whose reads reach
    // past one intermediate texel: the footprint mean below 1:1, the
    // magnified block's snap, and cubic sampling.
    let cases = [
        ("centered", 1.0, false, false, (w as f32 / 2.0, h as f32 / 2.0)),
        ("corner", 1.0, false, false, (12.0, 8.0)),
        ("other corner", 1.0, false, false, (w as f32 - 5.0, h as f32 - 3.0)),
        ("minified 0.75", 0.75, false, false, (w as f32 / 2.0 + 0.5, h as f32 / 2.0 + 0.5)),
        ("2:1 block", 2.0, true, false, (w as f32 / 2.0 + 0.5, h as f32 / 2.0 - 0.5)),
        ("cubic", 1.0, false, true, (w as f32 / 2.0 + 0.5, h as f32 / 2.0 + 0.5)),
    ];
    for (name, zoom, blocks, cubic, center) in cases {
        // A fresh renderer a case: an earlier case's whole-source
        // intermediate would satisfy the key (the center is not in it)
        // and the window would not draw pass A at all.
        let mut split = Renderer::new(&device, &queue);
        split.upload(&Halves::from_image(&image, None));
        let view = View {
            zoom,
            blocks,
            cubic,
            center,
            ..base.clone()
        };
        let (small, _) = split
            .render_split(tw, th, &view)
            .expect("the split takes the window");
        assert_eq!(split.split_a_draws(), 1, "{name}: pass A drew once");
        let region = split.split_a_region().expect("a region");
        assert!(
            region.2 < w && region.3 < h,
            "{name}: pass A shaded the whole source: {region:?}"
        );
        let small_px = read(&split, &small);
        // Big enough that the source is wholly shown: no region is taken.
        let bw = 2 * (center.0.max(w as f32 - center.0) * zoom).ceil() as u32 + 2;
        let bh = 2 * (center.1.max(h as f32 - center.1) * zoom).ceil() as u32 + 2;
        let (big, _) = split
            .render_split(bw, bh, &view)
            .expect("the split takes the whole source");
        assert_eq!(split.split_a_draws(), 2, "{name}: the reference drew pass A");
        assert_eq!(
            split.split_a_region(),
            Some((0, 0, w, h)),
            "{name}: the reference is the whole source"
        );
        let big_px = read(&split, &big);
        let (ox, oy) = ((bw - tw) / 2, (bh - th) / 2);
        let mut max = 0i32;
        for yy in 0..th {
            for xx in 0..tw {
                let a = small_px[(yy * tw + xx) as usize];
                let b = big_px[(((yy + oy) * bw) + xx + ox) as usize];
                for k in 0..3 {
                    max = max.max((a[k] as i32 - b[k] as i32).abs());
                }
            }
        }
        eprintln!("{name}: region against full pass A, max {max} codes");
        assert!(max <= 1, "{name}: the region differs by {max} codes");
    }
}

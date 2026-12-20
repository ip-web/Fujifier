// The film stage's tests: a neutral plan is the frame bit for bit and
// draws nothing, a region-limited glow is the full-source one with a
// highlight at the region's edge, a pan keeps the glow while a film or
// develop change draws it again, and every effect is held against the
// CPU finish (`film_glow`/`film_pixel`/`wb_crossover` in `finish.rs`) to
// the 8-bit parity tolerance.

use super::*;
use greycard_core::image::WorkingImage;
use greycard_edit::Edit;
use greycard_render::finish::{finish_with, Baked, Baseline, FilmPlan, Source};
use greycard_render::fujifilm::working_to_srgb_rows;

/// A scene with a bright highlight where `spot` says, so a glow near a
/// region's edge has something to spread from, and a smooth gradient
/// elsewhere.
fn scene(w: usize, h: usize, spot: Option<(usize, usize)>) -> WorkingImage {
    let mut data = Vec::with_capacity(w * h * 3);
    for y in 0..h {
        for x in 0..w {
            let u = (x as f32 + 0.5) / w as f32;
            let v = (y as f32 + 0.5) / h as f32;
            let mut c = [
                0.02 + 0.10 * u + 0.05 * v,
                0.03 + 0.12 * v,
                0.02 + 0.08 * (1.0 - u) * (1.0 - v),
            ];
            if let Some((sx, sy)) = spot {
                let d = (((x as i32 - sx as i32).pow(2) + (y as i32 - sy as i32).pow(2)) as f32)
                    .sqrt();
                let k = (1.0 - d / 6.0).max(0.0);
                for (i, value) in c.iter_mut().enumerate() {
                    *value += k * [0.9, 0.8, 0.6][i];
                }
            }
            data.extend_from_slice(&c);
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

fn view_of(image: &WorkingImage, edit: &Edit) -> View {
    let (w, h) = (image.width as f32, image.height as f32);
    let mut view = View::with_look(edit);
    view.source = Source::Scene(Baseline::of_stops(0.0));
    view.center = (w / 2.0, h / 2.0);
    view.plane = (w, h);
    view.frame_size = (w, h);
    view.pixel = 1.0;
    view
}

fn film_edit() -> Edit {
    let mut edit = Edit::default();
    edit.film.halation_amount = 0.7;
    edit.film.halation_threshold = 0.25;
    edit.film.halation_radius = 0.5;
    edit.film.halation_core = 0.35;
    edit.film.diffusion_amount = 0.5;
    edit.film.diffusion_threshold = 0.3;
    edit.film.diffusion_radius = 0.5;
    edit.film.diffusion_rolloff = 0.4;
    edit.film.diffusion_mid_lift = 0.3;
    edit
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

// ---- The CPU finish as the oracle -------------------------------------

/// The parity tolerance: at most this many code values on the worst
/// sample, and this mean over the frame. Never loosened; a case over it
/// is reported with its numbers and fails.
const PARITY_MAX: i32 = 2;
const PARITY_MEAN: f64 = 0.5;

fn code(v: f32) -> u8 {
    (v.clamp(0.0, 1.0) * 255.0 + 0.5) as u8
}

/// The CPU finish on `image` with `edit`: the reference the GPU frame is
/// held to. It runs the same stage order the viewport draws, and the film
/// in it is `film_glow` + `film_pixel` (`finish.rs:691-875`).
fn cpu_frame(image: &WorkingImage, edit: &Edit) -> Vec<[u8; 3]> {
    let baked = Baked::global(edit, Source::Scene(Baseline::of_stops(0.0)));
    let to_out = working_to_srgb_rows();
    finish_with(
        image,
        None,
        &baked,
        &[],
        |x, y| (x as f32, y as f32),
        |_, _| (0.0, None),
        None,
        None,
        None,
        &to_out,
        |v| v.clamp(0.0, 1.0),
    )
    .chunks_exact(3)
    .map(|p| [code(p[0]), code(p[1]), code(p[2])])
    .collect()
}

/// The GPU frame: the viewport's single pass, which composites the film
/// in the CPU's order.
fn gpu_frame(renderer: &mut Renderer, image: &WorkingImage, edit: &Edit) -> Vec<[u8; 3]> {
    let (target, _) = renderer.render(
        image.width as u32,
        image.height as u32,
        &view_of(image, edit),
    );
    read(renderer, &target)
}

fn made(w: usize, h: usize, f: impl Fn(usize, usize) -> [f32; 3]) -> WorkingImage {
    let mut data = Vec::with_capacity(w * h * 3);
    for y in 0..h {
        for x in 0..w {
            data.extend_from_slice(&f(x, y));
        }
    }
    WorkingImage::from_data(w, h, data).expect("frame size")
}

/// The pictures each effect is measured on: black (nothing to glow), a
/// single bright HDR point (a halo with no structure), a step edge (the
/// blur across a discontinuity), full white (the screen's additive
/// branch), a flat grey (the diffusion's peak clamp: every screen result
/// is over the picture's peak), and a smooth scene with one highlight.
fn corpus(w: usize, h: usize) -> Vec<(&'static str, WorkingImage)> {
    vec![
        ("black", made(w, h, |_, _| [0.0; 3])),
        (
            "bright point",
            made(w, h, |x, y| {
                if (x, y) == (w / 2 + 1, h / 3) {
                    [3.0, 2.0, 1.0]
                } else {
                    [0.0; 3]
                }
            }),
        ),
        (
            "step edge",
            made(w, h, |x, _| {
                if x < w / 2 {
                    [0.01, 0.012, 0.02]
                } else {
                    [0.5, 0.42, 0.30]
                }
            }),
        ),
        ("full white", made(w, h, |_, _| [1.0; 3])),
        ("flat grey", made(w, h, |_, _| [0.5; 3])),
        ("scene", scene(w, h, Some((w * 3 / 5, h * 2 / 5)))),
    ]
}

/// Every field of the film section away from neutral, so each effect's
/// shaping (mask knee, core, tint, roll-off, mid lift) is exercised.
fn film_effects() -> greycard_edit::FilmEffects {
    greycard_edit::FilmEffects {
        halation_amount: 0.7,
        halation_threshold: 0.25,
        halation_radius: 0.5,
        halation_core: 0.35,
        diffusion_amount: 0.6,
        diffusion_threshold: 0.3,
        diffusion_radius: 0.5,
        diffusion_rolloff: 0.4,
        diffusion_mid_lift: 0.3,
        ..Default::default()
    }
}

fn edit_with(film: greycard_edit::FilmEffects) -> Edit {
    Edit {
        film,
        ..Edit::default()
    }
}

/// Each effect alone, both, the diffusion on the halation's mask, and the
/// pointwise crossover alone.
fn effects() -> Vec<(&'static str, Edit)> {
    let f = film_effects();
    vec![
        (
            "halation",
            edit_with(greycard_edit::FilmEffects {
                diffusion_amount: 0.0,
                ..f
            }),
        ),
        (
            "diffusion",
            edit_with(greycard_edit::FilmEffects {
                halation_amount: 0.0,
                ..f
            }),
        ),
        ("halation+diffusion", edit_with(f)),
        (
            "reuse halation",
            edit_with(greycard_edit::FilmEffects {
                diffusion_reuse_halation: true,
                ..f
            }),
        ),
        (
            "wb crossover",
            edit_with(greycard_edit::FilmEffects {
                wb_amount: 0.8,
                wb_shadow: 0.6,
                wb_highlight: -0.6,
                ..Default::default()
            }),
        ),
        (
            // Every shaping field moved, every amount zero: the native plan
            // is neutral, so this must be the neutral frame exactly.
            "neutral shaped",
            edit_with(greycard_edit::FilmEffects {
                halation_threshold: 0.9,
                halation_radius: 0.9,
                halation_core: 0.9,
                halation_tint: 300.0,
                diffusion_threshold: 0.1,
                diffusion_radius: 0.2,
                diffusion_rolloff: 0.8,
                diffusion_mid_lift: 0.5,
                diffusion_reuse_halation: true,
                wb_shadow: 0.5,
                wb_highlight: -0.5,
                ..Default::default()
            }),
        ),
    ]
}

/// A plan with every amount off is neutral whatever its shaping fields
/// hold: the composite returns the pixel unchanged (the frame is equal
/// bit for bit) and no glow is drawn or kept.
#[test]
fn a_neutral_film_draws_nothing_and_is_the_same_frame() {
    let Some((device, queue)) = crate::testing::device("the film's neutral check") else {
        return;
    };
    let image = half_rounded(&scene(97, 65, None));
    let (w, h) = (image.width as u32, image.height as u32);
    let mut split = Renderer::new(&device, &queue);
    split.upload(&Halves::from_image(&image, None));
    let base = view_of(&image, &Edit::default());
    let (plain, _) = split.render_split(w, h, &base).expect("the split takes it");
    // Every shaping field moved, every amount zero: still neutral.
    let shaped = View {
        film: FilmPlan {
            threshold: 0.9,
            radius: 0.9,
            core: 0.9,
            tint: [0.2, 0.9, 0.4],
            diffusion_threshold: 0.1,
            diffusion_radius: 0.2,
            diffusion_rolloff: 0.8,
            diffusion_mid_lift: 0.5,
            diffusion_reuse_halation: true,
            wb_shadow: 0.5,
            wb_highlight: -0.5,
            ..FilmPlan::NEUTRAL
        },
        ..base.clone()
    };
    let (same, drawn) = split
        .render_split(w, h, &shaped)
        .expect("the split takes it");
    assert!(drawn, "the view changed, so the frame was drawn");
    assert_eq!(split.film_draws(), 0, "a neutral plan draws no glow");
    assert_eq!(split.film_memory(), 0, "a neutral plan keeps no planes");
    assert_eq!(
        read(&split, &plain),
        read(&split, &same),
        "a neutral plan leaves the frame as it was, bit for bit"
    );
}

/// The composite really acts when the plan does: the same view with and
/// without a film differs.
#[test]
fn an_acting_film_changes_the_frame() {
    let Some((device, queue)) = crate::testing::device("the film's acting check") else {
        return;
    };
    let image = half_rounded(&scene(193, 129, Some((90, 60))));
    let (w, h) = (image.width as u32, image.height as u32);
    let mut split = Renderer::new(&device, &queue);
    split.upload(&Halves::from_image(&image, None));
    let (plain, _) = split.render_split(w, h, &view_of(&image, &Edit::default())).expect("split");
    // The target is reused between renders, so read each before the next.
    let plain_px = read(&split, &plain);
    let (filmed, _) = split.render_split(w, h, &view_of(&image, &film_edit())).expect("split");
    let (max, mean) = worst(&plain_px, &read(&split, &filmed));
    eprintln!("film against neutral: max {max} codes, mean {mean:.3}");
    assert!(max > 0, "the film did not change the frame");
    assert_eq!(split.film_draws(), 1, "the glow drew once");
    assert!(split.film_memory() > 0, "the glow planes are held");
}

/// The region-limited glow is the full-source glow: a window shades a
/// region grown by the kernel's reach, and the highlight at its edge
/// spreads into the window exactly as the whole-source draw does. The
/// same window without the film is held to the same bound, so the test
/// is not passing on a flat picture.
#[test]
fn the_region_limited_film_is_the_full_one() {
    let Some((device, queue)) = crate::testing::device("the film region's GPU check") else {
        return;
    };
    let image = half_rounded(&scene(320, 240, Some((120, 120))));
    let (w, h) = (image.width as u32, image.height as u32);
    let (tw, th) = (80u32, 60u32);
    let edit = film_edit();
    let base = view_of(&image, &edit);
    let cases = [
        ("centered", (w as f32 / 2.0, h as f32 / 2.0)),
        ("highlight at the edge", (86.0, 120.0)),
        ("corner", (12.0, 8.0)),
        ("other corner", (w as f32 - 5.0, h as f32 - 3.0)),
    ];
    for (name, center) in cases {
        // A fresh renderer a case: an earlier case's whole-source glow
        // would satisfy the cache key and the window would not draw.
        let mut split = Renderer::new(&device, &queue);
        split.upload(&Halves::from_image(&image, None));
        let view = View {
            center,
            ..base.clone()
        };
        let (small, _) = split.render_split(tw, th, &view).expect("the split takes the window");
        assert_eq!(split.film_draws(), 1, "{name}: the glow drew once");
        let region = split.split_a_region().expect("a region");
        assert!(
            region.2 < w && region.3 < h,
            "{name}: pass A shaded the whole source: {region:?}"
        );
        let small_px = read(&split, &small);
        // Big enough that the source is wholly shown: no region is taken.
        let bw = 2 * (center.0.max(w as f32 - center.0)).ceil() as u32 + 2;
        let bh = 2 * (center.1.max(h as f32 - center.1)).ceil() as u32 + 2;
        let (big, _) = split.render_split(bw, bh, &view).expect("the split takes the whole source");
        assert_eq!(split.split_a_region(), Some((0, 0, w, h)), "{name}: the whole source");
        let big_px = read(&split, &big);
        let (ox, oy) = ((bw - tw) / 2, (bh - th) / 2);
        let mut max = 0i32;
        for yy in 0..th {
            for xx in 0..tw {
                let a = small_px[(yy * tw + xx) as usize];
                let b = big_px[((yy + oy) * bw + xx + ox) as usize];
                for k in 0..3 {
                    max = max.max((a[k] as i32 - b[k] as i32).abs());
                }
            }
        }
        eprintln!("{name}: region against full film, max {max} codes");
        assert!(max <= 1, "{name}: the region differs by {max} codes");
    }

    // The reach really grew the region: the same window and view without
    // the film shades a narrower one.
    let mut plain = Renderer::new(&device, &queue);
    plain.upload(&Halves::from_image(&image, None));
    let neutral = view_of(&image, &Edit::default());
    let _ = plain.render_split(tw, th, &neutral).expect("the split takes the window");
    let plain_region = plain.split_a_region().expect("a region");
    let mut split = Renderer::new(&device, &queue);
    split.upload(&Halves::from_image(&image, None));
    let _ = split.render_split(tw, th, &base).expect("the split takes the window");
    let film_region = split.split_a_region().expect("a region");
    assert!(
        plain_region.2 + 2 * super::film::film_reach(w.min(h), base.film) <= film_region.2,
        "the film's reach did not grow the region: {plain_region:?} against {film_region:?}"
    );
}

/// The glow is kept across a pan inside its region, and drawn again for a
/// far pan, a film change and a develop change; a neutral film lets the
/// planes go, and the next film allocates them anew.
#[test]
fn a_pan_keeps_the_film_glow_and_a_film_change_draws_it() {
    let Some((device, queue)) = crate::testing::device("the film cache's GPU check") else {
        return;
    };
    let image = half_rounded(&scene(320, 240, Some((120, 120))));
    let (tw, th) = (80u32, 60u32);
    let mut split = Renderer::new(&device, &queue);
    split.upload(&Halves::from_image(&image, None));
    let edit = film_edit();
    let base = view_of(&image, &edit);
    let draw = |split: &mut Renderer, view: &View| {
        let _ = split.render_split(tw, th, view).expect("the split takes the view");
    };
    draw(&mut split, &base);
    assert_eq!(split.film_draws(), 1);
    assert_eq!(split.film.allocations(), 1, "the planes were made once");

    // A pan inside the overscan: pass A stays, and the glow with it.
    draw(
        &mut split,
        &View {
            center: (base.center.0 + 10.0, base.center.1 - 6.0),
            ..base.clone()
        },
    );
    assert_eq!(split.film_draws(), 1, "a small pan keeps the glow");
    assert_eq!(split.film.allocations(), 1, "and its planes");

    // A far pan leaves the region.
    draw(
        &mut split,
        &View {
            center: (base.center.0 + 120.0, base.center.1),
            ..base.clone()
        },
    );
    assert_eq!(split.film_draws(), 2, "a far pan draws the glow again");

    // A film change is a new plan.
    let mut changed = edit.clone();
    changed.film.halation_amount = 0.5;
    draw(&mut split, &view_of(&image, &changed));
    assert_eq!(split.film_draws(), 3, "a film change draws the glow again");

    // A new source is a new generation: the glow reads the developed
    // picture, which changed (a view-level exposure move would not: the
    // glow is the source's, the exposure comes after it).
    let mut darker = image.clone();
    for v in darker.data.iter_mut() {
        *v *= 0.8;
    }
    split.upload(&Halves::from_image(&darker, None));
    draw(&mut split, &base);
    assert_eq!(split.film_draws(), 4, "a new source draws the glow again");

    // Neutral lets the planes go; the next film makes new ones.
    draw(&mut split, &view_of(&image, &Edit::default()));
    assert_eq!(split.film_memory(), 0, "a neutral film keeps nothing");
    draw(&mut split, &base);
    assert_eq!(split.film_draws(), 5);
    assert_eq!(split.film.allocations(), 2, "the planes were made again");
}

/// A sequence of film edits at one fixed view redraws the glow into the
/// planes it already holds: the film draws grow, while the glow planes, the
/// pass A intermediate and the read-back staging buffer are each made once.
/// This is the live-drag shape: every tick is a new film plan, none of them
/// is a new allocation.
#[test]
fn film_edits_at_a_fixed_view_reuse_their_planes_and_readback() {
    let Some((device, queue)) = crate::testing::device("the film's allocation check") else {
        return;
    };
    let image = half_rounded(&scene(320, 240, Some((120, 120))));
    let (tw, th) = (80u32, 60u32);
    let mut split = Renderer::new(&device, &queue);
    split.upload(&Halves::from_image(&image, None));
    let mut edit = film_edit();

    // The first film edit draws and reads back once: one set of glow
    // planes, one pass A intermediate, one staging buffer.
    let (target, _) = split
        .render_split(tw, th, &view_of(&image, &edit))
        .expect("the split takes the view");
    let _ = read(&split, &target);
    assert_eq!(split.film_draws(), 1, "the first film drew");
    assert_eq!(split.film.allocations(), 1, "the planes were made once");
    assert_eq!(split.pass_a_allocations(), 1, "the intermediate was made once");
    assert_eq!(split.readback_allocations(), 1, "the staging buffer was made once");
    let memory = split.film_memory();

    // Every following edit is a new plan at the same view: the glow draws
    // again into the same planes, and neither the intermediate nor the
    // read-back buffer is made again.
    for (i, amount) in [0.15f32, 0.25, 0.35, 0.45].into_iter().enumerate() {
        edit.film.halation_amount = amount;
        edit.film.diffusion_amount = 1.0 - amount;
        let pass_a = split.split_a_draws();
        let (target, _) = split
            .render_split(tw, th, &view_of(&image, &edit))
            .expect("the split takes the view");
        let _ = read(&split, &target);
        assert_eq!(
            split.film_draws(),
            2 + i as u64,
            "a film edit draws the glow again"
        );
        assert_eq!(split.film.allocations(), 1, "no glow planes for a new plan");
        assert_eq!(split.pass_a_allocations(), 1, "the intermediate was reused");
        assert_eq!(
            split.readback_allocations(),
            1,
            "the read-back buffer was reused"
        );
        assert_eq!(split.film_memory(), memory, "the held planes are unchanged");
        assert!(split.split_a_draws() > pass_a, "the film edit redrew pass A");
    }
}

/// Every effect on every case picture against the CPU finish, in 8-bit code
/// values: the worst sample within [`PARITY_MAX`] and the mean within
/// [`PARITY_MEAN`]. A black frame is unchanged by all of them (the mask is
/// zero and the crossover leaves black), and a shaped-but-zero plan by
/// definition; for every other case the two paths must agree on whether the
/// effect moved the frame at all, so no case can pass on an effect that did
/// nothing.
#[test]
fn the_gpu_film_is_the_cpu_finish_per_effect_and_case() {
    let Some((device, queue)) = crate::testing::device("the film's CPU parity check") else {
        return;
    };
    let (w, h) = (129usize, 97usize);
    let mut failures = Vec::new();
    for (case, image) in corpus(w, h) {
        let image = half_rounded(&image);
        let mut renderer = Renderer::new(&device, &queue);
        renderer.upload(&Halves::from_image(&image, None));
        let neutral_gpu = gpu_frame(&mut renderer, &image, &Edit::default());
        let neutral_cpu = cpu_frame(&image, &Edit::default());
        for (effect, edit) in effects() {
            let gpu = gpu_frame(&mut renderer, &image, &edit);
            let cpu = cpu_frame(&image, &edit);
            let (max, mean) = worst(&gpu, &cpu);
            eprintln!("{case:12} {effect:18} max {max:2} codes, mean {mean:.4}");
            if max > PARITY_MAX || mean > PARITY_MEAN {
                failures.push(format!(
                    "{case}/{effect}: max {max} codes, mean {mean:.4}"
                ));
            }
            let moved_gpu = gpu != neutral_gpu;
            let moved_cpu = cpu != neutral_cpu;
            if case == "black" || effect == "neutral shaped" {
                assert!(!moved_gpu, "{case}/{effect}: the GPU film moved the frame");
                assert!(!moved_cpu, "{case}/{effect}: the CPU film moved the frame");
            } else {
                // The two paths must agree on whether the effect is visible
                // at all: a case where one moved and the other did not is a
                // discrepancy even inside the code tolerance.
                assert_eq!(
                    moved_gpu, moved_cpu,
                    "{case}/{effect}: GPU moved {moved_gpu}, CPU moved {moved_cpu}"
                );
            }
        }
    }
    assert!(
        failures.is_empty(),
        "over the parity tolerance:\n{}",
        failures.join("\n")
    );
}

/// Rec.2020 luma, the working space's, as `finish.rs` reads it (`LUMA`,
/// `finish.rs:1615`).
const LUMA: [f32; 3] = [0.2627, 0.6780, 0.0593];

fn luma(c: [f32; 3]) -> f32 {
    LUMA[0] * c[0] + LUMA[1] * c[1] + LUMA[2] * c[2]
}

fn total_delta(a: &[[u8; 3]], b: &[[u8; 3]]) -> i64 {
    a.iter()
        .zip(b)
        .map(|(p, q)| {
            (0..3)
                .map(|k| (p[k] as i32 - q[k] as i32).abs() as i64)
                .sum::<i64>()
        })
        .sum()
}

fn wb_edit() -> Edit {
    edit_with(greycard_edit::FilmEffects {
        wb_amount: 1.0,
        wb_shadow: 1.0,
        wb_highlight: -1.0,
        ..Default::default()
    })
}

/// The crossover is a gain normalized to the pixel's own luminance, so the
/// reference preserves it exactly for a color of positive luminance
/// (`wb_crossover`, `finish.rs:808-838`); the GPU frame of each color is
/// then the CPU finish's, so the shader's crossover is the reference's.
#[test]
fn the_crossover_preserves_luminance() {
    let Some((device, queue)) = crate::testing::device("the crossover's GPU check") else {
        return;
    };
    let film = FilmPlan {
        wb_amount: 1.0,
        wb_shadow: 1.0,
        wb_highlight: -1.0,
        ..FilmPlan::NEUTRAL
    };
    let colors = [
        [0.02f32, 0.015, 0.01],
        [0.05, 0.06, 0.09],
        [0.18, 0.18, 0.18],
        [0.4, 0.25, 0.1],
        [0.1, 0.3, 0.5],
        [0.8, 0.7, 0.6],
        [1.2, 0.9, 0.5],
    ];
    let edit = wb_edit();
    let mut renderer = Renderer::new(&device, &queue);
    for color in colors {
        let out = greycard_render::finish::wb_crossover(color, &film);
        let (y0, y1) = (luma(color), luma(out));
        assert!(
            (y0 - y1).abs() < 1e-5,
            "{color:?} -> {out:?}: luminance {y0} -> {y1}"
        );
        let image = half_rounded(&made(48, 32, |_, _| color));
        renderer.upload(&Halves::from_image(&image, None));
        let gpu = gpu_frame(&mut renderer, &image, &edit);
        let cpu = cpu_frame(&image, &edit);
        let (max, mean) = worst(&gpu, &cpu);
        eprintln!("crossover {color:?}: max {max} codes, mean {mean:.4}");
        assert!(
            max <= PARITY_MAX && mean <= PARITY_MEAN,
            "{color:?}: max {max} codes, mean {mean:.4}"
        );
    }
}

/// A stronger amount glows more (the summed change from neutral strictly
/// grows), and the halo falls off away from its source: the mean change of
/// each ring around a bright point does not rise with the distance.
#[test]
fn the_halo_grows_with_its_amount_and_falls_off_from_its_source() {
    let Some((device, queue)) = crate::testing::device("the halo's GPU check") else {
        return;
    };
    let (w, h) = (129usize, 97usize);
    let (px, py) = (w / 2 + 1, h / 3);
    let image = half_rounded(&made(w, h, |x, y| {
        if (x, y) == (px, py) {
            [3.0, 2.0, 1.0]
        } else {
            [0.0; 3]
        }
    }));
    let mut renderer = Renderer::new(&device, &queue);
    renderer.upload(&Halves::from_image(&image, None));
    let neutral = gpu_frame(&mut renderer, &image, &Edit::default());
    let mut previous = 0i64;
    let mut strongest = neutral.clone();
    for amount in [0.25f32, 0.5, 1.0] {
        let edit = edit_with(greycard_edit::FilmEffects {
            halation_amount: amount,
            ..film_effects()
        });
        let gpu = gpu_frame(&mut renderer, &image, &edit);
        let total = total_delta(&gpu, &neutral);
        eprintln!("halation {amount}: {total} code values of change");
        assert!(total > previous, "amount {amount}: {total} <= {previous}");
        previous = total;
        strongest = gpu;
    }
    // The rings around the point, one pixel of radius a band.
    let bands = 10usize;
    let mut sum = [0f64; 10];
    let mut count = [0usize; 10];
    for y in 0..h {
        for x in 0..w {
            let d = (((x as i32 - px as i32).pow(2) + (y as i32 - py as i32).pow(2)) as f64).sqrt();
            let band = (d.round() as usize).min(bands - 1);
            let a = strongest[y * w + x];
            let b = neutral[y * w + x];
            sum[band] += (0..3).map(|k| (a[k] as i32 - b[k] as i32).abs()).max().unwrap() as f64;
            count[band] += 1;
        }
    }
    let mean: Vec<f64> = (0..bands)
        .map(|i| sum[i] / count[i].max(1) as f64)
        .collect();
    eprintln!("halo rings 0..{bands}: {mean:?}");
    // The rings nearest the point are at the encoded white and plateau
    // (a sample is a 2x2 block, then bilinear): the falloff is asserted
    // past them.
    for i in 3..bands - 1 {
        assert!(
            mean[i] + 0.05 >= mean[i + 1],
            "the halo rose from ring {i} to {}: {:?}",
            i + 1,
            mean
        );
    }
    assert!(mean[3] > mean[6] && mean[6] > 0.0, "no falloff: {mean:?}");
}

/// The diffusion's reuse path seeds from the halation's mask, not its own:
/// with the two thresholds far apart the frames differ, and each is the
/// CPU finish's.
#[test]
fn the_diffusion_reuse_path_is_the_halations_mask() {
    let Some((device, queue)) = crate::testing::device("the diffusion reuse check") else {
        return;
    };
    let (w, h) = (161usize, 121usize);
    let image = half_rounded(&scene(w, h, Some((w / 2, h / 2))));
    let film = greycard_edit::FilmEffects {
        halation_amount: 0.6,
        halation_threshold: 0.05,
        diffusion_amount: 0.6,
        diffusion_threshold: 0.6,
        ..film_effects()
    };
    let own = edit_with(greycard_edit::FilmEffects {
        diffusion_reuse_halation: false,
        ..film
    });
    let reuse = edit_with(greycard_edit::FilmEffects {
        diffusion_reuse_halation: true,
        ..film
    });
    let mut renderer = Renderer::new(&device, &queue);
    renderer.upload(&Halves::from_image(&image, None));
    let gpu_own = gpu_frame(&mut renderer, &image, &own);
    let gpu_reuse = gpu_frame(&mut renderer, &image, &reuse);
    let cpu_own = cpu_frame(&image, &own);
    let cpu_reuse = cpu_frame(&image, &reuse);
    assert!(
        gpu_own != gpu_reuse,
        "the reuse path drew the same frame as the diffusion's own mask"
    );
    assert!(cpu_own != cpu_reuse, "the CPU masks agree: the case proves nothing");
    for (name, gpu, cpu) in [
        ("own mask", &gpu_own, &cpu_own),
        ("reuse", &gpu_reuse, &cpu_reuse),
    ] {
        let (max, mean) = worst(gpu, cpu);
        eprintln!("diffusion {name}: max {max} codes, mean {mean:.4}");
        assert!(
            max <= PARITY_MAX && mean <= PARITY_MEAN,
            "{name}: max {max} codes, mean {mean:.4}"
        );
    }
    // The reuse acts only through an acting halation: with none, it is the
    // diffusion's own mask, on both paths.
    let no_halation = greycard_edit::FilmEffects {
        halation_amount: 0.0,
        ..film
    };
    let own_no_halation = edit_with(greycard_edit::FilmEffects {
        diffusion_reuse_halation: false,
        ..no_halation
    });
    let reuse_no_halation = edit_with(greycard_edit::FilmEffects {
        diffusion_reuse_halation: true,
        ..no_halation
    });
    assert_eq!(
        gpu_frame(&mut renderer, &image, &own_no_halation),
        gpu_frame(&mut renderer, &image, &reuse_no_halation),
        "without a halation the reuse is not the diffusion's own mask"
    );
    assert_eq!(
        cpu_frame(&image, &own_no_halation),
        cpu_frame(&image, &reuse_no_halation),
        "the CPU reuse differs without a halation"
    );
}

/// The diffusion clamps to the picture's largest channel: on a flat picture
/// whose peak is its own value, the screen and the lift are taken back to
/// the input, so the frame is the neutral one exactly; one white pixel
/// raises the peak and the same flat area moves. The GPU is the CPU
/// finish's in both.
#[test]
fn the_diffusion_clamps_to_the_pictures_peak() {
    let Some((device, queue)) = crate::testing::device("the diffusion peak check") else {
        return;
    };
    let (w, h) = (64usize, 48usize);
    let flat = half_rounded(&made(w, h, |_, _| [0.5; 3]));
    let peaked = half_rounded(&made(w, h, |x, y| {
        if (x, y) == (1, 1) { [1.0; 3] } else { [0.5; 3] }
    }));
    let edit = edit_with(greycard_edit::FilmEffects {
        diffusion_amount: 1.0,
        diffusion_threshold: 0.1,
        diffusion_rolloff: 0.0,
        diffusion_mid_lift: 1.0,
        ..film_effects()
    });
    let mut renderer = Renderer::new(&device, &queue);
    for (name, image, clamped) in [("flat 0.5", &flat, true), ("one white pixel", &peaked, false)] {
        renderer.upload(&Halves::from_image(image, None));
        let neutral_gpu = gpu_frame(&mut renderer, image, &Edit::default());
        let neutral_cpu = cpu_frame(image, &Edit::default());
        let gpu = gpu_frame(&mut renderer, image, &edit);
        let cpu = cpu_frame(image, &edit);
        let (max, mean) = worst(&gpu, &cpu);
        let moved = gpu != neutral_gpu;
        eprintln!("peak case {name}: max {max} codes, mean {mean:.4}, moved {moved}");
        assert!(
            max <= PARITY_MAX && mean <= PARITY_MEAN,
            "{name}: max {max} codes, mean {mean:.4}"
        );
        assert_eq!(moved, cpu != neutral_cpu, "{name}: the paths disagree on movement");
        assert_eq!(
            moved, !clamped,
            "{name}: the peak clamp did not decide whether the diffusion shows"
        );
    }
}

/// A larger frame puts the tight radius at two half-resolution samples and
/// the wide at six (the radius is the short edge's fraction), so the blur's
/// multi-pass chain runs at a real width and the half-float planes take
/// many passes of accumulation: still the CPU finish, within tolerance.
#[test]
fn the_gpu_film_is_the_cpu_finish_at_a_larger_radius() {
    let Some((device, queue)) = crate::testing::device("the film's larger-radius parity") else {
        return;
    };
    // The short edge is 900: (0.25 + 0.5) * 900 / 400 rounds to 2, wide 6.
    let (w, h) = (901usize, 900usize);
    let image = half_rounded(&scene(w, h, Some((w / 3, h / 2))));
    let mut renderer = Renderer::new(&device, &queue);
    renderer.upload(&Halves::from_image(&image, None));
    for (name, edit) in effects() {
        let gpu = gpu_frame(&mut renderer, &image, &edit);
        let cpu = cpu_frame(&image, &edit);
        let (max, mean) = worst(&gpu, &cpu);
        eprintln!("{w}x{h} {name:18}: max {max} codes, mean {mean:.4}");
        assert!(
            max <= PARITY_MAX && mean <= PARITY_MEAN,
            "{name}: max {max} codes, mean {mean:.4}"
        );
    }
}

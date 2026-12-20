// The film stage's tests: a neutral plan is the frame bit for bit and
// draws nothing, a region-limited glow is the full-source one with a
// highlight at the region's edge, and a pan keeps the glow while a film
// or develop change draws it again.

use super::*;
use greycard_core::image::WorkingImage;
use greycard_edit::Edit;
use greycard_render::finish::{Baseline, FilmPlan, Source};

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

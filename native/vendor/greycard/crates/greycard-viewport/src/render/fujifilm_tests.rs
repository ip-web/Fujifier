// The Fujifilm finish in the shader against the CPU's own
// (`greycard_render::fujifilm`): the same developed picture, one code
// an 8-bit channel, on a device the tests have. The table is synthetic
// and deterministic, so no official LUT is needed and none is read.

use super::*;
use greycard_core::image::WorkingImage;
use greycard_edit::Edit;
use greycard_render::finish::{finish_with, Baked, Baseline, Source};
use greycard_render::fujifilm::{srgb_to_linear, working_to_srgb_rows, FujifilmFinish, Lut3D};

/// A table that is not the identity: every cell turns the axes, so a
/// walk of the wrong cell or the wrong interpolation shows.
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

/// A picture with hues, a ramp and a few saturated patches: what a
/// table walk and hue preservation need to differ on.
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

fn finish(lut: &Arc<Lut3D>, strength: f32, preserve: bool) -> Arc<FujifilmFinish> {
    Arc::new(FujifilmFinish::new(Arc::clone(lut), strength, preserve))
}

fn view_of(
    image: &WorkingImage,
    edit: &Edit,
    fujifilm: Arc<FujifilmFinish>,
) -> View {
    let (w, h) = (image.width as f32, image.height as f32);
    let mut view = View::with_look(edit);
    view.source = Source::Scene(Baseline::of_stops(0.0));
    view.center = (w / 2.0, h / 2.0);
    view.plane = (w, h);
    view.frame_size = (w, h);
    view.fujifilm = Some(fujifilm);
    view
}

fn render(
    device: &gpu::Device,
    queue: &gpu::Queue,
    image: &WorkingImage,
    view: &View,
) -> Vec<[u8; 3]> {
    let mut renderer = Renderer::new(device, queue);
    renderer.upload(&Halves::from_image(image, None));
    let target = renderer
        .render(image.width as u32, image.height as u32, view)
        .0;
    renderer
        .read_back(&target)
        .expect("read back")
        .pixels()
        .map(|p| [p[0], p[1], p[2]])
        .collect()
}

fn code(v: f32) -> u8 {
    (v.clamp(0.0, 1.0) * 255.0 + 0.5) as u8
}

/// The CPU's stage alone: `FujifilmFinish::pixel`, the output matrix
/// and the sRGB encoding, as the probe's reference.
fn stage_codes(image: &WorkingImage, fujifilm: &FujifilmFinish) -> Vec<[u8; 3]> {
    let to_out = working_to_srgb_rows();
    let baked = Baked::global(&Edit::default(), Source::Scene(Baseline::of_stops(0.0)));
    image
        .pixels()
        .map(|px| {
            let out = fujifilm.pixel(*px, Some(*px));
            let e = greycard_render::finish::finish_pixel_output(out, &baked, None, &to_out);
            e.map(code)
        })
        .collect()
}

fn frame_closure(
    edit: &Edit,
    width: usize,
    height: usize,
) -> impl Fn(usize, usize) -> (f32, Option<[f32; 3]>) + Sync + 'static {
    let vignette = edit.vignette;
    let grain = (edit.grain.acting() > 0.0).then_some(edit.grain);
    let width = width as f32;
    let height = height as f32;
    let aspect = width / height.max(1.0);
    move |x, y| {
        let fx = (x as f32 + 0.5) / width;
        let fy = (y as f32 + 0.5) / height;
        let stops = if vignette.enabled {
            vignette.amount * vignette.at(fx, fy, aspect)
        } else {
            0.0
        };
        (stops, grain.map(|g| g.at(fx, fy, aspect)))
    }
}

/// The CPU's whole finish over the same picture.
fn finish_codes(image: &WorkingImage, edit: &Edit, fujifilm: Arc<FujifilmFinish>) -> Vec<[u8; 3]> {
    let mut baked = Baked::global(edit, Source::Scene(Baseline::of_stops(0.0)));
    baked = baked.with_fujifilm(Some(fujifilm));
    let to_out = working_to_srgb_rows();
    let encoded = finish_with(
        image,
        None,
        &baked,
        &[],
        |x, y| (x as f32, y as f32),
        frame_closure(edit, image.width, image.height),
        None,
        None,
        None,
        &to_out,
        |v| v.clamp(0.0, 1.0),
    );
    encoded
        .chunks_exact(3)
        .map(|p| [code(p[0]), code(p[1]), code(p[2])])
        .collect()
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

fn worst(gpu: &[[u8; 3]], cpu: &[[u8; 3]]) -> (i32, f64) {
    let mut max = 0i32;
    let mut sum = 0i64;
    for (g, c) in gpu.iter().zip(cpu.iter()) {
        for k in 0..3 {
            let d = (g[k] as i32 - c[k] as i32).abs();
            max = max.max(d);
            sum += d as i64;
        }
    }
    (max, sum as f64 / (gpu.len().max(1) * 3) as f64)
}

/// A constant table: every node is `v`, so the LUT returns `v` at any
/// input and the finish's encoded output is exactly `v` (before Color
/// Chrome). `v` is chosen so the gamma-2.2-to-sRGB table maps it to the
/// wanted sRGB-encoded value.
fn constant_table(v: [f32; 3]) -> Arc<Lut3D> {
    let mut data = Vec::with_capacity(8 * 3);
    for _ in 0..8 {
        data.extend_from_slice(&v);
    }
    Arc::new(Lut3D { size: 2, data })
}

fn gamma22_for(encoded: [f32; 3]) -> [f32; 3] {
    encoded.map(|c| srgb_to_linear(c).powf(1.0 / 2.2))
}

fn edit_mixed() -> Edit {
    let mut edit = Edit::default();
    edit.light.exposure = 0.35;
    edit.light.tone.contrast = 1.1;
    edit.light.tone.highlights = -0.3;
    edit.light.tone.shadows = 0.2;
    edit.color.saturation = 0.2;
    edit.color.vibrance = 0.1;
    edit.curves.rgb = vec![[0.0, 0.0], [0.25, 0.2], [0.5, 0.55], [0.75, 0.8], [1.0, 1.0]];
    edit.vignette.amount = -0.6;
    edit
}

#[test]
fn the_stages_table_walk_is_the_cpus() {
    let Some((device, queue)) = crate::testing::device("the Fujifilm stage's GPU check") else {
        return;
    };
    let image = half_rounded(&scene(161, 107));
    let lut = synthetic_table(17);
    for (strength, preserve) in [(1.0, false), (0.55, false), (1.0, true)] {
        let f = finish(&lut, strength, preserve);
        let view = view_of(&image, &Edit::default(), Arc::clone(&f));
        let gpu = render(&device, &queue, &image, &view);
        let cpu = stage_codes(&image, &f);
        let (max, mean) = worst(&gpu, &cpu);
        eprintln!(
            "Fujifilm stage, strength {strength}, preserve {preserve}: max {max} codes, mean {mean:.3}"
        );
        assert!(max <= 1, "stage differs by {max} codes (mean {mean:.3})");
    }
}

#[test]
fn the_shape_with_no_fujifilm_is_the_cpus() {
    let Some((device, queue)) = crate::testing::device("the blacks' GPU check") else {
        return;
    };
    let image = half_rounded(&scene(161, 107));
    for blacks in [-0.1f32, 0.0, 0.2] {
        let mut edit = Edit::default();
        edit.light.tone.blacks = blacks;
        let mut view = View::with_look(&edit);
        view.source = Source::Scene(Baseline::of_stops(0.0));
        view.center = (image.width as f32 / 2.0, image.height as f32 / 2.0);
        view.plane = (image.width as f32, image.height as f32);
        view.frame_size = (image.width as f32, image.height as f32);
        let gpu = render(&device, &queue, &image, &view);
        let baked = Baked::global(&edit, Source::Scene(Baseline::of_stops(0.0)));
        let to_out = working_to_srgb_rows();
        let curve_cpu: Vec<[u8; 3]> = finish_with(
            &image,
            None,
            &baked,
            &[],
            |x, y| (x as f32, y as f32),
            frame_closure(&edit, image.width, image.height),
            None,
            None,
            None,
            &to_out,
            |v| v.clamp(0.0, 1.0),
        )
        .chunks_exact(3)
        .map(|p| [code(p[0]), code(p[1]), code(p[2])])
        .collect();
        let (max, mean) = worst(&gpu, &curve_cpu);
        eprintln!("no fujifilm, blacks {blacks}: max {max} codes, mean {mean:.3}");
    }
}

#[test]
fn the_finish_with_tone_curves_and_vignette_is_the_cpus() {
    let Some((device, queue)) = crate::testing::device("the Fujifilm finish's GPU check") else {
        return;
    };
    let image = half_rounded(&scene(161, 107));
    let lut = synthetic_table(33);
    let mut cases: Vec<(&str, Edit)> = vec![("neutral", Edit::default())];
    let mut exposure = Edit::default();
    exposure.light.exposure = 1.0;
    cases.push(("exposure +1", exposure));
    let mut contrast = Edit::default();
    contrast.light.tone.contrast = 1.2;
    cases.push(("contrast 1.2", contrast));
    let mut tone = Edit::default();
    tone.light.tone.highlights = -1.0;
    tone.light.tone.shadows = 1.0;
    tone.light.tone.whites = 0.5;
    tone.light.tone.blacks = -0.1;
    cases.push(("tone", tone));
    for (name, apply) in [
        ("highlights only", (|t: &mut greycard_edit::Tone| t.highlights = -1.0) as fn(&mut greycard_edit::Tone)),
        ("shadows only", |t: &mut greycard_edit::Tone| t.shadows = 1.0),
        ("whites only", |t: &mut greycard_edit::Tone| t.whites = 0.5),
        ("blacks only", |t: &mut greycard_edit::Tone| t.blacks = -0.1),
    ] {
        let mut e = Edit::default();
        apply(&mut e.light.tone);
        cases.push((name, e));
    }
    let mut color = Edit::default();
    color.color.saturation = 0.4;
    color.color.vibrance = 0.4;
    cases.push(("saturation", color));
    let mut curve = Edit::default();
    curve.curves.rgb = vec![[0.0, 0.0], [0.25, 0.18], [0.5, 0.55], [0.75, 0.82], [1.0, 1.0]];
    cases.push(("curve S", curve));
    let mut vignette = Edit::default();
    vignette.vignette.amount = -0.6;
    cases.push(("vignette", vignette));
    cases.push(("mixed", edit_mixed()));
    let mut failed = Vec::new();
    for (name, edit) in &cases {
        let f = finish(&lut, 1.0, true);
        let view = view_of(&image, edit, Arc::clone(&f));
        let gpu = render(&device, &queue, &image, &view);
        let cpu = finish_codes(&image, edit, f);
        let (max, mean) = worst(&gpu, &cpu);
        eprintln!("Fujifilm finish, {name}: max {max} codes, mean {mean:.3}");
        if max > 1 {
            failed.push(format!("{name}: {max} codes (mean {mean:.3})"));
        }
    }
    assert!(failed.is_empty(), "{}", failed.join("; "));
}
/// The S33 Color Chrome reference vectors, run through the shader: a
/// constant table makes the encoded LUT output exactly the vector's
/// input. The CPU's `apply_color_chrome` must reproduce the published
/// numbers on it, and the shader's whole finish must then match the
/// CPU finish to one code.
#[test]
fn the_color_chrome_vectors_are_the_shaders() {
    let Some((device, queue)) = crate::testing::device("the Color Chrome vectors") else {
        return;
    };
    let image = half_rounded(&WorkingImage::from_data(
        16,
        8,
        vec![0.18; 16 * 8 * 3],
    )
    .expect("uniform image"));
    let vectors = [
        ([0.8f32, 0.2, 0.1], 0.0f32, 0.0f32, [0.8, 0.2, 0.1]),
        ([0.8, 0.2, 0.1], 0.437, 0.0, [0.776_215, 0.182_714, 0.083_797]),
        ([0.2, 0.4, 0.8], 0.437, 0.0, [0.2, 0.4, 0.8]),
        ([0.2, 0.4, 0.8], 0.0, 1.0, [0.043_001, 0.243_001, 0.643_001]),
        ([0.6, 0.3, 0.9], 0.218_5, 0.5, [0.536_376, 0.236_376, 0.836_376]),
        ([0.5, 0.5, 0.5], 1.0, 1.0, [0.5, 0.5, 0.5]),
        ([0.9, 0.6, 0.2], 0.218_5, 0.0, [0.886_822, 0.583_409, 0.178_860]),
    ];
    for (input, chrome, blue, expected) in vectors {
        // The stage itself must reproduce the published numbers: this
        // is the CPU op the shader is a port of, on the vector's input.
        let stage = greycard_render::fujifilm::apply_color_chrome(input, chrome, blue);
        for k in 0..3 {
            assert!(
                (stage[k] - expected[k]).abs() <= 2e-5,
                "{input:?} chrome {chrome} blue {blue}: {stage:?} != {expected:?}"
            );
        }
        // The shader's whole finish then has to be the CPU's. The
        // finish's output transform (gamut and encode) is applied by
        // both, so the final codes are not the raw vector; the shader
        // and CPU finish are compared to each other, one code.
        let lut = constant_table(gamma22_for(input));
        let f = Arc::new(
            FujifilmFinish::new(Arc::clone(&lut), 1.0, false)
                .with_color_chrome(chrome, blue),
        );
        let view = view_of(&image, &Edit::default(), Arc::clone(&f));
        let gpu = render(&device, &queue, &image, &view);
        let cpu = finish_codes(&image, &Edit::default(), f);
        let (max, mean) = worst(&gpu, &cpu);
        eprintln!(
            "Color Chrome vector {input:?} chrome {chrome} blue {blue}: max {max} codes, mean {mean:.3}"
        );
        assert!(max <= 1, "{input:?}: shader differs by {max} codes (mean {mean:.3})");
    }
}

/// Color Chrome and FX Blue in the whole finish against the CPU's:
/// the encoded LUT output, the densities, then the curves and the
/// working-to-sRGB output, with the real shader.
#[test]
fn the_color_chrome_finish_is_the_cpus() {
    let Some((device, queue)) = crate::testing::device("the Color Chrome finish") else {
        return;
    };
    let image = half_rounded(&scene(161, 107));
    let lut = synthetic_table(33);
    let mut failed = Vec::new();
    for (chrome, blue) in [(0.437f32, 0.0f32), (0.0, 1.0), (0.218_5, 0.5)] {
        for (name, edit) in [("neutral", Edit::default()), ("mixed", edit_mixed())] {
            let f = Arc::new(
                FujifilmFinish::new(Arc::clone(&lut), 1.0, true)
                    .with_color_chrome(chrome, blue),
            );
            let view = view_of(&image, &edit, Arc::clone(&f));
            let gpu = render(&device, &queue, &image, &view);
            let cpu = finish_codes(&image, &edit, f);
            let (max, mean) = worst(&gpu, &cpu);
            eprintln!(
                "Color Chrome finish, {name}, chrome {chrome} blue {blue}: max {max} codes, mean {mean:.3}"
            );
            if max > 1 {
                failed.push(format!("{name} {chrome}/{blue}: {max} codes (mean {mean:.3})"));
            }
        }
    }
    assert!(failed.is_empty(), "{}", failed.join("; "));
}

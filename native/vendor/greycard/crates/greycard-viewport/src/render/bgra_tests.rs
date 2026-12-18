//! The host's BGRA output and the read back staging buffer: the frame's
//! channel order at the final write, and the buffer reused between frames.

use super::*;
use greycard_core::image::WorkingImage;
use greycard_edit::Edit;

use crate::testing::device;

/// A small scene with a red, a green, a blue and a grey strip, so a
/// channel swap is visible everywhere.
fn scene(w: usize, h: usize) -> WorkingImage {
    let mut image = WorkingImage::new(w, h);
    for y in 0..h {
        for x in 0..w {
            let i = (y * w + x) * 3;
            let colour = match (x * 4 / w, y * 2 / h) {
                (0, _) => [0.6, 0.05, 0.1],
                (1, _) => [0.1, 0.5, 0.05],
                (2, _) => [0.05, 0.1, 0.7],
                _ => [0.3, 0.3, 0.3],
            };
            image.data[i..i + 3].copy_from_slice(&colour);
        }
    }
    image
}

fn view(w: usize, h: usize) -> View {
    View {
        center: (w as f32 / 2.0, h as f32 / 2.0),
        plane: (w as f32, h as f32),
        frame_size: (w as f32, h as f32),
        ..View::with_look(&Edit::default())
    }
}

/// The two fragment entries end in the swap when it is asked for, and
/// nothing else changes: the BGRA frame is the RGBA one with red and
/// blue exchanged, at the same view (the flag alone marks a redraw).
#[test]
fn the_bgra_output_is_the_rgba_one_with_red_and_blue_swapped() {
    let Some((device, queue)) = device("the BGRA output") else {
        return;
    };
    let (w, h) = (32usize, 24usize);
    let image = scene(w, h);
    let mut renderer = Renderer::new(&device, &queue);
    renderer.upload(&Halves::from_image(&image, None));
    let v = view(w, h);
    assert!(!renderer.out_bgra());
    let target = renderer.render(w as u32, h as u32, &v).0;
    let rgba = renderer.read_back(&target).expect("read back");
    renderer.set_out_bgra(true);
    assert!(renderer.out_bgra());
    let target = renderer.render(w as u32, h as u32, &v).0;
    let bgra = renderer.read_back(&target).expect("read back");
    assert_eq!(rgba.dimensions(), bgra.dimensions());
    for (a, b) in rgba.pixels().zip(bgra.pixels()) {
        assert_eq!([a[0], a[1], a[2]], [b[2], b[1], b[0]], "a pixel's channels");
    }
}

/// Reading into the caller's own rows gives what the image read gives,
/// and the staging buffer is the renderer's: the second frame makes none.
#[test]
fn read_back_into_fills_the_callers_buffer_and_reuses_the_staging() {
    let Some((device, queue)) = device("the read back into") else {
        return;
    };
    let (w, h) = (20usize, 12usize);
    let image = scene(w, h);
    let mut renderer = Renderer::new(&device, &queue);
    renderer.upload(&Halves::from_image(&image, None));
    let target = renderer.render(w as u32, h as u32, &view(w, h)).0;
    let want = renderer.read_back(&target).expect("read back");
    let mut out = vec![0u8; w * h * 4];
    let deadline = std::time::Duration::from_secs(10);
    renderer
        .read_back_into_within(&target, &mut out, deadline)
        .expect("read back into");
    assert_eq!(out.as_slice(), want.as_raw().as_slice());

    let allocations = renderer.readback_allocations();
    renderer
        .read_back_into_within(&target, &mut out, deadline)
        .expect("read back into");
    assert_eq!(
        renderer.readback_allocations(),
        allocations,
        "the second frame made another staging buffer"
    );

    // A buffer too small for the frame is refused rather than written past.
    let mut short = vec![0u8; 16];
    assert!(renderer.read_back_into_within(&target, &mut short, deadline).is_err());
}

/// A pass-A redraw (a look field pass A keeps changed) draws into the
/// intermediate already held instead of making another source-sized one.
/// At 60 MP that texture is 481 MB, so a new one per slider tick is the
/// cost this guards.
#[test]
fn a_pass_a_redraw_reuses_the_intermediate() {
    let Some((device, queue)) = device("the pass A intermediate") else {
        return;
    };
    let (w, h) = (64usize, 48usize);
    let image = scene(w, h);
    let mut renderer = Renderer::new_split(&device, &queue);
    renderer.upload(&Halves::from_image(&image, None));
    let mut v = view(w, h);
    let _ = renderer.render_split(w as u32, h as u32, &v).expect("two passes");
    assert_eq!(renderer.pass_a_allocations(), 1);
    // Exposure is a field pass A keeps: the next frame redraws it.
    v.light.exposure += 0.5;
    let _ = renderer.render_split(w as u32, h as u32, &v).expect("two passes");
    assert_eq!(
        renderer.pass_a_allocations(),
        1,
        "a pass A redraw made another intermediate"
    );
}

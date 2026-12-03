// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright 2024 Fujifier Project / Isidore Paulin
//
// Per-stage time and held-buffer sizes for the neutral develop at 12, 24
// and 45 MP: the decode's samples (synthesised here), the reduced develop,
// the resize to the preview's long edge, and the finish. Run with:
//   cargo run --manifest-path native/greycard_ffi/Cargo.toml --release \
//       --example preview_bench

use std::sync::Arc;
use std::time::Instant;

use greycard_core::color::{Profile, monochrome_profile};
use greycard_core::develop::reduced::develop_reduced;
use greycard_core::develop::DevelopSettings;
use greycard_core::image::WorkingImage;
use greycard_core::raw::{
    CfaPattern, DngTags, LevelPattern, Levels, Orientation, RawFrame, Samples, SensorLayout, Shot,
};
use greycard_edit::Edit;
use greycard_render::finish::{finish_with, Baked, Baseline, Source};
use greycard_render::fujifilm::working_to_srgb_rows;
use greycard_render::lanczos::resize;

fn synthetic(width: usize, height: usize) -> RawFrame {
    let mut samples = Vec::with_capacity(width * height);
    for y in 0..height {
        for x in 0..width {
            let v = 1500 + ((x * 37 + y * 53) % 58000);
            samples.push(v as u16);
        }
    }
    RawFrame {
        make: "Bench".into(),
        model: "Synthetic".into(),
        other_names: Vec::new(),
        width,
        height,
        channels: 1,
        layout: SensorLayout::Cfa(CfaPattern::rggb()),
        samples: Samples::U16(samples),
        levels: Levels {
            black: LevelPattern::uniform(0.0, 1),
            white: LevelPattern::uniform(65535.0, 1),
            black_deltas: None,
            saturation: None,
        },
        as_shot_coefficients: Some([1.0, 1.0, 1.0]),
        calibrations: Vec::new(),
        crop: None,
        orientation: Orientation::Normal,
        shot: Shot::default(),
        dng: DngTags::default(),
    }
}

fn main() {
    let sizes = [(4000usize, 3000usize), (6000, 4000), (8192, 5464)];
    println!("mp,develop_ms,resize_ms,finish_ms,total_ms,frame_mb,reduced_mb,resized_mb");
    for (w, h) in sizes {
        let frame = synthetic(w, h);
        let frame_bytes = w * h * 2;
        let settings = DevelopSettings {
            profile: Some(Arc::new(Profile::embedded(monochrome_profile()))),
            ..DevelopSettings::default()
        };
        let start = Instant::now();
        let reduced = develop_reduced(&frame, &settings, None).expect("synthetic develop");
        let develop_ms = start.elapsed().as_secs_f64() * 1000.0;
        drop(frame);

        let working = reduced.developed.image;
        let reduced_bytes = working.data.len() * 4;

        let target = fit(&working, 1600);
        let start = Instant::now();
        let resized = if (working.width, working.height) != target {
            let data = resize(&working.data, working.width, working.height, 3, target.0, target.1);
            WorkingImage::from_data(target.0, target.1, data).expect("resized")
        } else {
            working
        };
        let resize_ms = start.elapsed().as_secs_f64() * 1000.0;
        let resized_bytes = resized.data.len() * 4;

        let baked = Baked::global(&Edit::default(), Source::Scene(Baseline::of_stops(0.0)));
        let to_out = working_to_srgb_rows();
        let start = Instant::now();
        let encoded = finish_with(
            &resized,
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
        );
        let finish_ms = start.elapsed().as_secs_f64() * 1000.0;
        assert_eq!(encoded.len(), target.0 * target.1 * 3);

        println!(
            "{:.1},{:.1},{:.1},{:.1},{:.1},{:.1},{:.1},{:.1}",
            w as f64 * h as f64 / 1e6,
            develop_ms,
            resize_ms,
            finish_ms,
            develop_ms + resize_ms + finish_ms,
            frame_bytes as f64 / 1048576.0,
            reduced_bytes as f64 / 1048576.0,
            resized_bytes as f64 / 1048576.0
        );
    }
}

fn fit(image: &WorkingImage, long_edge: usize) -> (usize, usize) {
    let longest = image.width.max(image.height);
    if longest <= long_edge {
        return (image.width, image.height);
    }
    let scale = long_edge as f64 / longest as f64;
    (
        (image.width as f64 * scale).round().max(1.0) as usize,
        (image.height as f64 * scale).round().max(1.0) as usize,
    )
}
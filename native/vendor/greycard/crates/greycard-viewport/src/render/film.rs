//! The linear-light film stage on the GPU: the halation and diffusion
//! glows, at half of each side, and the region they are valid over.
//! `greycard_render::finish::film_glow` is the reference and
//! `film.wgsl` holds the passes.
//!
//! Each effect is the CPU's chain: a masked 2x2-mean seed, a tent blur
//! tight and one wide (0.6 and 0.4 of it), then the effect's shaping
//! (the halation's core and tint, the diffusion's roll-off). The tent is
//! the box applied twice, summed directly in one pass an axis: the
//! across pass of each scale, then one down pass that applies both
//! scales and mixes them, so four draws an effect hold the 2D kernel the
//! CPU takes eight box passes for.
//!
//! The planes are `Rgba16Float`, the source's own format and one every
//! WebGPU adapter renders and filters: 8 bytes a half-resolution sample,
//! 32 for the four planes the stage holds (seed, across tight, across
//! wide, halation result; the diffusion result takes the seed's place
//! once its blurs have read it). A 60 MP frame is 15.05 M samples, about
//! 481 MB; a 1600 px preview is 0.43 M, about 14 MB.
//!
//! The region is in the full frame's half-resolution grid, never the
//! region's own: a sample is the 2x2 block [2i, 2i+1], so a region drawn
//! at another offset holds the same values where the two overlap and a
//! pan neither recomputes nor shifts the glow. It is cached against the
//! pass A region: a view inside what was drawn reuses it, as the pass A
//! intermediate is reused. Neutral releases the planes.

use super::*;
use greycard_render::finish::FilmPlan;

/// The glow planes' format: the source's, renderable and filterable on
/// every WebGPU adapter.
const FORMAT: gpu::TextureFormat = gpu::TextureFormat::Rgba16Float;

/// The planes a glow holds: the seed, the across pass of each scale,
/// and the halation's result (the diffusion's takes the seed's place).
const PLANES: usize = 4;
const SEED: usize = 0;
const ACROSS_TIGHT: usize = 1;
const ACROSS_WIDE: usize = 2;
const HALATION: usize = 3;

#[repr(C)]
#[derive(Clone, Copy, bytemuck::Pod, bytemuck::Zeroable)]
struct FilmParams {
    region: [f32; 4],
    image: [f32; 4],
    halo: [f32; 4],
    diff: [f32; 4],
    tint: [f32; 4],
    extra: [f32; 4],
}

/// What the glow planes hold, to know them again: the source size, the
/// film plan and the develop generation.
type Key = (u32, u32, FilmPlan, u64);

/// The glow planes and the half-resolution region they hold.
struct Held {
    key: Key,
    region: (u32, u32, u32, u32),
    planes: [gpu::Texture; PLANES],
}

pub(super) struct Film {
    seed_pipeline: gpu::RenderPipeline,
    across_pipeline: gpu::RenderPipeline,
    down_pipeline: gpu::RenderPipeline,
    layout: gpu::BindGroupLayout,
    /// The source's sampler, so the seed gathers what the picture's own
    /// sample would.
    sampler: gpu::Sampler,
    /// The planes last drawn, for the region they hold.
    held: Option<Held>,
    /// A texel of nothing, bound while no glow acts.
    none: gpu::Texture,
    /// How many times the glow has drawn: a pan inside the region leaves
    /// it, a film or develop change draws it again. The tests read it.
    draws: u64,
    /// How many glow planes were made: one set for the first draw, none
    /// after while their size holds. The tests read it.
    #[cfg(test)]
    allocs: std::sync::atomic::AtomicU64,
}

impl Film {
    pub(super) fn new(
        device: &gpu::Device,
        queue: &gpu::Queue,
        sampler: &gpu::Sampler,
    ) -> Self {
        let shader = device.create_shader_module(gpu::ShaderModuleDescriptor {
            label: Some("film"),
            source: gpu::ShaderSource::Wgsl(include_str!("../film.wgsl").into()),
        });
        let float_texture = |binding: u32| gpu::BindGroupLayoutEntry {
            binding,
            visibility: gpu::ShaderStages::FRAGMENT,
            ty: gpu::BindingType::Texture {
                sample_type: gpu::TextureSampleType::Float { filterable: true },
                view_dimension: gpu::TextureViewDimension::D2,
                multisampled: false,
            },
            count: None,
        };
        let layout = device.create_bind_group_layout(&gpu::BindGroupLayoutDescriptor {
            label: Some("film"),
            entries: &[
                gpu::BindGroupLayoutEntry {
                    binding: 0,
                    visibility: gpu::ShaderStages::FRAGMENT,
                    ty: gpu::BindingType::Buffer {
                        ty: gpu::BufferBindingType::Uniform,
                        has_dynamic_offset: false,
                        min_binding_size: None,
                    },
                    count: None,
                },
                float_texture(1),
                float_texture(2),
                float_texture(3),
                gpu::BindGroupLayoutEntry {
                    binding: 4,
                    visibility: gpu::ShaderStages::FRAGMENT,
                    ty: gpu::BindingType::Sampler(gpu::SamplerBindingType::Filtering),
                    count: None,
                },
            ],
        });
        let pipeline_layout = device.create_pipeline_layout(&gpu::PipelineLayoutDescriptor {
            label: Some("film"),
            bind_group_layouts: &[Some(&layout)],
            ..Default::default()
        });
        let pipeline = |entry: &str| {
            device.create_render_pipeline(&gpu::RenderPipelineDescriptor {
                label: Some("film"),
                layout: Some(&pipeline_layout),
                vertex: gpu::VertexState {
                    module: &shader,
                    entry_point: Some("vs_main"),
                    buffers: &[],
                    compilation_options: Default::default(),
                },
                fragment: Some(gpu::FragmentState {
                    module: &shader,
                    entry_point: Some(entry),
                    compilation_options: Default::default(),
                    targets: &[Some(FORMAT.into())],
                }),
                primitive: gpu::PrimitiveState::default(),
                depth_stencil: None,
                multisample: gpu::MultisampleState::default(),
                multiview_mask: None,
                cache: None,
            })
        };
        // One texel of nothing: a binding is never empty, and a draw that
        // reads none of them is not told to.
        let none = device.create_texture(&gpu::TextureDescriptor {
            label: Some("film none"),
            size: gpu::Extent3d {
                width: 1,
                height: 1,
                depth_or_array_layers: 1,
            },
            mip_level_count: 1,
            sample_count: 1,
            dimension: gpu::TextureDimension::D2,
            format: FORMAT,
            usage: gpu::TextureUsages::RENDER_ATTACHMENT
                | gpu::TextureUsages::TEXTURE_BINDING
                | gpu::TextureUsages::COPY_DST,
            view_formats: &[],
        });
        queue.write_texture(
            gpu::TexelCopyTextureInfo {
                texture: &none,
                mip_level: 0,
                origin: gpu::Origin3d::ZERO,
                aspect: gpu::TextureAspect::All,
            },
            &[0u8; 8],
            gpu::TexelCopyBufferLayout {
                offset: 0,
                bytes_per_row: Some(8),
                rows_per_image: Some(1),
            },
            gpu::Extent3d {
                width: 1,
                height: 1,
                depth_or_array_layers: 1,
            },
        );
        Self {
            seed_pipeline: pipeline("fs_seed"),
            across_pipeline: pipeline("fs_blur_across"),
            down_pipeline: pipeline("fs_blur_down"),
            layout,
            sampler: sampler.clone(),
            held: None,
            none,
            draws: 0,
            #[cfg(test)]
            allocs: std::sync::atomic::AtomicU64::new(0),
        }
    }

    /// The half-resolution origin and size of the plane held, for the
    /// composite's sampling: nothing when no glow acts.
    pub(super) fn region(&self) -> [f32; 4] {
        match &self.held {
            Some(h) => [
                h.region.0 as f32,
                h.region.1 as f32,
                h.region.2 as f32,
                h.region.3 as f32,
            ],
            None => [0.0; 4],
        }
    }

    /// The planes the composite samples: the halation's glow and the
    /// diffusion's, a texel of nothing while one does not act.
    pub(super) fn bindings(&self) -> (&gpu::Texture, &gpu::Texture) {
        match &self.held {
            Some(h) => (&h.planes[HALATION], &h.planes[SEED]),
            None => (&self.none, &self.none),
        }
    }

    /// Let go of the glow planes: the film is neutral (or pointwise
    /// only), and nothing is kept for it.
    pub(super) fn release(&mut self) {
        self.held = None;
    }

    /// The bytes the held planes take, for the viewport's memory report.
    pub(super) fn memory(&self) -> u64 {
        match &self.held {
            Some(h) => h
                .planes
                .iter()
                .map(|t| t.width() as u64 * t.height() as u64 * 8)
                .sum(),
            None => 0,
        }
    }

    /// How many times the glow has drawn, for the tests.
    pub fn draws(&self) -> u64 {
        self.draws
    }

    /// How many glow plane sets were made, for the tests.
    #[cfg(test)]
    pub fn allocations(&self) -> u64 {
        self.allocs.load(std::sync::atomic::Ordering::Relaxed)
    }

    /// The half-resolution samples the composite at `region` can read,
    /// clamped at the picture's edge: the lowest sample a bilinear read
    /// at the region's first pixel takes, and one past its highest.
    fn samples_of(
        region: (u32, u32, u32, u32),
        image: (u32, u32),
    ) -> (u32, u32, u32, u32) {
        let gw = (image.0 + 1) / 2;
        let gh = (image.1 + 1) / 2;
        if region.2 == 0 || region.3 == 0 {
            return (0, 0, 0, 0);
        }
        let x0 = region.0.saturating_sub(1) / 2;
        let y0 = region.1.saturating_sub(1) / 2;
        let x1 = ((region.0 + region.2) / 2 + 1).min(gw);
        let y1 = ((region.1 + region.3) / 2 + 1).min(gh);
        (x0, y0, x1.saturating_sub(x0), y1.saturating_sub(y0))
    }

    /// The planes to draw into, `w` by `h` at least: the held ones when
    /// they are large enough (their content is redrawn whole), else a new
    /// set at the size asked.
    fn planes(&mut self, device: &gpu::Device, w: u32, h: u32) -> [gpu::Texture; PLANES] {
        if let Some(held) = &self.held
            && held.planes.iter().all(|t| t.width() >= w && t.height() >= h)
        {
            return held.planes.clone();
        }
        #[cfg(test)]
        self.allocs
            .fetch_add(1, std::sync::atomic::Ordering::Relaxed);
        std::array::from_fn(|i| {
            device.create_texture(&gpu::TextureDescriptor {
                label: Some(match i {
                    SEED => "film seed",
                    ACROSS_TIGHT => "film across tight",
                    ACROSS_WIDE => "film across wide",
                    _ => "film halation",
                }),
                size: gpu::Extent3d {
                    width: w,
                    height: h,
                    depth_or_array_layers: 1,
                },
                mip_level_count: 1,
                sample_count: 1,
                dimension: gpu::TextureDimension::D2,
                format: FORMAT,
                usage: gpu::TextureUsages::RENDER_ATTACHMENT
                    | gpu::TextureUsages::TEXTURE_BINDING,
                view_formats: &[],
            })
        })
    }

    /// Draw the glow for `film` over `region` (source pixels) unless the
    /// planes held already cover it: the same source, plan and develop
    /// generation, and a region inside the held one.
    #[allow(clippy::too_many_arguments)]
    pub(super) fn sync(
        &mut self,
        device: &gpu::Device,
        queue: &gpu::Queue,
        source: &gpu::Texture,
        image: (u32, u32),
        reduce: u32,
        film: FilmPlan,
        develop_gen: u64,
        region: (u32, u32, u32, u32),
    ) {
        if !film.spatial() || image.0 < 8 || image.1 < 8 {
            self.release();
            return;
        }
        let (w, h) = image;
        let x = region.0.min(w);
        let y = region.1.min(h);
        let region = (x, y, region.2.min(w - x), region.3.min(h - y));
        let want = Self::samples_of(region, image);
        if want.2 == 0 || want.3 == 0 {
            self.release();
            return;
        }
        let key = (w, h, film, develop_gen);
        if let Some(held) = &self.held
            && held.key == key
            && want.0 >= held.region.0
            && want.1 >= held.region.1
            && want.0 + want.2 <= held.region.0 + held.region.2
            && want.1 + want.3 <= held.region.1 + held.region.3
        {
            return;
        }
        let planes = self.planes(device, want.2, want.3);
        let short = w.min(h) as f32;
        let (tight, wide) = FilmPlan::glow_radius(short, film.radius);
        let (dtight, dwide) = FilmPlan::glow_radius(short, film.diffusion_radius);
        let base = FilmParams {
            region: [want.0 as f32, want.1 as f32, want.2 as f32, want.3 as f32],
            image: [w as f32, h as f32, (w + 1) as f32 / 2.0, (h + 1) as f32 / 2.0],
            halo: [film.threshold, tight as f32, wide as f32, film.core],
            diff: [
                film.diffusion_threshold,
                dtight as f32,
                dwide as f32,
                film.diffusion_rolloff,
            ],
            tint: [film.tint[0], film.tint[1], film.tint[2], 0.0],
            extra: [
                if film.diffusion_reuse_halation && film.amount > 0.005 {
                    1.0
                } else {
                    0.0
                },
                film.threshold,
                reduce as f32,
                0.0,
            ],
        };
        let mut encoder = device.create_command_encoder(&gpu::CommandEncoderDescriptor {
            label: Some("film"),
        });
        let draw = |encoder: &mut gpu::CommandEncoder,
                    params: FilmParams,
                    pipeline: &gpu::RenderPipeline,
                    into: &gpu::Texture,
                    tex0: &gpu::Texture,
                    tex1: &gpu::Texture,
                    tex2: &gpu::Texture| {
            let buffer = device.create_buffer(&gpu::BufferDescriptor {
                label: Some("film params"),
                size: std::mem::size_of::<FilmParams>() as u64,
                usage: gpu::BufferUsages::UNIFORM | gpu::BufferUsages::COPY_DST,
                mapped_at_creation: false,
            });
            queue.write_buffer(&buffer, 0, bytemuck::bytes_of(&params));
            let view = |t: &gpu::Texture| t.create_view(&Default::default());
            let bind_group = device.create_bind_group(&gpu::BindGroupDescriptor {
                label: Some("film"),
                layout: &self.layout,
                entries: &[
                    gpu::BindGroupEntry {
                        binding: 0,
                        resource: buffer.as_entire_binding(),
                    },
                    gpu::BindGroupEntry {
                        binding: 1,
                        resource: gpu::BindingResource::TextureView(&view(tex0)),
                    },
                    gpu::BindGroupEntry {
                        binding: 2,
                        resource: gpu::BindingResource::TextureView(&view(tex1)),
                    },
                    gpu::BindGroupEntry {
                        binding: 3,
                        resource: gpu::BindingResource::TextureView(&view(tex2)),
                    },
                    gpu::BindGroupEntry {
                        binding: 4,
                        resource: gpu::BindingResource::Sampler(&self.sampler),
                    },
                ],
            });
            let target = into.create_view(&Default::default());
            let mut pass = encoder.begin_render_pass(&gpu::RenderPassDescriptor {
                label: Some("film"),
                color_attachments: &[Some(gpu::RenderPassColorAttachment {
                    view: &target,
                    resolve_target: None,
                    ops: gpu::Operations {
                        load: gpu::LoadOp::Clear(gpu::Color::BLACK),
                        store: gpu::StoreOp::Store,
                    },
                    depth_slice: None,
                })],
                ..Default::default()
            });
            pass.set_pipeline(pipeline);
            pass.set_bind_group(0, &bind_group, &[]);
            pass.draw(0..3, 0..1);
        };
        let none = &self.none;
        let seed = &planes[SEED];
        let across_tight = &planes[ACROSS_TIGHT];
        let across_wide = &planes[ACROSS_WIDE];
        if film.amount > 0.005 {
            // Seed, both scales across, then down with the core and tint.
            draw(
                &mut encoder,
                FilmParams {
                    tint: [base.tint[0], base.tint[1], base.tint[2], 0.0],
                    ..base
                },
                &self.seed_pipeline,
                seed,
                source,
                none,
                none,
            );
            draw(
                &mut encoder,
                FilmParams { halo: [base.halo[0], base.halo[1], 0.0, 0.0], tint: [0.0; 4], ..base },
                &self.across_pipeline,
                across_tight,
                seed,
                none,
                none,
            );
            draw(
                &mut encoder,
                FilmParams { halo: [base.halo[0], base.halo[2], 0.0, 0.0], tint: [0.0; 4], ..base },
                &self.across_pipeline,
                across_wide,
                seed,
                none,
                none,
            );
            draw(
                &mut encoder,
                FilmParams { tint: [base.tint[0], base.tint[1], base.tint[2], 3.0], ..base },
                &self.down_pipeline,
                &planes[HALATION],
                across_tight,
                across_wide,
                seed,
            );
        }
        if film.diffusion_amount > 0.005 {
            // Its seed, the two scales across, then down rolled off. The
            // result takes the seed's plane: its blurs have read it.
            let diffusion = FilmParams {
                halo: [base.halo[0], base.diff[1], base.diff[2], 0.0],
                tint: [0.0, 0.0, 0.0, 1.0],
                ..base
            };
            draw(
                &mut encoder,
                diffusion,
                &self.seed_pipeline,
                seed,
                source,
                none,
                none,
            );
            draw(
                &mut encoder,
                FilmParams { tint: [0.0; 4], ..diffusion },
                &self.across_pipeline,
                across_tight,
                seed,
                none,
                none,
            );
            draw(
                &mut encoder,
                FilmParams { halo: [base.halo[0], base.diff[2], 0.0, 0.0], tint: [0.0; 4], ..diffusion },
                &self.across_pipeline,
                across_wide,
                seed,
                none,
                none,
            );
            draw(
                &mut encoder,
                FilmParams { tint: [0.0, 0.0, 0.0, 4.0], ..diffusion },
                &self.down_pipeline,
                seed,
                across_tight,
                across_wide,
                none,
            );
        }
        self.draws += 1;
        queue.submit(Some(encoder.finish()));
        self.held = Some(Held {
            key,
            region: want,
            planes,
        });
    }
}

impl Renderer {
    /// Bring the film glow up for `v` over `region` (source pixels; none
    /// for the whole source), or let it go when the film is neutral: the
    /// draws that composite the film call this first.
    pub(super) fn sync_film(
        &mut self,
        v: &View,
        region: Option<(u32, u32, u32, u32)>,
    ) {
        let (w, h) = self.full;
        if v.source_turn != 0 {
            // The glow is in the source's own space; a texture standing
            // turned behind it is not there yet, and `fs_main` waits for it.
            self.film.release();
            return;
        }
        let Some(source) = self.source.as_ref().filter(|_| !self.encoded) else {
            self.film.release();
            return;
        };
        let reduce = self.factor_of(source, self.full);
        let region = region.unwrap_or((0, 0, w, h));
        self.film.sync(
            &self.device,
            &self.queue,
            source,
            (w, h),
            reduce,
            v.film,
            self.develop_gen,
            region,
        );
    }

    /// The bytes the film stage holds, for the viewport's memory report.
    pub fn film_memory(&self) -> u64 {
        self.film.memory()
    }

    /// How many times the film glow has drawn, for the tests.
    pub fn film_draws(&self) -> u64 {
        self.film.draws()
    }
}

/// The source pixels around a shown one that the film stage's glow reads,
/// derived from its kernel rather than guessed.
///
/// The tent is the box applied twice each way, so its support is `2r`
/// half-resolution samples an axis, with `r` the tight or the wide radius
/// (`FilmPlan::glow_radius`); the composite adds one sample for its
/// bilinear tap. A sample stands for a 2x2 block of source pixels, so those
/// samples span `2 * (2r + 1)` source pixels, and the half-resolution grid
/// can put a block's edge two pixels past the pixel's own.
pub(super) fn film_reach(short: u32, film: FilmPlan) -> u32 {
    if !film.spatial() {
        return 0;
    }
    let widest = |radius: f32| {
        let (tight, wide) = FilmPlan::glow_radius(short as f32, radius);
        tight.max(wide) as u32
    };
    let r = widest(film.radius).max(widest(film.diffusion_radius));
    2 * (2 * r + 1) + 2
}

#[cfg(test)]
mod reach_tests {
    use super::*;

    /// The reach is the kernel's support, converted to source pixels: the
    /// tent is `2r` half-resolution samples an axis, the bilinear tap one
    /// more, a sample two source pixels, and the grid alignment two.
    #[test]
    fn the_reach_is_the_kernels_converted_and_aligned() {
        let film = FilmPlan {
            amount: 0.5,
            radius: 0.5,
            diffusion_amount: 0.5,
            diffusion_radius: 0.5,
            ..FilmPlan::NEUTRAL
        };
        // A 240 px short edge: tight 1, wide 3, so 2 * (2 * 3 + 1) + 2.
        assert_eq!(film_reach(240, film), 16);
        // A 4000 px short edge: tight 8, wide 24.
        assert_eq!(film_reach(4000, film), 100);
        // The tight radius alone at a small edge is held to one, wide three.
        let tight_only = FilmPlan {
            amount: 0.5,
            radius: 0.0,
            ..FilmPlan::NEUTRAL
        };
        assert_eq!(film_reach(240, tight_only), 16);
        // The wide one is what the reach follows, and each effect's own
        // radius counts.
        let wide = FilmPlan {
            amount: 0.5,
            radius: 1.0,
            ..FilmPlan::NEUTRAL
        };
        assert!(film_reach(4000, wide) >= film_reach(4000, tight_only));
        let diffusion = FilmPlan {
            diffusion_amount: 0.5,
            diffusion_radius: 1.0,
            ..FilmPlan::NEUTRAL
        };
        assert_eq!(film_reach(4000, diffusion), film_reach(4000, wide));
        // Neutral reads nothing.
        assert_eq!(film_reach(4000, FilmPlan::NEUTRAL), 0);
    }
}

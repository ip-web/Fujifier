// The film glow's passes, between the viewport's draws (`viewport.wgsl`
// composites them): the highlight mask at half of each side, the box blur
// applied twice an axis, and the mix that makes each effect's plane.
// `greycard_render::finish::film_glow` is the reference: the same 2x2
// admitted mean, the same smoothstep mask, the same tight and wide blurs
// at 0.6 and 0.4, the core's take-back and the tint for the halation, the
// roll-off above the threshold for the diffusion.
//
// The blur is the CPU's exactly, edge included: a box pass, run twice an
// axis, each pass clamping at the plane's edge. Two boxes summed directly
// as one tent agree with that in the interior but not at the boundary,
// where the CPU's second box reads the first's clamped output. The
// halation's core is recomputed from the source in the mix, as the CPU
// recomputes its seed there.
//
// A sample of the half-resolution plane is the 2x2 block of source pixels
// [2i, 2i+1] x [2j, 2j+1], the last row and column repeated: the plane's
// grid is the full frame's, never the region's, so a region drawn at
// another offset holds the same values where the two overlap.

const LUMA: vec3<f32> = vec3<f32>(0.2627, 0.6780, 0.0593);
const SAMPLE_LIMIT: f32 = 65504.0;

struct FilmParams {
    // The half-resolution origin and size of the region drawn.
    region: vec4<f32>,
    // The source's own size, and the full half-resolution size.
    image: vec4<f32>,
    // Halation: threshold, box radius, nothing, core.
    halo: vec4<f32>,
    // Diffusion: threshold, box radius, nothing, roll-off.
    diff: vec4<f32>,
    // The halation tint in rgb; in w the draw: 0 the halation seed,
    // 1 the diffusion seed, 2 a box across, 3 a box down, 4 the halation
    // mix, 5 the diffusion mix.
    tint: vec4<f32>,
    // In x whether the diffusion reuses the halation mask, in y the
    // halation's threshold (for that mask), in z the factor the source
    // texture is reduced by, in w nothing.
    extra: vec4<f32>,
};

@group(0) @binding(0) var<uniform> f: FilmParams;
// The source (the seed and the mix), or a glow plane (the boxes).
@group(0) @binding(1) var tex0: texture_2d<f32>;
// The wide scale's plane, in the mix.
@group(0) @binding(2) var tex1: texture_2d<f32>;
// The source again, for the halation's core.
@group(0) @binding(3) var tex2: texture_2d<f32>;
@group(0) @binding(4) var samp: sampler;

@vertex
fn vs_main(@builtin(vertex_index) i: u32) -> @builtin(position) vec4<f32> {
    let x = f32(i32(i & 1u) * 4 - 1);
    let y = f32(i32(i >> 1u) * 4 - 1);
    return vec4<f32>(x, y, 0.0, 1.0);
}

fn admit(v: f32) -> f32 {
    if v != v {
        return 0.0;
    }
    return clamp(v, -SAMPLE_LIMIT, SAMPLE_LIMIT);
}

fn smoothstep01(e0: f32, e1: f32, x: f32) -> f32 {
    let t = clamp((x - e0) / (e1 - e0), 0.0, 1.0);
    return t * t * (3.0 - 2.0 * t);
}

// The source at a pixel, as the viewport reads it: through the reduction
// the texture stands at, the sampler's bilinear at the pixel's center.
// The turn is the identity here: a turned source is drawn before its
// develop lands, and the film waits for it (`fs_main`).
fn source_at(x: i32, y: i32) -> vec3<f32> {
    let size = vec2<i32>(textureDimensions(tex0));
    let limit = size - vec2<i32>(1, 1);
    let at = vec2<f32>(clamp(vec2<i32>(x, y), vec2<i32>(0), limit)) + vec2<f32>(0.5);
    let k = f.extra.z;
    let t = select(at, at / k, k > 1.5);
    let c = textureSampleLevel(tex0, samp, t / vec2<f32>(size), 0.0).rgb;
    return vec3<f32>(admit(c.r), admit(c.g), admit(c.b));
}

// The admitted 2x2 mean under a sample, clamped at the picture's edge, as
// `block_mean`.
fn block_mean(d: vec2<i32>) -> vec3<f32> {
    let w = i32(f.image.x);
    let h = i32(f.image.y);
    let x0 = min(2 * d.x, w - 1);
    let y0 = min(2 * d.y, h - 1);
    let x1 = min(x0 + 1, w - 1);
    let y1 = min(y0 + 1, h - 1);
    let sum = source_at(x0, y0) + source_at(x1, y0) + source_at(x0, y1) + source_at(x1, y1);
    return max(sum * 0.25, vec3<f32>(0.0));
}

// The seeded, masked plane: the halation's color times its mask, or the
// diffusion's non-negative color times its own (or the halation's).
@fragment
fn fs_seed(@builtin(position) pos: vec4<f32>) -> @location(0) vec4<f32> {
    let c = vec2<i32>(floor(pos.xy));
    let sample = c + vec2<i32>(i32(f.region.x), i32(f.region.y));
    let m = block_mean(sample);
    let y = dot(LUMA, m);
    let diffusion = f.tint.w > 0.5;
    var mask: f32;
    if !diffusion {
        mask = smoothstep01(f.halo.x, f.halo.x + 0.25 * f.halo.x + 0.05, y);
    } else if f.extra.x > 0.5 {
        mask = smoothstep01(f.extra.y, f.extra.y + 0.25 * f.extra.y + 0.05, y);
    } else {
        mask = smoothstep01(f.diff.x, f.diff.x + 0.25 * f.diff.x + 0.05, y);
    }
    let seeded = select(m, max(m, vec3<f32>(0.0)), diffusion);
    return vec4<f32>(seeded * mask, 1.0);
}

fn tap(tex: texture_2d<f32>, at: vec2<i32>) -> vec3<f32> {
    let limit = vec2<i32>(textureDimensions(tex)) - vec2<i32>(1, 1);
    return textureLoad(tex, clamp(at, vec2<i32>(0), limit), 0).rgb;
}

// One box pass of radius `halo.y` along one axis, the indices clamped at the
// plane's edge as `box_blur` in `finish.rs` clamps them.
fn box(tex: texture_2d<f32>, c: vec2<i32>, across: bool, r: i32) -> vec3<f32> {
    let span = f32(2 * r + 1);
    var acc = vec3<f32>(0.0);
    for (var i = -r; i <= r; i = i + 1) {
        let off = select(vec2<i32>(0, i), vec2<i32>(i, 0), across);
        acc = acc + tap(tex, c + off);
    }
    return acc / span;
}

@fragment
fn fs_box_across(@builtin(position) pos: vec4<f32>) -> @location(0) vec4<f32> {
    let c = vec2<i32>(floor(pos.xy));
    return vec4<f32>(box(tex0, c, true, i32(f.halo.y + 0.5)), 1.0);
}

@fragment
fn fs_box_down(@builtin(position) pos: vec4<f32>) -> @location(0) vec4<f32> {
    let c = vec2<i32>(floor(pos.xy));
    return vec4<f32>(box(tex0, c, false, i32(f.halo.y + 0.5)), 1.0);
}

// The two scales mixed 0.6/0.4, then the effect's own shaping: the
// halation's core and tint, the diffusion's roll-off. The source is tex0
// (the core recomputes the seed from it), the tight scale tex1 and the
// wide one tex2.
@fragment
fn fs_mix(@builtin(position) pos: vec4<f32>) -> @location(0) vec4<f32> {
    let c = vec2<i32>(floor(pos.xy));
    var g = 0.6 * tap(tex1, c) + 0.4 * tap(tex2, c);
    if f.tint.w > 4.5 {
        let l = dot(LUMA, g);
        let over = max(l - f.diff.x, 0.0);
        g = g * (1.0 - f.diff.w * (over / (over + 0.5)));
    } else {
        // The core, from the seed recomputed as the CPU recomputes it.
        let sample = c + vec2<i32>(i32(f.region.x), i32(f.region.y));
        let m = block_mean(sample);
        let y = dot(LUMA, m);
        let mask = smoothstep01(f.halo.x, f.halo.x + 0.25 * f.halo.x + 0.05, y);
        g = max(g - f.halo.w * mask * m, vec3<f32>(0.0)) * f.tint.rgb;
    }
    return vec4<f32>(g, 1.0);
}

// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright 2024 Fujifier Project / Isidore Paulin
//
// V1.4: the GPU viewport behind ABI 6. A caller hands over the
// CPU-developed picture at the display size (or a 100 % ROI tile), the
// engine's edit names the finish, and the viewport draws it 1:1 into a
// caller-owned BGRA8 buffer (the host bitmap's order; `GcViewportInfo`
// names it). No window handle is involved: the frame is
// read back, so a caller can wrap it in whatever it shows pictures in.
//
// The device is the viewport's own, made once per viewport. Every entry
// point catches a panic, and a device lost comes back as an error, as
// the rest of this ABI does.

use std::ffi::c_char;
use std::panic::{catch_unwind, AssertUnwindSafe};

use greycard_core::image::WorkingImage;
use greycard_gpu::wgpu as gpu;
use greycard_render::finish::{Baseline, Source};
use greycard_render::halves::Halves;
use greycard_viewport::render::{Renderer, View};

use crate::{set_error, GcEngine, GC_ABI_VERSION, GC_ERR_INVALID_ARGUMENT, GC_ERR_IO};

/// `GC_ERR_NOT_IMPLEMENTED`: no adapter, or the shader did not compile.
pub const GC_ERR_VIEWPORT_UNAVAILABLE: i32 = 2;

/// The frame's work did not finish within `GC_VIEWPORT_FRAME_DEADLINE`:
/// the viewport is failed and the host takes the CPU path.
pub const GC_ERR_VIEWPORT_TIMEOUT: i32 = 8;

/// The GPU device was lost while the frame waited: the viewport is
/// failed and the host takes the CPU path.
pub const GC_ERR_VIEWPORT_DEVICE_LOST: i32 = 9;

/// How long a frame's work may take before it is a timeout.
pub const GC_VIEWPORT_FRAME_DEADLINE: std::time::Duration = std::time::Duration::from_secs(10);

/// The largest source an integrated adapter's two-pass plan reports on
/// mobile, in pixels. Measured on the Adreno 730 (S22 Ultra, Vulkan,
/// integrated) at the 24 MP stage: 6000x4000 completes in 2.6 s with
/// the develop tiled; the 10 s frame deadline leaves about 3.8x
/// margin. Desktop adapters, integrated ones included, are not capped:
/// the memory budget and the per-image failure latch cover them.
pub const GC_VIEWPORT_SAFE_INTEGRATED_PIXELS: u64 = 26_000_000;

/// The two-pass source cap for an adapter type, `None` where the plan
/// keeps its limit-free answer (a discrete GPU, or any adapter on a
/// desktop OS).
fn source_cap_for(adapter_type: u32) -> Option<u64> {
    (adapter_type == GC_VIEWPORT_ADAPTER_INTEGRATED
        && cfg!(any(target_os = "android", target_os = "ios")))
        .then_some(GC_VIEWPORT_SAFE_INTEGRATED_PIXELS)
}

/// The device lost callback's message for the last loss, for the
/// viewport's error text.
static LOST_REASON: std::sync::Mutex<Option<String>> = std::sync::Mutex::new(None);

/// A frame failure as a status, for a [`greycard_viewport::lost::WaitError`].
fn frame_failure_status(error: &greycard_viewport::lost::WaitError) -> i32 {
    match error {
        greycard_viewport::lost::WaitError::Timeout => GC_ERR_VIEWPORT_TIMEOUT,
        greycard_viewport::lost::WaitError::Lost(_) => GC_ERR_VIEWPORT_DEVICE_LOST,
        greycard_viewport::lost::WaitError::Other(_) => GC_ERR_IO,
    }
}

/// `GcViewportCapsRequest::flags`: ask for the software adapter, so a
/// test can hold the fallback to what a device without a working GPU
/// says.
pub const GC_VIEWPORT_FORCE_SOFTWARE: u32 = 1;

/// `GcViewportView::flags`: draw past 1:1 as whole picture pixels (the
/// editor's pixel-peeping blocks), so the two-pass view reads exact
/// pixel centers there as the single pass does.
pub const GC_VIEWPORT_VIEW_BLOCKS: u32 = 1;

/// The control groups the viewport draws live while a slider moves.
pub const GC_VIEWPORT_LIVE_EXPOSURE: u32 = 1 << 0;
pub const GC_VIEWPORT_LIVE_TONE: u32 = 1 << 1;
pub const GC_VIEWPORT_LIVE_WHITE_BALANCE: u32 = 1 << 2;
pub const GC_VIEWPORT_LIVE_COLOR: u32 = 1 << 3;
pub const GC_VIEWPORT_LIVE_MIXER: u32 = 1 << 4;
pub const GC_VIEWPORT_LIVE_CURVES: u32 = 1 << 5;
pub const GC_VIEWPORT_LIVE_GRADING: u32 = 1 << 6;
pub const GC_VIEWPORT_LIVE_BW: u32 = 1 << 7;
pub const GC_VIEWPORT_LIVE_VIGNETTE: u32 = 1 << 8;
pub const GC_VIEWPORT_LIVE_GRAIN: u32 = 1 << 9;
pub const GC_VIEWPORT_LIVE_GEOMETRY: u32 = 1 << 10;
pub const GC_VIEWPORT_LIVE_OUTPUT_SHARPEN: u32 = 1 << 11;
/// Color Chrome and FX Blue ride the shader's Fujifilm stage on the
/// encoded LUT output, so a drag draws them live.
pub const GC_VIEWPORT_LIVE_COLOR_CHROME: u32 = 1 << 12;
/// S48 Stage 1: the linear-light film effects have their own stage in pass
/// A (the glow pre-passes and the composite), so a film drag draws live.
pub const GC_VIEWPORT_LIVE_FILM: u32 = 1 << 13;
pub const GC_VIEWPORT_LIVE_CONTROLS: u32 = GC_VIEWPORT_LIVE_EXPOSURE
    | GC_VIEWPORT_LIVE_TONE
    | GC_VIEWPORT_LIVE_WHITE_BALANCE
    | GC_VIEWPORT_LIVE_COLOR
    | GC_VIEWPORT_LIVE_MIXER
    | GC_VIEWPORT_LIVE_CURVES
    | GC_VIEWPORT_LIVE_GRADING
    | GC_VIEWPORT_LIVE_BW
    | GC_VIEWPORT_LIVE_VIGNETTE
    | GC_VIEWPORT_LIVE_GRAIN
    | GC_VIEWPORT_LIVE_GEOMETRY
    | GC_VIEWPORT_LIVE_OUTPUT_SHARPEN
    | GC_VIEWPORT_LIVE_COLOR_CHROME
    | GC_VIEWPORT_LIVE_FILM;

/// The control groups that wait for the CPU: the last cached detail
/// result is frozen during the drag and refreshed on release.
pub const GC_VIEWPORT_FROZEN_TEXTURE: u32 = 1 << 0;
pub const GC_VIEWPORT_FROZEN_CLARITY: u32 = 1 << 1;
pub const GC_VIEWPORT_FROZEN_STRUCTURE: u32 = 1 << 2;
pub const GC_VIEWPORT_FROZEN_DEHAZE: u32 = 1 << 3;
pub const GC_VIEWPORT_FROZEN_DEFRINGE: u32 = 1 << 4;
pub const GC_VIEWPORT_FROZEN_DENOISE: u32 = 1 << 5;
pub const GC_VIEWPORT_FROZEN_HOT_PIXELS: u32 = 1 << 6;
pub const GC_VIEWPORT_FROZEN_CAPTURE_SHARPEN: u32 = 1 << 7;
pub const GC_VIEWPORT_FROZEN_LENS: u32 = 1 << 8;
pub const GC_VIEWPORT_FROZEN_MASKS: u32 = 1 << 9;
pub const GC_VIEWPORT_FROZEN_RETOUCH: u32 = 1 << 10;
/// The ACROS colour filter is part of the develop, not the shader:
/// the drag keeps the last developed source and the release pass
/// refreshes it.
pub const GC_VIEWPORT_FROZEN_ACROS: u32 = 1 << 11;
pub const GC_VIEWPORT_FROZEN_CONTROLS: u32 = GC_VIEWPORT_FROZEN_TEXTURE
    | GC_VIEWPORT_FROZEN_CLARITY
    | GC_VIEWPORT_FROZEN_STRUCTURE
    | GC_VIEWPORT_FROZEN_DEHAZE
    | GC_VIEWPORT_FROZEN_DEFRINGE
    | GC_VIEWPORT_FROZEN_DENOISE
    | GC_VIEWPORT_FROZEN_HOT_PIXELS
    | GC_VIEWPORT_FROZEN_CAPTURE_SHARPEN
    | GC_VIEWPORT_FROZEN_LENS
    | GC_VIEWPORT_FROZEN_MASKS
    | GC_VIEWPORT_FROZEN_RETOUCH
    | GC_VIEWPORT_FROZEN_ACROS;

#[repr(C)]
pub struct GcViewportCapsRequest {
    pub struct_size: u32,
    pub abi_version: u32,
    pub flags: u32,
    pub reserved: u32,
}

#[repr(C)]
pub struct GcViewportCaps {
    pub struct_size: u32,
    pub abi_version: u32,
    /// A device and queue were made.
    pub adapter_present: u32,
    /// The adapter's limits hold the viewport's textures and buffers.
    pub limits_adequate: u32,
    /// `viewport.wgsl` and its passes compiled.
    pub shader_compiled: u32,
    pub reserved: u32,
    pub max_texture_2d: u32,
    pub max_texture_3d: u32,
    pub max_bind_group_bindings: u32,
    pub max_storage_buffers: u32,
    /// The control groups a drag draws live, and the ones that wait for
    /// the CPU (`GC_VIEWPORT_LIVE_*` and `GC_VIEWPORT_FROZEN_*`): the
    /// split the host binds its controls to, not a platform check.
    pub live_controls: u32,
    pub frozen_controls: u32,
    pub adapter_name: [u8; 128],
    pub backend: [u8; 32],
}

/// V2: how a viewport is made. `mode` 0 asks for the best this adapter
/// can do (the plan's two pass, else the single pass), 1 forces the
/// single pass, 2 the two pass (refused with a reason when the adapter
/// cannot hold the intermediate).
#[repr(C)]
pub struct GcViewportCreate {
    pub struct_size: u32,
    pub abi_version: u32,
    pub mode: u32,
    pub reserved: u32,
}

#[repr(C)]
pub struct GcViewportSource {
    pub struct_size: u32,
    pub abi_version: u32,
    pub width: u32,
    pub height: u32,
    /// 0 the display-size picture, 1 a 100 % ROI tile.
    pub role: u32,
    pub reserved: u32,
}

#[repr(C)]
pub struct GcViewportView {
    pub struct_size: u32,
    pub abi_version: u32,
    pub target_width: u32,
    pub target_height: u32,
    /// Target pixels a source pixel; 0 or negative reads as 1.
    pub zoom: f32,
    /// Target pixels of the frame's center.
    pub center_x: f32,
    pub center_y: f32,
    /// `GC_VIEWPORT_VIEW_BLOCKS` draws past 1:1 as whole picture
    /// pixels, as the editor's pixel setting does.
    pub flags: u32,
}

#[repr(C)]
pub struct GcViewportInfo {
    pub struct_size: u32,
    pub abi_version: u32,
    pub required_size: u64,
    pub width: u32,
    pub height: u32,
    pub stride: u32,
    pub format: u32,
}

#[repr(C)]
pub struct GcViewportMemory {
    pub struct_size: u32,
    pub abi_version: u32,
    pub source_bytes: u64,
    pub target_bytes: u64,
    pub lut_bytes: u64,
    pub transfer_bytes: u64,
    /// V2: the two-pass intermediate, 0 for a single-pass viewport.
    pub intermediate_bytes: u64,
    /// The film stage's glow planes held, 0 while the film is neutral.
    pub film_bytes: u64,
    pub total_bytes: u64,
}

/// V2: how a host runs the viewport, in fallback order. The plan
/// answers with one of these before a viewport is created.
pub const GC_VIEWPORT_MODE_CPU: u32 = 0;
pub const GC_VIEWPORT_MODE_SINGLE_PASS: u32 = 1;
pub const GC_VIEWPORT_MODE_TWO_PASS: u32 = 2;

pub const GC_VIEWPORT_BACKEND_UNKNOWN: u32 = 0;
pub const GC_VIEWPORT_BACKEND_VULKAN: u32 = 1;
pub const GC_VIEWPORT_BACKEND_METAL: u32 = 2;
pub const GC_VIEWPORT_BACKEND_DX12: u32 = 3;
pub const GC_VIEWPORT_BACKEND_GL: u32 = 4;
pub const GC_VIEWPORT_BACKEND_BROWSER_WEBGPU: u32 = 5;

pub const GC_VIEWPORT_ADAPTER_OTHER: u32 = 0;
pub const GC_VIEWPORT_ADAPTER_INTEGRATED: u32 = 1;
pub const GC_VIEWPORT_ADAPTER_DISCRETE: u32 = 2;
pub const GC_VIEWPORT_ADAPTER_VIRTUAL: u32 = 3;
pub const GC_VIEWPORT_ADAPTER_CPU: u32 = 4;

/// The two-pass intermediate's format: 0 none, 1 `Rgba16Float`, 2
/// `Rgba32Float`.
pub const GC_VIEWPORT_FORMAT_NONE: u32 = 0;
pub const GC_VIEWPORT_FORMAT_RGBA16FLOAT: u32 = 1;
pub const GC_VIEWPORT_FORMAT_RGBA32FLOAT: u32 = 2;

/// `GcViewportInfo::format`: the byte order of the frame in the caller's
/// buffer. 1 is RGBA8, the order every draw wrote before the BGRA output;
/// 2 is BGRA8, the host bitmap's own order, which `gc_viewport_render`
/// writes (the fragment entries swap the red and blue lanes).
pub const GC_VIEWPORT_PIXEL_FORMAT_RGBA8: u32 = 1;
pub const GC_VIEWPORT_PIXEL_FORMAT_BGRA8: u32 = 2;

/// The adapter a capability query made, without rendering: what the
/// host binds its path choice to. `flags` carries
/// `GC_VIEWPORT_FORCE_SOFTWARE` as the capability request does.
#[repr(C)]
pub struct GcViewportAdapterRequest {
    pub struct_size: u32,
    pub abi_version: u32,
    pub flags: u32,
    pub reserved: u32,
}

#[repr(C)]
pub struct GcViewportAdapterInfo {
    pub struct_size: u32,
    pub abi_version: u32,
    pub adapter_present: u32,
    pub backend: u32,
    pub adapter_type: u32,
    pub reserved: u32,
    pub max_texture_2d: u32,
    pub max_texture_3d: u32,
    pub max_buffer_size: u64,
    pub max_bind_group_bindings: u32,
    pub max_storage_buffers: u32,
    pub max_uniform_binding: u64,
    /// `Rgba32Float` filterable and renderable, `Rgba16Float`
    /// renderable and filterable: what the two-pass intermediate and
    /// the float pipelines depend on.
    pub float32_filterable: u32,
    pub float32_renderable: u32,
    pub float16_renderable: u32,
    pub float16_filterable: u32,
    /// The viewport's own limits: 2D source, 65-node 3D LUT, five
    /// storage buffers, the 16 KiB curve table.
    pub limits_adequate: u32,
    /// `viewport.wgsl` and the pipelines compiled on this adapter.
    pub shader_compiled: u32,
    pub adapter_name: [u8; 128],
}

/// "Can this adapter run the viewport for a `width` × `height` source
/// at `max_edge`, and in which mode?" `max_edge` 0 keeps the source
/// size; otherwise the source is taken at its display size, its long
/// edge at `max_edge`, as the CPU develop hands it over.
#[repr(C)]
pub struct GcViewportPlanRequest {
    pub struct_size: u32,
    pub abi_version: u32,
    pub source_width: u32,
    pub source_height: u32,
    pub max_edge: u32,
    pub flags: u32,
    pub reserved: u32,
}

#[repr(C)]
pub struct GcViewportPlan {
    pub struct_size: u32,
    pub abi_version: u32,
    /// `GC_VIEWPORT_MODE_CPU`, `_SINGLE_PASS` or `_TWO_PASS`.
    pub mode: u32,
    pub reserved: u32,
    pub source_width: u32,
    pub source_height: u32,
    /// The size the CPU develop would hand the viewport.
    pub display_width: u32,
    pub display_height: u32,
    /// `GC_VIEWPORT_FORMAT_*`: the intermediate a two-pass run holds.
    pub intermediate_format: u32,
    pub intermediate_bytes: u64,
    /// Why this mode: empty when the best one was chosen.
    pub reason: [u8; 256],
}

/// What a probe found, held once per adapter kind so a plan query does
/// not compile the shader again.
#[derive(Clone)]
struct Probe {
    name: String,
    backend: u32,
    adapter_type: u32,
    max_texture_2d: u32,
    max_texture_3d: u32,
    max_buffer_size: u64,
    max_bind_group_bindings: u32,
    max_storage_buffers: u32,
    max_uniform_binding: u64,
    float32_filterable: bool,
    float32_renderable: bool,
    float16_renderable: bool,
    float16_filterable: bool,
    shader_compiled: bool,
    shader_error: String,
}

fn backend_code(backend: gpu::Backend) -> u32 {
    match backend {
        gpu::Backend::Vulkan => GC_VIEWPORT_BACKEND_VULKAN,
        gpu::Backend::Metal => GC_VIEWPORT_BACKEND_METAL,
        gpu::Backend::Dx12 => GC_VIEWPORT_BACKEND_DX12,
        gpu::Backend::Gl => GC_VIEWPORT_BACKEND_GL,
        gpu::Backend::BrowserWebGpu => GC_VIEWPORT_BACKEND_BROWSER_WEBGPU,
        _ => GC_VIEWPORT_BACKEND_UNKNOWN,
    }
}

fn adapter_type_code(kind: gpu::DeviceType) -> u32 {
    match kind {
        gpu::DeviceType::IntegratedGpu => GC_VIEWPORT_ADAPTER_INTEGRATED,
        gpu::DeviceType::DiscreteGpu => GC_VIEWPORT_ADAPTER_DISCRETE,
        gpu::DeviceType::VirtualGpu => GC_VIEWPORT_ADAPTER_VIRTUAL,
        gpu::DeviceType::Cpu => GC_VIEWPORT_ADAPTER_CPU,
        gpu::DeviceType::Other => GC_VIEWPORT_ADAPTER_OTHER,
    }
}

fn format_features(adapter: &gpu::Adapter, format: gpu::TextureFormat)
    -> (bool, bool) {
    let features = adapter.get_texture_format_features(format);
    let filterable = features.flags.contains(gpu::TextureFormatFeatureFlags::FILTERABLE);
    let renderable = features.allowed_usages.contains(gpu::TextureUsages::RENDER_ATTACHMENT);
    (filterable, renderable)
}

/// The limits a viewport device is requested with: the WebGPU defaults,
/// lowered where the adapter is below them, but with the adapter's own
/// texture side and buffer size. A full-resolution source is uploaded
/// whole (9504x6336 RGBA16F is 460 MiB, past the 8192 default texture
/// side and the 256 MiB default buffer), and the renderer reduces only
/// what the device it was made on cannot hold. A downlevel adapter keeps
/// its own smaller values: the request never goes above what it reports.
fn viewport_limits(adapter: &gpu::Adapter) -> gpu::Limits {
    let supported = adapter.limits();
    let mut limits = gpu::Limits::default().or_worse_values_from(&supported);
    limits.max_texture_dimension_2d = supported.max_texture_dimension_2d;
    limits.max_buffer_size = supported.max_buffer_size;
    limits
}

/// Whether a driver can compile the viewport shaders at all.
///
/// Android's Adreno LLVM shader compiler (`libllvm-qgl.so`) cannot take
/// the viewport module: the Adreno 730 refuses it (`Validation Error`),
/// and the Adreno 830 (Galaxy Z Fold6, Android 17) kills the process with
/// a SIGSEGV inside `vkCreateGraphicsPipelines`, for the combined single
/// pass (`fs_main`) as well as for the split module alone (`fs_develop`).
/// wgpu's error scopes turn a refusal into an `Err`; nothing catches the
/// crash. On Android an Adreno adapter is therefore never offered the GPU
/// viewport, and the plan answers CPU — the CPU finish draws the preview.
fn driver_can_compile_viewport(name: &str) -> bool {
    !(cfg!(target_os = "android") && name.contains("Adreno"))
}

/// The reason reported when [`driver_can_compile_viewport`] is false.
const VIEWPORT_UNAVAILABLE_REASON: &str =
    "the GPU viewport is unavailable on Android with an Adreno driver: its shader \
     compiler crashes in vkCreateGraphicsPipelines (libllvm-qgl); the CPU finish draws the preview";

/// Initialize an adapter and the renderer's pipelines without drawing:
/// what the path choice and the C# host read before anything is
/// allocated for a picture.
fn probe(force_fallback: bool) -> Result<Probe, String> {
    let instance = greycard_gpu::instance();
    let adapter = pollster::block_on(instance.request_adapter(&gpu::RequestAdapterOptions {
        power_preference: gpu::PowerPreference::HighPerformance,
        force_fallback_adapter: force_fallback,
        ..Default::default()
    }))
    .map_err(|e| format!("no GPU adapter: {e}"))?;
    let info = adapter.get_info();
    let (f32_filterable, f32_renderable) =
        format_features(&adapter, gpu::TextureFormat::Rgba32Float);
    let (f16_filterable, f16_renderable) =
        format_features(&adapter, gpu::TextureFormat::Rgba16Float);
    if !driver_can_compile_viewport(&info.name) {
        // Do not ask the driver to compile anything: the call would take
        // the process down with it (see `driver_can_compile_viewport`).
        let limits = adapter.limits();
        return Ok(Probe {
            name: info.name,
            backend: backend_code(info.backend),
            adapter_type: adapter_type_code(info.device_type),
            max_texture_2d: limits.max_texture_dimension_2d,
            max_texture_3d: limits.max_texture_dimension_3d,
            max_buffer_size: limits.max_buffer_size,
            max_bind_group_bindings: limits.max_bindings_per_bind_group,
            max_storage_buffers: limits.max_storage_buffers_per_shader_stage,
            max_uniform_binding: limits.max_uniform_buffer_binding_size,
            float32_filterable: f32_filterable,
            float32_renderable: f32_renderable,
            float16_renderable: f16_renderable,
            float16_filterable: f16_filterable,
            shader_compiled: false,
            shader_error: VIEWPORT_UNAVAILABLE_REASON.to_string(),
        });
    }

    let (device, queue) = pollster::block_on(adapter.request_device(&gpu::DeviceDescriptor {
        label: Some("fujify viewport probe"),
        required_limits: viewport_limits(&adapter),
        ..Default::default()
    }))
    .map_err(|e| format!("request device: {e:?}"))?;
    // The device's limits are what the viewport's textures and buffers
    // are made under; the adapter's may be wider than the default set.
    let limits = device.limits();
    // The single pass where the driver links it; otherwise the two
    // passes alone. A refused pipeline takes its device with it, so the
    // fallback builds on a fresh one.
    let (shader_compiled, shader_error) = match renderer_of(&device, &queue) {
        Ok(_) => (true, String::new()),
        Err(single) => {
            drop(device);
            let (d2, q2) = pollster::block_on(adapter.request_device(&gpu::DeviceDescriptor {
                label: Some("fujify viewport probe two pass"),
                required_limits: viewport_limits(&adapter),
                ..Default::default()
            }))
            .map_err(|e| format!("request device: {e:?}"))?;
            greycard_viewport::lost::LOST.store(false, std::sync::atomic::Ordering::SeqCst);
            match renderer_of_split(&d2, &q2) {
                Ok(_) => (true, String::new()),
                Err(two) => (false, format!("{single}\n{two}")),
            }
        }
    };
    Ok(Probe {
        name: info.name,
        backend: backend_code(info.backend),
        adapter_type: adapter_type_code(info.device_type),
        max_texture_2d: limits.max_texture_dimension_2d,
        max_texture_3d: limits.max_texture_dimension_3d,
        max_buffer_size: limits.max_buffer_size,
        max_bind_group_bindings: limits.max_bindings_per_bind_group,
        max_storage_buffers: limits.max_storage_buffers_per_shader_stage,
        max_uniform_binding: limits.max_uniform_buffer_binding_size,
        float32_filterable: f32_filterable,
        float32_renderable: f32_renderable,
        float16_renderable: f16_renderable,
        float16_filterable: f16_filterable,
        shader_compiled,
        shader_error,
    })
}

fn probe_cached(force_software: bool) -> Result<Probe, String> {
    use std::sync::OnceLock;
    static DEFAULT: OnceLock<Result<Probe, String>> = OnceLock::new();
    static SOFTWARE: OnceLock<Result<Probe, String>> = OnceLock::new();
    let slot = if force_software { &SOFTWARE } else { &DEFAULT };
    slot.get_or_init(|| probe(force_software)).clone()
}

fn adequate(p: &Probe) -> bool {
    p.max_texture_2d >= 2048
        && p.max_texture_3d >= 65
        && p.max_storage_buffers >= 5
        && p.max_uniform_binding >= 16384
}

/// The display size the CPU develop hands over for a source and a
/// preview edge, as `preview` scales it: the long edge at `max_edge`,
/// 0 keeping the source size.
fn display_size(width: u32, height: u32, max_edge: u32) -> (u32, u32) {
    let long = width.max(height);
    if max_edge == 0 || max_edge >= long {
        return (width.max(1), height.max(1));
    }
    let scale = max_edge as f64 / long as f64;
    (
        ((width as f64 * scale).round() as u32).max(1),
        ((height as f64 * scale).round() as u32).max(1),
    )
}

/// The intermediate a two-pass run can hold on this probe: the
/// 16-bit float target. 32-bit float would need an extra device
/// feature and twice the bytes; where 16-bit float does not render,
/// the single pass stays.
fn intermediate_of(p: &Probe) -> Option<(u32, u64)> {
    if p.float16_renderable && p.float16_filterable {
        Some((GC_VIEWPORT_FORMAT_RGBA16FLOAT, 8))
    } else {
        None
    }
}

/// What a viewport holds: its own device, the renderer with the picture
/// and the tables resident, and the view it last drew.
pub struct GcViewport {
    /// The device and queue live on inside the renderer.
    renderer: Renderer,
    source: Option<(u32, u32)>,
    target: (u32, u32),
    zoom: f32,
    center: (f32, f32),
    blocks: bool,
    /// The Fujifilm table's nodes in the last draw, 0 when it named none.
    lut_nodes: u32,
    /// V2: `GC_VIEWPORT_MODE_SINGLE_PASS` or `GC_VIEWPORT_MODE_TWO_PASS`.
    mode: u32,
    /// The frame that failed, and why: a timed-out or device-lost
    /// viewport hands that status to every later render until it is
    /// destroyed, so the host takes the CPU path with the reason.
    failed: Option<(i32, String)>,
}

fn write_name<const N: usize>(dst: &mut [u8; N], value: &str) {
    let bytes = value.as_bytes();
    let n = bytes.len().min(N - 1);
    dst[..n].copy_from_slice(&bytes[..n]);
    dst[n] = 0;
}

fn device_of(force_fallback: bool) -> Result<(gpu::Device, gpu::Queue, String, String), String> {
    let instance = greycard_gpu::instance();
    let adapter = pollster::block_on(instance.request_adapter(&gpu::RequestAdapterOptions {
        power_preference: gpu::PowerPreference::HighPerformance,
        force_fallback_adapter: force_fallback,
        ..Default::default()
    }))
    .map_err(|e| format!("no GPU adapter: {e:?}"))?;
    let info = adapter.get_info();
    let (device, queue) = pollster::block_on(adapter.request_device(&gpu::DeviceDescriptor {
        label: Some("fujify viewport"),
        required_limits: viewport_limits(&adapter),
        ..Default::default()
    }))
    .map_err(|e| format!("request device: {e:?}"))?;
    // A fresh device: the flag and reason are the last device's, not
    // this one's. The callback then makes a loss this device's own.
    greycard_viewport::lost::LOST.store(false, std::sync::atomic::Ordering::SeqCst);
    if let Ok(mut reason) = LOST_REASON.lock() {
        *reason = None;
    }
    device.set_device_lost_callback(|kind, message| {
        greycard_viewport::lost::LOST.store(true, std::sync::atomic::Ordering::SeqCst);
        if let Ok(mut reason) = LOST_REASON.lock() {
            *reason = Some(format!("{kind:?}: {message}"));
        }
    });
    Ok((device, queue, info.name, format!("{:?}", info.backend)))
}

/// Build the renderer under error scopes, so a shader that will not
/// compile comes back as an error rather than the device's panic.
///
/// The scopes' `Display` is the bare `Validation Error`; `Debug` carries
/// the operation and the labelled resource or pipeline that broke, which
/// is what a device report needs to name the cause.
fn renderer_of(device: &gpu::Device, queue: &gpu::Queue) -> Result<Renderer, String> {
    let validation = device.push_error_scope(gpu::ErrorFilter::Validation);
    let memory = device.push_error_scope(gpu::ErrorFilter::OutOfMemory);
    let internal = device.push_error_scope(gpu::ErrorFilter::Internal);
    let built = catch_unwind(AssertUnwindSafe(|| Renderer::new(device, queue)));
    let caught = [
        pollster::block_on(internal.pop()),
        pollster::block_on(memory.pop()),
        pollster::block_on(validation.pop()),
    ]
    .into_iter()
    .flatten()
    .next();
    match (built, caught) {
        (_, Some(error)) => Err(format!("viewport pipeline: {error:?}")),
        (Err(payload), None) => {
            let text = payload
                .downcast_ref::<&str>()
                .map(|s| (*s).to_string())
                .or_else(|| payload.downcast_ref::<String>().cloned())
                .unwrap_or_else(|| "non-string panic".into());
            Err(format!("viewport pipeline: panicked: {text}"))
        }
        (Ok(renderer), None) => Ok(renderer),
    }
}

/// Build the renderer of the two passes alone, its shader module
/// without the single-pass entry: for drivers whose compiler cannot
/// link the develop and the finish in one stage (Adreno 730's does
/// not), the two passes still build and draw.
fn renderer_of_split(device: &gpu::Device, queue: &gpu::Queue) -> Result<Renderer, String> {
    let validation = device.push_error_scope(gpu::ErrorFilter::Validation);
    let memory = device.push_error_scope(gpu::ErrorFilter::OutOfMemory);
    let internal = device.push_error_scope(gpu::ErrorFilter::Internal);
    let built = catch_unwind(AssertUnwindSafe(|| Renderer::new_split(device, queue)));
    let caught = [
        pollster::block_on(internal.pop()),
        pollster::block_on(memory.pop()),
        pollster::block_on(validation.pop()),
    ]
    .into_iter()
    .flatten()
    .next();
    match (built, caught) {
        (_, Some(error)) => Err(format!("viewport two-pass pipelines: {error:?}")),
        (Err(payload), None) => {
            let text = payload
                .downcast_ref::<&str>()
                .map(|s| (*s).to_string())
                .or_else(|| payload.downcast_ref::<String>().cloned())
                .unwrap_or_else(|| "non-string panic".into());
            Err(format!("viewport two-pass pipelines: panicked: {text}"))
        }
        (Ok(renderer), None) => Ok(renderer),
    }
}

fn view_of(viewport: &GcViewport, engine: &GcEngine) -> View {
    let (edit, fujifilm, base_lift) = crate::preview::current(engine);
    let (sw, sh) = viewport.source.unwrap_or((1, 1));
    let mut view = View::with_look(&edit);
    view.source = Source::Scene(Baseline::of_stops(0.0));
    // Fujify's absolute exposure (its base lift) is the light's
    // exposure, as `preview::build_baked` adds it for the CPU finish.
    view.light.exposure += base_lift;
    // The source is the developed display picture already: no geometry
    // or white balance is applied again, and the display curve is the
    // per-channel one the Fujifilm stage takes the place of.
    view.center = viewport.center;
    view.plane = (sw as f32, sh as f32);
    view.frame_size = (sw as f32, sh as f32);
    view.frame_origin = (0.0, 0.0);
    view.zoom = viewport.zoom;
    // The editor's own picture is the source at its own size: one
    // picture pixel is one frame pixel, and the zoom multiplies from
    // there. (The loupe's smaller copy is the one that sets `pixel`
    // below one.)
    view.pixel = 1.0;
    view.blocks = viewport.blocks;
    view.display_curve = greycard_edit::DisplayCurve::Channels;
    view.fujifilm = crate::preview::fujifilm_finish(engine, fujifilm);
    view
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_viewport_capability(
    request: *const GcViewportCapsRequest,
    out: *mut GcViewportCaps,
    error: *mut c_char,
    error_len: usize,
) -> i32 {
    let result = catch_unwind(AssertUnwindSafe(|| {
        if out.is_null() {
            unsafe { set_error(error, error_len, "out is null") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        let (flags, abi_ok) = if request.is_null() {
            (0u32, true)
        } else {
            let r = unsafe { &*request };
            (r.flags, r.abi_version == GC_ABI_VERSION)
        };
        if !abi_ok {
            unsafe { set_error(error, error_len, "unsupported ABI version") };
            return crate::GC_ERR_ABI;
        }
        let mut caps = GcViewportCaps {
            struct_size: std::mem::size_of::<GcViewportCaps>() as u32,
            abi_version: GC_ABI_VERSION,
            adapter_present: 0,
            limits_adequate: 0,
            shader_compiled: 0,
            reserved: 0,
            max_texture_2d: 0,
            max_texture_3d: 0,
            max_bind_group_bindings: 0,
            max_storage_buffers: 0,
            live_controls: GC_VIEWPORT_LIVE_CONTROLS,
            frozen_controls: GC_VIEWPORT_FROZEN_CONTROLS,
            adapter_name: [0; 128],
            backend: [0; 32],
        };
        write_name(&mut caps.adapter_name, "none");
        match device_of(flags & GC_VIEWPORT_FORCE_SOFTWARE != 0) {
            Ok((device, queue, name, backend)) => {
                let limits = device.limits();
                caps.adapter_present = 1;
                caps.max_texture_2d = limits.max_texture_dimension_2d;
                caps.max_texture_3d = limits.max_texture_dimension_3d;
                caps.max_bind_group_bindings = limits.max_bindings_per_bind_group;
                caps.max_storage_buffers = limits.max_storage_buffers_per_shader_stage;
                caps.limits_adequate = u32::from(
                    limits.max_texture_dimension_2d >= 2048
                        && limits.max_texture_dimension_3d >= 65
                        && limits.max_storage_buffers_per_shader_stage >= 5
                        && limits.max_uniform_buffer_binding_size >= 4096,
                );
                write_name(&mut caps.adapter_name, &name);
                write_name(&mut caps.backend, &backend);
                match driver_can_compile_viewport(&name).then(|| renderer_of(&device, &queue)) {
                    None => unsafe {
                        set_error(error, error_len, VIEWPORT_UNAVAILABLE_REASON)
                    },
                    Some(Ok(_)) => caps.shader_compiled = 1,
                    Some(Err(single)) => {
                        // A compiler that refuses the single-pass stage
                        // (Adreno 730's does) still builds the two
                        // passes: try them on a fresh device, since the
                        // refused pipeline took its own with it.
                        drop(device);
                        let second = device_of(flags & GC_VIEWPORT_FORCE_SOFTWARE != 0);
                        match second {
                            Ok((d2, q2, _, _)) => match renderer_of_split(&d2, &q2) {
                                Ok(_) => caps.shader_compiled = 1,
                                Err(two) => unsafe {
                                    set_error(error, error_len, &format!("{single}\n{two}"))
                                },
                            },
                            Err(e) => unsafe {
                                set_error(error, error_len, &format!("{single}\n{e}"))
                            },
                        }
                    }
                }
            }
            Err(e) => unsafe { set_error(error, error_len, &e) },
        }
        unsafe { *out = caps };
        crate::GC_OK
    }));
    result.unwrap_or_else(|_| {
        unsafe { set_error(error, error_len, "panic in gc_viewport_capability") };
        crate::GC_ERR_PANIC
    })
}

/// V2, ABI 7: make a viewport. `create` names the mode: 0 the best
/// this adapter can do (the plan's two pass when it is supported, else
/// the single pass), 1 the single pass, 2 the two pass. A two-pass
/// request the adapter cannot hold is refused with the reason; 0 never
/// fails for want of the intermediate.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_viewport_create(
    engine: *mut GcEngine,
    create: *const GcViewportCreate,
    out: *mut *mut GcViewport,
    error: *mut c_char,
    error_len: usize,
) -> i32 {
    let result = catch_unwind(AssertUnwindSafe(|| {
        if out.is_null() {
            unsafe { set_error(error, error_len, "out is null") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        let (requested, abi_ok) = if create.is_null() {
            (0u32, true)
        } else {
            let c = unsafe { &*create };
            (c.mode, c.abi_version == GC_ABI_VERSION)
        };
        if !abi_ok {
            unsafe { set_error(error, error_len, "unsupported ABI version") };
            return crate::GC_ERR_ABI;
        }
        if requested > GC_VIEWPORT_MODE_TWO_PASS {
            unsafe { set_error(error, error_len, "unknown viewport mode") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        let _ = engine;
        let (device, queue, name, _backend) = match device_of(false) {
            Ok(d) => d,
            Err(e) => {
                unsafe { set_error(error, error_len, &e) };
                return GC_ERR_VIEWPORT_UNAVAILABLE;
            }
        };
        if !driver_can_compile_viewport(&name) {
            unsafe { set_error(error, error_len, VIEWPORT_UNAVAILABLE_REASON) };
            return GC_ERR_VIEWPORT_UNAVAILABLE;
        }
        // The single pass where the driver links it; otherwise the two
        // passes alone, on a fresh device (a refused pipeline takes its
        // device with it).
        let (renderer, single) = match renderer_of(&device, &queue) {
            Ok(r) => (r, true),
            Err(single) => {
                drop(device);
                let (d2, q2, _, _) = match device_of(false) {
                    Ok(d) => d,
                    Err(e) => {
                        unsafe { set_error(error, error_len, &format!("{single}\n{e}")) };
                        return GC_ERR_VIEWPORT_UNAVAILABLE;
                    }
                };
                match renderer_of_split(&d2, &q2) {
                    Ok(r) => (r, false),
                    Err(two) => {
                        unsafe { set_error(error, error_len, &format!("{single}\n{two}")) };
                        return GC_ERR_VIEWPORT_UNAVAILABLE;
                    }
                }
            }
        };
        let p = match probe_cached(false) {
            Ok(p) => p,
            Err(e) => {
                unsafe { set_error(error, error_len, &e) };
                return GC_ERR_VIEWPORT_UNAVAILABLE;
            }
        };
        let can_split = intermediate_of(&p).is_some();
        let mode = match requested {
            GC_VIEWPORT_MODE_TWO_PASS if !can_split => {
                unsafe {
                    set_error(
                        error,
                        error_len,
                        "the adapter has no renderable, filterable 16-bit float intermediate",
                    )
                };
                return GC_ERR_VIEWPORT_UNAVAILABLE;
            }
            GC_VIEWPORT_MODE_TWO_PASS => GC_VIEWPORT_MODE_TWO_PASS,
            GC_VIEWPORT_MODE_SINGLE_PASS if single => GC_VIEWPORT_MODE_SINGLE_PASS,
            GC_VIEWPORT_MODE_SINGLE_PASS => {
                unsafe {
                    set_error(
                        error,
                        error_len,
                        "the adapter cannot link the single-pass stage; the two passes are available",
                    )
                };
                return GC_ERR_VIEWPORT_UNAVAILABLE;
            }
            _ if can_split => GC_VIEWPORT_MODE_TWO_PASS,
            _ if single => GC_VIEWPORT_MODE_SINGLE_PASS,
            _ => {
                unsafe {
                    set_error(
                        error,
                        error_len,
                        "neither the single pass nor the two passes is available",
                    )
                };
                return GC_ERR_VIEWPORT_UNAVAILABLE;
            }
        };
        let viewport = Box::new(GcViewport {
            renderer,
            source: None,
            target: (1, 1),
            zoom: 1.0,
            center: (0.0, 0.0),
            blocks: false,
            lut_nodes: 0,
            mode,
            failed: None,
        });
        unsafe { *out = Box::into_raw(viewport) };
        crate::GC_OK
    }));
    result.unwrap_or_else(|_| {
        unsafe { set_error(error, error_len, "panic in gc_viewport_create") };
        crate::GC_ERR_PANIC
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_viewport_destroy(viewport: *mut GcViewport) {
    if !viewport.is_null() {
        unsafe { drop(Box::from_raw(viewport)) };
    }
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_viewport_set_source(
    viewport: *mut GcViewport,
    desc: *const GcViewportSource,
    rgb: *const f32,
    len: usize,
    error: *mut c_char,
    error_len: usize,
) -> i32 {
    let result = catch_unwind(AssertUnwindSafe(|| {
        if viewport.is_null() || desc.is_null() || rgb.is_null() {
            unsafe { set_error(error, error_len, "viewport, desc or rgb is null") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        let d = unsafe { &*desc };
        if d.abi_version != GC_ABI_VERSION {
            unsafe { set_error(error, error_len, "unsupported ABI version") };
            return crate::GC_ERR_ABI;
        }
        if d.width == 0 || d.height == 0 {
            unsafe { set_error(error, error_len, "source size must be non-zero") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        let required = d.width as usize * d.height as usize * 3;
        if len < required {
            unsafe { set_error(error, error_len, "source buffer is too small") };
            return crate::GC_ERR_BUFFER_TOO_SMALL;
        }
        let data = unsafe { std::slice::from_raw_parts(rgb, required) }.to_vec();
        // The film diffusion clamps to the picture's peak channel: measured
        // here, on the full-resolution f32 pixels, before they are rounded
        // to the halves the GPU holds (which would understate it).
        let peak = data
            .iter()
            .fold(0.0f32, |peak, v| peak.max(greycard_core::image::admit(*v)));
        let image = match WorkingImage::from_data(d.width as usize, d.height as usize, data) {
            Ok(i) => i,
            Err(e) => {
                unsafe { set_error(error, error_len, &e.to_string()) };
                return GC_ERR_INVALID_ARGUMENT;
            }
        };
        let viewport = unsafe { &mut *viewport };
        viewport
            .renderer
            .upload_with_peak(&Halves::from_image(&image, None), peak);
        viewport.source = Some((d.width, d.height));
        viewport.target = (d.width, d.height);
        viewport.zoom = 1.0;
        viewport.center = (d.width as f32 / 2.0, d.height as f32 / 2.0);
        unsafe { set_error(error, error_len, "") };
        crate::GC_OK
    }));
    result.unwrap_or_else(|_| {
        unsafe { set_error(error, error_len, "panic in gc_viewport_set_source") };
        crate::GC_ERR_PANIC
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_viewport_set_view(
    viewport: *mut GcViewport,
    desc: *const GcViewportView,
    error: *mut c_char,
    error_len: usize,
) -> i32 {
    let result = catch_unwind(AssertUnwindSafe(|| {
        if viewport.is_null() || desc.is_null() {
            unsafe { set_error(error, error_len, "viewport or desc is null") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        let d = unsafe { &*desc };
        if d.abi_version != GC_ABI_VERSION {
            unsafe { set_error(error, error_len, "unsupported ABI version") };
            return crate::GC_ERR_ABI;
        }
        if d.target_width == 0 || d.target_height == 0 {
            unsafe { set_error(error, error_len, "target size must be non-zero") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        let viewport = unsafe { &mut *viewport };
        viewport.target = (d.target_width, d.target_height);
        viewport.zoom = if d.zoom.is_finite() && d.zoom > 0.0 {
            d.zoom
        } else {
            1.0
        };
        viewport.blocks = d.flags & GC_VIEWPORT_VIEW_BLOCKS != 0;
        viewport.center = (
            if d.center_x.is_finite() {
                d.center_x
            } else {
                viewport.source.map_or(0.5, |(w, _)| w as f32 / 2.0)
            },
            if d.center_y.is_finite() {
                d.center_y
            } else {
                viewport.source.map_or(0.5, |(_, h)| h as f32 / 2.0)
            },
        );
        crate::GC_OK
    }));
    result.unwrap_or_else(|_| {
        unsafe { set_error(error, error_len, "panic in gc_viewport_set_view") };
        crate::GC_ERR_PANIC
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_viewport_render(
    viewport: *mut GcViewport,
    engine: *mut GcEngine,
    dst: *mut u8,
    dst_len: usize,
    out_info: *mut GcViewportInfo,
    error: *mut c_char,
    error_len: usize,
) -> i32 {
    let result = catch_unwind(AssertUnwindSafe(|| {
        if viewport.is_null() || engine.is_null() {
            unsafe { set_error(error, error_len, "viewport or engine is null") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        let viewport = unsafe { &mut *viewport };
        if let Some((code, why)) = viewport.failed.clone() {
            unsafe { set_error(error, error_len, &why) };
            return code;
        }
        let Some((sw, sh)) = viewport.source else {
            unsafe { set_error(error, error_len, "no source has been set") };
            return GC_ERR_INVALID_ARGUMENT;
        };
        let (tw, th) = viewport.target;
        let required = tw as u64 * th as u64 * 4;
        // The host bitmap is Bgra8888: the shader writes that order, so
        // no per-frame channel swap runs on the CPU.
        viewport.renderer.set_out_bgra(true);
        let info = GcViewportInfo {
            struct_size: std::mem::size_of::<GcViewportInfo>() as u32,
            abi_version: GC_ABI_VERSION,
            required_size: required,
            width: tw,
            height: th,
            stride: tw * 4,
            format: GC_VIEWPORT_PIXEL_FORMAT_BGRA8,
        };
        if !out_info.is_null() {
            unsafe { *out_info = info };
        }
        if dst.is_null() {
            unsafe { set_error(error, error_len, "destination buffer is null") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        if (dst_len as u64) < required {
            unsafe { set_error(error, error_len, "destination buffer is too small") };
            return crate::GC_ERR_BUFFER_TOO_SMALL;
        }
        let engine = unsafe { &*engine };
        let view = view_of(viewport, engine);
        viewport.lut_nodes = view
            .fujifilm
            .as_ref()
            .map_or(0, |f| f.lut().size as u32);
        let _ = (sw, sh);
        let rendered = if viewport.mode == GC_VIEWPORT_MODE_TWO_PASS {
            match viewport.renderer.render_split(tw, th, &view) {
                Some(r) => Ok(r),
                // A view the split cannot take (a crop, a turn, a mask)
                // draws the single pass, where the adapter has one.
                None if viewport.renderer.has_single_pass() => {
                    Ok(viewport.renderer.render(tw, th, &view))
                }
                None => Err(
                    "this view needs the single pass (a crop, a turn or a mask) \
                     and the adapter cannot link it; the two passes are the only path",
                ),
            }
        } else {
            Ok(viewport.renderer.render(tw, th, &view))
        };
        let (target, _) = match rendered {
            Ok(r) => r,
            Err(why) => {
                unsafe { set_error(error, error_len, why) };
                return GC_ERR_VIEWPORT_UNAVAILABLE;
            }
        };
        // Straight into the caller's buffer: the staging buffer is the
        // renderer's and is reused, and no intermediate image is made.
        let out = unsafe { std::slice::from_raw_parts_mut(dst, required as usize) };
        if let Err(e) = viewport
            .renderer
            .read_back_into_within(&target, out, GC_VIEWPORT_FRAME_DEADLINE)
        {
            let code = frame_failure_status(&e);
            let mut why = format!("viewport frame: {e}");
            if let Ok(reason) = LOST_REASON.lock() {
                if let Some(reason) = reason.as_ref() {
                    why.push_str(&format!(" ({reason})"));
                }
            }
            viewport.failed = Some((code, why.clone()));
            unsafe { set_error(error, error_len, &why) };
            return code;
        }
        crate::GC_OK
    }));
    result.unwrap_or_else(|_| {
        unsafe { set_error(error, error_len, "panic in gc_viewport_render") };
        crate::GC_ERR_PANIC
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_viewport_memory(
    viewport: *mut GcViewport,
    out: *mut GcViewportMemory,
) -> i32 {
    let result = catch_unwind(AssertUnwindSafe(|| {
        if viewport.is_null() || out.is_null() {
            return GC_ERR_INVALID_ARGUMENT;
        }
        // The struct is written whole, so the caller's must hold every
        // field of it: an older, smaller one is refused rather than
        // overrun (the ABI's struct_size contract).
        let caller = unsafe { &*out };
        if (caller.struct_size as usize) < std::mem::size_of::<GcViewportMemory>() {
            return crate::GC_ERR_ABI;
        }
        let viewport = unsafe { &*viewport };
        let source_bytes = viewport
            .source
            .map_or(0, |(w, h)| w as u64 * h as u64 * 8);
        let target_bytes = viewport.target.0 as u64 * viewport.target.1 as u64 * 4;
        let lut_bytes = if viewport.lut_nodes == 0 {
            0
        } else {
            let n = viewport.lut_nodes as u64;
            n * n * n * 16
        };
        let transfer_bytes =
            3 * (greycard_render::fujifilm::TRANSFER_TABLE_SIZE as u64 + 1) * 4;
        let intermediate_bytes = if viewport.mode == GC_VIEWPORT_MODE_TWO_PASS {
            viewport.source.map_or(0, |(w, h)| w as u64 * h as u64 * 8)
        } else {
            0
        };
        let film_bytes = viewport.renderer.film_memory();
        unsafe {
            *out = GcViewportMemory {
                struct_size: std::mem::size_of::<GcViewportMemory>() as u32,
                abi_version: GC_ABI_VERSION,
                source_bytes,
                target_bytes,
                lut_bytes,
                transfer_bytes,
                intermediate_bytes,
                film_bytes,
                total_bytes: source_bytes
                    + target_bytes
                    + lut_bytes
                    + transfer_bytes
                    + intermediate_bytes
                    + film_bytes,
            }
        };
        crate::GC_OK
    }));
    result.unwrap_or(crate::GC_ERR_PANIC)
}

/// V2, ABI 7: initialize an adapter and the viewport's pipelines
/// without drawing, and report what the host needs to choose a path.
/// The software flag asks for the fallback adapter, as the capability
/// query does. An adapter that cannot compile the shader is reported
/// with `shader_compiled = 0` and the compile error, not a crash.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_viewport_adapter_info(
    request: *const GcViewportAdapterRequest,
    out: *mut GcViewportAdapterInfo,
    error: *mut c_char,
    error_len: usize,
) -> i32 {
    let result = catch_unwind(AssertUnwindSafe(|| {
        if out.is_null() {
            unsafe { set_error(error, error_len, "out is null") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        let (flags, abi_ok) = if request.is_null() {
            (0u32, true)
        } else {
            let r = unsafe { &*request };
            (r.flags, r.abi_version == GC_ABI_VERSION)
        };
        if !abi_ok {
            unsafe { set_error(error, error_len, "unsupported ABI version") };
            return crate::GC_ERR_ABI;
        }
        let mut info = GcViewportAdapterInfo {
            struct_size: std::mem::size_of::<GcViewportAdapterInfo>() as u32,
            abi_version: GC_ABI_VERSION,
            adapter_present: 0,
            backend: GC_VIEWPORT_BACKEND_UNKNOWN,
            adapter_type: GC_VIEWPORT_ADAPTER_OTHER,
            reserved: 0,
            max_texture_2d: 0,
            max_texture_3d: 0,
            max_buffer_size: 0,
            max_bind_group_bindings: 0,
            max_storage_buffers: 0,
            max_uniform_binding: 0,
            float32_filterable: 0,
            float32_renderable: 0,
            float16_renderable: 0,
            float16_filterable: 0,
            limits_adequate: 0,
            shader_compiled: 0,
            adapter_name: [0; 128],
        };
        write_name(&mut info.adapter_name, "none");
        match probe_cached(flags & GC_VIEWPORT_FORCE_SOFTWARE != 0) {
            Ok(p) => {
                info.adapter_present = 1;
                info.backend = p.backend;
                info.adapter_type = p.adapter_type;
                info.max_texture_2d = p.max_texture_2d;
                info.max_texture_3d = p.max_texture_3d;
                info.max_buffer_size = p.max_buffer_size;
                info.max_bind_group_bindings = p.max_bind_group_bindings;
                info.max_storage_buffers = p.max_storage_buffers;
                info.max_uniform_binding = p.max_uniform_binding;
                info.float32_filterable = u32::from(p.float32_filterable);
                info.float32_renderable = u32::from(p.float32_renderable);
                info.float16_renderable = u32::from(p.float16_renderable);
                info.float16_filterable = u32::from(p.float16_filterable);
                info.limits_adequate = u32::from(adequate(&p));
                info.shader_compiled = u32::from(p.shader_compiled);
                write_name(&mut info.adapter_name, &p.name);
                if !p.shader_compiled {
                    unsafe { set_error(error, error_len, &p.shader_error) };
                }
            }
            Err(e) => unsafe { set_error(error, error_len, &e) },
        }
        unsafe { *out = info };
        crate::GC_OK
    }));
    result.unwrap_or_else(|_| {
        unsafe { set_error(error, error_len, "panic in gc_viewport_adapter_info") };
        crate::GC_ERR_PANIC
    })
}

/// V2, ABI 7: can this adapter run the viewport for a source of this
/// size at this preview edge, and in which mode? The answer is one of
/// CPU (the existing finish stays), single pass, or two pass, with a
/// reason when the best path is not available. Nothing is rendered and
/// nothing is allocated for a picture; the adapter probe is cached.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn gc_viewport_plan(
    request: *const GcViewportPlanRequest,
    out: *mut GcViewportPlan,
    error: *mut c_char,
    error_len: usize,
) -> i32 {
    let result = catch_unwind(AssertUnwindSafe(|| {
        if request.is_null() || out.is_null() {
            unsafe { set_error(error, error_len, "request or out is null") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        let req = unsafe { &*request };
        if req.abi_version != GC_ABI_VERSION {
            unsafe { set_error(error, error_len, "unsupported ABI version") };
            return crate::GC_ERR_ABI;
        }
        if req.source_width == 0 || req.source_height == 0 {
            unsafe { set_error(error, error_len, "source size must be non-zero") };
            return GC_ERR_INVALID_ARGUMENT;
        }
        let (dw, dh) = display_size(req.source_width, req.source_height, req.max_edge);
        let mut plan = GcViewportPlan {
            struct_size: std::mem::size_of::<GcViewportPlan>() as u32,
            abi_version: GC_ABI_VERSION,
            mode: GC_VIEWPORT_MODE_CPU,
            reserved: 0,
            source_width: req.source_width,
            source_height: req.source_height,
            display_width: dw,
            display_height: dh,
            intermediate_format: GC_VIEWPORT_FORMAT_NONE,
            intermediate_bytes: 0,
            reason: [0; 256],
        };
        let cpu = |plan: &mut GcViewportPlan, reason: &str| {
            plan.mode = GC_VIEWPORT_MODE_CPU;
            plan.intermediate_format = GC_VIEWPORT_FORMAT_NONE;
            plan.intermediate_bytes = 0;
            write_name(&mut plan.reason, reason);
        };
        match probe_cached(req.flags & GC_VIEWPORT_FORCE_SOFTWARE != 0) {
            Err(e) => cpu(&mut plan, &e),
            Ok(p) => {
                if !p.shader_compiled {
                    let reason = if p.shader_error.is_empty() {
                        "the viewport shader did not compile".to_string()
                    } else {
                        p.shader_error.clone()
                    };
                    cpu(&mut plan, &format!("shader not compiled: {reason}"));
                } else if !adequate(&p) {
                    cpu(
                        &mut plan,
                        &format!(
                            "adapter limits are short: 2D {} (need 2048), 3D {} (need 65), \
                             storage buffers {} (need 5), uniform binding {} (need 16384)",
                            p.max_texture_2d,
                            p.max_texture_3d,
                            p.max_storage_buffers,
                            p.max_uniform_binding
                        ),
                    );
                } else if source_cap_for(p.adapter_type).is_some_and(|cap| {
                    req.source_width as u64 * req.source_height as u64 > cap
                }) {
                    cpu(
                        &mut plan,
                        "exceeds the safe GPU source size for this adapter; the CPU path is used",
                    );
                } else if dw > p.max_texture_2d || dh > p.max_texture_2d {
                    cpu(
                        &mut plan,
                        &format!(
                            "the {dw}x{dh} display source is past the adapter's {} 2D texture side",
                            p.max_texture_2d
                        ),
                    );
                } else if dw as u64 * dh as u64 * 4 > p.max_buffer_size {
                    cpu(
                        &mut plan,
                        &format!(
                            "the {dw}x{dh} RGBA8 read back is past the adapter's {} byte buffer",
                            p.max_buffer_size
                        ),
                    );
                } else {
                    match intermediate_of(&p) {
                        Some((format, bytes_per_pixel)) => {
                            plan.mode = GC_VIEWPORT_MODE_TWO_PASS;
                            plan.intermediate_format = format;
                            plan.intermediate_bytes =
                                dw as u64 * dh as u64 * bytes_per_pixel;
                            write_name(&mut plan.reason, "");
                        }
                        None => {
                            plan.mode = GC_VIEWPORT_MODE_SINGLE_PASS;
                            plan.intermediate_format = GC_VIEWPORT_FORMAT_NONE;
                            write_name(
                                &mut plan.reason,
                                "neither 16-bit nor 32-bit float is a renderable, filterable \
                                 intermediate; the single pass stays",
                            );
                        }
                    }
                }
            }
        }
        unsafe { *out = plan };
        crate::GC_OK
    }));
    result.unwrap_or_else(|_| {
        unsafe { set_error(error, error_len, "panic in gc_viewport_plan") };
        crate::GC_ERR_PANIC
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::{gc_abi_version, gc_debug_finish, gc_edit_set_json, gc_engine_create,
        gc_engine_destroy, gc_lut_set, GcDebugImageDesc, GcDebugImageInfo};

    fn error_text(buffer: &[u8]) -> String {
        let len = buffer.iter().position(|b| *b == 0).unwrap_or(buffer.len());
        String::from_utf8_lossy(&buffer[..len]).into_owned()
    }

    fn cube_17() -> String {
        let n = 17usize;
        let max = (n - 1) as f32;
        let mut text = format!("LUT_3D_SIZE {n}\n");
        for b in 0..n {
            for g in 0..n {
                for r in 0..n {
                    let (r, g, b) = (r as f32 / max, g as f32 / max, b as f32 / max);
                    text.push_str(&format!(
                        "{:.6} {:.6} {:.6}\n",
                        0.15 + 0.8 * (0.7 * r + 0.2 * g + 0.1 * b),
                        0.10 + 0.85 * (0.2 * r + 0.6 * g + 0.2 * b),
                        0.05 + 0.9 * (0.1 * r + 0.3 * g + 0.6 * b)
                    ));
                }
            }
        }
        text
    }

    fn scene(w: usize, h: usize) -> Vec<f32> {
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
        // The GPU holds the picture in half floats; the CPU reference
        // is handed the same rounding, so the two implementations are
        // what is compared.
        data.into_iter()
            .map(|v| half::f16::from_f32(v).to_f32())
            .collect()
    }

    fn capabilities(force_software: bool) -> (u32, u32, u32, String) {
        let request = GcViewportCapsRequest {
            struct_size: std::mem::size_of::<GcViewportCapsRequest>() as u32,
            abi_version: GC_ABI_VERSION,
            flags: if force_software { GC_VIEWPORT_FORCE_SOFTWARE } else { 0 },
            reserved: 0,
        };
        let mut caps = GcViewportCaps {
            struct_size: 0,
            abi_version: 0,
            adapter_present: 0,
            limits_adequate: 0,
            shader_compiled: 0,
            reserved: 0,
            max_texture_2d: 0,
            max_texture_3d: 0,
            max_bind_group_bindings: 0,
            max_storage_buffers: 0,
            live_controls: GC_VIEWPORT_LIVE_CONTROLS,
            frozen_controls: GC_VIEWPORT_FROZEN_CONTROLS,
            adapter_name: [0; 128],
            backend: [0; 32],
        };
        let mut error = [0u8; 512];
        let code = unsafe {
            gc_viewport_capability(&request, &mut caps, error.as_mut_ptr().cast(), error.len())
        };
        assert_eq!(code, crate::GC_OK, "capability: {}", error_text(&error));
        assert_eq!(caps.live_controls.count_ones(), 14, "the live controls");
        assert_eq!(caps.frozen_controls.count_ones(), 12, "the frozen controls");
        let end = caps.adapter_name.iter().position(|b| *b == 0).unwrap_or(128);
        let name = String::from_utf8_lossy(&caps.adapter_name[..end]).into_owned();
        (caps.adapter_present, caps.limits_adequate, caps.shader_compiled, name)
    }

    /// The CPU finish on a synthetic picture, with no viewport at all:
    /// the draft path a device without a working GPU keeps.
    fn cpu_finish_still_works() {
        let mut error = [0u8; 512];
        let mut engine: *mut crate::GcEngine = std::ptr::null_mut();
        assert_eq!(
            unsafe {
                gc_engine_create(
                    std::ptr::null(),
                    &mut engine,
                    error.as_mut_ptr().cast(),
                    error.len(),
                )
            },
            crate::GC_OK,
            "{}",
            error_text(&error)
        );
        let (w, h) = (16usize, 12usize);
        let source = scene(w, h);
        let desc = GcDebugImageDesc {
            struct_size: std::mem::size_of::<GcDebugImageDesc>() as u32,
            abi_version: GC_ABI_VERSION,
            width: w as u32,
            height: h as u32,
            roi_x: 0,
            roi_y: 0,
            roi_width: 0,
            roi_height: 0,
            format: 2,
            reserved: 0,
        };
        let mut info = GcDebugImageInfo {
            struct_size: 0,
            abi_version: 0,
            required_size: 0,
            width: 0,
            height: 0,
            stride: 0,
            format: 0,
        };
        let mut cpu = vec![0f32; w * h * 3];
        assert_eq!(
            unsafe {
                gc_debug_finish(
                    engine,
                    &desc,
                    source.as_ptr(),
                    source.len() * std::mem::size_of::<f32>(),
                    cpu.as_mut_ptr(),
                    cpu.len() * std::mem::size_of::<f32>(),
                    &mut info,
                    error.as_mut_ptr().cast(),
                    error.len(),
                )
            },
            crate::GC_OK,
            "CPU finish: {}",
            error_text(&error)
        );
        unsafe { gc_engine_destroy(engine) };
    }

    #[test]
    fn the_abi_and_the_fallback_are_honest() {
        assert_eq!(gc_abi_version(), crate::GC_ABI_VERSION);
        let (present, _adequate, compiled, name) = capabilities(false);
        eprintln!("viewport capability: adapter {present} {name}, shader {compiled}");
        let (sw_present, _sw_adequate, sw_compiled, sw_name) = capabilities(true);
        eprintln!(
            "software adapter: present {sw_present} {sw_name}, shader {sw_compiled}"
        );
        let mut viewport: *mut GcViewport = std::ptr::null_mut();
        let mut error = [0u8; 512];
        let create = GcViewportCreate {
            struct_size: std::mem::size_of::<GcViewportCreate>() as u32,
            abi_version: GC_ABI_VERSION,
            mode: 0,
            reserved: 0,
        };
        let code = unsafe {
            gc_viewport_create(
                std::ptr::null_mut(),
                &create,
                &mut viewport,
                error.as_mut_ptr().cast(),
                error.len(),
            )
        };
        if present == 0 || compiled == 0 {
            assert_eq!(code, GC_ERR_VIEWPORT_UNAVAILABLE, "{}", error_text(&error));
            cpu_finish_still_works();
            eprintln!(
                "SKIPPED: no usable viewport adapter ({}); gc_viewport_create refused \
                 with '{}' and the CPU finish still works",
                if present == 0 { "no adapter" } else { "shader did not compile" },
                error_text(&error)
            );
        } else {
            assert_eq!(code, crate::GC_OK, "{}", error_text(&error));
            if !viewport.is_null() {
                unsafe { gc_viewport_destroy(viewport) };
            }
        }
    }

    fn adapter_info(force_software: bool) -> GcViewportAdapterInfo {
        let request = GcViewportAdapterRequest {
            struct_size: std::mem::size_of::<GcViewportAdapterRequest>() as u32,
            abi_version: GC_ABI_VERSION,
            flags: if force_software { GC_VIEWPORT_FORCE_SOFTWARE } else { 0 },
            reserved: 0,
        };
        let mut info = GcViewportAdapterInfo {
            struct_size: 0,
            abi_version: 0,
            adapter_present: 0,
            backend: GC_VIEWPORT_BACKEND_UNKNOWN,
            adapter_type: GC_VIEWPORT_ADAPTER_OTHER,
            reserved: 0,
            max_texture_2d: 0,
            max_texture_3d: 0,
            max_buffer_size: 0,
            max_bind_group_bindings: 0,
            max_storage_buffers: 0,
            max_uniform_binding: 0,
            float32_filterable: 0,
            float32_renderable: 0,
            float16_renderable: 0,
            float16_filterable: 0,
            limits_adequate: 0,
            shader_compiled: 0,
            adapter_name: [0; 128],
        };
        let mut error = [0u8; 512];
        let code = unsafe {
            gc_viewport_adapter_info(&request, &mut info, error.as_mut_ptr().cast(), error.len())
        };
        assert_eq!(code, crate::GC_OK, "adapter info: {}", error_text(&error));
        assert_eq!(
            info.struct_size,
            std::mem::size_of::<GcViewportAdapterInfo>() as u32
        );
        info
    }

    fn plan(width: u32, height: u32, max_edge: u32, force_software: bool) -> GcViewportPlan {
        let request = GcViewportPlanRequest {
            struct_size: std::mem::size_of::<GcViewportPlanRequest>() as u32,
            abi_version: GC_ABI_VERSION,
            source_width: width,
            source_height: height,
            max_edge,
            flags: if force_software { GC_VIEWPORT_FORCE_SOFTWARE } else { 0 },
            reserved: 0,
        };
        let mut out = GcViewportPlan {
            struct_size: 0,
            abi_version: 0,
            mode: u32::MAX,
            reserved: 0,
            source_width: 0,
            source_height: 0,
            display_width: 0,
            display_height: 0,
            intermediate_format: GC_VIEWPORT_FORMAT_NONE,
            intermediate_bytes: 0,
            reason: [0; 256],
        };
        let mut error = [0u8; 512];
        let code =
            unsafe { gc_viewport_plan(&request, &mut out, error.as_mut_ptr().cast(), error.len()) };
        assert_eq!(code, crate::GC_OK, "plan: {}", error_text(&error));
        assert_eq!(out.abi_version, GC_ABI_VERSION);
        out
    }

    /// The adapter query touches no picture and reports the device the
    /// host will bind to; the software query reports the fallback the
    /// CPU finish answers instead of.
    #[test]
    fn the_adapter_is_reported_before_any_render() {
        assert_eq!(gc_abi_version(), crate::GC_ABI_VERSION);
        let info = adapter_info(false);
        let name = {
            let end = info.adapter_name.iter().position(|b| *b == 0).unwrap_or(128);
            String::from_utf8_lossy(&info.adapter_name[..end]).into_owned()
        };
        eprintln!(
            "adapter: present {} {name}, backend {}, type {}, 2D {} 3D {}, buffer {} B, \
             uniform binding {} B, storage {}, f32 filterable/renderable {}/{}, \
             f16 renderable/filterable {}/{}, limits {}, shader {}",
            info.adapter_present,
            info.backend,
            info.adapter_type,
            info.max_texture_2d,
            info.max_texture_3d,
            info.max_buffer_size,
            info.max_uniform_binding,
            info.max_storage_buffers,
            info.float32_filterable,
            info.float32_renderable,
            info.float16_renderable,
            info.float16_filterable,
            info.limits_adequate,
            info.shader_compiled
        );
        if info.adapter_present == 0 {
            eprintln!("SKIPPED: no GPU adapter; the CPU finish is the viewport");
            return;
        }
        assert_ne!(info.backend, GC_VIEWPORT_BACKEND_UNKNOWN, "backend named");
        assert!(info.max_texture_2d >= 2048);
        assert!(info.max_buffer_size >= 1 << 20);
        // 16-bit float renderability is the two-pass intermediate's
        // premise; the flag must agree with the plan below.
        assert!(info.float16_renderable == 0 || info.float16_filterable == 1);

        let software = adapter_info(true);
        let sw_name = {
            let end = software.adapter_name.iter().position(|b| *b == 0).unwrap_or(128);
            String::from_utf8_lossy(&software.adapter_name[..end]).into_owned()
        };
        eprintln!(
            "software adapter: present {} {sw_name}, type {}, shader {}",
            software.adapter_present, software.adapter_type, software.shader_compiled
        );
        if software.adapter_present == 1 {
            assert_eq!(software.adapter_type, GC_VIEWPORT_ADAPTER_CPU);
        }
    }

    /// The plan is the host's path choice: the largest source at a
    /// preview edge, the full-resolution source, and the software
    /// adapter that must fall back to the CPU finish.
    #[test]
    fn the_plan_chooses_the_path_for_sizes() {
        let info = adapter_info(false);
        let cases = [
            (1029u32, 685u32, 1600u32),
            (6000, 4000, 1600),
            (8192, 5464, 1600),
            (8192, 5464, 0),
            (12000, 8000, 3000),
        ];
        for (w, h, edge) in cases {
            let p = plan(w, h, edge, false);
            let reason = {
                let end = p.reason.iter().position(|b| *b == 0).unwrap_or(256);
                String::from_utf8_lossy(&p.reason[..end]).into_owned()
            };
            let expect_display = display_size(w, h, edge);
            eprintln!(
                "{w}x{h} at edge {edge}: mode {}, display {}x{}, intermediate {} ({} B), {reason}",
                p.mode,
                p.display_width,
                p.display_height,
                p.intermediate_format,
                p.intermediate_bytes
            );
            assert_eq!((p.display_width, p.display_height), expect_display);
            assert!(p.display_width <= w.max(1) && p.display_height <= h.max(1));
            // Mirror gc_viewport_plan's own gates, including the mobile
            // integrated adapter's source cap, so the expected mode follows
            // the host (a desktop GPU has no source cap).
            let source_past_cap = source_cap_for(info.adapter_type)
                .is_some_and(|cap| w as u64 * h as u64 > cap);
            if info.adapter_present == 1
                && info.shader_compiled == 1
                && info.limits_adequate == 1
                && !source_past_cap
                && p.display_width <= info.max_texture_2d
                && p.display_height <= info.max_texture_2d
            {
                assert_eq!(p.mode, GC_VIEWPORT_MODE_TWO_PASS, "{w}x{h} at {edge}");
                assert_ne!(p.intermediate_format, GC_VIEWPORT_FORMAT_NONE);
                assert!(p.intermediate_bytes >= p.display_width as u64 * p.display_height as u64 * 8);
            } else {
                assert_eq!(p.mode, GC_VIEWPORT_MODE_CPU, "{w}x{h} at {edge}");
            }
        }
        let software = plan(1029, 685, 1600, true);
        let reason = {
            let end = software.reason.iter().position(|b| *b == 0).unwrap_or(256);
            String::from_utf8_lossy(&software.reason[..end]).into_owned()
        };
        eprintln!("software plan: mode {}, reason '{reason}'", software.mode);
        let sw = adapter_info(true);
        if sw.adapter_present == 1 && sw.shader_compiled == 1 {
            // A software adapter that can run the shader is allowed a
            // GPU path; WARP does not compile it, which is the common
            // answer.
            assert_ne!(software.mode, GC_VIEWPORT_MODE_CPU);
        } else {
            assert_eq!(software.mode, GC_VIEWPORT_MODE_CPU);
            assert!(!reason.is_empty(), "the CPU fallback names its reason");
        }
    }

    #[test]
    fn a_render_is_the_cpu_finish_to_one_code() {
        let (present, _adequate, compiled, _name) = capabilities(false);
        if present == 0 || compiled == 0 {
            eprintln!("SKIPPED: no usable viewport adapter");
            return;
        }
        let mut error = [0u8; 512];
        let mut engine: *mut crate::GcEngine = std::ptr::null_mut();
        let code = unsafe {
            gc_engine_create(
                std::ptr::null(),
                &mut engine,
                error.as_mut_ptr().cast(),
                error.len(),
            )
        };
        assert_eq!(code, crate::GC_OK, "{}", error_text(&error));
        let cube = cube_17();
        let code = unsafe {
            gc_lut_set(engine, 2, cube.as_ptr(), cube.len(), error.as_mut_ptr().cast(), error.len())
        };
        assert_eq!(code, crate::GC_OK, "LUT: {}", error_text(&error));

        let mut edit = greycard_edit::Edit::default();
        edit.light.exposure = 0.4;
        edit.light.tone.contrast = 1.1;
        edit.light.tone.highlights = -0.4;
        edit.color.saturation = 0.25;
        edit.curves.rgb = vec![[0.0, 0.0], [0.5, 0.54], [1.0, 1.0]];
        edit.vignette.amount = -0.5;
        edit.grain.amount = 0.4;
        edit.output_sharpen.enabled = true;
        edit.output_sharpen.amount = 0.6;
        // The linear-light film stage's three effects, so the shader's pass-A
        // composite and its glow passes are held to the CPU's `film_glow`
        // and `film_pixel` as well.
        edit.film.halation_amount = 0.6;
        edit.film.halation_threshold = 0.3;
        edit.film.halation_radius = 0.5;
        edit.film.halation_core = 0.3;
        edit.film.diffusion_amount = 0.5;
        edit.film.diffusion_threshold = 0.3;
        edit.film.diffusion_radius = 0.5;
        edit.film.diffusion_rolloff = 0.4;
        edit.film.diffusion_mid_lift = 0.2;
        edit.film.wb_amount = 0.5;
        edit.film.wb_shadow = 0.6;
        edit.film.wb_highlight = -0.4;
        let mut json = edit.to_json();
        json.pop();
        json.push_str(
            ",\"fujifilm\":{\"lut_kind\":2,\"strength\":1.0,\"preserve_hue\":true,\
             \"color_chrome\":{\"strength\":0.437,\"fx_blue\":1.0}}}",
        );
        let code = unsafe {
            gc_edit_set_json(
                engine,
                json.as_ptr().cast(),
                json.len(),
                error.as_mut_ptr().cast(),
                error.len(),
            )
        };
        assert_eq!(code, crate::GC_OK, "edit: {}", error_text(&error));

        let (w, h) = (64usize, 48usize);
        let source = scene(w, h);
        let desc = GcDebugImageDesc {
            struct_size: std::mem::size_of::<GcDebugImageDesc>() as u32,
            abi_version: GC_ABI_VERSION,
            width: w as u32,
            height: h as u32,
            roi_x: 0,
            roi_y: 0,
            roi_width: 0,
            roi_height: 0,
            format: 2,
            reserved: 0,
        };
        let mut info = GcDebugImageInfo {
            struct_size: 0,
            abi_version: 0,
            required_size: 0,
            width: 0,
            height: 0,
            stride: 0,
            format: 0,
        };
        let mut cpu = vec![0f32; w * h * 3];
        let code = unsafe {
            gc_debug_finish(
                engine,
                &desc,
                source.as_ptr(),
                source.len() * std::mem::size_of::<f32>(),
                cpu.as_mut_ptr(),
                cpu.len() * std::mem::size_of::<f32>(),
                &mut info,
                error.as_mut_ptr().cast(),
                error.len(),
            )
        };
        assert_eq!(code, crate::GC_OK, "finish: {}", error_text(&error));

        let mut viewport: *mut GcViewport = std::ptr::null_mut();
        let create = GcViewportCreate {
            struct_size: std::mem::size_of::<GcViewportCreate>() as u32,
            abi_version: GC_ABI_VERSION,
            mode: GC_VIEWPORT_MODE_TWO_PASS,
            reserved: 0,
        };
        let code = unsafe {
            gc_viewport_create(
                engine,
                &create,
                &mut viewport,
                error.as_mut_ptr().cast(),
                error.len(),
            )
        };
        assert_eq!(code, crate::GC_OK, "create: {}", error_text(&error));
        let src = GcViewportSource {
            struct_size: std::mem::size_of::<GcViewportSource>() as u32,
            abi_version: GC_ABI_VERSION,
            width: w as u32,
            height: h as u32,
            role: 0,
            reserved: 0,
        };
        let code = unsafe {
            gc_viewport_set_source(
                viewport,
                &src,
                source.as_ptr(),
                source.len(),
                error.as_mut_ptr().cast(),
                error.len(),
            )
        };
        assert_eq!(code, crate::GC_OK, "source: {}", error_text(&error));
        let mut pixels = vec![0u8; w * h * 4];
        let mut out = GcViewportInfo {
            struct_size: 0,
            abi_version: 0,
            required_size: 0,
            width: 0,
            height: 0,
            stride: 0,
            format: 0,
        };
        let code = unsafe {
            gc_viewport_render(
                viewport,
                engine,
                pixels.as_mut_ptr(),
                pixels.len(),
                &mut out,
                error.as_mut_ptr().cast(),
                error.len(),
            )
        };
        assert_eq!(code, crate::GC_OK, "render: {}", error_text(&error));
        assert_eq!(out.required_size, (w * h * 4) as u64);
        assert_eq!(
            out.format, GC_VIEWPORT_PIXEL_FORMAT_BGRA8,
            "the host bitmap's order"
        );

        let mut memory = GcViewportMemory {
            struct_size: std::mem::size_of::<GcViewportMemory>() as u32,
            abi_version: 0,
            source_bytes: 0,
            target_bytes: 0,
            lut_bytes: 0,
            transfer_bytes: 0,
            intermediate_bytes: 0,
            film_bytes: 0,
            total_bytes: 0,
        };
        assert_eq!(unsafe { gc_viewport_memory(viewport, &mut memory) }, crate::GC_OK);
        // A caller's struct from before the film bytes is refused, not
        // written past.
        let mut older = GcViewportMemory {
            struct_size: (std::mem::size_of::<GcViewportMemory>() - 8) as u32,
            ..memory
        };
        assert_eq!(
            unsafe { gc_viewport_memory(viewport, &mut older) },
            crate::GC_ERR_ABI
        );
        eprintln!(
            "viewport memory: source {} B, target {} B, LUT {} B, tables {} B",
            memory.source_bytes, memory.target_bytes, memory.lut_bytes, memory.transfer_bytes
        );
        assert!(memory.lut_bytes > 0);

        let mut max = 0i32;
        let mut sum = 0i64;
        for i in 0..w * h {
            for k in 0..3 {
                let code = (cpu[i * 3 + k].clamp(0.0, 1.0) * 255.0 + 0.5) as u8;
                // The frame is BGRA and the CPU finish RGB: compare the
                // same channel of the picture.
                let d = (pixels[i * 4 + [2, 1, 0][k]] as i32 - code as i32).abs();
                max = max.max(d);
                sum += d as i64;
            }
        }
        eprintln!(
            "viewport against gc_debug_finish: max {max} codes, mean {:.3}",
            sum as f64 / (w * h * 3) as f64
        );
        unsafe {
            gc_viewport_destroy(viewport);
            gc_engine_destroy(engine);
        }
        assert!(max <= 1, "viewport differs from the CPU finish by {max} codes");
    }
}


#[cfg(test)]
mod status_tests {
    use super::*;

    #[test]
    fn the_integrated_source_cap_is_mobile_only() {
        if cfg!(any(target_os = "android", target_os = "ios")) {
            assert_eq!(
                source_cap_for(GC_VIEWPORT_ADAPTER_INTEGRATED),
                Some(GC_VIEWPORT_SAFE_INTEGRATED_PIXELS)
            );
        } else {
            assert_eq!(source_cap_for(GC_VIEWPORT_ADAPTER_INTEGRATED), None);
        }
        assert_eq!(source_cap_for(GC_VIEWPORT_ADAPTER_DISCRETE), None);
        assert_eq!(source_cap_for(GC_VIEWPORT_ADAPTER_CPU), None);
    }

    #[test]
    fn adreno_android_is_not_offered_the_gpu_viewport() {
        assert_eq!(
            driver_can_compile_viewport("Adreno (TM) 830"),
            !cfg!(target_os = "android")
        );
        assert!(driver_can_compile_viewport("Mali-G78"));
    }

    #[test]
    fn frame_failures_map_to_their_statuses() {
        use greycard_viewport::lost::WaitError;
        assert_eq!(
            frame_failure_status(&WaitError::Timeout),
            GC_ERR_VIEWPORT_TIMEOUT
        );
        assert_eq!(
            frame_failure_status(&WaitError::Lost("lost".into())),
            GC_ERR_VIEWPORT_DEVICE_LOST
        );
        assert_eq!(
            frame_failure_status(&WaitError::Other("other".into())),
            crate::GC_ERR_IO
        );
    }
}

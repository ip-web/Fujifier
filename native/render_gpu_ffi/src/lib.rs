/*
 * This file is part of Fujify.
 * Copyright (C) 2024 Isidore Paulin contact@ipweb.dev
 * GPL-3.0-or-later
 */

mod shaders;
mod types;

use std::ffi::c_void;
use std::num::NonZeroIsize;
use std::ptr::NonNull;
use bytemuck::Zeroable;
use raw_window_handle::{
    AndroidNdkWindowHandle, AppKitDisplayHandle, AppKitWindowHandle, RawDisplayHandle,
    RawWindowHandle, UiKitDisplayHandle, UiKitWindowHandle, Win32WindowHandle,
    WindowsDisplayHandle, XlibDisplayHandle, XlibWindowHandle,
};
use types::{BlurUniforms, NativeGpuUniforms};

const HANDLE_HWND: u32 = 1;
const HANDLE_NSVIEW: u32 = 2;
const HANDLE_ANDROID_NATIVE_WINDOW: u32 = 3;
const HANDLE_UIVIEW: u32 = 4;
const HANDLE_XLIB: u32 = 5;

struct GpuImageSlot {
    width: u32,
    height: u32,
    rad_tex: u32,
    rad_clar: u32,
    rad_shp: u32,
    has_data: bool,
    base_tex: wgpu::Texture,
    base_view: wgpu::TextureView,
    detail_tex: wgpu::Texture,
    detail_view: wgpu::TextureView,
    log_buf: wgpu::Buffer,
    h_buf: wgpu::Buffer,
    blur_ubuf: wgpu::Buffer,
    compute_bg: wgpu::BindGroup,
}

pub struct NativeGpuRenderer {
    _instance: wgpu::Instance,
    surface: Option<wgpu::Surface<'static>>,
    surface_config: Option<wgpu::SurfaceConfiguration>,
    device: wgpu::Device,
    queue: wgpu::Queue,
    target_format: wgpu::TextureFormat,

    render_bgl: wgpu::BindGroupLayout,
    render_pipeline: wgpu::RenderPipeline,
    sampler: wgpu::Sampler,

    compute_bgl: wgpu::BindGroupLayout,
    p_log_luma: wgpu::ComputePipeline,
    p_blur_h: wgpu::ComputePipeline,
    p_blur_v: wgpu::ComputePipeline,

    full_slot: GpuImageSlot,
    roi_slot: GpuImageSlot,
    roi_active: bool,

    lut1d_tex: wgpu::Texture,
    lut1d_view: wgpu::TextureView,
    film_lut_tex: wgpu::Texture,
    film_lut_view: wgpu::TextureView,

    full_ubuf: wgpu::Buffer,
    roi_ubuf: wgpu::Buffer,
    full_render_bg: Option<wgpu::BindGroup>,
    roi_render_bg: Option<wgpu::BindGroup>,
    last_full_uniforms: NativeGpuUniforms,
    last_roi_uniforms: NativeGpuUniforms,
}

fn default_backends() -> wgpu::Backends {
    if cfg!(target_os = "windows") {
        wgpu::Backends::DX12
    } else if cfg!(any(target_os = "macos", target_os = "ios")) {
        wgpu::Backends::METAL
    } else {
        wgpu::Backends::VULKAN
    }
}

fn make_raw_handles(
    kind: u32,
    win_ptr: usize,
    disp_ptr: usize,
) -> Option<(RawDisplayHandle, RawWindowHandle)> {
    match kind {
        HANDLE_HWND => {
            let hwnd = NonZeroIsize::new(win_ptr as isize)?;
            let w = Win32WindowHandle::new(hwnd);
            Some((
                RawDisplayHandle::Windows(WindowsDisplayHandle::new()),
                RawWindowHandle::Win32(w),
            ))
        }
        HANDLE_NSVIEW => {
            let ptr = NonNull::new(win_ptr as *mut c_void)?;
            let w = AppKitWindowHandle::new(ptr);
            Some((
                RawDisplayHandle::AppKit(AppKitDisplayHandle::new()),
                RawWindowHandle::AppKit(w),
            ))
        }
        HANDLE_ANDROID_NATIVE_WINDOW => {
            let ptr = NonNull::new(win_ptr as *mut c_void)?;
            let w = AndroidNdkWindowHandle::new(ptr);
            Some((
                RawDisplayHandle::Android(raw_window_handle::AndroidDisplayHandle::new()),
                RawWindowHandle::AndroidNdk(w),
            ))
        }
        HANDLE_UIVIEW => {
            let ptr = NonNull::new(win_ptr as *mut c_void)?;
            let w = UiKitWindowHandle::new(ptr);
            Some((
                RawDisplayHandle::UiKit(UiKitDisplayHandle::new()),
                RawWindowHandle::UiKit(w),
            ))
        }
        HANDLE_XLIB => {
            if win_ptr == 0 {
                return None;
            }
            let disp = NonNull::new(disp_ptr as *mut c_void);
            let mut w = XlibWindowHandle::new(win_ptr as _);
            let _ = &mut w;
            Some((
                RawDisplayHandle::Xlib(XlibDisplayHandle::new(disp, 0)),
                RawWindowHandle::Xlib(w),
            ))
        }
        _ => None,
    }
}

fn create_rgba16f_tex(
    device: &wgpu::Device,
    label: &str,
    w: u32,
    h: u32,
    storage: bool,
) -> (wgpu::Texture, wgpu::TextureView) {
    let mut usage = wgpu::TextureUsages::TEXTURE_BINDING | wgpu::TextureUsages::COPY_DST;
    if storage {
        usage |= wgpu::TextureUsages::STORAGE_BINDING;
    }
    let tex = device.create_texture(&wgpu::TextureDescriptor {
        label: Some(label),
        size: wgpu::Extent3d {
            width: w.max(1),
            height: h.max(1),
            depth_or_array_layers: 1,
        },
        mip_level_count: 1,
        sample_count: 1,
        dimension: wgpu::TextureDimension::D2,
        format: wgpu::TextureFormat::Rgba16Float,
        usage,
        view_formats: &[],
    });
    let view = tex.create_view(&wgpu::TextureViewDescriptor::default());
    (tex, view)
}

fn write_dummy_1x1_rgba16f(queue: &wgpu::Queue, tex: &wgpu::Texture) {
    let one_half: u16 = 0x3C00; // 1.0 in IEEE 754 binary16
    let px: [u16; 4] = [0, 0, 0, one_half];
    queue.write_texture(
        wgpu::TexelCopyTextureInfo {
            texture: tex,
            mip_level: 0,
            origin: wgpu::Origin3d::ZERO,
            aspect: wgpu::TextureAspect::All,
        },
        bytemuck::cast_slice(&px),
        wgpu::TexelCopyBufferLayout {
            offset: 0,
            bytes_per_row: Some(8),
            rows_per_image: Some(1),
        },
        wgpu::Extent3d {
            width: 1,
            height: 1,
            depth_or_array_layers: 1,
        },
    );
}

fn create_slot(
    device: &wgpu::Device,
    queue: &wgpu::Queue,
    compute_bgl: &wgpu::BindGroupLayout,
    w: u32,
    h: u32,
    has_data: bool,
) -> GpuImageSlot {
    let w = w.max(1);
    let h = h.max(1);
    let (base_tex, base_view) = create_rgba16f_tex(device, "base_tex", w, h, false);
    let (detail_tex, detail_view) = create_rgba16f_tex(device, "detail_tex", w, h, true);
    if !has_data {
        write_dummy_1x1_rgba16f(queue, &base_tex);
        write_dummy_1x1_rgba16f(queue, &detail_tex);
    }

    let n = (w as u64 * h as u64).max(1);
    let log_buf = device.create_buffer(&wgpu::BufferDescriptor {
        label: Some("log_buf"),
        size: n * 4,
        usage: wgpu::BufferUsages::STORAGE,
        mapped_at_creation: false,
    });
    let h_buf = device.create_buffer(&wgpu::BufferDescriptor {
        label: Some("h_buf"),
        size: n * 16,
        usage: wgpu::BufferUsages::STORAGE,
        mapped_at_creation: false,
    });
    let blur_ubuf = device.create_buffer(&wgpu::BufferDescriptor {
        label: Some("blur_ubuf"),
        size: std::mem::size_of::<BlurUniforms>() as u64,
        usage: wgpu::BufferUsages::UNIFORM | wgpu::BufferUsages::COPY_DST,
        mapped_at_creation: false,
    });
    let compute_bg = device.create_bind_group(&wgpu::BindGroupDescriptor {
        label: Some("compute_bg"),
        layout: compute_bgl,
        entries: &[
            wgpu::BindGroupEntry {
                binding: 0,
                resource: wgpu::BindingResource::TextureView(&base_view),
            },
            wgpu::BindGroupEntry {
                binding: 1,
                resource: log_buf.as_entire_binding(),
            },
            wgpu::BindGroupEntry {
                binding: 2,
                resource: h_buf.as_entire_binding(),
            },
            wgpu::BindGroupEntry {
                binding: 3,
                resource: wgpu::BindingResource::TextureView(&detail_view),
            },
            wgpu::BindGroupEntry {
                binding: 4,
                resource: blur_ubuf.as_entire_binding(),
            },
        ],
    });

    GpuImageSlot {
        width: w,
        height: h,
        rad_tex: 0,
        rad_clar: 0,
        rad_shp: 0,
        has_data,
        base_tex,
        base_view,
        detail_tex,
        detail_view,
        log_buf,
        h_buf,
        blur_ubuf,
        compute_bg,
    }
}

impl NativeGpuRenderer {
    fn new(
        handle_kind: u32,
        win_ptr: usize,
        disp_ptr: usize,
        width: u32,
        height: u32,
        headless: bool,
    ) -> Option<Self> {
        let backends = default_backends();
        let mut desc = wgpu::InstanceDescriptor::new_without_display_handle();
        desc.backends = backends;
        desc.backend_options.dx12.shader_compiler = wgpu::Dx12Compiler::Fxc;
        let instance = wgpu::Instance::new(desc);

        let surface = if headless {
            None
        } else {
            let (raw_disp, raw_win) = make_raw_handles(handle_kind, win_ptr, disp_ptr)?;
            let target = wgpu::SurfaceTargetUnsafe::RawHandle {
                raw_display_handle: Some(raw_disp),
                raw_window_handle: raw_win,
            };
            unsafe { Some(instance.create_surface_unsafe(target).ok()?) }
        };

        let adapter = pollster::block_on(instance.request_adapter(&wgpu::RequestAdapterOptions {
            power_preference: wgpu::PowerPreference::HighPerformance,
            compatible_surface: surface.as_ref(),
            force_fallback_adapter: false,
            ..Default::default()
        }))
        .ok()?;

        let info = adapter.get_info();
        if !headless && info.device_type == wgpu::DeviceType::Cpu {
            return None;
        }

        let (device, queue) = pollster::block_on(adapter.request_device(&wgpu::DeviceDescriptor {
            label: Some("fujify_render_gpu"),
            required_limits: adapter.limits(),
            ..Default::default()
        }))
        .ok()?;

        let (target_format, surface_config) = if let Some(ref surf) = surface {
            let caps = surf.get_capabilities(&adapter);
            let fmt = caps
                .formats
                .iter()
                .copied()
                .find(|f| {
                    matches!(
                        f,
                        wgpu::TextureFormat::Bgra8Unorm | wgpu::TextureFormat::Rgba8Unorm
                    )
                })
                .unwrap_or_else(|| {
                    caps.formats
                        .first()
                        .copied()
                        .unwrap_or(wgpu::TextureFormat::Bgra8Unorm)
                });
            let present_mode = if caps.present_modes.contains(&wgpu::PresentMode::Mailbox) {
                wgpu::PresentMode::Mailbox
            } else {
                wgpu::PresentMode::Fifo
            };
            let alpha_mode = caps
                .alpha_modes
                .first()
                .copied()
                .unwrap_or(wgpu::CompositeAlphaMode::Opaque);
            let cfg = wgpu::SurfaceConfiguration {
                usage: wgpu::TextureUsages::RENDER_ATTACHMENT,
                format: fmt,
                color_space: wgpu::SurfaceColorSpace::Auto,
                width: width.max(1),
                height: height.max(1),
                present_mode,
                desired_maximum_frame_latency: 1,
                alpha_mode,
                view_formats: vec![],
            };
            surf.configure(&device, &cfg);
            (fmt, Some(cfg))
        } else {
            (wgpu::TextureFormat::Bgra8Unorm, None)
        };

        let compute_mod = device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("compute_detail"),
            source: wgpu::ShaderSource::Wgsl(shaders::COMPUTE_DETAIL_WGSL.into()),
        });
        let preview_mod = device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("preview_shader"),
            source: wgpu::ShaderSource::Wgsl(shaders::PREVIEW_WGSL.into()),
        });

        let compute_bgl = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("compute_bgl"),
            entries: &[
                wgpu::BindGroupLayoutEntry {
                    binding: 0,
                    visibility: wgpu::ShaderStages::COMPUTE,
                    ty: wgpu::BindingType::Texture {
                        sample_type: wgpu::TextureSampleType::Float { filterable: false },
                        view_dimension: wgpu::TextureViewDimension::D2,
                        multisampled: false,
                    },
                    count: None,
                },
                wgpu::BindGroupLayoutEntry {
                    binding: 1,
                    visibility: wgpu::ShaderStages::COMPUTE,
                    ty: wgpu::BindingType::Buffer {
                        ty: wgpu::BufferBindingType::Storage { read_only: false },
                        has_dynamic_offset: false,
                        min_binding_size: None,
                    },
                    count: None,
                },
                wgpu::BindGroupLayoutEntry {
                    binding: 2,
                    visibility: wgpu::ShaderStages::COMPUTE,
                    ty: wgpu::BindingType::Buffer {
                        ty: wgpu::BufferBindingType::Storage { read_only: false },
                        has_dynamic_offset: false,
                        min_binding_size: None,
                    },
                    count: None,
                },
                wgpu::BindGroupLayoutEntry {
                    binding: 3,
                    visibility: wgpu::ShaderStages::COMPUTE,
                    ty: wgpu::BindingType::StorageTexture {
                        access: wgpu::StorageTextureAccess::WriteOnly,
                        format: wgpu::TextureFormat::Rgba16Float,
                        view_dimension: wgpu::TextureViewDimension::D2,
                    },
                    count: None,
                },
                wgpu::BindGroupLayoutEntry {
                    binding: 4,
                    visibility: wgpu::ShaderStages::COMPUTE,
                    ty: wgpu::BindingType::Buffer {
                        ty: wgpu::BufferBindingType::Uniform,
                        has_dynamic_offset: false,
                        min_binding_size: None,
                    },
                    count: None,
                },
            ],
        });

        let compute_pl = device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
            label: Some("compute_pl"),
            bind_group_layouts: &[Some(&compute_bgl)],
            immediate_size: 0,
        });

        let p_log_luma = device.create_compute_pipeline(&wgpu::ComputePipelineDescriptor {
            label: Some("log_luma"),
            layout: Some(&compute_pl),
            module: &compute_mod,
            entry_point: Some("log_luma_main"),
            compilation_options: Default::default(),
            cache: None,
        });
        let p_blur_h = device.create_compute_pipeline(&wgpu::ComputePipelineDescriptor {
            label: Some("blur_h"),
            layout: Some(&compute_pl),
            module: &compute_mod,
            entry_point: Some("blur_h_main"),
            compilation_options: Default::default(),
            cache: None,
        });
        let p_blur_v = device.create_compute_pipeline(&wgpu::ComputePipelineDescriptor {
            label: Some("blur_v"),
            layout: Some(&compute_pl),
            module: &compute_mod,
            entry_point: Some("blur_v_main"),
            compilation_options: Default::default(),
            cache: None,
        });

        let render_bgl = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("render_bgl"),
            entries: &[
                wgpu::BindGroupLayoutEntry {
                    binding: 0,
                    visibility: wgpu::ShaderStages::VERTEX_FRAGMENT,
                    ty: wgpu::BindingType::Buffer {
                        ty: wgpu::BufferBindingType::Uniform,
                        has_dynamic_offset: false,
                        min_binding_size: None,
                    },
                    count: None,
                },
                wgpu::BindGroupLayoutEntry {
                    binding: 1,
                    visibility: wgpu::ShaderStages::FRAGMENT,
                    ty: wgpu::BindingType::Sampler(wgpu::SamplerBindingType::Filtering),
                    count: None,
                },
                wgpu::BindGroupLayoutEntry {
                    binding: 2,
                    visibility: wgpu::ShaderStages::FRAGMENT,
                    ty: wgpu::BindingType::Texture {
                        sample_type: wgpu::TextureSampleType::Float { filterable: true },
                        view_dimension: wgpu::TextureViewDimension::D2,
                        multisampled: false,
                    },
                    count: None,
                },
                wgpu::BindGroupLayoutEntry {
                    binding: 3,
                    visibility: wgpu::ShaderStages::FRAGMENT,
                    ty: wgpu::BindingType::Texture {
                        sample_type: wgpu::TextureSampleType::Float { filterable: true },
                        view_dimension: wgpu::TextureViewDimension::D2,
                        multisampled: false,
                    },
                    count: None,
                },
                wgpu::BindGroupLayoutEntry {
                    binding: 4,
                    visibility: wgpu::ShaderStages::FRAGMENT,
                    ty: wgpu::BindingType::Texture {
                        sample_type: wgpu::TextureSampleType::Float { filterable: true },
                        view_dimension: wgpu::TextureViewDimension::D2,
                        multisampled: false,
                    },
                    count: None,
                },
                wgpu::BindGroupLayoutEntry {
                    binding: 5,
                    visibility: wgpu::ShaderStages::FRAGMENT,
                    ty: wgpu::BindingType::Texture {
                        sample_type: wgpu::TextureSampleType::Float { filterable: true },
                        view_dimension: wgpu::TextureViewDimension::D2,
                        multisampled: false,
                    },
                    count: None,
                },
            ],
        });

        let render_pl = device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
            label: Some("render_pl"),
            bind_group_layouts: &[Some(&render_bgl)],
            immediate_size: 0,
        });

        let render_pipeline = device.create_render_pipeline(&wgpu::RenderPipelineDescriptor {
            label: Some("preview_rp"),
            layout: Some(&render_pl),
            vertex: wgpu::VertexState {
                module: &preview_mod,
                entry_point: Some("vs_main"),
                compilation_options: Default::default(),
                buffers: &[],
            },
            primitive: wgpu::PrimitiveState {
                topology: wgpu::PrimitiveTopology::TriangleList,
                ..Default::default()
            },
            depth_stencil: None,
            multisample: wgpu::MultisampleState::default(),
            fragment: Some(wgpu::FragmentState {
                module: &preview_mod,
                entry_point: Some("fs_main"),
                compilation_options: Default::default(),
                targets: &[Some(wgpu::ColorTargetState {
                    format: target_format,
                    blend: None,
                    write_mask: wgpu::ColorWrites::ALL,
                })],
            }),
            multiview_mask: None,
            cache: None,
        });

        let sampler = device.create_sampler(&wgpu::SamplerDescriptor {
            label: Some("linear_clamp"),
            address_mode_u: wgpu::AddressMode::ClampToEdge,
            address_mode_v: wgpu::AddressMode::ClampToEdge,
            address_mode_w: wgpu::AddressMode::ClampToEdge,
            mag_filter: wgpu::FilterMode::Linear,
            min_filter: wgpu::FilterMode::Linear,
            mipmap_filter: wgpu::MipmapFilterMode::Nearest,
            ..Default::default()
        });

        let full_slot = create_slot(&device, &queue, &compute_bgl, 1, 1, false);
        let roi_slot = create_slot(&device, &queue, &compute_bgl, 1, 1, false);
        let (lut1d_tex, lut1d_view) = create_rgba16f_tex(&device, "lut1d", 1025, 4, false);
        let (film_lut_tex, film_lut_view) = create_rgba16f_tex(&device, "filmlut", 4, 4, false);

        let full_ubuf = device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("full_ubuf"),
            size: std::mem::size_of::<NativeGpuUniforms>() as u64,
            usage: wgpu::BufferUsages::UNIFORM | wgpu::BufferUsages::COPY_DST,
            mapped_at_creation: false,
        });
        let roi_ubuf = device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("roi_ubuf"),
            size: std::mem::size_of::<NativeGpuUniforms>() as u64,
            usage: wgpu::BufferUsages::UNIFORM | wgpu::BufferUsages::COPY_DST,
            mapped_at_creation: false,
        });

        let mut r = Self {
            _instance: instance,
            surface,
            surface_config,
            device,
            queue,
            target_format,
            render_bgl,
            render_pipeline,
            sampler,
            compute_bgl,
            p_log_luma,
            p_blur_h,
            p_blur_v,
            full_slot,
            roi_slot,
            roi_active: false,
            lut1d_tex,
            lut1d_view,
            film_lut_tex,
            film_lut_view,
            full_ubuf,
            roi_ubuf,
            full_render_bg: None,
            roi_render_bg: None,
            last_full_uniforms: NativeGpuUniforms::zeroed(),
            last_roi_uniforms: NativeGpuUniforms::zeroed(),
        };
        r.rebuild_bind_groups();
        Some(r)
    }

    fn rebuild_bind_groups(&mut self) {
        self.full_render_bg = Some(self.device.create_bind_group(&wgpu::BindGroupDescriptor {
            label: Some("full_bg"),
            layout: &self.render_bgl,
            entries: &[
                wgpu::BindGroupEntry {
                    binding: 0,
                    resource: self.full_ubuf.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 1,
                    resource: wgpu::BindingResource::Sampler(&self.sampler),
                },
                wgpu::BindGroupEntry {
                    binding: 2,
                    resource: wgpu::BindingResource::TextureView(&self.full_slot.base_view),
                },
                wgpu::BindGroupEntry {
                    binding: 3,
                    resource: wgpu::BindingResource::TextureView(&self.full_slot.detail_view),
                },
                wgpu::BindGroupEntry {
                    binding: 4,
                    resource: wgpu::BindingResource::TextureView(&self.lut1d_view),
                },
                wgpu::BindGroupEntry {
                    binding: 5,
                    resource: wgpu::BindingResource::TextureView(&self.film_lut_view),
                },
            ],
        }));

        self.roi_render_bg = Some(self.device.create_bind_group(&wgpu::BindGroupDescriptor {
            label: Some("roi_bg"),
            layout: &self.render_bgl,
            entries: &[
                wgpu::BindGroupEntry {
                    binding: 0,
                    resource: self.roi_ubuf.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 1,
                    resource: wgpu::BindingResource::Sampler(&self.sampler),
                },
                wgpu::BindGroupEntry {
                    binding: 2,
                    resource: wgpu::BindingResource::TextureView(&self.roi_slot.base_view),
                },
                wgpu::BindGroupEntry {
                    binding: 3,
                    resource: wgpu::BindingResource::TextureView(&self.roi_slot.detail_view),
                },
                wgpu::BindGroupEntry {
                    binding: 4,
                    resource: wgpu::BindingResource::TextureView(&self.lut1d_view),
                },
                wgpu::BindGroupEntry {
                    binding: 5,
                    resource: wgpu::BindingResource::TextureView(&self.film_lut_view),
                },
            ],
        }));
    }

    fn run_compute_detail(&mut self, is_roi: bool, rad_tex: u32, rad_clar: u32, rad_shp: u32) {
        let slot = if is_roi {
            &mut self.roi_slot
        } else {
            &mut self.full_slot
        };
        if !slot.has_data || (rad_tex == 0 && rad_clar == 0 && rad_shp == 0) {
            slot.rad_tex = rad_tex;
            slot.rad_clar = rad_clar;
            slot.rad_shp = rad_shp;
            return;
        }
        if slot.rad_tex == rad_tex && slot.rad_clar == rad_clar && slot.rad_shp == rad_shp {
            return;
        }
        slot.rad_tex = rad_tex;
        slot.rad_clar = rad_clar;
        slot.rad_shp = rad_shp;

        let bp = BlurUniforms {
            width: slot.width,
            height: slot.height,
            rad_tex: rad_tex as i32,
            rad_clar: rad_clar as i32,
            rad_shp: rad_shp as i32,
            _pad0: 0,
            _pad1: 0,
            _pad2: 0,
        };
        self.queue
            .write_buffer(&slot.blur_ubuf, 0, bytemuck::bytes_of(&bp));

        let mut enc = self
            .device
            .create_command_encoder(&wgpu::CommandEncoderDescriptor {
                label: Some("compute_detail_enc"),
            });
        {
            let mut pass = enc.begin_compute_pass(&wgpu::ComputePassDescriptor {
                label: Some("detail_pass"),
                timestamp_writes: None,
            });
            pass.set_bind_group(0, &slot.compute_bg, &[]);
            pass.set_pipeline(&self.p_log_luma);
            pass.dispatch_workgroups(slot.width.div_ceil(16), slot.height.div_ceil(16), 1);

            pass.set_pipeline(&self.p_blur_h);
            pass.dispatch_workgroups(slot.width.div_ceil(64), slot.height, 1);

            pass.set_pipeline(&self.p_blur_v);
            pass.dispatch_workgroups(slot.width.div_ceil(16), slot.height.div_ceil(16), 1);
        }
        self.queue.submit(Some(enc.finish()));
    }

    fn upload_base(
        &mut self,
        is_roi: bool,
        w: u32,
        h: u32,
        rgba16f: &[u16],
        rad_tex: u32,
        rad_clar: u32,
        rad_shp: u32,
    ) -> bool {
        if w == 0 || h == 0 || rgba16f.len() < (w as usize * h as usize * 4) {
            return false;
        }
        let recreate = {
            let slot = if is_roi { &self.roi_slot } else { &self.full_slot };
            slot.width != w || slot.height != h
        };
        if recreate {
            let new_slot = create_slot(&self.device, &self.queue, &self.compute_bgl, w, h, true);
            if is_roi {
                self.roi_slot = new_slot;
            } else {
                self.full_slot = new_slot;
            }
            self.rebuild_bind_groups();
        } else {
            let slot = if is_roi {
                &mut self.roi_slot
            } else {
                &mut self.full_slot
            };
            slot.has_data = true;
            slot.rad_tex = 0;
            slot.rad_clar = 0;
            slot.rad_shp = 0;
        }

        let target_tex = if is_roi {
            &self.roi_slot.base_tex
        } else {
            &self.full_slot.base_tex
        };
        let row_bytes = w * 8;
        self.queue.write_texture(
            wgpu::TexelCopyTextureInfo {
                texture: target_tex,
                mip_level: 0,
                origin: wgpu::Origin3d::ZERO,
                aspect: wgpu::TextureAspect::All,
            },
            bytemuck::cast_slice(&rgba16f[..(w as usize * h as usize * 4)]),
            wgpu::TexelCopyBufferLayout {
                offset: 0,
                bytes_per_row: Some(row_bytes),
                rows_per_image: Some(h),
            },
            wgpu::Extent3d {
                width: w,
                height: h,
                depth_or_array_layers: 1,
            },
        );
        self.run_compute_detail(is_roi, rad_tex, rad_clar, rad_shp);
        if is_roi {
            self.roi_active = true;
        }
        true
    }

    fn upload_lut1d(&mut self, w: u32, h: u32, rgba16f: &[u16]) -> bool {
        if w == 0 || h == 0 || rgba16f.len() < (w as usize * h as usize * 4) {
            return false;
        }
        if self.lut1d_tex.width() != w || self.lut1d_tex.height() != h {
            let (tex, view) = create_rgba16f_tex(&self.device, "lut1d", w, h, false);
            self.lut1d_tex = tex;
            self.lut1d_view = view;
            self.rebuild_bind_groups();
        }
        self.queue.write_texture(
            wgpu::TexelCopyTextureInfo {
                texture: &self.lut1d_tex,
                mip_level: 0,
                origin: wgpu::Origin3d::ZERO,
                aspect: wgpu::TextureAspect::All,
            },
            bytemuck::cast_slice(&rgba16f[..(w as usize * h as usize * 4)]),
            wgpu::TexelCopyBufferLayout {
                offset: 0,
                bytes_per_row: Some(w * 8),
                rows_per_image: Some(h),
            },
            wgpu::Extent3d {
                width: w,
                height: h,
                depth_or_array_layers: 1,
            },
        );
        true
    }

    fn upload_film_lut(&mut self, w: u32, h: u32, rgba16f: &[u16]) -> bool {
        if w == 0 || h == 0 || rgba16f.len() < (w as usize * h as usize * 4) {
            return false;
        }
        if self.film_lut_tex.width() != w || self.film_lut_tex.height() != h {
            let (tex, view) = create_rgba16f_tex(&self.device, "filmlut", w, h, false);
            self.film_lut_tex = tex;
            self.film_lut_view = view;
            self.rebuild_bind_groups();
        }
        self.queue.write_texture(
            wgpu::TexelCopyTextureInfo {
                texture: &self.film_lut_tex,
                mip_level: 0,
                origin: wgpu::Origin3d::ZERO,
                aspect: wgpu::TextureAspect::All,
            },
            bytemuck::cast_slice(&rgba16f[..(w as usize * h as usize * 4)]),
            wgpu::TexelCopyBufferLayout {
                offset: 0,
                bytes_per_row: Some(w * 8),
                rows_per_image: Some(h),
            },
            wgpu::Extent3d {
                width: w,
                height: h,
                depth_or_array_layers: 1,
            },
        );
        true
    }

    fn encode_pass(&self, view: &wgpu::TextureView) {
        let mut enc = self
            .device
            .create_command_encoder(&wgpu::CommandEncoderDescriptor {
                label: Some("preview_enc"),
            });
        {
            let mut rp = enc.begin_render_pass(&wgpu::RenderPassDescriptor {
                label: Some("preview_pass"),
                color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                    view,
                    resolve_target: None,
                    depth_slice: None,
                    ops: wgpu::Operations {
                        // Darkroom #20222B background
                        load: wgpu::LoadOp::Clear(wgpu::Color {
                            r: 0x20 as f64 / 255.0,
                            g: 0x22 as f64 / 255.0,
                            b: 0x2B as f64 / 255.0,
                            a: 1.0,
                        }),
                        store: wgpu::StoreOp::Store,
                    },
                })],
                depth_stencil_attachment: None,
                timestamp_writes: None,
                occlusion_query_set: None,
                multiview_mask: None,
            });
            rp.set_pipeline(&self.render_pipeline);
            if self.full_slot.has_data {
                if let Some(ref bg) = self.full_render_bg {
                    rp.set_bind_group(0, bg, &[]);
                    rp.draw(0..6, 0..1);
                }
            }
            if self.roi_active && self.roi_slot.has_data {
                if let Some(ref bg) = self.roi_render_bg {
                    rp.set_bind_group(0, bg, &[]);
                    rp.draw(0..6, 0..1);
                }
            }
        }
        self.queue.submit(Some(enc.finish()));
    }

    fn present(&mut self) -> bool {
        let Some(ref surf) = self.surface else {
            return false;
        };
        let frame = match surf.get_current_texture() {
            wgpu::CurrentSurfaceTexture::Success(f) => f,
            wgpu::CurrentSurfaceTexture::Suboptimal(f) => {
                if let Some(ref cfg) = self.surface_config {
                    surf.configure(&self.device, cfg);
                }
                f
            }
            wgpu::CurrentSurfaceTexture::Lost | wgpu::CurrentSurfaceTexture::Outdated => {
                if let Some(ref cfg) = self.surface_config {
                    surf.configure(&self.device, cfg);
                }
                match surf.get_current_texture() {
                    wgpu::CurrentSurfaceTexture::Success(f)
                    | wgpu::CurrentSurfaceTexture::Suboptimal(f) => f,
                    _ => return false,
                }
            }
            _ => return false,
        };
        let view = frame
            .texture
            .create_view(&wgpu::TextureViewDescriptor::default());
        self.encode_pass(&view);
        self.queue.present(frame);
        true
    }

    fn resize(&mut self, width: u32, height: u32) {
        let w = width.max(1);
        let h = height.max(1);
        if let (Some(surf), Some(cfg)) = (&self.surface, &mut self.surface_config) {
            if cfg.width != w || cfg.height != h {
                cfg.width = w;
                cfg.height = h;
                surf.configure(&self.device, cfg);
            }
        }
        self.last_full_uniforms.swap_params[0] = w as f32;
        self.last_full_uniforms.swap_params[1] = h as f32;
        self.queue.write_buffer(
            &self.full_ubuf,
            0,
            bytemuck::bytes_of(&self.last_full_uniforms),
        );
        if self.roi_active {
            self.last_roi_uniforms.swap_params[0] = w as f32;
            self.last_roi_uniforms.swap_params[1] = h as f32;
            self.queue.write_buffer(
                &self.roi_ubuf,
                0,
                bytemuck::bytes_of(&self.last_roi_uniforms),
            );
        }
        let _ = self.present();
    }

    fn render_headless_bgra(&self, out_w: u32, out_h: u32, dst: &mut [u8]) -> bool {
        let w = out_w.max(1);
        let h = out_h.max(1);
        let tex = self.device.create_texture(&wgpu::TextureDescriptor {
            label: Some("headless_rt"),
            size: wgpu::Extent3d {
                width: w,
                height: h,
                depth_or_array_layers: 1,
            },
            mip_level_count: 1,
            sample_count: 1,
            dimension: wgpu::TextureDimension::D2,
            format: self.target_format,
            usage: wgpu::TextureUsages::RENDER_ATTACHMENT | wgpu::TextureUsages::COPY_SRC,
            view_formats: &[],
        });
        let view = tex.create_view(&wgpu::TextureViewDescriptor::default());
        self.encode_pass(&view);

        let padded_row = ((w * 4) + 255) & !255;
        let read_buf = self.device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("read_buf"),
            size: (padded_row as u64) * (h as u64),
            usage: wgpu::BufferUsages::COPY_DST | wgpu::BufferUsages::MAP_READ,
            mapped_at_creation: false,
        });

        let mut enc = self
            .device
            .create_command_encoder(&wgpu::CommandEncoderDescriptor {
                label: Some("copy_out"),
            });
        enc.copy_texture_to_buffer(
            wgpu::TexelCopyTextureInfo {
                texture: &tex,
                mip_level: 0,
                origin: wgpu::Origin3d::ZERO,
                aspect: wgpu::TextureAspect::All,
            },
            wgpu::TexelCopyBufferInfo {
                buffer: &read_buf,
                layout: wgpu::TexelCopyBufferLayout {
                    offset: 0,
                    bytes_per_row: Some(padded_row),
                    rows_per_image: Some(h),
                },
            },
            wgpu::Extent3d {
                width: w,
                height: h,
                depth_or_array_layers: 1,
            },
        );
        self.queue.submit(Some(enc.finish()));

        let slice = read_buf.slice(..);
        let (tx, rx) = std::sync::mpsc::channel();
        slice.map_async(wgpu::MapMode::Read, move |res| {
            let _ = tx.send(res);
        });
        let _ = self.device.poll(wgpu::PollType::wait_indefinitely());
        if !matches!(rx.recv(), Ok(Ok(()))) {
            return false;
        }
        let Ok(data) = slice.get_mapped_range() else {
            return false;
        };
        let row_bytes = (w * 4) as usize;
        let is_rgba = self.target_format == wgpu::TextureFormat::Rgba8Unorm;
        for y in 0..h as usize {
            let src_row = &data[y * padded_row as usize..y * padded_row as usize + row_bytes];
            let dst_row = &mut dst[y * row_bytes..(y + 1) * row_bytes];
            if is_rgba {
                for x in (0..row_bytes).step_by(4) {
                    dst_row[x] = src_row[x + 2];
                    dst_row[x + 1] = src_row[x + 1];
                    dst_row[x + 2] = src_row[x];
                    dst_row[x + 3] = src_row[x + 3];
                }
            } else {
                dst_row.copy_from_slice(src_row);
            }
        }
        drop(data);
        read_buf.unmap();
        true
    }
}

#[unsafe(no_mangle)]
pub extern "C" fn rgpu_abi_version() -> u32 {
    1
}

#[unsafe(no_mangle)]
pub extern "C" fn rgpu_create_renderer(
    handle_kind: u32,
    window_handle: usize,
    display_handle: usize,
    width: u32,
    height: u32,
) -> *mut NativeGpuRenderer {
    let headless = handle_kind == 0;
    match NativeGpuRenderer::new(handle_kind, window_handle, display_handle, width, height, headless) {
        Some(r) => Box::into_raw(Box::new(r)),
        None => std::ptr::null_mut(),
    }
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn rgpu_destroy_renderer(ptr: *mut NativeGpuRenderer) {
    if !ptr.is_null() {
        unsafe {
            drop(Box::from_raw(ptr));
        }
    }
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn rgpu_resize(ptr: *mut NativeGpuRenderer, width: u32, height: u32) {
    if ptr.is_null() {
        return;
    }
    let r = unsafe { &mut *ptr };
    r.resize(width, height);
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn rgpu_upload_base_image(
    ptr: *mut NativeGpuRenderer,
    is_roi: u32,
    width: u32,
    height: u32,
    rgba16f_ptr: *const u16,
    u16_len: usize,
    rad_tex: u32,
    rad_clar: u32,
    rad_shp: u32,
) -> u32 {
    if ptr.is_null() || rgba16f_ptr.is_null() || u16_len == 0 {
        return 0;
    }
    let r = unsafe { &mut *ptr };
    let slice = unsafe { std::slice::from_raw_parts(rgba16f_ptr, u16_len) };
    if r.upload_base(is_roi != 0, width, height, slice, rad_tex, rad_clar, rad_shp) {
        1
    } else {
        0
    }
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn rgpu_update_detail_radii(
    ptr: *mut NativeGpuRenderer,
    is_roi: u32,
    rad_tex: u32,
    rad_clar: u32,
    rad_shp: u32,
) {
    if ptr.is_null() {
        return;
    }
    let r = unsafe { &mut *ptr };
    r.run_compute_detail(is_roi != 0, rad_tex, rad_clar, rad_shp);
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn rgpu_upload_lut1d(
    ptr: *mut NativeGpuRenderer,
    width: u32,
    height: u32,
    rgba16f_ptr: *const u16,
    u16_len: usize,
) -> u32 {
    if ptr.is_null() || rgba16f_ptr.is_null() || u16_len == 0 {
        return 0;
    }
    let r = unsafe { &mut *ptr };
    let slice = unsafe { std::slice::from_raw_parts(rgba16f_ptr, u16_len) };
    if r.upload_lut1d(width, height, slice) { 1 } else { 0 }
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn rgpu_upload_film_lut(
    ptr: *mut NativeGpuRenderer,
    width: u32,
    height: u32,
    rgba16f_ptr: *const u16,
    u16_len: usize,
) -> u32 {
    if ptr.is_null() || rgba16f_ptr.is_null() || u16_len == 0 {
        return 0;
    }
    let r = unsafe { &mut *ptr };
    let slice = unsafe { std::slice::from_raw_parts(rgba16f_ptr, u16_len) };
    if r.upload_film_lut(width, height, slice) { 1 } else { 0 }
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn rgpu_clear_roi(ptr: *mut NativeGpuRenderer) {
    if ptr.is_null() {
        return;
    }
    let r = unsafe { &mut *ptr };
    r.roi_active = false;
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn rgpu_set_uniforms_and_present(
    ptr: *mut NativeGpuRenderer,
    is_roi_uniforms: u32,
    uniforms_ptr: *const NativeGpuUniforms,
    do_present: u32,
) -> u32 {
    if ptr.is_null() || uniforms_ptr.is_null() {
        return 0;
    }
    let r = unsafe { &mut *ptr };
    let u = unsafe { *uniforms_ptr };
    if is_roi_uniforms != 0 {
        r.last_roi_uniforms = u;
        r.roi_active = true;
        r.queue.write_buffer(&r.roi_ubuf, 0, bytemuck::bytes_of(&u));
    } else {
        r.last_full_uniforms = u;
        r.queue.write_buffer(&r.full_ubuf, 0, bytemuck::bytes_of(&u));
    }
    if do_present != 0 {
        if r.present() { 1 } else { 0 }
    } else {
        1
    }
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn rgpu_render_headless_bgra(
    ptr: *mut NativeGpuRenderer,
    out_w: u32,
    out_h: u32,
    out_bgra_ptr: *mut u8,
    out_len: usize,
) -> u32 {
    if ptr.is_null() || out_bgra_ptr.is_null() || out_len < (out_w as usize * out_h as usize * 4) {
        return 0;
    }
    let r = unsafe { &mut *ptr };
    let slice = unsafe { std::slice::from_raw_parts_mut(out_bgra_ptr, out_w as usize * out_h as usize * 4) };
    if r.render_headless_bgra(out_w, out_h, slice) { 1 } else { 0 }
}

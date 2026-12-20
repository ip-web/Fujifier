/*
 * This file is part of Fujify.
 *
 * Copyright (C) 2024 Isidore Paulin contact@ipweb.dev
 *
 * This program is free software: you can redistribute it and/or modify
 * it under the terms of the GNU General Public License as published by
 * the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version.
 *
 * This program is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the
 * GNU General Public License for more details.
 *
 * You should have received a copy of the GNU General Public License
 * along with this program. If not, see <https://www.gnu.org/licenses/>.
 */

using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Fujify.Services;

namespace Fujify.Services.PhotoEditor
{
    internal static class GreyCardNative
    {
        public const string LibraryName = "greycard_ffi";
        public const uint AbiVersion = 10;
        public const int Ok = 0;
        public const int ErrInvalidArgument = 1;
        public const int ErrNotImplemented = 2;
        public const int ErrBufferTooSmall = 3;
        public const int ErrPanic = 4;
        public const int ErrIo = 5;
        public const int ErrAbi = 6;
        public const int ErrCancelled = 7;
        /// <summary>S43: the dirty-region rail cannot serve the
        /// request; the caller renders the whole frame.</summary>
        public const int ErrRegionFallback = 10;
        /// <summary>V2: the viewport frame did not finish within its
        /// deadline; the viewport is failed and the host takes the CPU
        /// path.</summary>
        public const int ErrViewportTimeout = 8;
        /// <summary>The GPU device was lost while a viewport frame
        /// waited; the viewport is failed and the host takes the CPU
        /// path.</summary>
        public const int ErrViewportDeviceLost = 9;
        public const int PingValue = 0x50494E47;
        public const uint FujifilmPreserveHue = 1;
        public const uint PixelF32RgbLinearWorking = 2;

        // Area 2 film effects: one bit each in the capability answer. The
        // parameters themselves travel in the edit JSON's `film` section.
        public const uint FilmHalation = 1;
        public const uint FilmDiffusion = 2;
        public const uint FilmWbCrossover = 4;
        public const uint FilmEffects = FilmHalation | FilmDiffusion | FilmWbCrossover;

        // S26 export formats: the four GreyCard writes to a path, and
        // the two pixel formats the C# encoders consume.
        public const uint ExportJpeg = 0;
        public const uint ExportPng = 1;
        public const uint ExportTiff16 = 2;
        public const uint ExportTiff8 = 3;
        public const uint ExportRgb16 = 100;

        public const uint SpaceSrgb = 0;
        public const uint SpaceDisplayP3 = 1;
        public const uint SpaceAdobeRgb = 2;
        public const uint SpaceRec2020 = 3;
        public const uint SpaceProPhoto = 4;

        public const uint SharpenOff = 0;
        public const uint SharpenLow = 1;
        public const uint SharpenStandard = 2;
        public const uint SharpenHigh = 3;

        public const uint ExportEmbedProfile = 1;
        public const uint ExportDither = 2;

        private static readonly Lazy<IntPtr> Library = new(() =>
        {
            try
            {
                NativeLibraryResolver.EnsureRegistered();
                IntPtr handle = NativeLibraryResolver.Resolve(
                    LibraryName, typeof(GreyCardNative).Assembly, null, out string? error);
                if (handle != IntPtr.Zero) return handle;
                if (NativeLibrary.TryLoad(
                    LibraryName, typeof(GreyCardNative).Assembly, searchPath: null, out IntPtr direct))
                {
                    return direct;
                }

                LoadError = error ?? $"Unable to load '{LibraryName}'.";
                return IntPtr.Zero;
            }
            catch (Exception ex)
            {
                LoadError = ex.Message;
                return IntPtr.Zero;
            }
        });

        public static bool IsAvailable => Library.Value != IntPtr.Zero;

        /// <summary>The loader's own message when the library could not be
        /// resolved; shown in the editor's fallback reason.</summary>
        public static string? LoadError { get; private set; }

        /// <summary>S29: the source fingerprint embedded in the built
        /// library, checked against the checked-in value.</summary>
        public static string? ExpectedBuildFingerprint { get; } = LoadExpectedFingerprint();

        public static string? ActualBuildFingerprint
        {
            get
            {
                if (!IsAvailable) return null;
                try
                {
                    return Marshal.PtrToStringUTF8(gc_build_fingerprint());
                }
                catch
                {
                    return null;
                }
            }
        }

        public static bool VerifyBuildFingerprint(out string? expected, out string? actual)
        {
            expected = ExpectedBuildFingerprint;
            actual = ActualBuildFingerprint;
            return expected != null && actual != null &&
                string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase);
        }

        private static string? LoadExpectedFingerprint()
        {
            try
            {
                var assembly = typeof(GreyCardNative).Assembly;
                using Stream? stream = assembly.GetManifestResourceStream(
                    "Fujifier.GreyCardFingerprint.txt");
                if (stream == null) return null;
                using var reader = new StreamReader(stream, Encoding.UTF8, false);
                return reader.ReadToEnd().Trim().ToLowerInvariant();
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Area 2: the film effects this build renders, as bits
        /// (<see cref="FilmEffects"/>); 0 when the library is unavailable or
        /// predates the export.</summary>
        public static uint FilmEffectsCapability
        {
            get
            {
                if (!IsAvailable) return 0;
                try
                {
                    return gc_film_effects_capability();
                }
                catch (EntryPointNotFoundException)
                {
                    return 0;
                }
            }
        }

        /// <summary>Whether this build renders every effect in
        /// <paramref name="effects"/>.</summary>
        public static bool SupportsFilmEffects(uint effects) =>
            (FilmEffectsCapability & effects) == effects;

        [StructLayout(LayoutKind.Sequential)]
        public struct GcEngineOptions
        {
            public uint StructSize;
            public uint AbiVersion;
            public uint Flags;
            public uint Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct GcOpenOptions
        {
            public uint StructSize;
            public uint AbiVersion;
            public uint MaxEdge;
            public uint DecodeFull;
            public uint DisplayEdge;
            public uint Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct GcImageInfo
        {
            public uint StructSize;
            public uint AbiVersion;
            public uint FullWidth;
            public uint FullHeight;
            public uint DisplayWidth;
            public uint DisplayHeight;
            public uint Orientation;
            public uint IsMonochrome;
            public uint HasFullResolution;
            public float BaselineExposure;
            public float AsShotKelvin;
            public float AsShotTint;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)]
            public byte[] Make;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)]
            public byte[] Model;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct GcPreviewDesc
        {
            public uint StructSize;
            public uint AbiVersion;
            public uint TargetWidth;
            public uint TargetHeight;
            public uint RoiX;
            public uint RoiY;
            public uint RoiWidth;
            public uint RoiHeight;
            public uint Format;
            public ulong Generation;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct GcPreviewInfo
        {
            public uint StructSize;
            public uint AbiVersion;
            public ulong RequiredSize;
            public uint Width;
            public uint Height;
            public uint Stride;
            public uint Format;
        }

        /// <summary>S-L2: the counts a loaded lensfun snapshot reports.</summary>
        [StructLayout(LayoutKind.Sequential)]
        public struct GcLensDbInfo
        {
            public uint StructSize;
            public uint AbiVersion;
            public uint Cameras;
            public uint Lenses;
            public uint Mounts;
        }

        /// <summary>S-L2: the lens section's switches and manual values.</summary>
        [StructLayout(LayoutKind.Sequential)]
        public struct GcLensCorrectionParams
        {
            public uint StructSize;
            public uint AbiVersion;
            public uint Enabled;
            public uint Profile;
            public uint Distortion;
            public uint ChromaticAberration;
            public uint Vignetting;
            public uint AutoScale;
            public float Scale;
            public float Manual;
            public float CaRed;
            public float CaBlue;
            public uint Reserved;
        }

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern int gc_lens_database_set(
            IntPtr engine,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string directory,
            out GcLensDbInfo info,
            byte[] error,
            UIntPtr errorLen);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern int gc_lens_profile_dir_set(
            IntPtr engine,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string directory,
            byte[] error,
            UIntPtr errorLen);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern int gc_lens_resolve(
            IntPtr engine,
            IntPtr image,
            byte[] buffer,
            UIntPtr bufferLen,
            out UIntPtr outLen,
            byte[] error,
            UIntPtr errorLen);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern int gc_lens_list(
            IntPtr engine,
            IntPtr image,
            uint scope,
            byte[] buffer,
            UIntPtr bufferLen,
            out UIntPtr outLen,
            byte[] error,
            UIntPtr errorLen);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern int gc_lens_set_choice(
            IntPtr engine,
            uint kind,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string? name,
            byte[] error,
            UIntPtr errorLen);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern int gc_lens_set_correction(
            IntPtr engine,
            ref GcLensCorrectionParams parameters,
            byte[] error,
            UIntPtr errorLen);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern int gc_lens_import_lcp(
            IntPtr engine,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string source,
            byte[] buffer,
            UIntPtr bufferLen,
            out UIntPtr outLen,
            byte[] error,
            UIntPtr errorLen);

        [StructLayout(LayoutKind.Sequential)]
        public struct GcFujifilmParams
        {
            public uint StructSize;
            public uint AbiVersion;
            public float Strength;
            public uint Flags;
            public float ExposureEv;
            public float ColorChrome;
            public float FxBlue;
            public uint Reserved;
        }

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern uint gc_abi_version();

        /// <summary>S29: the source fingerprint embedded by build.rs.</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern IntPtr gc_build_fingerprint();

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern int gc_ping();

        /// <summary>Area 2: the film effects this build renders, as bits. The
        /// ABI version is unchanged: an additive export whose parameters
        /// travel in the edit JSON.</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern uint gc_film_effects_capability();

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern int gc_engine_create(
            ref GcEngineOptions options,
            out IntPtr engine,
            byte[] error,
            UIntPtr errorLen);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern void gc_engine_destroy(IntPtr engine);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern int gc_image_open(
            IntPtr engine,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string path,
            ref GcOpenOptions options,
            out IntPtr image,
            ref GcImageInfo info,
            byte[] error,
            UIntPtr errorLen);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern void gc_image_release(IntPtr image);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern ulong gc_image_memory(IntPtr image);

        /// <summary>S22: the full-open detail-stage cache budget and its
        /// held bytes. The app reads the budget through the capability;
        /// the counters are diagnostic.</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern int gc_set_detail_budget(IntPtr engine, ulong bytes);

        /// <summary>S27: whether an uncached ROI render cuts the mosaic.</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern int gc_set_crop_develop(IntPtr engine, uint on);

        /// <summary>Diagnostic only (S27).</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern int gc_debug_develop_stages(IntPtr engine, uint ca, uint hot, uint highlights, uint dualFixed);

        /// <summary>Diagnostic only (S27); the app never calls this.</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern int gc_debug_develop_crop(
            IntPtr engine,
            IntPtr image,
            uint roiX,
            uint roiY,
            uint roiW,
            uint roiH,
            IntPtr dst,
            UIntPtr dstLen,
            ref GcDebugImageInfo info,
            byte[] error,
            UIntPtr errorLen);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern int gc_image_detail_cache_info(
            IntPtr engine,
            IntPtr image,
            out ulong bytes,
            out ulong hits,
            out ulong misses,
            out ulong budget);

        /// <summary>S30: the prepared-mosaic cache's bytes and counters.</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern int gc_image_prepared_cache_info(
            IntPtr engine,
            IntPtr image,
            out ulong bytes,
            out ulong hits,
            out ulong misses,
            out ulong evictions,
            out ulong budget);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern int gc_edit_set_json(
            IntPtr engine,
            byte[] json,
            UIntPtr jsonLen,
            byte[] error,
            UIntPtr errorLen);

        /// <summary>M2: the serialized mask set, one JSON document.</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern int gc_masks_set_json(
            IntPtr engine,
            byte[] json,
            UIntPtr jsonLen,
            byte[] error,
            UIntPtr errorLen);

        /// <summary>M2: clear the masks, the no-mask path.</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern int gc_masks_clear(IntPtr engine);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern int gc_preview(
            IntPtr engine,
            IntPtr image,
            ref GcPreviewDesc desc,
            IntPtr dst,
            UIntPtr dstLen,
            ref GcPreviewInfo info,
            byte[] error,
            UIntPtr errorLen);

        /// <summary>S43: a dirty region of the develop from the cached
        /// whole-frame base; <see cref="ErrRegionFallback"/> means the
        /// caller renders the whole frame.</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern int gc_preview_region(
            IntPtr engine,
            IntPtr image,
            ref GcPreviewDesc desc,
            IntPtr dst,
            UIntPtr dstLen,
            ref GcPreviewInfo info,
            byte[] error,
            UIntPtr errorLen);

        /// <summary>S43: release the whole-frame base the dirty-region
        /// rail keeps for this image.</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern int gc_retouch_cache_clear(IntPtr engine, IntPtr image);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern int gc_scopes(
            IntPtr engine,
            IntPtr bgra,
            uint width,
            uint height,
            uint kind,
            IntPtr outBins,
            UIntPtr outLen,
            byte[] error,
            UIntPtr errorLen);

        /// <summary>Diagnostic only (S14); the app never calls these.</summary>
        [StructLayout(LayoutKind.Sequential)]
        public struct GcDebugImageDesc
        {
            public uint StructSize;
            public uint AbiVersion;
            public uint Width;
            public uint Height;
            public uint RoiX;
            public uint RoiY;
            public uint RoiWidth;
            public uint RoiHeight;
            public uint Format;
            public uint Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct GcDebugImageInfo
        {
            public uint StructSize;
            public uint AbiVersion;
            public ulong RequiredSize;
            public uint Width;
            public uint Height;
            public uint Stride;
            public uint Format;
        }

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern int gc_debug_linear(
            IntPtr engine,
            IntPtr image,
            ref GcDebugImageDesc desc,
            IntPtr dst,
            UIntPtr dstLen,
            ref GcDebugImageInfo info,
            byte[] error,
            UIntPtr errorLen);

        [StructLayout(LayoutKind.Sequential)]
        public struct GcDebugStageDesc
        {
            public uint StructSize;
            public uint AbiVersion;
            public uint Width;
            public uint Height;
            public uint Stage;
            public float Amount;
            public float Radius;
            public uint Reserved;
        }

        public const uint DebugStageCopy = 0;
        public const uint DebugStageTexture = 1;
        public const uint DebugStageClarity = 2;
        public const uint DebugStageStructure = 3;
        public const uint DebugStageDefringe = 4;
        public const uint DebugStageDenoise = 5;
        public const uint DebugStageOutputSharpen = 6;
        public const uint DebugStageCurve = 7;
        public const uint DebugStageVignette = 8;
        public const uint DebugStageGrain = 9;
        public const uint DebugStageDehaze = 10;
        public const uint DebugStageOklabBw = 11;
        public const uint DebugStageGrading = 12;
        public const uint DebugStageGeometry = 13;
        public const uint DebugStageMonoFilter = 14;
        public const uint DebugStageColorChrome = 15;

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern int gc_debug_stage(
            ref GcDebugStageDesc desc,
            IntPtr buffer,
            UIntPtr len,
            byte[] error,
            UIntPtr errorLen);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern int gc_debug_finish(
            IntPtr engine,
            ref GcDebugImageDesc desc,
            IntPtr src,
            UIntPtr srcLen,
            IntPtr dst,
            UIntPtr dstLen,
            ref GcDebugImageInfo info,
            byte[] error,
            UIntPtr errorLen);

        /// <summary>Diagnostic only (S20); the app never calls these.</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern int gc_debug_profile_set(
            IntPtr engine,
            double[] xyzToCamera,
            IntPtr forward,
            uint illuminant,
            byte[] error,
            UIntPtr errorLen);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern void gc_debug_profile_clear(IntPtr engine);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern int gc_debug_camera_profile_json(
            IntPtr image,
            IntPtr dst,
            UIntPtr dstLen,
            out UIntPtr outLen,
            byte[] error,
            UIntPtr errorLen);

        [StructLayout(LayoutKind.Sequential)]
        public struct GcExportDesc
        {
            public uint StructSize;
            public uint AbiVersion;
            [MarshalAs(UnmanagedType.LPUTF8Str)]
            public string? RawPath;
            [MarshalAs(UnmanagedType.LPUTF8Str)]
            public string? OutputPath;
            public uint Format;
            public uint Quality;
            public uint LongEdge;
            public uint Space;
            public uint Sharpen;
            public uint Flags;
            public ulong Generation;
            public IntPtr Progress;
            public IntPtr User;
            public IntPtr DstPixels;
            public UIntPtr DstLen;
            public uint Reserved;
            [MarshalAs(UnmanagedType.LPUTF8Str)]
            public string? Author;
            [MarshalAs(UnmanagedType.LPUTF8Str)]
            public string? Copyright;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct GcExportInfo
        {
            public uint StructSize;
            public uint AbiVersion;
            public ulong RequiredSize;
            public uint Width;
            public uint Height;
            public uint Stride;
            public uint Format;
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate void GcProgressCallback(IntPtr stage, float fraction, IntPtr user);

        /// <summary>S28: the EXIF packet for a pixel export, built from the
        /// source's metadata exactly as the path formats are.</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern int gc_export_metadata_packet(
            IntPtr image,
            uint width,
            uint height,
            uint srgb,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string? author,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string? copyright,
            IntPtr dst,
            UIntPtr dstLen,
            out UIntPtr outLen,
            byte[] error,
            UIntPtr errorLen);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern int gc_export(
            IntPtr engine,
            IntPtr image,
            ref GcExportDesc desc,
            ref GcExportInfo info,
            byte[] error,
            UIntPtr errorLen);

        /// <summary>Diagnostic only (S26); the app never calls this.</summary>
        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern int gc_debug_export_linear(
            IntPtr engine,
            ref GcExportDesc desc,
            uint width,
            uint height,
            IntPtr src,
            UIntPtr srcLen,
            uint linearSrgb,
            ref GcExportInfo info,
            byte[] error,
            UIntPtr errorLen);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern void gc_cancel(IntPtr engine, ulong generation);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern int gc_lut_set(
            IntPtr engine,
            uint kind,
            byte[] bytes,
            UIntPtr len,
            byte[] error,
            UIntPtr errorLen);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern void gc_lut_clear(IntPtr engine, uint kind);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern int gc_fujifilm_apply(
            IntPtr engine,
            uint kind,
            ref GcFujifilmParams parameters,
            IntPtr rgb,
            UIntPtr len,
            byte[] error,
            UIntPtr errorLen);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern int gc_flog2_encode(
            IntPtr values,
            UIntPtr len,
            byte[] error,
            UIntPtr errorLen);

        /// <summary>V1.4: ask the capability query for the software
        /// adapter, so a test can hold a device with no usable viewport.
        /// </summary>
        public const uint ViewportForceSoftware = 1;
        /// <summary>GcViewportView.Flags: draw past 1:1 as whole
        /// picture pixels.</summary>
        public const uint ViewportViewBlocks = 1;

        [StructLayout(LayoutKind.Sequential)]
        public struct GcViewportCapsRequest
        {
            public uint StructSize;
            public uint AbiVersion;
            public uint Flags;
            public uint Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct GcViewportCaps
        {
            public uint StructSize;
            public uint AbiVersion;
            public uint AdapterPresent;
            public uint LimitsAdequate;
            public uint ShaderCompiled;
            public uint Reserved;
            public uint MaxTexture2d;
            public uint MaxTexture3d;
            public uint MaxBindGroupBindings;
            public uint MaxStorageBuffers;
            public uint LiveControls;
            public uint FrozenControls;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 128)]
            public byte[] AdapterName;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
            public byte[] Backend;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct GcViewportCreate
        {
            public uint StructSize;
            public uint AbiVersion;
            /// <summary>0 the best this adapter can do, 1 the single
            /// pass, 2 the two pass.</summary>
            public uint Mode;
            public uint Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct GcViewportSource
        {
            public uint StructSize;
            public uint AbiVersion;
            public uint Width;
            public uint Height;
            public uint Role;
            public uint Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct GcViewportView
        {
            public uint StructSize;
            public uint AbiVersion;
            public uint TargetWidth;
            public uint TargetHeight;
            public float Zoom;
            public float CenterX;
            public float CenterY;
            public uint Flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct GcViewportInfo
        {
            public uint StructSize;
            public uint AbiVersion;
            public ulong RequiredSize;
            public uint Width;
            public uint Height;
            public uint Stride;
            public uint Format;
        }

        /// <summary>GcViewportInfo.Format: the frame's byte order in the
        /// caller's buffer. 1 is RGBA8; 2 is BGRA8, the host bitmap's own
        /// order, which <c>gc_viewport_render</c> writes (the shader swaps
        /// the red and blue lanes at its final writes).</summary>
        public const uint ViewportPixelFormatRgba8 = 1;
        public const uint ViewportPixelFormatBgra8 = 2;

        /// <summary>The viewport's GPU memory report. <c>IntermediateBytes</c>
        /// is the two-pass intermediate; <c>FilmBytes</c> the film stage's
        /// glow planes while it acts; <c>TotalBytes</c> sums every field.
        /// The struct is <c>GcViewportMemory</c> in
        /// native/greycard_ffi/src/viewport.rs, field for field.</summary>
        [StructLayout(LayoutKind.Sequential)]
        public struct GcViewportMemory
        {
            public uint StructSize;
            public uint AbiVersion;
            public ulong SourceBytes;
            public ulong TargetBytes;
            public ulong LutBytes;
            public ulong TransferBytes;
            public ulong IntermediateBytes;
            public ulong FilmBytes;
            public ulong TotalBytes;
        }

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern int gc_viewport_capability(
            ref GcViewportCapsRequest request,
            ref GcViewportCaps caps,
            byte[] error,
            UIntPtr errorLen);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern int gc_viewport_create(
            IntPtr engine,
            ref GcViewportCreate create,
            out IntPtr viewport,
            byte[] error,
            UIntPtr errorLen);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern void gc_viewport_destroy(IntPtr viewport);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern int gc_viewport_set_source(
            IntPtr viewport,
            ref GcViewportSource desc,
            IntPtr rgb,
            UIntPtr len,
            byte[] error,
            UIntPtr errorLen);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern int gc_viewport_set_view(
            IntPtr viewport,
            ref GcViewportView desc,
            byte[] error,
            UIntPtr errorLen);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern int gc_viewport_render(
            IntPtr viewport,
            IntPtr engine,
            IntPtr dst,
            UIntPtr dstLen,
            ref GcViewportInfo info,
            byte[] error,
            UIntPtr errorLen);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern int gc_viewport_memory(
            IntPtr viewport,
            ref GcViewportMemory memory);

        /// <summary>V2: how a host runs the viewport, in fallback order.</summary>
        public enum GreyCardViewportMode
        {
            Cpu = 0,
            SinglePass = 1,
            TwoPass = 2
        }

        public enum GreyCardViewportBackend
        {
            Unknown = 0,
            Vulkan = 1,
            Metal = 2,
            Dx12 = 3,
            Gl = 4,
            BrowserWebGpu = 5
        }

        public enum GreyCardViewportAdapterType
        {
            Other = 0,
            Integrated = 1,
            Discrete = 2,
            Virtual = 3,
            Cpu = 4
        }

        public enum GreyCardViewportIntermediate
        {
            None = 0,
            Rgba16Float = 1,
            Rgba32Float = 2
        }

        /// <summary>The adapter a capability query initialized without
        /// rendering: what the host chooses its path from.</summary>
        public sealed record GreyCardViewportAdapter(
            bool Present,
            string Name,
            GreyCardViewportBackend Backend,
            GreyCardViewportAdapterType Type,
            uint MaxTexture2d,
            uint MaxTexture3d,
            ulong MaxBufferSize,
            uint MaxBindGroupBindings,
            uint MaxStorageBuffers,
            ulong MaxUniformBinding,
            bool Float32Filterable,
            bool Float32Renderable,
            bool Float16Renderable,
            bool Float16Filterable,
            bool LimitsAdequate,
            bool ShaderCompiled);

        /// <summary>"Can the viewport run here, in which mode, and why
        /// not?" — answered before a viewport is created.</summary>
        public sealed record GreyCardViewportPlan(
            GreyCardViewportMode Mode,
            uint SourceWidth,
            uint SourceHeight,
            uint DisplayWidth,
            uint DisplayHeight,
            GreyCardViewportIntermediate Intermediate,
            ulong IntermediateBytes,
            string Reason);

        [StructLayout(LayoutKind.Sequential)]
        public struct GcViewportAdapterRequest
        {
            public uint StructSize;
            public uint AbiVersion;
            public uint Flags;
            public uint Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct GcViewportAdapterInfo
        {
            public uint StructSize;
            public uint AbiVersion;
            public uint AdapterPresent;
            public uint Backend;
            public uint AdapterType;
            public uint Reserved;
            public uint MaxTexture2d;
            public uint MaxTexture3d;
            public ulong MaxBufferSize;
            public uint MaxBindGroupBindings;
            public uint MaxStorageBuffers;
            public ulong MaxUniformBinding;
            public uint Float32Filterable;
            public uint Float32Renderable;
            public uint Float16Renderable;
            public uint Float16Filterable;
            public uint LimitsAdequate;
            public uint ShaderCompiled;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 128)]
            public byte[] AdapterName;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct GcViewportPlanRequest
        {
            public uint StructSize;
            public uint AbiVersion;
            public uint SourceWidth;
            public uint SourceHeight;
            public uint MaxEdge;
            public uint Flags;
            public uint Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct GcViewportPlan
        {
            public uint StructSize;
            public uint AbiVersion;
            public uint Mode;
            public uint Reserved;
            public uint SourceWidth;
            public uint SourceHeight;
            public uint DisplayWidth;
            public uint DisplayHeight;
            public uint IntermediateFormat;
            public ulong IntermediateBytes;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)]
            public byte[] Reason;
        }

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern int gc_viewport_adapter_info(
            ref GcViewportAdapterRequest request,
            ref GcViewportAdapterInfo info,
            byte[] error,
            UIntPtr errorLen);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        public static extern int gc_viewport_plan(
            ref GcViewportPlanRequest request,
            ref GcViewportPlan plan,
            byte[] error,
            UIntPtr errorLen);

        /// <summary>Initialize an adapter without rendering and report
        /// it; null when the library is unavailable or the query fails.
        /// <paramref name="flags"/> may ask for the software adapter.
        /// </summary>
        public static GreyCardViewportAdapter? QueryViewportAdapter(uint flags = 0)
        {
            if (!IsAvailable) return null;
            var request = new GcViewportAdapterRequest
            {
                StructSize = (uint)Marshal.SizeOf<GcViewportAdapterRequest>(),
                AbiVersion = AbiVersion,
                Flags = flags
            };
            var info = new GcViewportAdapterInfo
            {
                StructSize = (uint)Marshal.SizeOf<GcViewportAdapterInfo>(),
                AbiVersion = AbiVersion,
                AdapterName = new byte[128]
            };
            byte[] error = new byte[1024];
            int code = gc_viewport_adapter_info(ref request, ref info, error, (UIntPtr)error.Length);
            if (code != Ok)
            {
                AppLog.Warn(
                    "GreyCard",
                    $"Viewport adapter query failed (code {code}): {ErrorText(error)}");
                return null;
            }
            int end = Array.IndexOf(info.AdapterName, (byte)0);
            if (end < 0) end = info.AdapterName.Length;
            return new GreyCardViewportAdapter(
                info.AdapterPresent != 0,
                Encoding.UTF8.GetString(info.AdapterName, 0, end),
                (GreyCardViewportBackend)info.Backend,
                (GreyCardViewportAdapterType)info.AdapterType,
                info.MaxTexture2d,
                info.MaxTexture3d,
                info.MaxBufferSize,
                info.MaxBindGroupBindings,
                info.MaxStorageBuffers,
                info.MaxUniformBinding,
                info.Float32Filterable != 0,
                info.Float32Renderable != 0,
                info.Float16Renderable != 0,
                info.Float16Filterable != 0,
                info.LimitsAdequate != 0,
                info.ShaderCompiled != 0);
        }

        /// <summary>Choose the viewport's path for a source of this size
        /// at this preview edge, before creating a viewport. Null when
        /// the library is unavailable or the query fails.</summary>
        public static GreyCardViewportPlan? PlanViewport(
            uint sourceWidth, uint sourceHeight, uint maxEdge, uint flags = 0)
        {
            if (!IsAvailable) return null;
            var request = new GcViewportPlanRequest
            {
                StructSize = (uint)Marshal.SizeOf<GcViewportPlanRequest>(),
                AbiVersion = AbiVersion,
                SourceWidth = sourceWidth,
                SourceHeight = sourceHeight,
                MaxEdge = maxEdge,
                Flags = flags
            };
            var plan = new GcViewportPlan
            {
                StructSize = (uint)Marshal.SizeOf<GcViewportPlan>(),
                AbiVersion = AbiVersion,
                Reason = new byte[256]
            };
            byte[] error = new byte[1024];
            int code = gc_viewport_plan(ref request, ref plan, error, (UIntPtr)error.Length);
            if (code != Ok)
            {
                AppLog.Warn(
                    "GreyCard",
                    $"Viewport plan query failed (code {code}): {ErrorText(error)}");
                return null;
            }
            int end = Array.IndexOf(plan.Reason, (byte)0);
            if (end < 0) end = plan.Reason.Length;
            return new GreyCardViewportPlan(
                (GreyCardViewportMode)plan.Mode,
                plan.SourceWidth,
                plan.SourceHeight,
                plan.DisplayWidth,
                plan.DisplayHeight,
                (GreyCardViewportIntermediate)plan.IntermediateFormat,
                plan.IntermediateBytes,
                Encoding.UTF8.GetString(plan.Reason, 0, end));
        }

        public static string ErrorText(byte[] buffer)
        {
            int len = Array.IndexOf(buffer, (byte)0);
            if (len < 0) len = buffer.Length;
            return Encoding.UTF8.GetString(buffer, 0, len);
        }

        /// <summary>V2: a viewport frame that timed out or lost its
        /// device; the viewport is failed and the caller keeps the CPU
        /// path.</summary>
        public static bool IsViewportFailure(int code) =>
            code is ErrViewportTimeout or ErrViewportDeviceLost;

        public static string ViewportFailureText(int code) => code switch
        {
            ErrViewportTimeout => "the viewport frame reached its deadline",
            ErrViewportDeviceLost => "the GPU device was lost",
            _ => string.Empty,
        };

        public static string Name(byte[] bytes)
        {
            int len = Array.IndexOf(bytes, (byte)0);
            if (len < 0) len = bytes.Length;
            return Encoding.UTF8.GetString(bytes, 0, len);
        }
    }
}

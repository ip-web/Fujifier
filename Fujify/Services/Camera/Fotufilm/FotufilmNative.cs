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
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Fujify.Services;

namespace Fujify.Services.Camera.Fotufilm
{
    /// <summary>
    /// Thin P/Invoke surface over the vendored Fotufilm engine (fotufilm_ffi, C-ABI v2).
    /// Pure marshaling: installs the stock packs, reads the catalogue, and builds a frame's
    /// three 33^3 RGBA tables. Never throws across the native boundary; failures bubble up as
    /// result records. Not wired into the camera or renderer yet.
    /// </summary>
    internal static class FotufilmNative
    {
        public const string LibraryName = "fotufilm_ffi";
        public const int AbiVersion = 2;
        public const int CubeDimension = 33;
        public const int CubeFloats = CubeDimension * CubeDimension * CubeDimension * 4;
        /// <summary>FOTUFILM_FRAME_CONFIGURATION_COUNT in the vendored core.</summary>
        public const int ConfigurationCount = 18271;

        public const int Ok = 0;
        public const int ErrInvalidArgument = 1;
        public const int ErrNotInstalled = 2;
        public const int ErrBufferTooSmall = 3;
        public const int ErrUnknownStock = 4;
        public const int ErrEngine = 5;
        public const int ErrInternal = 6;
        public const int ErrAbi = 7;

        private static readonly Lazy<(IntPtr Handle, string? Error)> Load = new(LoadCore);

        public static bool IsAvailable => Load.Value.Handle != IntPtr.Zero;
        public static string? LoadError => Load.Value.Error;

        private static (IntPtr, string?) LoadCore()
        {
            try
            {
                NativeLibraryResolver.EnsureRegistered();
                IntPtr handle = NativeLibraryResolver.DllImportResolver(
                    LibraryName, typeof(FotufilmNative).Assembly, null);
                if (handle != IntPtr.Zero) return (handle, null);
                if (NativeLibrary.TryLoad(
                        LibraryName, typeof(FotufilmNative).Assembly, searchPath: null, out IntPtr direct))
                {
                    return (direct, null);
                }
                return (IntPtr.Zero, $"{LibraryName} was not found beside the application.");
            }
            catch (Exception error)
            {
                return (IntPtr.Zero, error.Message);
            }
        }

        public static int NativeAbi =>
            IsAvailable ? NativeAbiVersion() : 0;

        /// <summary>Installs the stock registry, reflectance prior and grain disk bank.</summary>
        public static bool TryInstall(
            IReadOnlyList<string> stockJsons,
            byte[] reflectancePrior,
            string? grainCacheDirectory,
            out string? error)
        {
            if (!IsAvailable)
            {
                error = LoadError ?? "fotufilm_ffi is unavailable.";
                return false;
            }
            if (stockJsons.Count == 0 || reflectancePrior.Length == 0)
            {
                error = "The Fotufilm install needs at least one stock and a reflectance prior.";
                return false;
            }

            var strings = new IntPtr[stockJsons.Count];
            GCHandle arrayHandle = default;
            try
            {
                for (int i = 0; i < stockJsons.Count; i++)
                {
                    strings[i] = Marshal.StringToCoTaskMemUTF8(stockJsons[i]);
                }
                arrayHandle = GCHandle.Alloc(strings, GCHandleType.Pinned);
                int code = NativeInstall(
                    arrayHandle.AddrOfPinnedObject(), strings.Length, reflectancePrior,
                    reflectancePrior.LongLength, grainCacheDirectory);
                error = code == Ok ? null : DescribeError(code);
                return code == Ok;
            }
            finally
            {
                if (arrayHandle.IsAllocated) arrayHandle.Free();
                foreach (IntPtr pointer in strings)
                {
                    if (pointer != IntPtr.Zero) Marshal.FreeCoTaskMem(pointer);
                }
            }
        }

        /// <summary>The registered films as JSON; null when the native call failed.</summary>
        public static string? Stocks()
        {
            if (!IsAvailable) return null;
            IntPtr json = NativeStocks();
            return json == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(json);
        }

        /// <summary>The control catalogue for a stock as JSON; null on failure.</summary>
        public static string? Catalogue(string stockId, string documentJson = "{}")
        {
            if (!IsAvailable) return null;
            IntPtr json = NativeCatalogue(stockId, documentJson);
            return json == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(json);
        }

        /// <summary>
        /// Builds one frame. <paramref name="meteringRgba"/> is a linear Rec.2020 RGBA frame of
        /// <paramref name="meteringWidth"/> x <paramref name="meteringHeight"/>; pass null to leave
        /// glare to the renderer. <paramref name="sceneMetering"/> holds 7 floats when given:
        /// highlight stops, tone stops (x, y, z), channel medians (x, y, z).
        /// </summary>
        public static bool TryBuildFrame(
            string stockId,
            string documentJson,
            int width,
            int height,
            long frameIndex,
            float[]? meteringRgba,
            int meteringWidth,
            int meteringHeight,
            float[]? sceneMetering,
            out FotufilmBuiltFrame? frame,
            out string? error)
        {
            frame = null;
            if (!IsAvailable)
            {
                error = LoadError ?? "fotufilm_ffi is unavailable.";
                return false;
            }
            if (meteringRgba != null && meteringRgba.Length < (long)meteringWidth * meteringHeight * 4)
            {
                error = "The metering frame is smaller than its stated size.";
                return false;
            }
            if (sceneMetering != null && sceneMetering.Length != 7)
            {
                error = "Scene metering holds 7 floats.";
                return false;
            }

            var exposure = new float[CubeFloats];
            var filmOutput = new float[CubeFloats];
            var paperOutput = new float[CubeFloats];
            var configuration = new float[ConfigurationCount];
            GCHandle exposureHandle = default, filmHandle = default, paperHandle = default;
            GCHandle configurationHandle = default, meteringHandle = default, sceneHandle = default;
            try
            {
                exposureHandle = GCHandle.Alloc(exposure, GCHandleType.Pinned);
                filmHandle = GCHandle.Alloc(filmOutput, GCHandleType.Pinned);
                paperHandle = GCHandle.Alloc(paperOutput, GCHandleType.Pinned);
                configurationHandle = GCHandle.Alloc(configuration, GCHandleType.Pinned);
                IntPtr metering = IntPtr.Zero;
                if (meteringRgba != null)
                {
                    meteringHandle = GCHandle.Alloc(meteringRgba, GCHandleType.Pinned);
                    metering = meteringHandle.AddrOfPinnedObject();
                }
                IntPtr scene = IntPtr.Zero;
                if (sceneMetering != null)
                {
                    sceneHandle = GCHandle.Alloc(sceneMetering, GCHandleType.Pinned);
                    scene = sceneHandle.AddrOfPinnedObject();
                }

                var output = new FrameOutput
                {
                    StructSize = (uint)Marshal.SizeOf<FrameOutput>(),
                    Exposure = exposureHandle.AddrOfPinnedObject(),
                    FilmOutput = filmHandle.AddrOfPinnedObject(),
                    PaperOutput = paperHandle.AddrOfPinnedObject(),
                    Configuration = configurationHandle.AddrOfPinnedObject(),
                    GrainTiles = IntPtr.Zero,
                    CubeCapacityFloats = (uint)CubeFloats,
                    ConfigurationCapacity = (uint)ConfigurationCount
                };
                int code = NativeBuildFrame(
                    stockId, documentJson, width, height, frameIndex,
                    metering, meteringWidth, meteringHeight, scene, ref output);
                if (code != Ok)
                {
                    error = code == ErrBufferTooSmall
                        ? $"The frame needs {output.CubeDimensionOut}^3 cubes and {output.ConfigurationCountOut} configuration floats."
                        : DescribeError(code);
                    return false;
                }
                if (output.CubeDimensionOut != CubeDimension ||
                    output.ConfigurationCountOut != ConfigurationCount ||
                    output.AbiVersion != AbiVersion)
                {
                    error = $"Unexpected Fotufilm ABI surface ({output.CubeDimensionOut}^3, " +
                            $"{output.ConfigurationCountOut} floats, v{output.AbiVersion}).";
                    return false;
                }

                frame = new FotufilmBuiltFrame(
                    exposure,
                    filmOutput,
                    output.HasPaperOut != 0 ? paperOutput : null,
                    configuration,
                    output.FeatureMaskOut,
                    output.SeedOut,
                    output.FrameWidthOut,
                    output.FrameHeightOut,
                    output.SpatialSupportOut,
                    output.SpatialSupportSansHalationOut,
                    output.LightSupportOut,
                    output.HalationSupportOut,
                    new[]
                    {
                        output.HalationRadius0Out,
                        output.HalationRadius1Out,
                        output.HalationRadius2Out
                    });
                error = null;
                return true;
            }
            finally
            {
                if (exposureHandle.IsAllocated) exposureHandle.Free();
                if (filmHandle.IsAllocated) filmHandle.Free();
                if (paperHandle.IsAllocated) paperHandle.Free();
                if (configurationHandle.IsAllocated) configurationHandle.Free();
                if (meteringHandle.IsAllocated) meteringHandle.Free();
                if (sceneHandle.IsAllocated) sceneHandle.Free();
            }
        }

        private static string DescribeError(int code) => code switch
        {
            ErrInvalidArgument => "fotufilm_ffi rejected an argument.",
            ErrNotInstalled => "The Fotufilm runtime is not installed.",
            ErrBufferTooSmall => "A caller buffer was too small.",
            ErrUnknownStock => "The stock id is not registered.",
            ErrEngine => "The Fotufilm engine failed.",
            ErrAbi => "The Fotufilm ABI surface does not match.",
            ErrInternal => "An internal Fotufilm error occurred.",
            _ => $"Unexpected Fotufilm result code {code}."
        };

        [StructLayout(LayoutKind.Sequential)]
        private struct FrameOutput
        {
            public uint StructSize;
            public uint AbiVersion;
            public IntPtr Exposure;
            public IntPtr FilmOutput;
            public IntPtr PaperOutput;
            public IntPtr Configuration;
            public IntPtr GrainTiles;
            public IntPtr GrainTilesKeyOut;

            public uint CubeCapacityFloats;
            public uint CubeDimensionOut;
            public uint ConfigurationCapacity;
            public uint ConfigurationCountOut;
            public uint GrainTileCapacity;
            public uint GrainTileCountOut;

            public int FeatureMaskOut;
            public uint SeedOut;
            public int HasPaperOut;
            public int FrameWidthOut;
            public int FrameHeightOut;
            public int SpatialSupportOut;
            public int SpatialSupportSansHalationOut;
            public int LightSupportOut;
            public int HalationSupportOut;
            public int HalationRadius0Out;
            public int HalationRadius1Out;
            public int HalationRadius2Out;
            public int MeteredOut;
            public int HasMeteringOut;

            public float SceneHighlightStopsOut;
            public float SceneToneStop0Out;
            public float SceneToneStop1Out;
            public float SceneToneStop2Out;
            public float SceneMedian0Out;
            public float SceneMedian1Out;
            public float SceneMedian2Out;
        }

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "ff_abi_version")]
        private static extern int NativeAbiVersion();

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "ff_install")]
        private static extern int NativeInstall(
            IntPtr stockJsons,
            int count,
            byte[] reflectancePrior,
            long priorLength,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string? grainCacheDirectory);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "ff_stocks")]
        private static extern IntPtr NativeStocks();

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "ff_catalogue")]
        private static extern IntPtr NativeCatalogue(
            [MarshalAs(UnmanagedType.LPUTF8Str)] string stockId,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string documentJson);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "ff_build_frame")]
        private static extern int NativeBuildFrame(
            [MarshalAs(UnmanagedType.LPUTF8Str)] string stockId,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string documentJson,
            int width,
            int height,
            long frameIndex,
            IntPtr meteringFloats,
            int meteringWidth,
            int meteringHeight,
            IntPtr sceneMetering,
            ref FrameOutput output);
    }

    /// <summary>One built Fotufilm frame: the three 33^3 RGBA tables and the engine configuration.</summary>
    internal sealed record FotufilmBuiltFrame(
        float[] Exposure,
        float[] FilmOutput,
        float[]? PaperOutput,
        float[] Configuration,
        int FeatureMask,
        uint Seed,
        int FrameWidth,
        int FrameHeight,
        int SpatialSupport,
        int SpatialSupportSansHalation,
        int LightSupport,
        int HalationSupport,
        int[] HalationPixelRadii);
}
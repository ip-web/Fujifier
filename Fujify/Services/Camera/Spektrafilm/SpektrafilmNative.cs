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

namespace Fujify.Services.Camera.Spektrafilm
{
    /// <summary>
    /// Thin P/Invoke surface over the vendored Spektrafilm engine (spektrafilm_ffi,
    /// C-ABI v2). Pure marshaling: loads the shared/film/paper models by key and
    /// generates the 2 LUT tables (9 with the spatial graph) the upstream JNI
    /// bridge produces. Never throws across the native boundary; failures bubble
    /// up as result codes. Not wired into the camera, renderer, or UI yet.
    /// </summary>
    internal static class SpektrafilmNative
    {
        public const string LibraryName = "spektrafilm_ffi";
        public const int AbiVersion = 2;
        public const int CubeDimension = 65;
        public const int CubeFloats = CubeDimension * CubeDimension * CubeDimension * 4;
        /// <summary>Number of vendored film/print profiles (spektra_film_count).</summary>
        public const int FilmCount = 28;

        public const int Ok = 0;
        public const int ErrInvalidArgument = 1;
        public const int ErrBufferTooSmall = 2;
        public const int ErrTopology = 3;
        public const int ErrEngine = 4;
        public const int ErrInternal = 5;

        private static readonly Lazy<(IntPtr Handle, string? Error)> Load = new(LoadCore);

        public static bool IsAvailable => Load.Value.Handle != IntPtr.Zero;
        public static string? LoadError => Load.Value.Error;

        private static (IntPtr, string?) LoadCore()
        {
            try
            {
                NativeLibraryResolver.EnsureRegistered();
                IntPtr handle = NativeLibraryResolver.DllImportResolver(
                    LibraryName, typeof(SpektrafilmNative).Assembly, null);
                if (handle != IntPtr.Zero) return (handle, null);
                if (NativeLibrary.TryLoad(
                        LibraryName, typeof(SpektrafilmNative).Assembly, searchPath: null, out IntPtr direct))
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

        public static int NativeAbi => IsAvailable ? NativeAbiVersion() : 0;
        public static int NativeFilmCount => IsAvailable ? NativeFilmCountNative() : 0;

        /// <summary>
        /// Generates the requested spectral tables into freshly allocated arrays.
        /// Table 0 is the film LUT, table 1 the print LUT, tables 2..8 the spatial
        /// graph when <see cref="SpektrafilmGenerateRequest.BuildGraph"/> is set.
        /// A stage that was not requested comes back as an empty array.
        /// </summary>
        public static bool TryGenerate(
            SpektrafilmGenerateRequest request,
            out float[][] tables,
            out string? error)
        {
            tables = Array.Empty<float[]>();
            if (!IsAvailable)
            {
                error = LoadError ?? "spektrafilm_ffi is unavailable.";
                return false;
            }
            if (request.FilmOptions.Length != SpektrafilmOptions.FilmOptionCount ||
                request.PrintOptions.Length != SpektrafilmOptions.PrintOptionCount ||
                request.ScanOptions.Length != SpektrafilmOptions.ScanOptionCount)
            {
                error = "The Spektrafilm option arrays have the wrong length.";
                return false;
            }
            if (request.BuildPrint && request.PaperData == null)
            {
                error = "Building the print table needs a paper model.";
                return false;
            }

            try
            {
                int tableCount = request.BuildGraph ? 9 : 2;
                long[] sizes;
                if (request.BuildGraph)
                {
                    // Graph table lengths depend on the spatial passes, so ask the
                    // engine once (query mode: no buffers) and allocate exactly.
                    int query = GenerateCore(request, null, tableCount, out int queried, out sizes, out string? queryError);
                    if (query != Ok)
                    {
                        error = queryError;
                        return false;
                    }
                    if (queried != tableCount)
                    {
                        error = $"The Spektrafilm engine reported {queried} tables, expected {tableCount}.";
                        return false;
                    }
                }
                else
                {
                    sizes = new long[tableCount];
                    sizes[0] = request.BuildFilm ? CubeFloats : 0;
                    sizes[1] = request.BuildPrint ? CubeFloats : 0;
                }

                var outputs = new float[tableCount][];
                for (int i = 0; i < tableCount; i++)
                {
                    outputs[i] = sizes[i] > 0 ? new float[sizes[i]] : Array.Empty<float>();
                }

                int result = GenerateCore(request, outputs, tableCount, out int built, out _, out string? generateError);
                if (result != Ok)
                {
                    error = generateError;
                    return false;
                }
                if (built != tableCount)
                {
                    error = $"The Spektrafilm engine returned {built} tables, expected {tableCount}.";
                    return false;
                }
                tables = outputs;
                error = null;
                return true;
            }
            catch (Exception exception)
            {
                error = exception.Message;
                return false;
            }
        }

        private static int GenerateCore(
            SpektrafilmGenerateRequest request,
            float[][]? outputs,
            int tableCount,
            out int returnedCount,
            out long[] sizes,
            out string? error)
        {
            returnedCount = 0;
            sizes = new long[tableCount];
            error = null;
            GCHandle sharedHandle = default, filmHandle = default, paperHandle = default;
            GCHandle filmOptionsHandle = default, printOptionsHandle = default, scanOptionsHandle = default;
            var tableHandles = new List<GCHandle>(tableCount);
            try
            {
                sharedHandle = GCHandle.Alloc(request.SharedData, GCHandleType.Pinned);
                filmHandle = GCHandle.Alloc(request.FilmData, GCHandleType.Pinned);
                if (request.PaperData != null) paperHandle = GCHandle.Alloc(request.PaperData, GCHandleType.Pinned);
                filmOptionsHandle = GCHandle.Alloc(request.FilmOptions, GCHandleType.Pinned);
                printOptionsHandle = GCHandle.Alloc(request.PrintOptions, GCHandleType.Pinned);
                scanOptionsHandle = GCHandle.Alloc(request.ScanOptions, GCHandleType.Pinned);

                SpektraTable[]? entries = null;
                if (tableCount > 0)
                {
                    entries = new SpektraTable[tableCount];
                    for (int i = 0; i < tableCount; i++)
                    {
                        if (outputs != null && i < outputs.Length && outputs[i].Length > 0)
                        {
                            GCHandle handle = GCHandle.Alloc(outputs[i], GCHandleType.Pinned);
                            tableHandles.Add(handle);
                            entries[i] = new SpektraTable
                            {
                                Data = handle.AddrOfPinnedObject(),
                                Capacity = outputs[i].LongLength
                            };
                        }
                        else
                        {
                            // Query mode: native reports the required floats only.
                            entries[i] = new SpektraTable { Data = IntPtr.Zero, Capacity = 0 };
                        }
                    }
                }

                int code = NativeGenerate(
                    request.SharedKey, request.FilmKey,
                    sharedHandle.AddrOfPinnedObject(), request.SharedData.LongLength,
                    filmHandle.AddrOfPinnedObject(), request.FilmData.LongLength,
                    request.PaperName ?? string.Empty,
                    paperHandle.IsAllocated ? paperHandle.AddrOfPinnedObject() : IntPtr.Zero,
                    request.PaperData?.LongLength ?? 0,
                    request.Positive ? 1 : 0, request.DirectScan ? 1 : 0,
                    request.BuildFilm ? 1 : 0, request.BuildPrint ? 1 : 0,
                    filmOptionsHandle.AddrOfPinnedObject(), printOptionsHandle.AddrOfPinnedObject(),
                    request.FilmDyeOrder, request.PaperDyeOrder,
                    scanOptionsHandle.AddrOfPinnedObject(),
                    request.BuildGraph ? 1 : 0, request.NeedsGlare ? 1 : 0, request.NeedsGrain ? 1 : 0,
                    entries, entries?.Length ?? 0, out returnedCount);
                if (entries != null)
                {
                    for (int i = 0; i < tableCount; i++) sizes[i] = entries[i].SizeOut;
                }
                error = code == Ok ? null : DescribeError(code);
                return code;
            }
            finally
            {
                if (sharedHandle.IsAllocated) sharedHandle.Free();
                if (filmHandle.IsAllocated) filmHandle.Free();
                if (paperHandle.IsAllocated) paperHandle.Free();
                if (filmOptionsHandle.IsAllocated) filmOptionsHandle.Free();
                if (printOptionsHandle.IsAllocated) printOptionsHandle.Free();
                if (scanOptionsHandle.IsAllocated) scanOptionsHandle.Free();
                foreach (GCHandle handle in tableHandles) handle.Free();
            }
        }

        private static string DescribeError(int code) => code switch
        {
            ErrInvalidArgument => "spektrafilm_ffi rejected an argument.",
            ErrBufferTooSmall => "A Spektrafilm output table was too small.",
            ErrTopology => "The spectral model topology does not match the request.",
            ErrEngine => "The Spektrafilm engine failed.",
            ErrInternal => "An internal Spektrafilm error occurred.",
            _ => $"Unexpected Spektrafilm result code {code}."
        };

        [StructLayout(LayoutKind.Sequential)]
        private struct SpektraTable
        {
            public IntPtr Data;
            public long Capacity;
            public long SizeOut;
        }

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "spektra_abi_version")]
        private static extern int NativeAbiVersion();

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "spektra_film_count")]
        private static extern int NativeFilmCountNative();

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, EntryPoint = "spektra_generate")]
        private static extern int NativeGenerate(
            [MarshalAs(UnmanagedType.LPUTF8Str)] string sharedKey,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string filmKey,
            IntPtr sharedData,
            long sharedLength,
            IntPtr filmData,
            long filmLength,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string paperName,
            IntPtr paperData,
            long paperLength,
            int positive,
            int directScan,
            int buildFilm,
            int buildPrint,
            IntPtr filmOptions,
            IntPtr printOptions,
            int filmDyeOrder,
            int paperDyeOrder,
            IntPtr scanOptions,
            int buildGraph,
            int needsGlare,
            int needsGrain,
            [In, Out] SpektraTable[]? tables,
            int tableCapacity,
            out int tableCount);
    }

    /// <summary>One spektra_generate request: model payloads, keys, flags and option arrays.</summary>
    internal sealed record SpektrafilmGenerateRequest(
        string SharedKey,
        string FilmKey,
        byte[] SharedData,
        byte[] FilmData,
        string? PaperName,
        byte[]? PaperData,
        bool Positive,
        bool DirectScan,
        bool BuildFilm,
        bool BuildPrint,
        float[] FilmOptions,
        float[] PrintOptions,
        int FilmDyeOrder,
        int PaperDyeOrder,
        float[] ScanOptions,
        bool BuildGraph,
        bool NeedsGlare,
        bool NeedsGrain);
}

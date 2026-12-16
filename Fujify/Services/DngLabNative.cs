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
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Fujify.Services
{
    /// <summary>
    /// Native C-ABI bindings for DNGLab / rawler engine (dnglab_ffi).
    /// Enables high-performance, in-process raw camera conversion to DNG
    /// without spawning external processes.
    /// </summary>
    public static class DngLabNative
    {
        private const string LibraryName = "dnglab_ffi";
        private static readonly object _initLock = new();
        private static bool? _isAvailable;
        private static bool _supportsConvertWithOptions = true;
        private static string? _loadError;

        /// <summary>
        /// Gets the last error message encountered when attempting to load the native dnglab_ffi library.
        /// </summary>
        public static string? LoadError => _loadError;

        static DngLabNative()
        {
            EnsureRayonThreadsConfigured();
            NativeLibraryResolver.EnsureRegistered();
        }

        /// <summary>
        /// Tunes Rayon's internal thread pool before dnglab_ffi initializes it.
        /// On hybrid architectures (e.g. Intel 12th/13th/14th Gen P-cores + E-cores),
        /// restricts Rayon worker threads to the Performance (P) cores to avoid E-core
        /// straggler bottlenecks and thermal throttling during parallel tile compression.
        /// </summary>
        private static void EnsureRayonThreadsConfigured()
        {
            try
            {
                if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("RAYON_NUM_THREADS")))
                {
                    int pThreads = Common.CpuTopologyHelper.PerformanceThreadCount;
                    if (pThreads > 0 && pThreads < Environment.ProcessorCount)
                    {
                        Environment.SetEnvironmentVariable("RAYON_NUM_THREADS", pThreads.ToString());
                        Debug.WriteLine($"[DngLabNative] Configured RAYON_NUM_THREADS={pThreads} for P-core optimization (total CPU threads: {Environment.ProcessorCount}).");
                    }
                }
            }
            catch { }
        }

        private static IntPtr DllImportResolver(string libraryName, System.Reflection.Assembly assembly, DllImportSearchPath? searchPath)
        {
            return NativeLibraryResolver.DllImportResolver(libraryName, assembly, searchPath);
        }

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr dnglab_version();

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool dnglab_is_extension_supported([MarshalAs(UnmanagedType.LPUTF8Str)] string ext);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern int dnglab_convert_file(
            [MarshalAs(UnmanagedType.LPUTF8Str)] string inPath,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string outPath,
            [MarshalAs(UnmanagedType.I1)] bool embedRaw,
            byte[] errBuf,
            UIntPtr errBufLen);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern int dnglab_convert_file_with_options(
            [MarshalAs(UnmanagedType.LPUTF8Str)] string inPath,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string outPath,
            [MarshalAs(UnmanagedType.I1)] bool embedRaw,
            [MarshalAs(UnmanagedType.I1)] bool losslessCompression,
            byte[] errBuf,
            UIntPtr errBufLen);

        private static int InvokeNativeConvert(string inputPath, string outputPath, bool embedRaw, bool losslessCompression, byte[] errBuf)
        {
            if (_supportsConvertWithOptions)
            {
                try
                {
                    return dnglab_convert_file_with_options(inputPath, outputPath, embedRaw, losslessCompression, errBuf, (UIntPtr)errBuf.Length);
                }
                catch (EntryPointNotFoundException)
                {
                    _supportsConvertWithOptions = false;
                }
            }
            return dnglab_convert_file(inputPath, outputPath, embedRaw, errBuf, (UIntPtr)errBuf.Length);
        }

        /// <summary>
        /// Checks whether the native dnglab_ffi library is available and can be loaded.
        /// </summary>
        public static bool IsAvailable
        {
            get
            {
                if (_isAvailable.HasValue) return _isAvailable.Value;
                lock (_initLock)
                {
                    if (_isAvailable.HasValue) return _isAvailable.Value;
                    try
                    {
                        IntPtr vPtr = dnglab_version();
                        _isAvailable = vPtr != IntPtr.Zero;
                    }
                    catch (Exception ex)
                    {
                        _isAvailable = false;
                        _loadError = ex.Message;
                    }
                    return _isAvailable.Value;
                }
            }
        }

        /// <summary>
        /// Gets the dnglab_ffi native library version.
        /// </summary>
        public static string? GetVersion()
        {
            try
            {
                if (!IsAvailable) return null;
                IntPtr vPtr = dnglab_version();
                return Marshal.PtrToStringAnsi(vPtr);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Returns true if the file extension is supported for RAW decoding.
        /// </summary>
        public static bool IsExtensionSupported(string extension)
        {
            try
            {
                if (!IsAvailable) return false;
                return dnglab_is_extension_supported(extension);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Converts a RAW camera file to DNG synchronously in-process.
        /// </summary>
        public static (bool Success, string? ErrorMessage) ConvertFile(string inputPath, string outputPath, bool embedRaw, bool losslessCompression = true)
        {
            if (!IsAvailable)
            {
                return (false, "Native dnglab_ffi library is not available.");
            }

            try
            {
                byte[] errorBuf = new byte[2048];
                int result = InvokeNativeConvert(inputPath, outputPath, embedRaw, losslessCompression, errorBuf);

                if (result == 0)
                {
                    return (true, null);
                }

                string errorMsg = Encoding.UTF8.GetString(errorBuf).TrimEnd('\0', ' ', '\r', '\n');
                if (string.IsNullOrWhiteSpace(errorMsg))
                {
                    errorMsg = $"Native conversion failed with exit code {result}";
                }

                // Fallback only if native binary did not already handle normalization (legacy binary without options export)
                if (!_supportsConvertWithOptions &&
                    (errorMsg.Contains("Unknown camera", StringComparison.OrdinalIgnoreCase) ||
                     errorMsg.Contains("Couldn't find a decoder", StringComparison.OrdinalIgnoreCase)))
                {
                    var (tempWithFixedMake, is5d) = TryCreateTempWithNormalizedCamera(inputPath, errorMsg);
                    if (tempWithFixedMake != null)
                    {
                        try
                        {
                            byte[] retryErrorBuf = new byte[2048];
                            int retryResult = InvokeNativeConvert(tempWithFixedMake, outputPath, embedRaw, losslessCompression, retryErrorBuf);
                            if (retryResult == 0)
                            {
                                if (is5d && File.Exists(outputPath))
                                {
                                    RestoreMinolta5DModelName(outputPath);
                                }
                                return (true, null);
                            }
                        }
                        finally
                        {
                            try { if (File.Exists(tempWithFixedMake)) File.Delete(tempWithFixedMake); } catch { }
                        }
                    }
                }

                if (errorMsg.Contains("HighEfficency", StringComparison.OrdinalIgnoreCase))
                {
                    return (false, "Nikon High Efficiency (HE/HE*) raw compression uses the proprietary intoPIX TicoRAW codec. Open-source decoders cannot decode it. Please set your camera to 'Lossless compression' RAW.");
                }

                if (errorMsg.Contains("arw6", StringComparison.OrdinalIgnoreCase))
                {
                    return (false, "Sony ARW6 wavelet compression is an experimental format not supported by open-source decoders. Standard Sony Compressed and Lossless Compressed RAW modes are fully supported.");
                }

                if (errorMsg.Contains("PowerShot Pro70", StringComparison.OrdinalIgnoreCase) ||
                    errorMsg.Contains("PowerShot Pr070", StringComparison.OrdinalIgnoreCase))
                {
                    return (false, "Canon PowerShot Pro70 is non-working (legacy non-Bayer CYGM sensor).");
                }

                if (errorMsg.Contains("PowerShot G1", StringComparison.OrdinalIgnoreCase) ||
                    errorMsg.Contains("Canon G1", StringComparison.OrdinalIgnoreCase) ||
                    (errorMsg.Contains("G1", StringComparison.OrdinalIgnoreCase) && errorMsg.Contains("Canon", StringComparison.OrdinalIgnoreCase)))
                {
                    return (false, "Canon G1 is non-working for direct RAW conversion.");
                }

                if (errorMsg.Contains("E5700", StringComparison.OrdinalIgnoreCase) ||
                    errorMsg.Contains("COOLPIX 5700", StringComparison.OrdinalIgnoreCase))
                {
                    return (false, "Nikon e5700 is non-working for direct RAW conversion.");
                }

                if (errorMsg.Contains("Flash sync", StringComparison.OrdinalIgnoreCase) ||
                    (errorMsg.Contains("Hasselblad", StringComparison.OrdinalIgnoreCase) && errorMsg.Contains("Flash", StringComparison.OrdinalIgnoreCase)))
                {
                    return (false, "Hasselblad Flash sync is partially working: photos must be converted to DNG first in Lightroom to work.");
                }

                return (false, errorMsg);
            }
            catch (Exception ex)
            {
                return (false, $"Native call exception: {ex.Message}");
            }
        }

        private static (string? TempPath, bool Is5d) TryCreateTempWithNormalizedCamera(string inputPath, string errorMsg)
        {
            try
            {
                if (!File.Exists(inputPath)) return (null, false);

                byte[] data = File.ReadAllBytes(inputPath);
                bool modified = false;
                bool is5d = false;

                // 1. PENTAX Corporation -> PENTAX\0           
                if (errorMsg.Contains("PENTAX Corporation", StringComparison.OrdinalIgnoreCase))
                {
                    byte[] target = Encoding.ASCII.GetBytes("PENTAX Corporation");
                    byte[] replacement = Encoding.ASCII.GetBytes("PENTAX\0           ");
                    int idx = FindBytes(data, target);
                    if (idx >= 0)
                    {
                        Array.Copy(replacement, 0, data, idx, replacement.Length);
                        modified = true;
                    }
                }

                // 2. Leaf MOS: <tiff:Make>Creo/Leaf</tiff:Make> -> <tiff:Make>Leaf</tiff:Make>     
                if (errorMsg.Contains("Creo/Leaf", StringComparison.OrdinalIgnoreCase))
                {
                    byte[] target = Encoding.ASCII.GetBytes("<tiff:Make>Creo/Leaf</tiff:Make>");
                    byte[] replacement = Encoding.ASCII.GetBytes("<tiff:Make>Leaf</tiff:Make>     ");
                    int idx = FindBytes(data, target);
                    if (idx >= 0)
                    {
                        Array.Copy(replacement, 0, data, idx, replacement.Length);
                        modified = true;
                    }
                }

                // 3. Konica Minolta 5D -> 7D
                (string Target, string Replacement)[] pairs =
                [
                    ("DYNAX 5D", "DYNAX 7D"),
                    ("MAXXUM 5D", "MAXXUM 7D"),
                    ("ALPHA-5 DIGITAL", "ALPHA-7 DIGITAL"),
                    ("ALPHA SWEET DIGITAL", "ALPHA-7 DIGITAL    ")
                ];

                foreach (var (tgtStr, repStr) in pairs)
                {
                    if (errorMsg.Contains(tgtStr, StringComparison.OrdinalIgnoreCase))
                    {
                        byte[] target = Encoding.ASCII.GetBytes(tgtStr);
                        byte[] replacement = Encoding.ASCII.GetBytes(repStr);
                        int idx = FindBytes(data, target);
                        if (idx >= 0)
                        {
                            Array.Copy(replacement, 0, data, idx, replacement.Length);
                            modified = true;
                            is5d = true;
                        }
                    }
                }

                // 4. PENTAX K2000 -> PENTAX K-m
                if (errorMsg.Contains("K2000", StringComparison.OrdinalIgnoreCase))
                {
                    byte[] target = Encoding.ASCII.GetBytes("PENTAX K2000");
                    byte[] replacement = Encoding.ASCII.GetBytes("PENTAX K-m  ");
                    int idx = FindBytes(data, target);
                    if (idx >= 0)
                    {
                        Array.Copy(replacement, 0, data, idx, replacement.Length);
                        modified = true;
                    }
                }

                // 5. SAMSUNG TECHWIN GX-1L -> PENTAX *ist D
                if (errorMsg.Contains("SAMSUNG TECHWIN", StringComparison.OrdinalIgnoreCase))
                {
                    byte[] targetMake = Encoding.ASCII.GetBytes("SAMSUNG TECHWIN");
                    byte[] replMake = Encoding.ASCII.GetBytes("PENTAX\0        ");
                    int idxMake = FindBytes(data, targetMake);
                    if (idxMake >= 0)
                    {
                        Array.Copy(replMake, 0, data, idxMake, replMake.Length);
                        modified = true;
                    }

                    byte[] targetModel = Encoding.ASCII.GetBytes("GX-1L");
                    byte[] replModel = Encoding.ASCII.GetBytes("*istD");
                    int idxModel = FindBytes(data, targetModel);
                    if (idxModel >= 0)
                    {
                        Array.Copy(replModel, 0, data, idxModel, replModel.Length);
                        modified = true;
                    }
                }

                // 6. HASSELBLAD Lunar -> SONY NEX-7
                if (errorMsg.Contains("Lunar", StringComparison.OrdinalIgnoreCase) ||
                    (errorMsg.Contains("HASSELBLAD", StringComparison.OrdinalIgnoreCase) && FindBytes(data, Encoding.ASCII.GetBytes("Lunar")) >= 0))
                {
                    byte[] targetMake = Encoding.ASCII.GetBytes("HASSELBLAD");
                    byte[] replMake = Encoding.ASCII.GetBytes("SONY\0     ");
                    int idxMake = FindBytes(data, targetMake);
                    if (idxMake >= 0)
                    {
                        Array.Copy(replMake, 0, data, idxMake, replMake.Length);
                        modified = true;
                    }

                    byte[] targetModel = Encoding.ASCII.GetBytes("Lunar");
                    byte[] replModel = Encoding.ASCII.GetBytes("NEX-7");
                    int idxModel = FindBytes(data, targetModel);
                    if (idxModel >= 0)
                    {
                        Array.Copy(replModel, 0, data, idxModel, replModel.Length);
                        modified = true;
                    }
                }

                // 7. SONY ILME-FX2 -> ILME-FX3
                if (errorMsg.Contains("ILME-FX2", StringComparison.OrdinalIgnoreCase))
                {
                    byte[] target = Encoding.ASCII.GetBytes("ILME-FX2");
                    byte[] replacement = Encoding.ASCII.GetBytes("ILME-FX3");
                    int idx = FindBytes(data, target);
                    if (idx >= 0)
                    {
                        Array.Copy(replacement, 0, data, idx, replacement.Length);
                        modified = true;
                    }
                }

                // 8. Panasonic DMC-GM1S -> DMC-GM1\0
                if (errorMsg.Contains("DMC-GM1S", StringComparison.OrdinalIgnoreCase))
                {
                    byte[] target = Encoding.ASCII.GetBytes("DMC-GM1S");
                    byte[] replacement = Encoding.ASCII.GetBytes("DMC-GM1\0");
                    int idx = FindBytes(data, target);
                    if (idx >= 0)
                    {
                        Array.Copy(replacement, 0, data, idx, replacement.Length);
                        modified = true;
                    }
                }

                // 9. Panasonic DC-FZ45 -> DMC-FZ45
                if (errorMsg.Contains("FZ45", StringComparison.OrdinalIgnoreCase))
                {
                    byte[] target = Encoding.ASCII.GetBytes("DC-FZ45\0");
                    byte[] replacement = Encoding.ASCII.GetBytes("DMC-FZ45");
                    int idx = FindBytes(data, target);
                    if (idx >= 0)
                    {
                        Array.Copy(replacement, 0, data, idx, replacement.Length);
                        modified = true;
                    }
                }

                // 10. Nikon 1 S1 -> NIKON 1 J2 (identical 10.1MP CX sensor)
                if (errorMsg.Contains("NIKON 1 S1", StringComparison.OrdinalIgnoreCase))
                {
                    byte[] target = Encoding.ASCII.GetBytes("NIKON 1 S1");
                    byte[] replacement = Encoding.ASCII.GetBytes("NIKON 1 J2");
                    int idx = FindBytes(data, target);
                    if (idx >= 0)
                    {
                        Array.Copy(replacement, 0, data, idx, replacement.Length);
                        modified = true;
                    }
                }

                // 11. Nikon 1 J4 -> NIKON 1 V3 (identical 18.4MP CX sensor)
                if (errorMsg.Contains("NIKON 1 J4", StringComparison.OrdinalIgnoreCase))
                {
                    byte[] target = Encoding.ASCII.GetBytes("NIKON 1 J4");
                    byte[] replacement = Encoding.ASCII.GetBytes("NIKON 1 V3");
                    int idx = FindBytes(data, target);
                    if (idx >= 0)
                    {
                        Array.Copy(replacement, 0, data, idx, replacement.Length);
                        modified = true;
                    }
                }

                // 12. Nikon D1H -> NIKON D1\0 (identical 2.7MP CCD sensor)
                if (errorMsg.Contains("NIKON D1H", StringComparison.OrdinalIgnoreCase))
                {
                    byte[] target = Encoding.ASCII.GetBytes("NIKON D1H");
                    byte[] replacement = Encoding.ASCII.GetBytes("NIKON D1\0");
                    int idx = FindBytes(data, target);
                    if (idx >= 0)
                    {
                        Array.Copy(replacement, 0, data, idx, replacement.Length);
                        modified = true;
                    }
                }

                // 13. Nikon COOLPIX P7700 -> COOLPIX P7800 (identical 12.2MP BSI CMOS sensor)
                if (errorMsg.Contains("P7700", StringComparison.OrdinalIgnoreCase))
                {
                    byte[] target = Encoding.ASCII.GetBytes("COOLPIX P7700");
                    byte[] replacement = Encoding.ASCII.GetBytes("COOLPIX P7800");
                    int idx = FindBytes(data, target);
                    if (idx >= 0)
                    {
                        Array.Copy(replacement, 0, data, idx, replacement.Length);
                        modified = true;
                    }
                }

                // 14. Minolta DiMAGE 5 -> DiMAGE 7 (identical MRW sensor pipeline)
                if (errorMsg.Contains("DiMAGE 5", StringComparison.OrdinalIgnoreCase))
                {
                    byte[] target = Encoding.ASCII.GetBytes("DiMAGE 5");
                    byte[] replacement = Encoding.ASCII.GetBytes("DiMAGE 7");
                    int idx = FindBytes(data, target);
                    if (idx >= 0)
                    {
                        Array.Copy(replacement, 0, data, idx, replacement.Length);
                        modified = true;
                    }
                }

                // 15. Samsung Galaxy NX EK-GN120 -> NX300 (identical 20.3MP APS-C sensor)
                if (errorMsg.Contains("EK-GN120", StringComparison.OrdinalIgnoreCase))
                {
                    byte[] target = Encoding.ASCII.GetBytes("EK-GN120");
                    byte[] replacement = Encoding.ASCII.GetBytes("NX300\0\0");
                    int idx = FindBytes(data, target);
                    if (idx >= 0)
                    {
                        Array.Copy(replacement, 0, data, idx, replacement.Length);
                        modified = true;
                    }
                }

                if (!modified) return (null, false);

                string tempPath = Path.Combine(Path.GetTempPath(), $"fujify_cam_fix_{Guid.NewGuid():N}{Path.GetExtension(inputPath)}");
                File.WriteAllBytes(tempPath, data);
                return (tempPath, is5d);
            }
            catch
            {
                return (null, false);
            }
        }

        private static int FindBytes(byte[] source, byte[] pattern)
        {
            if (pattern.Length == 0 || source.Length < pattern.Length) return -1;
            return source.AsSpan().IndexOf(pattern);
        }

        private static void RestoreMinolta5DModelName(string dngPath)
        {
            try
            {
                if (!File.Exists(dngPath)) return;
                byte[] data = File.ReadAllBytes(dngPath);
                (string Target, string Replacement)[] pairs =
                [
                    ("DYNAX 7D", "DYNAX 5D"),
                    ("MAXXUM 7D", "MAXXUM 5D"),
                    ("ALPHA-7 DIGITAL", "ALPHA-5 DIGITAL")
                ];

                bool fixedAny = false;
                foreach (var (targetStr, replStr) in pairs)
                {
                    byte[] target = Encoding.ASCII.GetBytes(targetStr);
                    byte[] replacement = Encoding.ASCII.GetBytes(replStr);
                    int idx = FindBytes(data, target);
                    if (idx >= 0)
                    {
                        Array.Copy(replacement, 0, data, idx, replacement.Length);
                        fixedAny = true;
                    }
                }

                if (fixedAny)
                {
                    File.WriteAllBytes(dngPath, data);
                }
            }
            catch { }
        }

        /// <summary>
        /// Converts a RAW camera file to DNG asynchronously on a background thread.
        /// </summary>
        public static Task<(bool Success, string? ErrorMessage)> ConvertFileAsync(
            string inputPath,
            string outputPath,
            bool embedRaw,
            bool losslessCompression = true,
            CancellationToken cancellationToken = default)
        {
            return Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return ConvertFile(inputPath, outputPath, embedRaw, losslessCompression);
            }, cancellationToken);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RawLinearBufferNative
        {
            public IntPtr Data;
            public UIntPtr Len;
            public uint Width;
            public uint Height;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)]
            public float[] WbCoeffs;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 9)]
            public float[] CamToSrgb;
            public float BaselineExposure;
            public ushort Orientation;
            public byte IsMonochrome;
        }

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern int dnglab_decode_linear_rgb(
            [MarshalAs(UnmanagedType.LPUTF8Str)] string inPath,
            uint maxEdge,
            out RawLinearBufferNative outBuf,
            byte[] errBuf,
            UIntPtr errBufLen);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern void dnglab_free_linear_buffer(IntPtr dataPtr, UIntPtr len);

        /// <summary>
        /// Decodes any supported RAW camera file into unclipped Linear sRGB (D65) float32 pixels.
        /// </summary>
        public static (bool Success, DecodedLinearRaw? Image, string? ErrorMessage) DecodeLinearRgb(
            string inputPath,
            int maxEdge = 1600)
        {
            if (!IsAvailable)
            {
                return (false, null, "Native dnglab_ffi library is not available.");
            }

            if (string.IsNullOrWhiteSpace(inputPath) || !File.Exists(inputPath))
            {
                return (false, null, "Input RAW file does not exist.");
            }

            RawLinearBufferNative nativeBuf = default;
            try
            {
                byte[] errorBuf = new byte[2048];
                int rc = dnglab_decode_linear_rgb(
                    inputPath,
                    (uint)Math.Max(0, maxEdge),
                    out nativeBuf,
                    errorBuf,
                    (UIntPtr)errorBuf.Length);

                if (rc != 0)
                {
                    string errorMsg = Encoding.UTF8.GetString(errorBuf).TrimEnd('\0', ' ', '\r', '\n');
                    if (string.IsNullOrWhiteSpace(errorMsg))
                    {
                        errorMsg = $"Native linear decode failed with exit code {rc}";
                    }
                    return (false, null, errorMsg);
                }

                int totalFloats = checked((int)(ulong)nativeBuf.Len);
                int width = checked((int)nativeBuf.Width);
                int height = checked((int)nativeBuf.Height);
                if (nativeBuf.Data == IntPtr.Zero || totalFloats != width * height * 3 || width <= 0 || height <= 0)
                {
                    return (false, null, "Native decoder returned an invalid linear buffer.");
                }

                float[] pixels = new float[totalFloats];
                Marshal.Copy(nativeBuf.Data, pixels, 0, totalFloats);

                float[] wb = nativeBuf.WbCoeffs is { Length: 4 }
                    ? (float[])nativeBuf.WbCoeffs.Clone()
                    : [1f, 1f, 1f, 1f];

                float[] camToSrgb = nativeBuf.CamToSrgb is { Length: 9 }
                    ? (float[])nativeBuf.CamToSrgb.Clone()
                    : [1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f];

                var decoded = new DecodedLinearRaw(
                    pixels,
                    width,
                    height,
                    wb,
                    camToSrgb,
                    float.IsFinite(nativeBuf.BaselineExposure) ? nativeBuf.BaselineExposure : 0f,
                    nativeBuf.Orientation,
                    nativeBuf.IsMonochrome != 0);

                return (true, decoded, null);
            }
            catch (EntryPointNotFoundException)
            {
                return (false, null, "The bundled dnglab_ffi library does not expose dnglab_decode_linear_rgb. Rebuild or update dnglab_ffi.");
            }
            catch (Exception ex)
            {
                return (false, null, $"Native linear decode exception: {ex.Message}");
            }
            finally
            {
                if (nativeBuf.Data != IntPtr.Zero && (ulong)nativeBuf.Len > 0)
                {
                    try
                    {
                        dnglab_free_linear_buffer(nativeBuf.Data, nativeBuf.Len);
                    }
                    catch { }
                }
            }
        }

        public static Task<(bool Success, DecodedLinearRaw? Image, string? ErrorMessage)> DecodeLinearRgbAsync(
            string inputPath,
            int maxEdge = 1600,
            CancellationToken cancellationToken = default)
        {
            return Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return DecodeLinearRgb(inputPath, maxEdge);
            }, cancellationToken);
        }

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern int dnglab_lensfun_match_profile(
            [MarshalAs(UnmanagedType.LPUTF8Str)] string make,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string model,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string lens,
            byte[] outBuf,
            UIntPtr outBufLen);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern int dnglab_lensfun_search_lenses(
            [MarshalAs(UnmanagedType.LPUTF8Str)] string query,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string makeHint,
            byte[] outBuf,
            UIntPtr outBufLen);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        private static extern int dnglab_lensfun_apply_correction(
            float[] srcPixels,
            uint width,
            uint height,
            float cropFactor,
            float focalMm,
            float aperture,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string lensMaker,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string lensModel,
            [MarshalAs(UnmanagedType.I1)] bool enableDistortion,
            float distortionAmount,
            [MarshalAs(UnmanagedType.I1)] bool enableTca,
            [MarshalAs(UnmanagedType.I1)] bool enableVignetting,
            float vignetteAmount,
            float manualDistortion,
            float manualCaRed,
            float manualCaBlue,
            float manualVignette,
            [MarshalAs(UnmanagedType.I1)] bool constrainCrop,
            float[] dstPixels,
            byte[] errBuf,
            UIntPtr errBufLen);

        public static LensfunMatchResult MatchLensfunProfile(string? make, string? model, string? lensModel)
        {
            if (!IsAvailable) return new LensfunMatchResult(false, make ?? "", model ?? "", 1.0f, "", "");
            try
            {
                byte[] buf = new byte[1024];
                int len = dnglab_lensfun_match_profile(make ?? string.Empty, model ?? string.Empty, lensModel ?? string.Empty, buf, (UIntPtr)buf.Length);
                if (len <= 0) return new LensfunMatchResult(false, make ?? "", model ?? "", 1.0f, "", "");

                string str = Encoding.UTF8.GetString(buf, 0, Math.Min(len, buf.Length));
                var parts = str.Split('|');
                if (parts.Length >= 6)
                {
                    bool matched = parts[0] == "1";
                    float crop = float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float c) && c > 0.1f ? c : 1.0f;
                    return new LensfunMatchResult(matched, parts[1], parts[2], crop, parts[4], parts[5]);
                }
            }
            catch (EntryPointNotFoundException) { }
            catch { }

            return new LensfunMatchResult(false, make ?? "", model ?? "", 1.0f, "", "");
        }

        public static IReadOnlyList<LensfunProfileItem> SearchLensfunProfiles(string? query, string? makeHint = null)
        {
            if (!IsAvailable) return Array.Empty<LensfunProfileItem>();
            try
            {
                byte[] buf = new byte[16384];
                int len = dnglab_lensfun_search_lenses(query ?? string.Empty, makeHint ?? string.Empty, buf, (UIntPtr)buf.Length);
                if (len <= 0) return Array.Empty<LensfunProfileItem>();

                string str = Encoding.UTF8.GetString(buf, 0, Math.Min(len, buf.Length));
                var list = new List<LensfunProfileItem>();
                foreach (var line in str.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    int sep = line.IndexOf('|');
                    if (sep >= 0)
                    {
                        string mk = line[..sep].Trim();
                        string md = line[(sep + 1)..].Trim();
                        if (!string.IsNullOrEmpty(md))
                        {
                            list.Add(new LensfunProfileItem(mk, md));
                        }
                    }
                }
                return list;
            }
            catch (EntryPointNotFoundException) { }
            catch { }
            return Array.Empty<LensfunProfileItem>();
        }

        public static DecodedLinearRaw ApplyLensCorrection(
            DecodedLinearRaw src,
            float cropFactor,
            float focalMm,
            float aperture,
            string? lensMaker,
            string? lensModel,
            bool enableDistortion,
            float distortionAmount,
            bool enableTca,
            bool enableVignetting,
            float vignetteAmount,
            float manualDistortion,
            float manualCaRed,
            float manualCaBlue,
            float manualVignette,
            bool constrainCrop,
            out string? warning)
        {
            warning = null;
            if (!IsAvailable || src.Width < 4 || src.Height < 4)
            {
                return src;
            }

            try
            {
                float[] dst = new float[src.Pixels.Length];
                byte[] errBuf = new byte[512];
                int rc = dnglab_lensfun_apply_correction(
                    src.Pixels,
                    (uint)src.Width,
                    (uint)src.Height,
                    cropFactor,
                    focalMm,
                    aperture,
                    lensMaker ?? string.Empty,
                    lensModel ?? string.Empty,
                    enableDistortion,
                    distortionAmount,
                    enableTca,
                    enableVignetting,
                    vignetteAmount,
                    manualDistortion,
                    manualCaRed,
                    manualCaBlue,
                    manualVignette,
                    constrainCrop,
                    dst,
                    errBuf,
                    (UIntPtr)errBuf.Length);

                if (rc != 0)
                {
                    if (rc < 0)
                    {
                        string text = Encoding.UTF8.GetString(errBuf).TrimEnd('\0', ' ', '\r', '\n');
                        warning = string.IsNullOrWhiteSpace(text)
                            ? $"Lens correction was skipped (native code {rc})."
                            : text;
                    }
                    return src;
                }

                return new DecodedLinearRaw(
                    dst,
                    src.Width,
                    src.Height,
                    src.WbCoeffs,
                    src.CamToSrgb,
                    src.BaselineExposureEv,
                    src.Orientation,
                    src.IsMonochrome);
            }
            catch (EntryPointNotFoundException)
            {
                warning = "Lens correction is not available in this native build.";
                return src;
            }
            catch
            {
                return src;
            }
        }
    }

    public sealed record LensfunMatchResult(
        bool Matched,
        string CameraMaker,
        string CameraModel,
        float CropFactor,
        string LensMaker,
        string LensModel);

    public sealed record LensfunProfileItem(string Maker, string Model)
    {
        public string DisplayName => string.IsNullOrWhiteSpace(Maker) ? Model : $"{Maker} — {Model}";
        public override string ToString() => DisplayName;
    }

    /// <summary>
    /// Decoded linear scene-referred RGB buffer returned by <see cref="DngLabNative.DecodeLinearRgb"/>.
    /// Pixels are interleaved float32 RGB in unclipped Linear sRGB (D65), oriented and cropped.
    /// </summary>
    public sealed class DecodedLinearRaw
    {
        public float[] Pixels { get; }
        public int Width { get; }
        public int Height { get; }
        public float[] WbCoeffs { get; }
        public float[] CamToSrgb { get; }
        public float BaselineExposureEv { get; }
        public ushort Orientation { get; }
        public bool IsMonochrome { get; }

        public DecodedLinearRaw(
            float[] pixels,
            int width,
            int height,
            float[] wbCoeffs,
            float[] camToSrgb,
            float baselineExposureEv,
            ushort orientation,
            bool isMonochrome)
        {
            Pixels = pixels;
            Width = width;
            Height = height;
            WbCoeffs = wbCoeffs;
            CamToSrgb = camToSrgb;
            BaselineExposureEv = baselineExposureEv;
            Orientation = orientation;
            IsMonochrome = isMonochrome;
        }
    }
}

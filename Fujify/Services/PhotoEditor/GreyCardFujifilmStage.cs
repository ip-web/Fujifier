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
using System.Runtime.InteropServices;

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// The GreyCard side of the Fujifilm finish: LUT caching by kind and
    /// the standalone stage over a caller-owned linear Rec.2020 buffer.
    /// The caller verifies official LUT bytes by SHA-256 first; nothing
    /// here reads a file.
    /// </summary>
    internal static class GreyCardFujifilmStage
    {
        public static uint KindOf(FilmProfileId id) => (uint)id;

        public static bool SetLut(IntPtr engine, FilmProfileId id, byte[] cubeBytes, out string? error)
        {
            error = null;
            if (cubeBytes.Length == 0)
            {
                error = "LUT is empty.";
                return false;
            }
            byte[] buffer = new byte[1024];
            int code = GreyCardNative.gc_lut_set(
                engine, KindOf(id), cubeBytes, (UIntPtr)cubeBytes.Length, buffer, (UIntPtr)buffer.Length);
            if (code != GreyCardNative.Ok)
            {
                error = GreyCardNative.ErrorText(buffer);
                return false;
            }
            return true;
        }

        public static void ClearLut(IntPtr engine, FilmProfileId id) =>
            GreyCardNative.gc_lut_clear(engine, KindOf(id));

        public static bool Apply(
            IntPtr engine,
            FilmProfileId id,
            float strength,
            bool preserveHue,
            float exposureEv,
            float[] linearRec2020,
            out string? error,
            float colorChrome = 0f,
            float fxBlue = 0f)
        {
            error = null;
            if (linearRec2020.Length % 3 != 0)
            {
                error = "Buffer is not a whole number of RGB pixels.";
                return false;
            }

            var parameters = new GreyCardNative.GcFujifilmParams
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcFujifilmParams>(),
                AbiVersion = GreyCardNative.AbiVersion,
                Strength = Math.Clamp(strength, 0f, 1f),
                Flags = preserveHue ? GreyCardNative.FujifilmPreserveHue : 0u,
                ExposureEv = exposureEv,
                ColorChrome = Math.Clamp(colorChrome, 0f, 1f),
                FxBlue = Math.Clamp(fxBlue, 0f, 1f)
            };

            var handle = GCHandle.Alloc(linearRec2020, GCHandleType.Pinned);
            byte[] buffer = new byte[1024];
            try
            {
                int code = GreyCardNative.gc_fujifilm_apply(
                    engine, KindOf(id), ref parameters, handle.AddrOfPinnedObject(),
                    (UIntPtr)linearRec2020.Length, buffer, (UIntPtr)buffer.Length);
                if (code != GreyCardNative.Ok)
                {
                    error = GreyCardNative.ErrorText(buffer);
                    return false;
                }
                return true;
            }
            finally
            {
                handle.Free();
            }
        }

        public static bool EncodeFLog2(float[] values, out string? error)
        {
            error = null;
            var handle = GCHandle.Alloc(values, GCHandleType.Pinned);
            byte[] buffer = new byte[512];
            try
            {
                int code = GreyCardNative.gc_flog2_encode(
                    handle.AddrOfPinnedObject(), (UIntPtr)values.Length, buffer, (UIntPtr)buffer.Length);
                if (code != GreyCardNative.Ok)
                {
                    error = GreyCardNative.ErrorText(buffer);
                    return false;
                }
                return true;
            }
            finally
            {
                handle.Free();
            }
        }
    }
}
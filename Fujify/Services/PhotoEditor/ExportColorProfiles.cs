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
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// Output colour management for export: converts linear sRGB (D65) working
    /// pixels into a chosen output space and builds a v2 matrix/TRC ICC profile.
    /// The profile writer is self-contained: no lcms or platform dependency.
    /// </summary>
    public static class ExportColorProfiles
    {
        private const int TrcSteps = 1024;
        private const uint ProfileVersion = 0x02100000;

        private static readonly double[] SrgbToXyz = BuildRgbToXyz(
            0.6400, 0.3300, 0.3000, 0.6000, 0.1500, 0.0600, 0.3127, 0.3290);

        private static readonly double[] D65 = WhiteXyz(0.3127, 0.3290);
        private static readonly double[] D50 = WhiteXyz(0.3457, 0.3585);

        private static readonly Dictionary<ExportColorSpace, SpaceDefinition> Definitions = BuildDefinitions();
        private static readonly ConcurrentDictionary<ExportColorSpace, byte[]> IccCache = new();

        private sealed class SpaceDefinition
        {
            public required string Description { get; init; }
            public required double[] WorkingToOutput { get; init; }
            public required double[] ProfileToXyzD50 { get; init; }
            public required double Gamma { get; init; }
            public required Func<double, double> ToLinear { get; init; }
            public required Func<double, double> FromLinear { get; init; }
        }

        private static Dictionary<ExportColorSpace, SpaceDefinition> BuildDefinitions()
        {
            return new Dictionary<ExportColorSpace, SpaceDefinition>
            {
                [ExportColorSpace.Srgb] = Make(
                    "Fujify sRGB",
                    0.6400, 0.3300, 0.3000, 0.6000, 0.1500, 0.0600, 0.3127, 0.3290,
                    0.0, SrgbToLinear, SrgbFromLinear),
                [ExportColorSpace.DisplayP3] = Make(
                    "Fujify Display P3",
                    0.6800, 0.3200, 0.2650, 0.6900, 0.1500, 0.0600, 0.3127, 0.3290,
                    0.0, SrgbToLinear, SrgbFromLinear),
                [ExportColorSpace.AdobeRgb] = Make(
                    "Fujify Adobe RGB (1998)",
                    0.6400, 0.3300, 0.2100, 0.7100, 0.1500, 0.0600, 0.3127, 0.3290,
                    563.0 / 256.0, AdobeToLinear, AdobeFromLinear),
                [ExportColorSpace.Rec2020] = Make(
                    "Fujify Rec.2020",
                    0.7080, 0.2920, 0.1700, 0.7970, 0.1310, 0.0460, 0.3127, 0.3290,
                    0.0, SrgbToLinear, SrgbFromLinear),
                [ExportColorSpace.ProPhoto] = Make(
                    "Fujify ProPhoto RGB",
                    0.7347, 0.2653, 0.1596, 0.8404, 0.0366, 0.0001, 0.3457, 0.3585,
                    461.0 / 256.0, ProPhotoToLinear, ProPhotoFromLinear)
            };
        }

        private static SpaceDefinition Make(
            string description,
            double xr, double yr, double xg, double yg, double xb, double yb,
            double wx, double wy, double gamma,
            Func<double, double> toLinear,
            Func<double, double> fromLinear)
        {
            double[] white = WhiteXyz(wx, wy);
            double[] nativeToXyz = BuildRgbToXyz(xr, yr, xg, yg, xb, yb, wx, wy);
            double[] xyzToNative = Invert(nativeToXyz);
            double[] adaptWorkingToNative = IsClose(white, D65) ? Identity() : Bradford(D65, white);
            double[] workingToOutput = Multiply(xyzToNative, Multiply(adaptWorkingToNative, SrgbToXyz));
            double[] chad = IsClose(white, D50) ? Identity() : Bradford(white, D50);
            double[] profileToXyzD50 = Multiply(chad, nativeToXyz);
            return new SpaceDefinition
            {
                Description = description,
                WorkingToOutput = workingToOutput,
                ProfileToXyzD50 = profileToXyzD50,
                Gamma = gamma,
                ToLinear = toLinear,
                FromLinear = fromLinear
            };
        }

        public static string DisplayName(ExportColorSpace space) => space switch
        {
            ExportColorSpace.Srgb => "sRGB",
            ExportColorSpace.DisplayP3 => "Display P3",
            ExportColorSpace.AdobeRgb => "Adobe RGB",
            ExportColorSpace.Rec2020 => "Rec.2020",
            ExportColorSpace.ProPhoto => "ProPhoto",
            _ => "sRGB"
        };

        /// <summary>Decodes sRGB-encoded display floats into linear light, in place.</summary>
        public static void SrgbToLinearInPlace(float[] rgb, CancellationToken ct = default)
        {
            int n = rgb.Length;
            Parallel.For(0, n, new ParallelOptions { CancellationToken = ct }, i =>
            {
                float v = rgb[i];
                rgb[i] = v <= 0f ? 0f : v >= 1f ? 1f : FLog2ColorPipeline.SrgbToLinearChannel(v);
            });
        }

        /// <summary>
        /// Converts linear sRGB (D65) working pixels into the output space in place:
        /// matrix to the output primaries, clamp to [0,1], then the output transfer curve.
        /// </summary>
        public static void LinearWorkingToOutput(
            float[] rgb, int width, int height, ExportColorSpace space, CancellationToken ct = default)
        {
            double[] m = Definitions[space].WorkingToOutput;
            Func<double, double> encode = Definitions[space].FromLinear;
            Parallel.For(0, height, new ParallelOptions { CancellationToken = ct }, y =>
            {
                int row = y * width * 3;
                for (int x = 0; x < width; x++)
                {
                    int i = row + x * 3;
                    double r = rgb[i], g = rgb[i + 1], b = rgb[i + 2];
                    double or = m[0] * r + m[1] * g + m[2] * b;
                    double og = m[3] * r + m[4] * g + m[5] * b;
                    double ob = m[6] * r + m[7] * g + m[8] * b;
                    rgb[i] = (float)encode(Clamp01(or));
                    rgb[i + 1] = (float)encode(Clamp01(og));
                    rgb[i + 2] = (float)encode(Clamp01(ob));
                }
            });
        }

        public static byte[] GetIcc(ExportColorSpace space)
        {
            return IccCache.GetOrAdd(space, BuildIcc);
        }

        private static byte[] BuildIcc(ExportColorSpace space)
        {
            SpaceDefinition def = Definitions[space];
            double[] m = def.ProfileToXyzD50;

            var tags = new List<(string Signature, byte[] Data)>
            {
                ("desc", DescriptionTag(def.Description)),
                ("cprt", TextTag("No copyright, use freely")),
                ("wtpt", XyzTag(D50[0], D50[1], D50[2])),
                ("rXYZ", XyzTag(m[0], m[3], m[6])),
                ("gXYZ", XyzTag(m[1], m[4], m[7])),
                ("bXYZ", XyzTag(m[2], m[5], m[8])),
                ("rTRC", CurveTag(def)),
                ("gTRC", CurveTag(def)),
                ("bTRC", CurveTag(def))
            };
            tags.Sort((a, b) => string.CompareOrdinal(a.Signature, b.Signature));

            int tagTableBytes = 4 + tags.Count * 12;
            int offset = 128 + tagTableBytes;
            var offsets = new int[tags.Count];
            for (int i = 0; i < tags.Count; i++)
            {
                offsets[i] = offset;
                offset += Align4(tags[i].Data.Length);
            }

            var profile = new byte[offset];
            WriteU32(profile, 0, (uint)profile.Length);
            WriteU32(profile, 4, 0);
            WriteU32(profile, 8, ProfileVersion);
            WriteAscii(profile, 12, "mntr");
            WriteAscii(profile, 16, "RGB ");
            WriteAscii(profile, 20, "XYZ ");
            DateTime now = DateTime.UtcNow;
            WriteU16(profile, 24, (ushort)now.Year);
            WriteU16(profile, 26, (ushort)now.Month);
            WriteU16(profile, 28, (ushort)now.Day);
            WriteU16(profile, 30, (ushort)now.Hour);
            WriteU16(profile, 32, (ushort)now.Minute);
            WriteU16(profile, 34, (ushort)now.Second);
            WriteAscii(profile, 36, "acsp");
            WriteU32(profile, 40, 0);
            WriteU32(profile, 44, 0);
            WriteAscii(profile, 48, "Fjfy");
            WriteU32(profile, 52, 0);
            WriteU32(profile, 56, 0);
            WriteU32(profile, 60, 0);
            WriteU32(profile, 64, 0);
            WriteU32(profile, 68, 0x0000F6D6);
            WriteU32(profile, 72, 0x00010000);
            WriteU32(profile, 76, 0x0000D32D);
            WriteU32(profile, 80, 0);
            WriteU32(profile, 84, 0);
            WriteU32(profile, 88, 0);
            WriteU32(profile, 92, 0);
            WriteU32(profile, 96, 0);
            WriteU32(profile, 100, 0);
            WriteU32(profile, 104, 0);
            WriteU32(profile, 108, 0);
            WriteU32(profile, 112, 0);
            WriteU32(profile, 116, 0);
            WriteU32(profile, 120, 0);
            WriteU32(profile, 124, 0);

            WriteU32(profile, 128, (uint)tags.Count);
            for (int i = 0; i < tags.Count; i++)
            {
                int entry = 132 + i * 12;
                WriteAscii(profile, entry, tags[i].Signature);
                WriteU32(profile, entry + 4, (uint)offsets[i]);
                WriteU32(profile, entry + 8, (uint)tags[i].Data.Length);
                tags[i].Data.CopyTo(profile, offsets[i]);
            }

            return profile;
        }

        private static byte[] DescriptionTag(string text)
        {
            byte[] ascii = Encoding.ASCII.GetBytes(text + "\0");
            var data = new byte[12 + ascii.Length + 4 + 4 + 2 + 1 + 67];
            WriteAscii(data, 0, "desc");
            WriteU32(data, 8, (uint)ascii.Length);
            ascii.CopyTo(data, 12);
            return data;
        }

        private static byte[] TextTag(string text)
        {
            byte[] ascii = Encoding.ASCII.GetBytes(text + "\0");
            var data = new byte[8 + ascii.Length];
            WriteAscii(data, 0, "text");
            ascii.CopyTo(data, 8);
            return data;
        }

        private static byte[] XyzTag(double x, double y, double z)
        {
            var data = new byte[20];
            WriteAscii(data, 0, "XYZ ");
            WriteS15F16(data, 8, x);
            WriteS15F16(data, 12, y);
            WriteS15F16(data, 16, z);
            return data;
        }

        private static byte[] CurveTag(SpaceDefinition definition)
        {
            if (definition.Gamma > 0.0)
            {
                var gammaCurve = new byte[14];
                WriteAscii(gammaCurve, 0, "curv");
                WriteU32(gammaCurve, 8, 1);
                WriteU16(gammaCurve, 12, (ushort)Math.Round(definition.Gamma * 256.0));
                return gammaCurve;
            }

            var data = new byte[12 + TrcSteps * 2];
            WriteAscii(data, 0, "curv");
            WriteU32(data, 8, TrcSteps);
            for (int i = 0; i < TrcSteps; i++)
            {
                double v = definition.ToLinear(i / (double)(TrcSteps - 1));
                int u = (int)Math.Round(Clamp01(v) * 65535.0);
                WriteU16(data, 12 + i * 2, (ushort)u);
            }
            return data;
        }

        private static double SrgbToLinear(double v) =>
            v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);

        private static double SrgbFromLinear(double v) =>
            v <= 0.0031308 ? 12.92 * v : 1.055 * Math.Pow(v, 1.0 / 2.4) - 0.055;

        private static double AdobeToLinear(double v) => Math.Pow(v, 563.0 / 256.0);

        private static double AdobeFromLinear(double v) => Math.Pow(v, 256.0 / 563.0);

        private static double ProPhotoToLinear(double v) => Math.Pow(v, 461.0 / 256.0);

        private static double ProPhotoFromLinear(double v) => Math.Pow(v, 256.0 / 461.0);

        private static double[] WhiteXyz(double x, double y) => new[] { x / y, 1.0, (1.0 - x - y) / y };

        private static double[] BuildRgbToXyz(
            double xr, double yr, double xg, double yg, double xb, double yb, double wx, double wy)
        {
            double[] m =
            {
                xr / yr, xg / yg, xb / yb,
                1.0, 1.0, 1.0,
                (1.0 - xr - yr) / yr, (1.0 - xg - yg) / yg, (1.0 - xb - yb) / yb
            };
            double[] w = WhiteXyz(wx, wy);
            double[] scale = MultiplyVector(Invert(m), w);
            return new[]
            {
                m[0] * scale[0], m[1] * scale[1], m[2] * scale[2],
                m[3] * scale[0], m[4] * scale[1], m[5] * scale[2],
                m[6] * scale[0], m[7] * scale[1], m[8] * scale[2]
            };
        }

        private static double[] Bradford(double[] sourceWhite, double[] destWhite)
        {
            double[] m =
            {
                0.8951, 0.2664, -0.1614,
                -0.7502, 1.7135, 0.0367,
                0.0389, -0.0685, 1.0296
            };
            double[] src = MultiplyVector(m, sourceWhite);
            double[] dst = MultiplyVector(m, destWhite);
            var diag = new double[9];
            diag[0] = dst[0] / src[0];
            diag[4] = dst[1] / src[1];
            diag[8] = dst[2] / src[2];
            return Multiply(Invert(m), Multiply(diag, m));
        }

        private static double[] Identity() => new double[] { 1, 0, 0, 0, 1, 0, 0, 0, 1 };

        private static double[] Multiply(double[] a, double[] b)
        {
            var r = new double[9];
            for (int row = 0; row < 3; row++)
            {
                for (int col = 0; col < 3; col++)
                {
                    r[row * 3 + col] =
                        a[row * 3] * b[col] +
                        a[row * 3 + 1] * b[3 + col] +
                        a[row * 3 + 2] * b[6 + col];
                }
            }
            return r;
        }

        private static double[] MultiplyVector(double[] m, double[] v)
        {
            return new[]
            {
                m[0] * v[0] + m[1] * v[1] + m[2] * v[2],
                m[3] * v[0] + m[4] * v[1] + m[5] * v[2],
                m[6] * v[0] + m[7] * v[1] + m[8] * v[2]
            };
        }

        private static double[] Invert(double[] m)
        {
            double a = m[0], b = m[1], c = m[2];
            double d = m[3], e = m[4], f = m[5];
            double g = m[6], h = m[7], i = m[8];
            double det = a * (e * i - f * h) - b * (d * i - f * g) + c * (d * h - e * g);
            double inv = 1.0 / det;
            return new[]
            {
                (e * i - f * h) * inv, (c * h - b * i) * inv, (b * f - c * e) * inv,
                (f * g - d * i) * inv, (a * i - c * g) * inv, (c * d - a * f) * inv,
                (d * h - e * g) * inv, (b * g - a * h) * inv, (a * e - b * d) * inv
            };
        }

        private static bool IsClose(double[] a, double[] b)
        {
            for (int i = 0; i < 3; i++)
            {
                if (Math.Abs(a[i] - b[i]) > 1e-6)
                {
                    return false;
                }
            }
            return true;
        }

        private static double Clamp01(double v) => v < 0.0 ? 0.0 : v > 1.0 ? 1.0 : v;

        private static int Align4(int n) => (n + 3) & ~3;

        private static void WriteU16(byte[] buffer, int offset, ushort value)
        {
            buffer[offset] = (byte)(value >> 8);
            buffer[offset + 1] = (byte)value;
        }

        private static void WriteU32(byte[] buffer, int offset, uint value)
        {
            buffer[offset] = (byte)(value >> 24);
            buffer[offset + 1] = (byte)(value >> 16);
            buffer[offset + 2] = (byte)(value >> 8);
            buffer[offset + 3] = (byte)value;
        }

        private static void WriteS15F16(byte[] buffer, int offset, double value)
        {
            int fixedValue = (int)Math.Round(value * 65536.0);
            WriteU32(buffer, offset, (uint)fixedValue);
        }

        private static void WriteAscii(byte[] buffer, int offset, string value)
        {
            for (int i = 0; i < value.Length; i++)
            {
                buffer[offset + i] = (byte)value[i];
            }
        }
    }
}
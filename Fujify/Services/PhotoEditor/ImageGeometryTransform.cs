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
using System.Threading;
using System.Threading.Tasks;

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// Applies non-destructive 90-degree orientation steps, free-angle straightening
    /// (with inscribed auto-zoom so no black corners appear), and normalized cropping
    /// to decoded linear RAW image buffers.
    /// </summary>
    public static class ImageGeometryTransform
    {
        public static DecodedLinearRaw ApplyTransform(
            DecodedLinearRaw src,
            RawEditParameters p,
            bool applyCrop,
            CancellationToken ct = default,
            bool applyStraighten = true)
        {
            int rot = ((p.Rotation90Steps % 4) + 4) % 4;
            bool flipH = p.FlipHorizontal;
            bool flipV = p.FlipVertical;
            double[] forwardH = PerspectiveSolver.ComposeEffectiveHomography(p);
            bool hasPerspective = !PerspectiveSolver.IsIdentity(forwardH);
            bool hasStraighten = applyStraighten && MathF.Abs(p.StraightenAngleDeg) > 0.05f;
            bool hasCrop = applyCrop && p.HasCrop;

            if (rot == 0 && !flipH && !flipV && !hasPerspective && !hasStraighten && !hasCrop)
            {
                return src;
            }

            DecodedLinearRaw current = src;
            if (rot != 0)
            {
                current = Rotate90(current, rot, ct);
            }

            if (flipH || flipV)
            {
                current = Flip(current, flipH, flipV, ct);
            }

            if (hasPerspective)
            {
                current = WarpHomographyBilinear(current, forwardH, ct);
            }

            if (hasStraighten)
            {
                current = StraightenBilinear(current, p.StraightenAngleDeg, ct);
            }

            if (applyCrop && hasPerspective && p.PerspectiveConstrainCrop)
            {
                var (cl, ctTop, cw, ch) = PerspectiveSolver.ConstrainCropToValidArea(
                    forwardH, current.Width, current.Height,
                    p.HasCrop ? p.CropLeft : 0f,
                    p.HasCrop ? p.CropTop : 0f,
                    p.HasCrop ? p.CropWidth : 1f,
                    p.HasCrop ? p.CropHeight : 1f);
                current = CropNormalized(current, cl, ctTop, cw, ch);
            }
            else if (hasCrop)
            {
                current = CropNormalized(current, p.CropLeft, p.CropTop, p.CropWidth, p.CropHeight);
            }

            return current;
        }

        public static DecodedLinearRaw Flip(DecodedLinearRaw src, bool flipH, bool flipV, CancellationToken ct = default)
        {
            if (!flipH && !flipV) return src;
            int w = src.Width, h = src.Height;
            float[] sPx = src.Pixels;
            float[] dPx = new float[w * h * 3];

            Parallel.For(0, h, dy =>
            {
                if (ct.IsCancellationRequested) return;
                int sy = flipV ? (h - 1 - dy) : dy;
                int srcRow = sy * w;
                int dstRow = dy * w;
                for (int dx = 0; dx < w; dx++)
                {
                    int sx = flipH ? (w - 1 - dx) : dx;
                    int sIdx = (srcRow + sx) * 3;
                    int dIdx = (dstRow + dx) * 3;
                    dPx[dIdx] = sPx[sIdx];
                    dPx[dIdx + 1] = sPx[sIdx + 1];
                    dPx[dIdx + 2] = sPx[sIdx + 2];
                }
            });
            ct.ThrowIfCancellationRequested();

            return new DecodedLinearRaw(
                dPx, w, h,
                src.WbCoeffs, src.CamToSrgb,
                src.BaselineExposureEv, src.Orientation, src.IsMonochrome);
        }

        public static DecodedLinearRaw WarpHomographyBilinear(DecodedLinearRaw src, double[] forwardH, CancellationToken ct = default)
        {
            double[]? invH = PerspectiveSolver.InvertH(forwardH);
            if (invH == null) return src;

            int w = src.Width, h = src.Height;
            float[] sPx = src.Pixels;
            float[] dPx = new float[w * h * 3];

            double halfLong = Math.Max(w, h) * 0.5;
            double cx = w * 0.5;
            double cy = h * 0.5;

            Parallel.For(0, h, dy =>
            {
                if (ct.IsCancellationRequested) return;
                double ny = (dy + 0.5 - cy) / halfLong;
                int rowOff = dy * w;
                for (int dx = 0; dx < w; dx++)
                {
                    double nx = (dx + 0.5 - cx) / halfLong;
                    var (sxNorm, syNorm) = PerspectiveSolver.ApplyH(invH, nx, ny);
                    double sx = sxNorm * halfLong + cx - 0.5;
                    double sy = syNorm * halfLong + cy - 0.5;

                    if (sx < -0.5 || sy < -0.5 || sx > w - 0.5 || sy > h - 0.5)
                    {
                        continue; // blank corner outside source frame
                    }

                    int x0 = Math.Clamp((int)Math.Floor(sx), 0, w - 1);
                    int y0 = Math.Clamp((int)Math.Floor(sy), 0, h - 1);
                    int x1 = Math.Min(x0 + 1, w - 1);
                    int y1 = Math.Min(y0 + 1, h - 1);
                    float fx = (float)Math.Clamp(sx - x0, 0.0, 1.0);
                    float fy = (float)Math.Clamp(sy - y0, 0.0, 1.0);

                    float w00 = (1f - fx) * (1f - fy);
                    float w10 = fx * (1f - fy);
                    float w01 = (1f - fx) * fy;
                    float w11 = fx * fy;

                    int i00 = (y0 * w + x0) * 3;
                    int i10 = (y0 * w + x1) * 3;
                    int i01 = (y1 * w + x0) * 3;
                    int i11 = (y1 * w + x1) * 3;

                    int dIdx = (rowOff + dx) * 3;
                    dPx[dIdx] = sPx[i00] * w00 + sPx[i10] * w10 + sPx[i01] * w01 + sPx[i11] * w11;
                    dPx[dIdx + 1] = sPx[i00 + 1] * w00 + sPx[i10 + 1] * w10 + sPx[i01 + 1] * w01 + sPx[i11 + 1] * w11;
                    dPx[dIdx + 2] = sPx[i00 + 2] * w00 + sPx[i10 + 2] * w10 + sPx[i01 + 2] * w01 + sPx[i11 + 2] * w11;
                }
            });
            ct.ThrowIfCancellationRequested();

            return new DecodedLinearRaw(
                dPx, w, h,
                src.WbCoeffs, src.CamToSrgb,
                src.BaselineExposureEv, src.Orientation, src.IsMonochrome);
        }

        public static DecodedLinearRaw Rotate90(DecodedLinearRaw src, int stepsCw, CancellationToken ct = default)
        {
            int rot = ((stepsCw % 4) + 4) % 4;
            if (rot == 0) return src;

            int sW = src.Width;
            int sH = src.Height;
            int dW = (rot % 2 == 1) ? sH : sW;
            int dH = (rot % 2 == 1) ? sW : sH;

            float[] sPx = src.Pixels;
            float[] dPx = new float[dW * dH * 3];

            Parallel.For(0, dH, dy =>
            {
                if (ct.IsCancellationRequested) return;
                for (int dx = 0; dx < dW; dx++)
                {
                    int sx, sy;
                    switch (rot)
                    {
                        case 1: // 90 CW
                            sx = dy;
                            sy = sH - 1 - dx;
                            break;
                        case 2: // 180
                            sx = sW - 1 - dx;
                            sy = sH - 1 - dy;
                            break;
                        default: // 270 CW (90 CCW)
                            sx = sW - 1 - dy;
                            sy = dx;
                            break;
                    }

                    int sIdx = (sy * sW + sx) * 3;
                    int dIdx = (dy * dW + dx) * 3;
                    dPx[dIdx] = sPx[sIdx];
                    dPx[dIdx + 1] = sPx[sIdx + 1];
                    dPx[dIdx + 2] = sPx[sIdx + 2];
                }
            });
            ct.ThrowIfCancellationRequested();

            return new DecodedLinearRaw(
                dPx, dW, dH,
                src.WbCoeffs, src.CamToSrgb,
                src.BaselineExposureEv, src.Orientation, src.IsMonochrome);
        }

        public static DecodedLinearRaw StraightenBilinear(DecodedLinearRaw src, float angleDeg, CancellationToken ct = default)
        {
            float clampedAngle = Math.Clamp(angleDeg, -45f, 45f);
            if (MathF.Abs(clampedAngle) <= 0.05f) return src;

            int w = src.Width;
            int h = src.Height;
            float[] sPx = src.Pixels;
            float[] dPx = new float[w * h * 3];

            double rad = clampedAngle * Math.PI / 180.0;
            double cos = Math.Cos(rad);
            double sin = Math.Sin(rad);
            double absCos = Math.Abs(cos);
            double absSin = Math.Abs(sin);

            // Minimum zoom factor so the rotated rectangle stays strictly inside [0..w, 0..h] with zero blank edges
            double zoom = Math.Max(
                absCos + ((double)h / w) * absSin,
                absCos + ((double)w / h) * absSin);
            double invZoom = 1.0 / zoom;

            double cx = (w - 1) * 0.5;
            double cy = (h - 1) * 0.5;

            Parallel.For(0, h, dy =>
            {
                if (ct.IsCancellationRequested) return;
                double oy = (dy - cy) * invZoom;
                int rowOff = dy * w;
                for (int dx = 0; dx < w; dx++)
                {
                    double ox = (dx - cx) * invZoom;
                    double sx = cx + ox * cos + oy * sin;
                    double sy = cy - ox * sin + oy * cos;

                    int x0 = Math.Clamp((int)Math.Floor(sx), 0, w - 1);
                    int y0 = Math.Clamp((int)Math.Floor(sy), 0, h - 1);
                    int x1 = Math.Min(x0 + 1, w - 1);
                    int y1 = Math.Min(y0 + 1, h - 1);

                    float fx = (float)Math.Clamp(sx - x0, 0.0, 1.0);
                    float fy = (float)Math.Clamp(sy - y0, 0.0, 1.0);
                    float w00 = (1f - fx) * (1f - fy);
                    float w10 = fx * (1f - fy);
                    float w01 = (1f - fx) * fy;
                    float w11 = fx * fy;

                    int i00 = (y0 * w + x0) * 3;
                    int i10 = (y0 * w + x1) * 3;
                    int i01 = (y1 * w + x0) * 3;
                    int i11 = (y1 * w + x1) * 3;

                    int dIdx = (rowOff + dx) * 3;
                    dPx[dIdx] = sPx[i00] * w00 + sPx[i10] * w10 + sPx[i01] * w01 + sPx[i11] * w11;
                    dPx[dIdx + 1] = sPx[i00 + 1] * w00 + sPx[i10 + 1] * w10 + sPx[i01 + 1] * w01 + sPx[i11 + 1] * w11;
                    dPx[dIdx + 2] = sPx[i00 + 2] * w00 + sPx[i10 + 2] * w10 + sPx[i01 + 2] * w01 + sPx[i11 + 2] * w11;
                }
            });
            ct.ThrowIfCancellationRequested();

            return new DecodedLinearRaw(
                dPx, w, h,
                src.WbCoeffs, src.CamToSrgb,
                src.BaselineExposureEv, src.Orientation, src.IsMonochrome);
        }

        public static DecodedLinearRaw CropNormalized(DecodedLinearRaw src, float normLeft, float normTop, float normWidth, float normHeight)
        {
            float left = Math.Clamp(normLeft, 0f, 0.95f);
            float top = Math.Clamp(normTop, 0f, 0.95f);
            float width = Math.Clamp(normWidth, 0.05f, 1f - left);
            float height = Math.Clamp(normHeight, 0.05f, 1f - top);

            int sW = src.Width;
            int sH = src.Height;
            int x0 = Math.Clamp((int)Math.Round(left * sW), 0, Math.Max(0, sW - 2));
            int y0 = Math.Clamp((int)Math.Round(top * sH), 0, Math.Max(0, sH - 2));
            int cW = Math.Clamp((int)Math.Round(width * sW), 2, sW - x0);
            int cH = Math.Clamp((int)Math.Round(height * sH), 2, sH - y0);

            if (x0 == 0 && y0 == 0 && cW == sW && cH == sH)
            {
                return src;
            }

            float[] sPx = src.Pixels;
            float[] dPx = new float[cW * cH * 3];
            int rowFloats = cW * 3;
            for (int y = 0; y < cH; y++)
            {
                int srcOff = ((y0 + y) * sW + x0) * 3;
                int dstOff = y * rowFloats;
                Array.Copy(sPx, srcOff, dPx, dstOff, rowFloats);
            }

            return new DecodedLinearRaw(
                dPx, cW, cH,
                src.WbCoeffs, src.CamToSrgb,
                src.BaselineExposureEv, src.Orientation, src.IsMonochrome);
        }

        public static float? ResolveTargetAspectRatio(
            CropAspectRatioPreset preset,
            float orientedImageAspect,
            float customW,
            float customH,
            bool flipPortrait)
        {
            float? baseRatio = preset switch
            {
                CropAspectRatioPreset.Original => MathF.Max(0.1f, orientedImageAspect),
                CropAspectRatioPreset.Free => null,
                CropAspectRatioPreset.Ratio1x1 => 1.0f,
                CropAspectRatioPreset.Ratio4x5 => 4.0f / 5.0f,
                CropAspectRatioPreset.Ratio5x7 => 5.0f / 7.0f,
                CropAspectRatioPreset.Ratio4x3 => 4.0f / 3.0f,
                CropAspectRatioPreset.Ratio3x2 => 3.0f / 2.0f,
                CropAspectRatioPreset.Ratio16x9 => 16.0f / 9.0f,
                CropAspectRatioPreset.Custom => Math.Clamp(customW, 0.1f, 100f) / Math.Clamp(customH, 0.1f, 100f),
                _ => null
            };

            if (baseRatio == null) return null;
            float r = baseRatio.Value;
            if (flipPortrait && MathF.Abs(r - 1.0f) > 1e-4f)
            {
                r = 1.0f / r;
            }
            return r;
        }

        public static (float Left, float Top, float Width, float Height) ComputeCenteredCropForAspect(
            float orientedImageAspect,
            float targetAspect)
        {
            if (orientedImageAspect <= 0f || targetAspect <= 0f)
            {
                return (0f, 0f, 1f, 1f);
            }

            float normW, normH;
            if (targetAspect >= orientedImageAspect)
            {
                normW = 1f;
                normH = Math.Clamp(orientedImageAspect / targetAspect, 0.05f, 1f);
            }
            else
            {
                normH = 1f;
                normW = Math.Clamp(targetAspect / orientedImageAspect, 0.05f, 1f);
            }

            float left = Math.Clamp((1f - normW) * 0.5f, 0f, 1f - normW);
            float top = Math.Clamp((1f - normH) * 0.5f, 0f, 1f - normH);
            return (left, top, normW, normH);
        }

        public static string SanitizeSubfolderName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "Export";
            char[] invalid = Path.GetInvalidFileNameChars();
            var sb = new System.Text.StringBuilder(name.Length);
            foreach (char c in name.Trim())
            {
                if (c != Path.DirectorySeparatorChar && c != Path.AltDirectorySeparatorChar && Array.IndexOf(invalid, c) < 0)
                {
                    sb.Append(c);
                }
            }
            string cleaned = sb.ToString().Trim().Trim('.');
            return string.IsNullOrWhiteSpace(cleaned) ? "Export" : cleaned;
        }
    }
}

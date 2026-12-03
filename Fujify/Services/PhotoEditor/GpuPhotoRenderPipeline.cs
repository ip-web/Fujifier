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
using SkiaSharp;

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// Snapshot of edit + image parameters needed to render a preview frame on GPU via Skia SKRuntimeEffect (SKSL).
    /// Zero per-pixel CPU work during WB, Exposure, Tone, LUT, Curves, Color Mixer, Point Color, Grading,
    /// Texture/Clarity/Sharpness strength, Vignette, and Film Grain slider drags.
    /// </summary>
    internal sealed record GpuRenderFrame(
        RawPhotoRenderEngine.GpuBaseSnapshot Base,
        RawEditParameters Edit,
        float BaseLiftEv,
        float AsShotKelvin,
        float AsShotTint,
        bool ForceNeutralCompare,
        int FullWidth,
        int FullHeight,
        LutCube3D? FilmLut,
        bool CustomLutIsFLog2,
        float RoiNormX = 0f,
        float RoiNormY = 0f,
        float RoiNormW = 1f,
        float RoiNormH = 1f,
        float RoiPixelOffsetX = 0f,
        float RoiPixelOffsetY = 0f,
        bool CustomLutIsStandardLog = false);

    /// <summary>
    /// Cross-platform GPU shader pipeline (Direct3D/Vulkan/Metal/OpenGL ES via SkiaSharp SKRuntimeEffect).
    /// Caches GPU-resident RgbaF16 linear textures, spatial detail textures, and tiled 3D LUT atlases cleanly per GRContext.
    /// </summary>
    internal sealed class GpuPhotoRenderPipeline
    {
        internal const int Lut1DWidth = 1025;
        internal const int Lut1DHeight = 4;

        private const string ShaderSource = @"
uniform shader uBaseTex;
uniform shader uDetailTex;
uniform shader uLut1D;
uniform shader uFilmLut;

uniform float2 uDstOrigin;
uniform float2 uDstSize;
uniform float2 uImgSize;
uniform float4 uRoiNorm;        // x, y, w, h in normalized [0..1] full-image space
uniform float2 uRoiPixelOffset; // pixel origin of ROI crop inside full image

uniform float3 uWbRow0;
uniform float3 uWbRow1;
uniform float3 uWbRow2;
uniform float uExposureGain;
uniform float3 uAcrosFilter;

uniform float4 uSceneParams;   // x: hasSceneContrast, y: contrastSlope, z: hasShadows, w: shadowStrength
uniform float4 uToneFlags;     // x: hasHighCurve, y: highLastSlope, z: drK, w: mode (0=Neutral,1=FLog2,2=FLog2Lut,3=SrgbLut)
uniform float4 uLutParams;     // x: lutSize, y: lutCols, z: lutBlend, w: needsHuePreservation
uniform float4 uDisplayFlags;  // x: hasDisplayTone, y: hasCurves, z: hasMixer, w: hasSatVib
uniform float4 uColorParams;   // x: satMult, y: vibAmt, z: chromeStrength, w: fxBlueStrength
uniform float4 uDetailParams;  // x: hasDetailTex, y: texStrength, z: clarAmount, w: shpGain
uniform float4 uShpParams;     // x: shpLimit, y: shpMaskNorm, z: monoMix, w: hasToneOrColorMono
uniform float4 uVigParams;     // x: vigAmt, y: vigStart, z: vigInvWidth, w: vigAspectMix
uniform float4 uVigParams2;    // x: vigPower, y: vigHl, z: vigStyle (0=HL,1=Color,2=Paint), w: refAspect
uniform float4 uGrainParams;   // x: grainAmtNorm, y: grainFreq, z: grainFineW, w: grainCoarseW

uniform float uPtCount;
uniform float4 uPtA0; uniform float4 uPtB0; uniform float4 uPtC0;
uniform float4 uPtA1; uniform float4 uPtB1; uniform float4 uPtC1;
uniform float4 uPtA2; uniform float4 uPtB2; uniform float4 uPtC2;
uniform float4 uPtA3; uniform float4 uPtB3; uniform float4 uPtC3;

uniform float uHasGrading;
uniform float3 uGradeShd;
uniform float3 uGradeMid;
uniform float3 uGradeHlt;
uniform float3 uGradeGlb;
uniform float2 uGradeBlendBal;

float smooth01(float v) {
    float t = clamp(v, 0.0, 1.0);
    return t * t * (3.0 - 2.0 * t);
}

float3 linToSrgb(float3 c) {
    c = max(c, float3(0.0));
    float3 lo = c * 12.92;
    float3 hi = 1.055 * pow(max(c, float3(0.0031308)), float3(1.0 / 2.4)) - 0.055;
    return float3(
        c.r <= 0.0031308 ? lo.r : hi.r,
        c.g <= 0.0031308 ? lo.g : hi.g,
        c.b <= 0.0031308 ? lo.b : hi.b
    );
}

float3 srgbToLin(float3 c) {
    c = clamp(c, float3(0.0), float3(1.0));
    float3 lo = c / 12.92;
    float3 hi = pow((c + 0.055) / 1.055, float3(2.4));
    return float3(
        c.r <= 0.04045 ? lo.r : hi.r,
        c.g <= 0.04045 ? lo.g : hi.g,
        c.b <= 0.04045 ? lo.b : hi.b
    );
}

float3 linToFGamut(float3 c) {
    return max(float3(0.0), float3(
        0.627403896 * c.r + 0.329283038 * c.g + 0.043313066 * c.b,
        0.069097289 * c.r + 0.919540395 * c.g + 0.011362316 * c.b,
        0.016391439 * c.r + 0.088013308 * c.g + 0.895595253 * c.b
    ));
}

float3 encodeStandardLog(float3 c) {
    const float cut = 0.002;
    const float slope = 6.2;
    const float off = 0.095;
    const float a = 5.555556;
    const float b = 0.0472;
    const float ccLog10 = 0.255 * 0.30102999566;
    const float d = 0.422;
    float3 x = max(c, float3(0.0));
    float3 lo = slope * x + off;
    float3 hi = ccLog10 * log2(max(a * x + b, float3(1e-6))) + d;
    return clamp(float3(
        x.r < cut ? lo.r : hi.r,
        x.g < cut ? lo.g : hi.g,
        x.b < cut ? lo.b : hi.b
    ), 0.0, 1.0);
}

float3 encodeFLog2(float3 c) {
    // Fujifilm F-Log2 v1.1 constants matching FLog2ColorPipeline.cs
    const float cut = 0.000889;
    const float slope = 8.799461;
    const float off = 0.092864;
    const float a = 5.555556;
    const float b = 0.064829;
    const float ccLog10 = 0.245281 * 0.30102999566;
    const float d = 0.384316;
    float3 x = max(c, float3(0.0));
    float3 lo = slope * x + off;
    float3 hi = ccLog10 * log2(max(a * x + b, float3(1e-6))) + d;
    return clamp(float3(
        x.r < cut ? lo.r : hi.r,
        x.g < cut ? lo.g : hi.g,
        x.b < cut ? lo.b : hi.b
    ), 0.0, 1.0);
}

float3 applySceneTone(float3 c) {
    if (uSceneParams.x > 0.5 || uSceneParams.z > 0.5 || uToneFlags.x > 0.5) {
        float lum = dot(c, float3(0.2126, 0.7152, 0.0722));
        if (lum > 1e-6) {
            float ev = log2(lum / 0.18);
            if (uSceneParams.x > 0.5) {
                ev *= uSceneParams.y;
            }
            if (uSceneParams.z > 0.5 && ev < 0.5) {
                float sw = clamp((0.5 - ev) / 4.5, 0.0, 1.0);
                ev += uSceneParams.w * 1.65 * sw * sqrt(sw);
            }
            if (uToneFlags.x > 0.5 && ev > 0.0) {
                float x = clamp(ev / 32.0, 0.0, 1.0) * 1024.0 + 0.5;
                float mapped = uLut1D.eval(float2(x, 0.5)).r;
                if (ev > 32.0) {
                    mapped += (ev - 32.0) * uToneFlags.y;
                }
                ev = mapped;
            }
            float scale = exp2(ev) * 0.18 / lum;
            c = max(float3(0.0), c * scale);
        }
    }
    if (uToneFlags.z > 0.0) {
        float drK = uToneFlags.z;
        float3 ex = max(c - 0.18, float3(0.0));
        c = float3(
            c.r > 0.18 ? 0.18 + ex.r / (1.0 + drK * ex.r) : c.r,
            c.g > 0.18 ? 0.18 + ex.g / (1.0 + drK * ex.g) : c.g,
            c.b > 0.18 ? 0.18 + ex.b / (1.0 + drK * ex.b) : c.b
        );
    }
    return c;
}

float3 sampleFilmLut3D(float3 p) {
    float n = uLutParams.x;
    float cols = uLutParams.y;
    float invCols = 1.0 / max(cols, 1.0);
    p = clamp(p, float3(0.0), float3(1.0));
    float nm1 = n - 1.0;
    float bz = p.b * nm1;
    float b0 = floor(bz);
    float b1 = min(b0 + 1.0, nm1);
    float bf = bz - b0;

    float rx = p.r * nm1 + 0.5;
    float gy = p.g * nm1 + 0.5;

    float row0 = floor(b0 * invCols);
    float col0 = b0 - row0 * cols;
    float row1 = floor(b1 * invCols);
    float col1 = b1 - row1 * cols;

    float3 s0 = uFilmLut.eval(float2(col0 * n + rx, row0 * n + gy)).rgb;
    float3 s1 = uFilmLut.eval(float2(col1 * n + rx, row1 * n + gy)).rgb;
    return clamp(mix(s0, s1, bf), float3(0.0), float3(1.0));
}

float3 preserveFilmHue(float3 fRef, float3 adj) {
    const float3 lumaW = float3(0.2126, 0.7152, 0.0722);
    float y = dot(fRef, lumaW);
    float target = clamp(dot(adj, lumaW), 0.0, 1.0);
    float3 chroma = fRef - y;
    float refMin = min(fRef.r, min(fRef.g, fRef.b));
    float refMax = max(fRef.r, max(fRef.g, fRef.b));
    float gain = target / max(y, 1e-6);
    gain = min(gain, target / max(y - refMin, 1e-6));
    gain = min(gain, (1.0 - target) / max(refMax - y, 1e-6));
    float3 st = target + gain * chroma;
    float recW = smooth01((refMax - 0.85) / 0.15);
    return clamp(mix(st, adj, recW), float3(0.0), float3(1.0));
}

float3 linearSrgbToOklab(float3 rgb) {
    float l = 0.4122214708 * rgb.r + 0.5363325363 * rgb.g + 0.0514459929 * rgb.b;
    float m = 0.2119034982 * rgb.r + 0.6806995451 * rgb.g + 0.1073969566 * rgb.b;
    float s = 0.0883024619 * rgb.r + 0.2817188376 * rgb.g + 0.6299787005 * rgb.b;
    float l_ = l > 1e-8 ? pow(l, 1.0 / 3.0) : 0.0;
    float m_ = m > 1e-8 ? pow(m, 1.0 / 3.0) : 0.0;
    float s_ = s > 1e-8 ? pow(s, 1.0 / 3.0) : 0.0;
    return float3(
        0.2104542553 * l_ + 0.7936177850 * m_ - 0.0040720468 * s_,
        1.9779984951 * l_ - 2.4285922050 * m_ + 0.4505937099 * s_,
        0.0259040371 * l_ + 0.7827717662 * m_ - 0.8086757660 * s_
    );
}

float3 oklabToLinearSrgb(float3 lab) {
    float l_ = lab.x + 0.3963377774 * lab.y + 0.2158037573 * lab.z;
    float m_ = lab.x - 0.1055613458 * lab.y - 0.0638541728 * lab.z;
    float s_ = lab.x - 0.0894841775 * lab.y - 1.2914855480 * lab.z;
    float l = l_ * l_ * l_;
    float m = m_ * m_ * m_;
    float s = s_ * s_ * s_;
    return max(float3(0.0), float3(
        +4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s,
        -1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s,
        -0.0041960863 * l - 0.7034186147 * m + 1.7076147010 * s
    ));
}

float wrapAngle(float a) {
    const float pi = 3.14159265359;
    const float twoPi = 6.28318530718;
    return a - twoPi * floor((a + pi) / twoPi);
}

float evalPointWeight(float l, float c, float h, float4 pA, float4 pB, float4 pC) {
    float hRad = pA.x;
    float tgtC = pA.y;
    float tgtL = pA.z;
    float wh = pB.w;
    float wc = pC.x;
    float wl = pC.y;
    float wHue = tgtC < 0.02
        ? smooth01(1.0 - c / max(0.05, wc))
        : (1.0 - smooth01((abs(wrapAngle(h - hRad)) - 0.5 * wh) / max(0.001, 0.5 * wh))) *
          smooth01((c - 0.005) / 0.015);
    float wCh = 1.0 - smooth01((abs(c - tgtC) - 0.5 * wc) / max(0.001, 0.5 * wc));
    float wLu = 1.0 - smooth01((abs(l - tgtL) - 0.5 * wl) / max(0.001, 0.5 * wl));
    return clamp(wHue * wCh * wLu, 0.0, 1.0);
}

float hash21(float2 p, float salt) {
    p = fract(p * float2(123.34, 456.21) + salt * 0.137);
    p += dot(p, p + 45.32);
    return fract(p.x * p.y) - 0.5;
}

float valueNoise(float2 p, float salt) {
    float2 i = floor(p);
    float2 f = fract(p);
    float2 u = f * f * (3.0 - 2.0 * f);
    float a = hash21(i, salt);
    float b = hash21(i + float2(1.0, 0.0), salt);
    float c = hash21(i + float2(0.0, 1.0), salt);
    float d = hash21(i + float2(1.0, 1.0), salt);
    return mix(mix(a, b, u.x), mix(c, d, u.x), u.y);
}

half4 main(float2 coord) {
    float2 pxCoord = clamp((coord - uDstOrigin) * (uImgSize / max(uDstSize, float2(1.0))), float2(0.5), uImgSize - float2(0.5));
    float3 baseLin = max(float3(0.0), float4(uBaseTex.eval(pxCoord)).rgb);

    // Stage A.1: Bradford WB + Exposure + ACROS filter
    float3 cWb = max(float3(0.0), float3(
        dot(uWbRow0, baseLin),
        dot(uWbRow1, baseLin),
        dot(uWbRow2, baseLin)
    ));
    float3 cRefLin = cWb * uExposureGain * uAcrosFilter;

    // Stage A.3: Scene Tone + DR
    float3 cAdjLin = applySceneTone(cRefLin);

    // Stage B: Film Profile / LUT / Neutral
    float3 rgb;
    float mode = uToneFlags.w;
    if (mode < 0.5) {
        rgb = clamp(linToSrgb(cAdjLin), 0.0, 1.0);
    } else if (mode < 1.5) {
        rgb = encodeFLog2(linToFGamut(cAdjLin));
    } else if (mode < 2.5) {
        float3 fg = linToFGamut(cAdjLin);
        rgb = sampleFilmLut3D(encodeFLog2(fg));
        if (uLutParams.w > 0.5) {
            float3 refDr = cRefLin;
            if (uToneFlags.z > 0.0) {
                float drK = uToneFlags.z;
                float3 ex = max(refDr - 0.18, float3(0.0));
                refDr = float3(
                    refDr.r > 0.18 ? 0.18 + ex.r / (1.0 + drK * ex.r) : refDr.r,
                    refDr.g > 0.18 ? 0.18 + ex.g / (1.0 + drK * ex.g) : refDr.g,
                    refDr.b > 0.18 ? 0.18 + ex.b / (1.0 + drK * ex.b) : refDr.b
                );
            }
            float3 fRef = sampleFilmLut3D(encodeFLog2(linToFGamut(refDr)));
            rgb = preserveFilmHue(fRef, rgb);
        }
        if (uLutParams.z < 0.999) {
            float3 neut = clamp(linToSrgb(cAdjLin), 0.0, 1.0);
            rgb = mix(neut, rgb, uLutParams.z);
        }
    } else if (mode < 3.5) {
        float3 sr = clamp(linToSrgb(cAdjLin), 0.0, 1.0);
        rgb = sampleFilmLut3D(sr);
        if (uLutParams.z < 0.999) {
            rgb = mix(sr, rgb, uLutParams.z);
        }
    } else {
        float3 lg = encodeStandardLog(cAdjLin);
        rgb = sampleFilmLut3D(lg);
        if (uLutParams.z < 0.999) {
            float3 neut = clamp(linToSrgb(cAdjLin), 0.0, 1.0);
            rgb = mix(neut, rgb, uLutParams.z);
        }
    }

    // Display Tone (Contrast, Whites, Blacks)
    if (uDisplayFlags.x > 0.5) {
        const float3 lumaW = float3(0.2126, 0.7152, 0.0722);
        float3 pc = float3(
            uLut1D.eval(float2(clamp(rgb.r, 0.0, 1.0) * 1024.0 + 0.5, 1.5)).r,
            uLut1D.eval(float2(clamp(rgb.g, 0.0, 1.0) * 1024.0 + 0.5, 1.5)).r,
            uLut1D.eval(float2(clamp(rgb.b, 0.0, 1.0) * 1024.0 + 0.5, 1.5)).r
        );
        float lum = dot(rgb, lumaW);
        float3 lRgb;
        if (lum > 1e-5) {
            float tLum = uLut1D.eval(float2(clamp(lum, 0.0, 1.0) * 1024.0 + 0.5, 1.5)).r;
            lRgb = clamp(rgb * (tLum / lum), 0.0, 1.0);
        } else {
            float zLift = uLut1D.eval(float2(0.5, 1.5)).r;
            lRgb = float3(zLift);
        }
        rgb = clamp(mix(lRgb, pc, 0.55), 0.0, 1.0);
    }

    // Tone Curves (Master + RGB pre-composed)
    if (uDisplayFlags.y > 0.5) {
        rgb = float3(
            uLut1D.eval(float2(clamp(rgb.r, 0.0, 1.0) * 1024.0 + 0.5, 2.5)).r,
            uLut1D.eval(float2(clamp(rgb.g, 0.0, 1.0) * 1024.0 + 0.5, 2.5)).g,
            uLut1D.eval(float2(clamp(rgb.b, 0.0, 1.0) * 1024.0 + 0.5, 2.5)).b
        );
    }

    // Stage C: Color Chrome + OkLab Ops + Vibrance/Sat
    if (uColorParams.z > 0.0 || uColorParams.w > 0.0 || uDisplayFlags.z > 0.5 || uPtCount > 0.5 || uHasGrading > 0.5 || uDisplayFlags.w > 0.5) {
        const float3 lumaW = float3(0.2126, 0.7152, 0.0722);
        if (uColorParams.z > 0.0) {
            float hi = max(rgb.r, max(rgb.g, rgb.b));
            float lo = min(rgb.r, min(rgb.g, rgb.b));
            float chroma = hi - lo;
            if (chroma > 1e-6) {
                float sat = hi > 1e-6 ? clamp(chroma / hi, 0.0, 1.0) : 0.0;
                float lum = dot(rgb, lumaW);
                float hue = clamp((max(rgb.r, rgb.g) - rgb.b) / chroma, 0.0, 1.0);
                float mask = pow(max(sat, 1e-6), 1.09437) * hue;
                float density = 0.153686 * mask;
                float target = lum * (1.0 - density);
                float gain = 1.0 - density + mask * (1.0 - sat);
                if (lum - lo > 1e-6) gain = min(gain, target / (lum - lo));
                if (hi - lum > 1e-6) gain = min(gain, (1.0 - target) / (hi - lum));
                float3 sc = target + gain * (rgb - lum);
                rgb = clamp(mix(rgb, sc, uColorParams.z), 0.0, 1.0);
            }
        }
        if (uColorParams.w > 0.0) {
            float hi2 = max(rgb.r, max(rgb.g, rgb.b));
            float lo2 = min(rgb.r, min(rgb.g, rgb.b));
            float ch2 = hi2 - lo2;
            if (ch2 > 1e-6) {
                float sat2 = hi2 > 1e-6 ? clamp(ch2 / hi2, 0.0, 1.0) : 0.0;
                float hueB = clamp((rgb.b - max(rgb.r, rgb.g)) / ch2, 0.0, 1.0);
                float maskB = pow(max(sat2, 1e-6), 1.324) * pow(max(hueB, 1e-6), 0.370);
                float lum2 = dot(rgb, lumaW);
                rgb = clamp(rgb - (uColorParams.w * 0.691 * maskB * lum2), 0.0, 1.0);
            }
        }

        if (uDisplayFlags.z > 0.5 || uPtCount > 0.5 || uHasGrading > 0.5) {
            float3 lab = linearSrgbToOklab(srgbToLin(rgb));
            float L = lab.x;
            float a = lab.y;
            float b = lab.z;
            float C = length(float2(a, b));
            float h = (abs(a) + abs(b) > 1e-6) ? atan(b, a) : 0.0;

            if (uDisplayFlags.z > 0.5 && C > 1e-4) {
                float hNorm = clamp((h + 3.14159265359) * 0.15915494309, 0.0, 1.0); // [-PI..PI] -> [0..1]
                float3 mAdj = uLut1D.eval(float2(hNorm * 1024.0 + 0.5, 3.5)).rgb;
                float dh = mAdj.r;
                float ds = mAdj.g;
                float dl = mAdj.b;
                float chromaW = min(1.0, C / 0.12);
                h += dh;
                C = max(0.0, C * max(0.0, 1.0 + ds));
                L = clamp(L + dl * chromaW * sqrt(max(0.05, L)), 0.0, 1.2);
                a = C * cos(h);
                b = C * sin(h);
            }

            if (uPtCount > 0.5) {
                float addDh = 0.0, mulDs = 0.0, addDl = 0.0;
                if (uPtCount > 0.5) {
                    float w0 = evalPointWeight(L, C, h, uPtA0, uPtB0, uPtC0);
                    addDh += uPtA0.w * w0; mulDs += uPtB0.x * w0; addDl += uPtB0.y * w0;
                }
                if (uPtCount > 1.5) {
                    float w1 = evalPointWeight(L, C, h, uPtA1, uPtB1, uPtC1);
                    addDh += uPtA1.w * w1; mulDs += uPtB1.x * w1; addDl += uPtB1.y * w1;
                }
                if (uPtCount > 2.5) {
                    float w2 = evalPointWeight(L, C, h, uPtA2, uPtB2, uPtC2);
                    addDh += uPtA2.w * w2; mulDs += uPtB2.x * w2; addDl += uPtB2.y * w2;
                }
                if (uPtCount > 3.5) {
                    float w3 = evalPointWeight(L, C, h, uPtA3, uPtB3, uPtC3);
                    addDh += uPtA3.w * w3; mulDs += uPtB3.x * w3; addDl += uPtB3.y * w3;
                }
                h += addDh;
                C = max(0.0, C * max(0.0, 1.0 + clamp(mulDs, -1.0, 2.0)));
                L = clamp(L + addDl * min(1.0, max(0.15, C / 0.10)), 0.0, 1.2);
                a = C * cos(h);
                b = C * sin(h);
            }

            if (uHasGrading > 0.5) {
                float mid = 0.5 - uGradeBlendBal.y * 0.25;
                float width = 0.15 + uGradeBlendBal.x * 0.50;
                float ws = 1.0 - smooth01((L - (mid - width)) / max(0.001, 1.25 * width));
                float wh = smooth01((L - (mid - width * 0.25)) / max(0.001, 1.25 * width));
                float wm = max(0.0, 1.0 - ws - wh);
                float toneSoft = smooth01(L / 0.06) * (1.0 - smooth01((L - 0.92) / 0.08));
                float2 abShift = uGradeShd.xy * ws + uGradeMid.xy * wm + uGradeHlt.xy * wh + uGradeGlb.xy;
                a += abShift.x * toneSoft;
                b += abShift.y * toneSoft;
                float lShift = (uGradeShd.z * ws + uGradeMid.z * wm + uGradeHlt.z * wh + uGradeGlb.z) * (L * (1.0 - L) * 3.0 + 0.12);
                L = clamp(L + lShift, 0.0, 1.2);
            }

            rgb = clamp(linToSrgb(oklabToLinearSrgb(float3(L, a, b))), 0.0, 1.0);
        }

        if (uDisplayFlags.w > 0.5) {
            float lum = dot(rgb, lumaW);
            float effectiveSat = uColorParams.x;
            float vib = uColorParams.y;
            if (abs(vib) > 0.001) {
                float mx = max(rgb.r, max(rgb.g, rgb.b));
                float mn = min(rgb.r, min(rgb.g, rgb.b));
                float chroma = mx - mn;
                float curSat = mx > 1e-5 ? chroma / mx : 0.0;
                float low = 1.0 - curSat;
                float weight = low * low * 1.35;
                if (vib > 0.0 && chroma > 1e-4) {
                    float hueUnit = (rgb.r >= rgb.g && rgb.r >= rgb.b) ? (rgb.g - rgb.b) / chroma
                                  : (rgb.g >= rgb.r && rgb.g >= rgb.b) ? (2.0 + (rgb.b - rgb.r) / chroma)
                                  : (4.0 + (rgb.r - rgb.g) / chroma);
                    if (hueUnit < 0.0) hueUnit += 6.0;
                    float dHue = abs(hueUnit - 0.417);
                    if (dHue > 3.0) dHue = 6.0 - dHue;
                    weight *= (1.0 - 0.58 * exp(-(dHue * dHue) / 0.20));
                }
                effectiveSat += vib * weight;
            }
            effectiveSat = max(0.0, effectiveSat);
            rgb = clamp(mix(float3(lum), rgb, effectiveSat), 0.0, 1.0);
        }
    }

    // Spatial micro-contrast & sharpening from decoupled pre-exposure log-luma detail planes
    if (uDetailParams.x > 0.5) {
        float3 detLog = float4(uDetailTex.eval(pxCoord)).rgb;
        const float3 lumaW = float3(0.2126, 0.7152, 0.0722);
        if (abs(uDetailParams.y) > 0.005) {
            float lum = dot(rgb, lumaW);
            float det = detLog.r * (0.07 + 0.19 * lum) * min(1.0, lum * 8.0);
            float tame = 1.0 - 0.60 * smooth01((abs(det) - 0.06) / 0.22);
            float delta = clamp(det, -0.25, 0.25) * uDetailParams.y * 0.85 * tame;
            rgb = clamp(rgb + delta, 0.0, 1.0);
        }
        if (abs(uDetailParams.z) > 0.003) {
            float lum = dot(rgb, lumaW);
            float det = clamp(detLog.g * (0.07 + 0.19 * lum) * min(1.0, lum * 8.0), -0.35, 0.35);
            float env = 0.35 + 0.65 * clamp(4.0 * lum * (1.0 - lum), 0.0, 1.0);
            rgb = clamp(rgb + det * uDetailParams.z * env, 0.0, 1.0);
        }
        if (uDetailParams.w > 0.001) {
            float lum = dot(rgb, lumaW);
            float det = detLog.b * (0.07 + 0.19 * lum) * min(1.0, lum * 8.0);
            float absDet = abs(det);
            float maskW = uShpParams.y > 0.005 ? smooth01((absDet - uShpParams.y * 0.045) / 0.040) : 1.0;
            if (maskW > 1e-4) {
                float clipped = det / (1.0 + absDet / max(1e-4, uShpParams.x));
                rgb = clamp(rgb + clipped * uDetailParams.w * maskW, 0.0, 1.0);
            }
        }
    }

    // Expanded Vignette
    if (abs(uVigParams.x) > 0.001) {
        float2 fullNorm = uRoiNorm.xy + (pxCoord / max(uImgSize, float2(1.0))) * uRoiNorm.zw;
        float2 uv = fullNorm * 2.0 - 1.0;
        float aspect = uVigParams2.w;
        float vigSx = 1.0 + (aspect - 1.0) * uVigParams.w;
        float vigSy = 1.0 + (1.0 / max(0.05, aspect) - 1.0) * uVigParams.w;
        float vigMaxS = max(vigSx, vigSy);
        float sx = max(1.0, vigSx) / vigMaxS;
        float sy = max(1.0, vigSy) / vigMaxS;
        float pwr = uVigParams2.x;
        float ax = abs(uv.x * sx);
        float ay = abs(uv.y * sy);
        float dist = pwr == 2.0 ? sqrt(ax * ax + ay * ay) : pow(max(pow(max(ax, 1e-6), pwr) + pow(max(ay, 1e-6), pwr), 1e-6), 1.0 / pwr);
        float t = smooth01((dist - uVigParams.y) * uVigParams.z);
        if (t > 1e-4) {
            float vigAmt = uVigParams.x;
            if (vigAmt < 0.0) {
                float f = 1.0 + vigAmt * t;
                float style = uVigParams2.z;
                if (style < 0.5 && uVigParams2.y > 0.001) {
                    float vLum = dot(rgb, float3(0.2126, 0.7152, 0.0722));
                    f += (1.0 - f) * uVigParams2.y * smooth01((vLum - 0.45) / 0.55);
                }
                if (style > 1.5) {
                    rgb = clamp(rgb * max(0.0, 1.0 - (-vigAmt) * t), 0.0, 1.0);
                } else if (style > 0.5) {
                    float cScale = max(0.0, f);
                    float vLum = dot(rgb, float3(0.2126, 0.7152, 0.0722));
                    float liftC = 1.0 + (1.0 - cScale) * 0.25;
                    float nl = vLum * cScale;
                    rgb = clamp(nl + (rgb - vLum) * cScale * liftC, 0.0, 1.0);
                } else {
                    rgb = clamp(rgb * f, 0.0, 1.0);
                }
            } else {
                rgb = clamp(rgb + (1.0 - rgb) * (vigAmt * t * 0.85), 0.0, 1.0);
            }
        }
    }

    // Film Grain
    if (uGrainParams.x > 0.001) {
        float lum = dot(rgb, float3(0.2126, 0.7152, 0.0722));
        float vis = smooth01(lum / 0.08) * smooth01((1.0 - lum) / 0.08);
        if (vis > 1e-4) {
            float2 gp = (uRoiPixelOffset + pxCoord) * uGrainParams.y;
            float nCoarse = valueNoise(gp * 0.75, 11.0);
            float nFine = valueNoise(gp * 1.85, 37.0);
            float n = (nCoarse * uGrainParams.w + nFine * uGrainParams.z) * 1.85;
            rgb = clamp(rgb + uGrainParams.x * vis * n, 0.0, 1.0);
        }
    }

    return half4(half3(rgb), 1.0);
}
";

        private static readonly Lazy<(SKRuntimeEffect? Effect, string? Error)> CompiledEffect = new(() =>
        {
            var effect = SKRuntimeEffect.CreateShader(ShaderSource, out string error);
            return (effect, error);
        });

        public static bool IsSupported => CompiledEffect.Value.Effect != null;
        public static string? CompileError => CompiledEffect.Value.Error;

        private static readonly SKSamplingOptions LinearClampSampling = new(SKFilterMode.Linear, SKMipmapMode.None);

        private sealed class DeviceSlot
        {
            public long CachedBaseVersion;
            public SKImage? GpuBaseTex;
            public SKShader? GpuBaseShader;
            public long CachedDetailVersion;
            public SKImage? GpuDetailTex;
            public SKShader? GpuDetailShader;

            public void Reset()
            {
                CachedBaseVersion = 0; GpuBaseTex = null; GpuBaseShader?.Dispose(); GpuBaseShader = null;
                CachedDetailVersion = 0; GpuDetailTex = null; GpuDetailShader?.Dispose(); GpuDetailShader = null;
            }
        }

        private readonly object _texCacheLock = new();
        private GRContext? _lastGr;
        private readonly DeviceSlot _fullSlot = new();
        private readonly DeviceSlot _roiSlot = new();
        private LutCube3D? _cachedFilmLutRef;
        private SKImage? _cpuFilmLutAtlas;
        private SKImage? _gpuFilmLutTex;
        private SKShader? _gpuFilmLutShader;
        private int _cachedFilmLutSize;
        private int _cachedFilmLutCols;

        private SKImage? _cpuLut1D;
        private SKImage? _gpuLut1DTex;
        private SKShader? _gpuLut1DShader;
        private int _cachedLut1DSig;
        private bool _hasCachedLut1D;
        private int _cachedRow0Sig, _cachedRow1Sig, _cachedRow2Sig, _cachedRow3Sig;
        private readonly Half[] _lut1DBuf = new Half[Lut1DWidth * Lut1DHeight * 4];
        private readonly SKImage _dummyFilmLut = CreateDummyFilmLut();
        private readonly SKImage _dummyLut1D = CreateDummyLut1D();
        private SKImage? _gpuDummyFilmLutTex;
        private SKImage? _gpuDummyLut1DTex;
        private SKShader? _dummyFilmLutShader;
        private SKShader? _dummyLut1DShader;
        private GRContext? _probedGr;
        private bool _probedGrSupported;

        private SKRuntimeEffectUniforms? _reusableUniforms;
        private SKRuntimeEffectChildren? _reusableChildren;
        private readonly UniformScratch _uScratch = new();

        private sealed class UniformScratch
        {
            public readonly float[] F2A = new float[2], F2B = new float[2], F2C = new float[2], F2D = new float[2], F2Roi = new float[2];
            public readonly float[] F4Roi = new float[4];
            public readonly float[] Wb0 = new float[3], Wb1 = new float[3], Wb2 = new float[3], Acros = new float[3];
            public readonly float[] Scene = new float[4], Tone = new float[4], Lut = new float[4], Disp = new float[4];
            public readonly float[] Color = new float[4], Detail = new float[4], Shp = new float[4], Vig = new float[4], Vig2 = new float[4], Grain = new float[4];
            public readonly float[] GrS = new float[3], GrM = new float[3], GrH = new float[3], GrG = new float[3];
            public readonly float[] PtA0 = new float[4], PtB0 = new float[4], PtC0 = new float[4];
            public readonly float[] PtA1 = new float[4], PtB1 = new float[4], PtC1 = new float[4];
            public readonly float[] PtA2 = new float[4], PtB2 = new float[4], PtC2 = new float[4];
            public readonly float[] PtA3 = new float[4], PtB3 = new float[4], PtC3 = new float[4];
        }

        public static bool CanUseGpuFastPath(RawEditParameters p, bool hasOverlayMask, bool visualizePointColor, bool visualizeSpots, bool forceNeutral)
        {
            if (forceNeutral || hasOverlayMask || visualizePointColor || visualizeSpots) return false;
            if (MathF.Abs(p.Dehaze) > 0.1f) return false;
            if (MathF.Abs(p.Texture) > 0.1f || MathF.Abs(p.Clarity) > 0.1f || MathF.Abs(p.Structure) > 0.1f) return false;
            if (p.Defringe > 0.1f) return false;
            if (!p.Calibration.IsNeutral || p.ConvertToGrayscale) return false;
            for (int i = 0; i < p.Masks.Count; i++)
            {
                if (p.Masks[i].IsEnabled) return false;
            }
            if (p.PointColors.Count > 4) return false;
            return IsSupported;
        }

        public bool SupportsHardwareContext(GRContext? gr)
        {
            if (gr == null || !IsSupported) return false;
            lock (_texCacheLock)
            {
                if (ReferenceEquals(_probedGr, gr))
                {
                    return _probedGrSupported;
                }

                try
                {
                    SyncGrContextLocked(gr);
                    _gpuDummyFilmLutTex ??= _dummyFilmLut.ToTextureImage(gr);
                    _gpuDummyLut1DTex ??= _dummyLut1D.ToTextureImage(gr);
                    bool supported = _gpuDummyFilmLutTex != null && _gpuDummyLut1DTex != null;
                    _probedGr = gr;
                    _probedGrSupported = supported;
                    return supported;
                }
                catch
                {
                    _probedGr = gr;
                    _probedGrSupported = false;
                    return false;
                }
            }
        }

        private void SyncGrContextLocked(GRContext? gr)
        {
            if (ReferenceEquals(_lastGr, gr)) return;
            _lastGr = gr;
            _fullSlot.Reset();
            _roiSlot.Reset();
            _gpuFilmLutTex = null; _gpuFilmLutShader?.Dispose(); _gpuFilmLutShader = null;
            _gpuLut1DTex = null; _gpuLut1DShader?.Dispose(); _gpuLut1DShader = null;
            _gpuDummyFilmLutTex = null; _dummyFilmLutShader?.Dispose(); _dummyFilmLutShader = null;
            _gpuDummyLut1DTex = null; _dummyLut1DShader?.Dispose(); _dummyLut1DShader = null;
        }

        public bool DrawFrame(SKCanvas canvas, GRContext? gr, SKRect dstRect, GpuRenderFrame frame, bool isRoiSlot = false)
        {
            var effect = CompiledEffect.Value.Effect;
            if (effect == null || dstRect.Width <= 0 || dstRect.Height <= 0) return false;

            var baseSnap = frame.Base;
            if (baseSnap.BaseImage == null || baseSnap.DetailImage == null) return false;
            var slot = isRoiSlot ? _roiSlot : _fullSlot;
            lock (_texCacheLock)
            {
                SyncGrContextLocked(gr);
                if (!TryEnsureTextureShaderOnDevice(gr, slot, isBase: true, baseSnap.BaseVersion, baseSnap.BaseImage, out SKShader baseShader)) return false;
                if (!TryEnsureTextureShaderOnDevice(gr, slot, isBase: false, baseSnap.DetailVersion, baseSnap.DetailImage, out SKShader detailShader)) return false;
                SKShader? filmLutShader = EnsureFilmLutAtlasShader(gr, frame.FilmLut, out int lutSize, out int lutCols);
                if (filmLutShader == null) return false;
                SKShader? lut1DShader = EnsureLut1DShader(gr, frame.Edit);
                if (lut1DShader == null) return false;

                var uniforms = _reusableUniforms ??= new SKRuntimeEffectUniforms(effect);
                PopulateUniforms(uniforms, _uScratch, dstRect, baseSnap, frame, lutSize, lutCols);

                var children = _reusableChildren ??= new SKRuntimeEffectChildren(effect);
                children["uBaseTex"] = baseShader;
                children["uDetailTex"] = detailShader;
                children["uLut1D"] = lut1DShader;
                children["uFilmLut"] = filmLutShader;

                using var runtimeShader = effect.ToShader(uniforms, children);
                if (runtimeShader == null) return false;

                using var paint = new SKPaint
                {
                    Shader = runtimeShader,
                    IsAntialias = false,
                    BlendMode = SKBlendMode.Src
                };
                canvas.DrawRect(dstRect, paint);
                return true;
            }
        }

        private SKShader? EnsureLut1DShader(GRContext? gr, RawEditParameters p)
        {
            if (!NeedsLut1D(p))
            {
                if (gr != null)
                {
                    _gpuDummyLut1DTex ??= _dummyLut1D.ToTextureImage(gr);
                    if (_gpuDummyLut1DTex == null) return null;
                    return _dummyLut1DShader ??= _gpuDummyLut1DTex.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, LinearClampSampling);
                }
                return _dummyLut1DShader ??= _dummyLut1D.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, LinearClampSampling);
            }

            int sig = ComputeLut1DSignature(p);
            if (_hasCachedLut1D && _cachedLut1DSig == sig && _cpuLut1D != null)
            {
                if (gr == null)
                {
                    return _gpuLut1DShader ??= _cpuLut1D.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, LinearClampSampling);
                }
                if (_gpuLut1DTex != null)
                {
                    return _gpuLut1DShader ??= _gpuLut1DTex.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, LinearClampSampling);
                }
                _gpuLut1DTex = _cpuLut1D.ToTextureImage(gr);
                if (_gpuLut1DTex == null) return null;
                _gpuLut1DShader?.Dispose();
                _gpuLut1DShader = _gpuLut1DTex.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, LinearClampSampling);
                return _gpuLut1DShader;
            }

            var cpuImg = UpdateLut1DImage(p);
            SKImage? gpuImg = gr != null ? cpuImg.ToTextureImage(gr) : null;
            if (gr != null && gpuImg == null) return null;
            _cachedLut1DSig = sig;
            _hasCachedLut1D = true;
            _cpuLut1D = cpuImg;
            _gpuLut1DTex = gpuImg;
            _gpuLut1DShader?.Dispose();
            _gpuLut1DShader = (gpuImg ?? cpuImg).ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, LinearClampSampling);
            return _gpuLut1DShader;
        }

        internal static int ComputeLut1DSignature(RawEditParameters p) =>
            HashCode.Combine(
                ComputeRow0Sig(p),
                ComputeRow1Sig(p),
                ComputeRow2Sig(p),
                ComputeRow3Sig(p));

        private static int ComputeRow0Sig(RawEditParameters p)
        {
            if (MathF.Abs(p.Highlights) <= 0.01f && p.Whites >= -0.01f) return 0;
            return HashCode.Combine(1, MathF.Round(p.Highlights, 2), p.Whites < 0f ? MathF.Round(p.Whites, 2) : 0f);
        }

        private static int ComputeRow1Sig(RawEditParameters p)
        {
            if (MathF.Abs(p.Contrast) <= 0.01f && MathF.Abs(p.Whites) <= 0.01f && MathF.Abs(p.Blacks) <= 0.01f) return 0;
            return HashCode.Combine(1, MathF.Round(p.Contrast, 2), MathF.Round(p.Whites, 2), MathF.Round(p.Blacks, 2));
        }

        private static int ComputeRow2Sig(RawEditParameters p)
        {
            if (!p.HasAnyCurveModifications) return 0;
            var hc = new HashCode();
            void AddCurve(List<ToneCurvePoint> pts)
            {
                hc.Add(pts.Count);
                for (int i = 0; i < pts.Count; i++) { hc.Add(pts[i].X); hc.Add(pts[i].Y); }
            }
            AddCurve(p.CurveRgb);
            AddCurve(p.CurveRed);
            AddCurve(p.CurveGreen);
            AddCurve(p.CurveBlue);
            if (!p.ParametricCurve.IsNeutral)
            {
                var pm = p.ParametricCurve;
                hc.Add(pm.Highlights); hc.Add(pm.Lights);
                hc.Add(pm.Darks); hc.Add(pm.Shadows);
                hc.Add(pm.ShadowSplit); hc.Add(pm.MidtoneSplit); hc.Add(pm.HighlightSplit);
            }
            return hc.ToHashCode() | 1;
        }

        private static int ComputeRow3Sig(RawEditParameters p)
        {
            if (p.ColorMixer.IsNeutral) return 0;
            var hc = new HashCode();
            for (int i = 0; i < 8; i++)
            {
                var b = p.ColorMixer.GetBand(i);
                hc.Add(b.Hue); hc.Add(b.Saturation); hc.Add(b.Luminance);
            }
            return hc.ToHashCode() | 1;
        }

        internal static bool NeedsLut1D(RawEditParameters p) =>
            MathF.Abs(p.Highlights) > 0.01f || p.Whites < -0.01f ||
            MathF.Abs(p.Contrast) > 0.01f || MathF.Abs(p.Whites) > 0.01f || MathF.Abs(p.Blacks) > 0.01f ||
            p.HasAnyCurveModifications ||
            !p.ColorMixer.IsNeutral;

        public static byte[]? RenderToBgraBytes(GpuPhotoRenderPipeline pipeline, GpuRenderFrame frame)
        {
            int w = frame.Base.Width;
            int h = frame.Base.Height;
            var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque);
            using var surface = SKSurface.Create(info);
            if (surface == null) return null;
            if (!pipeline.DrawFrame(surface.Canvas, null, new SKRect(0, 0, w, h), frame))
            {
                return null;
            }
            byte[] outBytes = new byte[w * h * 4];
            var handle = GCHandle.Alloc(outBytes, GCHandleType.Pinned);
            try
            {
                if (!surface.ReadPixels(info, handle.AddrOfPinnedObject(), w * 4, 0, 0)) return null;
            }
            finally
            {
                handle.Free();
            }
            return outBytes;
        }

        private bool TryEnsureTextureShaderOnDevice(GRContext? gr, DeviceSlot slot, bool isBase, long version, SKImage cpuImage, out SKShader shader)
        {
            if (gr == null)
            {
                if (_lastGr != null)
                {
                    _lastGr = null;
                    _fullSlot.Reset();
                    _roiSlot.Reset();
                }
                if (isBase)
                {
                    if (slot.GpuBaseShader == null || slot.CachedBaseVersion != version)
                    {
                        slot.CachedBaseVersion = version;
                        slot.GpuBaseShader?.Dispose();
                        slot.GpuBaseShader = cpuImage.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, LinearClampSampling);
                    }
                    shader = slot.GpuBaseShader;
                    return true;
                }
                else
                {
                    if (slot.GpuDetailShader == null || slot.CachedDetailVersion != version)
                    {
                        slot.CachedDetailVersion = version;
                        slot.GpuDetailShader?.Dispose();
                        slot.GpuDetailShader = cpuImage.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, LinearClampSampling);
                    }
                    shader = slot.GpuDetailShader;
                    return true;
                }
            }

            if (!ReferenceEquals(_lastGr, gr))
            {
                _lastGr = gr;
                _fullSlot.Reset();
                _roiSlot.Reset();
                _gpuFilmLutTex = null; _gpuFilmLutShader?.Dispose(); _gpuFilmLutShader = null;
                _gpuLut1DTex = null; _gpuLut1DShader?.Dispose(); _gpuLut1DShader = null;
            }

            if (isBase)
            {
                if (slot.GpuBaseTex != null && slot.CachedBaseVersion == version && slot.GpuBaseShader != null)
                {
                    shader = slot.GpuBaseShader;
                    return true;
                }
                var uploaded = cpuImage.ToTextureImage(gr);
                if (uploaded != null)
                {
                    slot.GpuBaseTex = uploaded;
                    slot.CachedBaseVersion = version;
                    slot.GpuBaseShader?.Dispose();
                    slot.GpuBaseShader = uploaded.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, LinearClampSampling);
                    shader = slot.GpuBaseShader;
                    return true;
                }
            }
            else
            {
                if (slot.GpuDetailTex != null && slot.CachedDetailVersion == version && slot.GpuDetailShader != null)
                {
                    shader = slot.GpuDetailShader;
                    return true;
                }
                var uploaded = cpuImage.ToTextureImage(gr);
                if (uploaded != null)
                {
                    slot.GpuDetailTex = uploaded;
                    slot.CachedDetailVersion = version;
                    slot.GpuDetailShader?.Dispose();
                    slot.GpuDetailShader = uploaded.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, LinearClampSampling);
                    shader = slot.GpuDetailShader;
                    return true;
                }
            }

            shader = null!;
            return false;
        }

        private SKShader? EnsureFilmLutAtlasShader(GRContext? gr, LutCube3D? lut, out int size, out int cols)
        {
            if (lut == null || lut.Size < 2)
            {
                size = 2;
                cols = 2;
                if (gr != null)
                {
                    _gpuDummyFilmLutTex ??= _dummyFilmLut.ToTextureImage(gr);
                    if (_gpuDummyFilmLutTex == null) return null;
                    return _dummyFilmLutShader ??= _gpuDummyFilmLutTex.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, LinearClampSampling);
                }
                return _dummyFilmLutShader ??= _dummyFilmLut.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, LinearClampSampling);
            }

            if (!ReferenceEquals(_cachedFilmLutRef, lut) || _cpuFilmLutAtlas == null)
            {
                _cachedFilmLutRef = lut;
                _cachedFilmLutSize = lut.Size;
                _cachedFilmLutCols = (int)MathF.Ceiling(MathF.Sqrt(lut.Size));
                _cpuFilmLutAtlas = BuildFilmLutAtlas(lut, _cachedFilmLutCols);
                _gpuFilmLutTex = null;
                _gpuFilmLutShader?.Dispose();
                _gpuFilmLutShader = null;
            }
            size = _cachedFilmLutSize;
            cols = _cachedFilmLutCols;

            if (gr != null)
            {
                SyncGrContextLocked(gr);
                if (_gpuFilmLutTex == null)
                {
                    _gpuFilmLutTex = _cpuFilmLutAtlas.ToTextureImage(gr);
                    if (_gpuFilmLutTex == null) return null;
                    _gpuFilmLutShader?.Dispose();
                    _gpuFilmLutShader = _gpuFilmLutTex.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, LinearClampSampling);
                }
                if (_gpuFilmLutShader != null) return _gpuFilmLutShader;
            }

            return _gpuFilmLutShader ??= _cpuFilmLutAtlas.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, LinearClampSampling);
        }

        internal static Half[] BuildFilmLutAtlasHalf(LutCube3D lut, int cols, out int w, out int h)
        {
            int n = lut.Size;
            int rows = (n + cols - 1) / cols;
            w = cols * n;
            h = rows * n;
            Half[] halfRgba = new Half[w * h * 4];
            Half one = (Half)1.0f;

            for (int b = 0; b < n; b++)
            {
                int tileRow = b / cols;
                int tileCol = b - tileRow * cols;
                for (int g = 0; g < n; g++)
                {
                    int dstY = tileRow * n + g;
                    for (int r = 0; r < n; r++)
                    {
                        int srcIdx = ((b * n + g) * n + r) * 3;
                        int dstX = tileCol * n + r;
                        int d = (dstY * w + dstX) * 4;
                        halfRgba[d] = (Half)lut.Data[srcIdx];
                        halfRgba[d + 1] = (Half)lut.Data[srcIdx + 1];
                        halfRgba[d + 2] = (Half)lut.Data[srcIdx + 2];
                        halfRgba[d + 3] = one;
                    }
                }
            }
            return halfRgba;
        }

        private static SKImage BuildFilmLutAtlas(LutCube3D lut, int cols)
        {
            Half[] halfRgba = BuildFilmLutAtlasHalf(lut, cols, out int w, out int h);
            var info = new SKImageInfo(w, h, SKColorType.RgbaF16, SKAlphaType.Opaque);
            using var data = SKData.CreateCopy(MemoryMarshal.AsBytes(halfRgba.AsSpan()));
            return SKImage.FromPixels(info, data, w * 8);
        }

        internal static void FillLut1DHalfBuffer(
            RawEditParameters p,
            Half[] table,
            ref int cachedRow0Sig,
            ref int cachedRow1Sig,
            ref int cachedRow2Sig,
            ref int cachedRow3Sig,
            bool forceAll)
        {
            Half one = (Half)1.0f;

            int r0Sig = ComputeRow0Sig(p);
            if (cachedRow0Sig != r0Sig || forceAll)
            {
                cachedRow0Sig = r0Sig;
                float[]? highCurve = r0Sig != 0
                    ? RawPhotoRenderEngine.BuildHighlightCurveLut(p.Highlights, p.Whites < 0f ? p.Whites * 0.35f : 0f, out _)
                    : null;
                for (int i = 0; i < Lut1DWidth; i++)
                {
                    float hcVal = highCurve != null ? highCurve[Math.Min(highCurve.Length - 1, i * 4)] : (i / 1024f) * RawPhotoRenderEngine.ToneLutMaxEv;
                    int p0 = i * 4;
                    table[p0] = (Half)hcVal;
                    table[p0 + 3] = one;
                }
            }

            int r1Sig = ComputeRow1Sig(p);
            if (cachedRow1Sig != r1Sig || forceAll)
            {
                cachedRow1Sig = r1Sig;
                float[]? dispTone = r1Sig != 0
                    ? RawPhotoRenderEngine.BuildDisplayToneLut(p.Contrast, p.Whites, p.Blacks)
                    : null;
                for (int i = 0; i < Lut1DWidth; i++)
                {
                    float dtVal = dispTone != null ? dispTone[i] : i / 1024f;
                    int p1 = (Lut1DWidth + i) * 4;
                    table[p1] = (Half)dtVal;
                    table[p1 + 3] = one;
                }
            }

            int r2Sig = ComputeRow2Sig(p);
            if (cachedRow2Sig != r2Sig || forceAll)
            {
                cachedRow2Sig = r2Sig;
                bool hasCurves = r2Sig != 0;
                bool hasMasterCurve = hasCurves && (!RawEditParameters.IsIdentityCurve(p.CurveRgb) || !p.ParametricCurve.IsNeutral);
                float[]? rgbCurve = hasMasterCurve ? RawPhotoRenderEngine.BuildMasterToneCurveLut1D(p) : null;
                float[]? rCurve = hasCurves && !RawEditParameters.IsIdentityCurve(p.CurveRed) ? RawPhotoRenderEngine.BuildToneCurveLut1D(p.CurveRed) : null;
                float[]? gCurve = hasCurves && !RawEditParameters.IsIdentityCurve(p.CurveGreen) ? RawPhotoRenderEngine.BuildToneCurveLut1D(p.CurveGreen) : null;
                float[]? bCurve = hasCurves && !RawEditParameters.IsIdentityCurve(p.CurveBlue) ? RawPhotoRenderEngine.BuildToneCurveLut1D(p.CurveBlue) : null;
                for (int i = 0; i < Lut1DWidth; i++)
                {
                    float baseV = rgbCurve != null ? rgbCurve[i] : i / 1024f;
                    float rV = rCurve != null ? SampleLinear1D(rCurve, baseV) : baseV;
                    float gV = gCurve != null ? SampleLinear1D(gCurve, baseV) : baseV;
                    float bV = bCurve != null ? SampleLinear1D(bCurve, baseV) : baseV;
                    int p2 = (Lut1DWidth * 2 + i) * 4;
                    table[p2] = (Half)rV;
                    table[p2 + 1] = (Half)gV;
                    table[p2 + 2] = (Half)bV;
                    table[p2 + 3] = one;
                }
            }

            int r3Sig = ComputeRow3Sig(p);
            if (cachedRow3Sig != r3Sig || forceAll)
            {
                cachedRow3Sig = r3Sig;
                var colorStage = r3Sig != 0 ? new OkLabColorMath.CompiledColorStage(p, null) : null;
                for (int i = 0; i < Lut1DWidth; i++)
                {
                    int p3 = (Lut1DWidth * 3 + i) * 4;
                    if (colorStage != null && colorStage.HasMixer)
                    {
                        int lutIdx = Math.Clamp(i * 2, 0, OkLabColorMath.CompiledColorStage.MixerLutSize);
                        colorStage.SampleMixerLut(lutIdx, out float dh, out float ds, out float dl);
                        table[p3] = (Half)dh;
                        table[p3 + 1] = (Half)ds;
                        table[p3 + 2] = (Half)dl;
                    }
                    else
                    {
                        table[p3] = (Half)0f;
                        table[p3 + 1] = (Half)0f;
                        table[p3 + 2] = (Half)0f;
                    }
                    table[p3 + 3] = one;
                }
            }
        }

        private SKImage UpdateLut1DImage(RawEditParameters p)
        {
            FillLut1DHalfBuffer(p, _lut1DBuf, ref _cachedRow0Sig, ref _cachedRow1Sig, ref _cachedRow2Sig, ref _cachedRow3Sig, !_hasCachedLut1D);
            var info = new SKImageInfo(Lut1DWidth, Lut1DHeight, SKColorType.RgbaF16, SKAlphaType.Opaque);
            using var data = SKData.CreateCopy(MemoryMarshal.AsBytes(_lut1DBuf.AsSpan()));
            return SKImage.FromPixels(info, data, Lut1DWidth * 8);
        }

        private static float SampleLinear1D(float[] lut, float x)
        {
            float pos = Math.Clamp(x, 0f, 1f) * (lut.Length - 1);
            int idx0 = (int)pos;
            if (idx0 >= lut.Length - 1) return lut[^1];
            return lut[idx0] + (lut[idx0 + 1] - lut[idx0]) * (pos - idx0);
        }

        private static SKImage CreateDummyFilmLut()
        {
            Half[] halfRgba = new Half[16 * 4];
            for (int i = 0; i < 16; i++) halfRgba[i * 4 + 3] = (Half)1f;
            var info = new SKImageInfo(4, 4, SKColorType.RgbaF16, SKAlphaType.Opaque);
            using var data = SKData.CreateCopy(MemoryMarshal.AsBytes(halfRgba.AsSpan()));
            return SKImage.FromPixels(info, data, 4 * 8);
        }

        private static SKImage CreateDummyLut1D()
        {
            Half[] table = new Half[4 * 4 * 4];
            for (int i = 0; i < 16; i++) table[i * 4 + 3] = (Half)1f;
            var info = new SKImageInfo(4, 4, SKColorType.RgbaF16, SKAlphaType.Opaque);
            using var data = SKData.CreateCopy(MemoryMarshal.AsBytes(table.AsSpan()));
            return SKImage.FromPixels(info, data, 4 * 8);
        }

        private static void Set2(SKRuntimeEffectUniforms u, string k, float[] buf, float a, float b)
        {
            buf[0] = a; buf[1] = b; u[k] = buf;
        }
        private static void Set3(SKRuntimeEffectUniforms u, string k, float[] buf, float a, float b, float c)
        {
            buf[0] = a; buf[1] = b; buf[2] = c; u[k] = buf;
        }
        private static void Set4(SKRuntimeEffectUniforms u, string k, float[] buf, float a, float b, float c, float d)
        {
            buf[0] = a; buf[1] = b; buf[2] = c; buf[3] = d; u[k] = buf;
        }

        internal static void PopulateNativeUniforms(
            ref NativeGpuUniforms u,
            RawPhotoRenderEngine.GpuBaseSnapshot baseSnap,
            GpuRenderFrame frame,
            int lutSize,
            int lutCols,
            float viewX,
            float viewY,
            float viewW,
            float viewH,
            float swapW,
            float swapH,
            bool isRoiPass,
            bool lut1DHasData)
        {
            var p = frame.Edit;
            u.ViewRect = new Vec4f(viewX, viewY, viewW, viewH);
            u.SwapParams = new Vec4f(swapW, swapH, isRoiPass ? 1f : 0f, lut1DHasData ? 1f : 0f);
            u.ImgSize = new Vec4f(baseSnap.Width, baseSnap.Height, frame.FullWidth, frame.FullHeight);
            u.RoiNormRect = new Vec4f(frame.RoiNormX, frame.RoiNormY, frame.RoiNormW, frame.RoiNormH);
            u.RoiPixelOffset = new Vec4f(frame.RoiPixelOffsetX, frame.RoiPixelOffsetY, 0f, 0f);

            var (targetK, targetTint) = WhiteBalanceMath.PresetToTemperatureAndTint(
                p.WhiteBalance, frame.AsShotKelvin, frame.AsShotTint, p.TemperatureKelvin, p.Tint);
            if (p.WbShiftRed != 0 || p.WbShiftBlue != 0)
            {
                targetK = Math.Clamp(targetK - p.WbShiftBlue * 150f + p.WbShiftRed * 75f, 2000f, 10000f);
                targetTint = Math.Clamp(targetTint + p.WbShiftRed * 3.5f - p.WbShiftBlue * 1.0f, -100f, 100f);
            }
            float[] wbMat = WhiteBalanceMath.BuildAdaptationMatrix(frame.AsShotKelvin, frame.AsShotTint, targetK, targetTint);
            u.WbRow0 = new Vec4f(wbMat[0], wbMat[1], wbMat[2], 0f);
            u.WbRow1 = new Vec4f(wbMat[3], wbMat[4], wbMat[5], 0f);
            u.WbRow2 = new Vec4f(wbMat[6], wbMat[7], wbMat[8], 0f);
            float expGain = MathF.Pow(2f, frame.BaseLiftEv + p.ExposureEv);

            bool useAcrosFilter = p.FilmProfile == FilmProfileId.Acros && p.MonoFilter != MonoColorFilter.None;
            float ar = 1f, ag = 1f, ab = 1f;
            if (useAcrosFilter)
            {
                (ar, ag, ab) = p.MonoFilter switch
                {
                    MonoColorFilter.Red => (1.50f, 0.80f, 0.40f),
                    MonoColorFilter.Yellow => (1.20f, 1.10f, 0.50f),
                    MonoColorFilter.Green => (0.70f, 1.25f, 0.70f),
                    _ => (1f, 1f, 1f)
                };
            }
            u.ExposureAcros = new Vec4f(expGain, ar, ag, ab);

            bool hasSceneContrast = MathF.Abs(p.Contrast) > 0.01f;
            bool hasShadows = MathF.Abs(p.Shadows) > 0.01f;
            float sceneContrastSlope = 1f + (p.Contrast / 100f) * 0.20f;
            float shadowStrength = hasShadows ? MathF.Sign(p.Shadows) * (0.45f * (MathF.Abs(p.Shadows) / 100f) + 0.55f * MathF.Pow(MathF.Abs(p.Shadows) / 100f, 2f)) : 0f;
            u.SceneParams = new Vec4f(hasSceneContrast ? 1f : 0f, sceneContrastSlope, hasShadows ? 1f : 0f, shadowStrength);

            bool hasHigh = MathF.Abs(p.Highlights) > 0.01f || p.Whites < -0.01f;
            float highLastSlope = hasHigh
                ? RawPhotoRenderEngine.ComputeHighlightLastSlope(p.Highlights, p.Whites < 0f ? p.Whites * 0.35f : 0f)
                : 1f;
            int dr = p.DynamicRange;
            float drK = dr is 200 or 400
                ? ((dr / 100f) - 1f) / (((dr / 100f) - RawPhotoRenderEngine.MiddleGray) * (1f - RawPhotoRenderEngine.MiddleGray))
                : 0f;

            bool isCustomLut = p.FilmProfile == FilmProfileId.CustomLut && !string.IsNullOrWhiteSpace(p.CustomLutId);
            float mode = 0f;
            if (p.FilmProfile == FilmProfileId.FLog2Flat) mode = 1f;
            else if (frame.FilmLut != null && isCustomLut && frame.CustomLutIsStandardLog) mode = 4f;
            else if (frame.FilmLut != null && isCustomLut && !frame.CustomLutIsFLog2) mode = 3f;
            else if (frame.FilmLut != null) mode = 2f;

            u.ToneFlags = new Vec4f(hasHigh ? 1f : 0f, highLastSlope, drK, mode);

            bool needsHuePres = frame.FilmLut != null &&
                p.FilmProfile != FilmProfileId.Neutral &&
                p.FilmProfile != FilmProfileId.FLog2Flat &&
                (!isCustomLut || frame.CustomLutIsFLog2) &&
                p.HasToneModifications;
            float lutBlend = Math.Clamp(p.LutStrength / 100f, 0f, 1f);
            u.LutParams = new Vec4f(lutSize, lutCols, lutBlend, needsHuePres ? 1f : 0f);

            bool hasDispTone = MathF.Abs(p.Contrast) > 0.01f || MathF.Abs(p.Whites) > 0.01f || MathF.Abs(p.Blacks) > 0.01f;
            bool hasCurves = p.HasAnyCurveModifications;
            var colorStage = new OkLabColorMath.CompiledColorStage(p, null, buildMixerLut: false);
            bool hasSatVib = MathF.Abs(p.Saturation) > 0.01f || MathF.Abs(p.Vibrance) > 0.01f;
            u.DisplayFlags = new Vec4f(hasDispTone ? 1f : 0f, hasCurves ? 1f : 0f, colorStage.HasMixer ? 1f : 0f, hasSatVib ? 1f : 0f);

            float satMult = 1f + p.Saturation / 100f;
            float vibAmt = p.Vibrance / 100f;
            float chromeStr = p.ColorChrome switch { EffectStrength.Weak => 0.50f, EffectStrength.Strong => 1.00f, _ => 0f };
            float blueStr = p.ColorChromeBlue switch { EffectStrength.Weak => 0.48f, EffectStrength.Strong => 1.00f, _ => 0f };
            u.ColorParams = new Vec4f(satMult, vibAmt, chromeStr, blueStr);

            bool hasAnyDetail = baseSnap.TexRadius > 0 || baseSnap.ClarRadius > 0 || baseSnap.ShpRadius > 0;
            float texStr = MathF.Abs(p.Texture) > 0.5f ? p.Texture / 100f : 0f;
            float clarAmt = MathF.Abs(p.Clarity) > 0.5f ? (p.Clarity / 100f) * 0.60f : 0f;
            float shpGain = 0f, shpLimit = 1f, shpMask = 0f;
            if (p.Sharpness > 0.5f && baseSnap.ShpRadius > 0)
            {
                float amtN = Math.Clamp(p.Sharpness / 100f, 0f, 1f);
                float radN = Math.Clamp(p.SharpenRadius, 0.5f, 3.0f);
                float detN = Math.Clamp(p.SharpenDetail / 100f, 0f, 1f);
                shpMask = Math.Clamp(p.SharpenMasking / 100f, 0f, 1f);
                shpLimit = 0.03f * MathF.Pow(18f, detN);
                shpGain = (0.55f + 0.35f * (radN - 0.5f) / 2.5f) * amtN * 1.35f;
            }
            u.DetailParams = new Vec4f(hasAnyDetail ? 1f : 0f, texStr, clarAmt, shpGain);
            u.ShpParams = new Vec4f(shpLimit, shpMask, 0f, 0f);

            float vigAmt = MathF.Abs(p.Vignette) > 0.01f ? Math.Clamp(p.Vignette / 100f, -1f, 1f) : 0f;
            float vigStart = 0.15f + (Math.Clamp(p.VignetteMidpoint, 0f, 100f) / 100f) * 0.95f;
            float vigWidth = 0.05f + (Math.Clamp(p.VignetteFeather, 0f, 100f) / 100f) * 1.10f;
            float vigRound = Math.Clamp(p.VignetteRoundness / 100f, -1f, 1f);
            float vigAspectMix = Math.Clamp((vigRound + 1f) * 0.5f, 0f, 1f);
            float vigPower = vigRound >= 0f ? 2f : 2f + (-vigRound) * 6f;
            float vigHl = Math.Clamp(p.VignetteHighlights / 100f, 0f, 1f);
            float vigStyle = p.VignetteStyle switch
            {
                VignetteStyle.ColorPriority => 1f,
                VignetteStyle.PaintOverlay => 2f,
                _ => 0f
            };
            float refAspect = frame.FullWidth / (float)Math.Max(1, frame.FullHeight);
            u.VigParams = new Vec4f(vigAmt, vigStart, 1f / MathF.Max(1e-4f, vigWidth), vigAspectMix);
            u.VigParams2 = new Vec4f(vigPower, vigHl, vigStyle, refAspect);

            RawPhotoRenderEngine.ResolveGrainParams(p, out float gAmt, out float gSize, out float gRough);
            float gAmtNorm = gAmt > 0.5f ? Math.Clamp(gAmt / 100f, 0f, 1f) * (0.045f + 0.065f * Math.Clamp(gSize / 100f, 0f, 1f)) : 0f;
            float gFreq = 1f / (0.85f + Math.Clamp(gSize / 100f, 0f, 1f) * 2.4f);
            float gFine = 0.25f + Math.Clamp(gRough / 100f, 0f, 1f) * 0.65f;
            u.GrainParams = new Vec4f(gAmtNorm, gFreq, gFine, 1f - gFine * 0.45f);

            var pts = colorStage.Points;
            u.PtHeader = new Vec4f(Math.Min(4, pts.Length), 0f, 0f, 0f);
            static void PackPt(OkLabColorMath.CompiledPointTarget pt, out Vec4f a, out Vec4f b, out Vec4f c)
            {
                a = new Vec4f(pt.HRad, pt.C, pt.L, pt.Dh);
                b = new Vec4f(pt.Sat, pt.Dl, pt.Var, pt.Wh);
                c = new Vec4f(pt.Wc, pt.Wl, 0f, 0f);
            }
            PackPt(pts.Length > 0 ? pts[0] : default, out u.PtA0, out u.PtB0, out u.PtC0);
            PackPt(pts.Length > 1 ? pts[1] : default, out u.PtA1, out u.PtB1, out u.PtC1);
            PackPt(pts.Length > 2 ? pts[2] : default, out u.PtA2, out u.PtB2, out u.PtC2);
            PackPt(pts.Length > 3 ? pts[3] : default, out u.PtA3, out u.PtB3, out u.PtC3);

            if (colorStage.HasGrading)
            {
                u.GradeShd = new Vec4f(colorStage.GradeShadows.A, colorStage.GradeShadows.B, colorStage.GradeShadows.Lum, 1f);
                u.GradeMid = new Vec4f(colorStage.GradeMidtones.A, colorStage.GradeMidtones.B, colorStage.GradeMidtones.Lum, 0f);
                u.GradeHlt = new Vec4f(colorStage.GradeHighlights.A, colorStage.GradeHighlights.B, colorStage.GradeHighlights.Lum, 0f);
                u.GradeGlb = new Vec4f(colorStage.GradeGlobal.A, colorStage.GradeGlobal.B, colorStage.GradeGlobal.Lum, 0f);
                u.GradeBlendBal = new Vec4f(colorStage.GradeBlending, colorStage.GradeBalance, 0f, 0f);
            }
            else
            {
                u.GradeShd = default;
                u.GradeMid = default;
                u.GradeHlt = default;
                u.GradeGlb = default;
                u.GradeBlendBal = new Vec4f(0.5f, 0f, 0f, 0f);
            }
        }

        private static void PopulateUniforms(
            SKRuntimeEffectUniforms uniforms,
            UniformScratch s,
            SKRect dstRect,
            RawPhotoRenderEngine.GpuBaseSnapshot baseSnap,
            GpuRenderFrame frame,
            int lutSize,
            int lutCols)
        {
            NativeGpuUniforms nu = default;
            PopulateNativeUniforms(
                ref nu, baseSnap, frame, lutSize, lutCols,
                dstRect.Left, dstRect.Top, dstRect.Width, dstRect.Height,
                dstRect.Width, dstRect.Height, isRoiPass: false, lut1DHasData: true);

            Set2(uniforms, "uDstOrigin", s.F2A, nu.ViewRect.X, nu.ViewRect.Y);
            Set2(uniforms, "uDstSize", s.F2B, nu.ViewRect.Z, nu.ViewRect.W);
            Set2(uniforms, "uImgSize", s.F2C, nu.ImgSize.X, nu.ImgSize.Y);
            Set4(uniforms, "uRoiNorm", s.F4Roi, nu.RoiNormRect.X, nu.RoiNormRect.Y, nu.RoiNormRect.Z, nu.RoiNormRect.W);
            Set2(uniforms, "uRoiPixelOffset", s.F2Roi, nu.RoiPixelOffset.X, nu.RoiPixelOffset.Y);

            Set3(uniforms, "uWbRow0", s.Wb0, nu.WbRow0.X, nu.WbRow0.Y, nu.WbRow0.Z);
            Set3(uniforms, "uWbRow1", s.Wb1, nu.WbRow1.X, nu.WbRow1.Y, nu.WbRow1.Z);
            Set3(uniforms, "uWbRow2", s.Wb2, nu.WbRow2.X, nu.WbRow2.Y, nu.WbRow2.Z);
            uniforms["uExposureGain"] = nu.ExposureAcros.X;
            Set3(uniforms, "uAcrosFilter", s.Acros, nu.ExposureAcros.Y, nu.ExposureAcros.Z, nu.ExposureAcros.W);

            Set4(uniforms, "uSceneParams", s.Scene, nu.SceneParams.X, nu.SceneParams.Y, nu.SceneParams.Z, nu.SceneParams.W);
            Set4(uniforms, "uToneFlags", s.Tone, nu.ToneFlags.X, nu.ToneFlags.Y, nu.ToneFlags.Z, nu.ToneFlags.W);
            Set4(uniforms, "uLutParams", s.Lut, nu.LutParams.X, nu.LutParams.Y, nu.LutParams.Z, nu.LutParams.W);
            Set4(uniforms, "uDisplayFlags", s.Disp, nu.DisplayFlags.X, nu.DisplayFlags.Y, nu.DisplayFlags.Z, nu.DisplayFlags.W);
            Set4(uniforms, "uColorParams", s.Color, nu.ColorParams.X, nu.ColorParams.Y, nu.ColorParams.Z, nu.ColorParams.W);
            Set4(uniforms, "uDetailParams", s.Detail, nu.DetailParams.X, nu.DetailParams.Y, nu.DetailParams.Z, nu.DetailParams.W);
            Set4(uniforms, "uShpParams", s.Shp, nu.ShpParams.X, nu.ShpParams.Y, 0f, 0f);
            Set4(uniforms, "uVigParams", s.Vig, nu.VigParams.X, nu.VigParams.Y, nu.VigParams.Z, nu.VigParams.W);
            Set4(uniforms, "uVigParams2", s.Vig2, nu.VigParams2.X, nu.VigParams2.Y, nu.VigParams2.Z, nu.VigParams2.W);
            Set4(uniforms, "uGrainParams", s.Grain, nu.GrainParams.X, nu.GrainParams.Y, nu.GrainParams.Z, nu.GrainParams.W);

            uniforms["uPtCount"] = nu.PtHeader.X;
            Set4(uniforms, "uPtA0", s.PtA0, nu.PtA0.X, nu.PtA0.Y, nu.PtA0.Z, nu.PtA0.W);
            Set4(uniforms, "uPtB0", s.PtB0, nu.PtB0.X, nu.PtB0.Y, nu.PtB0.Z, nu.PtB0.W);
            Set4(uniforms, "uPtC0", s.PtC0, nu.PtC0.X, nu.PtC0.Y, nu.PtC0.Z, nu.PtC0.W);
            Set4(uniforms, "uPtA1", s.PtA1, nu.PtA1.X, nu.PtA1.Y, nu.PtA1.Z, nu.PtA1.W);
            Set4(uniforms, "uPtB1", s.PtB1, nu.PtB1.X, nu.PtB1.Y, nu.PtB1.Z, nu.PtB1.W);
            Set4(uniforms, "uPtC1", s.PtC1, nu.PtC1.X, nu.PtC1.Y, nu.PtC1.Z, nu.PtC1.W);
            Set4(uniforms, "uPtA2", s.PtA2, nu.PtA2.X, nu.PtA2.Y, nu.PtA2.Z, nu.PtA2.W);
            Set4(uniforms, "uPtB2", s.PtB2, nu.PtB2.X, nu.PtB2.Y, nu.PtB2.Z, nu.PtB2.W);
            Set4(uniforms, "uPtC2", s.PtC2, nu.PtC2.X, nu.PtC2.Y, nu.PtC2.Z, nu.PtC2.W);
            Set4(uniforms, "uPtA3", s.PtA3, nu.PtA3.X, nu.PtA3.Y, nu.PtA3.Z, nu.PtA3.W);
            Set4(uniforms, "uPtB3", s.PtB3, nu.PtB3.X, nu.PtB3.Y, nu.PtB3.Z, nu.PtB3.W);
            Set4(uniforms, "uPtC3", s.PtC3, nu.PtC3.X, nu.PtC3.Y, nu.PtC3.Z, nu.PtC3.W);

            uniforms["uHasGrading"] = nu.GradeShd.W;
            Set3(uniforms, "uGradeShd", s.GrS, nu.GradeShd.X, nu.GradeShd.Y, nu.GradeShd.Z);
            Set3(uniforms, "uGradeMid", s.GrM, nu.GradeMid.X, nu.GradeMid.Y, nu.GradeMid.Z);
            Set3(uniforms, "uGradeHlt", s.GrH, nu.GradeHlt.X, nu.GradeHlt.Y, nu.GradeHlt.Z);
            Set3(uniforms, "uGradeGlb", s.GrG, nu.GradeGlb.X, nu.GradeGlb.Y, nu.GradeGlb.Z);
            Set2(uniforms, "uGradeBlendBal", s.F2D, nu.GradeBlendBal.X, nu.GradeBlendBal.Y);
            return;
        }

    }
}
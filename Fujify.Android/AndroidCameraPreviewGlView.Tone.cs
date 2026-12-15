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
using System.Globalization;
using Android.Opengl;
using Android.Util;
using Fujify.Services.Camera;
using Java.Nio;

namespace Fujify.Android
{
    // C4fg: ES2 Local Laplacian Highlights/Shadows. Independent reimplementation
    // of the public local-Laplacian math (Paris/Hasinoff/Kautz 2011, MIT; Aubry
    // et al. 2014) following the algorithm shape of Photon Camera's GREEN
    // ShadowsHighlightsShader.kt / ToneBaseGl.kt (Apache-2.0, pin v1.29.2.3).
    // The pyramid is split into pass-per-program chunks so every program stays
    // inside the ES2 16-vec4 fragment uniform floor; level values are stored as
    // 16-bit fixed point across two RGBA8 channels, which ES2 can render
    // everywhere. If the pyramid/apply programs or targets fail, the same CPU
    // operator runs on a cube readback so the preview keeps capture parity.
    internal sealed partial class AndroidCameraPreviewGlView
    {
        private void CompileTonePrograms()
        {
            string cubeVert =
                "attribute vec2 aPosition;\n" +
                "attribute vec2 aTexCoord;\n" +
                "uniform mat4 uSTMatrix;\n" +
                "varying vec2 vTexCoord;\n" +
                "void main() {\n" +
                "    gl_Position = vec4(aPosition, 0.0, 1.0);\n" +
                "    vTexCoord = (uSTMatrix * vec4(aTexCoord, 0.0, 1.0)).xy;\n" +
                "}\n";
            string simpleVert =
                "attribute vec2 aPosition;\n" +
                "attribute vec2 aTexCoord;\n" +
                "varying vec2 vTexCoord;\n" +
                "void main() {\n" +
                "    gl_Position = vec4(aPosition, 0.0, 1.0);\n" +
                "    vTexCoord = aTexCoord;\n" +
                "}\n";

            _toneCubeProgram = LinkToneProgram(cubeVert, BuildToneCubeFragmentSource());
            if (_toneCubeProgram != 0)
            {
                _toneCubePosLoc = GLES20.GlGetAttribLocation(_toneCubeProgram, "aPosition");
                _toneCubeCoordLoc = GLES20.GlGetAttribLocation(_toneCubeProgram, "aTexCoord");
                _toneCubeStLoc = GLES20.GlGetUniformLocation(_toneCubeProgram, "uSTMatrix");
                _toneCubeCamLoc = GLES20.GlGetUniformLocation(_toneCubeProgram, "uCameraTexture");
                _toneCubeLutLoc = GLES20.GlGetUniformLocation(_toneCubeProgram, "uLutTexture");
                _toneCubeTexelLoc = GLES20.GlGetUniformLocation(_toneCubeProgram, "uTexelSize");
                _toneCubeLutDimLoc = GLES20.GlGetUniformLocation(_toneCubeProgram, "uLutDim");
            }

            _toneDownProgram = LinkToneProgram(simpleVert, BuildToneDownFragmentSource());
            if (_toneDownProgram != 0)
            {
                _toneDownPosLoc = GLES20.GlGetAttribLocation(_toneDownProgram, "aPosition");
                _toneDownCoordLoc = GLES20.GlGetAttribLocation(_toneDownProgram, "aTexCoord");
                _toneDownSourceLoc = GLES20.GlGetUniformLocation(_toneDownProgram, "uToneSource");
                _toneDownSourceTexelLoc = GLES20.GlGetUniformLocation(_toneDownProgram, "uToneSourceTexel");
                _toneDownFromColorLoc = GLES20.GlGetUniformLocation(_toneDownProgram, "uFromColor");
            }

            _toneStatsProgram = LinkToneProgram(simpleVert, BuildToneStatsFragmentSource());
            if (_toneStatsProgram != 0)
            {
                _toneStatsPosLoc = GLES20.GlGetAttribLocation(_toneStatsProgram, "aPosition");
                _toneStatsCoordLoc = GLES20.GlGetAttribLocation(_toneStatsProgram, "aTexCoord");
                _toneStatsSourceLoc = GLES20.GlGetUniformLocation(_toneStatsProgram, "uToneStatsSource");
            }

            _toneApplyProgram = LinkToneProgram(simpleVert, BuildToneApplyFragmentSource());
            if (_toneApplyProgram != 0)
            {
                _toneApplyPosLoc = GLES20.GlGetAttribLocation(_toneApplyProgram, "aPosition");
                _toneApplyCoordLoc = GLES20.GlGetAttribLocation(_toneApplyProgram, "aTexCoord");
                _toneApplyColorLoc = GLES20.GlGetUniformLocation(_toneApplyProgram, "uToneColor");
                _toneApplyB1Loc = GLES20.GlGetUniformLocation(_toneApplyProgram, "uToneB1");
                _toneApplyB2Loc = GLES20.GlGetUniformLocation(_toneApplyProgram, "uToneB2");
                _toneApplyB3Loc = GLES20.GlGetUniformLocation(_toneApplyProgram, "uToneB3");
                _toneApplyStatsLoc = GLES20.GlGetUniformLocation(_toneApplyProgram, "uToneStats");
                _toneApplyB1SizeLoc = GLES20.GlGetUniformLocation(_toneApplyProgram, "uToneB1Size");
                _toneApplyB2SizeLoc = GLES20.GlGetUniformLocation(_toneApplyProgram, "uToneB2Size");
                _toneApplyB3SizeLoc = GLES20.GlGetUniformLocation(_toneApplyProgram, "uToneB3Size");
                _toneApplyHighlightsLoc = GLES20.GlGetUniformLocation(_toneApplyProgram, "uHighlights");
                _toneApplyShadowsLoc = GLES20.GlGetUniformLocation(_toneApplyProgram, "uShadows");
            }

            _toneDisplayProgram = LinkToneProgram(simpleVert, BuildToneDisplayFragmentSource());
            if (_toneDisplayProgram != 0)
            {
                _toneDisplayPosLoc = GLES20.GlGetAttribLocation(_toneDisplayProgram, "aPosition");
                _toneDisplayCoordLoc = GLES20.GlGetAttribLocation(_toneDisplayProgram, "aTexCoord");
                _toneDisplayInputLoc = GLES20.GlGetUniformLocation(_toneDisplayProgram, "uToneInput");
                _toneDisplayTexelLoc = GLES20.GlGetUniformLocation(_toneDisplayProgram, "uTexelSize");
                _toneDisplayFlashLoc = GLES20.GlGetUniformLocation(_toneDisplayProgram, "uFlash");
                _toneDisplaySharpnessLoc = GLES20.GlGetUniformLocation(_toneDisplayProgram, "uSharpness");
                _toneDisplayHdfLoc = GLES20.GlGetUniformLocation(_toneDisplayProgram, "uHdf");
                _toneDisplayHalationLoc = GLES20.GlGetUniformLocation(_toneDisplayProgram, "uHalation");
                _toneDisplayGrainLoc = GLES20.GlGetUniformLocation(_toneDisplayProgram, "uGrain");
                _toneDisplayTimeLoc = GLES20.GlGetUniformLocation(_toneDisplayProgram, "uTime");
            }

            if (_toneCubeProgram == 0 || _toneDownProgram == 0 || _toneStatsProgram == 0 ||
                _toneApplyProgram == 0 || _toneDisplayProgram == 0)
            {
                _toneUnavailable = true;
            }
        }

        private int LinkToneProgram(string vertexSource, string fragmentSource)
        {
            int vs = CompileShader(GLES20.GlVertexShader, vertexSource);
            int fs = CompileShader(GLES20.GlFragmentShader, fragmentSource);
            if (vs == 0 || fs == 0)
            {
                if (vs != 0) GLES20.GlDeleteShader(vs);
                if (fs != 0) GLES20.GlDeleteShader(fs);
                return 0;
            }
            int program = GLES20.GlCreateProgram();
            GLES20.GlAttachShader(program, vs);
            GLES20.GlAttachShader(program, fs);
            GLES20.GlLinkProgram(program);
            int[] linked = new int[1];
            GLES20.GlGetProgramiv(program, GLES20.GlLinkStatus, linked, 0);
            GLES20.GlDeleteShader(vs);
            GLES20.GlDeleteShader(fs);
            if (linked[0] == 0)
            {
                Log.Error(LogTag, $"Tone program link error: {GLES20.GlGetProgramInfoLog(program)}");
                GLES20.GlDeleteProgram(program);
                return 0;
            }
            return program;
        }

        private static string ToneDownHelpers()
        {
            return
                "const float TONE_MIN = " + GlslFloatPrecise(CameraLocalTone.LevelMin) + ";\n" +
                "const float TONE_RANGE = " + GlslFloatPrecise(CameraLocalTone.LevelRange) + ";\n" +
                "float toneDecode(vec2 rg) {\n" +
                "    float v = floor(rg.r * 255.0 + 0.5) * 256.0 + floor(rg.g * 255.0 + 0.5);\n" +
                "    return v / 65535.0 * TONE_RANGE + TONE_MIN;\n" +
                "}\n" +
                "vec4 toneEncode(float level) {\n" +
                "    float t = clamp((level - TONE_MIN) / TONE_RANGE, 0.0, 1.0);\n" +
                "    float v = floor(t * 65535.0 + 0.5);\n" +
                "    return vec4(floor(v / 256.0) / 255.0, mod(v, 256.0) / 255.0, 0.0, 1.0);\n" +
                "}\n";
        }

        private static string BuildToneCubeFragmentSource()
        {
            return
                "#extension GL_OES_EGL_image_external : require\n" +
                "precision highp float;\n" +
                "varying vec2 vTexCoord;\n" +
                "uniform samplerExternalOES uCameraTexture;\n" +
                "uniform sampler2D uLutTexture;\n" +
                "uniform vec2 uTexelSize;\n" +
                "uniform vec4 uLutDim;\n" +
                CameraPreviewDither.GlslHelpers +
                "vec3 sampleLut3D(vec3 c) {\n" +
                "    vec3 cl = clamp(c, 0.0, 1.0);\n" +
                "    float n = max(uLutDim.x, 2.0);\n" +
                "    float cols = max(uLutDim.y, 1.0);\n" +
                "    float aw = max(uLutDim.z, 1.0);\n" +
                "    float ah = max(uLutDim.w, 1.0);\n" +
                "    float nm1 = n - 1.0;\n" +
                "    float bScaled = cl.b * nm1;\n" +
                "    float b0 = floor(bScaled);\n" +
                "    float b1 = min(b0 + 1.0, nm1);\n" +
                "    float bf = bScaled - b0;\n" +
                "    float rx = cl.r * nm1 + 0.5;\n" +
                "    float gy = cl.g * nm1 + 0.5;\n" +
                "    float row0 = floor(b0 / cols);\n" +
                "    float col0 = b0 - row0 * cols;\n" +
                "    float row1 = floor(b1 / cols);\n" +
                "    float col1 = b1 - row1 * cols;\n" +
                "    vec2 uv0 = vec2((col0 * n + rx) / aw, (row0 * n + gy) / ah);\n" +
                "    vec2 uv1 = vec2((col1 * n + rx) / aw, (row1 * n + gy) / ah);\n" +
                "    vec3 c0 = texture2D(uLutTexture, uv0).rgb;\n" +
                "    vec3 c1 = texture2D(uLutTexture, uv1).rgb;\n" +
                "    return mix(c0, c1, bf);\n" +
                "}\n" +
                "void main() {\n" +
                "    float ditherOffset = (previewDither(gl_FragCoord.xy) - 0.5) / 255.0;\n" +
                "    vec3 src = texture2D(uCameraTexture, vTexCoord).rgb;\n" +
                "    vec3 color = sampleLut3D(clamp(src, 0.0, 1.0));\n" +
                "    gl_FragColor = vec4(clamp(color + vec3(ditherOffset), 0.0, 1.0), 1.0);\n" +
                "}\n";
        }

        private static string BuildToneDownFragmentSource()
        {
            return
                "precision highp float;\n" +
                "varying vec2 vTexCoord;\n" +
                "uniform sampler2D uToneSource;\n" +
                "uniform vec2 uToneSourceTexel;\n" +
                "uniform float uFromColor;\n" +
                ToneDownHelpers() +
                "float toneLuma(vec3 c) {\n" +
                "    return dot(max(c, vec3(0.0)), vec3(0.2126, 0.7152, 0.0722));\n" +
                "}\n" +
                "void main() {\n" +
                "    vec2 o = uToneSourceTexel * 0.5;\n" +
                "    vec4 c0 = texture2D(uToneSource, clamp(vTexCoord + vec2(-o.x, -o.y), 0.0, 1.0));\n" +
                "    vec4 c1 = texture2D(uToneSource, clamp(vTexCoord + vec2(o.x, -o.y), 0.0, 1.0));\n" +
                "    vec4 c2 = texture2D(uToneSource, clamp(vTexCoord + vec2(-o.x, o.y), 0.0, 1.0));\n" +
                "    vec4 c3 = texture2D(uToneSource, clamp(vTexCoord + vec2(o.x, o.y), 0.0, 1.0));\n" +
                "    float l0 = uFromColor > 0.5 ? log2(" + GlslFloatPrecise(CameraLocalTone.Flare) + " + toneLuma(c0.rgb)) : toneDecode(c0.rg);\n" +
                "    float l1 = uFromColor > 0.5 ? log2(" + GlslFloatPrecise(CameraLocalTone.Flare) + " + toneLuma(c1.rgb)) : toneDecode(c1.rg);\n" +
                "    float l2 = uFromColor > 0.5 ? log2(" + GlslFloatPrecise(CameraLocalTone.Flare) + " + toneLuma(c2.rgb)) : toneDecode(c2.rg);\n" +
                "    float l3 = uFromColor > 0.5 ? log2(" + GlslFloatPrecise(CameraLocalTone.Flare) + " + toneLuma(c3.rgb)) : toneDecode(c3.rg);\n" +
                "    gl_FragColor = toneEncode((l0 + l1 + l2 + l3) * 0.25);\n" +
                "}\n";
        }

        private static string BuildToneStatsFragmentSource()
        {
            return
                "precision highp float;\n" +
                "varying vec2 vTexCoord;\n" +
                "uniform sampler2D uToneStatsSource;\n" +
                ToneDownHelpers() +
                "void main() {\n" +
                "    float low = 1.0e9;\n" +
                "    float high = -1.0e9;\n" +
                "    float sum = 0.0;\n" +
                "    for (int y = 0; y < " + CameraLocalTone.StatsGrid.ToString(CultureInfo.InvariantCulture) + "; ++y) {\n" +
                "        for (int x = 0; x < " + CameraLocalTone.StatsGrid.ToString(CultureInfo.InvariantCulture) + "; ++x) {\n" +
                "            vec2 uv = (vec2(float(x), float(y)) + 0.5) / " + GlslFloatPrecise(CameraLocalTone.StatsGrid) + ";\n" +
                "            float value = toneDecode(texture2D(uToneStatsSource, uv).rg);\n" +
                "            low = min(low, value);\n" +
                "            high = max(high, value);\n" +
                "            sum += value;\n" +
                "        }\n" +
                "    }\n" +
                "    float count = " + GlslFloatPrecise(CameraLocalTone.StatsGrid * CameraLocalTone.StatsGrid) + ";\n" +
                "    float mean = sum / count;\n" +
                "    gl_FragColor = vec4(\n" +
                "        clamp((low - TONE_MIN) / TONE_RANGE, 0.0, 1.0),\n" +
                "        clamp((high - TONE_MIN) / TONE_RANGE, 0.0, 1.0),\n" +
                "        clamp((mean - TONE_MIN) / TONE_RANGE, 0.0, 1.0),\n" +
                "        1.0);\n" +
                "}\n";
        }

        private static string BuildToneApplyFragmentSource()
        {
            Func<float, string> f = GlslFloatPrecise;
            return
                "precision highp float;\n" +
                "varying vec2 vTexCoord;\n" +
                "uniform sampler2D uToneColor;\n" +
                "uniform sampler2D uToneB1;\n" +
                "uniform sampler2D uToneB2;\n" +
                "uniform sampler2D uToneB3;\n" +
                "uniform sampler2D uToneStats;\n" +
                "uniform vec2 uToneB1Size;\n" +
                "uniform vec2 uToneB2Size;\n" +
                "uniform vec2 uToneB3Size;\n" +
                "uniform float uHighlights;\n" +
                "uniform float uShadows;\n" +
                "const float TONE_FLARE = " + f(CameraLocalTone.Flare) + ";\n" +
                "const float TONE_UP_RANGE = " + f(CameraLocalTone.UpsampleRange) + ";\n" +
                "const float TONE_UP_FLOOR = " + f(CameraLocalTone.UpsampleFloor) + ";\n" +
                "const float TONE_BLACK_LEVEL = " + f(CameraLocalTone.BlackLevel) + ";\n" +
                "const float TONE_BLACK_FLOOR = " + f(CameraLocalTone.BlackFloor) + ";\n" +
                "const float TONE_REF_HIGH = " + f(CameraLocalTone.ReferenceHigh) + ";\n" +
                "const float TONE_MIN_GAIN = " + f(CameraLocalTone.MinGain) + ";\n" +
                "const float TONE_MAX_GAIN = " + f(CameraLocalTone.MaxGain) + ";\n" +
                "const float TONE_BAND_SCALE = " + f(CameraLocalTone.BandAmountScale) + ";\n" +
                ToneDownHelpers() +
                CameraPreviewDither.GlslHelpers +
                "float toneLuma(vec3 c) {\n" +
                "    return dot(max(c, vec3(0.0)), vec3(0.2126, 0.7152, 0.0722));\n" +
                "}\n" +
                "float toneKnee(float distance, float width) {\n" +
                "    return width * (1.0 - exp(-max(distance, 0.0) / width));\n" +
                "}\n" +
                "float toneBand(float band, float amount, float sigma) {\n" +
                "    float magnitude = max(-band, 0.0);\n" +
                "    return amount * magnitude * magnitude / (magnitude + sigma);\n" +
                "}\n" +
                "float toneJoint(sampler2D tex, vec2 size, float level) {\n" +
                "    vec2 pos = clamp(vTexCoord, 0.0, 1.0) * size - 0.5;\n" +
                "    vec2 cell = floor(pos);\n" +
                "    vec2 fr = pos - cell;\n" +
                "    vec2 i0 = max(cell, vec2(0.0));\n" +
                "    vec2 i1 = min(cell + 1.0, size - 1.0);\n" +
                "    float b00 = toneDecode(texture2D(tex, (i0 + 0.5) / size).rg);\n" +
                "    float b10 = toneDecode(texture2D(tex, (vec2(i1.x, i0.y) + 0.5) / size).rg);\n" +
                "    float b01 = toneDecode(texture2D(tex, (vec2(i0.x, i1.y) + 0.5) / size).rg);\n" +
                "    float b11 = toneDecode(texture2D(tex, (i1 + 0.5) / size).rg);\n" +
                "    float d00 = (b00 - level) / TONE_UP_RANGE;\n" +
                "    float d10 = (b10 - level) / TONE_UP_RANGE;\n" +
                "    float d01 = (b01 - level) / TONE_UP_RANGE;\n" +
                "    float d11 = (b11 - level) / TONE_UP_RANGE;\n" +
                "    float w00 = (1.0 - fr.x) * (1.0 - fr.y) * (exp(-0.5 * d00 * d00) + TONE_UP_FLOOR);\n" +
                "    float w10 = fr.x * (1.0 - fr.y) * (exp(-0.5 * d10 * d10) + TONE_UP_FLOOR);\n" +
                "    float w01 = (1.0 - fr.x) * fr.y * (exp(-0.5 * d01 * d01) + TONE_UP_FLOOR);\n" +
                "    float w11 = fr.x * fr.y * (exp(-0.5 * d11 * d11) + TONE_UP_FLOOR);\n" +
                "    float sum = w00 + w10 + w01 + w11;\n" +
                "    return sum > 1.0e-8 ? (b00 * w00 + b10 * w10 + b01 * w01 + b11 * w11) / sum : level;\n" +
                "}\n" +
                "void main() {\n" +
                "    float ditherOffset = (previewDither(gl_FragCoord.xy) - 0.5) / 255.0;\n" +
                "    vec3 color = texture2D(uToneColor, vTexCoord).rgb;\n" +
                "    float highlights = clamp(uHighlights, -1.0, 1.0);\n" +
                "    float shadows = clamp(uShadows, -1.0, 1.0);\n" +
                "    float luminance = toneLuma(color);\n" +
                "    if (luminance <= 0.0) {\n" +
                "        gl_FragColor = vec4(clamp(color + vec3(ditherOffset), 0.0, 1.0), 1.0);\n" +
                "        return;\n" +
                "    }\n" +
                "    float level = log2(TONE_FLARE + luminance);\n" +
                "    float base1 = toneJoint(uToneB1, uToneB1Size, level);\n" +
                "    float base2 = toneJoint(uToneB2, uToneB2Size, level);\n" +
                "    float base3 = toneJoint(uToneB3, uToneB3Size, level);\n" +
                "    vec3 stats = texture2D(uToneStats, vec2(0.5)).rgb;\n" +
                "    float low = stats.r * TONE_RANGE + TONE_MIN;\n" +
                "    float high = stats.g * TONE_RANGE + TONE_MIN;\n" +
                "    float shift = (high > low && high > -11.0) ? min(high - TONE_REF_HIGH, 0.0) : 0.0;\n" +
                "    float highlightKnee = " + f(CameraLocalTone.HighlightKnee) + " + shift;\n" +
                "    float shadowKnee = " + f(CameraLocalTone.ShadowKnee) + " + shift;\n" +
                "    float blackLevel = (high > low && high > -11.0) ? clamp(low, TONE_BLACK_LEVEL, TONE_BLACK_FLOOR) : TONE_BLACK_LEVEL;\n" +
                "    float fillLow = " + f(CameraLocalTone.FillGateLow) + " + shift;\n" +
                "    float fillHigh = " + f(CameraLocalTone.FillGateHigh) + " + shift;\n" +
                "    float blackGate = smoothstep(blackLevel, blackLevel + " + f(CameraLocalTone.BlackFade) + ", level);\n" +
                "    float shadowGate = shadows > 0.0 ? blackGate : 1.0;\n" +
                "    float fillGate = smoothstep(fillLow, fillHigh, level);\n" +
                "    float local = toneBand(base1 - base2, shadows * fillGate * TONE_BAND_SCALE, " + f(CameraLocalTone.BandSigma1) + ")\n" +
                "        + toneBand(base2 - base3, shadows * fillGate * TONE_BAND_SCALE, " + f(CameraLocalTone.BandSigma2) + ");\n" +
                "    float tonal = " + f(CameraLocalTone.HighlightScale) + " * highlights * toneKnee(level - highlightKnee, " + f(CameraLocalTone.HighlightWidth) + ")\n" +
                "        + " + f(CameraLocalTone.ShadowScale) + " * shadows * shadowGate * toneKnee(shadowKnee - level, " + f(CameraLocalTone.ShadowWidth) + ");\n" +
                "    float adjusted = exp2(level + tonal + local) - TONE_FLARE;\n" +
                "    float gain = clamp(adjusted / luminance, TONE_MIN_GAIN, TONE_MAX_GAIN);\n" +
                "    gl_FragColor = vec4(clamp(color * gain + vec3(ditherOffset), 0.0, 1.0), 1.0);\n" +
                "}\n";
        }

        private static string BuildToneDisplayFragmentSource()
        {
            return
                "precision highp float;\n" +
                "varying vec2 vTexCoord;\n" +
                "uniform sampler2D uToneInput;\n" +
                "uniform vec2 uTexelSize;\n" +
                "uniform float uFlash;\n" +
                "uniform float uSharpness;\n" +
                "uniform float uHdf;\n" +
                "uniform float uHalation;\n" +
                "uniform float uGrain;\n" +
                "uniform float uTime;\n" +
                "float hash12(vec2 p) {\n" +
                "    vec3 p3 = fract(vec3(p.xyx) * 0.1031);\n" +
                "    p3 += dot(p3, p3.yzx + 33.33);\n" +
                "    return fract((p3.x + p3.y) * p3.z);\n" +
                "}\n" +
                CameraPreviewDither.GlslHelpers +
                "vec3 applyDirectFlash(vec3 c, vec2 uv) {\n" +
                "    if (uFlash <= 0.0005) {\n" +
                "        return c;\n" +
                "    }\n" +
                "    float aspect = uTexelSize.y / max(uTexelSize.x, 0.000001);\n" +
                "    vec2 p = vec2((uv.x - 0.5) * aspect, uv.y - 0.5);\n" +
                "    float cornerNorm = sqrt(0.25 * aspect * aspect + 0.25);\n" +
                "    float radiusSq = clamp(dot(p, p) / (cornerNorm * cornerNorm), 0.0, 1.0);\n" +
                "    float edge = 1.0 - radiusSq;\n" +
                "    float falloff = edge * edge;\n" +
                "    float boost = uFlash * " + GlslFloat(CameraDisplayOperators.FlashMaxBoost) + " * falloff;\n" +
                "    vec3 headroom = clamp(vec3(1.0) - c, 0.0, 1.0);\n" +
                "    return c + vec3(boost) * headroom;\n" +
                "}\n" +
                "vec3 toneInput(vec2 uv) { return texture2D(uToneInput, clamp(uv, 0.0, 1.0)).rgb; }\n" +
                "void main() {\n" +
                "    float ditherOffset = (previewDither(gl_FragCoord.xy) - 0.5) / 255.0;\n" +
                "    vec3 color = toneInput(vTexCoord);\n" +
                "    color = applyDirectFlash(color, vTexCoord);\n" +
                "    if (abs(uSharpness) > 0.0005) {\n" +
                "        vec2 sd = uTexelSize * " + GlslFloat(CameraDisplayOperators.SrgbSharpnessTapScale) + ";\n" +
                "        vec2 uvE = clamp(vTexCoord + vec2(sd.x, 0.0), 0.0, 1.0);\n" +
                "        vec2 uvW = clamp(vTexCoord - vec2(sd.x, 0.0), 0.0, 1.0);\n" +
                "        vec2 uvS = clamp(vTexCoord + vec2(0.0, sd.y), 0.0, 1.0);\n" +
                "        vec2 uvN = clamp(vTexCoord - vec2(0.0, sd.y), 0.0, 1.0);\n" +
                "        vec3 cE = applyDirectFlash(toneInput(uvE), uvE);\n" +
                "        vec3 cW = applyDirectFlash(toneInput(uvW), uvW);\n" +
                "        vec3 cS = applyDirectFlash(toneInput(uvS), uvS);\n" +
                "        vec3 cN = applyDirectFlash(toneInput(uvN), uvN);\n" +
                "        vec3 blurred = (cE + cW + cS + cN) * 0.25;\n" +
                "        color = clamp(color + uSharpness * " + GlslFloat(CameraDisplayOperators.SrgbSharpnessGain) + " * (color - blurred), 0.0, 1.0);\n" +
                "    }\n" +
                "    if (uHdf > 0.005 || uHalation > 0.005) {\n" +
                "        vec2 d = uTexelSize * 8.0;\n" +
                "        vec3 blur = toneInput(clamp(vTexCoord + vec2(d.x, 0.0), 0.0, 1.0))\n" +
                "            + toneInput(clamp(vTexCoord - vec2(d.x, 0.0), 0.0, 1.0))\n" +
                "            + toneInput(clamp(vTexCoord + vec2(0.0, d.y), 0.0, 1.0))\n" +
                "            + toneInput(clamp(vTexCoord - vec2(0.0, d.y), 0.0, 1.0));\n" +
                "        blur *= 0.25;\n" +
                "        float blLum = dot(blur, vec3(0.2126, 0.7152, 0.0722));\n" +
                "        float mask = clamp((blLum - 0.62) / 0.38, 0.0, 1.0);\n" +
                "        mask *= mask;\n" +
                "        vec3 glow = blur * mask;\n" +
                "        if (uHdf > 0.005) {\n" +
                "            color = 1.0 - (1.0 - color) * (1.0 - clamp(glow * (uHdf * 0.55), 0.0, 0.9));\n" +
                "        }\n" +
                "        if (uHalation > 0.005) {\n" +
                "            float hAmt = uHalation * 0.65;\n" +
                "            color.r = clamp(color.r + glow.r * hAmt, 0.0, 1.0);\n" +
                "            color.g = clamp(color.g + glow.r * hAmt * 0.16, 0.0, 1.0);\n" +
                "        }\n" +
                "    }\n" +
                "    if (uGrain > 0.005) {\n" +
                "        float n = (hash12(gl_FragCoord.xy + vec2(uTime * 137.0, uTime * 291.0)) - 0.5) * (uGrain * 0.075);\n" +
                "        color = clamp(color + vec3(n), 0.0, 1.0);\n" +
                "    }\n" +
                "    gl_FragColor = vec4(clamp(color + vec3(ditherOffset), 0.0, 1.0), 1.0);\n" +
                "}\n";
        }

        private void DrawToneCubePass(int destFbo, int width, int height, GpuShaderParams p)
        {
            GLES20.GlBindFramebuffer(GLES20.GlFramebuffer, destFbo);
            GLES20.GlViewport(0, 0, width, height);
            GLES20.GlClearColor(0f, 0f, 0f, 1f);
            GLES20.GlClear(GLES20.GlColorBufferBit);
            GLES20.GlUseProgram(_toneCubeProgram);
            GLES20.GlActiveTexture(GLES20.GlTexture0);
            GLES20.GlBindTexture(GLES11Ext.GlTextureExternalOes, _cameraTexId);
            GLES20.GlUniform1i(_toneCubeCamLoc, 0);
            GLES20.GlActiveTexture(GLES20.GlTexture1);
            GLES20.GlBindTexture(GLES20.GlTexture2d, _lutTexId);
            GLES20.GlUniform1i(_toneCubeLutLoc, 1);
            GLES20.GlUniformMatrix4fv(_toneCubeStLoc, 1, false, _stMatrix, 0);
            GLES20.GlUniform2f(_toneCubeTexelLoc, 1f / Math.Max(1, width), 1f / Math.Max(1, height));
            GLES20.GlUniform4f(_toneCubeLutDimLoc, p.LutSize, p.LutCols, Math.Max(1, p.AtlasW), Math.Max(1, p.AtlasH));
            DrawSoftLightQuad(_toneCubePosLoc, _toneCubeCoordLoc);
            GLES20.GlActiveTexture(GLES20.GlTexture0);
        }

        private void DrawToneDownPass(GlRenderTarget target, int sourceTexture, int sourceW, int sourceH, float fromColor)
        {
            GLES20.GlBindFramebuffer(GLES20.GlFramebuffer, target.Framebuffer);
            GLES20.GlViewport(0, 0, target.Width, target.Height);
            GLES20.GlClearColor(0f, 0f, 0f, 1f);
            GLES20.GlClear(GLES20.GlColorBufferBit);
            GLES20.GlUseProgram(_toneDownProgram);
            GLES20.GlActiveTexture(GLES20.GlTexture0);
            GLES20.GlBindTexture(GLES20.GlTexture2d, sourceTexture);
            GLES20.GlUniform1i(_toneDownSourceLoc, 0);
            GLES20.GlUniform2f(_toneDownSourceTexelLoc, 1f / Math.Max(1, sourceW), 1f / Math.Max(1, sourceH));
            GLES20.GlUniform1f(_toneDownFromColorLoc, fromColor);
            DrawSoftLightQuad(_toneDownPosLoc, _toneDownCoordLoc);
        }

        private void DrawToneStatsPass(GlRenderTarget statsTarget, int b3Texture)
        {
            GLES20.GlBindFramebuffer(GLES20.GlFramebuffer, statsTarget.Framebuffer);
            GLES20.GlViewport(0, 0, 1, 1);
            GLES20.GlClearColor(0f, 0f, 0f, 1f);
            GLES20.GlClear(GLES20.GlColorBufferBit);
            GLES20.GlUseProgram(_toneStatsProgram);
            GLES20.GlActiveTexture(GLES20.GlTexture0);
            GLES20.GlBindTexture(GLES20.GlTexture2d, b3Texture);
            GLES20.GlUniform1i(_toneStatsSourceLoc, 0);
            DrawSoftLightQuad(_toneStatsPosLoc, _toneStatsCoordLoc);
        }

        private void DrawToneApplyPass(
            int destFbo, int width, int height, GpuShaderParams p,
            int colorTexture, GlRenderTarget b1, GlRenderTarget b2, GlRenderTarget b3, int statsTexture)
        {
            GLES20.GlBindFramebuffer(GLES20.GlFramebuffer, destFbo);
            GLES20.GlViewport(0, 0, width, height);
            GLES20.GlClearColor(0f, 0f, 0f, 1f);
            GLES20.GlClear(GLES20.GlColorBufferBit);
            GLES20.GlUseProgram(_toneApplyProgram);
            GLES20.GlActiveTexture(GLES20.GlTexture0);
            GLES20.GlBindTexture(GLES20.GlTexture2d, colorTexture);
            GLES20.GlUniform1i(_toneApplyColorLoc, 0);
            GLES20.GlActiveTexture(GLES20.GlTexture1);
            GLES20.GlBindTexture(GLES20.GlTexture2d, b1.Texture);
            GLES20.GlUniform1i(_toneApplyB1Loc, 1);
            GLES20.GlActiveTexture(GLES20.GlTexture2);
            GLES20.GlBindTexture(GLES20.GlTexture2d, b2.Texture);
            GLES20.GlUniform1i(_toneApplyB2Loc, 2);
            GLES20.GlActiveTexture(GLES20.GlTexture3);
            GLES20.GlBindTexture(GLES20.GlTexture2d, b3.Texture);
            GLES20.GlUniform1i(_toneApplyB3Loc, 3);
            GLES20.GlActiveTexture(GLES20.GlTexture4);
            GLES20.GlBindTexture(GLES20.GlTexture2d, statsTexture);
            GLES20.GlUniform1i(_toneApplyStatsLoc, 4);
            GLES20.GlUniform2f(_toneApplyB1SizeLoc, b1.Width, b1.Height);
            GLES20.GlUniform2f(_toneApplyB2SizeLoc, b2.Width, b2.Height);
            GLES20.GlUniform2f(_toneApplyB3SizeLoc, b3.Width, b3.Height);
            GLES20.GlUniform1f(_toneApplyHighlightsLoc, Math.Clamp(p.Highlights / 100f, -1f, 1f));
            GLES20.GlUniform1f(_toneApplyShadowsLoc, Math.Clamp(p.Shadows / 100f, -1f, 1f));
            DrawSoftLightQuad(_toneApplyPosLoc, _toneApplyCoordLoc);
            GLES20.GlActiveTexture(GLES20.GlTexture0);
        }

        private void DrawToneDisplayPass(int destFbo, int width, int height, GpuShaderParams p, int inputTexture)
        {
            GLES20.GlBindFramebuffer(GLES20.GlFramebuffer, destFbo);
            GLES20.GlViewport(0, 0, width, height);
            GLES20.GlClearColor(0f, 0f, 0f, 1f);
            GLES20.GlClear(GLES20.GlColorBufferBit);
            GLES20.GlUseProgram(_toneDisplayProgram);
            GLES20.GlActiveTexture(GLES20.GlTexture0);
            GLES20.GlBindTexture(GLES20.GlTexture2d, inputTexture);
            GLES20.GlUniform1i(_toneDisplayInputLoc, 0);
            GLES20.GlUniform2f(_toneDisplayTexelLoc, 1f / Math.Max(1, width), 1f / Math.Max(1, height));
            GLES20.GlUniform1f(_toneDisplayFlashLoc, p.Optical.Flash);
            GLES20.GlUniform1f(_toneDisplaySharpnessLoc, p.Optical.SrgbSharpness);
            GLES20.GlUniform1f(_toneDisplayHdfLoc, p.Optical.HighlightDiffusion);
            GLES20.GlUniform1f(_toneDisplayHalationLoc, p.Optical.Halation);
            GLES20.GlUniform1f(_toneDisplayGrainLoc, p.Optical.GrainAmount);
            GLES20.GlUniform1f(_toneDisplayTimeLoc, (float)((DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() % 10000L) * 0.001));
            DrawSoftLightQuad(_toneDisplayPosLoc, _toneDisplayCoordLoc);
            GLES20.GlActiveTexture(GLES20.GlTexture0);
        }

        // Renders the Local Laplacian H/S stage into targetFbo. Returns false when
        // H/S is inactive or no parity-preserving path is available, so the caller
        // uses the plain single pass (which then matches the neutral bake).
        private (
            GlRenderTarget Color, GlRenderTarget Adjusted,
            GlRenderTarget B1, GlRenderTarget B2, GlRenderTarget B3, GlRenderTarget Stats) ToneTargets(bool video) =>
            video
                ? (_videoToneColorTarget, _videoToneAdjustedTarget, _videoToneB1Target, _videoToneB2Target, _videoToneB3Target, _videoToneStatsTarget)
                : (_toneColorTarget, _toneAdjustedTarget, _toneB1Target, _toneB2Target, _toneB3Target, _toneStatsTarget);

        private bool RenderToneAwarePass(int width, int height, GpuShaderParams p, int targetFbo, bool video)
        {
            // The engine LUT (Fotufilm/Spektrafilm) carries no spatial Local Laplacian stage.
            if (p.EngineLutMode) return false;
            if (!CameraLocalTone.IsActive(p.Highlights, p.Shadows))
            {
                return false;
            }

            while (GLES20.GlGetError() != GLES20.GlNoError) { }

            if (!_toneUnavailable && TryRenderToneGpu(width, height, p, targetFbo, video))
            {
                return true;
            }

            while (GLES20.GlGetError() != GLES20.GlNoError) { }
            if (TryRenderToneCpuFallback(width, height, p, targetFbo, video))
            {
                return true;
            }

            Log.Warn(LogTag, "Local tone unavailable; falling back to the single pass");
            while (GLES20.GlGetError() != GLES20.GlNoError) { }
            return false;
        }

        private bool TryRenderToneGpu(int width, int height, GpuShaderParams p, int targetFbo, bool video)
        {
            if (_toneCubeProgram == 0 || _toneDownProgram == 0 || _toneStatsProgram == 0 ||
                _toneApplyProgram == 0 || _toneDisplayProgram == 0)
            {
                return false;
            }

            var (colorTarget, adjustedTarget, b1Target, b2Target, b3Target, statsTarget) = ToneTargets(video);
            var (b1W, b1H) = CameraLocalTone.LevelSize(width, height, 0);
            var (b2W, b2H) = CameraLocalTone.LevelSize(width, height, 1);
            var (b3W, b3H) = CameraLocalTone.LevelSize(width, height, 2);
            if (!colorTarget.Ensure(width, height) ||
                !adjustedTarget.Ensure(width, height) ||
                !b1Target.Ensure(b1W, b1H) ||
                !b2Target.Ensure(b2W, b2H) ||
                !b3Target.Ensure(b3W, b3H) ||
                !statsTarget.Ensure(1, 1))
            {
                _toneUnavailable = true;
                ReleaseToneTargets();
                return false;
            }

            DrawToneCubePass(colorTarget.Framebuffer, width, height, p);
            DrawToneDownPass(b1Target, colorTarget.Texture, width, height, 1f);
            DrawToneDownPass(b2Target, b1Target.Texture, b1W, b1H, 0f);
            DrawToneDownPass(b3Target, b2Target.Texture, b2W, b2H, 0f);
            DrawToneStatsPass(statsTarget, b3Target.Texture);
            DrawToneApplyPass(adjustedTarget.Framebuffer, width, height, p,
                colorTarget.Texture, b1Target, b2Target, b3Target, statsTarget.Texture);
            DrawToneDisplayPass(targetFbo, width, height, p, adjustedTarget.Texture);

            if (GLES20.GlGetError() != GLES20.GlNoError)
            {
                Log.Warn(LogTag, "Local tone GL pass failed; switching to the CPU tone fallback");
                _toneUnavailable = true;
                ReleaseToneTargets();
                return false;
            }
            return true;
        }

        // Parity-preserving fallback: the cube pass is read back and the same
        // CameraLocalTone operator used by the capture path runs on the CPU, then
        // the adjusted frame is re-uploaded and the display pass continues.
        private bool TryRenderToneCpuFallback(int width, int height, GpuShaderParams p, int targetFbo, bool video)
        {
            if (_toneCubeProgram == 0 || _toneDisplayProgram == 0)
            {
                return false;
            }
            var (colorTarget, adjustedTarget, _, _, _, _) = ToneTargets(video);
            if (!colorTarget.Ensure(width, height) || !adjustedTarget.Ensure(width, height))
            {
                return false;
            }

            DrawToneCubePass(colorTarget.Framebuffer, width, height, p);
            int needed = width * height * 4;
            if (_toneReadbackRgba == null || _toneReadbackRgba.Length != needed)
            {
                _toneReadbackRgba = new byte[needed];
            }
            if (_toneCpuRgb == null || _toneCpuRgb.Length != width * height * 3)
            {
                _toneCpuRgb = new float[width * height * 3];
            }

            GLES20.GlBindFramebuffer(GLES20.GlFramebuffer, colorTarget.Framebuffer);
            using (var bb = ByteBuffer.Wrap(_toneReadbackRgba))
            {
                bb.Position(0);
                GLES20.GlReadPixels(0, 0, width, height, GLES20.GlRgba, GLES20.GlUnsignedByte, bb);
            }
            byte[] rgba = _toneReadbackRgba;
            float[] rgb = _toneCpuRgb;
            for (int i = 0; i < width * height; i++)
            {
                int s = i * 4, d = i * 3;
                rgb[d] = rgba[s] * (1f / 255f);
                rgb[d + 1] = rgba[s + 1] * (1f / 255f);
                rgb[d + 2] = rgba[s + 2] * (1f / 255f);
            }

            CameraLocalTone.ApplyToRgb(rgb, width, height, p.Highlights, p.Shadows);

            for (int i = 0; i < width * height; i++)
            {
                int s = i * 4, d = i * 3;
                rgba[s] = (byte)Math.Clamp((int)(Math.Clamp(rgb[d], 0f, 1f) * 255f + 0.5f), 0, 255);
                rgba[s + 1] = (byte)Math.Clamp((int)(Math.Clamp(rgb[d + 1], 0f, 1f) * 255f + 0.5f), 0, 255);
                rgba[s + 2] = (byte)Math.Clamp((int)(Math.Clamp(rgb[d + 2], 0f, 1f) * 255f + 0.5f), 0, 255);
                rgba[s + 3] = 255;
            }

            GLES20.GlBindTexture(GLES20.GlTexture2d, adjustedTarget.Texture);
            using (var bb = ByteBuffer.Wrap(rgba))
            {
                bb.Position(0);
                GLES20.GlTexSubImage2D(GLES20.GlTexture2d, 0, 0, 0, width, height,
                    GLES20.GlRgba, GLES20.GlUnsignedByte, bb);
            }
            GLES20.GlBindTexture(GLES20.GlTexture2d, 0);

            DrawToneDisplayPass(targetFbo, width, height, p, adjustedTarget.Texture);
            if (GLES20.GlGetError() != GLES20.GlNoError)
            {
                return false;
            }
            return true;
        }

        private void ReleaseToneTargets()
        {
            _toneColorTarget.Release();
            _toneAdjustedTarget.Release();
            _toneB1Target.Release();
            _toneB2Target.Release();
            _toneB3Target.Release();
            _toneStatsTarget.Release();
            _videoToneColorTarget.Release();
            _videoToneAdjustedTarget.Release();
            _videoToneB1Target.Release();
            _videoToneB2Target.Release();
            _videoToneB3Target.Release();
            _videoToneStatsTarget.Release();
        }

        private void ForgetToneTargets()
        {
            _toneColorTarget.Forget();
            _toneAdjustedTarget.Forget();
            _toneB1Target.Forget();
            _toneB2Target.Forget();
            _toneB3Target.Forget();
            _toneStatsTarget.Forget();
            _videoToneColorTarget.Forget();
            _videoToneAdjustedTarget.Forget();
            _videoToneB1Target.Forget();
            _videoToneB2Target.Forget();
            _videoToneB3Target.Forget();
            _videoToneStatsTarget.Forget();
        }
    }
}
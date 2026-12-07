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
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 * GNU General Public License for more details.
 *
 * You should have received a copy of the GNU General Public License
 * along with this program.  If not, see <https://www.gnu.org/licenses/>.
 */

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using Fujify.Models;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// S40 follow-up: the spot coordinate contract and the single-source
    /// retouch preview, driven through the editor's real functions.
    ///
    /// Frames used by this file:
    /// - source: the RAW's own orientation, width W over height H.
    /// - plane: the displayed orientation after quarter turns and mirror,
    ///   before crop; stored spot points are normalized in this frame.
    /// - canvas: the plane after the edit's crop, what the pointer and the
    ///   preview canvas measure; ROI coordinates are in canvas pixels.
    /// The oracle below is a straight port of the vendored geometry
    /// (greycard-edit/src/geometry.rs, to_source/to_plane) on normalized
    /// coordinates; the mapper must write what it answers.
    /// </summary>
    [Collection("RenderEngineContract")]
    [Trait("Category", "Fast")]
    public class SpotViewContractTests
    {
        private readonly ITestOutputHelper _output;

        public SpotViewContractTests(ITestOutputHelper output) => _output = output;

        // ---- geometry cases ------------------------------------------------

        private static IEnumerable<(string Name, Action<RawEditParameters> Apply, float SourceAspect)> Cases()
        {
            yield return ("landscape/plain", _ => { }, 1.5f);
            yield return ("landscape/crop", e => SetCrop(e, 0.1f, 0.1f, 0.7f, 0.6f), 1.5f);
            yield return ("landscape/steps1", e => e.Rotation90Steps = 1, 1.5f);
            yield return ("landscape/flipH", e => e.FlipHorizontal = true, 1.5f);
            yield return ("landscape/flipV", e => e.FlipVertical = true, 1.5f);
            yield return ("landscape/straighten5", e => e.StraightenAngleDeg = 5f, 1.5f);
            yield return ("landscape/keystone", e =>
            {
                e.PerspectiveVertical = 20f;
                e.PerspectiveHorizontal = -10f;
            }, 1.5f);
            yield return ("portrait/plain", _ => { }, 0.75f);
            yield return ("portrait/steps1", e => e.Rotation90Steps = 1, 0.75f);
            yield return ("portrait/crop+turn", e =>
            {
                e.Rotation90Steps = 3;
                e.StraightenAngleDeg = -7f;
                SetCrop(e, 0.05f, 0.15f, 0.8f, 0.7f);
            }, 0.75f);
        }

        private static void SetCrop(RawEditParameters e, float l, float t, float w, float h)
        {
            e.CropLeft = l;
            e.CropTop = t;
            e.CropWidth = w;
            e.CropHeight = h;
        }

        // ---- the oracle ----------------------------------------------------

        /// <summary>The canvas the contract names: the engine frame, in
        /// pixels. The native cases check that the engine's own output
        /// carries the patch at a frame point this contract predicts.</summary>
        public static (int Width, int Height) OracleCanvas(RawEditParameters e, int sourceW, int sourceH) =>
            SpotCoordinateMapper.CanvasSize(e, sourceW, sourceH);

        /// <summary>Plane normalized (x over plane width, y over height) to
        /// source normalized, the vendored Geometry::to_source in normalized
        /// coordinates. `sourceAspect` is the source's width over height.</summary>
        public static (float X, float Y) PlaneToSourceNorm(
            RawEditParameters e, float u, float v, float sourceAspect)
        {
            float aspect = float.IsFinite(sourceAspect) && sourceAspect > 0.01f
                ? Math.Clamp(sourceAspect, 0.01f, 100f)
                : 1.5f;
            int steps = ((e.Rotation90Steps % 4) + 4) % 4;
            int turns = (4 - steps) % 4;
            bool flip = e.FlipHorizontal;
            if (e.FlipVertical)
            {
                flip = !flip;
                turns = (turns + 2) % 4;
            }
            double w = aspect, h = 1.0;
            double pw = turns % 2 == 1 ? h : w;
            double ph = turns % 2 == 1 ? w : h;
            double angle = -Math.Clamp(e.StraightenAngleDeg, -45f, 45f) * Math.PI / 180.0;
            double cs = Math.Cos(angle), sn = Math.Sin(angle);
            double[,] r = { { cs, -sn }, { sn, cs } };
            double[,] q = turns switch
            {
                1 => new double[,] { { 0, -1 }, { 1, 0 } },
                2 => new double[,] { { -1, 0 }, { 0, -1 } },
                3 => new double[,] { { 0, 1 }, { -1, 0 } },
                _ => new double[,] { { 1, 0 }, { 0, 1 } },
            };
            double[,] m = new double[2, 2];
            for (int i = 0; i < 2; i++)
            {
                for (int j = 0; j < 2; j++)
                {
                    m[i, j] = q[i, 0] * r[0, j] + q[i, 1] * r[1, j];
                }
            }
            if (flip)
            {
                m[0, 0] = -m[0, 0];
                m[0, 1] = -m[0, 1];
            }
            float planeAspect = steps % 2 == 1 ? 1f / aspect : aspect;
            (float vertical, float horizontal) = GreyCardEditMapper.PerspectiveTilt(
                e.PerspectiveVertical, e.PerspectiveHorizontal, planeAspect);
            double kv = Math.Tan(Math.Clamp(vertical, -40f, 40f) * Math.PI / 180.0);
            double kh = Math.Tan(Math.Clamp(horizontal, -40f, 40f) * Math.PI / 180.0);
            double k0 = kh / (pw / 2.0);
            double k1 = -kv / (ph / 2.0);
            double dx = u * pw - pw / 2.0;
            double dy = v * ph - ph / 2.0;
            double d = Math.Max(1.0 + k0 * dx + k1 * dy, 1e-4);
            dx /= d;
            dy /= d;
            double sx = w / 2.0 + m[0, 0] * dx + m[0, 1] * dy;
            double sy = h / 2.0 + m[1, 0] * dx + m[1, 1] * dy;
            return ((float)(sx / w), (float)(sy / h));
        }

        /// <summary>Source normalized to plane normalized, the vendored
        /// Geometry::to_plane in normalized coordinates.</summary>
        public static (float U, float V) SourceToPlaneNorm(
            RawEditParameters e, float sx, float sy, float sourceAspect)
        {
            float aspect = float.IsFinite(sourceAspect) && sourceAspect > 0.01f
                ? Math.Clamp(sourceAspect, 0.01f, 100f)
                : 1.5f;
            int steps = ((e.Rotation90Steps % 4) + 4) % 4;
            int turns = (4 - steps) % 4;
            bool flip = e.FlipHorizontal;
            if (e.FlipVertical)
            {
                flip = !flip;
                turns = (turns + 2) % 4;
            }
            double w = aspect, h = 1.0;
            double pw = turns % 2 == 1 ? h : w;
            double ph = turns % 2 == 1 ? w : h;
            double angle = -Math.Clamp(e.StraightenAngleDeg, -45f, 45f) * Math.PI / 180.0;
            double cs = Math.Cos(angle), sn = Math.Sin(angle);
            double[,] r = { { cs, -sn }, { sn, cs } };
            double[,] q = turns switch
            {
                1 => new double[,] { { 0, -1 }, { 1, 0 } },
                2 => new double[,] { { -1, 0 }, { 0, -1 } },
                3 => new double[,] { { 0, 1 }, { -1, 0 } },
                _ => new double[,] { { 1, 0 }, { 0, 1 } },
            };
            double[,] m = new double[2, 2];
            for (int i = 0; i < 2; i++)
            {
                for (int j = 0; j < 2; j++)
                {
                    m[i, j] = q[i, 0] * r[0, j] + q[i, 1] * r[1, j];
                }
            }
            if (flip)
            {
                m[0, 0] = -m[0, 0];
                m[0, 1] = -m[0, 1];
            }
            float planeAspect = steps % 2 == 1 ? 1f / aspect : aspect;
            (float vertical, float horizontal) = GreyCardEditMapper.PerspectiveTilt(
                e.PerspectiveVertical, e.PerspectiveHorizontal, planeAspect);
            double kv = Math.Tan(Math.Clamp(vertical, -40f, 40f) * Math.PI / 180.0);
            double kh = Math.Tan(Math.Clamp(horizontal, -40f, 40f) * Math.PI / 180.0);
            double k0 = kh / (pw / 2.0);
            double k1 = -kv / (ph / 2.0);
            double dx = sx * w - w / 2.0;
            double dy = sy * h - h / 2.0;
            // The matrix is orthogonal; its transpose inverts it.
            double ux = m[0, 0] * dx + m[1, 0] * dy;
            double uy = m[0, 1] * dx + m[1, 1] * dy;
            double d = Math.Max(1.0 - k0 * ux - k1 * uy, 1e-4);
            double px = pw / 2.0 + ux / d;
            double py = ph / 2.0 + uy / d;
            return ((float)(px / pw), (float)(py / ph));
        }

        private static void PumpUi()
        {
            try { Dispatcher.UIThread.RunJobs(); } catch { }
            try { Dispatcher.UIThread.RunJobs(); } catch { }
        }

        private static async Task InvokeRenderActiveAsync(PhotoEditorViewModel vm, bool useFullRes)
        {
            MethodInfo method = typeof(PhotoEditorViewModel).GetMethod(
                "RenderActivePreviewAsync", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new MissingMethodException("RenderActivePreviewAsync");
            long gen = CurrentGeneration(vm);
            var task = (Task)method.Invoke(vm, new object?[] { gen, useFullRes, false })!;
            await task;
            PumpUi();
        }

        private static async Task InvokeRenderRegionAsync(
            PhotoEditorViewModel vm, long gen, int x, int y, int w, int h)
        {
            MethodInfo method = typeof(PhotoEditorViewModel).GetMethod(
                "RenderRegionPreviewAsync", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new MissingMethodException("RenderRegionPreviewAsync");
            _ = gen;
            long current = CurrentGeneration(vm);
            var task = (Task)method.Invoke(vm, new object?[] { current, x, y, w, h, false })!;
            await task;
            PumpUi();
        }

        private static long CurrentGeneration(PhotoEditorViewModel vm)
        {
            FieldInfo field = typeof(PhotoEditorViewModel).GetField(
                "_renderGeneration", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new MissingFieldException("_renderGeneration");
            return (long)field.GetValue(vm)!;
        }

        private static bool CanUseGpu(PhotoEditorViewModel vm, RawEditParameters snapshot)
        {
            MethodInfo method = typeof(PhotoEditorViewModel).GetMethod(
                "CanUseGpuInteractivePreview",
                BindingFlags.Instance | BindingFlags.NonPublic,
                binder: null,
                types: new[]
                {
                    typeof(RawEditParameters),
                    typeof(DecodedLinearRaw).MakeByRefType(),
                    typeof(bool).MakeByRefType(),
                    typeof(bool).MakeByRefType()
                },
                modifiers: null)
                ?? throw new MissingMethodException("CanUseGpuInteractivePreview");
            object?[] args = { snapshot, null, false, false };
            return (bool)method.Invoke(vm, args)!;
        }

        // ---- failing gates: measured, then fixed ---------------------------

        [Theory]
        [MemberData(nameof(PointerCases))]
        public void PointerAtKnownScreen_StoresThePlaneCoordinate(
            string name, Action<RawEditParameters> apply, float sourceAspect, double scale, double panX, double panY)
        {
            _ = sourceAspect;
            const int sourceW = 300, sourceH = 200;
            PhotoEditorViewModel vm = CreateVm(out _, out _, sourceW, sourceH);
            RawEditParameters edit = vm.SelectedPhoto!.EditParameters;
            edit.CropWidth = 1f;
            edit.CropHeight = 1f;
            apply(edit);
            (int refW, int refH) = OracleCanvas(edit, sourceW, sourceH);
            SetField(vm, "_referencePixelWidth", refW);
            SetField(vm, "_referencePixelHeight", refH);
            var (sx, sy) = (500.0, 400.0);
            double ix = (sx - panX) / scale, iy = (sy - panY) / scale;
            float dx = (float)Math.Clamp(ix / refW, 0.0, 1.0);
            float dy = (float)Math.Clamp(iy / refH, 0.0, 1.0);
            (float ux, float uy) = vm.DisplayedNormalizedToUncropped(dx, dy);
            SpotAdjustment spot = vm.StartSpotAtNormalized(ux, uy);
            bool tilted = MathF.Abs(edit.StraightenAngleDeg) > 0.05f ||
                MathF.Abs(edit.PerspectiveVertical) > 0.05f ||
                MathF.Abs(edit.PerspectiveHorizontal) > 0.05f;
            (float backDx, float backDy) = vm.UncroppedToDisplayedNormalized(
                spot.Points[0].X, spot.Points[0].Y);
            _output.WriteLine(
                "{0}: screen {1},{2} scale {3:F2} ref {4}x{5} stored ({6:F5},{7:F5}) round trip ({8:F5},{9:F5})",
                name, sx, sy, scale, refW, refH, spot.Points[0].X, spot.Points[0].Y, backDx, backDy);
            if (!tilted)
            {
                float cw = edit.HasCrop ? MathF.Max(0.01f, edit.CropWidth) : 1f;
                float ch = edit.HasCrop ? MathF.Max(0.01f, edit.CropHeight) : 1f;
                float cl = edit.HasCrop ? edit.CropLeft : 0f;
                float ct = edit.HasCrop ? edit.CropTop : 0f;
                Assert.InRange(spot.Points[0].X, cl + dx * cw - 1e-4f, cl + dx * cw + 1e-4f);
                Assert.InRange(spot.Points[0].Y, ct + dy * ch - 1e-4f, ct + dy * ch + 1e-4f);
            }
            // A tilted frame is the engine's fitted rectangle; the contract
            // is that screen -> plane -> screen is the identity there.
            Assert.InRange(backDx, dx - 1e-4f, dx + 1e-4f);
            Assert.InRange(backDy, dy - 1e-4f, dy + 1e-4f);
        }

        public static IEnumerable<object[]> PointerCases()
        {
            foreach ((string name, Action<RawEditParameters> apply, float aspect) in Cases())
            {
                yield return new object[] { name, apply, aspect, 1.0, 0.0, 0.0 };
                yield return new object[] { name, apply, aspect, 2.0, 37.0, -21.0 };
                yield return new object[] { name, apply, aspect, 4.0, -88.0, 46.0 };
            }
        }

        [Theory]
        [MemberData(nameof(MapperCases))]
        public void Mapper_WritesTheSourceFramePoint(
            string name, Action<RawEditParameters> apply, float sourceAspect)
        {
            var edit = new RawEditParameters();
            edit.CropWidth = 1f;
            edit.CropHeight = 1f;
            apply(edit);
            var spot = new SpotAdjustment
            {
                Mode = SpotMode.Clone,
                Size = 0.02f,
                Feather = 35f,
                Opacity = 100f,
                Points = [new MaskStrokePoint(0.7f, 0.3f)],
                SourceOffsetX = 0.15f,
                SourceOffsetY = -0.1f
            };
            edit.Spots.Add(spot);

            (float ox, float oy) = PlaneToSourceNorm(edit, 0.7f, 0.3f, sourceAspect);
            (float sx, float sy) = PlaneToSourceNorm(edit, 0.85f, 0.2f, sourceAspect);
            float expectedY = oy / sourceAspect;
            float expectedSourceX = sx - ox;
            float expectedSourceY = (sy - oy) / sourceAspect;

            using JsonDocument document = JsonDocument.Parse(
                GreyCardEditMapper.ToJson(edit, frameAspect: sourceAspect));
            JsonElement patch = document.RootElement.GetProperty("retouch").GetProperty("patches")[0];
            JsonElement points = patch.GetProperty("points");
            float gotX = (float)points[0][0].GetDouble();
            float gotY = (float)points[0][1].GetDouble();
            JsonElement source = patch.GetProperty("source");
            float gotSx = (float)source[0].GetDouble();
            float gotSy = (float)source[1].GetDouble();
            _output.WriteLine(
                "{0}: patch ({1:F5},{2:F5}) expected ({3:F5},{4:F5}); source ({5:F5},{6:F5}) expected ({7:F5},{8:F5})",
                name, gotX, gotY, ox, expectedY, gotSx, gotSy,
                expectedSourceX, expectedSourceY);
            Assert.InRange(gotX, ox - 1e-4f, ox + 1e-4f);
            Assert.InRange(gotY, expectedY - 1e-4f, expectedY + 1e-4f);
            Assert.InRange(gotSx, expectedSourceX - 1e-4f, expectedSourceX + 1e-4f);
            Assert.InRange(gotSy, expectedSourceY - 1e-4f, expectedSourceY + 1e-4f);
        }

        public static IEnumerable<object[]> MapperCases()
        {
            foreach ((string name, Action<RawEditParameters> apply, float aspect) in Cases())
            {
                yield return new object[] { name, apply, aspect };
            }
        }

        [Theory]
        [InlineData("plain", 0, 0f, 1.5f, 0f, 0f, 1f, 1f, 300, 200)]
        [InlineData("crop", 0, 0f, 1.5f, 0.1f, 0.2f, 0.7f, 0.5f, 210, 100)]
        [InlineData("steps1+crop", 1, 0f, 1.5f, 0.25f, 0.1f, 0.5f, 0.6f, 100, 180)]
        [InlineData("straighten5", 0, 5f, 1.5f, 0f, 0f, 1f, 1f, 266, 177)]
        public async Task RetouchFitPreview_RendersTheFullCanvasOnce(
            string name, int steps, float straighten, float aspect,
            float cl, float ct, float cw, float ch, int expectW, int expectH)
        {
            _ = aspect;
            PhotoEditorViewModel vm = CreateVm(out CountingSpotSeam seam, out _, 300, 200);
            RawEditParameters edit = vm.SelectedPhoto!.EditParameters;
            edit.Rotation90Steps = steps;
            edit.StraightenAngleDeg = straighten;
            edit.CropLeft = cl;
            edit.CropTop = ct;
            edit.CropWidth = cw;
            edit.CropHeight = ch;
            AddSpot(vm, 0.5f, 0.5f);

            await InvokeRenderActiveAsync(vm, useFullRes: false);

            RenderPreviewRequest request = seam.LastRequest;
            _output.WriteLine(
                "{0}: one request, target {1}x{2} roi {3} full {4}; reference {5}x{6}",
                name, request.TargetWidth, request.TargetHeight, request.HasRoi,
                request.UseFullResolution, vm.ReferencePixelWidth, vm.ReferencePixelHeight);
            Assert.Equal(1, seam.Count);
            Assert.False(request.HasRoi);
            Assert.True(request.UseFullResolution);
            Assert.Equal(expectW, request.TargetWidth);
            Assert.Equal(expectH, request.TargetHeight);
            Assert.Equal(expectW, vm.ReferencePixelWidth);
            Assert.Equal(expectH, vm.ReferencePixelHeight);
            Assert.NotNull(vm.PreviewBitmap);
            Assert.Equal(expectW, vm.PreviewBitmap!.PixelSize.Width);
            Assert.Equal(expectH, vm.PreviewBitmap!.PixelSize.Height);
        }

        [Theory]
        [InlineData("plain", 0, 0f, 1.5f, 0f, 0f, 1f, 1f, 20, 30, 60, 40)]
        [InlineData("steps1+crop", 1, 0f, 1.5f, 0.25f, 0.1f, 0.5f, 0.6f, 10, 20, 50, 40)]
        public async Task ZoomAfterFit_DerivesFromTheSingleSourceWithoutRenderingAgain(
            string name, int steps, float straighten, float aspect,
            float cl, float ct, float cw, float ch, int x, int y, int w, int h)
        {
            _ = name;
            _ = aspect;
            PhotoEditorViewModel vm = CreateVm(out CountingSpotSeam seam, out _, 300, 200);
            RawEditParameters edit = vm.SelectedPhoto!.EditParameters;
            edit.Rotation90Steps = steps;
            edit.StraightenAngleDeg = straighten;
            edit.CropLeft = cl;
            edit.CropTop = ct;
            edit.CropWidth = cw;
            edit.CropHeight = ch;
            AddSpot(vm, 0.5f, 0.5f);

            await InvokeRenderActiveAsync(vm, useFullRes: false);
            int afterFit = seam.Count;
            Assert.Equal(1, afterFit);

            await InvokeRenderRegionAsync(vm, 2, x, y, w, h);
            Assert.Equal(afterFit, seam.Count);
            Assert.NotNull(vm.RoiPreviewBitmap);
            Assert.Equal(w, vm.RoiPreviewBitmap!.PixelSize.Width);
            Assert.Equal(h, vm.RoiPreviewBitmap!.PixelSize.Height);
            Assert.Equal(x, (int)vm.RoiLeft);
            Assert.Equal(y, (int)vm.RoiTop);

            await InvokeRenderRegionAsync(vm, 3, x + 2, y + 1, w, h);
            Assert.Equal(afterFit, seam.Count);
        }

        [Fact]
        public void GreyCardSeam_KeepsTheFujifyGpuPathOffThePreview()
        {
            if (!GpuPhotoRenderPipeline.IsSupported)
            {
                _output.WriteLine("SkSL pipeline not compiled in this environment; nothing to gate.");
                return;
            }
            PhotoEditorViewModel vm = CreateVm(out _, out _, 300, 200);
            SetField(vm, "_isHardwareGpuAvailable", true);
            bool used = CanUseGpu(vm, vm.SelectedPhoto!.EditParameters.CloneLightweightForGpu());
            _output.WriteLine("GreyCard seam: Fujify GPU fast path used = {0}", used);
            Assert.False(used);
        }

        [Theory]
        [MemberData(nameof(MapperCases))]
        public void Helper_RoundTripsScreenPlaneSourceAndNative(
            string name, Action<RawEditParameters> apply, float sourceAspect)
        {
            const int sourceW = 300;
            int sourceH = Math.Max(1, (int)Math.Round(sourceW / sourceAspect));
            var edit = new RawEditParameters();
            edit.CropWidth = 1f;
            edit.CropHeight = 1f;
            apply(edit);
            SpotCoordinateMapper.FrameRect frame =
                SpotCoordinateMapper.FramePixels(edit, sourceW, sourceH);
            double refW = frame.Width, refH = frame.Height;
            const double scale = 2.5, panX = 31.0, panY = -17.0;

            foreach ((float u, float v) in new[]
            {
                (0.15f, 0.2f), (0.5f, 0.5f), (0.85f, 0.9f)
            })
            {
                (float sx, float sy) = SpotCoordinateMapper.PlaneToSource(edit, u, v, sourceAspect);
                (float bu, float bv) = SpotCoordinateMapper.SourceToPlane(edit, sx, sy, sourceAspect);
                Assert.InRange(bu, u - 1e-4f, u + 1e-4f);
                Assert.InRange(bv, v - 1e-4f, v + 1e-4f);

                (float nx, float ny) = SpotCoordinateMapper.PlaneToNative(edit, u, v, sourceAspect);
                (float nu, float nv) = SpotCoordinateMapper.NativeToPlane(edit, nx, ny, sourceAspect);
                Assert.InRange(nu, u - 1e-4f, u + 1e-4f);
                Assert.InRange(nv, v - 1e-4f, v + 1e-4f);

                (float dx, float dy) = SpotCoordinateMapper.PlaneToDisplayed(
                    edit, u, v, sourceAspect);
                (float du, float dv) = SpotCoordinateMapper.DisplayedToPlane(
                    edit, dx, dy, sourceAspect);
                Assert.InRange(du, u - 1e-4f, u + 1e-4f);
                Assert.InRange(dv, v - 1e-4f, v + 1e-4f);

                (double px, double py) = SpotCoordinateMapper.PlaneToCanvasPixels(
                    edit, u, v, sourceW, sourceH);
                double screenX = px * scale + panX;
                double screenY = py * scale + panY;
                double stageX = (screenX - panX) / scale;
                double stageY = (screenY - panY) / scale;
                (float rdu, float rdv) = SpotCoordinateMapper.DisplayedToPlane(
                    edit,
                    (float)(stageX / refW),
                    (float)(stageY / refH),
                    sourceAspect);
                Assert.InRange(rdu, u - 1e-4f, u + 1e-4f);
                Assert.InRange(rdv, v - 1e-4f, v + 1e-4f);

                float nativeRadius = SpotCoordinateMapper.NativeRadius(0.02f, sourceAspect);
                double stageRadius = SpotCoordinateMapper.NativeRadiusPixels(
                    0.02f, sourceAspect, sourceW);
                _output.WriteLine(
                    "{0}: plane ({1:F3},{2:F3}) source ({3:F4},{4:F4}) native ({5:F4},{6:F4}) screen ({7:F2},{8:F2}) radius {9:F2}px",
                    name, u, v, sx, sy, nx, ny, screenX, screenY, stageRadius);
                Assert.Equal((double)(nativeRadius * sourceW), stageRadius, 6);
                Assert.Equal((double)(0.02f * Math.Max(sourceW, sourceH)), stageRadius, 4);
            }
        }

        private static void SetField(PhotoEditorViewModel vm, string name, object? value)
        {
            FieldInfo field = typeof(PhotoEditorViewModel).GetField(
                name, BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new MissingFieldException(name);
            field.SetValue(vm, value);
        }

        private static DecodedLinearRaw Raw(int w, int h) =>
            new(new float[w * h * 3], w, h,
                new[] { 1f, 1f, 1f, 1f },
                new[] { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f },
                0f, 1, false);

        private static string PathWithExtension() =>
            Path.Combine(Path.GetTempPath(), $"fujify_spot_view_{Guid.NewGuid():N}.RAF");

        private static bool _avaloniaReady;

        private static void EnsureAvalonia()
        {
            if (_avaloniaReady) return;
            _avaloniaReady = true;
            try { Fujify.Program.BuildAvaloniaApp().SetupWithoutStarting(); } catch { }
        }

        private static PhotoEditorViewModel CreateVm(
            out CountingSpotSeam seam, out EditorPhotoItem item, int rawW = 300, int rawH = 200)
        {
            EnsureAvalonia();
            seam = new CountingSpotSeam();
            var vm = new PhotoEditorViewModel(
                new NoopDialogService(),
                new ThumbnailService(),
                new MetadataService(),
                seam,
                seam);

            string path = PathWithExtension();
            item = new EditorPhotoItem(path);
            vm.Photos.Add(item);
            SetField(vm, "_selectedPhoto", item);

            var raw = Raw(rawW, rawH);
            SetField(vm, "_activeFullRaw", raw);
            SetField(vm, "_activeDisplayRaw", raw);
            SetField(vm, "_activePreviewRaw", raw);
            SetField(vm, "_activeDecodedRaw", raw);
            SetField(vm, "_activeDecodedPath", path);
            SetField(vm, "_isFullResolutionPreview", true);
            SetField(vm, "_activeSeamFullImage", new FakeOpenImage(rawW, rawH));
            SetField(vm, "_activeSeamDisplayImage", new FakeOpenImage(rawW, rawH));
            return vm;
        }

        private static void AddSpot(PhotoEditorViewModel vm, float ux, float uy, float size = 0.02f)
        {
            vm.SelectedPhoto!.EditParameters.Spots.Add(new SpotAdjustment
            {
                Mode = SpotMode.Heal,
                Size = size,
                Feather = 35f,
                Opacity = 100f,
                Points = [new MaskStrokePoint(ux, uy)]
            });
        }

        private sealed class CountingSpotSeam : IRenderEngine
        {
            private readonly object _gate = new();
            public readonly List<RenderPreviewRequest> Requests = new();
            public Func<RenderPreviewRequest, (int W, int H)> FrameSize { get; set; } = _ => (1600, 1067);

            public RenderEngineKind Kind => RenderEngineKind.GreyCard;

            public RenderEngineCapabilities Capabilities { get; } = new(
                RenderEngineKind.GreyCard,
                IsAvailable: true, SupportsRoi: true, SupportsDraft: true, SupportsCompare: true,
                SupportsMaskOverlay: false, SupportsScopes: false, SupportsExport: false,
                FallbackReason: null, SupportsPreview: true)
            {
                Controls = GreyCardEditControls.Controls
            };

            public RenderPreviewRequest LastRequest { get { lock (_gate) { return Requests[^1]; } } }
            public int Count { get { lock (_gate) { return Requests.Count; } } }

            public Task<IOpenImage> OpenAsync(
                string path, RenderOpenOptions? options = null, CancellationToken ct = default) =>
                Task.FromResult<IOpenImage>(new FakeOpenImage(300, 200));

            public void SetEdit(RawEditParameters edit) { }
            public RawEditParameters GetEdit() => new();

            public Task<float> ComputeBaseLiftAsync(
                string rawPath, IOpenImage image, int fujiDevelopmentDr, CancellationToken ct = default) =>
                Task.FromResult(0f);

            public Task<PreviewFrame> RenderPreviewAsync(
                IOpenImage image, RawEditParameters edit, float baseLiftEv,
                float asShotKelvin, float asShotTint, RenderPreviewRequest request,
                CancellationToken ct = default)
            {
                ct.ThrowIfCancellationRequested();
                lock (_gate) { Requests.Add(request); }
                (int w, int h) = request.HasRoi
                    ? (Math.Max(1, request.RoiW), Math.Max(1, request.RoiH))
                    : request.HasTargetSize
                        ? (Math.Max(1, request.TargetWidth), Math.Max(1, request.TargetHeight))
                        : FrameSize(request);
                var hist = new HistogramData(new int[256], new int[256], new int[256], new int[256]);
                byte[] bgra = new byte[w * h * 4];
                Array.Fill(bgra, (byte)128);
                return Task.FromResult(new PreviewFrame(
                    bgra, w, h, w * 4,
                    request.HasRoi ? request.RoiX : 0,
                    request.HasRoi ? request.RoiY : 0, w, h,
                    request.HasRoi ? 1.0 : 1.0, hist, null, request.Generation));
            }

            public Task<(int Width, int Height)> GetPreviewSizeAsync(
                IOpenImage image, RawEditParameters edit, bool useFullResolution,
                bool applyCrop, bool applyStraighten, CancellationToken ct = default) =>
                Task.FromResult((300, 200));

            public Task<LinearPreviewFrame?> RenderDisplayLinearAsync(
                IOpenImage image, RawEditParameters edit, float baseLiftEv, float asShotKelvin,
                float asShotTint, RenderPreviewRequest request, CancellationToken ct = default) =>
                Task.FromResult<LinearPreviewFrame?>(null);

            public Task ExportAsync(
                string rawPath, string outputPath, RawEditParameters edit, PhotoExportSettings settings,
                int fujiDevelopmentDr = 100, float? overrideBaseLiftEv = null,
                IProgress<RenderProgress>? progress = null, CancellationToken ct = default) =>
                Task.CompletedTask;

            public Task<ScopeData?> ComputeScopesAsync(
                byte[] bgra, int width, int height, ScopeKind kind, int outWidth, int outHeight,
                CancellationToken ct = default) => Task.FromResult<ScopeData?>(null);

            public void Cancel() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }

        private sealed class FakeOpenImage : IOpenImage
        {
            private readonly int _w;
            private readonly int _h;
            public FakeOpenImage(int w, int h) { _w = w; _h = h; }
            public int Width => _w;
            public int Height => _h;
            public ImageMetadata Metadata => new(_w, _h, _w, _h, true, 0, 0f, 5500f, 0f, false);
            public void Dispose() { }
        }

        private sealed class NoopDialogService : IDialogService
        {
            public Task ShowMessageAsync(Window? owner, string title, string message, bool isSuccess = true) => Task.CompletedTask;
            public Task<bool> ShowConfirmationAsync(Window? owner, string title, string message, string? confirmText = null, string? cancelText = null) => Task.FromResult(false);
            public Task<FileConflictResolution> PromptFileConflictAsync(Window? owner, string destinationFilePath) => Task.FromResult(new FileConflictResolution(ConflictChoice.Skip));
            public Task<IReadOnlyList<string>> ShowOpenFileDialogAsync(Window? owner, string title, bool allowMultiple = true) => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
            public Task<IReadOnlyList<string>> ShowOpenFolderFilesDialogAsync(Window? owner, string title, IReadOnlyCollection<string>? supportedExtensions) => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
            public Task<string?> ShowFolderBrowserDialogAsync(Window? owner, string title) => Task.FromResult<string?>(null);
            public Task ShowPreferencesDialogAsync(Window? owner) => Task.CompletedTask;
            public Task ShowAboutDialogAsync(Window? owner) => Task.CompletedTask;
        }
    }
}
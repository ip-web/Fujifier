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
using Fujify.Services.PhotoEditor;
using Fujify.Views;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Stage 2: the pure viewport view arithmetic. Snapping rounds to whole
    /// device pixels half away from zero; ROI derivation floors the origin and
    /// ceils the far edge and stays identical to the existing view oracle;
    /// frames carry the view they were drawn for and an ROI placement keeps
    /// the rectangle it was rendered at while the stage matrix supplies the
    /// exact pan difference. No Avalonia, no timers.
    /// </summary>
    [Trait("Category", "Fast")]
    public class ViewportFrameMathTests
    {
        // ---- device pixel rounding ----------------------------------------

        [Theory]
        [InlineData(0.0, 1.0, 0.0)]
        [InlineData(0.5, 1.0, 1.0)]
        [InlineData(-0.5, 1.0, -1.0)]
        [InlineData(1.5, 1.0, 2.0)]
        [InlineData(2.5, 1.0, 3.0)]
        [InlineData(-2.5, 1.0, -3.0)]
        [InlineData(0.25, 2.0, 0.5)]
        [InlineData(-0.25, 2.0, -0.5)]
        [InlineData(0.75, 2.0, 1.0)]
        [InlineData(1.25, 2.0, 1.5)]
        [InlineData(0.25, 4.0, 0.25)]
        [InlineData(1.0, 0.5, 2.0)]
        [InlineData(0.4, 1.25, 0.8)]
        [InlineData(-0.4, 1.25, -0.8)]
        [InlineData(1.0, 2.0, 1.0)]
        [InlineData(1.0, 1.0, 1.0)]
        public void SnapPan_RoundsHalfAwayFromZero_ToWholeDevicePixels(
            double pan, double dpiScale, double expected)
        {
            Assert.Equal(expected, ViewportFrameMath.SnapPan(pan, dpiScale));
            Assert.Equal(expected, ViewportFrameMath.SnapToDevicePixels(pan, dpiScale));
        }

        [Theory]
        [InlineData(0.5, 1.0, 1)]
        [InlineData(-0.5, 1.0, -1)]
        [InlineData(1.5, 1.0, 2)]
        [InlineData(2.5, 1.0, 3)]
        [InlineData(-2.5, 1.0, -3)]
        [InlineData(0.25, 2.0, 1)]
        [InlineData(-0.25, 2.0, -1)]
        [InlineData(0.75, 2.0, 2)]
        [InlineData(1.25, 2.0, 3)]
        [InlineData(-1.25, 2.0, -3)]
        [InlineData(1.0, 0.5, 1)]
        [InlineData(0.1, 1.0, 0)]
        [InlineData(0.9, 1.0, 1)]
        [InlineData(1.5, 2.0, 3)]
        [InlineData(-1.5, 2.0, -3)]
        [InlineData(0.4, 1.25, 1)]
        [InlineData(-0.4, 1.25, -1)]
        public void DevicePixels_UsesTheSameHalfAwayFromZeroRule(
            double dip, double dpiScale, int expected)
        {
            Assert.Equal(expected, ViewportFrameMath.DevicePixels(dip, dpiScale));
        }

        [Fact]
        public void SnapPan_IsIdempotent_AndAgreesWithDevicePixels()
        {
            double[] values = { -3.3, -1.25, -0.5, -0.1, 0.0, 0.1, 0.5, 1.25, 2.5, 3.7 };
            double[] scales = { 1.0, 2.0, 4.0 };
            foreach (double dpi in scales)
            {
                foreach (double value in values)
                {
                    double snapped = ViewportFrameMath.SnapPan(value, dpi);
                    Assert.Equal(snapped, ViewportFrameMath.SnapPan(snapped, dpi));
                    Assert.Equal(
                        ViewportFrameMath.DevicePixels(value, dpi),
                        ViewportFrameMath.DevicePixels(snapped, dpi));
                }
            }
        }

        [Fact]
        public void SnapAndDevicePixels_GuardNonFiniteInputsAndDegenerateDpi()
        {
            double[] badDpi = { 0.0, 0.01, -1.0, double.NaN, double.PositiveInfinity };
            foreach (double dpi in badDpi)
            {
                Assert.Equal(1.25, ViewportFrameMath.SnapPan(1.25, dpi));
                Assert.Equal(1.25, ViewportFrameMath.SnapToDevicePixels(1.25, dpi));
                Assert.Equal(0, ViewportFrameMath.DevicePixels(1.25, dpi));
            }

            Assert.True(double.IsNaN(ViewportFrameMath.SnapPan(double.NaN, 1.0)));
            Assert.True(double.IsNaN(ViewportFrameMath.SnapToDevicePixels(double.NaN, 1.0)));
            Assert.Equal(double.PositiveInfinity, ViewportFrameMath.SnapPan(double.PositiveInfinity, 1.0));
            Assert.Equal(double.NegativeInfinity, ViewportFrameMath.SnapPan(double.NegativeInfinity, 1.0));
            Assert.Equal(0, ViewportFrameMath.DevicePixels(double.NaN, 1.0));
            Assert.Equal(0, ViewportFrameMath.DevicePixels(double.PositiveInfinity, 1.0));
        }

        [Fact]
        public void IntegerPansStayExactOnEveryWholeDpiScale()
        {
            foreach (double dpi in new[] { 1.0, 2.0, 3.0, 4.0 })
            {
                for (int pan = -8; pan <= 8; pan++)
                {
                    Assert.Equal(pan, ViewportFrameMath.SnapPan(pan, dpi));
                    Assert.Equal((int)(pan * dpi), ViewportFrameMath.DevicePixels(pan, dpi));
                }
            }
        }

        // ---- residual source/device shift ---------------------------------

        [Theory]
        [InlineData(0.5, 1.0, 1)]
        [InlineData(-0.5, 1.0, -1)]
        [InlineData(2.5, 1.0, 3)]
        [InlineData(-2.5, 1.0, -3)]
        [InlineData(0.25, 2.0, 1)]
        [InlineData(-0.25, 2.0, -1)]
        [InlineData(0.75, 2.0, 2)]
        [InlineData(-0.75, 2.0, -2)]
        [InlineData(2.0, 1.25, 3)]
        [InlineData(-2.0, 1.25, -3)]
        [InlineData(1.0, 1.25, 1)]
        [InlineData(1.0, 0.0, 0)]
        [InlineData(0.5, 0.5, 0)]
        public void RoundSourceDeltaToDevice_UsesTheUserZoomAndAwayFromZeroRounding(
            double sourceDelta, double zoom, int expected)
        {
            Assert.Equal(expected, ViewportFrameMath.RoundSourceDeltaToDevice(sourceDelta, zoom));
        }

        [Fact]
        public void RoundSourceDeltaToDevice_GuardsNonFiniteValues()
        {
            Assert.Equal(0, ViewportFrameMath.RoundSourceDeltaToDevice(double.NaN, 1.0));
            Assert.Equal(0, ViewportFrameMath.RoundSourceDeltaToDevice(double.PositiveInfinity, 1.0));
            Assert.Equal(0, ViewportFrameMath.RoundSourceDeltaToDevice(double.NegativeInfinity, 1.0));
            Assert.Equal(0, ViewportFrameMath.RoundSourceDeltaToDevice(1.0, double.NaN));
            Assert.Equal(0, ViewportFrameMath.RoundSourceDeltaToDevice(1.0, double.PositiveInfinity));
        }

        // ---- view delta and composition -----------------------------------

        [Fact]
        public void Between_ReportsScaleRatioAndDipPanOffset()
        {
            var from = new ViewportStageView(2.0, -40.0, 12.0, 1000.0, 800.0, 2.0);
            var to = new ViewportStageView(3.0, -10.5, 5.0, 1000.0, 800.0, 2.0);

            ViewportViewDelta delta = ViewportFrameMath.Between(from, to);

            Assert.Equal(1.5, delta.ScaleRatio, 12);
            Assert.Equal(29.5, delta.OffsetX, 12);
            Assert.Equal(-7.0, delta.OffsetY, 12);
            Assert.Equal(59, delta.DeviceX);
            Assert.Equal(-14, delta.DeviceY);
        }

        [Fact]
        public void Between_RoundsAHalfDeviceOffset_AwayFromZero()
        {
            var from = new ViewportStageView(1.0, 0.0, 0.0, 1000.0, 800.0, 2.0);
            var to = new ViewportStageView(1.0, -0.25, 0.25, 1000.0, 800.0, 2.0);

            ViewportViewDelta delta = ViewportFrameMath.Between(from, to);

            Assert.Equal(-0.25, delta.OffsetX, 12);
            Assert.Equal(0.25, delta.OffsetY, 12);
            Assert.Equal(-1, delta.DeviceX);
            Assert.Equal(1, delta.DeviceY);
        }

        [Fact]
        public void Between_FallsBackForANonPositiveFromScaleOrDegenerateTargetDpi()
        {
            var zeroScale = new ViewportStageView(0.0, 4.0, -6.0, 1000.0, 800.0, 1.0);
            var to = new ViewportStageView(2.0, 4.5, -5.5, 1000.0, 800.0, 1.0);
            ViewportViewDelta delta = ViewportFrameMath.Between(zeroScale, to);
            Assert.Equal(1.0, delta.ScaleRatio, 12);
            Assert.Equal(0.5, delta.OffsetX, 12);
            Assert.Equal(0.5, delta.OffsetY, 12);
            Assert.Equal(1, delta.DeviceX);
            Assert.Equal(1, delta.DeviceY);

            // A target without a usable DPI scale uses DIPs as device pixels:
            // +0.5 DIP rounds to one device pixel under half-away-from-zero.
            var badDpi = new ViewportStageView(1.0, 0.0, 0.0, 1000.0, 800.0, 0.0);
            var badTarget = new ViewportStageView(1.0, 0.5, -0.5, 1000.0, 800.0, 0.0);
            ViewportViewDelta fallback = ViewportFrameMath.Between(badDpi, badTarget);
            Assert.Equal(1, fallback.DeviceX);
            Assert.Equal(-1, fallback.DeviceY);
        }

        [Fact]
        public void Apply_ReconstructsTheTargetView_AndPreservesTheViewportFrame()
        {
            var from = new ViewportStageView(2.0, -40.0, 12.0, 1000.0, 800.0, 2.0);
            var to = new ViewportStageView(3.0, -10.5, 5.0, 1000.0, 800.0, 2.0);

            ViewportStageView applied = ViewportFrameMath.Apply(from, ViewportFrameMath.Between(from, to));

            Assert.Equal(to.Scale, applied.Scale, 10);
            Assert.Equal(to.PanX, applied.PanX, 10);
            Assert.Equal(to.PanY, applied.PanY, 10);
            Assert.Equal(from.ViewportW, applied.ViewportW);
            Assert.Equal(from.ViewportH, applied.ViewportH);
            Assert.Equal(from.DpiScale, applied.DpiScale);

            // Identity delta: 1.0 ratio, zero offset, zero device shift.
            ViewportViewDelta identity = ViewportFrameMath.Between(from, from);
            Assert.Equal(1.0, identity.ScaleRatio, 12);
            Assert.Equal(0.0, identity.OffsetX, 12);
            Assert.Equal(0.0, identity.OffsetY, 12);
            Assert.Equal(0, identity.DeviceX);
            Assert.Equal(0, identity.DeviceY);
            Assert.Equal(from, ViewportFrameMath.Apply(from, identity));
        }

        [Fact]
        public void ConsecutiveViewDeltas_ComposeIntoTheDirectDelta()
        {
            var a = new ViewportStageView(1.25, -30.0, 18.0, 1600.0, 1000.0, 2.0);
            var b = new ViewportStageView(2.5, -64.5, 9.5, 1600.0, 1000.0, 2.0);
            var c = new ViewportStageView(1.0, 12.0, -22.0, 1600.0, 1000.0, 2.0);

            ViewportViewDelta ab = ViewportFrameMath.Between(a, b);
            ViewportViewDelta bc = ViewportFrameMath.Between(b, c);
            ViewportViewDelta ac = ViewportFrameMath.Between(a, c);

            ViewportStageView viaB = ViewportFrameMath.Apply(ViewportFrameMath.Apply(a, ab), bc);
            ViewportStageView direct = ViewportFrameMath.Apply(a, ac);

            Assert.Equal(direct.Scale, viaB.Scale, 10);
            Assert.Equal(direct.PanX, viaB.PanX, 10);
            Assert.Equal(direct.PanY, viaB.PanY, 10);
            Assert.Equal(a.Scale * ab.ScaleRatio * bc.ScaleRatio, a.Scale * ac.ScaleRatio, 10);
            Assert.Equal(ab.OffsetX + bc.OffsetX, ac.OffsetX, 10);
            Assert.Equal(ab.OffsetY + bc.OffsetY, ac.OffsetY, 10);
        }

        // ---- ROI / clamp parity with the view oracle ----------------------

        [Theory]
        [InlineData(1000.0, 800.0, 4000, 3000, -100.0, -100.0, 1.0)]
        [InlineData(1000.0, 800.0, 400, 300, 300.0, 250.0, 2.45)]
        [InlineData(1000.0, 800.0, 4000, 3000, -300.0, -200.0, 4.0)]
        [InlineData(1000.0, 800.0, 4000, 3000, -12.5, -33.25, 2.75)]
        [InlineData(1600.0, 1000.0, 6000, 4000, -733.25, -120.5, 1.875)]
        [InlineData(1000.0, 800.0, 400, 300, 200.0, 100.0, 5.0)]
        [InlineData(1000.0, 800.0, 4000, 3000, 0.0, 0.0, 0.75)]
        [InlineData(1000.0, 800.0, 4000, 3000, 1000.0, 800.0, 2.0)]
        public void ComputeViewportRoi_MatchesTheExistingViewOracle_ForFractionalViews(
            double vpW, double vpH, int refW, int refH,
            double panX, double panY, double scale)
        {
            Assert.Equal(
                PhotoEditorView.ComputeViewportRoi(vpW, vpH, refW, refH, panX, panY, scale),
                ViewportFrameMath.ComputeViewportRoi(vpW, vpH, refW, refH, panX, panY, scale));
        }

        [Fact]
        public void ComputeViewportRoi_FloorsTheOriginAndCeilsTheFarEdge()
        {
            // Window: x [5.2, 55.2), y [10.3, 50.3) in source pixels.
            (int X, int Y, int Width, int Height) roi =
                ViewportFrameMath.ComputeViewportRoi(100.0, 80.0, 1000, 800, -10.4, -20.6, 2.0);
            Assert.Equal((5, 10, 51, 41), roi);

            // Fit window: the whole image is the ROI, not a rounded subset.
            double fit = PhotoEditorView.ComputeFitScale(1000, 800, 400, 300, isCropMode: false);
            double fitPanX = (1000 - 400 * fit) * 0.5;
            double fitPanY = (800 - 300 * fit) * 0.5;
            Assert.Equal((0, 0, 400, 300),
                ViewportFrameMath.ComputeViewportRoi(1000, 800, 400, 300, fitPanX, fitPanY, fit));

            Assert.Equal((0, 0, 0, 0), ViewportFrameMath.ComputeViewportRoi(1000, 800, 0, 300, 0, 0, 1));
            Assert.Equal((0, 0, 0, 0), ViewportFrameMath.ComputeViewportRoi(1000, 800, 400, 0, 0, 0, 1));
            Assert.Equal((0, 0, 0, 0), ViewportFrameMath.ComputeViewportRoi(1000, 800, 400, 300, 0, 0, 0));
        }

        [Theory]
        [InlineData(1000.0, 800.0, 400, 300, 123.0, -456.0, 1.0)]
        [InlineData(1000.0, 800.0, 2000, 1000, 50.0, -500.0, 1.0)]
        [InlineData(1000.0, 800.0, 2000, 1000, -5000.0, 5000.0, 1.0)]
        [InlineData(1600.0, 1000.0, 4000, 3000, -733.25, -120.5, 1.875)]
        [InlineData(1600.0, 1000.0, 4000, 3000, 20.0, -40.0, 0.75)]
        [InlineData(1000.0, 800.0, 400, 300, 0.0, 0.0, 5.0)]
        public void ClampPanOffset_MatchesTheExistingViewOracle(
            double vpW, double vpH, int refW, int refH, double panX, double panY, double scale)
        {
            double oracleX = panX, oracleY = panY;
            PhotoEditorView.ClampPanOffset(vpW, vpH, refW, refH, scale, ref oracleX, ref oracleY);
            double mathX = panX, mathY = panY;
            ViewportFrameMath.ClampPanOffset(vpW, vpH, refW, refH, scale, ref mathX, ref mathY);

            Assert.Equal(oracleX, mathX);
            Assert.Equal(oracleY, mathY);
        }

        [Fact]
        public void ClampPanOffset_CentresASmallerImage_AndStopsAtTheImageEdges()
        {
            double x = 123, y = -456;
            ViewportFrameMath.ClampPanOffset(1000, 800, 400, 300, 1.0, ref x, ref y);
            Assert.Equal(300.0, x);
            Assert.Equal(250.0, y);

            x = 1.0;
            y = 1.0;
            ViewportFrameMath.ClampPanOffset(1000, 800, 2000, 1000, 1.0, ref x, ref y);
            Assert.Equal(0.0, x);
            Assert.Equal(0.0, y);

            x = -5000.0;
            y = 5000.0;
            ViewportFrameMath.ClampPanOffset(1000, 800, 2000, 1000, 1.0, ref x, ref y);
            Assert.Equal(-1000.0, x);
            Assert.Equal(0.0, y);

            x = 1000.0;
            y = -5000.0;
            ViewportFrameMath.ClampPanOffset(1000, 800, 2000, 1000, 1.0, ref x, ref y);
            Assert.Equal(0.0, x);
            Assert.Equal(-200.0, y);

            // At exactly the viewport size the image is centred at zero.
            x = 77;
            y = -77;
            ViewportFrameMath.ClampPanOffset(1000, 800, 1000, 800, 1.0, ref x, ref y);
            Assert.Equal(0.0, x);
            Assert.Equal(0.0, y);
        }

        // ---- view tags -----------------------------------------------------

        [Fact]
        public void FitAndRoiFactories_PopulateTheRenderedGeometryOfTheView()
        {
            ViewportViewTag fit = ViewportViewTag.Fit(
                targetW: 640, targetH: 480, viewportPhysW: 1600, viewportPhysH: 1000,
                zoom: 0.25, centerX: 3000, centerY: 2000,
                editSeq: 7, requestSeq: 11, epoch: 3);

            Assert.Equal(ViewportViewKind.Fit, fit.Kind);
            Assert.Equal(0, fit.RoiX);
            Assert.Equal(0, fit.RoiY);
            Assert.Equal(640, fit.RoiW);
            Assert.Equal(480, fit.RoiH);
            Assert.Equal(640, fit.TargetW);
            Assert.Equal(480, fit.TargetH);
            Assert.Equal(0.25, fit.Zoom);
            Assert.Equal(3000, fit.CenterX);
            Assert.Equal(2000, fit.CenterY);
            Assert.Equal(1600, fit.ViewportPhysW);
            Assert.Equal(1000, fit.ViewportPhysH);
            Assert.Equal(7, fit.EditSeq);
            Assert.Equal(11, fit.RequestSeq);
            Assert.Equal(3, fit.Epoch);

            ViewportViewTag roi = ViewportViewTag.Roi(
                roiX: 100, roiY: 200, roiW: 320, roiH: 240,
                targetW: 640, targetH: 480,
                viewportPhysW: 1600, viewportPhysH: 1000,
                zoom: 0.5, centerX: 260, centerY: 320,
                editSeq: 7, requestSeq: 12, epoch: 3);

            Assert.Equal(ViewportViewKind.Roi, roi.Kind);
            Assert.Equal(100, roi.RoiX);
            Assert.Equal(200, roi.RoiY);
            Assert.Equal(320, roi.RoiW);
            Assert.Equal(240, roi.RoiH);
            Assert.Equal(640, roi.TargetW);
            Assert.Equal(480, roi.TargetH);
            Assert.Equal(0.5, roi.Zoom);
            Assert.Equal(260, roi.CenterX);
            Assert.Equal(320, roi.CenterY);
            Assert.Equal(1600, roi.ViewportPhysW);
            Assert.Equal(1000, roi.ViewportPhysH);
            Assert.Equal(7, roi.EditSeq);
            Assert.Equal(12, roi.RequestSeq);
            Assert.Equal(3, roi.Epoch);
        }

        [Fact]
        public void SameFrameView_ComparesTheDrawnView_NotItsRequestIdentity()
        {
            ViewportViewTag baseline = ViewportViewTag.Roi(
                100, 200, 320, 240, 640, 480, 1600, 1000, 0.5, 260, 320, 7, 12, 3);

            Assert.True(baseline.SameFrameView(baseline));

            // Request/edit/epoch identity is checked by IsExact / tracked by
            // the scheduler; the frame view itself is the same.
            Assert.True(baseline.SameFrameView(baseline with { RequestSeq = 13 }));
            Assert.True(baseline.SameFrameView(baseline with { EditSeq = 8 }));
            Assert.True(baseline.SameFrameView(baseline with { Epoch = 4 }));
            Assert.True(baseline.SameFrameView(baseline with { CenterX = 999, CenterY = -999 }));

            Assert.False(baseline.SameFrameView(baseline with { Kind = ViewportViewKind.Fit }));
            Assert.False(baseline.SameFrameView(baseline with { RoiX = 101 }));
            Assert.False(baseline.SameFrameView(baseline with { RoiY = 201 }));
            Assert.False(baseline.SameFrameView(baseline with { RoiW = 321 }));
            Assert.False(baseline.SameFrameView(baseline with { RoiH = 241 }));
            Assert.False(baseline.SameFrameView(baseline with { TargetW = 641 }));
            Assert.False(baseline.SameFrameView(baseline with { TargetH = 481 }));
            Assert.False(baseline.SameFrameView(baseline with { Zoom = 0.50001 }));
            Assert.False(baseline.SameFrameView(baseline with { ViewportPhysW = 1601 }));
            Assert.False(baseline.SameFrameView(baseline with { ViewportPhysH = 1001 }));
        }

        [Fact]
        public void SameFrameView_AllowsAZoomDifferenceInsideTheTolerance_AndRejectsPastIt()
        {
            ViewportViewTag baseline = ViewportViewTag.Fit(
                640, 480, 1600, 1000, 0.5, 3000, 2000, 1, 2, 0);

            Assert.True(baseline.SameFrameView(baseline with { Zoom = 0.5 + 5e-7 }));
            Assert.False(baseline.SameFrameView(baseline with { Zoom = 0.5 + 5e-6 }));
        }

        [Fact]
        public void SameView_MatchesGeometryAcrossSequences_ButStillChecksTheKind()
        {
            ViewportViewTag a = ViewportViewTag.Roi(
                100, 200, 320, 240, 640, 480, 1600, 1000, 0.5, 260, 320, 1, 1, 0);
            ViewportViewTag b = a with { EditSeq = 9, RequestSeq = 44, Epoch = 2, CenterX = 0, CenterY = 0 };

            Assert.True(ViewportFrameMath.SameView(a, b));
            Assert.False(ViewportFrameMath.SameView(a, b with { RoiX = 101 }));
            Assert.False(ViewportFrameMath.SameView(a, b with { Zoom = 0.6 }));
            Assert.False(ViewportFrameMath.SameView(a, b with { Kind = ViewportViewKind.Fit }));

            ViewportViewTag fitA = ViewportViewTag.Fit(
                640, 480, 1600, 1000, 0.5, 3000, 2000, 1, 1, 0);
            ViewportViewTag fitB = fitA with { EditSeq = 5, RequestSeq = 8 };
            Assert.True(ViewportFrameMath.SameView(fitA, fitB));

            // A fit and an ROI that happen to cover the same target pixels are
            // still different view kinds: the ROI overlay rect differs.
            ViewportViewTag roiSameSize = ViewportViewTag.Roi(
                0, 0, 640, 480, 640, 480, 1600, 1000, 0.5, 3000, 2000, 1, 2, 0);
            Assert.False(fitA.SameFrameView(roiSameSize));
            Assert.False(ViewportFrameMath.SameView(fitA, roiSameSize));
        }

        [Fact]
        public void IsExact_RequiresEpochEditSequenceAndTheSameFrameView_ButNotRequestSeq()
        {
            ViewportViewTag target = ViewportViewTag.Roi(
                100, 200, 320, 240, 640, 480, 1600, 1000, 0.5, 260, 320, 7, 20, 3);
            ViewportViewTag frame = target with { RequestSeq = 12 };

            Assert.True(ViewportFrameMath.IsExact(frame, target));

            Assert.False(ViewportFrameMath.IsExact(frame with { Epoch = 2 }, target));
            Assert.False(ViewportFrameMath.IsExact(frame with { EditSeq = 8 }, target));
            Assert.False(ViewportFrameMath.IsExact(frame with { RoiX = 101 }, target));
            Assert.False(ViewportFrameMath.IsExact(frame with { RoiY = 201 }, target));
            Assert.False(ViewportFrameMath.IsExact(frame with { RoiW = 321 }, target));
            Assert.False(ViewportFrameMath.IsExact(frame with { RoiH = 241 }, target));
            Assert.False(ViewportFrameMath.IsExact(frame with { TargetW = 641 }, target));
            Assert.False(ViewportFrameMath.IsExact(frame with { TargetH = 481 }, target));
            Assert.False(ViewportFrameMath.IsExact(frame with { Zoom = 0.50001 }, target));
            Assert.False(ViewportFrameMath.IsExact(frame with { ViewportPhysW = 1601 }, target));
            Assert.False(ViewportFrameMath.IsExact(frame with { ViewportPhysH = 1001 }, target));

            // A frame from an older edit has the same geometry but is not exact.
            Assert.True(ViewportFrameMath.SameView(frame with { EditSeq = 6 }, target));
            Assert.False(ViewportFrameMath.IsExact(frame with { EditSeq = 6 }, target));
        }

        // ---- frame placement under a newer view ---------------------------

        [Fact]
        public void PlaceFrame_KeepsTheRenderedRoi_AndReportsTheResidualShift()
        {
            ViewportViewTag frame = ViewportViewTag.Roi(
                100, 200, 320, 240, 640, 480, 1600, 1000, 0.5, 260, 320, 7, 12, 3);
            ViewportViewTag target = ViewportViewTag.Roi(
                110, 190, 320, 240, 640, 480, 1600, 1000, 0.5, 270, 310, 7, 13, 3);

            ViewportFramePlacement placement = ViewportFrameMath.PlaceFrame(frame, target, 1.0);

            Assert.Equal(100, placement.Left);
            Assert.Equal(200, placement.Top);
            Assert.Equal(320, placement.Width);
            Assert.Equal(240, placement.Height);
            Assert.Equal(-10.0, placement.ShiftSourceX);
            Assert.Equal(10.0, placement.ShiftSourceY);
            Assert.Equal(-10, placement.ShiftDeviceX);
            Assert.Equal(10, placement.ShiftDeviceY);
        }

        [Fact]
        public void PlaceFrame_RoundsTheResidualDeviceShift_HalfAwayFromZero_AndUsesThePassedZoom()
        {
            ViewportViewTag frame = ViewportViewTag.Roi(
                100, 200, 320, 240, 640, 480, 1600, 1000, 0.5, 260, 320, 7, 12, 3);

            // -1 source pixel at 1.5 device pixels per source pixel: -1.5
            // rounds away from zero to -2 device pixels. The target's own
            // Zoom field is not the placement zoom.
            ViewportViewTag half = ViewportViewTag.Roi(
                101, 200, 320, 240, 640, 480, 1600, 1000, 0.25, 261, 320, 7, 13, 3);
            ViewportFramePlacement p = ViewportFrameMath.PlaceFrame(frame, half, 1.5);
            Assert.Equal(-1.0, p.ShiftSourceX);
            Assert.Equal(0.0, p.ShiftSourceY);
            Assert.Equal(-2, p.ShiftDeviceX);
            Assert.Equal(0, p.ShiftDeviceY);

            // -3 source pixels at 2.5: -7.5 rounds away from zero to -8.
            ViewportViewTag far = ViewportViewTag.Roi(
                103, 201, 320, 240, 640, 480, 1600, 1000, 0.5, 263, 321, 7, 14, 3);
            ViewportFramePlacement q = ViewportFrameMath.PlaceFrame(frame, far, 2.5);
            Assert.Equal(-3.0, q.ShiftSourceX);
            Assert.Equal(-1.0, q.ShiftSourceY);
            Assert.Equal(-8, q.ShiftDeviceX);
            Assert.Equal(-3, q.ShiftDeviceY);

            // +1 source pixel at 0.5 device pixels per source pixel: +0.5
            // rounds away from zero to +1 device pixel.
            ViewportViewTag closer = ViewportViewTag.Roi(
                99, 200, 320, 240, 640, 480, 1600, 1000, 0.5, 259, 320, 7, 15, 3);
            ViewportFramePlacement r = ViewportFrameMath.PlaceFrame(frame, closer, 0.5);
            Assert.Equal(1.0, r.ShiftSourceX);
            Assert.Equal(1, r.ShiftDeviceX);
        }

        [Fact]
        public void PlaceFrame_AFitFrameCoversItsWholeTarget_EvenUnderAnRoiTarget()
        {
            ViewportViewTag fit = ViewportViewTag.Fit(
                640, 480, 1600, 1000, 0.25, 3000, 2000, 7, 12, 3);
            ViewportViewTag roi = ViewportViewTag.Roi(
                10, 20, 100, 80, 320, 240, 1600, 1000, 0.5, 60, 60, 7, 13, 3);

            ViewportFramePlacement placement = ViewportFrameMath.PlaceFrame(fit, roi, 2.0);

            Assert.Equal(0, placement.Left);
            Assert.Equal(0, placement.Top);
            Assert.Equal(640, placement.Width);
            Assert.Equal(480, placement.Height);
            Assert.Equal(0.0, placement.ShiftSourceX);
            Assert.Equal(0.0, placement.ShiftSourceY);
            Assert.Equal(0, placement.ShiftDeviceX);
            Assert.Equal(0, placement.ShiftDeviceY);

            ViewportViewTag otherFit = ViewportViewTag.Fit(
                320, 240, 1600, 1000, 0.125, 3000, 2000, 7, 13, 3);
            ViewportFramePlacement fitOverFit = ViewportFrameMath.PlaceFrame(fit, otherFit, 0.5);
            Assert.Equal(640, fitOverFit.Width);
            Assert.Equal(480, fitOverFit.Height);
            Assert.Equal(0.0, fitOverFit.ShiftSourceX);
        }

        // ---- DIP scale / user zoom -----------------------------------------

        [Fact]
        public void ComputeDipScale_IsTheUserZoomPerRenderScaling_AndNormalizesBadDpi()
        {
            Assert.Equal(1.0, ViewportFrameMath.ComputeDipScale(1.0, 1.0), 12);
            Assert.Equal(0.5, ViewportFrameMath.ComputeDipScale(1.0, 2.0), 12);
            Assert.Equal(2.0, ViewportFrameMath.ComputeDipScale(1.0, 0.5), 12);
            Assert.Equal(1.0, ViewportFrameMath.ComputeDipScale(2.0, 2.0), 12);

            foreach (double bad in new[] { double.NaN, double.PositiveInfinity, 0.0, 0.1, -1.0 })
            {
                Assert.Equal(1.0, ViewportFrameMath.NormalizeDpiScale(bad));
                Assert.Equal(1.25, ViewportFrameMath.ComputeDipScale(1.25, bad), 12);
                Assert.Equal(1.25, ViewportFrameMath.ComputeZoomLevel(1.25, bad), 12);
            }

            Assert.Equal(2.0, ViewportFrameMath.NormalizeDpiScale(2.0));
            Assert.Equal(2.0, ViewportFrameMath.ComputeZoomLevel(1.0, 2.0), 12);

            foreach (double dpi in new[] { 0.75, 1.0, 1.5, 2.0, 3.0 })
            {
                foreach (double zoom in new[] { 0.05, 0.5, 1.0, 2.45, 6.0 })
                {
                    Assert.Equal(
                        zoom,
                        ViewportFrameMath.ComputeZoomLevel(
                            ViewportFrameMath.ComputeDipScale(zoom, dpi), dpi),
                        12);
                }
            }
        }

        // ---- focal pinch ----------------------------------------------------

        private static FocalPinchInput Pinch(
            double startZoom = 1.0, double startPanX = 0.0, double startPanY = 0.0,
            double cumulativeScale = 1.0, double originX = 500.0, double originY = 400.0,
            double vpW = 1000.0, double vpH = 800.0,
            int refW = 2000, int refH = 1000, double dpi = 1.0) =>
            new(startZoom, startPanX, startPanY, cumulativeScale, originX, originY,
                vpW, vpH, refW, refH, dpi);

        /// <summary>Asserts the focal invariant on the (clamped) origin: the
        /// image point under the origin is the same before and after. Exact
        /// only when neither the pan clamp nor the device snap moved the pan,
        /// so callers pass the precision their case can support.</summary>
        private static void AssertFocalInvariant(
            in FocalPinchInput input, in FocalPinchResult result, int precision = 9)
        {
            double originX = Math.Clamp(input.OriginX, 0.0, input.ViewportWidthDip);
            double originY = Math.Clamp(input.OriginY, 0.0, input.ViewportHeightDip);
            double startDip = ViewportFrameMath.ComputeDipScale(input.StartZoom, input.DpiScale);
            Assert.Equal(
                (originX - input.StartPanX) / startDip,
                (originX - result.PanX) / result.DipScale,
                precision);
            Assert.Equal(
                (originY - input.StartPanY) / startDip,
                (originY - result.PanY) / result.DipScale,
                precision);
            Assert.Equal(
                result.Zoom,
                ViewportFrameMath.ComputeZoomLevel(result.DipScale, input.DpiScale),
                precision);
        }

        [Fact]
        public void TryComputeFocalPinch_ZoomsInAroundTheOrigin_KeepingItsImagePointFixed()
        {
            var input = Pinch(startZoom: 1.0, startPanX: -100.0, startPanY: -50.0,
                cumulativeScale: 2.0, originX: 400.0, originY: 300.0);

            Assert.True(ViewportFrameMath.TryComputeFocalPinch(input, out FocalPinchResult r));

            Assert.Equal(2.0, r.Zoom, 12);
            Assert.Equal(2.0, r.DipScale, 12);
            Assert.Equal(-600.0, r.PanX, 12);
            Assert.Equal(-400.0, r.PanY, 12);
            Assert.False(r.AtMinZoom);
            Assert.False(r.AtMaxZoom);

            // The source point under the focal origin does not move.
            Assert.Equal(
                (input.OriginX - input.StartPanX) / ViewportFrameMath.ComputeDipScale(input.StartZoom, input.DpiScale),
                (input.OriginX - r.PanX) / r.DipScale, 12);
            Assert.Equal(
                (input.OriginY - input.StartPanY) / ViewportFrameMath.ComputeDipScale(input.StartZoom, input.DpiScale),
                (input.OriginY - r.PanY) / r.DipScale, 12);
        }

        [Fact]
        public void TryComputeFocalPinch_ZoomsOut_InUserSpace_AtHighDpi()
        {
            // 2x user zoom at DPI 2 = 1.0 DIP scale; half a pinch = 0.5 DIP.
            var input = Pinch(startZoom: 2.0, startPanX: -600.0, startPanY: -400.0,
                cumulativeScale: 0.5, originX: 200.0, originY: 160.0,
                refW: 4000, refH: 2000, dpi: 2.0);

            Assert.True(ViewportFrameMath.TryComputeFocalPinch(input, out FocalPinchResult r));

            Assert.Equal(1.0, r.Zoom, 12);
            Assert.Equal(0.5, r.DipScale, 12);
            Assert.Equal(-200.0, r.PanX, 12);
            Assert.Equal(-120.0, r.PanY, 12);
            Assert.Equal((200.0 - (-600.0)) / 1.0, (200.0 - r.PanX) / r.DipScale, 12);
            Assert.Equal((160.0 - (-400.0)) / 1.0, (160.0 - r.PanY) / r.DipScale, 12);
        }

        [Fact]
        public void TryComputeFocalPinch_ClampsTheUserZoomToTheNominalRange()
        {
            Assert.True(ViewportFrameMath.TryComputeFocalPinch(
                Pinch(cumulativeScale: 100.0), out FocalPinchResult max));
            Assert.Equal(6.0, max.Zoom, 12);
            Assert.Equal(6.0, max.DipScale, 12);
            Assert.True(max.AtMaxZoom);
            Assert.False(max.AtMinZoom);
            // The focal formula uses the clamped 6x scale, not the raw 100x.
            Assert.Equal(-2500.0, max.PanX, 12);
            Assert.Equal(-2000.0, max.PanY, 12);

            Assert.True(ViewportFrameMath.TryComputeFocalPinch(
                Pinch(cumulativeScale: 0.0001), out FocalPinchResult min));
            Assert.Equal(0.05, min.Zoom, 12);
            Assert.Equal(0.05, min.DipScale, 12);
            Assert.True(min.AtMinZoom);
            Assert.False(min.AtMaxZoom);
            // At 0.05 DIP scale the 2000x1000 image is smaller than the
            // viewport, so the pan clamp centres it.
            Assert.Equal(450.0, min.PanX, 12);
            Assert.Equal(375.0, min.PanY, 12);
        }

        [Fact]
        public void TryComputeFocalPinch_OneWayClamp_KeepsTheFirstEventIdentityOutsideTheRange()
        {
            // A large fit zoom at high DPI: the first event must not jump.
            var above = Pinch(startZoom: 8.0, startPanX: 0.0, startPanY: 0.0, cumulativeScale: 1.0);
            Assert.True(ViewportFrameMath.TryComputeFocalPinch(above, out FocalPinchResult identity));
            Assert.Equal(8.0, identity.Zoom, 12);
            Assert.Equal(0.0, identity.PanX, 12);
            Assert.Equal(0.0, identity.PanY, 12);
            Assert.True(identity.AtMaxZoom);

            // Moving further out is clamped, moving back in is allowed.
            Assert.True(ViewportFrameMath.TryComputeFocalPinch(
                above with { CumulativeScale = 1.5 }, out FocalPinchResult furtherOut));
            Assert.Equal(8.0, furtherOut.Zoom, 12);
            // A clamped event does not re-snap the pan either.
            Assert.True(ViewportFrameMath.TryComputeFocalPinch(
                above with { StartPanX = -0.3, StartPanY = -0.7, CumulativeScale = 2.0, DpiScale = 2.0 },
                out FocalPinchResult pinned));
            Assert.Equal(-0.3, pinned.PanX);
            Assert.Equal(-0.7, pinned.PanY);
            Assert.True(ViewportFrameMath.TryComputeFocalPinch(
                above with { CumulativeScale = 0.5 }, out FocalPinchResult backIn));
            Assert.Equal(4.0, backIn.Zoom, 12);
            Assert.False(backIn.AtMaxZoom);

            // Below the range the same rule applies in the other direction.
            var below = Pinch(startZoom: 0.02, startPanX: 480.0, startPanY: 390.0, cumulativeScale: 1.0);
            Assert.True(ViewportFrameMath.TryComputeFocalPinch(below, out FocalPinchResult small));
            Assert.Equal(0.02, small.Zoom, 12);
            Assert.Equal(480.0, small.PanX, 12);
            Assert.True(small.AtMinZoom);
            Assert.True(ViewportFrameMath.TryComputeFocalPinch(
                below with { CumulativeScale = 2.0 }, out FocalPinchResult growing));
            Assert.Equal(0.04, growing.Zoom, 12);
            Assert.False(growing.AtMinZoom);
        }

        [Fact]
        public void TryComputeFocalPinch_FitToCustom_FirstEventIsIdentity_WithoutASnapJump()
        {
            // Fit at DPI 2: 2.45 DIP scale, centred pan.
            double fitZoom = 4.9;
            double fitPanX = (1000.0 - 2000 * 2.45) * 0.5;
            double fitPanY = (800.0 - 1000 * 2.45) * 0.5;
            var input = Pinch(startZoom: fitZoom, startPanX: fitPanX, startPanY: fitPanY,
                cumulativeScale: 1.0, originX: 321.5, originY: 654.25,
                refW: 2000, refH: 1000, dpi: 2.0);

            Assert.True(ViewportFrameMath.TryComputeFocalPinch(input, out FocalPinchResult r));

            Assert.Equal(fitZoom, r.Zoom, 12);
            Assert.Equal(2.45, r.DipScale, 12);
            // Identity is exact even though the fit pan is not device-aligned.
            Assert.Equal(fitPanX, r.PanX);
            Assert.Equal(fitPanY, r.PanY);
        }

        [Fact]
        public void TryComputeFocalPinch_ClampsTheOriginToTheViewport()
        {
            var input = Pinch(startPanX: -100.0, startPanY: -100.0,
                cumulativeScale: 2.0, originX: -50.0, originY: 900.0);

            Assert.True(ViewportFrameMath.TryComputeFocalPinch(input, out FocalPinchResult r));

            Assert.Equal(-200.0, r.PanX, 12);
            Assert.Equal(-1000.0, r.PanY, 12);
            // The clamped origin (0, 800) keeps its image point fixed.
            Assert.Equal((0.0 - input.StartPanX) / 1.0, (0.0 - r.PanX) / r.DipScale, 12);
            Assert.Equal((800.0 - input.StartPanY) / 1.0, (800.0 - r.PanY) / r.DipScale, 12);
        }

        [Fact]
        public void TryComputeFocalPinch_SnapsToDevicePixels_Idempotently_AtFractionalDpi()
        {
            const double dpi = 1.5;
            var input = Pinch(startPanX: -111.1, startPanY: -77.7, cumulativeScale: 1.37,
                originX: 333.3, originY: 222.2, refW: 4000, refH: 3000, dpi: dpi);

            Assert.True(ViewportFrameMath.TryComputeFocalPinch(input, out FocalPinchResult r));

            Assert.Equal(Math.Round(r.PanX * dpi, MidpointRounding.AwayFromZero) / dpi, r.PanX, 12);
            Assert.Equal(Math.Round(r.PanY * dpi, MidpointRounding.AwayFromZero) / dpi, r.PanY, 12);
            Assert.Equal(ViewportFrameMath.SnapPan(r.PanX, dpi), r.PanX, 12);
            Assert.Equal(ViewportFrameMath.SnapPan(r.PanY, dpi), r.PanY, 12);

            // Feeding the snapped result back is a fixed point.
            Assert.True(ViewportFrameMath.TryComputeFocalPinch(
                input with { StartZoom = r.Zoom, StartPanX = r.PanX, StartPanY = r.PanY, CumulativeScale = 1.0 },
                out FocalPinchResult again));
            Assert.Equal(r.PanX, again.PanX, 12);
            Assert.Equal(r.PanY, again.PanY, 12);
        }

        [Fact]
        public void TryComputeFocalPinch_SnapsHalfDevicePixels_AwayFromZero()
        {
            // -0.375 DIP at DPI 2 = -0.75 device pixels -> -1 -> -0.5 DIP.
            var half = Pinch(startPanX: -0.25, startPanY: -0.25, cumulativeScale: 1.5,
                originX: 0.0, originY: 0.0, refW: 4000, refH: 3000, dpi: 2.0);
            Assert.True(ViewportFrameMath.TryComputeFocalPinch(half, out FocalPinchResult r));
            Assert.Equal(-0.5, r.PanX, 12);
            Assert.Equal(-0.5, r.PanY, 12);
        }

        [Fact]
        public void TryComputeFocalPinch_ClampsThePanAfterSnapping()
        {
            // The snapped pan would be 1.5 DIP past the left edge; the clamp
            // runs again and pins it to zero.
            var input = Pinch(startPanX: 1.0, startPanY: 0.0, cumulativeScale: 2.0,
                originX: 0.3, originY: 400.0, refW: 4000, refH: 3000, dpi: 2.0);
            Assert.True(ViewportFrameMath.TryComputeFocalPinch(input, out FocalPinchResult r));
            Assert.Equal(0.0, r.PanX, 12);
        }

        [Fact]
        public void TryComputeFocalPinch_NormalizesADegenerateDpi()
        {
            var baseline = Pinch(startPanX: -100.0, startPanY: -50.0, cumulativeScale: 1.3);
            Assert.True(ViewportFrameMath.TryComputeFocalPinch(baseline, out FocalPinchResult expected));
            foreach (double bad in new[] { double.NaN, double.PositiveInfinity, 0.0, 0.05, 0.1, -2.0 })
            {
                Assert.True(ViewportFrameMath.TryComputeFocalPinch(
                    baseline with { DpiScale = bad }, out FocalPinchResult actual));
                Assert.Equal(expected.Zoom, actual.Zoom, 12);
                Assert.Equal(expected.DipScale, actual.DipScale, 12);
                Assert.Equal(expected.PanX, actual.PanX, 12);
                Assert.Equal(expected.PanY, actual.PanY, 12);
            }
        }

        [Fact]
        public void TryComputeFocalPinch_RejectsDegenerateInputs()
        {
            FocalPinchInput valid = Pinch();
            Assert.True(ViewportFrameMath.TryComputeFocalPinch(valid, out _));

            Assert.False(ViewportFrameMath.TryComputeFocalPinch(valid with { StartZoom = 0.0 }, out _));
            Assert.False(ViewportFrameMath.TryComputeFocalPinch(valid with { StartZoom = -1.0 }, out _));
            Assert.False(ViewportFrameMath.TryComputeFocalPinch(valid with { StartZoom = double.NaN }, out _));
            Assert.False(ViewportFrameMath.TryComputeFocalPinch(valid with { StartZoom = double.PositiveInfinity }, out _));
            Assert.False(ViewportFrameMath.TryComputeFocalPinch(valid with { StartZoom = double.NegativeInfinity }, out _));
            Assert.False(ViewportFrameMath.TryComputeFocalPinch(valid with { CumulativeScale = 0.0 }, out _));
            Assert.False(ViewportFrameMath.TryComputeFocalPinch(valid with { CumulativeScale = -1.0 }, out _));
            Assert.False(ViewportFrameMath.TryComputeFocalPinch(valid with { CumulativeScale = double.NaN }, out _));
            Assert.False(ViewportFrameMath.TryComputeFocalPinch(valid with { CumulativeScale = double.PositiveInfinity }, out _));
            Assert.False(ViewportFrameMath.TryComputeFocalPinch(valid with { CumulativeScale = double.NegativeInfinity }, out _));
            Assert.False(ViewportFrameMath.TryComputeFocalPinch(valid with { StartPanX = double.NaN }, out _));
            Assert.False(ViewportFrameMath.TryComputeFocalPinch(valid with { StartPanX = double.PositiveInfinity }, out _));
            Assert.False(ViewportFrameMath.TryComputeFocalPinch(valid with { StartPanY = double.NegativeInfinity }, out _));
            Assert.False(ViewportFrameMath.TryComputeFocalPinch(valid with { OriginX = double.NaN }, out _));
            Assert.False(ViewportFrameMath.TryComputeFocalPinch(valid with { OriginX = double.NegativeInfinity }, out _));
            Assert.False(ViewportFrameMath.TryComputeFocalPinch(valid with { OriginY = double.PositiveInfinity }, out _));
            Assert.False(ViewportFrameMath.TryComputeFocalPinch(valid with { ViewportWidthDip = 0.0 }, out _));
            Assert.False(ViewportFrameMath.TryComputeFocalPinch(valid with { ViewportHeightDip = 0.0 }, out _));
            Assert.False(ViewportFrameMath.TryComputeFocalPinch(valid with { ViewportHeightDip = -5.0 }, out _));
            Assert.False(ViewportFrameMath.TryComputeFocalPinch(valid with { ViewportWidthDip = double.NaN }, out _));
            Assert.False(ViewportFrameMath.TryComputeFocalPinch(valid with { ViewportHeightDip = double.NaN }, out _));
            Assert.False(ViewportFrameMath.TryComputeFocalPinch(valid with { ReferenceWidth = 0 }, out _));
            Assert.False(ViewportFrameMath.TryComputeFocalPinch(valid with { ReferenceWidth = -1 }, out _));
            Assert.False(ViewportFrameMath.TryComputeFocalPinch(valid with { ReferenceHeight = 0 }, out _));
            Assert.False(ViewportFrameMath.TryComputeFocalPinch(valid with { ReferenceHeight = -1 }, out _));
        }

        [Theory]
        // Zoom in, zoom out and a fractional step at DPI 1, then fractional
        // DPIs where the pan still lands exactly on the device-pixel grid.
        [InlineData(1.0, -100.0, -50.0, 2.0, 400.0, 300.0, 1.0, 2.0, 2.0, -600.0, -400.0)]
        [InlineData(1.0, -100.0, -50.0, 0.5, 100.0, 0.0, 1.0, 0.5, 0.5, 0.0, -25.0)]
        [InlineData(1.0, -100.0, -50.0, 1.5, 250.0, 300.0, 1.0, 1.5, 1.5, -275.0, -225.0)]
        [InlineData(2.0, -100.0, -64.0, 0.625, 0.0, 0.0, 2.0, 1.25, 0.625, -62.5, -40.0)]
        [InlineData(1.0, -100.0, -50.0, 1.25, 400.0, 300.0, 4.0, 1.25, 0.3125, -225.0, -137.5)]
        public void TryComputeFocalPinch_UnclampedEvents_KeepTheFocalPointAndTheExactTarget(
            double startZoom, double startPanX, double startPanY, double cumulativeScale,
            double originX, double originY, double dpiScale,
            double expectedZoom, double expectedDipScale,
            double expectedPanX, double expectedPanY)
        {
            FocalPinchInput input = Pinch(
                startZoom, startPanX, startPanY, cumulativeScale, originX, originY,
                vpW: 1000.0, vpH: 800.0, refW: 4000, refH: 3000, dpi: dpiScale);

            Assert.True(ViewportFrameMath.TryComputeFocalPinch(input, out FocalPinchResult result));

            Assert.Equal(expectedZoom, result.Zoom, 12);
            Assert.Equal(expectedDipScale, result.DipScale, 12);
            Assert.Equal(expectedPanX, result.PanX, 12);
            Assert.Equal(expectedPanY, result.PanY, 12);
            Assert.False(result.AtMinZoom);
            Assert.False(result.AtMaxZoom);
            AssertFocalInvariant(input, result);
        }

        [Fact]
        public void TryComputeFocalPinch_HighFitZoom_IsOneWay_OutwardStaysAtTheStart()
        {
            // A fit view at high DPI can sit above the nominal 6x maximum. The
            // gesture keeps its own 8x bound so its first event is the identity.
            var start = Pinch(startZoom: 8.0, startPanX: -1200.0, startPanY: -900.0,
                cumulativeScale: 1.0, originX: 500.0, originY: 400.0,
                vpW: 1000.0, vpH: 800.0, refW: 4000, refH: 3000, dpi: 2.0);

            Assert.True(ViewportFrameMath.TryComputeFocalPinch(start, out FocalPinchResult identity));
            Assert.Equal(8.0, identity.Zoom, 12);
            Assert.Equal(4.0, identity.DipScale, 12);
            Assert.Equal(-1200.0, identity.PanX);
            Assert.Equal(-900.0, identity.PanY);
            Assert.True(identity.AtMaxZoom);

            // Spreading further is pinned at the start zoom (not the nominal
            // 6x) and must not re-snap the pan.
            Assert.True(ViewportFrameMath.TryComputeFocalPinch(
                start with { CumulativeScale = 1.5 }, out FocalPinchResult outward));
            Assert.Equal(8.0, outward.Zoom, 12);
            Assert.Equal(-1200.0, outward.PanX);
            Assert.Equal(-900.0, outward.PanY);
            Assert.True(outward.AtMaxZoom);

            // Moving inward crosses the nominal maximum at exactly 6x...
            Assert.True(ViewportFrameMath.TryComputeFocalPinch(
                start with { CumulativeScale = 0.75 }, out FocalPinchResult atSix));
            Assert.Equal(6.0, atSix.Zoom, 12);
            Assert.Equal(-775.0, atSix.PanX, 12);
            Assert.Equal(-575.0, atSix.PanY, 12);
            // ...and is not held there: the one-way bound only pins the side
            // the gesture started beyond, not the whole gesture at 6x.
            Assert.True(ViewportFrameMath.TryComputeFocalPinch(
                start with { CumulativeScale = 0.5 }, out FocalPinchResult inward));
            Assert.Equal(4.0, inward.Zoom, 12);
            Assert.False(inward.AtMaxZoom);
            Assert.Equal(-350.0, inward.PanX, 12);
            Assert.Equal(-250.0, inward.PanY, 12);
        }

        [Fact]
        public void TryComputeFocalPinch_BelowTheRange_IsOneWay_ShrinkingStaysAtTheStart()
        {
            // 0.02x start: the nominal minimum is 0.05, the gesture keeps 0.02.
            var start = Pinch(startZoom: 0.02, startPanX: 480.0, startPanY: 390.0,
                cumulativeScale: 1.0, originX: 500.0, originY: 400.0);

            Assert.True(ViewportFrameMath.TryComputeFocalPinch(start, out FocalPinchResult identity));
            Assert.Equal(0.02, identity.Zoom, 12);
            Assert.Equal(480.0, identity.PanX, 12);
            Assert.Equal(390.0, identity.PanY, 12);
            Assert.True(identity.AtMinZoom);

            // Pinching in further is pinned at the start; the tiny image is
            // centred, so the pan is the identity too.
            Assert.True(ViewportFrameMath.TryComputeFocalPinch(
                start with { CumulativeScale = 0.5 }, out FocalPinchResult pinned));
            Assert.Equal(0.02, pinned.Zoom, 12);
            Assert.Equal(480.0, pinned.PanX, 12);
            Assert.Equal(390.0, pinned.PanY, 12);

            // Pinching out is free up to the nominal range.
            FocalPinchInput grown = start with { CumulativeScale = 100.0 };
            Assert.True(ViewportFrameMath.TryComputeFocalPinch(grown, out FocalPinchResult result));
            Assert.Equal(2.0, result.Zoom, 12);
            Assert.Equal(-1500.0, result.PanX, 12);
            Assert.Equal(-600.0, result.PanY, 12);
            AssertFocalInvariant(grown, result);
        }

        [Fact]
        public void TryComputeFocalPinch_FitLikeStart_MovesSmoothlyAfterTheIdentity()
        {
            // A fit-like applied view at DPI 2: 0.4 DIP scale (0.8x user zoom)
            // and the centred pan of a 4000x3000 image in a 1000x800 viewport.
            const double dpi = 2.0;
            const double startZoom = 0.8;
            const double startDip = 0.4;
            double startPanX = (1000.0 - 4000 * startDip) * 0.5;
            double startPanY = (800.0 - 3000 * startDip) * 0.5;
            var input = Pinch(startZoom: startZoom, startPanX: startPanX, startPanY: startPanY,
                cumulativeScale: 1.0, originX: 321.5, originY: 654.25,
                vpW: 1000.0, vpH: 800.0, refW: 4000, refH: 3000, dpi: dpi);

            Assert.True(ViewportFrameMath.TryComputeFocalPinch(input, out FocalPinchResult identity));
            Assert.Equal(startZoom, identity.Zoom, 12);
            Assert.Equal(startDip, identity.DipScale, 12);
            Assert.Equal(startPanX, identity.PanX);
            Assert.Equal(startPanY, identity.PanY);

            // Just past the identity the zoom follows the cumulative scale and
            // the pan follows the focal formula, not a re-derived fit view.
            Assert.True(ViewportFrameMath.TryComputeFocalPinch(
                input with { CumulativeScale = 1.01 }, out FocalPinchResult moved));
            Assert.Equal(startZoom * 1.01, moved.Zoom, 12);
            Assert.Equal(startDip * 1.01, moved.DipScale, 12);
            double expectedPanX = 321.5 - (321.5 - startPanX) * 1.01;
            double expectedPanY = 654.25 - (654.25 - startPanY) * 1.01;
            Assert.Equal(ViewportFrameMath.SnapPan(expectedPanX, dpi), moved.PanX, 12);
            Assert.Equal(ViewportFrameMath.SnapPan(expectedPanY, dpi), moved.PanY, 12);
            // The only deviation from the exact focal pan is one snap step.
            Assert.True(
                Math.Abs(expectedPanX - moved.PanX) <= 0.5 / dpi + 1e-9,
                $"X moved {moved.PanX - expectedPanX} DIP from the focal pan");
            Assert.True(
                Math.Abs(expectedPanY - moved.PanY) <= 0.5 / dpi + 1e-9,
                $"Y moved {moved.PanY - expectedPanY} DIP from the focal pan");
            // And the move is small: no jump to the fit pan or the edge.
            Assert.True(Math.Abs(moved.PanX - startPanX) < 20.0);
            Assert.True(Math.Abs(moved.PanY - startPanY) < 20.0);
        }

        [Fact]
        public void TryComputeFocalPinch_HonoursTheViewportCorners_AndClampsAnOutsideOriginToTheEdge()
        {
            var topLeft = Pinch(startPanX: -100.0, startPanY: -50.0, cumulativeScale: 2.0,
                originX: 0.0, originY: 0.0, refW: 4000, refH: 3000);
            Assert.True(ViewportFrameMath.TryComputeFocalPinch(topLeft, out FocalPinchResult tl));
            Assert.Equal(-200.0, tl.PanX, 12);
            Assert.Equal(-100.0, tl.PanY, 12);
            AssertFocalInvariant(topLeft, tl);

            var bottomRight = Pinch(startPanX: -100.0, startPanY: -50.0, cumulativeScale: 2.0,
                originX: 1000.0, originY: 800.0, refW: 4000, refH: 3000);
            Assert.True(ViewportFrameMath.TryComputeFocalPinch(bottomRight, out FocalPinchResult br));
            Assert.Equal(-1200.0, br.PanX, 12);
            Assert.Equal(-900.0, br.PanY, 12);
            AssertFocalInvariant(bottomRight, br);

            // An origin outside the viewport is exactly the edge origin, not a
            // differently-clamped extrapolation.
            Assert.True(ViewportFrameMath.TryComputeFocalPinch(
                topLeft with { OriginX = -500.0, OriginY = -500.0 }, out FocalPinchResult clampedTl));
            Assert.Equal(tl, clampedTl);
            Assert.True(ViewportFrameMath.TryComputeFocalPinch(
                bottomRight with { OriginX = 5000.0, OriginY = 5000.0 }, out FocalPinchResult clampedBr));
            Assert.Equal(br, clampedBr);
        }

        [Fact]
        public void TryComputeFocalPinch_AtDpiOneAndAQuarter_SnapsToDevicePixels_AndIsIdempotent()
        {
            const double dpi = 1.25;
            var input = Pinch(startZoom: 2.0, startPanX: -100.0, startPanY: -64.0,
                cumulativeScale: 1.25, originX: 400.0, originY: 300.0,
                vpW: 1000.0, vpH: 800.0, refW: 4000, refH: 3000, dpi: dpi);

            Assert.True(ViewportFrameMath.TryComputeFocalPinch(input, out FocalPinchResult r));

            Assert.Equal(2.5, r.Zoom, 12);
            Assert.Equal(2.0, r.DipScale, 12);
            // -281.25 device px rounds away from zero to -281 -> -224.8 DIP;
            // -193.75 rounds to -194 -> -155.2 DIP.
            Assert.Equal(-224.8, r.PanX, 12);
            Assert.Equal(-155.2, r.PanY, 12);
            Assert.Equal(
                0.0, r.PanX * dpi - Math.Round(r.PanX * dpi, MidpointRounding.AwayFromZero), 12);
            Assert.Equal(
                0.0, r.PanY * dpi - Math.Round(r.PanY * dpi, MidpointRounding.AwayFromZero), 12);
            Assert.Equal(r.PanX, ViewportFrameMath.SnapPan(r.PanX, dpi), 12);
            Assert.Equal(r.PanY, ViewportFrameMath.SnapPan(r.PanY, dpi), 12);
            Assert.Equal(
                r.PanX, ViewportFrameMath.SnapPan(ViewportFrameMath.SnapPan(r.PanX, dpi), dpi), 12);
            Assert.Equal(
                r.PanY, ViewportFrameMath.SnapPan(ViewportFrameMath.SnapPan(r.PanY, dpi), dpi), 12);

            // Feeding the snapped target back as the start is a fixed point.
            Assert.True(ViewportFrameMath.TryComputeFocalPinch(
                input with { StartZoom = r.Zoom, StartPanX = r.PanX, StartPanY = r.PanY, CumulativeScale = 1.0 },
                out FocalPinchResult again));
            Assert.Equal(r.PanX, again.PanX, 12);
            Assert.Equal(r.PanY, again.PanY, 12);
        }
    }
}

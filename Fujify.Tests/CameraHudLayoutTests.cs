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
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Fujify.Controls;
using Fujify.Services.Camera;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Headless coverage for the rotate-layout landscape camera HUD. The live viewfinder stays
    /// upright outside the rotation and shows the selected aspect fitted inside the window (no crop);
    /// the HUD overlay is laid out at portrait bounds and rotated -90 degrees (counter-clockwise) so
    /// it covers the window exactly; label-bearing elements are counter-rotated upright with the top
    /// icons stacked into a vertical column; the Photo/Video switch and the shutter keep the layout
    /// rotation; the recipe/expert sheets are capped to the band after the top-bar strip; and the
    /// LUT rail is a screen-space vertical scroller (normal unrotated input) whose chips are
    /// width-limited and wrap. These encode the failure modes this layout regressed from: a rotated
    /// or cropped viewfinder, a HUD hidden inside a portrait-clipped host, a rail whose input axis
    /// was rotated, overflowing sheets, and a horizontal action row.
    /// </summary>
    [Trait("Category", "Fast")]
    public sealed class CameraHudLayoutTests
    {
        private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

        private static string PhotoCameraViewAxamlPath =>
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
                "..", "..", "..", "..", "Fujify", "Views", "PhotoCameraView.axaml"));

        private static XDocument LoadCameraViewAxaml()
        {
            string path = PhotoCameraViewAxamlPath;
            Assert.True(File.Exists(path), $"camera view markup not found at {path}");
            return XDocument.Load(path);
        }

        private static XElement FindByName(XDocument doc, string name) =>
            doc.Descendants().Single(e => (string?)e.Attribute(Xaml + "Name") == name);

        private static string ClassesOf(XElement element) => (string?)element.Attribute("Classes") ?? "";

        // ---- Axis/threshold and pure rotation geometry --------------------------------

        [Theory]
        [InlineData(2400, 1080, true)]
        [InlineData(1920, 1080, true)]
        [InlineData(1440, 1080, true)]
        [InlineData(1080, 2400, false)]
        [InlineData(1200, 1080, false)]
        [InlineData(0, 1080, false)]
        [InlineData(1920, 0, false)]
        public void IsLandscape_UsesAspectThreshold_AndRejectsUnmeasuredBounds(double width, double height, bool expected)
        {
            Assert.Equal(expected, CameraHudLayout.IsLandscape(width, height));
        }

        [Fact]
        public void RotationDirection_IsCounterClockwise_SoTopBarGoesLeftAndShutterRight()
        {
            Assert.Equal(-90.0, CameraHudLayout.LandscapeHudRotationAngle);
            Assert.Equal(90.0, CameraHudLayout.UprightCounterRotationAngle);

            const double hostW = 2400, hostH = 1080, left = 8, top = 12, right = 14, bottom = 12;
            var (childW, childH) = CameraHudLayout.ComputeRotatedChildSize(hostW, hostH, left, top, right, bottom);
            Assert.Equal(1080 - top - bottom, childW, 3);
            Assert.Equal(2400 - left - right, childH, 3);

            // Portrait top-left (back side) -> screen bottom-left; portrait top-right (PRO/Recipe) ->
            // screen top-left; portrait bottom edge (shutter deck) -> screen right edge.
            var topLeft = CameraHudLayout.TransformHudPoint(0, 0, hostH, left, bottom);
            var topRight = CameraHudLayout.TransformHudPoint(childW, 0, hostH, left, bottom);
            var bottomLeft = CameraHudLayout.TransformHudPoint(0, childH, hostH, left, bottom);
            var bottomRight = CameraHudLayout.TransformHudPoint(childW, childH, hostH, left, bottom);

            Assert.Equal(left, topLeft.X, 3);
            Assert.Equal(hostH - bottom, topLeft.Y, 3);
            Assert.Equal(left, topRight.X, 3);
            Assert.Equal(top, topRight.Y, 3);
            Assert.Equal(hostW - right, bottomLeft.X, 3);
            Assert.Equal(top, bottomRight.Y, 3);
        }

        [Theory]
        [InlineData(2400, 1080)]
        [InlineData(1920, 1080)]
        [InlineData(1440, 1080)]
        public void RotatedMatrix_MapsTheOverlayRectExactlyOntoTheWindow(double hostW, double hostH)
        {
            const double left = 8, top = 12, right = 14, bottom = 12;
            var (childW, childH) = CameraHudLayout.ComputeRotatedChildSize(hostW, hostH, left, top, right, bottom);
            var (m11, m12, m21, m22, m31, m32) = CameraHudLayout.ComputeRotatedMatrix(hostH, left, bottom);
            var matrix = new Matrix(m11, m12, m21, m22, m31, m32);

            var aabb = new Rect(0, 0, childW, childH).TransformToAABB(matrix);
            Assert.Equal(left, aabb.X, 3);
            Assert.Equal(top, aabb.Y, 3);
            Assert.Equal(hostW - left - right, aabb.Width, 3);
            Assert.Equal(hostH - top - bottom, aabb.Height, 3);
        }

        // ---- Real host control: measure/arrange cover the window ----------------------

        [Theory]
        [InlineData(2400, 1080)]
        [InlineData(1920, 1080)]
        [InlineData(1440, 1080)]
        public void RotationHost_LaysTheHudOutAtPortraitBounds_AndCoversTheWindow(double hostW, double hostH)
        {
            var hud = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto") };
            var host = new CameraHudRotationHost
            {
                IsRotated = true,
                Padding = new Thickness(8, 12, 14, 12),
                Child = hud
            };

            host.Measure(new Size(hostW, hostH));
            host.Arrange(new Rect(0, 0, hostW, hostH));

            Assert.Equal(hostW, host.DesiredSize.Width, 3);
            Assert.Equal(hostH, host.DesiredSize.Height, 3);
            Assert.Equal(hostH - 12 - 12, hud.Bounds.Width, 3);
            Assert.Equal(hostW - 8 - 14, hud.Bounds.Height, 3);

            var transform = Assert.IsType<MatrixTransform>(hud.RenderTransform);
            var aabb = new Rect(hud.Bounds.Size).TransformToAABB(transform.Matrix);
            Assert.Equal(8, aabb.X, 3);
            Assert.Equal(12, aabb.Y, 3);
            Assert.Equal(hostW - 8 - 14, aabb.Width, 3);
            Assert.Equal(hostH - 12 - 12, aabb.Height, 3);
        }

        [Fact]
        public void RotationHost_PortraitClearsTheRotation_AndPadsLikeAMargin()
        {
            var hud = new Grid();
            var host = new CameraHudRotationHost
            {
                IsRotated = false,
                Padding = new Thickness(12, 6, 12, 14),
                Child = hud
            };

            host.Measure(new Size(1080, 2400));
            host.Arrange(new Rect(0, 0, 1080, 2400));

            Assert.Null(hud.RenderTransform);
            Assert.Equal(12, hud.Bounds.X, 3);
            Assert.Equal(6, hud.Bounds.Y, 3);
            Assert.Equal(1080 - 12 - 12, hud.Bounds.Width, 3);
            Assert.Equal(2400 - 6 - 14, hud.Bounds.Height, 3);
        }

        // ---- Representative HUD: every element inside the window, right side, upright --

        private sealed class RepresentativeHud
        {
            public required CameraHudRotationHost Host { get; init; }
            public required Grid Hud { get; init; }
            public required Control Back { get; init; }
            public required Control Actions { get; init; }
            public required Control CentreSheet { get; init; }
            public required Control Shutter { get; init; }
            public required Control ModeSwitch { get; init; }
            public required Control LensRow { get; init; }
            public required Control LensChip { get; init; }
            public required Control Gallery { get; init; }
            public required Control Flip { get; init; }
        }

        /// <summary>Stand-in for the centre sheet's viewport: fills its available size, like the
        /// real ScrollViewer does inside the swapped (upright) measurement.</summary>
        private sealed class FillPanel : Panel
        {
            protected override Size MeasureOverride(Size availableSize) => availableSize;
        }

        private const double RepresentativeBarStrip = 104;
        private const double RepresentativeDeckStrip = 120;
        private const double RepresentativeRailWidth = 88;

        /// <summary>Landscape sheet cap the view applies to the centre panels host (see
        /// PhotoCameraView.UpdateScreenSpaceChrome): the window width minus both insets, the left
        /// top-bar strip, the right deck strip, the screen-space LUT rail and a small gap.</summary>
        private static double ComputeSheetBand(double hostW) =>
            Math.Max(200, hostW - 8 - 14 - RepresentativeBarStrip - RepresentativeDeckStrip - RepresentativeRailWidth - 6);

        /// <summary>
        /// A headless stand-in for the camera HUD that mirrors the view's row structure, element sizes
        /// and upright wrappers (ScrollViewers are replaced by plain panels because templated controls
        /// need a theme that headless tests do not load; the row/wrapper geometry is unchanged). The
        /// screen-space LUT rail lives outside the rotated host and is covered by the markup tests.
        /// </summary>
        private static RepresentativeHud BuildRepresentativeHud(double hostW)
        {
            var host = new CameraHudRotationHost
            {
                IsRotated = true,
                Padding = new Thickness(8, 12, 14, 12)
            };
            var hud = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto") };

            // Top bar: back (36), centred badges (~226x17), PRO/Recipe/Options stacked vertically
            // (landscape style) at 32x32 each.
            Control Upright(Control child, VerticalAlignment vertical)
            {
                return new LayoutTransformControl
                {
                    LayoutTransform = new RotateTransform(90),
                    Child = child,
                    VerticalAlignment = vertical
                };
            }

            var back = new Border { Width = 36, Height = 36 };
            var backHost = Upright(back, VerticalAlignment.Top);
            var badges = new Border { Width = 226, Height = 17 };
            var badgesHost = Upright(badges, VerticalAlignment.Top);
            badgesHost.HorizontalAlignment = HorizontalAlignment.Center;
            var actions = new StackPanel { Orientation = Orientation.Vertical, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
            actions.Children.Add(new Border { Width = 32, Height = 32 });
            actions.Children.Add(new Border { Width = 32, Height = 32 });
            actions.Children.Add(new Border { Width = 32, Height = 32 });
            var actionsHost = Upright(actions, VerticalAlignment.Top);
            var bar = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), VerticalAlignment = VerticalAlignment.Top, Height = RepresentativeBarStrip };
            bar.Children.Add(backHost);
            Grid.SetColumn(badgesHost, 1); bar.Children.Add(badgesHost);
            Grid.SetColumn(actionsHost, 2); bar.Children.Add(actionsHost);
            Grid.SetRow(bar, 0); hud.Children.Add(bar);

            // Centre column: the recipe/expert sheets ride in an upright host that is flush after the
            // bar strip (screen left) and bottom-anchored, capped to the sheet band.
            var centre = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
            var sheetFill = new FillPanel { Children = { new Border { Height = 300 } } };
            var panels = new LayoutTransformControl
            {
                LayoutTransform = new RotateTransform(90),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                MaxHeight = ComputeSheetBand(hostW),
                Child = sheetFill
            };
            Grid.SetRow(panels, 0);
            centre.Children.Add(panels);
            var lensRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var lensChip = new Border { Width = 40, Height = 19 };
            var lensChipHost = new LayoutTransformControl { LayoutTransform = new RotateTransform(90), Child = lensChip };
            lensRow.Children.Add(lensChipHost);
            lensRow.Children.Add(new LayoutTransformControl { LayoutTransform = new RotateTransform(90), Child = new Border { Width = 40, Height = 19 } });
            lensRow.Children.Add(new LayoutTransformControl { LayoutTransform = new RotateTransform(90), Child = new Border { Width = 40, Height = 19 } });
            Grid.SetRow(lensRow, 1); centre.Children.Add(lensRow);
            Grid.SetRow(centre, 1); hud.Children.Add(centre);

            // Landscape rail band: the screen-space rail (outside this host) covers the strip the
            // in-HUD rail took; reserving it keeps the rotated lens row inboard of the rail.
            var railBand = new Panel { Height = RepresentativeRailWidth };
            Grid.SetRow(railBand, 2); hud.Children.Add(railBand);

            // Shutter deck: gallery / shutter / flip plus the Photo|Video switch (stays rotated).
            var deckGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,*"), Margin = new Thickness(10, 2, 10, 4) };
            var gallery = new Border { Width = 46, Height = 46, VerticalAlignment = VerticalAlignment.Center };
            var galleryHost = new LayoutTransformControl { LayoutTransform = new RotateTransform(90), Child = gallery, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
            deckGrid.Children.Add(galleryHost);
            var shutter = new Border { Width = 72, Height = 72, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(shutter, 1); deckGrid.Children.Add(shutter);
            var flip = new Border { Width = 46, Height = 46, VerticalAlignment = VerticalAlignment.Center };
            var flipHost = new LayoutTransformControl { LayoutTransform = new RotateTransform(90), Child = flip, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(flipHost, 2); deckGrid.Children.Add(flipHost);
            var modeSwitch = new Border { Width = 132, Height = 26, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var deck = new StackPanel { Spacing = 10, Margin = new Thickness(0, 10, 0, 0), Height = RepresentativeDeckStrip };
            deck.Children.Add(deckGrid);
            deck.Children.Add(modeSwitch);
            Grid.SetRow(deck, 3); hud.Children.Add(deck);

            host.Child = hud;
            return new RepresentativeHud
            {
                Host = host,
                Hud = hud,
                Back = back,
                Actions = actions,
                CentreSheet = sheetFill,
                Shutter = shutter,
                ModeSwitch = modeSwitch,
                LensRow = lensRow,
                LensChip = lensChip,
                Gallery = gallery,
                Flip = flip
            };
        }

        [Theory]
        [InlineData(2400, 1080)]
        [InlineData(1920, 1080)]
        [InlineData(1440, 1080)]
        public void RepresentativeHud_StaysInsideTheWindow_AtTheOwnerTargetSides(double hostW, double hostH)
        {
            var hud = BuildRepresentativeHud(hostW);
            hud.Host.Measure(new Size(hostW, hostH));
            hud.Host.Arrange(new Rect(0, 0, hostW, hostH));

            Rect ScreenRect(Control control)
            {
                var transform = control.TransformToVisual(hud.Host);
                Assert.NotNull(transform);
                return new Rect(control.Bounds.Size).TransformToAABB(transform!.Value);
            }

            void AssertInside(string name, Rect rect)
            {
                Assert.True(rect.X >= -0.5, $"{name} left edge {rect.X:0.#} outside window");
                Assert.True(rect.Y >= -0.5, $"{name} top edge {rect.Y:0.#} outside window");
                Assert.True(rect.Right <= hostW + 0.5, $"{name} right edge {rect.Right:0.#} outside window {hostW}");
                Assert.True(rect.Bottom <= hostH + 0.5, $"{name} bottom edge {rect.Bottom:0.#} outside window {hostH}");
            }

            var back = ScreenRect(hud.Back);
            var actions = ScreenRect(hud.Actions);
            var sheet = ScreenRect(hud.CentreSheet);
            var shutter = ScreenRect(hud.Shutter);
            var modeSwitch = ScreenRect(hud.ModeSwitch);
            var lensRow = ScreenRect(hud.LensRow);
            var lensChip = ScreenRect(hud.LensChip);
            var gallery = ScreenRect(hud.Gallery);
            var flip = ScreenRect(hud.Flip);

            foreach (var (name, rect) in new[]
                     {
                         ("back", back), ("actions", actions), ("sheet", sheet),
                         ("shutter", shutter), ("switch", modeSwitch),
                         ("lensRow", lensRow), ("lensChip", lensChip),
                         ("gallery", gallery), ("flip", flip)
                     })
            {
                AssertInside(name, rect);
            }

            // Owner target: actions column on the left edge, back bottom-left, sheet fitted inside
            // the band after the bar strip, shutter mid-right, switch on the outer right edge, zoom
            // row vertical on the right, gallery bottom-right, flip top-right.
            Assert.True(actions.X < hostW * 0.2 && actions.Y < hostH * 0.25, $"actions not top-left: {actions}");
            Assert.True(back.X < hostW * 0.2 && back.Bottom > hostH * 0.85, $"back not bottom-left: {back}");
            Assert.True(sheet.X >= 8 + RepresentativeBarStrip - 0.5, $"sheet starts under the bar strip: {sheet}");
            Assert.True(sheet.Width <= ComputeSheetBand(hostW) + 0.5, $"sheet width exceeds the band: {sheet}");
            Assert.True(shutter.X > hostW * 0.8, $"shutter not on the right: {shutter}");
            Assert.True(modeSwitch.Right > hostW - 40, $"switch not on the outer right edge: {modeSwitch}");
            Assert.True(lensRow.X > hostW * 0.7, $"zoom row not on the right: {lensRow}");
            Assert.True(lensRow.Right <= hostW - 14 - RepresentativeDeckStrip - RepresentativeRailWidth - 6,
                $"zoom row runs under the screen-space rail: {lensRow}");
            Assert.True(gallery.X > hostW * 0.8 && gallery.Y > hostH * 0.8, $"gallery not bottom-right: {gallery}");
            Assert.True(flip.X > hostW * 0.8 && flip.Y < hostH * 0.2, $"flip not top-right: {flip}");

            // Reading orientation: counter-rotated elements are upright; the top icons stack into a
            // vertical COLUMN; the switch keeps the layout rotation.
            Assert.True(actions.Height > actions.Width, $"actions not a vertical column: {actions}");
            Assert.True(lensRow.Height > lensRow.Width, $"zoom row not vertical: {lensRow}");
            Assert.True(lensChip.Width > lensChip.Height, $"lens chip not upright: {lensChip}");
            Assert.True(modeSwitch.Height > modeSwitch.Width, $"switch should keep the layout rotation: {modeSwitch}");
        }

        // ---- AXAML structural invariants ----------------------------------------------

        [Fact]
        public void ViewfinderLayer_IsSiblingOfTheRotatedHud_AndCarriesNoRotation()
        {
            var doc = LoadCameraViewAxaml();
            var viewfinder = FindByName(doc, "ViewfinderRootGrid");

            foreach (var ancestor in viewfinder.Ancestors())
            {
                Assert.False(
                    string.Equals((string?)ancestor.Attribute(Xaml + "Name"), "CameraHudRotationHost", StringComparison.Ordinal),
                    "the viewfinder must not be a descendant of the rotated HUD host");
                Assert.Null(ancestor.Attribute("RenderTransform"));
                Assert.Null(ancestor.Attribute("RenderTransformOrigin"));
                Assert.Null(ancestor.Attribute("LayoutTransform"));
            }

            Assert.DoesNotContain(viewfinder.Descendants(),
                e => e.Name.LocalName == "LayoutTransformControl");
            foreach (var rotate in viewfinder.Descendants().Where(e => e.Name.LocalName == "RotateTransform"))
            {
                string? angle = (string?)rotate.Attribute("Angle");
                bool isBound = angle != null && angle.Contains("Binding", StringComparison.Ordinal);
                Assert.True(isBound, $"unexpected fixed rotation in the viewfinder: {angle}");
            }

            // The HUD host exists and really contains the HUD overlay.
            var host = doc.Descendants().Single(e => e.Name.LocalName == "CameraHudRotationHost");
            var hud = FindByName(doc, "CameraHudOverlayGrid");
            Assert.Same(host, hud.Parent);
        }

        [Fact]
        public void HudHost_DoesNotClip_AndTheOverlayCarriesNoManualRotationOrSize()
        {
            var doc = LoadCameraViewAxaml();
            var host = doc.Descendants().Single(e => e.Name.LocalName == "CameraHudRotationHost");
            Assert.Null(host.Attribute("ClipToBounds"));

            var hud = FindByName(doc, "CameraHudOverlayGrid");
            Assert.Null(hud.Attribute("RenderTransform"));
            Assert.Null(hud.Attribute("RenderTransformOrigin"));
            Assert.Null(hud.Attribute("LayoutTransform"));
            Assert.Null(hud.Attribute("Width"));
            Assert.Null(hud.Attribute("Height"));
        }

        [Fact]
        public void LandscapeLutRail_IsAScreenSpaceVerticalScroller_OutsideTheRotatedHud()
        {
            var doc = LoadCameraViewAxaml();
            var host = doc.Descendants().Single(e => e.Name.LocalName == "CameraHudRotationHost");
            var rail = FindByName(doc, "CameraLutRailHost");

            // Screen-space input: the rail is not under the rotation and carries no transform.
            foreach (var ancestor in rail.Ancestors())
            {
                Assert.NotSame(host, ancestor);
                Assert.Null(ancestor.Attribute("RenderTransform"));
                Assert.Null(ancestor.Attribute("LayoutTransform"));
            }
            Assert.Null(rail.Attribute("RenderTransform"));
            Assert.Null(rail.Attribute("LayoutTransform"));
            Assert.DoesNotContain(rail.Descendants(), e => e.Name.LocalName == "LayoutTransformControl");
            Assert.DoesNotContain(rail.Descendants(), e => e.Name.LocalName == "RotateTransform");

            // Normal vertical scroller on the right edge.
            Assert.Equal("ScrollViewer", rail.Name.LocalName);
            Assert.Equal("Right", (string?)rail.Attribute("HorizontalAlignment"));
            Assert.Equal("Auto", (string?)rail.Attribute("VerticalScrollBarVisibility"));
            Assert.Equal("Disabled", (string?)rail.Attribute("HorizontalScrollBarVisibility"));

            // Vertical item flow and the shared chip template.
            var items = rail.Descendants().First(e => e.Name.LocalName == "ItemsControl");
            Assert.Contains("CameraLutChipTemplate", (string?)items.Attribute("ItemTemplate") ?? "");
            Assert.Contains(items.Descendants(), e =>
                e.Name.LocalName == "StackPanel" && (string?)e.Attribute("Orientation") == "Vertical");
        }

        [Fact]
        public void LandscapeRailBand_IsReservedInsideTheHud_SoTheZoomRowClearsTheScreenRail()
        {
            var doc = LoadCameraViewAxaml();
            var hud = FindByName(doc, "CameraHudOverlayGrid");
            var spacer = hud.Elements().Single(e =>
                e.Name.LocalName == "Panel" &&
                (string?)e.Attribute("Grid.Row") == "2" &&
                ((string?)e.Attribute("IsVisible") ?? "").Contains("IsLandscapeLayout", StringComparison.Ordinal));

            Assert.Contains("LutItemWidth", (string?)spacer.Attribute("Height") ?? "", StringComparison.Ordinal);
        }

        [Fact]
        public void LutChipTemplate_IsWidthLimitedAndWrapsLongTitles_WithoutRotation()
        {
            var doc = LoadCameraViewAxaml();
            var template = doc.Descendants().Single(e =>
                e.Name.LocalName == "DataTemplate" &&
                (string?)e.Attribute(Xaml + "Key") == "CameraLutChipTemplate");
            Assert.Equal("vm:CameraRailOption", (string?)template.Attribute(Xaml + "DataType"));

            // In screen space the chips are upright by construction: no rotation wrapper anywhere.
            Assert.DoesNotContain(template.Descendants(), e => e.Name.LocalName == "LayoutTransformControl");

            var chip = template.Descendants().First(e =>
                e.Name.LocalName == "Border" && ClassesOf(e).Contains("film-chip", StringComparison.Ordinal));
            string widthBinding = (string?)chip.Attribute("Width") ?? "";
            Assert.Contains("LutItemWidth", widthBinding, StringComparison.Ordinal);

            var title = chip.Descendants().Single(e =>
                e.Name.LocalName == "TextBlock" &&
                ((string?)e.Attribute("Text") ?? "").Contains("DisplayName", StringComparison.Ordinal));
            Assert.Equal("Wrap", (string?)title.Attribute("TextWrapping"));
        }

        [Fact]
        public void ViewfinderBox_FitsTheSelectedAspect_AndHostsThePreviewAndOverlays()
        {
            // The visible preview box is the frame (or its capture crop) aspect-fitted inside the
            // window: letterboxed/pillarboxed, never full-bleed, never stretched.
            var (w43, h43) = CameraHudLayout.ComputeViewfinderFitSize(2400, 1080, 1440, 1080, CameraAspectRatio.Standard43);
            Assert.Equal(1440, w43, 3);
            Assert.Equal(1080, h43, 3);
            Assert.True(w43 < 2400 - 1, "the landscape preview must not be full-bleed");

            var (w169, h169) = CameraHudLayout.ComputeViewfinderFitSize(2400, 1080, 1440, 1080, CameraAspectRatio.Widescreen169);
            Assert.Equal(1920, w169, 3);
            Assert.Equal(1080, h169, 3);
            Assert.Equal(16d / 9d, w169 / h169, 3);

            var (w11, h11) = CameraHudLayout.ComputeViewfinderFitSize(2400, 1080, 1440, 1080, CameraAspectRatio.Square11);
            Assert.Equal(1080, w11, 3);
            Assert.Equal(1080, h11, 3);

            // The camera reports its frame in sensor (portrait) orientation even on a landscape
            // display; the box must be normalized to the window orientation or it comes out
            // portrait (device regression: portrait preview in a landscape window).
            var (ws, hs) = CameraHudLayout.ComputeViewfinderFitSize(2400, 1080, 1080, 1440, CameraAspectRatio.Standard43);
            Assert.Equal(1440, ws, 3);
            Assert.Equal(1080, hs, 3);
            var (wsp, hsp) = CameraHudLayout.ComputeViewfinderFitSize(1080, 2400, 1440, 1080, CameraAspectRatio.Standard43);
            Assert.Equal(1080, wsp, 3);
            Assert.Equal(1440, hsp, 3);
            var (ws169, hs169) = CameraHudLayout.ComputeViewfinderFitSize(2400, 1080, 1080, 1440, CameraAspectRatio.Widescreen169);
            Assert.Equal(1920, ws169, 3);
            Assert.Equal(1080, hs169, 3);

            // Portrait keeps today's overlay math: 3:4 frame in a 1080x2400 window.
            var (wp, hp) = CameraHudLayout.ComputeViewfinderFitSize(1080, 2400, 1080, 1440, CameraAspectRatio.Standard43);
            Assert.Equal(1080, wp, 3);
            Assert.Equal(1440, hp, 3);

            Assert.Equal((0d, 1080d), CameraHudLayout.ComputeViewfinderFitSize(0, 1080, 1440, 1080, CameraAspectRatio.Standard43));
            Assert.Equal((2400d, 1080d), CameraHudLayout.ComputeViewfinderFitSize(2400, 1080, 0, 0, CameraAspectRatio.Standard43));

            // The GL surface and the framing overlays live inside the fitted box, which is inside
            // the unrotated viewfinder root.
            var doc = LoadCameraViewAxaml();
            var frameSlot = FindByName(doc, "ViewfinderFrameSlot");
            Assert.Null(frameSlot.Attribute("RenderTransform"));
            foreach (var ancestor in frameSlot.Ancestors())
            {
                Assert.NotEqual("CameraHudRotationHost", (string?)ancestor.Attribute(Xaml + "Name"));
            }
            Assert.Contains(frameSlot.Ancestors(), e => (string?)e.Attribute(Xaml + "Name") == "ViewfinderRootGrid");
            Assert.Contains(frameSlot.Descendants(), e => (string?)e.Attribute(Xaml + "Name") == "GpuViewfinderSlot");
            Assert.Contains(frameSlot.Descendants(), e => (string?)e.Attribute(Xaml + "Name") == "PreviewOverlayBox");
        }

        [Fact]
        public void TopActions_StackVerticallyOnlyInLandscape_WithoutALocalOrientation()
        {
            var doc = LoadCameraViewAxaml();
            var actions = doc.Descendants().Single(e =>
                e.Name.LocalName == "StackPanel" &&
                ClassesOf(e).Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("hud-actions", StringComparer.Ordinal));

            // A local Orientation would beat the landscape style setter, keeping the icons a row.
            Assert.Null(actions.Attribute("Orientation"));
            Assert.Null(actions.Attribute("Spacing"));

            XElement Style(string selector) => doc.Descendants().Single(e =>
                e.Name.LocalName == "Style" && (string?)e.Attribute("Selector") == selector);

            Assert.Contains(Style("StackPanel.hud-actions").Elements(), setter =>
                (string?)setter.Attribute("Property") == "Orientation" && (string?)setter.Attribute("Value") == "Horizontal");
            Assert.Contains(Style("Grid#CameraHudOverlayGrid.landscape StackPanel.hud-actions").Elements(), setter =>
                (string?)setter.Attribute("Property") == "Orientation" && (string?)setter.Attribute("Value") == "Vertical");
        }

        // ---- LUT width rule (VM binding) ----------------------------------------------

        [Fact]
        public void LutItemWidth_IsLimitedOnlyInLandscape()
        {
            Assert.True(double.IsNaN(CameraHudLayout.ComputeLutItemWidth(isLandscape: false)));
            Assert.Equal(CameraHudLayout.LandscapeLutItemWidth, CameraHudLayout.ComputeLutItemWidth(isLandscape: true));
            Assert.InRange(CameraHudLayout.LandscapeLutItemWidth, 40, 160);

            string tempDir = Path.Combine(Path.GetTempPath(), "FujifyHudLayoutTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var vm = new PhotoCameraViewModel(
                    catalogService: new PhotoCatalogService(Path.Combine(tempDir, "catalog.json"), persistToDisk: false),
                    lutService: new OfficialLutService(tempDir));

                Assert.True(double.IsNaN(vm.LutItemWidth));

                var changed = new List<string?>();
                vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
                vm.IsLandscapeLayout = true;

                Assert.Equal(CameraHudLayout.LandscapeLutItemWidth, vm.LutItemWidth);
                Assert.Contains(nameof(PhotoCameraViewModel.LutItemWidth), changed);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        // ---- Preview rect: one geometry for frame slot, GPU surface, overlay and grids ----

        [Fact]
        public void PreviewRect_Portrait1080x2400_FitsA4x3FrameTopAlignedAboveTheChromeBand()
        {
            const double windowW = 1080, windowH = 2400, safeAreaTop = 96, chromeBand = 320;
            var preview = CameraHudLayout.ComputePreviewRect(
                windowW, windowH, 1080, 1440, CameraAspectRatio.Standard43, safeAreaTop, chromeBand);

            Assert.Equal(0, preview.X, 3);
            Assert.Equal(safeAreaTop + CameraHudLayout.PortraitPreviewTopGap, preview.Y, 3);
            Assert.Equal(1080, preview.Width, 3);
            Assert.Equal(1440, preview.Height, 3);
            Assert.True(
                preview.Bottom <= windowH - chromeBand - CameraHudLayout.PortraitPreviewBottomGap + 0.001,
                $"portrait preview bottom {preview.Bottom} runs into the bottom chrome band");

            // A landscape-reported sensor frame is normalised to the portrait window.
            Assert.Equal(preview, CameraHudLayout.ComputePreviewRect(
                windowW, windowH, 1440, 1080, CameraAspectRatio.Standard43, safeAreaTop, chromeBand));

            // Rule-of-thirds columns split WIDTH and rows split HEIGHT (not the swapped pair).
            double columnWidth = preview.Width / 3.0;
            double rowHeight = preview.Height / 3.0;
            Assert.Equal(360, columnWidth, 3);
            Assert.Equal(480, rowHeight, 3);
            Assert.Equal(preview.X + columnWidth, preview.X + preview.Width / 3.0, 6);
            Assert.Equal(preview.Y + rowHeight, preview.Y + preview.Height / 3.0, 6);
            Assert.NotEqual(preview.Height / 3.0, columnWidth);
            Assert.NotEqual(preview.Width / 3.0, rowHeight);
        }

        [Fact]
        public void PreviewRect_PortraitTopBand_PushesBelowTheBarAndAspectFitFollowsTheShrunkHeight()
        {
            const double windowW = 1080, windowH = 2400, safeAreaTop = 96, chromeBand = 320;
            const double topBarBottom = 180;

            // The measured top bar sits below the safe area: the preview starts at its bottom + gap.
            var preview = CameraHudLayout.ComputePreviewRect(
                windowW, windowH, 1080, 1440, CameraAspectRatio.Standard43, safeAreaTop, chromeBand,
                topBarBottom);
            Assert.Equal(topBarBottom + CameraHudLayout.PortraitPreviewTopGap, preview.Y, 3);
            Assert.True(preview.Y >= topBarBottom + CameraHudLayout.PortraitPreviewTopGap - 0.001,
                "the preview must start below the measured top bar");
            Assert.Equal(1080, preview.Width, 3);
            Assert.Equal(1440, preview.Height, 3);
            Assert.True(preview.Bottom <= windowH - chromeBand - CameraHudLayout.PortraitPreviewBottomGap + 0.001);

            // A top band that leaves less height than the full-width 4:3 fit shrinks both dimensions
            // while keeping the aspect ratio and the same bottom anchor.
            const double tallBarBottom = 900;
            var shrunk = CameraHudLayout.ComputePreviewRect(
                windowW, windowH, 1080, 1440, CameraAspectRatio.Standard43, safeAreaTop, chromeBand,
                tallBarBottom);
            Assert.Equal(tallBarBottom + CameraHudLayout.PortraitPreviewTopGap, shrunk.Y, 3);
            Assert.Equal(windowH - chromeBand - CameraHudLayout.PortraitPreviewBottomGap, shrunk.Bottom, 3);
            Assert.Equal(1080d / 1440d, shrunk.Width / shrunk.Height, 6);
            Assert.True(shrunk.Width < windowW, "the aspect-fit width must follow the capped height");
            Assert.Equal((windowW - shrunk.Width) / 2.0, shrunk.X, 3);

            // The parameter is optional: 0 keeps the safe-area fallback and old callers compile.
            var fallback = CameraHudLayout.ComputePreviewRect(
                windowW, windowH, 1080, 1440, CameraAspectRatio.Standard43, safeAreaTop, chromeBand);
            Assert.Equal(safeAreaTop + CameraHudLayout.PortraitPreviewTopGap, fallback.Y, 3);
            Assert.Equal(fallback, CameraHudLayout.ComputePreviewRect(
                windowW, windowH, 1080, 1440, CameraAspectRatio.Standard43, safeAreaTop, chromeBand, 0));

            // A band that ends above the safe area never pulls the preview upward.
            Assert.Equal(fallback.Y, CameraHudLayout.ComputePreviewRect(
                windowW, windowH, 1080, 1440, CameraAspectRatio.Standard43, safeAreaTop, chromeBand,
                safeAreaTop - 40).Y, 3);

            // Landscape ignores the portrait top band entirely.
            var landscape = CameraHudLayout.ComputePreviewRect(
                2400, 1080, 1440, 1080, CameraAspectRatio.Standard43, safeAreaTop, chromeBand);
            Assert.Equal(landscape, CameraHudLayout.ComputePreviewRect(
                2400, 1080, 1440, 1080, CameraAspectRatio.Standard43, safeAreaTop, chromeBand, 500));
        }

        [Fact]
        public void PreviewRect_Landscape2400x1080_StaysTheCentredAspectFitBox_AndThirdsUseSwappedOrientation()
        {
            var preview = CameraHudLayout.ComputePreviewRect(
                2400, 1080, 1440, 1080, CameraAspectRatio.Standard43, 96, 320);
            Assert.Equal(480, preview.X, 3);
            Assert.Equal(0, preview.Y, 3);
            Assert.Equal(1440, preview.Width, 3);
            Assert.Equal(1080, preview.Height, 3);

            // Portrait insets/chrome are ignored in landscape; the box is the same fit as before.
            var fit = CameraHudLayout.ComputeViewfinderFitSize(
                2400, 1080, 1440, 1080, CameraAspectRatio.Standard43);
            Assert.Equal(fit.Width, preview.Width, 6);
            Assert.Equal(fit.Height, preview.Height, 6);

            Assert.Equal(480, preview.Width / 3.0, 3);
            Assert.Equal(360, preview.Height / 3.0, 3);
            Assert.Equal(preview.X + 480, preview.X + preview.Width / 3.0, 6);
            Assert.Equal(preview.Y + 360, preview.Y + preview.Height / 3.0, 6);

            // A portrait-reported sensor frame is swapped to the landscape window.
            Assert.Equal(preview, CameraHudLayout.ComputePreviewRect(
                2400, 1080, 1080, 1440, CameraAspectRatio.Standard43));
        }

        [Fact]
        public void PreviewRect_CroppedAspect_KeepsTheCropRatioInsideTheCappedPortraitHeight()
        {
            // 16:9 on a 3:4 portrait sensor frame centre-crops to 9:16 (810x1440). With a tall
            // enough bottom chrome band the capped height shortens the width proportionally.
            var preview = CameraHudLayout.ComputePreviewRect(
                1080, 2400, 1080, 1440, CameraAspectRatio.Widescreen169, 96, 500);
            Assert.Equal(96 + CameraHudLayout.PortraitPreviewTopGap, preview.Y, 3);
            Assert.Equal(1788, preview.Height, 3);
            Assert.Equal(1788d * 810d / 1440d, preview.Width, 3);
            Assert.Equal((1080 - preview.Width) / 2.0, preview.X, 3);
            Assert.Equal(810d / 1440d, preview.Width / preview.Height, 6);
            Assert.Equal(2400 - 500 - CameraHudLayout.PortraitPreviewBottomGap, preview.Bottom, 3);

            // Landscape cropped aspect stays centred: 16:9 fills 2400x1080 as 1920x1080.
            var landscape = CameraHudLayout.ComputePreviewRect(
                2400, 1080, 1440, 1080, CameraAspectRatio.Widescreen169);
            Assert.Equal(240, landscape.X, 3);
            Assert.Equal(0, landscape.Y, 3);
            Assert.Equal(1920, landscape.Width, 3);
            Assert.Equal(1080, landscape.Height, 3);
        }

        [Fact]
        public void PreviewRect_DrivesFrameSlotGpuOverlayAndGridContainerToTheSameRect()
        {
            const double windowW = 1080, windowH = 2400, safeAreaTop = 96, chromeBand = 320;
            const double topBarBottom = 180;
            var preview = CameraHudLayout.ComputePreviewRect(
                windowW, windowH, 1080, 1440, CameraAspectRatio.Standard43, safeAreaTop, chromeBand,
                topBarBottom);
            Assert.Equal(topBarBottom + CameraHudLayout.PortraitPreviewTopGap, preview.Y, 3);

            // Mirror the view's hierarchy: frame slot at the preview rect, GPU surface and overlay
            // box filling it, grid container inside the overlay box. All read the same rect.
            var root = new Grid { Width = windowW, Height = windowH, ClipToBounds = true };
            var frameSlot = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(preview.X, preview.Y, 0, 0),
                Width = preview.Width,
                Height = preview.Height,
                ClipToBounds = true
            };
            var gpuSurface = new Panel { Width = preview.Width, Height = preview.Height };
            frameSlot.Children.Add(gpuSurface);
            var overlayBox = new Grid
            {
                Width = preview.Width,
                Height = preview.Height,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var gridContainer = new Grid { Width = preview.Width, Height = preview.Height };
            overlayBox.Children.Add(gridContainer);
            frameSlot.Children.Add(overlayBox);
            root.Children.Add(frameSlot);

            root.Measure(new Size(windowW, windowH));
            root.Arrange(new Rect(0, 0, windowW, windowH));

            Rect BoundsInRoot(Control control)
            {
                var transform = control.TransformToVisual(root);
                Assert.NotNull(transform);
                return new Rect(control.Bounds.Size).TransformToAABB(transform!.Value);
            }

            var layers = new[]
            {
                BoundsInRoot(frameSlot), BoundsInRoot(gpuSurface),
                BoundsInRoot(overlayBox), BoundsInRoot(gridContainer)
            };
            foreach (var layer in layers)
            {
                Assert.Equal(preview.X, layer.X, 3);
                Assert.Equal(preview.Y, layer.Y, 3);
                Assert.Equal(preview.Width, layer.Width, 3);
                Assert.Equal(preview.Height, layer.Height, 3);
            }
        }

        // ---- Owner-directed layout invariants: lens gap, safe histogram, upright portrait grids ----

        [Fact]
        public void PortraitFilmRail_HasAnEightDipTopGap_AndLandscapeRailIsUntouched()
        {
            var doc = LoadCameraViewAxaml();
            var rail = FindByName(doc, "PortraitLutRail");
            Assert.Equal("ScrollViewer", rail.Name.LocalName);
            Assert.Contains("hud-lut", ClassesOf(rail).Split(' ', StringSplitOptions.RemoveEmptyEntries));
            Assert.Equal("2", (string?)rail.Attribute("Grid.Row"));
            string[] parts = ((string?)rail.Attribute("Margin") ?? "").Split(',');
            Assert.Equal(4, parts.Length);
            Assert.Equal(8, double.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture), 3);
            Assert.Equal(0, double.Parse(parts[3], System.Globalization.CultureInfo.InvariantCulture), 3);

            var landscapeRail = FindByName(doc, "CameraLutRailHost");
            Assert.Null(landscapeRail.Attribute("Margin"));
            Assert.Equal("Right", (string?)landscapeRail.Attribute("HorizontalAlignment"));
            Assert.Equal("0", (string?)landscapeRail.Attribute("Grid.Row"));
        }

        [Fact]
        public void Histogram_SitsInTheHudTopBarBelowTheControls_AndRequiresBothVisibilityInputs()
        {
            var doc = LoadCameraViewAxaml();
            var polygon = doc.Descendants().Single(e =>
                e.Name.LocalName == "Polygon" &&
                ((string?)e.Attribute("Points") ?? "").Contains("HistLumaPoints", StringComparison.Ordinal));
            var border = polygon.Ancestors().First(e => e.Name.LocalName == "Border");

            Assert.Contains(border.Ancestors(), e => (string?)e.Attribute(Xaml + "Name") == "CameraHudTopBar");
            Assert.Contains(border.Ancestors(), e => (string?)e.Attribute(Xaml + "Name") == "CameraHudOverlayGrid");
            Assert.DoesNotContain(border.Ancestors(), e => (string?)e.Attribute(Xaml + "Name") == "PreviewOverlayBox");

            var rowHost = border.Parent;
            Assert.NotNull(rowHost);
            Assert.Equal("1", (string?)rowHost!.Attribute("Grid.Row"));
            Assert.Equal("3", (string?)rowHost.Attribute("Grid.ColumnSpan"));
            var topBar = FindByName(doc, "CameraHudTopBar");
            Assert.Equal("Auto,Auto", (string?)topBar.Attribute("RowDefinitions"));

            var visibility = border.Elements().Single(e => e.Name.LocalName == "Border.IsVisible");
            var multi = visibility.Elements().Single(e => e.Name.LocalName == "MultiBinding");
            Assert.Contains("BoolConverters.And", (string?)multi.Attribute("Converter") ?? "",
                StringComparison.Ordinal);
            string[] paths = multi.Elements()
                .Where(e => e.Name.LocalName == "Binding")
                .Select(e => (string?)e.Attribute("Path") ?? "")
                .ToArray();
            Assert.Contains("ShowHistogram", paths);
            Assert.Contains("HasHistogramData", paths);
        }

        [Fact]
        public void FramingGridContainer_IsInTheUnrotatedViewfinder_AndSplitsThirds()
        {
            var doc = LoadCameraViewAxaml();
            var gridContainer = FindByName(doc, "FramingGridContainer");
            var viewfinder = FindByName(doc, "ViewfinderRootGrid");
            var previewBox = FindByName(doc, "PreviewOverlayBox");

            Assert.Contains(gridContainer.Ancestors(), e => ReferenceEquals(e, viewfinder));
            Assert.Contains(gridContainer.Ancestors(), e => ReferenceEquals(e, previewBox));
            Assert.DoesNotContain(gridContainer.Ancestors(), e =>
                (string?)e.Attribute(Xaml + "Name") == "CameraHudRotationHost");
            Assert.Null(gridContainer.Attribute("RenderTransform"));
            Assert.Null(gridContainer.Attribute("RenderTransformOrigin"));
            Assert.Null(gridContainer.Attribute("LayoutTransform"));
            Assert.DoesNotContain(gridContainer.Descendants(), e =>
                e.Name.LocalName is "RotateTransform" or "LayoutTransformControl");

            var thirds = gridContainer.Elements().Single(e =>
                ((string?)e.Attribute("IsVisible") ?? "").Contains("ShowGridThirds", StringComparison.Ordinal));
            Assert.Equal("*,*,*", (string?)thirds.Attribute("ColumnDefinitions"));
            Assert.Equal("*,*,*", (string?)thirds.Attribute("RowDefinitions"));
        }
    }
}

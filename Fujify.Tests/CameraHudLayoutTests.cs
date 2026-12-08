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
    /// Headless coverage for the rotate-layout landscape camera HUD. The live viewfinder must never
    /// take part in the rotation; the HUD overlay is laid out at portrait bounds and rotated -90
    /// degrees (counter-clockwise) so it covers the window exactly; label-bearing elements are
    /// counter-rotated upright; the Photo/Video switch and the shutter keep the layout rotation; and
    /// the LUT chips are width-limited and wrap. These encode the failure modes of the previous
    /// rotate-layout attempt (rotated/clipped viewfinder, HUD hidden inside a portrait-clipped host,
    /// stretched elements): the AXAML invariants fail on that markup and the layout invariants fail
    /// on a center-pivot or manual-size rotation.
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
            public required Control Shutter { get; init; }
            public required Control ModeSwitch { get; init; }
            public required Control LutChip { get; init; }
            public required Control LensRow { get; init; }
            public required Control LensChip { get; init; }
            public required Control Gallery { get; init; }
            public required Control Flip { get; init; }
        }

        /// <summary>
        /// A headless stand-in for the camera HUD that mirrors the view's row structure, element sizes
        /// and upright wrappers (ScrollViewers are replaced by plain panels because templated controls
        /// need a theme that headless tests do not load; the row/wrapper geometry is unchanged).
        /// </summary>
        private static RepresentativeHud BuildRepresentativeHud()
        {
            var host = new CameraHudRotationHost
            {
                IsRotated = true,
                Padding = new Thickness(8, 12, 14, 12)
            };
            var hud = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto") };

            // Top bar: back (36), centred badges (~226x17), PRO/Recipe/Options (3x32).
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
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            actions.Children.Add(new Border { Width = 32, Height = 32 });
            actions.Children.Add(new Border { Width = 32, Height = 32 });
            actions.Children.Add(new Border { Width = 32, Height = 32 });
            var actionsHost = Upright(actions, VerticalAlignment.Top);
            var bar = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), VerticalAlignment = VerticalAlignment.Top };
            bar.Children.Add(backHost);
            Grid.SetColumn(badgesHost, 1); bar.Children.Add(badgesHost);
            Grid.SetColumn(actionsHost, 2); bar.Children.Add(actionsHost);
            Grid.SetRow(bar, 0); hud.Children.Add(bar);

            // Centre column: upright panels stand-in, lens row stays at the layout rotation with
            // upright chips.
            var centre = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
            var panels = new LayoutTransformControl
            {
                LayoutTransform = new RotateTransform(90),
                Child = new Border { MinWidth = 200, MinHeight = 100 }
            };
            centre.Children.Add(panels);
            var lensRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var lensChip = new Border { Width = 40, Height = 19 };
            var lensChipHost = new LayoutTransformControl { LayoutTransform = new RotateTransform(90), Child = lensChip };
            lensRow.Children.Add(lensChipHost);
            lensRow.Children.Add(new LayoutTransformControl { LayoutTransform = new RotateTransform(90), Child = new Border { Width = 40, Height = 19 } });
            lensRow.Children.Add(new LayoutTransformControl { LayoutTransform = new RotateTransform(90), Child = new Border { Width = 40, Height = 19 } });
            Grid.SetRow(lensRow, 1); centre.Children.Add(lensRow);
            Grid.SetRow(centre, 1); hud.Children.Add(centre);

            // Film-simulation rail: container keeps the layout rotation, chip is upright + width 88.
            var rail = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            var lutChip = new Border { Width = CameraHudLayout.LandscapeLutItemWidth, Height = 45 };
            var lutChipHost = new LayoutTransformControl { LayoutTransform = new RotateTransform(90), Child = lutChip };
            rail.Children.Add(lutChipHost);
            Grid.SetRow(rail, 2); hud.Children.Add(rail);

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
            var deck = new StackPanel { Spacing = 10, Margin = new Thickness(0, 10, 0, 0) };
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
                Shutter = shutter,
                ModeSwitch = modeSwitch,
                LutChip = lutChip,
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
            var hud = BuildRepresentativeHud();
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
            var shutter = ScreenRect(hud.Shutter);
            var modeSwitch = ScreenRect(hud.ModeSwitch);
            var lutChip = ScreenRect(hud.LutChip);
            var lensRow = ScreenRect(hud.LensRow);
            var lensChip = ScreenRect(hud.LensChip);
            var gallery = ScreenRect(hud.Gallery);
            var flip = ScreenRect(hud.Flip);

            foreach (var (name, rect) in new[]
                     {
                         ("back", back), ("actions", actions), ("shutter", shutter), ("switch", modeSwitch),
                         ("lutChip", lutChip), ("lensRow", lensRow), ("lensChip", lensChip),
                         ("gallery", gallery), ("flip", flip)
                     })
            {
                AssertInside(name, rect);
            }

            // Owner target: actions on the left edge, back bottom-left, shutter mid-right, switch on
            // the outer right edge, LUT rail right, zoom row vertical on the right, gallery bottom-
            // right, flip top-right.
            Assert.True(actions.X < hostW * 0.2 && actions.Y < hostH * 0.25, $"actions not top-left: {actions}");
            Assert.True(back.X < hostW * 0.2 && back.Bottom > hostH * 0.85, $"back not bottom-left: {back}");
            Assert.True(shutter.X > hostW * 0.8, $"shutter not on the right: {shutter}");
            Assert.True(modeSwitch.Right > hostW - 40, $"switch not on the outer right edge: {modeSwitch}");
            Assert.True(lutChip.X > hostW * 0.8, $"LUT rail not on the right: {lutChip}");
            Assert.True(lensRow.X > hostW * 0.7, $"zoom row not on the right: {lensRow}");
            Assert.True(gallery.X > hostW * 0.8 && gallery.Y > hostH * 0.8, $"gallery not bottom-right: {gallery}");
            Assert.True(flip.X > hostW * 0.8 && flip.Y < hostH * 0.2, $"flip not top-right: {flip}");

            // Reading orientation: counter-rotated elements are upright (wider than tall where the
            // portrait element is wider than tall); the switch keeps the layout rotation.
            Assert.True(actions.Width > actions.Height, $"actions not upright: {actions}");
            Assert.True(lutChip.Width > lutChip.Height && lutChip.Width <= CameraHudLayout.LandscapeLutItemWidth + 0.5,
                $"LUT chip not upright/width-limited: {lutChip}");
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
        public void LutChips_AreCounterRotated_WidthLimited_AndWrapLongTitles()
        {
            var doc = LoadCameraViewAxaml();
            var template = doc.Descendants().Single(e =>
                e.Name.LocalName == "DataTemplate" &&
                (string?)e.Attribute(Xaml + "DataType") == "vm:EditorFilmOption");

            var uprightHost = template.Descendants().First(e =>
                e.Name.LocalName == "LayoutTransformControl" && ClassesOf(e).Contains("upright", StringComparison.Ordinal));
            var chip = uprightHost.Descendants().First(e =>
                e.Name.LocalName == "Border" && ClassesOf(e).Contains("film-chip", StringComparison.Ordinal));

            string widthBinding = (string?)chip.Attribute("Width") ?? "";
            Assert.Contains("LutItemWidth", widthBinding, StringComparison.Ordinal);

            var title = chip.Descendants().Single(e =>
                e.Name.LocalName == "TextBlock" &&
                ((string?)e.Attribute("Text") ?? "").Contains("DisplayName", StringComparison.Ordinal));
            Assert.Equal("Wrap", (string?)title.Attribute("TextWrapping"));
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
    }
}
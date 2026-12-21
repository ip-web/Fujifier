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

using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace Fujify.Tests;

/// <summary>
/// Static guards for owner UX batch U4: the photo grids that can hold thousands of
/// catalog entries must stay on virtualizing ItemsRepeater layouts with wrapping
/// item templates. These read the AXAML shipped as TestContent, so a regression back
/// to a non-virtualizing WrapPanel/UniformGrid is caught without a display.
/// </summary>
[Trait("Category", "Fast")]
public class OwnerUxVirtualizationTests
{
    private static readonly XNamespace Ns = "https://github.com/avaloniaui";
    private static readonly XNamespace XNs = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void LibraryGrids_AreVirtualizingItemsRepeaters()
    {
        XDocument doc = LoadTestContent("LibrarySidebarControl.axaml");

        var repeaters = doc.Descendants(Ns + "ItemsRepeater").ToList();
        Assert.Equal(2, repeaters.Count);
        Assert.Empty(doc.Descendants(Ns + "WrapPanel"));
        Assert.Empty(doc.Descendants(Ns + "UniformGrid"));

        foreach (XElement repeater in repeaters)
        {
            Assert.Equal("{Binding FilteredPhotos}", (string?)repeater.Attribute("ItemsSource"));

            XElement layout = Assert.Single(
                Assert.Single(repeater.Elements(Ns + "ItemsRepeater.Layout")).Elements(Ns + "UniformGridLayout"));
            Assert.True((double?)layout.Attribute("MinItemWidth") > 0,
                "UniformGridLayout needs MinItemWidth so the column count adapts to the sidebar width.");
            Assert.Equal("Fill", (string?)layout.Attribute("ItemsStretch"));

            Assert.Single(Assert.Single(repeater.Elements(Ns + "ItemsRepeater.ItemTemplate"))
                .Elements(Ns + "DataTemplate"));
        }

        Assert.Single(repeaters, r => (string?)r.Attribute(XNs + "Name") == "MobileLibraryItemsControl");
    }

    [Fact]
    public void CameraGalleryGrid_IsVirtualizingItemsRepeater()
    {
        XDocument doc = LoadTestContent("CameraGalleryView.axaml");

        XElement repeater = Assert.Single(doc.Descendants(Ns + "ItemsRepeater"));
        Assert.Equal("GalleryItemsControl", (string?)repeater.Attribute(XNs + "Name"));
        Assert.Equal("{Binding Items}", (string?)repeater.Attribute("ItemsSource"));
        Assert.Empty(doc.Descendants(Ns + "WrapPanel"));

        XElement layout = Assert.Single(
            Assert.Single(repeater.Elements(Ns + "ItemsRepeater.Layout")).Elements(Ns + "UniformGridLayout"));
        Assert.True((double?)layout.Attribute("MinItemWidth") > 0);

        // The camera gallery hosts the shared viewer control instead of its own viewer markup.
        XElement viewer = Assert.Single(doc.Descendants(), e => e.Name.LocalName == "PhotoViewerView");
        Assert.Equal("GalleryPhotoViewer", (string?)viewer.Attribute(XNs + "Name"));
        Assert.Equal("{Binding Viewer}", (string?)viewer.Attribute("DataContext"));
    }

    [Fact]
    public void EditorSurveyAndFilmstrip_AreVirtualizingItemsRepeaters()
    {
        XDocument doc = LoadTestContent("PhotoEditorView.axaml");

        Assert.Equal(2, doc.Descendants(Ns + "ItemsRepeater").Count());
        Assert.DoesNotContain(doc.Descendants(Ns + "ItemsControl"),
            c => (string?)c.Attribute("ItemsSource") == "{Binding Photos}");

        XElement surveyScroller = Assert.Single(doc.Descendants(Ns + "ScrollViewer"),
            s => (string?)s.Attribute("IsVisible") == "{Binding IsSurveyViewMode}");
        XElement surveyRepeater = Assert.Single(surveyScroller.Descendants(Ns + "ItemsRepeater"));
        XElement surveyLayout = Assert.Single(
            Assert.Single(surveyRepeater.Elements(Ns + "ItemsRepeater.Layout")).Elements(Ns + "UniformGridLayout"));
        Assert.Equal("Center", (string?)surveyLayout.Attribute("ItemsJustification"));

        XElement filmstripScroller = Assert.Single(doc.Descendants(Ns + "ScrollViewer"),
            s => (string?)s.Attribute(XNs + "Name") == "FilmstripScrollViewer");
        XElement filmstripRepeater = Assert.Single(filmstripScroller.Descendants(Ns + "ItemsRepeater"));
        XElement stackLayout = Assert.Single(
            Assert.Single(filmstripRepeater.Elements(Ns + "ItemsRepeater.Layout")).Elements(Ns + "StackLayout"));
        Assert.Equal("Horizontal", (string?)stackLayout.Attribute("Orientation"));
        Assert.Equal("8", (string?)stackLayout.Attribute("Spacing"));
    }

    private static XDocument LoadTestContent(string fileName)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "TestContent", fileName);
        Assert.True(File.Exists(path), $"TestContent/{fileName} is missing from the test output.");
        return XDocument.Load(path);
    }
}

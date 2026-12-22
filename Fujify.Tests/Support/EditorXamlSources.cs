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
using System.Text;
using System.Xml.Linq;

namespace Fujify.Tests;

/// <summary>
/// The editor's markup spans two XAML files: the chrome in
/// <c>PhotoEditorView.axaml</c> and the scrollable inspector stack in
/// <c>PhotoEditorInspectorPanel.axaml</c>. The split exists because arm64
/// ReadyToRun mis-loads constants in oversized <c>!XamlIlPopulate</c> methods
/// (dotnet/runtime#137346, see <c>Fujify.Android/AGENTS.md</c>), so contracts
/// about "the editor XAML" must query both sources as one document.
/// </summary>
internal static class EditorXamlSources
{
    internal static readonly string[] Files =
    {
        "PhotoEditorView.axaml",
        "PhotoEditorInspectorPanel.axaml",
    };

    /// <summary>All editor elements under one synthetic root, namespaces preserved.</summary>
    internal static XDocument LoadMerged()
    {
        XElement root = new("EditorViews");
        foreach (string file in Files)
        {
            XDocument doc = XDocument.Load(PathFor(file));
            foreach (XElement element in doc.Root!.Elements())
            {
                root.Add(new XElement(element));
            }
        }

        return new XDocument(root);
    }

    /// <summary>The raw text of both files, for assertions about what is absent.</summary>
    internal static string ReadAllMarkup()
    {
        StringBuilder markup = new();
        foreach (string file in Files)
        {
            markup.AppendLine(File.ReadAllText(PathFor(file)));
        }

        return markup.ToString();
    }

    private static string PathFor(string file)
    {
        string path = System.IO.Path.Combine(AppContext.BaseDirectory, "TestContent", file);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"TestContent/{file} is missing from the test output.", path);
        }

        return path;
    }
}
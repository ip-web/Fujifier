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

using Avalonia.Controls;

namespace Fujify.Views;

/// <summary>
/// The editor's scrollable sliders / film-simulation stack. It lives in its own
/// XAML file because the generated <c>!XamlIlPopulate</c> for a single file grows
/// with the element count, and the wrapper view's populate method is already at
/// the size where arm64 ReadyToRun mis-loads its read-only constants
/// (dotnet/runtime#137346). Everything here binds to the inherited
/// <see cref="ViewModels.PhotoEditorViewModel"/> data context, so no state moves
/// with the markup.
/// </summary>
public partial class PhotoEditorInspectorPanel : UserControl
{
    public PhotoEditorInspectorPanel()
    {
        InitializeComponent();
    }

    // The tone curve named "EditorToneCurve" is exposed by the Avalonia name generator;
    // PhotoEditorView reads it through the "InspectorPanel" instance to wire CurveChanged.
}
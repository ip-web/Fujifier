/*
 * This file is part of Fujifier.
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

using Fujify.Localization;
using Fujify.Services.PhotoEditor;

namespace Fujify.ViewModels
{
    /// <summary>
    /// S49: the brush controls the GreyCard engine can and cannot carry.
    /// Pressure and density are painted by the native dab painter; auto
    /// mask has no native field and stays inert, with a visible notice.
    /// </summary>
    public sealed partial class PhotoEditorViewModel
    {
        internal bool IsGreyCardMaskEngine =>
            _renderEngineSeam.Kind == RenderEngineKind.GreyCard &&
            !(_renderEngineSeam is FallbackRenderEngine { IsFallbackActive: true });

        public bool IsBrushAutoMaskDropped => IsGreyCardMaskEngine && BrushAutoMask;

        public string BrushAutoMaskNotice => LocalizationManager.Tr("EditorGcBrushAutoMask");

        internal void RaiseGreyCardBrushBindings()
        {
            OnPropertyChanged(nameof(IsGreyCardMaskEngine));
            OnPropertyChanged(nameof(IsBrushAutoMaskDropped));
            OnPropertyChanged(nameof(BrushAutoMaskNotice));
        }
    }
}
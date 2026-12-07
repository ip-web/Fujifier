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

namespace Fujify.ViewModels
{
    /// <summary>
    /// S45: the GreyCard continuous Dynamic range shoulder. Fujify keeps
    /// its DR100/200/400 buttons; GreyCard shows a 100..400 slider. An
    /// unset value inherits the Fujify step, so a DR200/400 recipe still
    /// carries over; moving the slider makes the value explicit.
    /// </summary>
    public sealed partial class PhotoEditorViewModel
    {
        public float GreyCardDynamicRange
        {
            get => CurrentEdit.GreyCardDynamicRange ?? CurrentEdit.DynamicRange;
            set => UpdateEditParam(
                p => p.GreyCardDynamicRange = Math.Clamp(value, 100f, 400f),
                nameof(GreyCardDynamicRange));
        }
    }
}
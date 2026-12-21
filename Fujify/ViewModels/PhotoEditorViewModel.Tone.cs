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

using Fujify.Services.PhotoEditor;

namespace Fujify.ViewModels
{
    /// <summary>
    /// S5: the one dynamic-range source of truth in the editor. Both DR
    /// segmented controls (recipe tone and full tone) bind IsDr100/200/400 and
    /// SetDynamicRangeCommand, which write this property; the old continuous
    /// GreyCard slider is gone. Writing a step clears the legacy continuous
    /// override so the enum is the only value left in memory.
    /// </summary>
    public sealed partial class PhotoEditorViewModel
    {
        public DynamicRangeChoice DynamicRange
        {
            get => CurrentEdit.EffectiveDynamicRange;
            set
            {
                DynamicRangeChoice choice = DynamicRangeChoices.Normalize(value);
                if (CurrentEdit.DynamicRange == choice &&
                    CurrentEdit.GreyCardDynamicRange == null)
                {
                    return;
                }

                RecordUndoBeforeMutation(nameof(DynamicRange), discrete: true);
                CurrentEdit.DynamicRange = choice;
                CurrentEdit.GreyCardDynamicRange = null;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsDr100));
                OnPropertyChanged(nameof(IsDr200));
                OnPropertyChanged(nameof(IsDr400));
                ScheduleRender();
            }
        }

        public bool IsDr100 => DynamicRange == DynamicRangeChoice.Dr100;
        public bool IsDr200 => DynamicRange == DynamicRangeChoice.Dr200;
        public bool IsDr400 => DynamicRange == DynamicRangeChoice.Dr400;
    }
}

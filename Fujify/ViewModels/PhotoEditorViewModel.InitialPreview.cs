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
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using Fujify.Common;
using Fujify.Models;

namespace Fujify.ViewModels
{
    /// <summary>
    /// The first preview when the viewport is not yet known: the fit render
    /// asks for the app's 1600-long-edge default, and a viewport that arrives
    /// or changes afterwards re-issues one debounced fit render at the real
    /// size. An unchanged size never renders again, and the retouch single
    /// source (keyed by the edit, not the view) is left alone.
    /// </summary>
    public sealed partial class PhotoEditorViewModel
    {
        private CancellationTokenSource? _fitViewportCts;
        private int _lastFitViewportLongEdge;

        private void ScheduleFitPreviewForViewportChange(int prevLong, int nextLong)
        {
            if (nextLong <= 100)
            {
                return;
            }
            EditorPhotoItem? photo = SelectedPhoto;
            if (photo == null)
            {
                // The viewport is known before any picture: the load's own
                // fit request reads it, so there is nothing to re-issue.
                _lastFitViewportLongEdge = nextLong;
                return;
            }
            if (nextLong == prevLong || _lastFitViewportLongEdge == nextLong)
            {
                return;
            }
            if (_suppressRender || IsDecoding || _isExplicitSliderDrag)
            {
                return;
            }
            if (!IsFitZoom || IsCropMode || IsComparingOriginal || IsBeforeAfterActive)
            {
                return;
            }
            if (IsGreyCardPreviewActive && photo.EditParameters.Spots.Count > 0)
            {
                return;
            }

            _lastFitViewportLongEdge = nextLong;
            var cts = new CancellationTokenSource();
            CancellationTokenSource? prev = Interlocked.Exchange(ref _fitViewportCts, cts);
            try { prev?.Cancel(); } catch { }
            CancellationToken ct = cts.Token;
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(180, ct).ConfigureAwait(false);
                    if (ct.IsCancellationRequested)
                    {
                        return;
                    }
                    UiDispatch.Post(() =>
                    {
                        if (ct.IsCancellationRequested || _suppressRender)
                        {
                            return;
                        }
                        if (!ReferenceEquals(SelectedPhoto, photo))
                        {
                            return;
                        }
                        if (!IsFitZoom || IsCropMode || IsComparingOriginal || IsBeforeAfterActive)
                        {
                            return;
                        }
                        ScheduleRender(immediate: true, skipDebounce: true, saveToCatalog: false);
                    });
                }
                catch (OperationCanceledException) { }
            }, ct);
        }
    }
}

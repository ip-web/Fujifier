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
using System.Threading.Tasks;
using Avalonia.Threading;
using Fujify.Diagnostics;

namespace Fujify.Common
{
    /// <summary>
    /// The photo editor's UI dispatch seam. Production posts to Avalonia's
    /// dispatcher; tests may install an inline executor so the result no
    /// longer depends on which thread initialized Avalonia first.
    /// </summary>
    internal static class UiDispatch
    {
        internal static Action<Action>? PostOverrideForTests { get; set; }
        internal static Func<Action, Task>? InvokeAsyncOverrideForTests { get; set; }

        internal static void Post(Action action)
        {
            Action<Action>? post = PostOverrideForTests;
            if (post != null)
            {
                post(action);
                return;
            }
            Dispatcher.UIThread.Post(action);
        }

        /// <summary>Posts a frame-apply action at the default dispatcher
        /// priority (below Render/DataBind so a continuous stream of frame
        /// applies cannot starve compositor work or the slider thumb, matching
        /// the proven Stage 1 posting priority). With diagnostics off the
        /// original action is posted unchanged; with them on the action is
        /// wrapped only to log enqueue/queue delay/apply timing.</summary>
        internal static void PostFrame(Action action, in FrameApplyContext frame)
        {
            Action<Action>? post = PostOverrideForTests;
            if (!ViewportDiagnostics.Enabled)
            {
                if (post != null) post(action);
                else Dispatcher.UIThread.Post(action, DispatcherPriority.Default);
                return;
            }
            Action wrapped = ViewportDiagnostics.WrapFrameApply(
                action, frame, DispatcherPriority.Default.ToString(), DispatcherPriority.Default.Value);
            if (post != null)
            {
                post(wrapped);
                return;
            }
            Dispatcher.UIThread.Post(wrapped, DispatcherPriority.Default);
        }

        internal static Task InvokeAsync(Action action)
        {
            Func<Action, Task>? invoke = InvokeAsyncOverrideForTests;
            if (invoke != null) return invoke(action);
            return Dispatcher.UIThread.InvokeAsync(action).GetTask();
        }
    }
}

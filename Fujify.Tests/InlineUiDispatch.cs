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
using Fujify.Common;

namespace Fujify.Tests
{
    /// <summary>
    /// Installs an inline UI dispatcher for one test, so its outcome does not
    /// depend on which thread initialized Avalonia first. Restores the
    /// previous delegates on dispose.
    /// </summary>
    internal sealed class InlineUiDispatch : IDisposable
    {
        private readonly Action<Action>? _previousPost = UiDispatch.PostOverrideForTests;
        private readonly Func<Action, Task>? _previousInvoke = UiDispatch.InvokeAsyncOverrideForTests;

        public InlineUiDispatch()
        {
            UiDispatch.PostOverrideForTests = action => action();
            UiDispatch.InvokeAsyncOverrideForTests = action =>
            {
                action();
                return Task.CompletedTask;
            };
        }

        public void Dispose()
        {
            UiDispatch.PostOverrideForTests = _previousPost;
            UiDispatch.InvokeAsyncOverrideForTests = _previousInvoke;
        }
    }
}

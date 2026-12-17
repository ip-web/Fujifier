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
using System.Diagnostics;
using System.Threading;
using Avalonia.Threading;

namespace Fujify.Tests
{
    /// <summary>
    /// Initializes the Avalonia application once for the test host. A failed
    /// setup is not cached and its exception is not swallowed.
    /// </summary>
    internal static class AvaloniaTestHost
    {
        private static readonly object Gate = new();
        private static bool _initialized;

        public static void EnsureInitialized()
        {
            if (Volatile.Read(ref _initialized)) return;

            lock (Gate)
            {
                if (_initialized) return;
                Fujify.Program.BuildAvaloniaApp().SetupWithoutStarting();
                Volatile.Write(ref _initialized, true);
            }
        }
    }

    /// <summary>
    /// Pumps Avalonia's dispatcher without swallowing its exceptions. The wait
    /// ends with a diagnostic timeout instead of silently continuing.
    /// </summary>
    internal static class DispatcherTestPump
    {
        public static void WaitUntil(Func<bool> condition, TimeSpan timeout, string context)
        {
            var sw = Stopwatch.StartNew();
            int spin = 0;
            while (!condition() && sw.Elapsed < timeout)
            {
                Dispatcher.UIThread.RunJobs();
                if (condition()) return;

                if (spin++ < 20) Thread.SpinWait(1000);
                else Thread.Sleep(1);
            }

            Dispatcher.UIThread.RunJobs();
            if (!condition())
            {
                throw new TimeoutException(
                    $"{context}: condition was not met after {timeout.TotalSeconds:F0}s.");
            }
        }
    }
}

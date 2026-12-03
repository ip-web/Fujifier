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
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;

namespace Fujify.Tests
{
    /// <summary>
    /// Opt-in, test-only sampler: when FUJIFY_TEST_MEMORY_LOG is set, samples
    /// managed heap and LOH size and writes the peaks on process exit. Used by
    /// scripts/run-tests-batched.ps1; inert otherwise.
    /// </summary>
    internal static class MemoryProbe
    {
        private static long _peakManaged;
        private static long _peakLoh;
        private static volatile bool _stop;

        [ModuleInitializer]
        internal static void Initialize()
        {
            string? path = Environment.GetEnvironmentVariable("FUJIFY_TEST_MEMORY_LOG");
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            var sampling = new Thread(() =>
            {
                while (!_stop)
                {
                    try
                    {
                        long managed = GC.GetTotalMemory(forceFullCollection: false);
                        GCMemoryInfo gcInfo = GC.GetGCMemoryInfo();
                        long loh = gcInfo.GenerationInfo.Length > 3
                            ? gcInfo.GenerationInfo[3].SizeAfterBytes
                            : 0;
                        if (managed > Interlocked.Read(ref _peakManaged))
                        {
                            Interlocked.Exchange(ref _peakManaged, managed);
                        }
                        if (loh > Interlocked.Read(ref _peakLoh))
                        {
                            Interlocked.Exchange(ref _peakLoh, loh);
                        }
                    }
                    catch
                    {
                    }
                    Thread.Sleep(100);
                }
            })
            {
                IsBackground = true,
                Name = "Fujify.TestMemoryProbe"
            };
            sampling.Start();

            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            {
                _stop = true;
                try { sampling.Join(TimeSpan.FromMilliseconds(250)); } catch { }
                try
                {
                    File.AppendAllText(path,
                        $"{Environment.ProcessId},{Interlocked.Read(ref _peakManaged)},{Interlocked.Read(ref _peakLoh)},{Process.GetCurrentProcess().PeakWorkingSet64}{Environment.NewLine}");
                }
                catch
                {
                }
            };
        }
    }
}
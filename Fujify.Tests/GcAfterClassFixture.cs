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
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Test-only: forces a full blocking collection, including LOH, after a
    /// heavy test class. Large RAW/bitmap arrays otherwise sit in LOH while the
    /// next class runs and push the whole-suite process into multi-GB peaks.
    /// </summary>
    public sealed class GcAfterClassFixture : IDisposable
    {
        public void Dispose()
        {
            // The per-class runner exits the host right after the class, which
            // already releases its large arrays. A forced compacting collection
            // there just burns seconds; keep it only for a shared multi-class host.
            if (Environment.GetEnvironmentVariable("FUJIFY_TEST_CLASS_PER_PROCESS") == "1")
            {
                return;
            }

            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        }
    }
}

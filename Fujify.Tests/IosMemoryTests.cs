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
using Fujify.Services.PhotoEditor;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Stage 2: the pure part of the iOS process-available memory source. The
    /// native query itself is iOS-only and unverified without a device, so
    /// every test here passes its own delegate or runs on Windows, where the
    /// OperatingSystem.IsIOS guard answers before the P/Invoke.
    /// </summary>
    [Trait("Category", "Fast")]
    public class IosMemoryTests
    {
        [Fact]
        public void Clamp_ShouldTreatZeroAsUnknown()
        {
            Assert.Equal(0, IosMemory.Clamp(UIntPtr.Zero));
        }

        [Fact]
        public void Clamp_ShouldPassAnOrdinaryByteCountThrough()
        {
            Assert.Equal(4096, IosMemory.Clamp((UIntPtr)4096));
            Assert.Equal(
                12L * 1024 * 1024 * 1024,
                IosMemory.Clamp(unchecked((UIntPtr)(12UL * 1024 * 1024 * 1024))));
            // The largest value that still fits a signed budget.
            Assert.Equal(
                long.MaxValue,
                IosMemory.Clamp(unchecked((UIntPtr)(ulong)long.MaxValue)));
        }

        [Fact]
        public void Clamp_ShouldTreatAValuePastLongMaxValueAsUnknown()
        {
            // A native size past long.MaxValue cannot be real headroom and
            // must not wrap into a negative budget.
            Assert.Equal(
                0,
                IosMemory.Clamp(unchecked((UIntPtr)((ulong)long.MaxValue + 1))));
            Assert.Equal(0, IosMemory.Clamp(UIntPtr.MaxValue));
        }

        [Fact]
        public void AvailableBytesFromADelegate_ShouldClampTheNativeAnswer()
        {
            Assert.Equal(8192, IosMemory.AvailableBytes(() => (UIntPtr)8192));
            Assert.Equal(0, IosMemory.AvailableBytes(() => UIntPtr.Zero));
            Assert.Equal(
                0,
                IosMemory.AvailableBytes(
                    () => unchecked((UIntPtr)((ulong)long.MaxValue + 1))));
        }

        [Fact]
        public void AvailableBytesFromADelegate_ShouldSwallowAThrowingQuery()
        {
            int calls = 0;
            long bytes = IosMemory.AvailableBytes(() =>
            {
                calls++;
                throw new InvalidOperationException("the native query failed");
            });

            Assert.Equal(0, bytes);
            Assert.Equal(1, calls);
        }

        [Fact]
        public void AvailableBytesFromADelegate_ShouldTreatNullAsUnknown()
        {
            Assert.Equal(0, IosMemory.AvailableBytes(null!));
        }

        [Fact]
        public void Snapshot_ShouldPreferTheProcessAvailableFigure()
        {
            const long process = 3L * 1024 * 1024 * 1024;
            ViewportMemorySnapshot snapshot = IosMemory.Snapshot(
                process, 8L * 1024 * 1024 * 1024);

            Assert.Equal("os-proc-available", snapshot.Source);
            Assert.Equal(process, snapshot.SystemAvailableBytes);
            Assert.Equal(0, snapshot.GpuBudgetBytes);
            Assert.Equal(0, snapshot.GpuUsedBytes);
            Assert.False(snapshot.HasGpuBudget);
            Assert.True(snapshot.HasSystemAvailable);
        }

        [Fact]
        public void Snapshot_ShouldFallBackToTheSystemFigureWhenTheProcessQueryIsZero()
        {
            const long system = 8L * 1024 * 1024 * 1024;
            ViewportMemorySnapshot snapshot = IosMemory.Snapshot(0, system);

            Assert.Equal("system", snapshot.Source);
            Assert.Equal(system, snapshot.SystemAvailableBytes);
            Assert.False(snapshot.HasGpuBudget);
        }

        [Fact]
        public void Snapshot_ShouldStaySystemWhenBothFiguresAreUnknown()
        {
            ViewportMemorySnapshot snapshot = IosMemory.Snapshot(0, 0);

            Assert.Equal("system", snapshot.Source);
            Assert.Equal(0, snapshot.SystemAvailableBytes);
            Assert.False(snapshot.HasGpuBudget);
            Assert.False(snapshot.HasSystemAvailable);
        }

        [Theory]
        [InlineData(-1)]
        [InlineData(long.MinValue)]
        public void Snapshot_ShouldNeverTreatANonPositiveProcessFigureAsAvailable(
            long processAvailable)
        {
            // A negative native answer is "unknown" like 0: the GC figure
            // is reported as system, never as a negative process headroom.
            ViewportMemorySnapshot snapshot = IosMemory.Snapshot(processAvailable, 4096);

            Assert.Equal("system", snapshot.Source);
            Assert.Equal(4096, snapshot.SystemAvailableBytes);
            Assert.True(snapshot.SystemAvailableBytes > 0);
        }

        [Fact]
        public void AvailableBytes_ShouldBeZeroOnWindowsWithoutTheNativeQuery()
        {
            if (!TestRequirements.Platform(
                    null, "Windows for the non-iOS native guard",
                    OperatingSystem.IsWindows()))
            {
                return;
            }

            // The OperatingSystem.IsIOS guard answers before the P/Invoke;
            // libSystem.B.dylib does not exist on Windows, so a call that
            // reached it would fail inside the catch. The value is the
            // contract: unknown is 0, never a throw into the viewport.
            Assert.Equal(0, IosMemory.AvailableBytes());
        }
    }
}

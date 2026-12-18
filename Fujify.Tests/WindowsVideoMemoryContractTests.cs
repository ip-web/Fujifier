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
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using Fujify.Services.PhotoEditor;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// Stage 4a independent tests of the Windows memory source: the Win32 and
    /// DXGI struct layouts (no device needed), the opaque byte conversions,
    /// the result semantics and the COM lifetime by source inspection.
    /// </summary>
    [Trait("Category", "Fast")]
    public class WindowsVideoMemoryContractTests
    {
        private const long Gib = 1024L * 1024 * 1024;
        private readonly ITestOutputHelper _output;

        public WindowsVideoMemoryContractTests(ITestOutputHelper output) =>
            _output = output;

        private static Type Nested(string name) =>
            typeof(WindowsVideoMemory).GetNestedType(name, BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"missing nested type {name}");

        private static long Offset(Type type, string field) =>
            Marshal.OffsetOf(type, field).ToInt64();

        [Fact]
        public void TheSystemMemoryStructMatchesTheWin32Layout()
        {
            // MEMORYSTATUSEX: two DWORDs then seven DWORDLONGs.
            Type type = Nested("MemoryStatusEx");
            Assert.Equal(64, Marshal.SizeOf(type));
            Assert.Equal(8, Offset(type, "TotalPhys"));
            Assert.Equal(16, Offset(type, "AvailPhys"));
            Assert.Equal(24, Offset(type, "TotalPageFile"));
            Assert.Equal(32, Offset(type, "AvailPageFile"));
            Assert.Equal(40, Offset(type, "TotalVirtual"));
            Assert.Equal(48, Offset(type, "AvailVirtual"));
            Assert.Equal(56, Offset(type, "AvailExtendedVirtual"));
        }

        [Fact]
        public void TheDxgiStructsMatchTheSdkLayout()
        {
            // DXGI_QUERY_VIDEO_MEMORY_INFO: four UINT64s.
            Type memoryInfo = Nested("DxgiQueryVideoMemoryInfo");
            Assert.Equal(32, Marshal.SizeOf(memoryInfo));
            Assert.Equal(0, Offset(memoryInfo, "Budget"));
            Assert.Equal(8, Offset(memoryInfo, "CurrentUsage"));
            Assert.Equal(16, Offset(memoryInfo, "AvailableReservation"));
            Assert.Equal(24, Offset(memoryInfo, "CanReserve"));

            // LUID: DWORD + LONG.
            Assert.Equal(8, Marshal.SizeOf(Nested("DxgiLuid")));

            // DXGI_ADAPTER_DESC1: WCHAR[128], four DWORDs, three SIZE_Ts,
            // LUID and one DWORD, naturally aligned.
            Type desc = Nested("DxgiAdapterDesc1");
            int sizeT = IntPtr.Size;
            Assert.Equal(sizeT == 8 ? 312 : 296, Marshal.SizeOf(desc));
            Assert.Equal(0, Offset(desc, "Description"));
            Assert.Equal(256, Offset(desc, "VendorId"));
            Assert.Equal(272, Offset(desc, "DedicatedVideoMemory"));
            Assert.Equal(272 + 3 * sizeT, Offset(desc, "AdapterLuid"));
            Assert.Equal(272 + 3 * sizeT + 8, Offset(desc, "Flags"));
        }

        [Fact]
        public void AResultIsFoundOnlyWithAPositiveBudget()
        {
            Assert.False(WindowsVideoMemory.Result.Unknown.Found);
            Assert.Equal(0, WindowsVideoMemory.Result.Unknown.AdapterCount);
            Assert.Null(WindowsVideoMemory.Result.Unknown.AdapterName);

            // A failed QueryVideoMemoryInfo: no budget, but the adapter
            // description still answers and the HRESULT is kept for the record.
            int hresult = unchecked((int)0x887A0005);
            var failedQuery = new WindowsVideoMemory.Result(
                0, 0, "GPU", 7, 12 * Gib, 2, hresult);
            Assert.False(failedQuery.Found);
            Assert.Equal(12 * Gib, failedQuery.DedicatedVideoMemory);
            Assert.Equal(hresult, failedQuery.QueryHr);

            Assert.True(new WindowsVideoMemory.Result(1, 0, "GPU", 7, 0, 1).Found);
            Assert.False(new WindowsVideoMemory.Result(-1, 0, "GPU", 7, 0, 1).Found);
        }

        [Fact]
        public void TheOpaqueByteCountsSaturateInsteadOfWrapping()
        {
            MethodInfo fromUlong = typeof(WindowsVideoMemory).GetMethod(
                "ToLong", BindingFlags.NonPublic | BindingFlags.Static, null,
                new[] { typeof(ulong) }, null)!;
            MethodInfo fromSizeT = typeof(WindowsVideoMemory).GetMethod(
                "ToLong", BindingFlags.NonPublic | BindingFlags.Static, null,
                new[] { typeof(UIntPtr) }, null)!;

            long sizeTMax = IntPtr.Size == 8 ? long.MaxValue : uint.MaxValue;
            Assert.Equal(long.MaxValue, fromUlong.Invoke(null, new object[] { ulong.MaxValue }));
            Assert.Equal(42L, fromUlong.Invoke(null, new object[] { 42UL }));
            Assert.Equal(sizeTMax, fromSizeT.Invoke(null, new object[] { UIntPtr.MaxValue }));
            Assert.Equal(42L, fromSizeT.Invoke(null, new object[] { (nuint)42 }));
        }

        [Fact]
        public void TheAvailablePhysicalMemoryIsReadOnWindows()
        {
            long available = WindowsVideoMemory.AvailablePhysicalBytes();
            if (OperatingSystem.IsWindows())
            {
                Assert.True(available > 0, "GlobalMemoryStatusEx reported no available memory");
                Assert.True(available < long.MaxValue);
            }
            else
            {
                Assert.Equal(0, available);
            }
        }

        [Fact]
        public void TheAdapterQueryIsBestEffortAndNeverThrows()
        {
            if (!TestRequirements.Platform(_output, "Windows DXGI", OperatingSystem.IsWindows()))
            {
                return;
            }
            WindowsVideoMemory.Result result = WindowsVideoMemory.Query(
                "no adapter is named this", GreyCardNative.GreyCardViewportAdapterType.Other);
            _output.WriteLine(
                $"adapters={result.AdapterCount} chosen='{result.AdapterName}' " +
                $"budget={result.Budget} used={result.Used} " +
                $"dedicated={result.DedicatedVideoMemory} hr=0x{result.QueryHr:X8}");

            Assert.True(result.AdapterCount >= 0);
            Assert.True(result.Budget >= 0);
            Assert.True(result.Used >= 0);
            // A machine with an adapter always selects one, even when the name
            // is unknown; a GPU-less runner answers unknown instead of failing.
            if (result.AdapterCount > 0)
            {
                Assert.NotNull(result.AdapterName);
            }
        }

        [Fact]
        public void EveryComObjectIsReleasedOnEveryPath()
        {
            string? root = TestPaths.FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root))
            {
                return;
            }
            string path = Path.Combine(
                root!, "Fujify", "Services", "PhotoEditor", "WindowsVideoMemory.cs");
            Assert.True(File.Exists(path), path);
            string[] lines = File.ReadAllLines(path)
                .Select(line => line.Trim())
                .Where(line => line.Length > 0)
                .ToArray();

            // Both COM objects that can be acquired are released in a finally.
            AssertSequence(lines, "int hr = CreateDXGIFactory1(ref iid, out factory);");
            AssertSequence(lines, "int adapterHr = factory.EnumAdapters1(index, out adapter);");
            AssertSequence(
                lines, "finally", "{",
                "if (adapter != null) Marshal.ReleaseComObject(adapter);", "}");
            AssertSequence(
                lines, "finally", "{",
                "if (factory != null) Marshal.ReleaseComObject(factory);", "}");
            AssertSequence(
                lines, "finally", "{", "if (uninitialize) CoUninitialize();", "}");
        }

        private static void AssertSequence(string[] lines, params string[] expected)
        {
            for (int start = 0; start + expected.Length <= lines.Length; start++)
            {
                bool match = true;
                for (int i = 0; i < expected.Length; i++)
                {
                    if (lines[start + i] != expected[i])
                    {
                        match = false;
                        break;
                    }
                }
                if (match)
                {
                    return;
                }
            }
            Assert.Fail(
                "source does not contain the sequence: " + string.Join(" -> ", expected));
        }
    }
}

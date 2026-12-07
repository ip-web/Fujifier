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
using Fujify.Services;
using Xunit;

namespace Fujify.Tests
{
    [Trait("Category", "Fast")]
    public class NativeLibraryResolverTests
    {
        [Theory]
        [InlineData("greycard_ffi", true, false, "greycard_ffi.dll")]
        [InlineData("greycard_ffi", false, true, "libgreycard_ffi.dylib")]
        [InlineData("greycard_ffi", false, false, "libgreycard_ffi.so")]
        [InlineData("dnglab_ffi", false, true, "libdnglab_ffi.dylib")]
        public void LibraryFileName_ShouldFollowPlatformConvention(
            string libraryName, bool windows, bool apple, string expected)
        {
            Assert.Equal(expected, NativeLibraryResolver.LibraryFileName(libraryName, windows, apple));
        }

        [Fact]
        public void IsKnownLibrary_ShouldAcceptTheFourFfiNamesOnly()
        {
            Assert.True(NativeLibraryResolver.IsKnownLibrary("dnglab_ffi"));
            Assert.True(NativeLibraryResolver.IsKnownLibrary("raw2raf_ffi"));
            Assert.True(NativeLibraryResolver.IsKnownLibrary("render_gpu_ffi"));
            Assert.True(NativeLibraryResolver.IsKnownLibrary("greycard_ffi"));
            Assert.False(NativeLibraryResolver.IsKnownLibrary("gc_ffi"));
            Assert.False(NativeLibraryResolver.IsKnownLibrary(""));
        }

        [Fact]
        public void IOSStaticProbeSymbol_ShouldOnlyKnowGreyCard()
        {
            Assert.Equal("gc_abi_version", NativeLibraryResolver.IOSStaticProbeSymbol("greycard_ffi"));
            Assert.Null(NativeLibraryResolver.IOSStaticProbeSymbol("dnglab_ffi"));
        }

        [Fact]
        public void TryIOSStaticHandle_ShouldBeFalseOffIos()
        {
            if (OperatingSystem.IsIOS())
            {
                return;
            }

            Assert.False(NativeLibraryResolver.TryIOSStaticHandle("greycard_ffi", out IntPtr handle));
            Assert.Equal(IntPtr.Zero, handle);
        }

        [Fact]
        public void DllImportResolver_ShouldIgnoreUnknownLibraries()
        {
            IntPtr handle = NativeLibraryResolver.DllImportResolver(
                "user32", typeof(NativeLibraryResolver).Assembly, null);
            Assert.Equal(IntPtr.Zero, handle);
        }
    }
}
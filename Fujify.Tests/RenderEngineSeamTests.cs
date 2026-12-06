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
using Fujify.Services.PhotoEditor;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Step 1: the factory wraps the GreyCard engine in a
    /// FallbackRenderEngine, so a plain "is GreyCardRenderEngine" test
    /// missed it and the lens badge fell back to DngLabNative's lensfun
    /// match. The seam helper reaches the wrapped engine; these tests take
    /// the exact lens-rail predicate through the wrapper.
    /// </summary>
    [Trait("Category", "Fast")]
    public class RenderEngineSeamTests
    {
        [Fact]
        public async Task GreyCardEngineIsReachedThroughTheFallbackWrapper()
        {
            var grey = new GreyCardRenderEngine();
            var fujify = new FujifyRenderEngineAdapter(new RawPhotoRenderEngine());
            await using var wrapper = new FallbackRenderEngine(grey, fujify);

            Assert.Equal(RenderEngineKind.GreyCard, wrapper.Kind);
            Assert.Same(grey, RenderEngineSeam.GreyCardEngine(wrapper));
            Assert.Same(grey, RenderEngineSeam.Unwrap(wrapper));
        }

        [Fact]
        public async Task FujifySeamHasNoGreyCardEngine()
        {
            var fujify = new FujifyRenderEngineAdapter(new RawPhotoRenderEngine());
            await using var seam = fujify;

            Assert.Null(RenderEngineSeam.GreyCardEngine(seam));
            Assert.Same(fujify, RenderEngineSeam.Unwrap(seam));
        }

        [Fact]
        public async Task TheLensRailIsTakenThroughTheFallbackWrapper()
        {
            var grey = new GreyCardRenderEngine();
            var fujify = new FujifyRenderEngineAdapter(new RawPhotoRenderEngine());
            await using var wrapper = new FallbackRenderEngine(grey, fujify);
            var metadata = new ImageMetadata(
                10, 10, 10, 10, HasFullResolution: false,
                Orientation: 0, BaselineExposureEv: 0f,
                AsShotKelvin: 5500f, AsShotTint: 0f, IsMonochrome: false);
            using var greyImage = new GreyCardOpenImage(IntPtr.Zero, metadata);

            Assert.True(RenderEngineSeam.TryGetGreyCardLensSource(
                wrapper, greyImage, out GreyCardRenderEngine lensEngine,
                out GreyCardOpenImage lensImage));
            Assert.Same(grey, lensEngine);
            Assert.Same(greyImage, lensImage);

            Assert.False(RenderEngineSeam.TryGetGreyCardLensSource(
                fujify, greyImage, out _, out _));
        }
    }
}
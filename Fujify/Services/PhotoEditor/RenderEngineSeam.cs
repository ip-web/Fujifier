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

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// The seam the editor holds is a FallbackRenderEngine wrapper when the
    /// render engine is chosen by the factory. The wrapper is transparent:
    /// this unwraps it so callers reach the GreyCard engine behind it.
    /// </summary>
    public static class RenderEngineSeam
    {
        public static IRenderEngine? Unwrap(IRenderEngine? seam) => seam switch
        {
            FallbackRenderEngine fallback => Unwrap(fallback.PrimaryEngine),
            _ => seam
        };

        public static GreyCardRenderEngine? GreyCardEngine(IRenderEngine? seam) =>
            Unwrap(seam) as GreyCardRenderEngine;

        /// <summary>The lens rails need both the GreyCard engine and an
        /// image it opened; the wrapper hides the engine, not the image.</summary>
        internal static bool TryGetGreyCardLensSource(
            IRenderEngine? seam,
            IOpenImage image,
            out GreyCardRenderEngine engine,
            out GreyCardOpenImage greyImage)
        {
            if (Unwrap(seam) is GreyCardRenderEngine grey &&
                image is GreyCardOpenImage open)
            {
                engine = grey;
                greyImage = open;
                return true;
            }
            engine = null!;
            greyImage = null!;
            return false;
        }
    }
}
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

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// Creates the editor's render engine. GreyCard is the only engine;
    /// a persisted "Fujify" selection from an older settings file resolves
    /// to GreyCard. When the native library cannot load, the returned
    /// engine reports itself unavailable and every call carries the real
    /// loader error.
    /// </summary>
    public static class RenderEngineFactory
    {
        /// <summary>
        /// Android's interactive FFI budget. The retouch rail's
        /// whole-frame base and L* plane are 16 bytes a pixel, so
        /// 192 MiB covers about a 12 MP frame; a larger phone RAW opens
        /// reduced and the region rail is not admitted, instead of
        /// holding the ~480 MB a 30 MP frame would need. Desktop keeps
        /// the native 512 MiB default; iOS is unchanged for now.
        /// </summary>
        private const long AndroidInteractiveDetailBudgetBytes = 192L * 1024 * 1024;

        public static RenderEngineKind ResolveKind(AppSettings? settings = null)
        {
            _ = settings;
            return RenderEngineKind.GreyCard;
        }

        public static bool TryParseKind(string? value, out RenderEngineKind kind)
        {
            if (string.Equals(value, "GreyCard", StringComparison.OrdinalIgnoreCase))
            {
                kind = RenderEngineKind.GreyCard;
                return true;
            }
            if (string.Equals(value, "Fujify", StringComparison.OrdinalIgnoreCase))
            {
                // Persisted from before the old engine was deleted.
                kind = RenderEngineKind.GreyCard;
                return true;
            }

            kind = RenderEngineKind.GreyCard;
            return false;
        }

        public static IRenderEngine Create(AppSettings? settings = null)
        {
            _ = ResolveKind(settings);
            return new GreyCardRenderEngine(
                interactiveDetailBudgetBytes: OperatingSystem.IsAndroid()
                    ? AndroidInteractiveDetailBudgetBytes
                    : long.MaxValue);
        }
    }
}
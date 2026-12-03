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
using System.Collections.Generic;
using System.Threading.Tasks;
using Fujify.Services;

namespace Fujify.Tests
{
    /// <summary>
    /// Test-only: decodes each RAW once per class at a given edge. Diagnostic
    /// classes used to decode the same file twice per test (base lift and
    /// matrix) and again for the next test.
    /// </summary>
    public sealed class DecodedRawFixture : IDisposable
    {
        private readonly Dictionary<string, Task<DecodedLinearRaw>> _decodes =
            new(StringComparer.OrdinalIgnoreCase);

        public Task<DecodedLinearRaw> GetAsync(string rawPath, int maxEdge)
        {
            string key = $"{rawPath}|{maxEdge}";
            lock (_decodes)
            {
                if (!_decodes.TryGetValue(key, out Task<DecodedLinearRaw>? decode))
                {
                    decode = DecodeAsync(rawPath, maxEdge);
                    _decodes[key] = decode;
                }
                return decode;
            }
        }

        private static async Task<DecodedLinearRaw> DecodeAsync(string rawPath, int maxEdge)
        {
            var (ok, image, error) = await DngLabNative.DecodeLinearRgbAsync(rawPath, maxEdge);
            if (!ok || image == null)
            {
                throw new InvalidOperationException(error ?? "The RAW could not be decoded.");
            }
            return image;
        }

        public void Dispose() => _decodes.Clear();
    }
}
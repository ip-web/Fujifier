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
using Fujify.Services.PhotoEditor;

namespace Fujify.Tests
{
    /// <summary>
    /// Test-only: one Fujify preview and one GreyCard preview per real RAW
    /// for the lifetime of a test class, plus the base lift computed once.
    /// The parity and diagnostics classes otherwise reopen the same files
    /// for every test.
    /// </summary>
    public sealed class GreyCardPreviewFixture : IDisposable
    {
        private readonly Dictionary<string, IOpenImage> _fujiImages =
            new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, IOpenImage> _greyImages =
            new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, float> _lifts =
            new(StringComparer.OrdinalIgnoreCase);

        public FujifyRenderEngineAdapter Fujify { get; } = new(new RawPhotoRenderEngine());
        public GreyCardRenderEngine Grey { get; } = new();

        public sealed record Entry(
            FujifyRenderEngineAdapter Fujify,
            GreyCardRenderEngine Grey,
            IOpenImage FujifyImage,
            IOpenImage GreyImage,
            float BaseLift);

        public async Task<IOpenImage> GetFujifyAsync(string rawPath, int maxEdge = 1600)
        {
            string key = $"{rawPath}|{maxEdge}";
            if (!_fujiImages.TryGetValue(key, out IOpenImage? image))
            {
                image = await Fujify.OpenAsync(rawPath, new RenderOpenOptions(MaxEdge: maxEdge));
                _fujiImages[key] = image;
            }
            return image;
        }

        public async Task<IOpenImage> GetGreyAsync(string rawPath, int maxEdge = 1600)
        {
            string key = $"{rawPath}|{maxEdge}";
            if (!_greyImages.TryGetValue(key, out IOpenImage? image))
            {
                image = await Grey.OpenAsync(rawPath, new RenderOpenOptions(MaxEdge: maxEdge));
                _greyImages[key] = image;
            }
            return image;
        }

        public async Task<float> GetBaseLiftAsync(string rawPath, int maxEdge = 1600)
        {
            string key = $"{rawPath}|{maxEdge}";
            if (!_lifts.TryGetValue(key, out float lift))
            {
                IOpenImage image = await GetFujifyAsync(rawPath, maxEdge);
                lift = await Fujify.ComputeBaseLiftAsync(rawPath, image, 100);
                _lifts[key] = lift;
            }
            return lift;
        }

        public async Task<Entry> GetAsync(string rawPath, int maxEdge = 1600)
        {
            return new Entry(
                Fujify,
                Grey,
                await GetFujifyAsync(rawPath, maxEdge),
                await GetGreyAsync(rawPath, maxEdge),
                await GetBaseLiftAsync(rawPath, maxEdge));
        }

        public void Dispose()
        {
            foreach (IOpenImage image in _greyImages.Values)
            {
                image.Dispose();
            }
            foreach (IOpenImage image in _fujiImages.Values)
            {
                image.Dispose();
            }
            _greyImages.Clear();
            _fujiImages.Clear();
            Fujify.DisposeAsync().AsTask().GetAwaiter().GetResult();
            Grey.Dispose();
        }
    }
}
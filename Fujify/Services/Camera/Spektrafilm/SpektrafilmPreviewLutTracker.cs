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

namespace Fujify.Services.Camera.Spektrafilm
{
    /// <summary>
    /// Tracks which (film, paper, options) key the Spektrafilm preview LUT was
    /// composed for. Selection changes start a compose; the capture/preview
    /// steps added later only read <see cref="Current"/>, so the composed 65^3
    /// cube is reused until the key changes. A generation stamps each request so
    /// a slow compose for an older selection cannot overwrite a newer one.
    /// </summary>
    internal sealed class SpektrafilmPreviewLutTracker
    {
        private readonly object _gate = new();
        private (string FilmId, string? PaperId, string OptionsKey)? _key;
        private int _generation;
        private SpektrafilmPreviewLut? _lut;

        public SpektrafilmPreviewLut? Current
        {
            get
            {
                lock (_gate) return _lut;
            }
        }

        /// <summary>
        /// Returns true when the selection differs from the cached (and present)
        /// LUT. The caller composes and reports back through <see cref="TryComplete"/>
        /// with the returned generation.
        /// </summary>
        public bool TryBeginRequest(string filmId, string? paperId, string optionsKey, out int generation)
        {
            lock (_gate)
            {
                var key = (filmId, paperId, optionsKey);
                if (_key == key && _lut != null)
                {
                    generation = 0;
                    return false;
                }
                _key = key;
                generation = ++_generation;
                return true;
            }
        }

        /// <summary>Stores the result unless a newer request superseded this one.</summary>
        public bool TryComplete(int generation, SpektrafilmPreviewLut? lut)
        {
            lock (_gate)
            {
                if (generation != _generation) return false;
                _lut = lut;
                return true;
            }
        }

        public void Reset()
        {
            lock (_gate)
            {
                _generation++;
                _key = null;
                _lut = null;
            }
        }
    }
}

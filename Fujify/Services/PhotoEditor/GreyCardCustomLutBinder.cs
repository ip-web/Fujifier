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
    /// Keeps the custom cube in the native LUT table without re-uploading
    /// it on every render. The native finish activates only lut_kind
    /// 2..11, so the custom cube shares the PROVIA kind; the two are
    /// mutually exclusive (one film profile at a time) and the engine
    /// invalidates the official PROVIA upload whenever a custom cube
    /// takes the slot.
    ///
    /// The set/clear delegates are the seam the Fast tests fake; in the
    /// engine they are GreyCardFujifilmStage.SetLut/ClearLut.
    /// </summary>
    internal sealed class GreyCardCustomLutBinder
    {
        /// <summary>The native kind the custom cube occupies.</summary>
        public static readonly uint SlotKind = (uint)FilmProfileId.Provia;

        private readonly Func<uint, byte[], string?> _set;
        private readonly Action<uint> _clear;
        private readonly object _gate = new();
        private string? _boundKey;
        private string? _failedKey;
        private string? _lastError;

        public GreyCardCustomLutBinder(Func<uint, byte[], string?> set, Action<uint> clear)
        {
            _set = set ?? throw new ArgumentNullException(nameof(set));
            _clear = clear ?? throw new ArgumentNullException(nameof(clear));
        }

        public bool IsBound
        {
            get { lock (_gate) return _boundKey != null; }
        }

        public string? LastError
        {
            get { lock (_gate) return _lastError; }
        }

        /// <summary>Uploads <paramref name="bytes"/> once per distinct
        /// <paramref name="key"/>; a failed upload is not retried for the
        /// same key. Returns false with <see cref="LastError"/> set.</summary>
        public bool Ensure(string key, byte[] bytes)
        {
            lock (_gate)
            {
                if (string.Equals(_boundKey, key, StringComparison.Ordinal))
                {
                    return true;
                }
                if (string.Equals(_failedKey, key, StringComparison.Ordinal))
                {
                    return false;
                }

                string? error = _set(SlotKind, bytes);
                if (error != null)
                {
                    _failedKey = key;
                    _lastError = error;
                    if (_boundKey != null)
                    {
                        _clear(SlotKind);
                        _boundKey = null;
                    }
                    return false;
                }

                _boundKey = key;
                _failedKey = null;
                _lastError = null;
                return true;
            }
        }

        /// <summary>Drops the table when the selection is no longer a
        /// custom LUT; one native clear per binding.</summary>
        public void Clear()
        {
            lock (_gate)
            {
                if (_boundKey != null)
                {
                    _clear(SlotKind);
                    _boundKey = null;
                }
                _failedKey = null;
            }
        }

        /// <summary>True when this edit asks for a custom LUT on a graded
        /// frame; the neutral compare frame never binds or clears.</summary>
        public static bool IsRequested(RawEditParameters edit, bool neutralFrame) =>
            !neutralFrame && edit.FilmProfile == FilmProfileId.CustomLut;
    }
}
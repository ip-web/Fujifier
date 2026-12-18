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

using System.Threading;

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// A single-winner in-flight claim for a viewport work lane. Acquiring is
    /// an atomic compare-and-exchange, so concurrent starters cannot both win;
    /// releasing is an atomic exchange, so every exit path can release the
    /// claim exactly once without a check-then-set race.
    /// </summary>
    internal sealed class ViewportInFlightClaim
    {
        private int _held;

        /// <summary>True while some caller owns the claim.</summary>
        public bool IsHeld => Volatile.Read(ref _held) != 0;

        /// <summary>Atomically takes the claim when it is free. Returns true
        /// for exactly one contender; false when another already owns it.</summary>
        public bool TryAcquire() => Interlocked.CompareExchange(ref _held, 1, 0) == 0;

        /// <summary>Releases the claim. Returns true only for the call that
        /// actually released a held claim; a repeated release is a no-op.</summary>
        public bool Release() => Interlocked.Exchange(ref _held, 0) != 0;
    }
}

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

using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Serializes the tests that mutate process-wide environment variables for
    /// the skip ledger, so a single-process CI run cannot observe another
    /// test's FUJIFY_REQUIRE_NATIVE or FUJIFY_SKIP_LEDGER value.
    /// </summary>
    [CollectionDefinition("TestRequirements", DisableParallelization = true)]
    public sealed class TestRequirementsCollection
    {
    }
}

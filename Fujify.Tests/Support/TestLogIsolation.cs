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
using System.IO;
using System.Runtime.CompilerServices;
using Fujify.Services;

namespace Fujify.Tests
{
    /// <summary>
    /// Keeps every log line a test triggers inside the temp directory: no test may write to
    /// the real <c>{AppData}/Fujifier/logs</c>.
    /// </summary>
    internal static class TestLogIsolation
    {
        [ModuleInitializer]
        internal static void Initialize()
        {
            AppLog.LogDirectoryOverride = Path.Combine(Path.GetTempPath(), "FujifyTests", "logs");
        }
    }
}

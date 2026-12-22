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
using System.Diagnostics;

namespace Fujify.Diagnostics;

/// <summary>
/// One-shot cold-start phase marks. Values are milliseconds since this type was
/// first touched, which on Android is a few hundred milliseconds after the
/// process forked. Heads that want them in a platform log install a
/// <see cref="SetSink">sink</see> (Android routes them to logcat); everything
/// else falls back to <see cref="Debug"/>.
/// </summary>
/// <remarks>
/// Deliberately cheap and allocation-light: each mark formats one short string
/// and is called a dozen times per process, so this stays on in Release builds
/// where it is the only way to attribute startup cost on a device.
/// </remarks>
public static class StartupTrace
{
    private static readonly long OriginTicks = Stopwatch.GetTimestamp();
    private static Action<string>? _sink;

    /// <summary>Set to <see langword="false"/> to silence the marks entirely.</summary>
    public static bool Enabled { get; set; } = true;

    /// <summary>Installs the platform log sink, or clears it with <see langword="null"/>.</summary>
    public static void SetSink(Action<string>? sink) => _sink = sink;

    /// <summary>Records one startup phase.</summary>
    public static void Mark(string phase)
    {
        if (!Enabled)
        {
            return;
        }

        try
        {
            double elapsedMs = (Stopwatch.GetTimestamp() - OriginTicks) * 1000.0 / Stopwatch.Frequency;
            string line = $"{elapsedMs,8:F1} ms  {phase}";
            Action<string>? sink = _sink;
            if (sink != null)
            {
                sink(line);
            }
            else
            {
                Debug.WriteLine("[Startup] " + line);
            }
        }
        catch
        {
            // Tracing must never break startup.
        }
    }
}
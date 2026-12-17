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

namespace Fujify.Services
{
    /// <summary>
    /// One non-blocking warning for the user. The message is localized when it is
    /// shown, so a language change between the failure and the toast still reads
    /// correctly.
    /// </summary>
    public sealed class UserAlert
    {
        public UserAlert(string key, object?[] arguments)
        {
            Key = key;
            Arguments = arguments;
        }

        public string Key { get; }

        public object?[] Arguments { get; }

        public string Message => Arguments.Length == 0
            ? Localization.LocalizationManager.Tr(Key)
            : Localization.LocalizationManager.TrFormat(Key, Arguments!);
    }

    /// <summary>
    /// The single warning channel for failures that must not block the operation
    /// that hit them: settings/catalog saves, metadata writes, recovery fallbacks.
    /// Every call is written to <see cref="AppLog"/> first and then published to
    /// the toast hosts in the window roots. Subscribers may run on a worker
    /// thread; the host marshals to the UI thread.
    /// </summary>
    public static class UserAlerts
    {
        private static readonly object _lock = new();
        private static readonly HashSet<string> _raisedOnce = new(StringComparer.Ordinal);

        /// <summary>Raised for every (non-de-duplicated) warning.</summary>
        public static event Action<UserAlert>? Raised;

        /// <summary>Always publishes the warning.</summary>
        public static void Warn(string key, params object?[] arguments) =>
            Raise(key, arguments, once: false);

        /// <summary>
        /// Publishes the warning only the first time this key is seen in the
        /// process. Used by failure paths that can repeat on every keystroke or
        /// debounce tick, so the user is told once instead of being spammed.
        /// </summary>
        public static void WarnOnce(string key, params object?[] arguments) =>
            Raise(key, arguments, once: true);

        private static void Raise(string key, object?[]? arguments, bool once)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                return;
            }

            object?[] args = arguments ?? Array.Empty<object?>();
            try
            {
                AppLog.Warn(
                    "UserAlert",
                    args.Length == 0
                        ? key
                        : key + " | " + string.Join(", ", args));
            }
            catch
            {
                // Logging must never break the save path that raised the alert.
            }

            if (once)
            {
                lock (_lock)
                {
                    if (!_raisedOnce.Add(key))
                    {
                        return;
                    }
                }
            }

            try
            {
                Raised?.Invoke(new UserAlert(key, args));
            }
            catch
            {
                // A failing subscriber must not turn a recoverable save failure
                // into an exception in the caller.
            }
        }

        /// <summary>Clears once-per-process de-duplication so a test starts from a known state.</summary>
        internal static void ResetForTests()
        {
            lock (_lock)
            {
                _raisedOnce.Clear();
            }
        }
    }
}

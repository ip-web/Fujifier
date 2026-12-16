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
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Fujify.Services
{
    /// <summary>
    /// Durable, dependency-free application log. <c>Debug.WriteLine</c> is removed from
    /// Release builds by the compiler, so failures that are only "logged" that way leave
    /// no trace on a user's machine. This writer appends to
    /// <c>{ApplicationData}/Fujifier/logs/app-{yyyyMMdd}.log</c> (the same root as
    /// <c>latest_failures.log</c>), rolls at a size cap, keeps 14 days and never throws.
    /// </summary>
    public static class AppLog
    {
        internal const int DefaultRetentionDays = 14;
        internal const long DefaultMaxFileSizeBytes = 8L * 1024 * 1024;

        private static readonly object _lock = new();
        private static readonly string _sessionId = Guid.NewGuid().ToString("N").Substring(0, 8);
        private static string? _logDirectoryOverride;
        private static Func<DateTime>? _utcNowProvider;
        private static bool _sessionHeaderWritten;
        private static bool _pruneDone;

        /// <summary>Test seam: per-file size cap. Production uses <see cref="DefaultMaxFileSizeBytes"/>.</summary>
        internal static long MaxFileSizeBytes = DefaultMaxFileSizeBytes;

        /// <summary>Test seam: retention in days. Production uses <see cref="DefaultRetentionDays"/>.</summary>
        internal static int RetentionDays = DefaultRetentionDays;

        /// <summary>Test seam: overrides the log directory (never the real AppData in tests).</summary>
        internal static string? LogDirectoryOverride
        {
            get => _logDirectoryOverride;
            set => _logDirectoryOverride = value;
        }

        /// <summary>Test seam: fixed clock so no test has to sleep or depend on the wall clock.</summary>
        internal static Func<DateTime>? UtcNowProvider
        {
            get => _utcNowProvider;
            set => _utcNowProvider = value;
        }

        public static string LogDirectory =>
            _logDirectoryOverride ?? BuildDefaultLogDirectory();

        private static string BuildDefaultLogDirectory()
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrWhiteSpace(appData))
            {
                appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            }
            if (string.IsNullOrWhiteSpace(appData))
            {
                appData = Path.GetTempPath();
            }
            return Path.Combine(appData, "Fujifier", "logs");
        }

        private static DateTime UtcNow() => (_utcNowProvider ?? (() => DateTime.UtcNow))();

        public static void Info(string component, string message) => Write("INFO", component, message, null);

        public static void Warn(string component, string message, Exception? exception = null) =>
            Write("WARN", component, message, exception);

        public static void Error(string component, string message, Exception? exception = null) =>
            Write("ERROR", component, message, exception);

        public static void Fatal(string component, string message, Exception? exception = null) =>
            Write("FATAL", component, message, exception);

        /// <summary>
        /// Writes the one-per-launch session line (app version, OS, architecture, RID and
        /// optional engine versions) so a log file can be attributed to a build and machine.
        /// </summary>
        public static void EnsureSessionHeader(string? engineInfo = null)
        {
            try
            {
                DateTime now = UtcNow();
                lock (_lock)
                {
                    if (_sessionHeaderWritten) return;
                    _sessionHeaderWritten = true;
                    AppendEntryLocked(now, FormatSessionHeader(now, _sessionId, engineInfo));
                }
            }
            catch
            {
                // Logging must never take the application down.
            }
        }

        internal static string FormatSessionHeader(DateTime utcTimestamp, string sessionId, string? engineInfo)
        {
            Version? version = typeof(AppLog).Assembly.GetName().Version;
            string versionText = version != null
                ? $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}"
                : "unknown";

            var sb = new StringBuilder();
            AppendTimestamp(sb, utcTimestamp);
            sb.Append(" INFO  [App] Session started: Fujifier ").Append(versionText);
            sb.Append(" | OS: ").Append(RuntimeInformation.OSDescription);
            sb.Append(" | Arch: ").Append(RuntimeInformation.ProcessArchitecture);
            sb.Append(" | RID: ").Append(RuntimeInformation.RuntimeIdentifier);
            sb.Append(" | Session: ").Append(sessionId);
            if (!string.IsNullOrWhiteSpace(engineInfo))
            {
                sb.Append(" | Engines: ").Append(engineInfo);
            }
            sb.AppendLine();
            return sb.ToString();
        }

        internal static string FormatEntry(
            DateTime utcTimestamp, string level, string component, string message, Exception? exception)
        {
            var sb = new StringBuilder();
            AppendTimestamp(sb, utcTimestamp);
            sb.Append(' ').Append(level.PadRight(5));
            sb.Append(" [").Append(string.IsNullOrWhiteSpace(component) ? "App" : component).Append("] ");
            sb.Append(Redact(message ?? string.Empty));
            if (exception != null)
            {
                sb.AppendLine();
                sb.Append(Redact(exception.ToString()));
            }
            sb.AppendLine();
            return sb.ToString();
        }

        private static void AppendTimestamp(StringBuilder sb, DateTime utcTimestamp)
        {
            sb.Append(utcTimestamp.ToUniversalTime().ToString(
                "yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture));
        }

        private static void Write(string level, string component, string message, Exception? exception)
        {
            try
            {
                DateTime now = UtcNow();
                string entry = FormatEntry(now, level, component, message, exception);
                lock (_lock)
                {
                    AppendEntryLocked(now, entry);
                }
            }
            catch
            {
                // Logging must never take the application down.
            }
        }

        private static void AppendEntryLocked(DateTime now, string entry)
        {
            if (!_pruneDone)
            {
                _pruneDone = true;
                PruneOldLogsLocked(now);
            }

            string directory = LogDirectory;
            Directory.CreateDirectory(directory);
            string path = ResolveWritableFileLocked(directory, now, Encoding.UTF8.GetByteCount(entry));
            File.AppendAllText(path, entry, Encoding.UTF8);
        }

        private static string ResolveWritableFileLocked(string directory, DateTime now, int entryBytes)
        {
            string date = now.ToUniversalTime().ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            for (int index = 0; index < 10_000; index++)
            {
                string name = index == 0 ? $"app-{date}.log" : $"app-{date}-{index}.log";
                string path = Path.Combine(directory, name);
                var info = new FileInfo(path);
                if (!info.Exists || info.Length == 0 || info.Length + entryBytes <= MaxFileSizeBytes)
                {
                    return path;
                }
            }
            return Path.Combine(directory, $"app-{date}-overflow.log");
        }

        /// <summary>Deletes only <c>app-*.log</c> files older than the retention window.</summary>
        internal static void PruneOldLogs(DateTime utcNow)
        {
            try
            {
                lock (_lock)
                {
                    PruneOldLogsLocked(utcNow);
                }
            }
            catch
            {
                // Logging must never take the application down.
            }
        }

        private static void PruneOldLogsLocked(DateTime utcNow)
        {
            string directory = LogDirectory;
            if (!Directory.Exists(directory)) return;

            DateTime today = utcNow.ToUniversalTime().Date;
            foreach (string path in Directory.EnumerateFiles(directory, "app-*.log"))
            {
                string name = Path.GetFileName(path);
                if (name.Length < 12) continue;
                if (!DateTime.TryParseExact(
                        name.Substring(4, 8),
                        "yyyyMMdd",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None,
                        out DateTime fileDate))
                {
                    continue;
                }
                if ((today - fileDate.Date).Days > RetentionDays)
                {
                    try { File.Delete(path); } catch { }
                }
            }
        }

        /// <summary>
        /// Removes credentials from anything written to the log. Messages keep their
        /// diagnostic value; tokens, license keys and passwords never reach the file.
        /// </summary>
        internal static string Redact(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;

            // Authorization headers: "Bearer abc.def" / "Basic abc".
            text = Regex.Replace(
                text,
                @"(?i)\b(Bearer|Basic)\s+[A-Za-z0-9._~+/=-]+",
                "$1 <redacted>");

            // key=value / "key": "value" pairs for credential-looking names.
            text = Regex.Replace(
                text,
                @"(?i)(\b(?:access[_-]?token|refresh[_-]?token|id[_-]?token|auth[_-]?token|token|license[_-]?key|licen[cs]e|api[_-]?key|apikey|client[_-]?secret|secret|password|passwd|pwd|authorization|offline[_-]?token)\b\s*[""']?\s*[:=]\s*[""']?)([^""'\s,;&}\r\n]+)",
                "$1<redacted>");
            return text;
        }

        /// <summary>Resets per-process state so tests can exercise header/prune/roll logic.</summary>
        internal static void ResetSessionStateForTests()
        {
            lock (_lock)
            {
                _sessionHeaderWritten = false;
                _pruneDone = false;
            }
            MaxFileSizeBytes = DefaultMaxFileSizeBytes;
            RetentionDays = DefaultRetentionDays;
            UtcNowProvider = null;
        }
    }
}

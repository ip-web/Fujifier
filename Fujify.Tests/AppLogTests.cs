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
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Fujify.Services;
using Xunit;

namespace Fujify.Tests
{
    [Collection("AppLog")]
    [Trait("Category", "Fast")]
    public class AppLogTests : IDisposable
    {
        private readonly string _directory;
        private readonly string? _previousOverride;
        private readonly long _previousMaxFileSize;
        private readonly int _previousRetention;
        private readonly Func<DateTime>? _previousClock;

        public AppLogTests()
        {
            _directory = Path.Combine(Path.GetTempPath(), "FujifyAppLogTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);

            _previousOverride = AppLog.LogDirectoryOverride;
            _previousMaxFileSize = AppLog.MaxFileSizeBytes;
            _previousRetention = AppLog.RetentionDays;
            _previousClock = AppLog.UtcNowProvider;

            AppLog.LogDirectoryOverride = _directory;
            AppLog.ResetSessionStateForTests();
        }

        public void Dispose()
        {
            AppLog.LogDirectoryOverride = _previousOverride;
            AppLog.MaxFileSizeBytes = _previousMaxFileSize;
            AppLog.RetentionDays = _previousRetention;
            AppLog.UtcNowProvider = _previousClock;
            try { Directory.Delete(_directory, true); } catch { }
        }

        private string[] LogFiles() => Directory.GetFiles(_directory, "app-*.log");

        private string ReadAllLogs() =>
            string.Concat(LogFiles().Select(File.ReadAllText));

        [Fact]
        public void Info_WritesUtcTimestampComponentAndMessageToDailyFile()
        {
            AppLog.UtcNowProvider = () => new DateTime(2026, 12, 16, 10, 30, 0, DateTimeKind.Utc);

            AppLog.Info("TestComponent", "hello durable world");

            string path = Path.Combine(_directory, "app-20261216.log");
            Assert.True(File.Exists(path));
            Assert.Contains(
                "2026-12-16T10:30:00.000Z INFO  [TestComponent] hello durable world",
                File.ReadAllText(path));
        }

        [Theory]
        [InlineData("ar-SA")]
        [InlineData("fa-IR")]
        [InlineData("fr-FR")]
        public void FormatEntry_CurrentCultureDoesNotChangeTimestamp(string cultureName)
        {
            using var culture = new CultureScope(cultureName);
            string entry = AppLog.FormatEntry(
                new DateTime(2026, 12, 16, 10, 30, 0, DateTimeKind.Utc), "INFO", "C", "m", null);

            Assert.StartsWith("2026-12-16T10:30:00.000Z INFO  [C] m", entry);
        }

        [Fact]
        public void Error_IncludesExceptionText()
        {
            var exception = new InvalidOperationException("the native call failed");
            AppLog.Error("Native", "decode failed", exception);

            string content = ReadAllLogs();
            Assert.Contains("ERROR [Native] decode failed", content);
            Assert.Contains("InvalidOperationException: the native call failed", content);
        }

        [Theory]
        [InlineData("Authorization: Bearer abc123.def-456", "abc123.def-456")]
        [InlineData("token=super-secret-value", "super-secret-value")]
        [InlineData("{\"licenseKey\":\"ABCD-1234-EFGH\"}", "ABCD-1234-EFGH")]
        [InlineData("refresh_token: r3fr3sh", "r3fr3sh")]
        [InlineData("password=hunter2", "hunter2")]
        public void Redact_RemovesCredentialValues(string text, string secret)
        {
            string redacted = AppLog.Redact(text);

            Assert.DoesNotContain(secret, redacted);
            Assert.Contains("<redacted>", redacted);
        }

        [Fact]
        public void Redact_LeavesOrdinaryDiagnosticTextUnchanged()
        {
            const string text = "Conversion failed for D:\\Photos\\Nikon-Z6.NEF: unsupported compression";
            Assert.Equal(text, AppLog.Redact(text));
        }

        [Fact]
        public void PruneOldLogs_DeletesOnlyExpiredAppLogs()
        {
            var now = new DateTime(2026, 12, 16, 8, 0, 0, DateTimeKind.Utc);
            string expired = Path.Combine(_directory, "app-20261201.log");
            string boundary = Path.Combine(_directory, "app-20261202.log");
            string today = Path.Combine(_directory, "app-20261216-2.log");
            string failures = Path.Combine(_directory, "latest_failures.log");
            string unrelated = Path.Combine(_directory, "other.log");
            foreach (string path in new[] { expired, boundary, today, failures, unrelated })
            {
                File.WriteAllText(path, "x");
            }

            AppLog.PruneOldLogs(now);

            Assert.False(File.Exists(expired));
            Assert.True(File.Exists(boundary));
            Assert.True(File.Exists(today));
            Assert.True(File.Exists(failures));
            Assert.True(File.Exists(unrelated));
        }

        [Fact]
        public void SizeCap_RollsIntoNumberedFilesAndKeepsEveryEntry()
        {
            AppLog.MaxFileSizeBytes = 256;

            for (int i = 0; i < 20; i++)
            {
                AppLog.Info("Cap", $"entry {i} {new string('x', 40)}");
            }

            string[] files = LogFiles();
            Assert.True(files.Length > 1, $"expected a roll, got {files.Length} file(s)");
            foreach (string file in files)
            {
                Assert.True(new FileInfo(file).Length <= AppLog.MaxFileSizeBytes,
                    $"{Path.GetFileName(file)} is over the cap");
            }
            string content = ReadAllLogs();
            for (int i = 0; i < 20; i++)
            {
                Assert.Contains($"entry {i} ", content);
            }
        }

        [Fact]
        public void ConcurrentWrites_DoNotLoseEntries()
        {
            AppLog.MaxFileSizeBytes = 4 * 1024 * 1024;

            Parallel.For(0, 8, thread =>
            {
                for (int i = 0; i < 100; i++)
                {
                    AppLog.Warn("Concurrent", $"thread {thread} entry {i}");
                }
            });

            string content = ReadAllLogs();
            for (int thread = 0; thread < 8; thread++)
            {
                for (int i = 0; i < 100; i++)
                {
                    Assert.Contains($"thread {thread} entry {i}", content);
                }
            }
        }

        [Fact]
        public void SessionHeader_IsWrittenOncePerLaunch()
        {
            AppLog.EnsureSessionHeader("dnglab=1.2.3");
            AppLog.EnsureSessionHeader("dnglab=1.2.3");

            string content = ReadAllLogs();
            Assert.Equal(1, CountOccurrences(content, "Session started"));
            Assert.Contains("dnglab=1.2.3", content);
            Assert.Contains("RID:", content);
            Assert.Contains("Arch:", content);
        }

        [Fact]
        public void Write_UnwritableDirectory_DoesNotThrow()
        {
            string blockingFile = Path.Combine(_directory, "not-a-directory");
            File.WriteAllText(blockingFile, "x");
            AppLog.LogDirectoryOverride = Path.Combine(blockingFile, "logs");

            var exception = Record.Exception(() =>
            {
                AppLog.Info("Robustness", "info");
                AppLog.Warn("Robustness", "warn", new InvalidOperationException("x"));
                AppLog.Error("Robustness", "error");
                AppLog.Fatal("Robustness", "fatal");
                AppLog.EnsureSessionHeader();
            });

            Assert.Null(exception);
        }

        private static int CountOccurrences(string text, string needle)
        {
            int count = 0;
            int index = 0;
            while ((index = text.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
            {
                count++;
                index += needle.Length;
            }
            return count;
        }
    }
}

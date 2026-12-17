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
using Fujify.Localization;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Xunit;

namespace Fujify.Tests
{
    [Trait("Category", "Fast")]
    public class UserAlertsTests
    {
        public UserAlertsTests()
        {
            UserAlerts.ResetForTests();
        }

        private static List<UserAlert> Collect(out Action unsubscribe)
        {
            var raised = new List<UserAlert>();
            Action<UserAlert> listener = alert => raised.Add(alert);
            UserAlerts.Raised += listener;
            unsubscribe = () => UserAlerts.Raised -= listener;
            return raised;
        }

        [Fact]
        public void UserAlerts_Warn_PublishesTheLocalizedMessage()
        {
            var raised = Collect(out var unsubscribe);
            try
            {
                UserAlerts.Warn("AlertExportMetadataFailed");

                Assert.Contains(raised, alert => alert.Key == "AlertExportMetadataFailed");
                Assert.Equal(
                    LocalizationManager.Tr("AlertExportMetadataFailed"),
                    raised.Find(alert => alert.Key == "AlertExportMetadataFailed")!.Message);
            }
            finally
            {
                unsubscribe();
            }
        }

        [Fact]
        public void UserAlerts_WarnOnce_DeduplicatesUntilReset()
        {
            int count = 0;
            Action<UserAlert> handler = alert =>
            {
                if (alert.Key == "AlertCatalogSaveFailed") count++;
            };
            UserAlerts.Raised += handler;
            try
            {
                UserAlerts.WarnOnce("AlertCatalogSaveFailed");
                UserAlerts.WarnOnce("AlertCatalogSaveFailed");
                Assert.Equal(1, count);

                UserAlerts.ResetForTests();
                UserAlerts.WarnOnce("AlertCatalogSaveFailed");
                Assert.Equal(2, count);
            }
            finally
            {
                UserAlerts.Raised -= handler;
            }
        }

        [Fact]
        public void SettingsService_SaveFailure_RaisesTheWarningChannel()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"alerts_settings_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string blocker = Path.Combine(tempDir, "blocked");
                File.WriteAllText(blocker, "a file where the directory should be");
                var service = new SettingsService(Path.Combine(blocker, "settings.json"));

                var raised = Collect(out var unsubscribe);
                try
                {
                    service.Save();
                }
                finally
                {
                    unsubscribe();
                }

                Assert.Contains(raised, alert => alert.Key == "AlertSettingsSaveFailed");
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void PhotoCatalogService_SaveFailure_RaisesSaveFailedAndTheWarningChannel()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"alerts_catalog_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string blocker = Path.Combine(tempDir, "blocked");
                File.WriteAllText(blocker, "a file where the directory should be");
                string catalogPath = Path.Combine(blocker, "editor-catalog.json");
                string photoPath = Path.Combine(tempDir, "DSC0200.ARW");
                File.WriteAllBytes(photoPath, new byte[32]);

                var catalog = new PhotoCatalogService(catalogPath);
                bool saveFailed = false;
                catalog.SaveFailed += () => saveFailed = true;

                var raised = Collect(out var unsubscribe);
                try
                {
                    catalog.UpsertEntry(photoPath, new RawEditParameters(), persistImmediately: true);
                }
                finally
                {
                    unsubscribe();
                }

                Assert.True(saveFailed);
                Assert.Contains(raised, alert => alert.Key == "AlertCatalogSaveFailed");
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void HeifExifInjector_UnsupportedContainer_RaisesTheMetadataWarning()
        {
            var raised = Collect(out var unsubscribe);
            try
            {
                byte[] notHeic = new byte[32];
                byte[] result = HeifExifInjector.Inject(notHeic, new byte[16]);
                Assert.Same(notHeic, result);
            }
            finally
            {
                unsubscribe();
            }

            Assert.Contains(raised, alert => alert.Key == "AlertExportMetadataFailed");
        }

        [Fact]
        public void WarningToastHost_QueuesInsteadOfReplacingTheVisibleWarning()
        {
            var host = new Fujify.Controls.WarningToastHost();

            host.Show("first");
            Assert.Equal("first", host.CurrentMessage);

            host.Show("second");
            Assert.Equal("first", host.CurrentMessage);
            Assert.Equal(1, host.PendingCount);

            host.HideCurrent();
            Assert.Equal("second", host.CurrentMessage);

            host.HideCurrent();
            Assert.Equal(string.Empty, host.CurrentMessage);
        }
    }
}

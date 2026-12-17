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
using System.Threading;
using System.Threading.Tasks;
using Fujify.Models;

namespace Fujify.Services
{
    public interface IUpdateService
    {
        string CurrentVersionString { get; }
        Version CurrentVersion { get; }

        /// <summary>
        /// Queries the own-domain HTTPS update manifest to check if a newer
        /// version is available.
        /// </summary>
        /// <param name="force">If true, ignores skipped version settings.</param>
        /// <param name="ct">Cancellation token.</param>
        Task<UpdateCheckResult> CheckForUpdateAsync(bool force = false, CancellationToken ct = default);

        /// <summary>
        /// Downloads the update asset into a temporary staging path, with optional progress reporting (0.0 to 1.0).
        /// The asset must carry a SHA-256 digest; the download is aborted when the size or digest does not match.
        /// </summary>
        Task<string> DownloadUpdateAsync(UpdateAsset asset, IProgress<double>? progress = null, CancellationToken ct = default);

        /// <summary>
        /// Re-hashes the downloaded file and verifies its platform signature
        /// against the pinned publisher without launching anything.
        /// </summary>
        Task<InstallerTrustResult> VerifyInstallerAsync(string installerFilePath, UpdateAsset? expectedAsset = null, CancellationToken ct = default);

        /// <summary>
        /// Verifies the downloaded installer, then launches it only when it is
        /// verified and the platform allows an automatic launch. A non-launched
        /// result keeps the application open and offers the download folder.
        /// </summary>
        Task<InstallerLaunchResult> LaunchVerifiedInstallerAsync(string installerFilePath, UpdateAsset? expectedAsset = null, CancellationToken ct = default);

        /// <summary>Reveals a downloaded installer in the platform file manager.</summary>
        void RevealInstaller(string installerFilePath);
    }
}

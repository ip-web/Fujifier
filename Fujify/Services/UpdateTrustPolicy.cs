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
    /// Trust anchors and hard limits for the updater.
    ///
    /// The updater fails closed: an update is downloaded only when the
    /// own-domain manifest carries a SHA-256 digest, and an installer is
    /// launched only when its signature is valid AND the signer matches a pin
    /// below. The pin lists are intentionally empty until the owner provisions
    /// the hosted manifest, the Windows Authenticode certificate and the Apple
    /// notarization identity. Empty pin lists never mean "trust anything":
    /// they mean "never launch".
    /// </summary>
    public static class UpdateTrustPolicy
    {
        /// <summary>
        /// Manifest location. The exact path is owner-blocked until the file is
        /// hosted; change this constant (and the documentation) when it exists.
        /// </summary>
        public const string ManifestUrl = "https://fujifier.cc/updates/latest.json";

        public const string ManifestHost = "fujifier.cc";

        /// <summary>Maximum accepted manifest body. A manifest is a few KiB at most.</summary>
        public const int MaxManifestBytes = 64 * 1024;

        /// <summary>Maximum accepted installer download (2 GiB).</summary>
        public const long MaxDownloadBytes = 2L * 1024 * 1024 * 1024;

        public const int MaxRedirects = 5;

        public const string DownloadRootName = "Fujifier_Updates";

        public static readonly TimeSpan StaleDownloadAge = TimeSpan.FromHours(24);

        /// <summary>
        /// SHA-256 hashes of the DER-encoded Windows code-signing certificates
        /// that are allowed to publish installers. Owner-blocked: empty until
        /// the installer is Authenticode-signed.
        /// </summary>
        public static readonly IReadOnlyList<string> WindowsPublisherCertificateSha256 = Array.Empty<string>();

        /// <summary>
        /// Apple Developer Team IDs allowed to publish notarized macOS builds.
        /// Owner-blocked: empty until the macOS build is signed and notarized.
        /// </summary>
        public static readonly IReadOnlyList<string> MacTeamIds = Array.Empty<string>();

        /// <summary>
        /// Hosts an update asset may be downloaded from. The manifest itself is
        /// strictly pinned to <see cref="ManifestHost"/>; assets may also live on
        /// GitHub release infrastructure because their SHA-256 digest comes from
        /// the trusted manifest.
        /// </summary>
        public static readonly IReadOnlyList<string> AllowedDownloadHosts = new[]
        {
            ManifestHost,
            "github.com",
            "objects.githubusercontent.com",
            "release-assets.githubusercontent.com"
        };

        /// <summary>Hosts a release page (opened in a browser, never executed) may use.</summary>
        public static readonly IReadOnlyList<string> AllowedReleasePageHosts = new[]
        {
            ManifestHost,
            "github.com"
        };

        public static Uri ManifestUri => new(ManifestUrl);

        public static bool IsAllowedManifestUri(Uri? uri) =>
            IsAllowedHttpsUri(uri, new[] { ManifestHost });

        public static bool IsAllowedDownloadUri(Uri? uri) =>
            IsAllowedHttpsUri(uri, AllowedDownloadHosts);

        public static bool IsAllowedReleasePageUri(Uri? uri) =>
            IsAllowedHttpsUri(uri, AllowedReleasePageHosts);

        /// <summary>
        /// An update/trust URL must be absolute HTTPS, must not embed
        /// credentials and must target one of the allowed hosts on the default
        /// HTTPS port.
        /// </summary>
        public static bool IsAllowedHttpsUri(Uri? uri, IReadOnlyCollection<string> allowedHosts)
        {
            if (uri == null || !uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps) return false;
            if (!string.IsNullOrEmpty(uri.UserInfo)) return false;
            if (!uri.IsDefaultPort) return false;

            foreach (string host in allowedHosts)
            {
                if (string.Equals(uri.Host, host, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }
    }

    /// <summary>
    /// A manifest, download or signature failed a trust check. Callers treat it
    /// as a hard failure and never fall back to launching the file.
    /// </summary>
    public sealed class UpdateTrustException : Exception
    {
        public UpdateTrustException(string message) : base(message) { }

        public UpdateTrustException(string message, Exception innerException) : base(message, innerException) { }
    }
}

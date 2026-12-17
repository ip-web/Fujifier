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
using System.Runtime.InteropServices;
using Fujify.Models;

namespace Fujify.Services
{
    /// <summary>
    /// The pins an installer must match before it may be launched. The default
    /// policy reads the owner-configurable constants in
    /// <see cref="UpdateTrustPolicy"/>; tests inject explicit pins.
    /// </summary>
    public sealed class InstallerTrustPolicy
    {
        public IReadOnlyList<string> WindowsPublisherCertificateSha256 { get; init; } =
            UpdateTrustPolicy.WindowsPublisherCertificateSha256;

        public IReadOnlyList<string> MacTeamIds { get; init; } =
            UpdateTrustPolicy.MacTeamIds;

        public static InstallerTrustPolicy Default { get; } = new();
    }

    /// <summary>
    /// Pure trust decision: a signature is usable only when the platform
    /// verified it AND the signer matches a configured pin. No pin configured
    /// means the answer is always "do not launch", never "trust anything".
    /// </summary>
    public static class InstallerTrustEvaluator
    {
        public static InstallerTrustResult Evaluate(
            InstallerSignatureInfo signature,
            InstallerTrustPolicy policy,
            OSPlatform platform)
        {
            if (signature == null) throw new ArgumentNullException(nameof(signature));
            if (policy == null) throw new ArgumentNullException(nameof(policy));

            switch (signature.Status)
            {
                case InstallerSignatureStatus.Unsigned:
                    return InstallerTrustResult.NotVerified(
                        InstallerTrustStatus.SignatureMissing,
                        signature.Detail ?? "The installer is not code-signed.");
                case InstallerSignatureStatus.Invalid:
                    return InstallerTrustResult.NotVerified(
                        InstallerTrustStatus.SignatureInvalid,
                        signature.Detail ?? "The installer signature is not valid.");
                case InstallerSignatureStatus.Unknown:
                    return InstallerTrustResult.NotVerified(
                        InstallerTrustStatus.VerificationUnavailable,
                        signature.Detail ?? "The installer signature could not be verified on this platform.");
            }

            if (platform == OSPlatform.Windows)
            {
                if (policy.WindowsPublisherCertificateSha256.Count == 0)
                {
                    return InstallerTrustResult.NotVerified(
                        InstallerTrustStatus.PublisherNotPinned,
                        "No Windows publisher certificate is pinned in this build; refusing to launch the installer.");
                }

                if (!MatchesAnyPin(signature.SignerPin, policy.WindowsPublisherCertificateSha256))
                {
                    return InstallerTrustResult.NotVerified(
                        InstallerTrustStatus.PublisherMismatch,
                        $"The installer signer '{signature.SignerIdentity ?? signature.SignerPin ?? "unknown"}' does not match the pinned publisher.");
                }

                return InstallerTrustResult.Verified(
                    signature.SignerIdentity,
                    "Authenticode signature, certificate chain and publisher pin verified.");
            }

            if (platform == OSPlatform.OSX)
            {
                if (policy.MacTeamIds.Count == 0)
                {
                    return InstallerTrustResult.NotVerified(
                        InstallerTrustStatus.PublisherNotPinned,
                        "No Apple Developer Team ID is pinned in this build; refusing to launch the installer.");
                }

                if (!MatchesAnyPin(signature.SignerPin, policy.MacTeamIds))
                {
                    return InstallerTrustResult.NotVerified(
                        InstallerTrustStatus.PublisherMismatch,
                        $"The installer signer '{signature.SignerIdentity ?? signature.SignerPin ?? "unknown"}' does not match the pinned Apple team.");
                }

                return InstallerTrustResult.Verified(
                    signature.SignerIdentity,
                    "Code signature, Gatekeeper assessment, notarization ticket and team pin verified.");
            }

            return InstallerTrustResult.NotVerified(
                InstallerTrustStatus.UnsupportedPlatform,
                "Automatic installer verification is only supported on Windows and macOS.");
        }

        /// <summary>Normalizes a pin for comparison (hex pins may carry separators).</summary>
        public static string? NormalizePin(string? pin)
        {
            if (string.IsNullOrWhiteSpace(pin)) return null;

            string clean = pin.Trim();
            if (clean.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            {
                clean = clean.Substring("sha256:".Length);
            }

            char[] buffer = new char[clean.Length];
            int length = 0;
            foreach (char c in clean)
            {
                if (c == ' ' || c == ':' || c == '-') continue;
                buffer[length++] = c;
            }
            return length == 0 ? null : new string(buffer, 0, length);
        }

        private static bool MatchesAnyPin(string? actual, IReadOnlyList<string> pins)
        {
            string? normalizedActual = NormalizePin(actual);
            if (normalizedActual == null) return false;

            foreach (string pin in pins)
            {
                string? normalizedPin = NormalizePin(pin);
                if (normalizedPin != null &&
                    string.Equals(normalizedActual, normalizedPin, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }
    }
}

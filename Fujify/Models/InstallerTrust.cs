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

namespace Fujify.Models
{
    /// <summary>Result of asking the platform whether a file carries a valid code signature.</summary>
    public enum InstallerSignatureStatus
    {
        Unknown = 0,
        Unsigned = 1,
        Invalid = 2,
        Valid = 3
    }

    /// <summary>
    /// Platform signature facts. <see cref="SignerPin"/> is the value a trust
    /// policy pins: the SHA-256 of the signer certificate DER on Windows, or the
    /// Apple Developer Team ID on macOS.
    /// </summary>
    public sealed record InstallerSignatureInfo(
        InstallerSignatureStatus Status,
        string? SignerIdentity = null,
        string? SignerPin = null,
        string? Detail = null)
    {
        public static InstallerSignatureInfo Unsigned(string? detail = null) =>
            new(InstallerSignatureStatus.Unsigned, Detail: detail);

        public static InstallerSignatureInfo Invalid(string? detail = null) =>
            new(InstallerSignatureStatus.Invalid, Detail: detail);

        public static InstallerSignatureInfo Unknown(string? detail = null) =>
            new(InstallerSignatureStatus.Unknown, Detail: detail);

        public static InstallerSignatureInfo Valid(string? signerIdentity, string? signerPin, string? detail = null) =>
            new(InstallerSignatureStatus.Valid, signerIdentity, signerPin, detail);
    }

    /// <summary>Why an installer may or may not be launched.</summary>
    public enum InstallerTrustStatus
    {
        Verified = 0,
        FileMissing,
        FileTooLarge,
        DigestMissing,
        HashMismatch,
        SignatureMissing,
        SignatureInvalid,
        VerificationUnavailable,
        PublisherNotPinned,
        PublisherMismatch,
        UnsupportedPlatform
    }

    /// <summary>Outcome of the pre-launch trust evaluation.</summary>
    public sealed record InstallerTrustResult(
        InstallerTrustStatus Status,
        bool IsVerified,
        string? SignerIdentity = null,
        string? Detail = null)
    {
        public static InstallerTrustResult Verified(string? signerIdentity, string? detail = null) =>
            new(InstallerTrustStatus.Verified, true, signerIdentity, detail);

        public static InstallerTrustResult NotVerified(InstallerTrustStatus status, string detail) =>
            new(status, false, Detail: detail);
    }

    /// <summary>
    /// Outcome of attempting to launch a verified installer. Only
    /// <see cref="Launched"/> permits the updater to exit; every other result
    /// keeps the application open and offers the download folder instead.
    /// </summary>
    public sealed record InstallerLaunchResult(
        bool Launched,
        bool CanReveal,
        InstallerTrustResult Trust,
        string? InstallerPath = null,
        string? FolderPath = null);
}

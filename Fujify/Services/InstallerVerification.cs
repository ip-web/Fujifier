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
using System.Threading;
using System.Threading.Tasks;
using Fujify.Common;
using Fujify.Models;

namespace Fujify.Services
{
    /// <summary>
    /// Platform seam for installer signature verification. Tests substitute a
    /// fake so the launch policy can be exercised without certificates.
    /// </summary>
    public interface IInstallerSignatureVerifier
    {
        Task<InstallerSignatureInfo> VerifySignatureAsync(string filePath, CancellationToken ct = default);
    }

    /// <summary>
    /// Seam around the two side effects of an update: starting the installer and
    /// revealing the download folder.
    /// </summary>
    public interface IInstallerLauncher
    {
        bool Launch(string filePath);
        void RevealInFolder(string filePath);
    }

    /// <summary>
    /// Dispatches to the native verifier for the current platform. Anything
    /// other than Windows or macOS reports <see cref="InstallerSignatureStatus.Unknown"/>,
    /// which the trust evaluator turns into "do not launch".
    /// </summary>
    public sealed class PlatformInstallerSignatureVerifier : IInstallerSignatureVerifier
    {
        public Task<InstallerSignatureInfo> VerifySignatureAsync(string filePath, CancellationToken ct = default)
        {
            if (OperatingSystem.IsWindows())
            {
                return Task.FromResult(WindowsAuthenticodeVerifier.Verify(filePath));
            }

            if (OperatingSystem.IsMacOS())
            {
                return MacInstallerSignatureVerifier.VerifyAsync(filePath, ct);
            }

            return Task.FromResult(InstallerSignatureInfo.Unknown(
                "Automatic installer signature verification is not available on this platform."));
        }
    }

    /// <summary>
    /// Default launcher. It starts an installer only on Windows; on every other
    /// platform it reveals the download instead, because a downloaded archive or
    /// app bundle must never be handed to the shell opener automatically.
    /// </summary>
    public sealed class ShellInstallerLauncher : IInstallerLauncher
    {
        public bool Launch(string filePath)
        {
            try
            {
                if (OperatingSystem.IsWindows())
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = filePath,
                        UseShellExecute = true
                    });
                    return true;
                }

                CrossPlatformLauncher.RevealFileInFolder(filePath);
                return false;
            }
            catch (Exception ex)
            {
                AppLog.Warn("Update", "Failed to launch installer", ex);
                return false;
            }
        }

        public void RevealInFolder(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return;
            CrossPlatformLauncher.RevealFileInFolder(filePath);
        }
    }
}

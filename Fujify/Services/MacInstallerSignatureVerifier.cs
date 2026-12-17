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
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Fujify.Models;

namespace Fujify.Services
{
    /// <summary>
    /// macOS verification: code signature (codesign), Gatekeeper assessment
    /// (spctl) and notarization ticket (stapler), then extraction of the Apple
    /// Developer Team ID for pinning. Archives are deliberately not verified in
    /// place; they are only ever revealed in Finder, never auto-opened.
    /// </summary>
    internal static class MacInstallerSignatureVerifier
    {
        private static readonly Regex TeamIdRegex =
            new(@"TeamIdentifier\s*=\s*(\S+)", RegexOptions.Compiled);

        public static async Task<InstallerSignatureInfo> VerifyAsync(string filePath, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(filePath) ||
                (!File.Exists(filePath) && !Directory.Exists(filePath)))
            {
                return InstallerSignatureInfo.Unknown("The installer file does not exist.");
            }

            if (!OperatingSystem.IsMacOS())
            {
                return InstallerSignatureInfo.Unknown(
                    "macOS signature verification can only run on macOS.");
            }

            string extension = Path.GetExtension(filePath);
            if (extension.Equals(".zip", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".dmg", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".pkg", StringComparison.OrdinalIgnoreCase))
            {
                return InstallerSignatureInfo.Unknown(
                    "Archive installers cannot be verified in place. Open the download folder and install manually.");
            }

            try
            {
                ProcessResult codesign = await RunAsync(
                    "codesign", new[] { "--verify", "--deep", "--strict", filePath }, ct);
                if (codesign.ExitCode != 0)
                {
                    return InstallerSignatureInfo.Invalid(
                        $"codesign rejected the installer: {Trim(codesign.StandardError)}");
                }

                ProcessResult gatekeeper = await RunAsync(
                    "spctl", new[] { "--assess", "--type", "execute", "--verbose=4", filePath }, ct);
                if (gatekeeper.ExitCode != 0)
                {
                    return InstallerSignatureInfo.Invalid(
                        $"Gatekeeper rejected the installer: {Trim(gatekeeper.StandardError)}");
                }

                ProcessResult notarization = await RunAsync(
                    "xcrun", new[] { "stapler", "validate", filePath }, ct);
                if (notarization.ExitCode != 0)
                {
                    return InstallerSignatureInfo.Invalid(
                        $"The installer has no notarization ticket: {Trim(notarization.StandardError)}");
                }

                ProcessResult details = await RunAsync(
                    "codesign", new[] { "-dv", "--verbose=4", filePath }, ct);
                Match teamMatch = TeamIdRegex.Match(details.StandardError + details.StandardOutput);
                string? teamId = teamMatch.Success ? teamMatch.Groups[1].Value : null;

                return InstallerSignatureInfo.Valid(
                    "Apple Developer ID",
                    teamId,
                    "Code signature, Gatekeeper assessment and notarization ticket verified.");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return InstallerSignatureInfo.Unknown(
                    $"macOS signature verification could not run: {ex.Message}");
            }
        }

        private static async Task<ProcessResult> RunAsync(
            string fileName, IReadOnlyList<string> arguments, CancellationToken ct)
        {
            var startInfo = new ProcessStartInfo(fileName)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            foreach (string argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }

            using Process process = Process.Start(startInfo)
                ?? throw new InvalidOperationException($"Could not start '{fileName}'.");
            Task<string> standardOutput = process.StandardOutput.ReadToEndAsync(ct);
            Task<string> standardError = process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);
            return new ProcessResult(process.ExitCode, await standardOutput, await standardError);
        }

        private static string Trim(string value)
        {
            string trimmed = value.Trim();
            return trimmed.Length <= 512 ? trimmed : trimmed.Substring(0, 512) + "...";
        }

        private readonly record struct ProcessResult(
            int ExitCode, string StandardOutput, string StandardError);
    }
}

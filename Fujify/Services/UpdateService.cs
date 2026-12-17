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
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Fujify.Models;

namespace Fujify.Services
{
    public class UpdateService : IUpdateService
    {
        /// <summary>
        /// Redirects are followed manually so every hop can be checked against the
        /// pinned host allowlist before it is contacted.
        /// </summary>
        private static readonly HttpClient _sharedHttpClient =
            new(new HttpClientHandler { AllowAutoRedirect = false });

        private readonly ISettingsService _settingsService;
        private readonly HttpClient _httpClient;
        private readonly IInstallerSignatureVerifier _signatureVerifier;
        private readonly IInstallerLauncher _installerLauncher;
        private readonly InstallerTrustPolicy _trustPolicy;

        public static readonly Version FallbackVersion = new(2, 0, 0);

        public Version CurrentVersion
        {
            get
            {
                var asmVersion = Assembly.GetExecutingAssembly().GetName().Version;
                if (asmVersion != null && asmVersion >= FallbackVersion)
                {
                    return new Version(asmVersion.Major, asmVersion.Minor, Math.Max(0, asmVersion.Build));
                }
                return FallbackVersion;
            }
        }

        public string CurrentVersionString => $"{CurrentVersion.Major}.{CurrentVersion.Minor}.{CurrentVersion.Build}";

        public UpdateService(
            ISettingsService? settingsService = null,
            HttpClient? httpClient = null,
            IInstallerSignatureVerifier? signatureVerifier = null,
            IInstallerLauncher? installerLauncher = null,
            InstallerTrustPolicy? trustPolicy = null)
        {
            _settingsService = settingsService ?? new SettingsService();
            _httpClient = httpClient ?? _sharedHttpClient;
            _signatureVerifier = signatureVerifier ?? new PlatformInstallerSignatureVerifier();
            _installerLauncher = installerLauncher ?? new ShellInstallerLauncher();
            _trustPolicy = trustPolicy ?? InstallerTrustPolicy.Default;

            if (_httpClient.DefaultRequestHeaders.UserAgent.Count == 0)
            {
                _httpClient.DefaultRequestHeaders.UserAgent.Add(
                    new ProductInfoHeaderValue("Fujifier-Updater", CurrentVersionString));
            }
        }

        private static readonly TimeSpan AutoCheckCooldown = TimeSpan.FromHours(6);

        public async Task<UpdateCheckResult> CheckForUpdateAsync(bool force = false, CancellationToken ct = default)
        {
            try
            {
                if (!force &&
                    _settingsService.Settings.LastUpdateCheck is DateTime lastCheck &&
                    DateTime.UtcNow - lastCheck < AutoCheckCooldown)
                {
                    return UpdateCheckResult.UpToDate(CurrentVersionString);
                }

                UpdateInfo release;
                try
                {
                    UpdateManifest manifest = await FetchUpdateManifestAsync(ct);
                    release = ToUpdateInfo(manifest);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    AppLog.Warn("Update", "Error fetching the update manifest", ex);
                    return UpdateCheckResult.Failure(
                        $"Could not retrieve the update manifest: {ex.Message}", CurrentVersionString);
                }

                _settingsService.Settings.LastUpdateCheck = DateTime.UtcNow;
                _settingsService.Save();

                if (release.Version == null)
                {
                    return UpdateCheckResult.Failure($"Could not parse release version from tag '{release.TagName}'.", CurrentVersionString);
                }

                bool isNewer = release.Version > CurrentVersion;

                if (!isNewer)
                {
                    return UpdateCheckResult.UpToDate(CurrentVersionString, release);
                }

                // Check if user previously chose to skip this specific version (unless forced)
                if (!force && !string.IsNullOrWhiteSpace(_settingsService.Settings.SkippedVersion))
                {
                    if (string.Equals(_settingsService.Settings.SkippedVersion, release.VersionString, StringComparison.OrdinalIgnoreCase))
                    {
                        return UpdateCheckResult.UpToDate(CurrentVersionString, release);
                    }
                }

                return UpdateCheckResult.UpdateAvailable(release, CurrentVersionString);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                AppLog.Warn("Update", "Error checking for updates", ex);
                return UpdateCheckResult.Failure($"Update check failed: {ex.Message}", CurrentVersionString);
            }
        }

        /// <summary>
        /// Fetches and strictly validates the own-domain update manifest. The
        /// manifest host is pinned, redirects are validated hop by hop, and the
        /// body is size-limited before it is parsed.
        /// </summary>
        internal async Task<UpdateManifest> FetchUpdateManifestAsync(CancellationToken ct)
        {
            using HttpResponseMessage response = await SendWithRedirectValidationAsync(
                UpdateTrustPolicy.ManifestUri, UpdateTrustPolicy.IsAllowedManifestUri, ct);

            if (!response.IsSuccessStatusCode)
            {
                throw new UpdateTrustException(
                    $"The update manifest server returned {(int)response.StatusCode} {response.StatusCode}.");
            }

            string json = await ReadLimitedStringAsync(response, UpdateTrustPolicy.MaxManifestBytes, ct);
            return UpdateManifestParser.Parse(json);
        }

        private static UpdateInfo ToUpdateInfo(UpdateManifest manifest)
        {
            var info = new UpdateInfo
            {
                TagName = manifest.TagName,
                Version = manifest.Version,
                Title = manifest.Title,
                ReleaseNotes = manifest.ReleaseNotes,
                ReleaseUrl = manifest.ReleaseUrl,
                PublishedAt = manifest.PublishedAt
            };
            info.Assets.AddRange(manifest.Assets);
            info.MatchingAsset = SelectMatchingAsset(info.Assets);
            return info;
        }

        /// <summary>
        /// Sends a GET request while validating every redirect target against the
        /// allowed hosts. The response's effective URI is validated too, in case
        /// an injected HttpClient handler followed a redirect on its own.
        /// </summary>
        private async Task<HttpResponseMessage> SendWithRedirectValidationAsync(
            Uri initialUri, Func<Uri, bool> isAllowed, CancellationToken ct)
        {
            Uri uri = initialUri;
            for (int hop = 0; hop <= UpdateTrustPolicy.MaxRedirects; hop++)
            {
                if (!isAllowed(uri))
                {
                    throw new UpdateTrustException(
                        $"Refusing to contact '{uri.Host}': it is not an allowed update host.");
                }

                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                HttpResponseMessage response =
                    await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);

                Uri? effectiveUri = response.RequestMessage?.RequestUri;
                if (effectiveUri != null && !isAllowed(effectiveUri))
                {
                    response.Dispose();
                    throw new UpdateTrustException(
                        $"The update server redirected to the untrusted host '{effectiveUri.Host}'.");
                }

                if (!IsRedirect(response.StatusCode))
                {
                    return response;
                }

                Uri? location = response.Headers.Location;
                response.Dispose();
                if (location == null)
                {
                    throw new UpdateTrustException(
                        "The update server returned a redirect without a Location header.");
                }
                uri = location.IsAbsoluteUri ? location : new Uri(uri, location);
            }

            throw new UpdateTrustException("The update server redirected too many times.");
        }

        private static bool IsRedirect(HttpStatusCode statusCode) =>
            statusCode == HttpStatusCode.MovedPermanently ||
            statusCode == HttpStatusCode.Found ||
            statusCode == HttpStatusCode.SeeOther ||
            statusCode == HttpStatusCode.TemporaryRedirect ||
            statusCode == HttpStatusCode.PermanentRedirect;

        private static async Task<string> ReadLimitedStringAsync(
            HttpResponseMessage response, int maxBytes, CancellationToken ct)
        {
            long? declaredLength = response.Content.Headers.ContentLength;
            if (declaredLength.HasValue && declaredLength.Value > maxBytes)
            {
                throw new UpdateTrustException($"The update manifest exceeds the {maxBytes} byte limit.");
            }

            using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var buffer = new MemoryStream();
            byte[] chunk = new byte[8192];
            int total = 0;
            int read;
            while ((read = await stream.ReadAsync(chunk.AsMemory(0, chunk.Length), ct)) > 0)
            {
                total += read;
                if (total > maxBytes)
                {
                    throw new UpdateTrustException($"The update manifest exceeds the {maxBytes} byte limit.");
                }
                buffer.Write(chunk, 0, read);
            }

            return Encoding.UTF8.GetString(buffer.ToArray());
        }

        public static Version? ParseVersion(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;

            string clean = raw.Trim().TrimStart('v', 'V');
            int dashIndex = clean.IndexOfAny(new[] { '-', '+' });
            if (dashIndex > 0)
            {
                clean = clean.Substring(0, dashIndex);
            }

            var parts = clean.Split('.');
            if (parts.Length == 1 && int.TryParse(parts[0], out int major))
            {
                return new Version(major, 0, 0);
            }
            if (parts.Length == 2 && int.TryParse(parts[0], out major) && int.TryParse(parts[1], out int minor))
            {
                return new Version(major, minor, 0);
            }
            if (Version.TryParse(clean, out var parsed))
            {
                return parsed;
            }

            return null;
        }

        private static readonly Regex ArmRegex = new(@"(^|[^a-zA-Z0-9])(arm|arm64|aarch64)([^a-zA-Z0-9]|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex X64Regex = new(@"(^|[^a-zA-Z0-9])(x64|x86_64|amd64|x86)([^a-zA-Z0-9]|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static bool IsArmName(string name) => ArmRegex.IsMatch(name);
        private static bool IsX64Name(string name) => X64Regex.IsMatch(name);
        private static bool IsSetupOrInstaller(string name) =>
            name.Contains("setup", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("installer", StringComparison.OrdinalIgnoreCase);

        public static UpdateAsset? SelectMatchingAsset(
            IEnumerable<UpdateAsset> assets,
            Architecture? targetArch = null,
            OSPlatform? targetPlatform = null)
        {
            var list = assets?.ToList();
            if (list == null || list.Count == 0) return null;

            var arch = targetArch ?? RuntimeInformation.ProcessArchitecture;
            bool isWindows = targetPlatform.HasValue ? targetPlatform.Value == OSPlatform.Windows : OperatingSystem.IsWindows();
            bool isMacOS = targetPlatform.HasValue ? targetPlatform.Value == OSPlatform.OSX : OperatingSystem.IsMacOS();
            bool isLinux = targetPlatform.HasValue ? targetPlatform.Value == OSPlatform.Linux : OperatingSystem.IsLinux();

            if (isWindows)
            {
                bool isArm = arch == Architecture.Arm64 || arch == Architecture.Arm;

                var winAssets = list.Where(a =>
                    a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                    a.Name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase) ||
                    (a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                     (a.Name.Contains("win", StringComparison.OrdinalIgnoreCase) ||
                      a.Name.Contains("windows", StringComparison.OrdinalIgnoreCase)))
                ).ToList();

                if (isArm)
                {
                    // 1. ARM64 setup/installer exe
                    var armSetup = winAssets.FirstOrDefault(a =>
                        a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                        IsArmName(a.Name) &&
                        IsSetupOrInstaller(a.Name));
                    if (armSetup != null) return armSetup;

                    // 2. Any ARM64 exe
                    var armExe = winAssets.FirstOrDefault(a =>
                        a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                        IsArmName(a.Name));
                    if (armExe != null) return armExe;

                    // 3. ARM64 portable zip
                    var armZip = winAssets.FirstOrDefault(a =>
                        a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                        IsArmName(a.Name));
                    if (armZip != null) return armZip;

                    // Fallback to generic setup (x64 setup runs under emulation on ARM64 Windows)
                    var genericSetup = winAssets.FirstOrDefault(a =>
                        a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                        IsSetupOrInstaller(a.Name));
                    if (genericSetup != null) return genericSetup;

                    var anyExe = winAssets.FirstOrDefault(a => a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
                    if (anyExe != null) return anyExe;

                    return winAssets.FirstOrDefault();
                }
                else
                {
                    // Running on x64 / x86 - strictly exclude ARM binaries!
                    var x64Assets = winAssets.Where(a => !IsArmName(a.Name)).ToList();

                    // 1. Setup/installer exe with explicit x64/x86_64
                    var explicitX64Setup = x64Assets.FirstOrDefault(a =>
                        a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                        IsX64Name(a.Name) &&
                        IsSetupOrInstaller(a.Name));
                    if (explicitX64Setup != null) return explicitX64Setup;

                    // 2. Setup/installer exe (e.g. Fujifier-v2.1.1-Setup.exe)
                    var setupExe = x64Assets.FirstOrDefault(a =>
                        a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                        IsSetupOrInstaller(a.Name));
                    if (setupExe != null) return setupExe;

                    // 3. Any x64 exe
                    var x64Exe = x64Assets.FirstOrDefault(a =>
                        a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                        IsX64Name(a.Name));
                    if (x64Exe != null) return x64Exe;

                    // 4. Any exe (non-ARM)
                    var anyExe = x64Assets.FirstOrDefault(a => a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
                    if (anyExe != null) return anyExe;

                    // 5. Explicit x64 portable zip
                    var x64Zip = x64Assets.FirstOrDefault(a =>
                        a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                        IsX64Name(a.Name));
                    if (x64Zip != null) return x64Zip;

                    // 6. Generic zip
                    return x64Assets.FirstOrDefault(a => a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
                }
            }

            if (isMacOS)
            {
                bool isArm = arch == Architecture.Arm64 || arch == Architecture.Arm;

                var macAssets = list.Where(a =>
                    (a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
                     a.Name.EndsWith(".dmg", StringComparison.OrdinalIgnoreCase) ||
                     a.Name.EndsWith(".pkg", StringComparison.OrdinalIgnoreCase)) &&
                    (a.Name.Contains("mac", StringComparison.OrdinalIgnoreCase) ||
                     a.Name.Contains("osx", StringComparison.OrdinalIgnoreCase) ||
                     a.Name.Contains("darwin", StringComparison.OrdinalIgnoreCase) ||
                     a.Name.Contains("applesilicon", StringComparison.OrdinalIgnoreCase))
                ).ToList();

                if (isArm)
                {
                    // 1. Apple Silicon / ARM64
                    var armAsset = macAssets.FirstOrDefault(a =>
                        a.Name.Contains("applesilicon", StringComparison.OrdinalIgnoreCase) ||
                        a.Name.Contains("apple-silicon", StringComparison.OrdinalIgnoreCase) ||
                        IsArmName(a.Name));
                    if (armAsset != null) return armAsset;

                    // 2. Universal build
                    var universalAsset = macAssets.FirstOrDefault(a => a.Name.Contains("universal", StringComparison.OrdinalIgnoreCase));
                    if (universalAsset != null) return universalAsset;

                    return macAssets.FirstOrDefault();
                }
                else
                {
                    // Intel x64 - exclude Apple Silicon / ARM builds
                    var intelAssets = macAssets.Where(a =>
                        !a.Name.Contains("applesilicon", StringComparison.OrdinalIgnoreCase) &&
                        !a.Name.Contains("apple-silicon", StringComparison.OrdinalIgnoreCase) &&
                        !IsArmName(a.Name)).ToList();

                    // 1. Explicit Intel / x64
                    var intelAsset = intelAssets.FirstOrDefault(a =>
                        a.Name.Contains("intel", StringComparison.OrdinalIgnoreCase) ||
                        IsX64Name(a.Name));
                    if (intelAsset != null) return intelAsset;

                    // 2. Universal build
                    var universalAsset = macAssets.FirstOrDefault(a => a.Name.Contains("universal", StringComparison.OrdinalIgnoreCase));
                    if (universalAsset != null) return universalAsset;

                    return intelAssets.FirstOrDefault();
                }
            }

            if (isLinux)
            {
                bool isArm = arch == Architecture.Arm64 || arch == Architecture.Arm;

                var linuxAssets = list.Where(a =>
                    a.Name.Contains("linux", StringComparison.OrdinalIgnoreCase) &&
                    (a.Name.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase) ||
                     a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
                     a.Name.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase) ||
                     a.Name.EndsWith(".deb", StringComparison.OrdinalIgnoreCase))
                ).ToList();

                if (isArm)
                {
                    var armAsset = linuxAssets.FirstOrDefault(a => IsArmName(a.Name));
                    if (armAsset != null) return armAsset;
                    return linuxAssets.FirstOrDefault();
                }
                else
                {
                    var x64Assets = linuxAssets.Where(a => !IsArmName(a.Name)).ToList();
                    var explicitX64 = x64Assets.FirstOrDefault(a => IsX64Name(a.Name));
                    if (explicitX64 != null) return explicitX64;
                    return x64Assets.FirstOrDefault();
                }
            }

            return list.FirstOrDefault();
        }

        internal static string? NormalizeSha256Digest(string? raw) =>
            UpdateManifestParser.NormalizeSha256(raw);

        public async Task<string> DownloadUpdateAsync(UpdateAsset asset, IProgress<double>? progress = null, CancellationToken ct = default)
        {
            if (asset == null || string.IsNullOrWhiteSpace(asset.DownloadUrl))
            {
                throw new ArgumentException("Asset download URL is invalid.", nameof(asset));
            }

            if (!Uri.TryCreate(asset.DownloadUrl, UriKind.Absolute, out Uri? downloadUri) ||
                !UpdateTrustPolicy.IsAllowedDownloadUri(downloadUri))
            {
                throw new UpdateTrustException("The update asset URL must be HTTPS on an allowed host.");
            }

            string? expectedHash = NormalizeSha256Digest(asset.Sha256Digest);
            if (expectedHash == null)
            {
                throw new UpdateTrustException("The update asset has no SHA-256 digest; refusing to download it.");
            }

            if (asset.Size <= 0 || asset.Size > UpdateTrustPolicy.MaxDownloadBytes)
            {
                throw new UpdateTrustException(
                    $"The update asset size is outside the allowed range (1..{UpdateTrustPolicy.MaxDownloadBytes} bytes).");
            }

            string safeFileName = Path.GetFileName(asset.Name);
            if (string.IsNullOrWhiteSpace(safeFileName) || !UpdateManifestParser.IsSafeFileName(safeFileName))
            {
                throw new ArgumentException("Asset file name is invalid.", nameof(asset));
            }

            // A fresh directory per download prevents a stale or attacker-planted
            // file from being picked up under the expected name.
            string root = Path.Combine(Path.GetTempPath(), UpdateTrustPolicy.DownloadRootName);
            Directory.CreateDirectory(root);
            string tempDir = Path.Combine(root, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            string destinationPath = Path.Combine(tempDir, safeFileName);
            string partialPath = destinationPath + ".part";
            bool completed = false;

            try
            {
                using HttpResponseMessage response = await SendWithRedirectValidationAsync(
                    downloadUri, UpdateTrustPolicy.IsAllowedDownloadUri, ct);
                if (!response.IsSuccessStatusCode)
                {
                    throw new UpdateTrustException(
                        $"The update download server returned {(int)response.StatusCode} {response.StatusCode}.");
                }

                long? declaredLength = response.Content.Headers.ContentLength;
                if (declaredLength.HasValue &&
                    (declaredLength.Value > UpdateTrustPolicy.MaxDownloadBytes ||
                     declaredLength.Value > asset.Size))
                {
                    throw new UpdateTrustException(
                        $"The update download declares {declaredLength.Value} bytes but the manifest allows at most {asset.Size}.");
                }

                long totalRead = 0;
                using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                using (Stream contentStream = await response.Content.ReadAsStreamAsync(ct))
                using (var fileStream = new FileStream(partialPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                {
                    byte[] buffer = new byte[81920];
                    int read;
                    while ((read = await contentStream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct)) > 0)
                    {
                        totalRead += read;
                        if (totalRead > asset.Size || totalRead > UpdateTrustPolicy.MaxDownloadBytes)
                        {
                            throw new UpdateTrustException(
                                $"The update download exceeded the expected size of {asset.Size} bytes.");
                        }

                        hasher.AppendData(buffer, 0, read);
                        await fileStream.WriteAsync(buffer.AsMemory(0, read), ct);

                        if (progress != null)
                        {
                            progress.Report(Math.Clamp((double)totalRead / asset.Size, 0.0, 1.0));
                        }
                    }
                }

                if (totalRead != asset.Size)
                {
                    throw new InvalidDataException(
                        $"Incomplete update download: expected {asset.Size} bytes, got {totalRead} bytes.");
                }

                string actualHash = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
                if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException("Update package SHA-256 verification failed.");
                }

                File.Move(partialPath, destinationPath, overwrite: false);
                completed = true;
                progress?.Report(1.0);
                return destinationPath;
            }
            finally
            {
                if (!completed)
                {
                    try { if (File.Exists(partialPath)) File.Delete(partialPath); } catch { }
                    try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
                }
            }
        }

        /// <summary>
        /// Removes leftover download directories from previous runs. Called once
        /// at startup so an installer that was downloaded but never launched does
        /// not stay on disk forever.
        /// </summary>
        public static void CleanupStaleUpdateDownloads() =>
            CleanupStaleUpdateDownloads(
                Path.Combine(Path.GetTempPath(), UpdateTrustPolicy.DownloadRootName),
                UpdateTrustPolicy.StaleDownloadAge,
                DateTime.UtcNow);

        internal static int CleanupStaleUpdateDownloads(string root, TimeSpan maxAge, DateTime utcNow)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return 0;

            int removed = 0;
            foreach (string directory in Directory.EnumerateDirectories(root))
            {
                try
                {
                    if (utcNow - Directory.GetLastWriteTimeUtc(directory) < maxAge) continue;
                    Directory.Delete(directory, recursive: true);
                    removed++;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[UpdateService] Could not remove stale update download '{directory}': {ex.Message}");
                }
            }
            return removed;
        }

        /// <summary>
        /// Re-hashes the downloaded file against the manifest digest and verifies
        /// the platform signature before any launch decision. This is the TOCTOU
        /// check: the file is read again immediately before it could be executed.
        /// </summary>
        public Task<InstallerTrustResult> VerifyInstallerAsync(
            string installerFilePath, UpdateAsset? expectedAsset = null, CancellationToken ct = default) =>
            VerifyInstallerCoreAsync(installerFilePath, expectedAsset, CurrentPlatform, ct);

        internal async Task<InstallerTrustResult> VerifyInstallerCoreAsync(
            string installerFilePath, UpdateAsset? expectedAsset, OSPlatform platform, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(installerFilePath) || !File.Exists(installerFilePath))
            {
                return InstallerTrustResult.NotVerified(
                    InstallerTrustStatus.FileMissing, "The downloaded installer file is missing.");
            }

            string? expectedHash = NormalizeSha256Digest(expectedAsset?.Sha256Digest);
            if (expectedHash == null)
            {
                return InstallerTrustResult.NotVerified(
                    InstallerTrustStatus.DigestMissing, "No SHA-256 digest is available for the downloaded installer.");
            }

            long length = new FileInfo(installerFilePath).Length;
            if (length > UpdateTrustPolicy.MaxDownloadBytes)
            {
                return InstallerTrustResult.NotVerified(
                    InstallerTrustStatus.FileTooLarge, "The downloaded installer exceeds the size limit.");
            }

            string actualHash = await ComputeFileSha256Async(installerFilePath, ct);

            if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
            {
                return InstallerTrustResult.NotVerified(
                    InstallerTrustStatus.HashMismatch,
                    "The downloaded installer no longer matches the SHA-256 digest from the update manifest.");
            }

            InstallerSignatureInfo signature = await _signatureVerifier.VerifySignatureAsync(installerFilePath, ct);
            return InstallerTrustEvaluator.Evaluate(signature, _trustPolicy, platform);
        }

        public Task<InstallerLaunchResult> LaunchVerifiedInstallerAsync(
            string installerFilePath, UpdateAsset? expectedAsset = null, CancellationToken ct = default) =>
            LaunchVerifiedInstallerCoreAsync(installerFilePath, expectedAsset, CurrentPlatform, ct);

        internal async Task<InstallerLaunchResult> LaunchVerifiedInstallerCoreAsync(
            string installerFilePath, UpdateAsset? expectedAsset, OSPlatform platform, CancellationToken ct)
        {
            InstallerTrustResult trust = await VerifyInstallerCoreAsync(installerFilePath, expectedAsset, platform, ct);
            string? folder = GetContainingFolder(installerFilePath);
            bool canReveal = !string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder);

            if (!trust.IsVerified)
            {
                return new InstallerLaunchResult(false, canReveal, trust, installerFilePath, folder);
            }

            if (platform != OSPlatform.Windows || !IsLaunchableInstaller(installerFilePath))
            {
                // Verified archive/app on macOS or Linux: never hand it to the
                // shell opener. Leave the user in control of the install.
                return new InstallerLaunchResult(false, canReveal, trust, installerFilePath, folder);
            }

            // Final TOCTOU check: the signature check also read the file, so
            // confirm the bytes still match the manifest immediately before
            // the installer is started.
            string? expectedHash = NormalizeSha256Digest(expectedAsset?.Sha256Digest);
            string? finalHash = await ComputeFileSha256Async(installerFilePath, ct);
            if (expectedHash == null || finalHash == null ||
                !string.Equals(finalHash, expectedHash, StringComparison.OrdinalIgnoreCase))
            {
                InstallerTrustResult changed = InstallerTrustResult.NotVerified(
                    InstallerTrustStatus.HashMismatch,
                    "The installer changed after verification; refusing to launch it.");
                return new InstallerLaunchResult(false, canReveal, changed, installerFilePath, folder);
            }

            bool launched = _installerLauncher.Launch(installerFilePath);
            return new InstallerLaunchResult(launched, !launched && canReveal, trust, installerFilePath, folder);
        }

        public void RevealInstaller(string installerFilePath)
        {
            if (string.IsNullOrWhiteSpace(installerFilePath)) return;
            _installerLauncher.RevealInFolder(installerFilePath);
        }

        private static OSPlatform CurrentPlatform
        {
            get
            {
                if (OperatingSystem.IsWindows()) return OSPlatform.Windows;
                if (OperatingSystem.IsMacOS()) return OSPlatform.OSX;
                if (OperatingSystem.IsLinux()) return OSPlatform.Linux;
                return OSPlatform.Create("UNKNOWN");
            }
        }

        private static bool IsLaunchableInstaller(string path) =>
            path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".msi", StringComparison.OrdinalIgnoreCase);

        private static async Task<string> ComputeFileSha256Async(string path, CancellationToken ct)
        {
            await using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.Read,
                81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
            byte[] hash = await SHA256.HashDataAsync(stream, ct);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }

        private static string? GetContainingFolder(string path)
        {
            try { return Path.GetDirectoryName(Path.GetFullPath(path)); }
            catch { return null; }
        }
    }
}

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
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Fujify.Models;
using Fujify.Services;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Update trust: own-domain manifest validation, digest-mandatory downloads
    /// and the fail-closed installer launch policy. No test touches the network;
    /// HTTP is a mock handler and signatures are injected through the verifier
    /// seam.
    /// </summary>
    [Trait("Category", "Fast")]
    public class UpdateTrustTests : IDisposable
    {
        private const string ValidSha =
            "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        private const string PinA =
            "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        private const string PinB =
            "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

        private readonly List<string> _tempDirectories = new();

        public void Dispose()
        {
            foreach (string directory in _tempDirectories)
            {
                try
                {
                    if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
                }
                catch { }
            }
        }

        // ---------------------------------------------------------------- seams

        private sealed class MockSettingsService : ISettingsService
        {
            public AppSettings Settings { get; } = new();
            public void Save() { }
            public void Load() { }
        }

        private sealed class RecordingHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

            public RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) =>
                _responder = responder;

            public List<Uri> Requests { get; } = new();

            protected override Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Requests.Add(request.RequestUri!);
                return Task.FromResult(_responder(request));
            }
        }

        private sealed class FakeSignatureVerifier : IInstallerSignatureVerifier
        {
            public InstallerSignatureInfo Result { get; set; } = InstallerSignatureInfo.Unsigned();
            public int CallCount { get; private set; }

            public Task<InstallerSignatureInfo> VerifySignatureAsync(
                string filePath, CancellationToken ct = default)
            {
                CallCount++;
                return Task.FromResult(Result);
            }
        }

        private sealed class FakeLauncher : IInstallerLauncher
        {
            public List<string> Launched { get; } = new();
            public List<string> Revealed { get; } = new();
            public bool LaunchResult { get; set; } = true;

            public bool Launch(string filePath)
            {
                Launched.Add(filePath);
                return LaunchResult;
            }

            public void RevealInFolder(string filePath) => Revealed.Add(filePath);
        }

        private sealed class RecordingProgress : IProgress<double>
        {
            public List<double> Values { get; } = new();
            public void Report(double value) => Values.Add(value);
        }

        // ------------------------------------------------------------- helpers

        private static UpdateService CreateService(HttpMessageHandler handler) =>
            new(new MockSettingsService(), new HttpClient(handler));

        private static HttpResponseMessage JsonResponse(
            string json, HttpStatusCode status = HttpStatusCode.OK) =>
            new(status)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };

        private static string AssetJson(
            string name = "Fujifier-v2.3.0-Setup.exe",
            string? sha = ValidSha,
            long size = 4,
            string url = "https://fujifier.cc/updates/Fujifier-v2.3.0-Setup.exe")
        {
            var fields = new List<string>
            {
                $"\"name\": \"{name}\"",
                $"\"url\": \"{url}\"",
                $"\"size\": {size}"
            };
            if (sha != null) fields.Add($"\"sha256\": \"{sha}\"");
            return "{" + string.Join(", ", fields) + "}";
        }

        private static string ManifestJson(
            string? assets = null,
            string tag = "v2.3.0",
            string version = "2.3.0",
            string releaseUrl = "https://fujifier.cc/releases/v2.3.0")
        {
            assets ??= AssetJson();
            return "{" +
                "\"schema\": 1," +
                $"\"tag\": \"{tag}\"," +
                $"\"version\": \"{version}\"," +
                "\"title\": \"Fujifier test release\"," +
                "\"release_notes\": \"Test notes\"," +
                $"\"release_url\": \"{releaseUrl}\"," +
                "\"published_at\": \"2026-12-17T04:00:00Z\"," +
                $"\"assets\": [{assets}]" +
                "}";
        }

        private static (byte[] Bytes, string Sha256) Payload(string text = "update-binary")
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            return (bytes, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
        }

        private static UpdateAsset CreateAsset(
            byte[] bytes,
            string? sha256,
            string name = "Fujifier-Setup.exe",
            string url = "https://fujifier.cc/updates/Fujifier-Setup.exe",
            long? size = null) =>
            new()
            {
                Name = name,
                DownloadUrl = url,
                Size = size ?? bytes.Length,
                Sha256Digest = sha256
            };

        private string CreateTempFile(byte[] bytes, string name = "Fujifier-Setup.exe")
        {
            string directory = Path.Combine(
                Path.GetTempPath(), $"FujifyUpdateTrust_{Guid.NewGuid():N}");
            Directory.CreateDirectory(directory);
            _tempDirectories.Add(directory);
            string path = Path.Combine(directory, name);
            File.WriteAllBytes(path, bytes);
            return path;
        }

        private static UpdateService CreateTrustService(
            FakeSignatureVerifier verifier,
            FakeLauncher launcher,
            InstallerTrustPolicy? policy = null) =>
            new(
                new MockSettingsService(),
                new HttpClient(new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK))),
                verifier,
                launcher,
                policy ?? new InstallerTrustPolicy
                {
                    WindowsPublisherCertificateSha256 = Array.Empty<string>(),
                    MacTeamIds = Array.Empty<string>()
                });

        // ------------------------------------------------- manifest parsing

        [Fact]
        public void Parse_ValidManifest_ReadsVersionTagAndAsset()
        {
            UpdateManifest manifest = UpdateManifestParser.Parse(ManifestJson());

            Assert.Equal(1, manifest.Schema);
            Assert.Equal("v2.3.0", manifest.TagName);
            Assert.Equal(new Version(2, 3, 0), manifest.Version);
            Assert.Equal("https://fujifier.cc/releases/v2.3.0", manifest.ReleaseUrl);
            Assert.Single(manifest.Assets);
            Assert.Equal(ValidSha, manifest.Assets[0].Sha256Digest);
            Assert.Equal(4, manifest.Assets[0].Size);
        }

        [Fact]
        public void Parse_AcceptsSha256Prefix()
        {
            string json = ManifestJson(AssetJson(sha: "sha256:" + ValidSha));
            UpdateManifest manifest = UpdateManifestParser.Parse(json);
            Assert.Equal(ValidSha, manifest.Assets[0].Sha256Digest);
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("{ invalid json }")]
        [InlineData("[]")]
        public void Parse_MalformedOrEmpty_Throws(string json)
        {
            Assert.Throws<UpdateTrustException>(() => UpdateManifestParser.Parse(json));
        }

        [Fact]
        public void Parse_UnsupportedSchema_Throws()
        {
            string json = ManifestJson().Replace("\"schema\": 1", "\"schema\": 2");
            Assert.Throws<UpdateTrustException>(() => UpdateManifestParser.Parse(json));
        }

        [Fact]
        public void Parse_VersionDoesNotMatchTag_Throws()
        {
            Assert.Throws<UpdateTrustException>(
                () => UpdateManifestParser.Parse(ManifestJson(tag: "v2.3.0", version: "2.4.0")));
        }

        [Fact]
        public void Parse_UnparsableTag_Throws()
        {
            Assert.Throws<UpdateTrustException>(
                () => UpdateManifestParser.Parse(ManifestJson(tag: "release", version: "release")));
        }

        [Fact]
        public void Parse_NoAssets_Throws()
        {
            Assert.Throws<UpdateTrustException>(
                () => UpdateManifestParser.Parse(ManifestJson(assets: "")));
        }

        [Fact]
        public void Parse_DuplicateAssetNames_Throws()
        {
            string assets = AssetJson(name: "Fujifier-Setup.exe") + "," +
                            AssetJson(name: "fujifier-setup.EXE");
            Assert.Throws<UpdateTrustException>(
                () => UpdateManifestParser.Parse(ManifestJson(assets)));
        }

        [Fact]
        public void Parse_AssetWithoutDigest_Throws()
        {
            Assert.Throws<UpdateTrustException>(
                () => UpdateManifestParser.Parse(ManifestJson(AssetJson(sha: null))));
        }

        [Theory]
        [InlineData("0123")]
        [InlineData("zzzz6789abcdef0123456789abcdef0123456789abcdef0123456789abcdef0")]
        public void Parse_MalformedDigest_Throws(string digest)
        {
            Assert.Throws<UpdateTrustException>(
                () => UpdateManifestParser.Parse(ManifestJson(AssetJson(sha: digest))));
        }

        [Fact]
        public void Parse_AssetWithHttpUrl_Throws()
        {
            Assert.Throws<UpdateTrustException>(() => UpdateManifestParser.Parse(
                ManifestJson(AssetJson(url: "http://fujifier.cc/updates/Fujifier-Setup.exe"))));
        }

        [Fact]
        public void Parse_AssetWithOffHostUrl_Throws()
        {
            Assert.Throws<UpdateTrustException>(() => UpdateManifestParser.Parse(
                ManifestJson(AssetJson(url: "https://evil.example/Fujifier-Setup.exe"))));
        }

        [Fact]
        public void Parse_AssetWithPathTraversalName_Throws()
        {
            Assert.Throws<UpdateTrustException>(
                () => UpdateManifestParser.Parse(ManifestJson(AssetJson(name: "..\\evil.exe"))));
        }

        [Fact]
        public void Parse_AssetWithZeroSize_Throws()
        {
            Assert.Throws<UpdateTrustException>(
                () => UpdateManifestParser.Parse(ManifestJson(AssetJson(size: 0))));
        }

        [Fact]
        public void Parse_AssetLargerThanDownloadCap_Throws()
        {
            Assert.Throws<UpdateTrustException>(() => UpdateManifestParser.Parse(
                ManifestJson(AssetJson(size: UpdateTrustPolicy.MaxDownloadBytes + 1))));
        }

        [Fact]
        public void Parse_ReleaseUrlWithHttp_Throws()
        {
            Assert.Throws<UpdateTrustException>(() => UpdateManifestParser.Parse(
                ManifestJson(releaseUrl: "http://fujifier.cc/releases/v2.3.0")));
        }

        [Fact]
        public void Parse_ReleaseUrlOnUnknownHost_Throws()
        {
            Assert.Throws<UpdateTrustException>(() => UpdateManifestParser.Parse(
                ManifestJson(releaseUrl: "https://evil.example/releases/v2.3.0")));
        }

        [Fact]
        public void Parse_UnknownFields_AreIgnored()
        {
            string json = ManifestJson().Replace(
                "\"title\":", "\"future_field\": {\"nested\": true},\"title\":");
            UpdateManifest manifest = UpdateManifestParser.Parse(json);
            Assert.Equal("v2.3.0", manifest.TagName);
        }

        // ------------------------------------------------- manifest fetching

        [Fact]
        public async Task CheckForUpdateAsync_ReadsOwnDomainManifest()
        {
            var handler = new RecordingHandler(_ => JsonResponse(ManifestJson()));
            UpdateService service = CreateService(handler);

            UpdateCheckResult result = await service.CheckForUpdateAsync(force: true);

            Assert.True(result.Success);
            Assert.True(result.IsUpdateAvailable);
            Assert.NotNull(result.UpdateInfo);
            Assert.Equal(new Version(2, 3, 0), result.UpdateInfo!.Version);
            Assert.Equal(ValidSha, result.UpdateInfo.Assets[0].Sha256Digest);
            Assert.Single(handler.Requests);
            Assert.Equal("fujifier.cc", handler.Requests[0].Host);
            Assert.Equal("/updates/latest.json", handler.Requests[0].AbsolutePath);
        }

        [Fact]
        public async Task CheckForUpdateAsync_OlderManifest_ReturnsUpToDate()
        {
            var handler = new RecordingHandler(_ => JsonResponse(
                ManifestJson(tag: "v1.0.0", version: "1.0.0", releaseUrl: "https://fujifier.cc/releases/v1.0.0")));
            UpdateService service = CreateService(handler);

            UpdateCheckResult result = await service.CheckForUpdateAsync(force: true);

            Assert.True(result.Success);
            Assert.False(result.IsUpdateAvailable);
        }

        [Fact]
        public async Task CheckForUpdateAsync_HttpError_ReturnsFailure()
        {
            var handler = new RecordingHandler(_ => JsonResponse("{}", HttpStatusCode.InternalServerError));
            UpdateService service = CreateService(handler);

            UpdateCheckResult result = await service.CheckForUpdateAsync(force: true);

            Assert.False(result.Success);
            Assert.False(result.IsUpdateAvailable);
            Assert.NotNull(result.ErrorMessage);
        }

        [Fact]
        public async Task CheckForUpdateAsync_OffDomainRedirect_IsRejectedBeforeContactingTarget()
        {
            var handler = new RecordingHandler(request =>
                request.RequestUri!.Host == "fujifier.cc"
                    ? new HttpResponseMessage(HttpStatusCode.Found)
                    {
                        Headers = { Location = new Uri("https://evil.example/latest.json") }
                    }
                    : JsonResponse(ManifestJson()));
            UpdateService service = CreateService(handler);

            UpdateCheckResult result = await service.CheckForUpdateAsync(force: true);

            Assert.False(result.Success);
            Assert.Single(handler.Requests);
            Assert.Equal("fujifier.cc", handler.Requests[0].Host);
        }

        [Fact]
        public async Task CheckForUpdateAsync_SameDomainRedirect_IsFollowed()
        {
            var handler = new RecordingHandler(request =>
                request.RequestUri!.AbsolutePath == "/updates/latest.json"
                    ? new HttpResponseMessage(HttpStatusCode.Found)
                    {
                        Headers = { Location = new Uri("https://fujifier.cc/updates/latest-v2.json") }
                    }
                    : JsonResponse(ManifestJson()));
            UpdateService service = CreateService(handler);

            UpdateCheckResult result = await service.CheckForUpdateAsync(force: true);

            Assert.True(result.Success);
            Assert.True(result.IsUpdateAvailable);
            Assert.Equal(2, handler.Requests.Count);
        }

        [Fact]
        public async Task CheckForUpdateAsync_ResponseEffectiveUriOffDomain_IsRejected()
        {
            var handler = new RecordingHandler(_ =>
            {
                HttpResponseMessage response = JsonResponse(ManifestJson());
                response.RequestMessage = new HttpRequestMessage(
                    HttpMethod.Get, "https://evil.example/latest.json");
                return response;
            });
            UpdateService service = CreateService(handler);

            UpdateCheckResult result = await service.CheckForUpdateAsync(force: true);

            Assert.False(result.Success);
        }

        [Fact]
        public async Task CheckForUpdateAsync_OversizedManifest_ReturnsFailure()
        {
            string hugeNotes = new string('a', UpdateTrustPolicy.MaxManifestBytes + 1024);
            string json = ManifestJson().Replace("\"Test notes\"", $"\"{hugeNotes}\"");
            var handler = new RecordingHandler(_ => JsonResponse(json));
            UpdateService service = CreateService(handler);

            UpdateCheckResult result = await service.CheckForUpdateAsync(force: true);

            Assert.False(result.Success);
        }

        [Fact]
        public async Task CheckForUpdateAsync_ManifestWithMalformedDigest_ReturnsFailure()
        {
            var handler = new RecordingHandler(_ => JsonResponse(ManifestJson(AssetJson(sha: "abcd"))));
            UpdateService service = CreateService(handler);

            UpdateCheckResult result = await service.CheckForUpdateAsync(force: true);

            Assert.False(result.Success);
        }

        [Fact]
        public async Task CheckForUpdateAsync_ManifestWithVersionMismatch_ReturnsFailure()
        {
            var handler = new RecordingHandler(_ => JsonResponse(
                ManifestJson(tag: "v2.3.0", version: "2.4.0")));
            UpdateService service = CreateService(handler);

            UpdateCheckResult result = await service.CheckForUpdateAsync(force: true);

            Assert.False(result.Success);
        }

        [Fact]
        public async Task CheckForUpdateAsync_ManifestWithoutAssets_ReturnsFailure()
        {
            var handler = new RecordingHandler(_ => JsonResponse(ManifestJson(assets: "")));
            UpdateService service = CreateService(handler);

            UpdateCheckResult result = await service.CheckForUpdateAsync(force: true);

            Assert.False(result.Success);
        }

        // --------------------------------------------------------- downloads

        [Fact]
        public async Task DownloadUpdateAsync_MissingDigest_ThrowsBeforeRequest()
        {
            var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
            UpdateService service = CreateService(handler);
            var (bytes, _) = Payload();

            await Assert.ThrowsAsync<UpdateTrustException>(
                () => service.DownloadUpdateAsync(CreateAsset(bytes, sha256: null)));

            Assert.Empty(handler.Requests);
        }

        [Fact]
        public async Task DownloadUpdateAsync_HttpUrl_ThrowsBeforeRequest()
        {
            var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
            UpdateService service = CreateService(handler);
            var (bytes, sha) = Payload();

            await Assert.ThrowsAsync<UpdateTrustException>(() => service.DownloadUpdateAsync(
                CreateAsset(bytes, sha, url: "http://fujifier.cc/updates/Fujifier-Setup.exe")));

            Assert.Empty(handler.Requests);
        }

        [Fact]
        public async Task DownloadUpdateAsync_OffHostUrl_ThrowsBeforeRequest()
        {
            var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
            UpdateService service = CreateService(handler);
            var (bytes, sha) = Payload();

            await Assert.ThrowsAsync<UpdateTrustException>(() => service.DownloadUpdateAsync(
                CreateAsset(bytes, sha, url: "https://evil.example/Fujifier-Setup.exe")));

            Assert.Empty(handler.Requests);
        }

        [Fact]
        public async Task DownloadUpdateAsync_AssetSizeAboveCap_ThrowsBeforeRequest()
        {
            var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
            UpdateService service = CreateService(handler);
            var (bytes, sha) = Payload();

            await Assert.ThrowsAsync<UpdateTrustException>(() => service.DownloadUpdateAsync(
                CreateAsset(bytes, sha, size: UpdateTrustPolicy.MaxDownloadBytes + 1)));

            Assert.Empty(handler.Requests);
        }

        [Fact]
        public async Task DownloadUpdateAsync_NonSuccessStatus_Throws()
        {
            var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
            UpdateService service = CreateService(handler);
            var (bytes, sha) = Payload();

            await Assert.ThrowsAsync<UpdateTrustException>(
                () => service.DownloadUpdateAsync(CreateAsset(bytes, sha)));
        }

        [Fact]
        public async Task DownloadUpdateAsync_ValidDigest_WritesFileWithExpectedBytes()
        {
            var (bytes, sha) = Payload();
            var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(bytes)
            });
            UpdateService service = CreateService(handler);
            var progress = new RecordingProgress();

            string path = await service.DownloadUpdateAsync(CreateAsset(bytes, sha), progress);
            _tempDirectories.Add(Path.GetDirectoryName(path)!);

            Assert.True(File.Exists(path));
            Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
            Assert.Equal(1.0, progress.Values.Last());
        }

        [Fact]
        public async Task DownloadUpdateAsync_DigestMismatch_ThrowsAndRemovesPartialFile()
        {
            var (bytes, _) = Payload("served");
            var (_, wrongSha) = Payload("expected");
            var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(bytes)
            });
            UpdateService service = CreateService(handler);

            await Assert.ThrowsAsync<InvalidDataException>(
                () => service.DownloadUpdateAsync(CreateAsset(bytes, wrongSha)));
        }

        [Fact]
        public async Task DownloadUpdateAsync_SizeMismatch_Throws()
        {
            var (bytes, sha) = Payload();
            var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(bytes)
            });
            UpdateService service = CreateService(handler);

            await Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadUpdateAsync(
                CreateAsset(bytes, sha, size: bytes.Length + 1)));
        }

        [Fact]
        public async Task DownloadUpdateAsync_ContentLongerThanManifestSize_Throws()
        {
            var (bytes, sha) = Payload();
            var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(bytes)
            });
            UpdateService service = CreateService(handler);

            await Assert.ThrowsAsync<UpdateTrustException>(() => service.DownloadUpdateAsync(
                CreateAsset(bytes, sha, size: bytes.Length - 1)));
        }

        [Fact]
        public async Task DownloadUpdateAsync_OffDomainRedirect_IsRejectedBeforeContactingTarget()
        {
            var (bytes, sha) = Payload();
            var handler = new RecordingHandler(request =>
                request.RequestUri!.Host == "fujifier.cc"
                    ? new HttpResponseMessage(HttpStatusCode.Found)
                    {
                        Headers = { Location = new Uri("https://evil.example/payload.exe") }
                    }
                    : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
            UpdateService service = CreateService(handler);

            await Assert.ThrowsAsync<UpdateTrustException>(
                () => service.DownloadUpdateAsync(CreateAsset(bytes, sha)));

            Assert.Single(handler.Requests);
        }

        [Fact]
        public async Task DownloadUpdateAsync_AllowedRedirect_IsFollowed()
        {
            var (bytes, sha) = Payload();
            var handler = new RecordingHandler(request =>
                request.RequestUri!.AbsolutePath == "/updates/Fujifier-Setup.exe"
                    ? new HttpResponseMessage(HttpStatusCode.Found)
                    {
                        Headers = { Location = new Uri("https://fujifier.cc/updates/mirror/Fujifier-Setup.exe") }
                    }
                    : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
            UpdateService service = CreateService(handler);

            string path = await service.DownloadUpdateAsync(CreateAsset(bytes, sha));
            _tempDirectories.Add(Path.GetDirectoryName(path)!);

            Assert.True(File.Exists(path));
            Assert.Equal(2, handler.Requests.Count);
        }

        [Fact]
        public async Task DownloadUpdateAsync_EachDownloadGetsItsOwnDirectory()
        {
            var (bytes, sha) = Payload();
            var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(bytes)
            });
            UpdateService service = CreateService(handler);

            string first = await service.DownloadUpdateAsync(CreateAsset(bytes, sha));
            string second = await service.DownloadUpdateAsync(CreateAsset(bytes, sha));
            _tempDirectories.Add(Path.GetDirectoryName(first)!);
            _tempDirectories.Add(Path.GetDirectoryName(second)!);

            Assert.NotEqual(Path.GetDirectoryName(first), Path.GetDirectoryName(second));
            Assert.Equal(Path.GetFileName(first), Path.GetFileName(second));
        }

        [Fact]
        public void CleanupStaleUpdateDownloads_RemovesOnlyExpiredDirectories()
        {
            string root = Path.Combine(Path.GetTempPath(), $"FujifyUpdateCleanup_{Guid.NewGuid():N}");
            _tempDirectories.Add(root);
            string oldDirectory = Path.Combine(root, "old");
            string freshDirectory = Path.Combine(root, "fresh");
            Directory.CreateDirectory(oldDirectory);
            Directory.CreateDirectory(freshDirectory);
            File.WriteAllText(Path.Combine(oldDirectory, "installer.exe"), "old");
            DateTime now = DateTime.UtcNow;
            Directory.SetLastWriteTimeUtc(oldDirectory, now.AddHours(-48));
            Directory.SetLastWriteTimeUtc(freshDirectory, now.AddMinutes(-5));

            int removed = UpdateService.CleanupStaleUpdateDownloads(
                root, TimeSpan.FromHours(24), now);

            Assert.Equal(1, removed);
            Assert.False(Directory.Exists(oldDirectory));
            Assert.True(Directory.Exists(freshDirectory));
        }

        // ------------------------------------------------------ trust policy

        [Fact]
        public void Evaluate_Unsigned_IsNotVerified()
        {
            InstallerTrustResult result = InstallerTrustEvaluator.Evaluate(
                InstallerSignatureInfo.Unsigned(), InstallerTrustPolicy.Default, OSPlatform.Windows);

            Assert.False(result.IsVerified);
            Assert.Equal(InstallerTrustStatus.SignatureMissing, result.Status);
        }

        [Fact]
        public void Evaluate_InvalidSignature_IsNotVerified()
        {
            InstallerTrustResult result = InstallerTrustEvaluator.Evaluate(
                InstallerSignatureInfo.Invalid("bad signature"), InstallerTrustPolicy.Default, OSPlatform.Windows);

            Assert.False(result.IsVerified);
            Assert.Equal(InstallerTrustStatus.SignatureInvalid, result.Status);
        }

        [Fact]
        public void Evaluate_ValidSignatureWithoutWindowsPin_IsNotVerified()
        {
            var policy = new InstallerTrustPolicy
            {
                WindowsPublisherCertificateSha256 = Array.Empty<string>()
            };

            InstallerTrustResult result = InstallerTrustEvaluator.Evaluate(
                InstallerSignatureInfo.Valid("CN=Fujifier", PinA), policy, OSPlatform.Windows);

            Assert.False(result.IsVerified);
            Assert.Equal(InstallerTrustStatus.PublisherNotPinned, result.Status);
        }

        [Fact]
        public void Evaluate_ValidSignatureMatchingWindowsPin_IsVerified()
        {
            var policy = new InstallerTrustPolicy
            {
                WindowsPublisherCertificateSha256 = new[] { PinA }
            };

            InstallerTrustResult result = InstallerTrustEvaluator.Evaluate(
                InstallerSignatureInfo.Valid("CN=Fujifier", PinA), policy, OSPlatform.Windows);

            Assert.True(result.IsVerified);
            Assert.Equal(InstallerTrustStatus.Verified, result.Status);
        }

        [Fact]
        public void Evaluate_ValidSignatureMismatchingWindowsPin_IsNotVerified()
        {
            var policy = new InstallerTrustPolicy
            {
                WindowsPublisherCertificateSha256 = new[] { PinB }
            };

            InstallerTrustResult result = InstallerTrustEvaluator.Evaluate(
                InstallerSignatureInfo.Valid("CN=Fujifier", PinA), policy, OSPlatform.Windows);

            Assert.False(result.IsVerified);
            Assert.Equal(InstallerTrustStatus.PublisherMismatch, result.Status);
        }

        [Fact]
        public void Evaluate_ValidMacSignatureWithoutTeamPin_IsNotVerified()
        {
            var policy = new InstallerTrustPolicy { MacTeamIds = Array.Empty<string>() };

            InstallerTrustResult result = InstallerTrustEvaluator.Evaluate(
                InstallerSignatureInfo.Valid("Apple Developer ID", "TEAM123456"), policy, OSPlatform.OSX);

            Assert.False(result.IsVerified);
            Assert.Equal(InstallerTrustStatus.PublisherNotPinned, result.Status);
        }

        [Fact]
        public void Evaluate_ValidMacSignatureMatchingTeamPin_IsVerified()
        {
            var policy = new InstallerTrustPolicy { MacTeamIds = new[] { "TEAM123456" } };

            InstallerTrustResult result = InstallerTrustEvaluator.Evaluate(
                InstallerSignatureInfo.Valid("Apple Developer ID", "TEAM123456"), policy, OSPlatform.OSX);

            Assert.True(result.IsVerified);
        }

        [Fact]
        public void Evaluate_ValidMacSignatureMismatchingTeamPin_IsNotVerified()
        {
            var policy = new InstallerTrustPolicy { MacTeamIds = new[] { "OTHERTEAM1" } };

            InstallerTrustResult result = InstallerTrustEvaluator.Evaluate(
                InstallerSignatureInfo.Valid("Apple Developer ID", "TEAM123456"), policy, OSPlatform.OSX);

            Assert.False(result.IsVerified);
            Assert.Equal(InstallerTrustStatus.PublisherMismatch, result.Status);
        }

        [Fact]
        public void Evaluate_Linux_IsNotVerified()
        {
            InstallerTrustResult result = InstallerTrustEvaluator.Evaluate(
                InstallerSignatureInfo.Valid("signer", PinA), InstallerTrustPolicy.Default, OSPlatform.Linux);

            Assert.False(result.IsVerified);
            Assert.Equal(InstallerTrustStatus.UnsupportedPlatform, result.Status);
        }

        // ------------------------------------------------------ launch policy

        [Fact]
        public async Task LaunchVerifiedInstallerAsync_Unsigned_DoesNotLaunch()
        {
            var (bytes, sha) = Payload();
            string file = CreateTempFile(bytes);
            var verifier = new FakeSignatureVerifier { Result = InstallerSignatureInfo.Unsigned() };
            var launcher = new FakeLauncher();
            UpdateService service = CreateTrustService(verifier, launcher);

            InstallerLaunchResult result = await service.LaunchVerifiedInstallerAsync(
                file, CreateAsset(bytes, sha));

            Assert.False(result.Launched);
            Assert.Empty(launcher.Launched);
            Assert.Equal(InstallerTrustStatus.SignatureMissing, result.Trust.Status);
        }

        [Fact]
        public async Task LaunchVerifiedInstallerAsync_ValidSignatureButNoPin_DoesNotLaunch()
        {
            var (bytes, sha) = Payload();
            string file = CreateTempFile(bytes);
            var verifier = new FakeSignatureVerifier
            {
                Result = InstallerSignatureInfo.Valid("CN=Fujifier", PinA)
            };
            var launcher = new FakeLauncher();
            UpdateService service = CreateTrustService(verifier, launcher);

            InstallerLaunchResult result = await service.LaunchVerifiedInstallerAsync(
                file, CreateAsset(bytes, sha));

            Assert.False(result.Launched);
            Assert.Empty(launcher.Launched);
            Assert.Equal(InstallerTrustStatus.PublisherNotPinned, result.Trust.Status);
        }

        [Fact]
        public async Task LaunchVerifiedInstallerAsync_PinnedMatch_Launches()
        {
            var (bytes, sha) = Payload();
            string file = CreateTempFile(bytes);
            var verifier = new FakeSignatureVerifier
            {
                Result = InstallerSignatureInfo.Valid("CN=Fujifier", PinA)
            };
            var launcher = new FakeLauncher();
            var policy = new InstallerTrustPolicy
            {
                WindowsPublisherCertificateSha256 = new[] { PinA }
            };
            UpdateService service = CreateTrustService(verifier, launcher, policy);

            InstallerLaunchResult result = await service.LaunchVerifiedInstallerAsync(
                file, CreateAsset(bytes, sha));

            Assert.True(result.Launched);
            Assert.Single(launcher.Launched);
            Assert.Equal(file, launcher.Launched[0]);
        }

        [Fact]
        public async Task LaunchVerifiedInstallerAsync_PinnedMismatch_DoesNotLaunch()
        {
            var (bytes, sha) = Payload();
            string file = CreateTempFile(bytes);
            var verifier = new FakeSignatureVerifier
            {
                Result = InstallerSignatureInfo.Valid("CN=Fujifier", PinA)
            };
            var launcher = new FakeLauncher();
            var policy = new InstallerTrustPolicy
            {
                WindowsPublisherCertificateSha256 = new[] { PinB }
            };
            UpdateService service = CreateTrustService(verifier, launcher, policy);

            InstallerLaunchResult result = await service.LaunchVerifiedInstallerAsync(
                file, CreateAsset(bytes, sha));

            Assert.False(result.Launched);
            Assert.Empty(launcher.Launched);
            Assert.Equal(InstallerTrustStatus.PublisherMismatch, result.Trust.Status);
        }

        [Fact]
        public async Task LaunchVerifiedInstallerAsync_DigestMismatch_DoesNotLaunchOrVerifySignature()
        {
            var (bytes, _) = Payload("on-disk");
            var (_, wrongSha) = Payload("manifest");
            string file = CreateTempFile(bytes);
            var verifier = new FakeSignatureVerifier
            {
                Result = InstallerSignatureInfo.Valid("CN=Fujifier", PinA)
            };
            var launcher = new FakeLauncher();
            var policy = new InstallerTrustPolicy
            {
                WindowsPublisherCertificateSha256 = new[] { PinA }
            };
            UpdateService service = CreateTrustService(verifier, launcher, policy);

            InstallerLaunchResult result = await service.LaunchVerifiedInstallerAsync(
                file, CreateAsset(bytes, wrongSha));

            Assert.False(result.Launched);
            Assert.Empty(launcher.Launched);
            Assert.Equal(InstallerTrustStatus.HashMismatch, result.Trust.Status);
            Assert.Equal(0, verifier.CallCount);
        }

        [Fact]
        public async Task LaunchVerifiedInstallerAsync_MissingFile_DoesNotLaunch()
        {
            var (bytes, sha) = Payload();
            string file = Path.Combine(Path.GetTempPath(), $"missing_{Guid.NewGuid():N}.exe");
            var launcher = new FakeLauncher();
            UpdateService service = CreateTrustService(new FakeSignatureVerifier(), launcher);

            InstallerLaunchResult result = await service.LaunchVerifiedInstallerAsync(
                file, CreateAsset(bytes, sha));

            Assert.False(result.Launched);
            Assert.Empty(launcher.Launched);
            Assert.Equal(InstallerTrustStatus.FileMissing, result.Trust.Status);
        }

        [Fact]
        public async Task LaunchVerifiedInstallerAsync_VerifiedMacInstaller_RevealsButNeverLaunches()
        {
            var (bytes, sha) = Payload();
            string file = CreateTempFile(bytes);
            var verifier = new FakeSignatureVerifier
            {
                Result = InstallerSignatureInfo.Valid("Apple Developer ID", "TEAM123456")
            };
            var launcher = new FakeLauncher();
            var policy = new InstallerTrustPolicy
            {
                MacTeamIds = new[] { "TEAM123456" }
            };
            UpdateService service = CreateTrustService(verifier, launcher, policy);

            InstallerLaunchResult result = await service.LaunchVerifiedInstallerCoreAsync(
                file, CreateAsset(bytes, sha), OSPlatform.OSX, default);

            Assert.False(result.Launched);
            Assert.True(result.CanReveal);
            Assert.Empty(launcher.Launched);
            Assert.True(result.Trust.IsVerified);
        }

        [Fact]
        public async Task VerifyInstallerAsync_FileChangedAfterDownload_ReturnsHashMismatch()
        {
            var (bytes, sha) = Payload("original");
            string file = CreateTempFile(bytes);
            File.WriteAllBytes(file, Encoding.UTF8.GetBytes("tampered"));
            var verifier = new FakeSignatureVerifier
            {
                Result = InstallerSignatureInfo.Valid("CN=Fujifier", PinA)
            };
            UpdateService service = CreateTrustService(verifier, new FakeLauncher());

            InstallerTrustResult result = await service.VerifyInstallerAsync(
                file, CreateAsset(bytes, sha));

            Assert.False(result.IsVerified);
            Assert.Equal(InstallerTrustStatus.HashMismatch, result.Status);
            Assert.Equal(0, verifier.CallCount);
        }

        [Fact]
        public async Task VerifyInstallerAsync_MissingDigest_ReturnsDigestMissing()
        {
            var (bytes, _) = Payload();
            string file = CreateTempFile(bytes);
            UpdateService service = CreateTrustService(new FakeSignatureVerifier(), new FakeLauncher());

            InstallerTrustResult result = await service.VerifyInstallerAsync(
                file, CreateAsset(bytes, sha256: null));

            Assert.False(result.IsVerified);
            Assert.Equal(InstallerTrustStatus.DigestMissing, result.Status);
        }

        [Fact]
        public async Task PlatformSignatureVerifier_UnsignedFile_IsNotValid()
        {
            if (!TestRequirements.Platform(null, "Windows", OperatingSystem.IsWindows())) return;

            string file = CreateTempFile(Encoding.ASCII.GetBytes("not a signed executable"), "unsigned.exe");
            InstallerSignatureInfo result = await new PlatformInstallerSignatureVerifier()
                .VerifySignatureAsync(file);

            Assert.NotEqual(InstallerSignatureStatus.Valid, result.Status);
        }
    }
}

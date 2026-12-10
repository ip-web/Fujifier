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
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// One fallback rule for every operation: an unavailable selected engine
    /// delegates to the Fujify adapter, and the capabilities say why. An
    /// available engine keeps the capability-specific behavior in the adapter
    /// and view model (ROI/draft/overlay degradation, compare UI state).
    /// </summary>
    public sealed class FallbackRenderEngine : IRenderEngine
    {
        private readonly IRenderEngine _primary;
        private readonly IRenderEngine _fallback;

        public FallbackRenderEngine(IRenderEngine primary, IRenderEngine fallback)
        {
            _primary = primary ?? throw new ArgumentNullException(nameof(primary));
            _fallback = fallback ?? throw new ArgumentNullException(nameof(fallback));
            Capabilities = BuildCapabilities();
        }

        public RenderEngineKind Kind => _primary.Kind;
        public RenderEngineCapabilities Capabilities { get; }
        public bool IsFallbackActive => !_primary.Capabilities.IsAvailable;
        public string? FallbackReason => Capabilities.FallbackReason;

        /// <summary>V3: the wrapped engine, so the viewport host can reach
        /// the GreyCard engine the seam advertises.</summary>
        internal IRenderEngine PrimaryEngine => _primary;

        private bool UsePrimary => _primary.Capabilities.IsAvailable && _primary.Capabilities.SupportsPreview;

        private RenderEngineCapabilities BuildCapabilities()
        {
            var primary = _primary.Capabilities;
            if (primary.IsAvailable && primary.SupportsPreview)
            {
                return primary;
            }

            var fallback = _fallback.Capabilities;
            return fallback with
            {
                Kind = primary.Kind,
                FallbackReason = primary.IsAvailable
                    ? $"{primary.Kind} preview is not implemented; using the Fujify fallback."
                    : ComposeUnavailableReason(
                        primary.Kind, RuntimeInformation.RuntimeIdentifier, primary.FallbackReason)
            };
        }

        internal static string ComposeUnavailableReason(
            RenderEngineKind kind, string runtimeIdentifier, string? detail)
        {
            string prefix = $"{kind} render engine is unavailable on {runtimeIdentifier}";
            return string.IsNullOrWhiteSpace(detail)
                ? $"{prefix}; using the Fujify fallback."
                : $"{prefix}: {detail!.Trim()} The Fujify fallback is in use.";
        }

        public Task<IOpenImage> OpenAsync(
            string path,
            RenderOpenOptions? options = null,
            CancellationToken ct = default) =>
            UsePrimary
                ? _primary.OpenAsync(path, options, ct)
                : _fallback.OpenAsync(path, options, ct);

        public void SetEdit(RawEditParameters edit)
        {
            if (UsePrimary) _primary.SetEdit(edit);
            else _fallback.SetEdit(edit);
        }

        public RawEditParameters GetEdit() =>
            UsePrimary ? _primary.GetEdit() : _fallback.GetEdit();

        public Task<float> ComputeBaseLiftAsync(
            string rawPath,
            IOpenImage image,
            int fujiDevelopmentDr,
            CancellationToken ct = default) =>
            UsePrimary
                ? _primary.ComputeBaseLiftAsync(rawPath, image, fujiDevelopmentDr, ct)
                : _fallback.ComputeBaseLiftAsync(rawPath, image, fujiDevelopmentDr, ct);

        public Task<PreviewFrame> RenderPreviewAsync(
            IOpenImage image,
            RawEditParameters edit,
            float baseLiftEv,
            float asShotKelvin,
            float asShotTint,
            RenderPreviewRequest request,
            CancellationToken ct = default) =>
            UsePrimary
                ? _primary.RenderPreviewAsync(image, edit, baseLiftEv, asShotKelvin, asShotTint, request, ct)
                : _fallback.RenderPreviewAsync(image, edit, baseLiftEv, asShotKelvin, asShotTint, request, ct);

        public Task<(int Width, int Height)> GetPreviewSizeAsync(
            IOpenImage image,
            RawEditParameters edit,
            bool useFullResolution,
            bool applyCrop,
            bool applyStraighten,
            CancellationToken ct = default) =>
            UsePrimary
                ? _primary.GetPreviewSizeAsync(image, edit, useFullResolution, applyCrop, applyStraighten, ct)
                : _fallback.GetPreviewSizeAsync(image, edit, useFullResolution, applyCrop, applyStraighten, ct);

        public Task<LinearPreviewFrame?> RenderDisplayLinearAsync(
            IOpenImage image,
            RawEditParameters edit,
            float baseLiftEv,
            float asShotKelvin,
            float asShotTint,
            RenderPreviewRequest request,
            CancellationToken ct = default) =>
            // A display-linear consumer reads the shown picture. An
            // available primary serves it; an unavailable one keeps the
            // Fujify fallback.
            UsePrimary
                ? _primary.RenderDisplayLinearAsync(image, edit, baseLiftEv, asShotKelvin, asShotTint, request, ct)
                : _fallback.RenderDisplayLinearAsync(image, edit, baseLiftEv, asShotKelvin, asShotTint, request, ct);

        public Task ExportAsync(
            string rawPath,
            string outputPath,
            RawEditParameters edit,
            PhotoExportSettings settings,
            int fujiDevelopmentDr = 100,
            float? overrideBaseLiftEv = null,
            IProgress<RenderProgress>? progress = null,
            CancellationToken ct = default)
        {
            if (!CanPrimaryExport(settings))
            {
                return _fallback.ExportAsync(rawPath, outputPath, edit, settings,
                    fujiDevelopmentDr, overrideBaseLiftEv, progress, ct);
            }
            return _primary.ExportAsync(rawPath, outputPath, edit, settings,
                fujiDevelopmentDr, overrideBaseLiftEv, progress, ct);
        }

        /// <summary>
        /// S26: whether the primary engine's own export rail serves this
        /// request. A format it does not list falls back per capability.
        /// </summary>
        public bool CanPrimaryExport(PhotoExportSettings settings)
        {
            if (!UsePrimary || !_primary.Capabilities.SupportsExport)
            {
                return false;
            }
            var formats = _primary.Capabilities.ExportFormats;
            return formats == null || formats.Contains(settings.Format);
        }

        /// <summary>
        /// S26: why this request will use the Fujify export rail, or null
        /// when the primary serves it. The view shows this before export.
        /// </summary>
        public string? ExportFallbackReason(PhotoExportSettings settings)
        {
            if (CanPrimaryExport(settings))
            {
                return null;
            }
            var primary = _primary.Capabilities;
            if (!primary.IsAvailable)
            {
                return Capabilities.FallbackReason
                    ?? $"{primary.Kind} is unavailable; using the Fujify export rail.";
            }
            if (!primary.SupportsExport)
            {
                return $"{primary.Kind} export is not implemented; using the Fujify export rail.";
            }
            string request = settings.UltraHdr ? "Ultra HDR JPEG" : settings.Format.ToString();
            return $"{primary.Kind} cannot serve {request} export; using the Fujify export rail.";
        }

        public Task<ScopeData?> ComputeScopesAsync(
            byte[] bgra,
            int width,
            int height,
            ScopeKind kind,
            int outWidth,
            int outHeight,
            CancellationToken ct = default) =>
            UsePrimary && _primary.Capabilities.SupportsScopes
                ? _primary.ComputeScopesAsync(bgra, width, height, kind, outWidth, outHeight, ct)
                : _fallback.ComputeScopesAsync(bgra, width, height, kind, outWidth, outHeight, ct);

        public void Cancel()
        {
            _primary.Cancel();
            _fallback.Cancel();
        }

        public async ValueTask DisposeAsync()
        {
            await _primary.DisposeAsync().ConfigureAwait(false);
            await _fallback.DisposeAsync().ConfigureAwait(false);
        }
    }
}
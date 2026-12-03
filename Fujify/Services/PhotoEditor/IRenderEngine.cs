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

namespace Fujify.Services.PhotoEditor
{
    public enum RenderEngineKind
    {
        Fujify,
        GreyCard
    }

    public sealed record RenderImageMetadata(
        ushort Orientation,
        float BaselineExposureEv,
        float AsShotKelvin,
        float AsShotTint,
        bool IsMonochrome,
        string? CameraMake = null,
        string? CameraModel = null);

    /// <summary>
    /// An opened image, owned by the engine that opened it. The legacy
    /// linear pixels are available only from the Fujify adapter; a future
    /// GreyCard adapter can leave them null and keep its frame opaque.
    /// </summary>
    public interface IOpenImage : IDisposable
    {
        int Width { get; }
        int Height { get; }
        RenderImageMetadata Metadata { get; }
        DecodedLinearRaw? LegacyLinearPixels { get; }
    }

    /// <summary>
    /// One preview request. No ROI means the whole (possibly transformed)
    /// picture; an ROI is in full-image coordinates and means a zoomed crop.
    /// </summary>
    public sealed record RenderPreviewRequest(
        int RoiX = 0,
        int RoiY = 0,
        int RoiW = 0,
        int RoiH = 0,
        bool ForceNeutralCompare = false,
        bool IsCroppedCanvas = true,
        string? OverlayMaskId = null,
        PointColorTarget? VisualizePointColor = null,
        MaskOverlayStyle OverlayStyle = MaskOverlayStyle.Tint,
        bool VisualizeSpots = false,
        bool IsInteractiveDraft = false)
    {
        public bool HasRoi => RoiW > 0 && RoiH > 0;
    }

    public sealed record RenderProgress(string Stage, double Fraction);

    public sealed record RenderEngineCapabilities(
        RenderEngineKind Kind,
        bool IsAvailable,
        bool SupportsRoi,
        bool SupportsDraft,
        bool SupportsCompare,
        bool SupportsMaskOverlay,
        bool SupportsScopes,
        bool SupportsExport);

    public sealed class RenderEngineUnavailableException : InvalidOperationException
    {
        public RenderEngineUnavailableException(string message) : base(message)
        {
        }
    }

    /// <summary>
    /// The editor's render seam. The Fujify adapter preserves today's
    /// behavior; a GreyCard adapter will implement the same surface later.
    /// </summary>
    public interface IRenderEngine : IAsyncDisposable
    {
        RenderEngineKind Kind { get; }
        RenderEngineCapabilities Capabilities { get; }

        Task<IOpenImage> OpenAsync(string path, int maxEdge = 1600, CancellationToken ct = default);

        void SetEdit(RawEditParameters edit);
        RawEditParameters GetEdit();

        Task<RenderedPhotoResult> RenderPreviewAsync(
            IOpenImage image,
            RawEditParameters edit,
            float baseLiftEv,
            float asShotKelvin,
            float asShotTint,
            RenderPreviewRequest request,
            CancellationToken ct = default);

        Task ExportAsync(
            string rawPath,
            string outputPath,
            RawEditParameters edit,
            PhotoExportSettings settings,
            int fujiDevelopmentDr = 100,
            float? overrideBaseLiftEv = null,
            IProgress<RenderProgress>? progress = null,
            CancellationToken ct = default);

        Task<byte[]?> ComputeScopesAsync(
            byte[] bgra,
            int width,
            int height,
            ScopeKind kind,
            int outWidth,
            int outHeight,
            CancellationToken ct = default);

        void Cancel();
    }
}
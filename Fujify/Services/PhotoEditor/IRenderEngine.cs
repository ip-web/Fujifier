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
using System.Threading;
using System.Threading.Tasks;

namespace Fujify.Services.PhotoEditor
{
    public enum RenderEngineKind
    {
        Fujify,
        GreyCard
    }

    public sealed record ImageMetadata(
        int Width,
        int Height,
        int DisplayWidth,
        int DisplayHeight,
        bool HasFullResolution,
        ushort Orientation,
        float BaselineExposureEv,
        float AsShotKelvin,
        float AsShotTint,
        bool IsMonochrome,
        string? CameraMake = null,
        string? CameraModel = null);

    public sealed record HistogramData(
        int[] Luma,
        int[] R,
        int[] G,
        int[] B);

    public sealed record RenderStageTiming(string Stage, double Milliseconds);

    /// <summary>
    /// A display-space preview: BGRA8, sRGB encoded, row-major. RoiWidth and
    /// RoiHeight are the requested region in full-image coordinates; Width and
    /// Height are the pixels actually produced. Scale is rendered pixels per
    /// requested ROI pixel.
    /// </summary>
    public sealed record PreviewFrame(
        byte[] BgraBytes,
        int Width,
        int Height,
        int Stride,
        int RoiX,
        int RoiY,
        int RoiWidth,
        int RoiHeight,
        double Scale,
        HistogramData Histogram,
        IReadOnlyList<RenderStageTiming>? Timings = null,
        ulong Generation = 0)
    {
        public int PixelCount => Width * Height;
    }

    public sealed record LinearPreviewFrame(
        float[] Rgb,
        int Width,
        int Height);

    public sealed record ScopeData(
        ScopeKind Kind,
        int Width,
        int Height,
        int Stride,
        byte[] BgraBytes);

    /// <summary>
    /// An opened image, owned by the engine that opened it. Width/Height are
    /// the display-resolution dimensions; Metadata carries the full dimensions
    /// and whether a full-resolution decode is available.
    ///
    /// Ownership: the caller disposes it exactly once, after cancelling any
    /// in-flight render that uses it. A preview image and a full-resolution
    /// image may be the same object; dispose that object once. An image must
    /// not be used after disposal, and must not be passed to another engine
    /// instance. Replacement follows the same rule: cancel, then dispose.
    /// Disposal is idempotent.
    /// </summary>
    public interface IOpenImage : IDisposable
    {
        int Width { get; }
        int Height { get; }
        ImageMetadata Metadata { get; }
    }

    public sealed record RenderOpenOptions(
        int MaxEdge = 1600,
        bool DecodeFullResolution = false,
        int DisplayEdge = 1600);

    /// <summary>
    /// One preview request. No ROI means the whole (possibly transformed)
    /// picture; an ROI is in full-image coordinates and means a zoomed crop.
    ///
    /// The GreyCard engine always renders the fully transformed picture from
    /// the edit: the edit's crop, straighten and lens correction are applied.
    /// A caller that wants an untransformed frame passes an edit copy with
    /// crop, straighten and lens cleared.
    /// </summary>
    public sealed record RenderPreviewRequest(
        int RoiX = 0,
        int RoiY = 0,
        int RoiW = 0,
        int RoiH = 0,
        bool ForceNeutralCompare = false,
        string? OverlayMaskId = null,
        PointColorTarget? VisualizePointColor = null,
        MaskOverlayStyle OverlayStyle = MaskOverlayStyle.Tint,
        bool VisualizeSpots = false,
        bool IsInteractiveDraft = false,
        int TargetWidth = 0,
        int TargetHeight = 0,
        int ViewportWidth = 0,
        int ViewportHeight = 0,
        int DraftMaxEdge = 0,
        ulong Generation = 0)
    {
        public bool HasRoi => RoiW > 0 && RoiH > 0;
        public bool HasTargetSize => TargetWidth > 0 && TargetHeight > 0;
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
        bool SupportsExport,
        string? FallbackReason = null,
        bool SupportsPreview = true)
    {
        /// <summary>
        /// Which editor control groups this engine can honor. Views read
        /// this through the view model; they never inspect the engine
        /// kind. An engine that does not report a set honors every group.
        /// </summary>
        public RenderEngineControls Controls { get; init; } = RenderEngineControls.AllSupported;

        /// <summary>
        /// S22: the most bytes an interactive render may spend on a
        /// full-resolution detail working set. When finite, the engine
        /// opens a reduced picture for interactive detail above it;
        /// export asks for full resolution explicitly. Views read this
        /// from the capability, never from the platform.
        /// </summary>
        public long InteractiveDetailBudgetBytes { get; init; } = long.MaxValue;

        /// <summary>
        /// S26: the export formats the engine's own rail writes. Null
        /// means every format a supporting engine offers; a list means
        /// exactly those, and a request outside it falls back.
        /// </summary>
        public IReadOnlyCollection<PhotoExportFormat>? ExportFormats { get; init; }
    }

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

        Task<IOpenImage> OpenAsync(string path, RenderOpenOptions? options = null, CancellationToken ct = default);

        void SetEdit(RawEditParameters edit);
        RawEditParameters GetEdit();

        Task<float> ComputeBaseLiftAsync(
            string rawPath,
            IOpenImage image,
            int fujiDevelopmentDr,
            CancellationToken ct = default);

        Task<PreviewFrame> RenderPreviewAsync(
            IOpenImage image,
            RawEditParameters edit,
            float baseLiftEv,
            float asShotKelvin,
            float asShotTint,
            RenderPreviewRequest request,
            CancellationToken ct = default);

        Task<(int Width, int Height)> GetPreviewSizeAsync(
            IOpenImage image,
            RawEditParameters edit,
            bool useFullResolution,
            bool applyCrop,
            CancellationToken ct = default);

        Task<LinearPreviewFrame?> RenderDisplayLinearAsync(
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

        Task<ScopeData?> ComputeScopesAsync(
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

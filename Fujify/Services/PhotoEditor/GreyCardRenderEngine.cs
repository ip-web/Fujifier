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
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Fujify.Services;

namespace Fujify.Services.PhotoEditor
{
    internal sealed class GreyCardOpenImage : IOpenImage
    {
        private readonly object _lock = new();
        private IntPtr _handle;
        private bool _disposed;

        public GreyCardOpenImage(IntPtr handle, ImageMetadata metadata)
        {
            _handle = handle;
            Metadata = metadata;
        }

        public int Width => Metadata.DisplayWidth;
        public int Height => Metadata.DisplayHeight;
        public ImageMetadata Metadata { get; }

        internal IntPtr Handle
        {
            get
            {
                lock (_lock)
                {
                    if (_disposed) throw new ObjectDisposedException(nameof(GreyCardOpenImage));
                    return _handle;
                }
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                if (_handle != IntPtr.Zero)
                {
                    GreyCardNative.gc_image_release(_handle);
                    _handle = IntPtr.Zero;
                }
            }
        }
    }

    /// <summary>
    /// The GreyCard engine behind the seam: open (full, reduced or
    /// metadata), the neutral develop into a caller-owned BGRA buffer,
    /// and the Fujifilm finish set through the one edit mapper. Preview
    /// only; export, scopes, ROI, draft and compare stay false in the
    /// capabilities, so the view model keeps them on the Fujify path or
    /// its fallback.
    /// </summary>
    public sealed class GreyCardRenderEngine : IRenderEngine
    {
        private readonly object _editLock = new();
        private readonly HashSet<FilmProfileId> _loadedLuts = new();
        private readonly OfficialLutService _lutService = new();
        private RawEditParameters _edit = new();
        private IntPtr _engine;
        private readonly string? _initError;
        private readonly long _interactiveDetailBudgetBytes;

        public GreyCardRenderEngine(long interactiveDetailBudgetBytes = long.MaxValue)
        {
            _interactiveDetailBudgetBytes = Math.Max(0, interactiveDetailBudgetBytes);
            if (!GreyCardNative.IsAvailable)
            {
                _initError = "GreyCard native library is not available.";
                return;
            }

            if (GreyCardNative.gc_abi_version() != GreyCardNative.AbiVersion)
            {
                _initError = "GreyCard native ABI version mismatch.";
                return;
            }

            var options = new GreyCardNative.GcEngineOptions
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcEngineOptions>(),
                AbiVersion = GreyCardNative.AbiVersion
            };
            byte[] error = new byte[2048];
            int code = GreyCardNative.gc_engine_create(
                ref options, out _engine, error, (UIntPtr)error.Length);
            if (code != GreyCardNative.Ok)
            {
                _initError = GreyCardNative.ErrorText(error);
                _engine = IntPtr.Zero;
            }
            else if (_interactiveDetailBudgetBytes < long.MaxValue)
            {
                GreyCardNative.gc_set_detail_budget(
                    _engine, (ulong)_interactiveDetailBudgetBytes);
            }
        }

        public RenderEngineKind Kind => RenderEngineKind.GreyCard;

        public RenderEngineCapabilities Capabilities => new(
            RenderEngineKind.GreyCard,
            IsAvailable: _engine != IntPtr.Zero,
            SupportsRoi: _engine != IntPtr.Zero,
            SupportsDraft: _engine != IntPtr.Zero,
            SupportsCompare: false,
            SupportsMaskOverlay: false,
            SupportsScopes: false,
            SupportsExport: false,
            SupportsPreview: _engine != IntPtr.Zero)
        {
            Controls = GreyCardEditControls.Controls,
            InteractiveDetailBudgetBytes = _interactiveDetailBudgetBytes
        };

        public static bool IsNativeAvailable => GreyCardNative.IsAvailable;
        internal IntPtr HandleForTests => _engine;

        internal (ulong Bytes, ulong Hits, ulong Misses, ulong Budget) GetDetailCacheInfo(
            IOpenImage image)
        {
            if (image is not GreyCardOpenImage grey) throw new ArgumentException(
                "Expected a GreyCard image.", nameof(image));
            int code = GreyCardNative.gc_image_detail_cache_info(
                _engine, grey.Handle, out ulong bytes, out ulong hits, out ulong misses,
                out ulong budget);
            if (code != GreyCardNative.Ok) throw new InvalidOperationException(
                "The detail cache could not be read.");
            return (bytes, hits, misses, budget);
        }

        private (int Width, int Height) ProbeSize(string path, byte[] error)
        {
            var open = new GreyCardNative.GcOpenOptions
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcOpenOptions>(),
                AbiVersion = GreyCardNative.AbiVersion,
                MaxEdge = 0,
                DecodeFull = 0
            };
            var info = new GreyCardNative.GcImageInfo
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcImageInfo>(),
                AbiVersion = GreyCardNative.AbiVersion,
                Make = new byte[64],
                Model = new byte[64]
            };
            int code = GreyCardNative.gc_image_open(
                _engine, path, ref open, out IntPtr image, ref info,
                error, (UIntPtr)error.Length);
            if (code != GreyCardNative.Ok) return (0, 0);
            GreyCardNative.gc_image_release(image);
            return ((int)info.FullWidth, (int)info.FullHeight);
        }

        public Task<IOpenImage> OpenAsync(
            string path,
            RenderOpenOptions? options = null,
            CancellationToken ct = default)
        {
            ThrowIfUnavailable();

            options ??= new RenderOpenOptions();
            return Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                var open = new GreyCardNative.GcOpenOptions
                {
                    StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcOpenOptions>(),
                    AbiVersion = GreyCardNative.AbiVersion,
                    MaxEdge = (uint)Math.Max(0, options.MaxEdge),
                    DecodeFull = options.DecodeFullResolution ? 1u : 0u,
                    DisplayEdge = (uint)Math.Max(0, options.DisplayEdge)
                };
                var info = new GreyCardNative.GcImageInfo
                {
                    StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcImageInfo>(),
                    AbiVersion = GreyCardNative.AbiVersion,
                    Make = new byte[64],
                    Model = new byte[64]
                };
                byte[] error = new byte[4096];
                if (options.DecodeFullResolution &&
                    _interactiveDetailBudgetBytes < long.MaxValue)
                {
                    long pixels = _interactiveDetailBudgetBytes / (3L * sizeof(float));
                    var (fullWidth, fullHeight) = ProbeSize(path, error);
                    long fullPixels = (long)fullWidth * fullHeight;
                    if (fullPixels > pixels && fullPixels > 0)
                    {
                        double scale = Math.Sqrt(pixels / (double)fullPixels);
                        int edge = Math.Max(64,
                            (int)Math.Floor(Math.Max(fullWidth, fullHeight) * scale));
                        // Interactive detail runs on a reduced open; the
                        // export rail asks for full resolution explicitly.
                        open.DecodeFull = 0;
                        open.MaxEdge = (uint)edge;
                    }
                }
                int code = GreyCardNative.gc_image_open(
                    _engine, path, ref open, out IntPtr image, ref info,
                    error, (UIntPtr)error.Length);
                if (code != GreyCardNative.Ok)
                {
                    throw new InvalidOperationException(GreyCardNative.ErrorText(error));
                }

                var metadata = new ImageMetadata(
                    (int)info.FullWidth,
                    (int)info.FullHeight,
                    (int)info.DisplayWidth,
                    (int)info.DisplayHeight,
                    info.HasFullResolution != 0,
                    (ushort)info.Orientation,
                    info.BaselineExposure,
                    info.AsShotKelvin,
                    info.AsShotTint,
                    info.IsMonochrome != 0,
                    GreyCardNative.Name(info.Make),
                    GreyCardNative.Name(info.Model));
                return (IOpenImage)new GreyCardOpenImage(image, metadata);
            }, ct);
        }

        public void SetEdit(RawEditParameters edit)
        {
            ArgumentNullException.ThrowIfNull(edit);
            lock (_editLock)
            {
                _edit = edit.Clone();
            }
            if (_engine == IntPtr.Zero) return;
            try
            {
                // The base lift is not known here; a preview re-sends the
                // edit with it. This keeps the native state current for any
                // caller that previews without calling SetEdit again.
                SyncEdit(edit, 0f);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[GreyCard] edit not applied: {ex.Message}");
            }
        }

        public RawEditParameters GetEdit()
        {
            lock (_editLock)
            {
                return _edit.Clone();
            }
        }

        public async Task<float> ComputeBaseLiftAsync(
            string rawPath,
            IOpenImage image,
            int fujiDevelopmentDr,
            CancellationToken ct = default)
        {
            ThrowIfUnavailable();
            var (ok, decoded, error) = await DngLabNative.DecodeLinearRgbAsync(rawPath, 1600, ct)
                .ConfigureAwait(false);
            if (!ok || decoded == null)
            {
                throw new InvalidOperationException(error ?? "The RAW could not be decoded for the base lift.");
            }
            var renderer = new RawPhotoRenderEngine();
            return await Task.Run(
                () => renderer.ComputeNormalizedBaseLiftEv(rawPath, decoded, fujiDevelopmentDr), ct)
                .ConfigureAwait(false);
        }

        public Task<PreviewFrame> RenderPreviewAsync(
            IOpenImage image,
            RawEditParameters edit,
            float baseLiftEv,
            float asShotKelvin,
            float asShotTint,
            RenderPreviewRequest request,
            CancellationToken ct = default)
        {
            if (image is not GreyCardOpenImage grey) throw new ArgumentException("Expected a GreyCard image.", nameof(image));
            ThrowIfUnavailable();

            return Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                RawEditParameters previewEdit = request.ForceNeutralCompare
                    ? NeutralOf(edit)
                    : edit;
                SyncEdit(previewEdit, baseLiftEv);

                var (width, height) = ChooseTarget(grey, request);
                int required = checked(width * height * 4);
                byte[] bgra = new byte[required];
                bool hasRoi = request.HasRoi;
                var desc = new GreyCardNative.GcPreviewDesc
                {
                    StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcPreviewDesc>(),
                    AbiVersion = GreyCardNative.AbiVersion,
                    TargetWidth = (uint)width,
                    TargetHeight = (uint)height,
                    RoiX = hasRoi ? (uint)Math.Max(0, request.RoiX) : 0u,
                    RoiY = hasRoi ? (uint)Math.Max(0, request.RoiY) : 0u,
                    RoiWidth = hasRoi ? (uint)Math.Max(1, request.RoiW) : (uint)grey.Metadata.DisplayWidth,
                    RoiHeight = hasRoi ? (uint)Math.Max(1, request.RoiH) : (uint)grey.Metadata.DisplayHeight,
                    Format = 1,
                    Generation = request.Generation
                };
                var info = new GreyCardNative.GcPreviewInfo
                {
                    StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcPreviewInfo>(),
                    AbiVersion = GreyCardNative.AbiVersion
                };
                byte[] error = new byte[4096];
                var handle = GCHandle.Alloc(bgra, GCHandleType.Pinned);
                try
                {
                    int code = GreyCardNative.gc_preview(
                        _engine, grey.Handle, ref desc, handle.AddrOfPinnedObject(),
                        (UIntPtr)bgra.Length, ref info, error, (UIntPtr)error.Length);
                    if (code != GreyCardNative.Ok)
                    {
                        throw new InvalidOperationException(GreyCardNative.ErrorText(error));
                    }
                }
                finally
                {
                    handle.Free();
                }

                var histogram = BuildHistogram(bgra);
                int roiW = hasRoi ? Math.Max(1, request.RoiW) : grey.Metadata.DisplayWidth;
                int roiH = hasRoi ? Math.Max(1, request.RoiH) : grey.Metadata.DisplayHeight;
                return new PreviewFrame(
                    bgra, width, height, width * 4,
                    hasRoi ? Math.Max(0, request.RoiX) : 0,
                    hasRoi ? Math.Max(0, request.RoiY) : 0,
                    roiW, roiH,
                    width / (double)roiW,
                    histogram, null, request.Generation);
            }, ct);
        }

        public Task<(int Width, int Height)> GetPreviewSizeAsync(
            IOpenImage image,
            RawEditParameters edit,
            bool useFullResolution,
            bool applyCrop,
            bool applyStraighten,
            CancellationToken ct = default)
        {
            if (image is not GreyCardOpenImage grey) throw new ArgumentException("Expected a GreyCard image.", nameof(image));
            bool full = useFullResolution && grey.Metadata.HasFullResolution;
            int width = full ? grey.Metadata.Width : grey.Metadata.DisplayWidth;
            int height = full ? grey.Metadata.Height : grey.Metadata.DisplayHeight;
            if (applyCrop && edit.HasCrop)
            {
                width = Math.Max(1, (int)Math.Round(width * Math.Clamp(edit.CropWidth, 0f, 1f)));
                height = Math.Max(1, (int)Math.Round(height * Math.Clamp(edit.CropHeight, 0f, 1f)));
            }
            int steps = ((edit.Rotation90Steps % 4) + 4) % 4;
            if (steps == 1 || steps == 3)
            {
                (width, height) = (height, width);
            }
            return Task.FromResult((width, height));
        }

        public async Task<LinearPreviewFrame?> RenderDisplayLinearAsync(
            IOpenImage image,
            RawEditParameters edit,
            float baseLiftEv,
            float asShotKelvin,
            float asShotTint,
            RenderPreviewRequest request,
            CancellationToken ct = default)
        {
            // The seam has no separate linear surface: the display-linear
            // consumers (spot detection, retouch) read sRGB-encoded floats,
            // which is what the preview already produces. Serving them here
            // keeps them consistent with the shown picture; they are not
            // routed to a Fujify decode with different colour.
            var frame = await RenderPreviewAsync(
                image, edit, baseLiftEv, asShotKelvin, asShotTint, request, ct)
                .ConfigureAwait(false);
            int pixels = frame.Width * frame.Height;
            var rgb = new float[pixels * 3];
            byte[] bgra = frame.BgraBytes;
            for (int p = 0, i = 0, o = 0; p < pixels; p++, i += 4, o += 3)
            {
                rgb[o] = bgra[i + 2] / 255f;
                rgb[o + 1] = bgra[i + 1] / 255f;
                rgb[o + 2] = bgra[i] / 255f;
            }
            return new LinearPreviewFrame(rgb, frame.Width, frame.Height);
        }

        public Task ExportAsync(
            string rawPath,
            string outputPath,
            RawEditParameters edit,
            PhotoExportSettings settings,
            int fujiDevelopmentDr = 100,
            float? overrideBaseLiftEv = null,
            IProgress<RenderProgress>? progress = null,
            CancellationToken ct = default) =>
            Task.FromException(NotImplemented());

        public Task<ScopeData?> ComputeScopesAsync(
            byte[] bgra,
            int width,
            int height,
            ScopeKind kind,
            int outWidth,
            int outHeight,
            CancellationToken ct = default) =>
            Task.FromException<ScopeData?>(NotImplemented());

        public void Cancel() => GreyCardNative.gc_cancel(_engine, 0);

        public ValueTask DisposeAsync()
        {
            if (_engine != IntPtr.Zero)
            {
                GreyCardNative.gc_engine_destroy(_engine);
                _engine = IntPtr.Zero;
            }
            return ValueTask.CompletedTask;
        }

        private void SyncEdit(RawEditParameters edit, float baseLiftEv)
        {
            // The engine never sees a control it cannot honor: unsupported
            // groups are returned to their defaults on a copy, while the
            // caller's edit keeps every value for a switch back to Fujify.
            RawEditParameters mapped = EditControlCatalog.ClearUnsupported(
                edit, GreyCardEditControls.Controls);

            if (OfficialLutService.GetSpec(mapped.FilmProfile) != null)
            {
                EnsureLut(mapped.FilmProfile);
            }

            byte[] json = Encoding.UTF8.GetBytes(GreyCardEditMapper.ToJson(mapped, baseLiftEv));
            byte[] error = new byte[4096];
            int code = GreyCardNative.gc_edit_set_json(
                _engine, json, (UIntPtr)json.Length, error, (UIntPtr)error.Length);
            if (code != GreyCardNative.Ok)
            {
                throw new InvalidOperationException(GreyCardNative.ErrorText(error));
            }
        }

        private void EnsureLut(FilmProfileId profile)
        {
            if (profile == FilmProfileId.Neutral || profile == FilmProfileId.FLog2Flat) return;
            if (profile == FilmProfileId.CustomLut)
            {
                throw new InvalidOperationException("Custom LUTs are not on the GreyCard preview path yet.");
            }
            if (OfficialLutService.GetSpec(profile) == null) return;
            if (_loadedLuts.Contains(profile)) return;

            _ = _lutService.LoadLut(profile);
            string path = _lutService.ResolveLutFilePath(profile)
                ?? throw new FileNotFoundException($"Official LUT for {profile} is not installed.");
            byte[] bytes = File.ReadAllBytes(path);
            if (!GreyCardFujifilmStage.SetLut(_engine, profile, bytes, out string? error))
            {
                throw new InvalidOperationException(error ?? "The LUT could not be handed to GreyCard.");
            }
            _loadedLuts.Add(profile);
        }

        private static RawEditParameters NeutralOf(RawEditParameters edit)
        {
            var neutral = edit.Clone();
            neutral.FilmProfile = FilmProfileId.Neutral;
            neutral.LutStrength = 0f;
            neutral.ExposureEv = 0f;
            neutral.Contrast = 0f;
            neutral.Highlights = 0f;
            neutral.Shadows = 0f;
            neutral.Whites = 0f;
            neutral.Blacks = 0f;
            neutral.Saturation = 0f;
            neutral.Vibrance = 0f;
            neutral.ColorMixer.Reset();
            neutral.DynamicRange = 100;
            return neutral;
        }

        private static (int Width, int Height) ChooseTarget(GreyCardOpenImage image, RenderPreviewRequest request)
        {
            int sourceW = Math.Max(1, image.Metadata.DisplayWidth);
            int sourceH = Math.Max(1, image.Metadata.DisplayHeight);
            if (request.TargetWidth > 0 && request.TargetHeight > 0)
            {
                return (request.TargetWidth, request.TargetHeight);
            }

            if (request.HasRoi)
            {
                int roiW = Math.Max(1, request.RoiW);
                int roiH = Math.Max(1, request.RoiH);
                int vpW = request.ViewportWidth > 100 ? request.ViewportWidth : 1600;
                int vpH = request.ViewportHeight > 100 ? request.ViewportHeight : 1000;
                int dstW = roiW;
                int dstH = roiH;
                long maxTargetPixels = (long)(vpW * 1.25) * (long)(vpH * 1.25);
                if ((long)roiW * roiH > Math.Max(maxTargetPixels, 1_800_000L) &&
                    (roiW > vpW || roiH > vpH))
                {
                    double s = Math.Min(vpW * 1.20 / roiW, vpH * 1.20 / roiH);
                    if (s < 0.85)
                    {
                        dstW = Math.Max(32, (int)Math.Round(roiW * s));
                        dstH = Math.Max(32, (int)Math.Round(roiH * s));
                    }
                }

                // The ROI is in the opened image's display canvas, which is
                // also the coordinate space the working picture holds; never
                // ask for more pixels than the ROI itself.
                dstW = Math.Min(dstW, roiW);
                dstH = Math.Min(dstH, roiH);
                if (request.IsInteractiveDraft)
                {
                    int cap = request.DraftMaxEdge > 0 ? request.DraftMaxEdge : 900;
                    double s = Math.Min(1.0, cap / (double)Math.Max(dstW, dstH));
                    dstW = Math.Max(1, (int)Math.Round(dstW * s));
                    dstH = Math.Max(1, (int)Math.Round(dstH * s));
                }
                return (Math.Max(1, dstW), Math.Max(1, dstH));
            }

            int longEdge;
            if (request.ViewportWidth > 0 && request.ViewportHeight > 0)
            {
                longEdge = Math.Max(1, Math.Max(request.ViewportWidth, request.ViewportHeight));
            }
            else
            {
                longEdge = 1600;
            }
            if (request.IsInteractiveDraft)
            {
                longEdge = Math.Min(longEdge, request.DraftMaxEdge > 0 ? request.DraftMaxEdge : 900);
            }
            longEdge = Math.Min(longEdge, Math.Max(sourceW, sourceH));
            double scale = longEdge / (double)Math.Max(sourceW, sourceH);
            return (Math.Max(1, (int)Math.Round(sourceW * scale)),
                    Math.Max(1, (int)Math.Round(sourceH * scale)));
        }

        private static HistogramData BuildHistogram(byte[] bgra)
        {
            var luma = new int[256];
            var r = new int[256];
            var g = new int[256];
            var b = new int[256];
            for (int i = 0; i < bgra.Length; i += 4)
            {
                b[bgra[i]]++;
                g[bgra[i + 1]]++;
                r[bgra[i + 2]]++;
                int l = (int)(0.2126 * bgra[i + 2] + 0.7152 * bgra[i + 1] + 0.0722 * bgra[i] + 0.5);
                luma[Math.Clamp(l, 0, 255)]++;
            }
            return new HistogramData(luma, r, g, b);
        }

        private void ThrowIfUnavailable()
        {
            if (_engine == IntPtr.Zero)
            {
                throw new RenderEngineUnavailableException(
                    _initError ?? "GreyCard native engine is not available.");
            }
        }

        private static RenderEngineUnavailableException NotImplemented() =>
            new("GreyCard rendering is not implemented for this operation yet.");
    }
}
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
    /// S10 open/metadata adapter. Rendering is not implemented; the uniform
    /// FallbackRenderEngine keeps Fujify for preview/export until it is.
    /// </summary>
    public sealed class GreyCardRenderEngine : IRenderEngine
    {
        private readonly object _editLock = new();
        private RawEditParameters _edit = new();
        private IntPtr _engine;
        private readonly string? _initError;

        public GreyCardRenderEngine()
        {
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
                StructSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<GreyCardNative.GcEngineOptions>(),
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
        }

        public RenderEngineKind Kind => RenderEngineKind.GreyCard;

        public RenderEngineCapabilities Capabilities => new(
            RenderEngineKind.GreyCard,
            IsAvailable: _engine != IntPtr.Zero,
            SupportsRoi: false,
            SupportsDraft: false,
            SupportsCompare: false,
            SupportsMaskOverlay: false,
            SupportsScopes: false,
            SupportsExport: false,
            SupportsPreview: false);

        public static bool IsNativeAvailable => GreyCardNative.IsAvailable;
        internal IntPtr HandleForTests => _engine;

        public Task<IOpenImage> OpenAsync(
            string path,
            RenderOpenOptions? options = null,
            CancellationToken ct = default)
        {
            if (_engine == IntPtr.Zero)
            {
                throw new RenderEngineUnavailableException(
                    _initError ?? "GreyCard native engine is not available.");
            }

            options ??= new RenderOpenOptions();
            return Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                var open = new GreyCardNative.GcOpenOptions
                {
                    StructSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<GreyCardNative.GcOpenOptions>(),
                    AbiVersion = GreyCardNative.AbiVersion,
                    MaxEdge = (uint)Math.Max(0, options.MaxEdge),
                    DecodeFull = options.DecodeFullResolution ? 1u : 0u,
                    DisplayEdge = (uint)Math.Max(0, options.DisplayEdge)
                };
                var info = new GreyCardNative.GcImageInfo
                {
                    StructSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<GreyCardNative.GcImageInfo>(),
                    AbiVersion = GreyCardNative.AbiVersion,
                    Make = new byte[64],
                    Model = new byte[64]
                };
                byte[] error = new byte[4096];
                int code = GreyCardNative.gc_image_open(
                    _engine, path, ref open, out IntPtr image, ref info,
                    error, (UIntPtr)error.Length);
                if (code != GreyCardNative.Ok)
                {
                    throw new InvalidOperationException(
                        GreyCardNative.ErrorText(error));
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
                // RawEditParameters is not GreyCard's typed Edit; the mapper
                // is out of scope for S10, so this only keeps UI state.
                _edit = edit.Clone();
            }
        }

        public RawEditParameters GetEdit()
        {
            lock (_editLock)
            {
                return _edit.Clone();
            }
        }

        public Task<float> ComputeBaseLiftAsync(
            string rawPath,
            IOpenImage image,
            int fujiDevelopmentDr,
            CancellationToken ct = default) =>
            Task.FromException<float>(NotImplemented());

        public Task<PreviewFrame> RenderPreviewAsync(
            IOpenImage image,
            RawEditParameters edit,
            float baseLiftEv,
            float asShotKelvin,
            float asShotTint,
            RenderPreviewRequest request,
            CancellationToken ct = default) =>
            Task.FromException<PreviewFrame>(NotImplemented());

        public Task<(int Width, int Height)> GetPreviewSizeAsync(
            IOpenImage image,
            RawEditParameters edit,
            bool useFullResolution,
            bool applyCrop,
            bool applyStraighten,
            CancellationToken ct = default) =>
            Task.FromException<(int Width, int Height)>(NotImplemented());

        public Task<LinearPreviewFrame?> RenderDisplayLinearAsync(
            IOpenImage image,
            RawEditParameters edit,
            float baseLiftEv,
            float asShotKelvin,
            float asShotTint,
            RenderPreviewRequest request,
            CancellationToken ct = default) =>
            Task.FromException<LinearPreviewFrame?>(NotImplemented());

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

        private static RenderEngineUnavailableException NotImplemented() =>
            new("GreyCard rendering is not implemented yet.");
    }
}
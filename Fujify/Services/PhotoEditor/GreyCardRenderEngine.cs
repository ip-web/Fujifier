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
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Fujify.Services;
using SkiaSharp;

namespace Fujify.Services.PhotoEditor
{
    /// <summary>S-L4: the database's automatic answer for a file.</summary>
    public sealed record GreyCardLensReport(
        string Status,
        string? Camera,
        string? Lens,
        string? LensFromFile,
        bool FromBody,
        string Quality,
        bool OffersDistortion,
        bool OffersChromaticAberration,
        bool OffersVignetting,
        double? Scale);

    /// <summary>S-L4: one row of the lens picker.</summary>
    public sealed record GreyCardLensOption(
        string Name,
        string? Maker,
        bool OffMount,
        string Source,
        string? File,
        bool MadeOnThisBody,
        bool CarriesDistortion,
        bool CarriesChromaticAberration,
        bool CarriesVignetting);

    internal sealed class GreyCardOpenImage : IOpenImage
    {
        private readonly object _lock = new();
        // The engine's native gate: every native call that reads the handle
        // runs under it, so releasing the image takes the same gate and waits
        // for an in-flight call instead of freeing the Rust GcImage under it.
        private readonly object? _lifetimeGate;
        private IntPtr _handle;
        private bool _disposed;

        public GreyCardOpenImage(IntPtr handle, ImageMetadata metadata, object? lifetimeGate = null)
        {
            _handle = handle;
            Metadata = metadata;
            _lifetimeGate = lifetimeGate;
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
            if (_lifetimeGate is { } gate)
            {
                // Lock order is gate then _lock, the same order a native call
                // takes (gate -> Handle); the Monitor is reentrant, so a
                // dispose from inside a native pass does not deadlock.
                lock (gate)
                {
                    DisposeCore();
                }
                return;
            }
            DisposeCore();
        }

        private void DisposeCore()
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
    /// and the Fujifilm finish set through the one edit mapper. Preview,
    /// ROI, draft, scopes and compare follow the native engine's presence;
    /// export falls back per capability for formats it does not write.
    /// </summary>
    public sealed class GreyCardRenderEngine : IRenderEngine, IDisposable
    {
        private readonly object _editLock = new();
        // One native pass at a time: the edit upload, the mask set and the
        // preview/export calls share engine state (and the LUT set is not
        // thread-safe), so overlapping render tasks corrupted it when the
        // live mask proxy started reaching the engine again.
        private readonly object _nativeGate = new();
        private readonly HashSet<FilmProfileId> _loadedLuts = new();
        private readonly OfficialLutService _lutService;
        private readonly GreyCardCustomLutBinder _customLuts;
        private readonly DngRawExport.DngConverter _dngConverter;
        private string? _lastReportedCustomLutError;
        private bool _notifiedWbShift;
        private RawEditParameters _edit = new();
        private readonly object _maskLock = new();
        private int _maskCount;
        private string? _lastMaskHash;
        private IntPtr _engine;
        // Written by Dispose under both _nativeGate and _lifecycleLock.
        // Native passes read it under _nativeGate; the pinned cancellation
        // path reads it under _lifecycleLock; either way the pointer can
        // never be freed between a check and a call.
        private bool _disposed;
        // Cancellation must run while an export holds _nativeGate (gc_cancel
        // is designed for that), so it pins the engine through a refcount
        // instead: Dispose takes the gate, then waits for the pins to drain
        // before it destroys the engine.
        private readonly object _lifecycleLock = new();
        private int _nativeLeases;
        private readonly string? _initError;
        private readonly long _interactiveDetailBudgetBytes;
        private long _exportGeneration;
        private long _activeExportGeneration;
        /// <summary>S43: how many dirty-region renders the rail
        /// served, for the tests.</summary>
        internal int RetouchRegionRenders { get; private set; }
        private sealed class ExportProgressContext
        {
            public IProgress<RenderProgress>? Progress;
        }

        private static readonly GreyCardNative.GcProgressCallback ExportProgressCallback = OnExportProgress;

        private static void OnExportProgress(IntPtr stage, float fraction, IntPtr user)
        {
            if (user == IntPtr.Zero)
            {
                return;
            }
            if (GCHandle.FromIntPtr(user).Target is not ExportProgressContext context ||
                context.Progress == null)
            {
                return;
            }
            string name = Marshal.PtrToStringUTF8(stage) ?? string.Empty;
            try
            {
                context.Progress.Report(new RenderProgress(name, Math.Clamp(fraction, 0f, 1f)));
            }
            catch
            {
            }
        }

        /// <summary>Raised with a user-facing message when a selected
        /// custom LUT cannot be applied; the frame renders without it.</summary>
        public event Action<string>? CustomLutError;

        /// <summary>Raised with a user-facing message when the WB fine
        /// shift cannot be applied; the frame renders without it.</summary>
        public event Action<string>? Notice;

        public GreyCardRenderEngine(
            long interactiveDetailBudgetBytes = long.MaxValue,
            OfficialLutService? lutService = null,
            DngRawExport.DngConverter? dngConverter = null)
        {
            _interactiveDetailBudgetBytes = Math.Max(0, interactiveDetailBudgetBytes);
            _lutService = lutService ?? new OfficialLutService();
            _dngConverter = dngConverter ?? DngLabNative.ConvertFileAsync;
            _customLuts = new GreyCardCustomLutBinder(
                (kind, bytes) => GreyCardFujifilmStage.SetLut(
                    _engine, (FilmProfileId)kind, bytes, out string? setError)
                    ? null
                    : setError ?? "GreyCard rejected the custom LUT.",
                kind => GreyCardFujifilmStage.ClearLut(_engine, (FilmProfileId)kind));
            if (!GreyCardNative.IsAvailable)
            {
                _initError = GreyCardNative.LoadError is { Length: > 0 } loadError
                    ? $"GreyCard native library failed to load: {loadError}"
                    : "GreyCard native library is not available.";
                return;
            }

            if (GreyCardNative.gc_abi_version() != GreyCardNative.AbiVersion)
            {
                _initError = "GreyCard native ABI version mismatch.";
                return;
            }
            if (!GreyCardNative.VerifyBuildFingerprint(
                    out string? expectedFingerprint, out string? actualFingerprint))
            {
                _initError =
                    $"GreyCard native library is stale (library '{actualFingerprint ?? "missing"}', " +
                    $"source '{expectedFingerprint ?? "missing"}'). Rebuild it with scripts/build-greycard-ffi.ps1.";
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
            else
            {
                InitializeLens();
                if (_interactiveDetailBudgetBytes < long.MaxValue)
                {
                    GreyCardNative.gc_set_detail_budget(
                        _engine, (ulong)_interactiveDetailBudgetBytes);
                }
            }
        }

        /// <summary>
        /// S-L3: installs the verified lensfun snapshot and gives the
        /// native engine its directory and the Adobe profile folder.
        /// A missing snapshot leaves lens correction off; it never
        /// blocks the engine.
        /// </summary>
        private void InitializeLens()
        {
            string? directory = LensfunDataService.EnsureInstalled();
            if (directory == null)
            {
                Debug.WriteLine("[GreyCard] no verified lensfun snapshot; lens correction off");
                return;
            }
            byte[] error = new byte[1024];
            int code = GreyCardNative.gc_lens_database_set(
                _engine, directory, out GreyCardNative.GcLensDbInfo info,
                error, (UIntPtr)error.Length);
            if (code != GreyCardNative.Ok)
            {
                Debug.WriteLine($"[GreyCard] lens database: {GreyCardNative.ErrorText(error)}");
                return;
            }
            LensfunDataService.Snapshot? manifest = LensfunDataService.ReadManifest();
            if (manifest != null &&
                (info.Cameras != manifest.Cameras ||
                 info.Lenses != manifest.Lenses ||
                 info.Mounts != manifest.Mounts))
            {
                Debug.WriteLine(
                    $"[GreyCard] lens snapshot counts {info.Cameras}/{info.Lenses}/{info.Mounts} " +
                    $"differ from the manifest {manifest.Cameras}/{manifest.Lenses}/{manifest.Mounts}");
            }
            string? profiles = LensfunDataService.ProfileDirectory;
            if (profiles != null)
            {
                GreyCardNative.gc_lens_profile_dir_set(
                    _engine, profiles, error, (UIntPtr)error.Length);
            }
        }

        public RenderEngineKind Kind => RenderEngineKind.GreyCard;

        /// <summary>S-L4: what the database makes of the image's file.</summary>
        public GreyCardLensReport? ResolveLens(IOpenImage image)
        {
            if (image is not GreyCardOpenImage open) return null;
            GreyCardLensReport? report = null;
            TryWithNative(() =>
            {
                byte[] error = new byte[1024];
                UIntPtr required = UIntPtr.Zero;
                int code = GreyCardNative.gc_lens_resolve(
                    _engine, open.Handle, Array.Empty<byte>(), UIntPtr.Zero,
                    out required, error, (UIntPtr)error.Length);
                if (code == GreyCardNative.ErrBufferTooSmall && required != UIntPtr.Zero)
                {
                    byte[] buffer = new byte[(int)required];
                    code = GreyCardNative.gc_lens_resolve(
                        _engine, open.Handle, buffer, (UIntPtr)buffer.Length,
                        out required, error, (UIntPtr)error.Length);
                    if (code == GreyCardNative.Ok)
                    {
                        report = ParseLensReport(buffer, (int)required);
                        return;
                    }
                }
                Debug.WriteLine($"[GreyCard] lens resolve: {GreyCardNative.ErrorText(error)}");
            });
            return report;
        }

        /// <summary>S-L4: the picker's rows: the database's lenses for
        /// the body's mounts, or the off-mount lenses for an adapter,
        /// plus the Adobe profiles in the profile folder.</summary>
        public IReadOnlyList<GreyCardLensOption> ListLenses(IOpenImage image, bool offMount)
        {
            if (image is not GreyCardOpenImage open)
                return Array.Empty<GreyCardLensOption>();
            IReadOnlyList<GreyCardLensOption> rows = Array.Empty<GreyCardLensOption>();
            TryWithNative(() =>
            {
                byte[] error = new byte[1024];
                UIntPtr required = UIntPtr.Zero;
                uint scope = offMount ? 1u : 0u;
                int code = GreyCardNative.gc_lens_list(
                    _engine, open.Handle, scope, Array.Empty<byte>(), UIntPtr.Zero,
                    out required, error, (UIntPtr)error.Length);
                if (code == GreyCardNative.ErrBufferTooSmall && required != UIntPtr.Zero)
                {
                    byte[] buffer = new byte[(int)required];
                    code = GreyCardNative.gc_lens_list(
                        _engine, open.Handle, scope, buffer, (UIntPtr)buffer.Length,
                        out required, error, (UIntPtr)error.Length);
                    if (code == GreyCardNative.Ok)
                    {
                        rows = ParseLensList(buffer, (int)required);
                        return;
                    }
                }
                Debug.WriteLine($"[GreyCard] lens list: {GreyCardNative.ErrorText(error)}");
            });
            return rows;
        }

        /// <summary>S-L4: copies an Adobe .lcp into the profile folder.</summary>
        public string? ImportLcp(string path, out string? errorText)
        {
            errorText = null;
            string? name = null;
            string? errorMessage = null;
            bool ran = TryWithNative(() =>
            {
                byte[] error = new byte[1024];
                UIntPtr required = UIntPtr.Zero;
                int code = GreyCardNative.gc_lens_import_lcp(
                    _engine, path, Array.Empty<byte>(), UIntPtr.Zero,
                    out required, error, (UIntPtr)error.Length);
                if (code == GreyCardNative.ErrBufferTooSmall && required != UIntPtr.Zero)
                {
                    byte[] buffer = new byte[(int)required];
                    code = GreyCardNative.gc_lens_import_lcp(
                        _engine, path, buffer, (UIntPtr)buffer.Length,
                        out required, error, (UIntPtr)error.Length);
                    if (code == GreyCardNative.Ok)
                    {
                        name = Encoding.UTF8.GetString(buffer, 0, (int)required);
                        return;
                    }
                }
                errorMessage = GreyCardNative.ErrorText(error);
            });
            errorText = ran ? errorMessage : "The GreyCard engine is not available.";
            return name;
        }

        private static GreyCardLensReport ParseLensReport(byte[] buffer, int length)
        {
            using var document = JsonDocument.Parse(buffer.AsMemory(0, length));
            JsonElement root = document.RootElement;
            JsonElement offers = root.TryGetProperty("offers", out JsonElement o) ? o : default;
            return new GreyCardLensReport(
                Text(root, "status") ?? "no_database",
                Text(root, "camera"),
                Text(root, "lens"),
                Text(root, "lens_from_file"),
                root.TryGetProperty("from_body", out JsonElement fromBody) && fromBody.ValueKind == JsonValueKind.True,
                Text(root, "quality") ?? "none",
                Flag(offers, "distortion"),
                Flag(offers, "chromatic_aberration"),
                Flag(offers, "vignetting"),
                root.TryGetProperty("scale", out JsonElement scale) && scale.ValueKind == JsonValueKind.Number
                    ? scale.GetDouble() : null);
        }

        private static IReadOnlyList<GreyCardLensOption> ParseLensList(byte[] buffer, int length)
        {
            using var document = JsonDocument.Parse(buffer.AsMemory(0, length));
            var rows = new List<GreyCardLensOption>();
            if (document.RootElement.TryGetProperty("lenses", out JsonElement lenses) &&
                lenses.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement lens in lenses.EnumerateArray())
                {
                    JsonElement carries = lens.TryGetProperty("carries", out JsonElement c) ? c : default;
                    rows.Add(new GreyCardLensOption(
                        Text(lens, "name") ?? string.Empty,
                        Text(lens, "maker"),
                        lens.TryGetProperty("off_mount", out JsonElement off) && off.ValueKind == JsonValueKind.True,
                        Text(lens, "source") ?? "database",
                        null,
                        true,
                        Flag(carries, "distortion"),
                        Flag(carries, "chromatic_aberration"),
                        Flag(carries, "vignetting")));
                }
            }
            if (document.RootElement.TryGetProperty("lcp", out JsonElement lcp) &&
                lcp.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement profile in lcp.EnumerateArray())
                {
                    rows.Add(new GreyCardLensOption(
                        Text(profile, "name") ?? string.Empty,
                        "Adobe",
                        false,
                        "lcp",
                        Text(profile, "file"),
                        profile.TryGetProperty("made_on_this_body", out JsonElement made) &&
                            made.ValueKind == JsonValueKind.True,
                        true, true, true));
                }
            }
            return rows;
        }

        private static string? Text(JsonElement element, string name) =>
            element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty(name, out JsonElement value) &&
            value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;

        private static bool Flag(JsonElement element, string name) =>
            element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty(name, out JsonElement value) &&
            value.ValueKind == JsonValueKind.True;

        public RenderEngineCapabilities Capabilities
        {
            get
            {
                bool available = EngineAvailable;
                return new(
                    RenderEngineKind.GreyCard,
                    IsAvailable: available,
                    SupportsRoi: available,
                    SupportsDraft: available,
                    SupportsCompare: available,
                    SupportsMaskOverlay: available,
                    SupportsScopes: available,
                    // S26: JPEG, PNG, TIFF 16/8-bit are written by GreyCard;
                    // HEIC and UltraHDR come back as RGB16 for the C# encoders.
                    // DNG is also written by GreyCard as a raw-preserving container.
                    SupportsExport: available,
                    SupportsPreview: available,
                    FallbackReason: available ? null : _initError)
                {
                    Controls = GreyCardEditControls.Controls,
                    InteractiveDetailBudgetBytes = _interactiveDetailBudgetBytes,
                    ExportFormats = new[]
                    {
                        PhotoExportFormat.Jpeg,
                        PhotoExportFormat.Png,
                        PhotoExportFormat.Tiff,
                        PhotoExportFormat.Heic,
                        PhotoExportFormat.Dng
                    }
                };
            }
        }

        public static bool IsNativeAvailable => GreyCardNative.IsAvailable;
        internal IntPtr HandleForTests
        {
            get { lock (_nativeGate) { return _engine; } }
        }

        /// <summary>The engine's native gate, for lifetime tests that hold
        /// it to stand in for an in-flight native call.</summary>
        internal object NativeGateForTests => _nativeGate;

        /// <summary>The export generation Cancel() would cancel, for the
        /// no-export-left-behind invariant.</summary>
        internal long ActiveExportGenerationForTests =>
            Interlocked.Read(ref _activeExportGeneration);

        /// <summary>V3: the native engine a viewport host creates its
        /// device from and renders against. Captured under the gate; the
        /// host is owned by the view model and must not outlive it.</summary>
        internal IntPtr NativeHandle
        {
            get { lock (_nativeGate) { return _engine; } }
        }

        /// <summary>V3: put the host's edit on the engine exactly as a
        /// preview does (capability mapping and LUT upload included).</summary>
        internal void PrepareViewportEdit(
            RawEditParameters edit, float baseLiftEv, float frameAspect) =>
            WithNative(() => SyncEdit(edit, baseLiftEv, frameAspect));

        /// <summary>V4: one viewport frame as a single native transaction.
        /// The edit upload, the view change and the render all read the same
        /// engine state, so they run under <c>_nativeGate</c>: a CPU
        /// preview/export cannot interleave with them and the frame is drawn
        /// for exactly the edit that was uploaded. The viewport handle is
        /// owned by the caller (the host holds its own render lock).</summary>
        internal ViewportFrameOutcome RenderViewportFrame(
            IGreyCardViewportApi api, IntPtr viewport,
            RawEditParameters edit, float baseLiftEv, float frameAspect,
            int targetWidth, int targetHeight, float zoom, float centerX, float centerY,
            byte[] frame, long readbackBytes)
        {
            int code = GreyCardNative.Ok, width = 0, height = 0;
            string error = string.Empty;
            bool viewRefused = false;
            WithNative(() =>
            {
                SyncEdit(edit, baseLiftEv, frameAspect);
                if (!api.SetView(
                        viewport, targetWidth, targetHeight, zoom, centerX, centerY,
                        out string viewError))
                {
                    viewRefused = true;
                    error = viewError;
                    return;
                }
                code = api.Render(
                    viewport, _engine, frame, out width, out height, readbackBytes,
                    out string renderError);
                error = renderError;
            });
            return new ViewportFrameOutcome(code, width, height, error, viewRefused);
        }

        /// <summary>V3: the developed linear working picture the viewport
        /// source is (the same picture `gc_preview` finishes), at the
        /// open image's size. ABI 7 has no dedicated export for it; this
        /// is the diagnostic linear export the V1/V2 gates used.</summary>
        internal float[]? ReadDevelopedWorkingPicture(
            IntPtr imageHandle, int displayWidth, int displayHeight,
            out int width, out int height, out string? error)
        {
            int w = 0, h = 0;
            string? readError = null;
            float[]? result = null;
            WithNative(() =>
            {
                result = ReadDevelopedWorkingPictureCore(
                    imageHandle, displayWidth, displayHeight, out w, out h, out readError);
            });
            width = w;
            height = h;
            error = readError;
            return result;
        }

        /// <summary>V4: apply the edit and read the developed working
        /// picture under one engine transaction so a background viewport
        /// warm cannot interleave with the CPU preview's edit.</summary>
        internal float[]? PrepareAndReadDevelopedWorkingPicture(
            RawEditParameters edit, float baseLiftEv, float frameAspect,
            IntPtr imageHandle, int displayWidth, int displayHeight,
            out int width, out int height, out string? error)
        {
            int w = 0, h = 0;
            string? readError = null;
            float[]? result = null;
            WithNative(() =>
            {
                SyncEdit(edit, baseLiftEv, frameAspect);
                result = ReadDevelopedWorkingPictureCore(
                    imageHandle, displayWidth, displayHeight, out w, out h, out readError);
            });
            width = w;
            height = h;
            error = readError;
            return result;
        }

        private float[]? ReadDevelopedWorkingPictureCore(
            IntPtr imageHandle, int displayWidth, int displayHeight,
            out int width, out int height, out string? error)
        {
            width = Math.Max(1, displayWidth);
            height = Math.Max(1, displayHeight);
            error = null;
            try
            {
                var desc = new GreyCardNative.GcDebugImageDesc
                {
                    StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcDebugImageDesc>(),
                    AbiVersion = GreyCardNative.AbiVersion,
                    Width = (uint)width,
                    Height = (uint)height,
                    Format = GreyCardNative.PixelF32RgbLinearWorking
                };
                var info = new GreyCardNative.GcDebugImageInfo
                {
                    StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcDebugImageInfo>(),
                    AbiVersion = GreyCardNative.AbiVersion
                };
                var pixels = new float[width * height * 3];
                byte[] errorBytes = new byte[4096];
                var pin = GCHandle.Alloc(pixels, GCHandleType.Pinned);
                try
                {
                    int code = GreyCardNative.gc_debug_linear(
                        _engine, imageHandle, ref desc, pin.AddrOfPinnedObject(),
                        (UIntPtr)(pixels.Length * 4), ref info, errorBytes,
                        (UIntPtr)errorBytes.Length);
                    if (code != GreyCardNative.Ok)
                    {
                        error = GreyCardNative.ErrorText(errorBytes);
                        return null;
                    }
                }
                finally
                {
                    pin.Free();
                }
                width = (int)info.Width;
                height = (int)info.Height;
                if (pixels.Length != width * height * 3)
                {
                    var exact = new float[width * height * 3];
                    Array.Copy(pixels, exact, Math.Min(pixels.Length, exact.Length));
                    return exact;
                }
                return pixels;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return null;
            }
        }

        internal (ulong Bytes, ulong Hits, ulong Misses, ulong Evictions, ulong Budget)
            GetPreparedCacheInfo(IOpenImage image)
        {
            if (image is not GreyCardOpenImage grey) throw new ArgumentException(
                "Expected a GreyCard image.", nameof(image));
            int code = 0;
            ulong bytes = 0, hits = 0, misses = 0, evictions = 0, budget = 0;
            WithNative(() =>
            {
                code = GreyCardNative.gc_image_prepared_cache_info(
                    _engine, grey.Handle, out bytes, out hits,
                    out misses, out evictions, out budget);
            });
            if (code != GreyCardNative.Ok) throw new InvalidOperationException(
                "The prepared cache could not be read.");
            return (bytes, hits, misses, evictions, budget);
        }

        internal (ulong Bytes, ulong Hits, ulong Misses, ulong Budget) GetDetailCacheInfo(
            IOpenImage image)
        {
            if (image is not GreyCardOpenImage grey) throw new ArgumentException(
                "Expected a GreyCard image.", nameof(image));
            int code = 0;
            ulong bytes = 0, hits = 0, misses = 0, budget = 0;
            WithNative(() =>
            {
                code = GreyCardNative.gc_image_detail_cache_info(
                    _engine, grey.Handle, out bytes, out hits, out misses, out budget);
            });
            if (code != GreyCardNative.Ok) throw new InvalidOperationException(
                "The detail cache could not be read.");
            return (bytes, hits, misses, budget);
        }

        private (int Width, int Height) ProbeSize(string path, byte[] error)
        {
            // Called from OpenAsync before its own native call; the open
            // reads engine state, so it runs as one gated pass like any other.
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
            IntPtr image = IntPtr.Zero;
            int code = 0;
            WithNative(() =>
            {
                code = GreyCardNative.gc_image_open(
                    _engine, path, ref open, out image, ref info,
                    error, (UIntPtr)error.Length);
            });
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
                IntPtr image = IntPtr.Zero;
                int code = 0;
                WithNative(() =>
                {
                    code = GreyCardNative.gc_image_open(
                        _engine, path, ref open, out image, ref info,
                        error, (UIntPtr)error.Length);
                });
                if (code != GreyCardNative.Ok)
                {
                    throw new InvalidOperationException(GreyCardNative.ErrorText(error));
                }

                var metadata = ToMetadata(info);
                return (IOpenImage)new GreyCardOpenImage(image, metadata, _nativeGate);
            }, ct);
        }

        private static ImageMetadata ToMetadata(GreyCardNative.GcImageInfo info) =>
            new(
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

        /// <summary>
        /// S26: a full-resolution open for the export rail. It bypasses
        /// the interactive detail budget: export is the caller's explicit
        /// request for the whole frame.
        /// </summary>
        private Task<GreyCardOpenImage> OpenFullAsync(string path, CancellationToken ct) =>
            Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                var open = new GreyCardNative.GcOpenOptions
                {
                    StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcOpenOptions>(),
                    AbiVersion = GreyCardNative.AbiVersion,
                    MaxEdge = 0,
                    DecodeFull = 1
                };
                var info = new GreyCardNative.GcImageInfo
                {
                    StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcImageInfo>(),
                    AbiVersion = GreyCardNative.AbiVersion,
                    Make = new byte[64],
                    Model = new byte[64]
                };
                byte[] error = new byte[4096];
                IntPtr image = IntPtr.Zero;
                int code = 0;
                WithNative(() =>
                {
                    code = GreyCardNative.gc_image_open(
                        _engine, path, ref open, out image, ref info,
                        error, (UIntPtr)error.Length);
                });
                if (code != GreyCardNative.Ok)
                {
                    throw new InvalidOperationException(GreyCardNative.ErrorText(error));
                }
                return new GreyCardOpenImage(image, ToMetadata(info), _nativeGate);
            }, ct);

        public void SetEdit(RawEditParameters edit)
        {
            ArgumentNullException.ThrowIfNull(edit);
            lock (_editLock)
            {
                _edit = edit.Clone();
            }
            try
            {
                // The base lift is not known here; a preview re-sends the
                // edit with it. This keeps the native state current for any
                // caller that previews without calling SetEdit again.
                WithNative(() => SyncEdit(edit, 0f));
            }
            catch (RenderEngineUnavailableException)
            {
                // An unavailable engine keeps the edit; the next preview
                // on a live engine re-sends it.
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

        /// <summary>
        /// M2: the mask set, sent as one JSON document. The native
        /// engine holds it per engine, across images, until it is
        /// cleared; a new engine starts with none. An unavailable
        /// engine throws as every other call does.
        /// </summary>
        public void SetMasks(GreyCardMaskSet set)
        {
            ArgumentNullException.ThrowIfNull(set);
            byte[] json = Encoding.UTF8.GetBytes(set.ToJson());
            WithNative(() =>
            {
                lock (_maskLock)
                {
                    byte[] error = new byte[4096];
                    int code = GreyCardNative.gc_masks_set_json(
                        _engine, json, (UIntPtr)json.Length, error, (UIntPtr)error.Length);
                    if (code != GreyCardNative.Ok)
                    {
                        throw new InvalidOperationException(GreyCardNative.ErrorText(error));
                    }
                    _maskCount = set.Masks.Count;
                }
            });
        }

        /// <summary>M2: drop the masks, the no-mask path.</summary>
        public void ClearMasks()
        {
            WithNative(() =>
            {
                lock (_maskLock)
                {
                    int code = GreyCardNative.gc_masks_clear(_engine);
                    if (code != GreyCardNative.Ok)
                    {
                        throw new InvalidOperationException("The GreyCard masks could not be cleared.");
                    }
                    _maskCount = 0;
                }
            });
        }

        /// <summary>M2: whether the engine's native mask list is
        /// non-empty, so the GPU viewport host stays on the CPU preview
        /// (the viewport does not render masks).</summary>
        public bool HasMasks
        {
            get
            {
                lock (_maskLock)
                {
                    return _maskCount > 0;
                }
            }
        }

        /// <summary>
        /// M3: derive the mask set from the edit's current masks and hand it
        /// to the native engine only when it changed. A set that carries no
        /// usable mask clears the previous one.
        /// </summary>
        private void SetMasksFromEdit(RawEditParameters edit, int width, int height)
        {
            var (set, _) = GreyCardMaskConverter.Convert(
                edit.Masks, edit, width, height);
            if (set.Masks.Count == 0)
            {
                if (HasMasks)
                {
                    ClearMasks();
                    _lastMaskHash = null;
                }
                return;
            }

            string hash = set.ToJson();
            if (string.Equals(hash, _lastMaskHash, StringComparison.Ordinal))
            {
                return;
            }
            SetMasks(set);
            _lastMaskHash = hash;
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
            return await Task.Run(
                () => RenderSupport.ComputeNormalizedBaseLiftEv(rawPath, decoded, fujiDevelopmentDr), ct)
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
                return WithNative(() =>
                {
                RawEditParameters previewEdit = request.ForceNeutralCompare
                    ? NeutralOf(edit)
                    : edit;
                SyncEdit(previewEdit, baseLiftEv, (float)grey.Width / Math.Max(1, grey.Height),
                    neutralFrame: request.ForceNeutralCompare,
                    asShotKelvin: asShotKelvin, asShotTint: asShotTint);

                if (request.ForceNeutralCompare)
                {
                    if (HasMasks)
                    {
                        ClearMasks();
                        _lastMaskHash = null;
                    }
                }
                else
                {
                    SetMasksFromEdit(
                        previewEdit, grey.Metadata.DisplayWidth, grey.Metadata.DisplayHeight);
                }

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
                    // A zero width and height mean the whole picture to
                    // the engine. Filling the display size here made the
                    // engine measure an unrotated frame on the turned
                    // canvas and cut the whole-frame develop short.
                    RoiWidth = hasRoi ? (uint)Math.Max(1, request.RoiW) : 0u,
                    RoiHeight = hasRoi ? (uint)Math.Max(1, request.RoiH) : 0u,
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

                // S46: the range preview on the display values, before the
                // mask overlay, as the old engine desaturates what the
                // selected target's weight does not reach. Display only:
                // the export never gets this target.
                if (!request.ForceNeutralCompare && request.VisualizePointColor is PointColorTarget visualise)
                {
                    GreyCardPointColorVisualizer.Apply(bgra, width, height, visualise);
                }

                if (!request.ForceNeutralCompare && request.OverlayMaskId != null)
                {
                    // The ROI is in canvas pixels; a request without one is
                    // the whole canvas (the frame), not the pre-edit display
                    // size the crop and the fit change.
                    (int canvasW, int canvasH) = SpotCoordinateMapper.CanvasSize(
                        edit, grey.Metadata.DisplayWidth, grey.Metadata.DisplayHeight);
                    GreyCardMaskOverlay.Composite(
                        bgra, width, height, edit.Masks, request.OverlayMaskId, request.OverlayStyle,
                        hasRoi ? request.RoiX : 0,
                        hasRoi ? request.RoiY : 0,
                        hasRoi ? request.RoiW : canvasW,
                        hasRoi ? request.RoiH : canvasH,
                        edit, grey.Metadata.DisplayWidth, grey.Metadata.DisplayHeight);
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
                });
            }, ct);
        }

        /// <summary>
        /// S43: a dirty region of the current edit's develop, from the
        /// cached whole-frame develop before the retouch. Null means
        /// the region rail cannot serve this request and the caller
        /// renders the whole frame. The ROI is in canvas pixels and
        /// the returned BGRA is its own size.
        /// </summary>
        public Task<byte[]?> RenderRetouchRegionAsync(
            IOpenImage image,
            RawEditParameters edit,
            float baseLiftEv,
            float asShotKelvin,
            float asShotTint,
            int roiX,
            int roiY,
            int roiW,
            int roiH,
            CancellationToken ct = default)
        {
            if (image is not GreyCardOpenImage grey) throw new ArgumentException("Expected a GreyCard image.", nameof(image));
            ThrowIfUnavailable();
            return Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                return WithNative<byte[]?>(() =>
                {
                if (HasMasks)
                {
                    return null;
                }
                SyncEdit(edit, baseLiftEv, (float)grey.Width / Math.Max(1, grey.Height),
                    asShotKelvin: asShotKelvin, asShotTint: asShotTint);
                int w = Math.Max(1, roiW);
                int h = Math.Max(1, roiH);
                byte[] bgra = new byte[checked(w * h * 4)];
                var desc = new GreyCardNative.GcPreviewDesc
                {
                    StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcPreviewDesc>(),
                    AbiVersion = GreyCardNative.AbiVersion,
                    TargetWidth = (uint)w,
                    TargetHeight = (uint)h,
                    RoiX = (uint)Math.Max(0, roiX),
                    RoiY = (uint)Math.Max(0, roiY),
                    RoiWidth = (uint)w,
                    RoiHeight = (uint)h,
                    Format = 1,
                    Generation = 0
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
                    int code = GreyCardNative.gc_preview_region(
                        _engine, grey.Handle, ref desc, handle.AddrOfPinnedObject(),
                        (UIntPtr)bgra.Length, ref info, error, (UIntPtr)error.Length);
                    if (code == GreyCardNative.Ok)
                    {
                        RetouchRegionRenders++;
                        return bgra;
                    }
                    if (code != GreyCardNative.ErrRegionFallback)
                    {
                        Debug.WriteLine(
                            $"[GreyCard] region render: {GreyCardNative.ErrorText(error)}");
                    }
                    return null;
                }
                finally
                {
                    handle.Free();
                }
                });
            }, ct);
        }

        /// <summary>
        /// S43: release the whole-frame base the dirty-region rail keeps.
        /// </summary>
        public void ReleaseRetouchCache(IOpenImage image)
        {
            if (image is not GreyCardOpenImage grey)
            {
                return;
            }
            try
            {
                TryWithNative(() =>
                    GreyCardNative.gc_retouch_cache_clear(_engine, grey.Handle));
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[GreyCard] retouch cache release: {ex.Message}");
            }
        }

        public Task<(int Width, int Height)> GetPreviewSizeAsync(
            IOpenImage image,
            RawEditParameters edit,
            bool useFullResolution,
            bool applyCrop,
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

        public async Task ExportAsync(
            string rawPath,
            string outputPath,
            RawEditParameters edit,
            PhotoExportSettings settings,
            int fujiDevelopmentDr = 100,
            float? overrideBaseLiftEv = null,
            IProgress<RenderProgress>? progress = null,
            CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(edit);
            ArgumentNullException.ThrowIfNull(settings);
            if (settings.Format == PhotoExportFormat.Dng)
            {
                await DngRawExport.ConvertAsync(
                    rawPath, outputPath, settings.Author, _dngConverter, progress, ct)
                    .ConfigureAwait(false);
                return;
            }
            ThrowIfUnavailable();

            bool ultraHdr = settings.UltraHdr && settings.Format == PhotoExportFormat.Jpeg;
            if (ultraHdr && (settings.LongEdge > 0 || settings.ColorSpace != ExportColorSpace.Srgb))
            {
                throw new InvalidOperationException("Ultra HDR export requires full-resolution sRGB output.");
            }

            ct.ThrowIfCancellationRequested();
            RawEditParameters mapped = EditControlCatalog.ClearUnsupported(
                edit, GreyCardEditControls.Controls);
            float baseLift;
            if (overrideBaseLiftEv is { } providedBaseLift)
            {
                baseLift = providedBaseLift;
            }
            else
            {
                float? computedBaseLift = await ComputeBaseLiftForExportAsync(
                    rawPath, fujiDevelopmentDr, ct).ConfigureAwait(false);
                if (computedBaseLift is not { } value)
                {
                    // Exporting with 0 would silently produce a darker image than the preview.
                    throw new InvalidOperationException(
                        "The RAW could not be decoded for the base lift.");
                }
                baseLift = value;
            }

            ulong generation = (ulong)Interlocked.Increment(ref _exportGeneration);
            Interlocked.Exchange(ref _activeExportGeneration, (long)generation);
            GCHandle contextHandle = default;
            try
            {
                using var registration = ct.Register(() => CancelExportGeneration(generation));
                using GreyCardOpenImage full = await OpenFullAsync(rawPath, ct).ConfigureAwait(false);
                var context = new ExportProgressContext { Progress = progress };
                contextHandle = GCHandle.Alloc(context);
                var desc = new GreyCardNative.GcExportDesc
                {
                    StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcExportDesc>(),
                    AbiVersion = GreyCardNative.AbiVersion,
                    RawPath = rawPath,
                    OutputPath = outputPath,
                    Format = MapFormat(settings, ultraHdr),
                    Quality = (uint)Math.Clamp(settings.Quality, 1, 100),
                    LongEdge = ultraHdr ? 0u : (uint)Math.Max(0, settings.LongEdge),
                    Space = MapSpace(ultraHdr || settings.Format == PhotoExportFormat.Heic
                        ? ExportColorSpace.Srgb
                        : settings.ColorSpace),
                    Sharpen = MapSharpen(settings.OutputSharpening),
                    Flags = (settings.EmbedProfile ? GreyCardNative.ExportEmbedProfile : 0u) |
                            GreyCardNative.ExportDither,
                    Generation = generation,
                    Progress = Marshal.GetFunctionPointerForDelegate(ExportProgressCallback),
                    User = GCHandle.ToIntPtr(contextHandle),
                    Author = settings.Author
                };
                var info = new GreyCardNative.GcExportInfo
                {
                    StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcExportInfo>(),
                    AbiVersion = GreyCardNative.AbiVersion
                };
                byte[] error = new byte[4096];

                bool pixelFormat = settings.Format is PhotoExportFormat.Heic ||
                    ultraHdr;
                if (!pixelFormat)
                {
                    // One pass: the edit upload, the masks and the file export
                    // are atomic, so no other request can change the state the
                    // exported pixels are made from.
                    WithNative(() =>
                    {
                        SyncEdit(mapped, baseLift, (float)full.Width / Math.Max(1, full.Height),
                            asShotKelvin: full.Metadata.AsShotKelvin, asShotTint: full.Metadata.AsShotTint);
                        SetMasksFromEdit(edit, full.Width, full.Height);
                        int code = GreyCardNative.gc_export(
                            _engine, full.Handle, ref desc, ref info, error, (UIntPtr)error.Length);
                        ThrowOnExport(code, error);
                    });
                    return;
                }

                // HEIC and Ultra HDR: the sync, the pixel export and the
                // metadata packet share one pass too, so a preview or a
                // second export cannot install a different edit between the
                // edit upload and the pixels it produces. Encoding is outside.
                (byte[] Rgba, int Width, int Height, byte[] Exif) encoded = WithNative(() =>
                {
                    SyncEdit(mapped, baseLift, (float)full.Width / Math.Max(1, full.Height),
                        asShotKelvin: full.Metadata.AsShotKelvin, asShotTint: full.Metadata.AsShotTint);
                    SetMasksFromEdit(edit, full.Width, full.Height);
                    byte[] pixels = RenderPixels(
                        desc, ref info, full.Handle, full.Metadata, mapped,
                        ultraHdr ? 0 : settings.LongEdge, error);
                    byte[] rgba = Rgb16ToRgba8(pixels, (int)info.Width, (int)info.Height);
                    byte[] exif = GetMetadataPacket(
                        full.Handle, (int)info.Width, (int)info.Height, settings.Author);
                    return (rgba, (int)info.Width, (int)info.Height, exif);
                });
                await EncodePixelsAsync(
                    encoded.Rgba, encoded.Width, encoded.Height, outputPath,
                    settings, ultraHdr, encoded.Exif, ct).ConfigureAwait(false);
            }
            finally
            {
                if (contextHandle.IsAllocated)
                {
                    contextHandle.Free();
                }
                Interlocked.Exchange(ref _activeExportGeneration, 0);
            }
        }

        private byte[] RenderPixels(
            GreyCardNative.GcExportDesc desc,
            ref GreyCardNative.GcExportInfo info,
            IntPtr image,
            ImageMetadata metadata,
            RawEditParameters edit,
            int longEdge,
            byte[] error)
        {
            var (width, height) = PredictExportSize(metadata, edit, longEdge);
            byte[] pixels = new byte[(long)width * height * 3 * 2];
            for (int attempt = 0; ; attempt++)
            {
                var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
                try
                {
                    desc.DstPixels = handle.AddrOfPinnedObject();
                    desc.DstLen = (UIntPtr)(ulong)pixels.Length;
                    int code = GreyCardNative.gc_export(
                        _engine, image, ref desc, ref info, error, (UIntPtr)error.Length);
                    if (code == GreyCardNative.Ok)
                    {
                        return pixels;
                    }
                    if (code != GreyCardNative.ErrBufferTooSmall || attempt > 0)
                    {
                        ThrowOnExport(code, error);
                    }
                }
                finally
                {
                    handle.Free();
                }
                pixels = new byte[checked((int)info.RequiredSize)];
            }
        }

        private byte[] GetMetadataPacket(
            IntPtr image, int width, int height, string? author)
        {
            byte[] error = new byte[4096];
            UIntPtr length;
            int code = GreyCardNative.gc_export_metadata_packet(
                image, (uint)width, (uint)height, 1, author, null,
                IntPtr.Zero, UIntPtr.Zero, out length, error, (UIntPtr)error.Length);
            if (code == GreyCardNative.Ok && length == UIntPtr.Zero)
            {
                return Array.Empty<byte>();
            }
            if (code != GreyCardNative.ErrBufferTooSmall || (ulong)length == 0)
            {
                AppLog.Warn("GreyCard", $"metadata packet unavailable: {GreyCardNative.ErrorText(error)}");
                UserAlerts.WarnOnce("AlertExportMetadataFailed");
                return Array.Empty<byte>();
            }

            byte[] packet = new byte[(int)(ulong)length];
            var handle = GCHandle.Alloc(packet, GCHandleType.Pinned);
            try
            {
                code = GreyCardNative.gc_export_metadata_packet(
                    image, (uint)width, (uint)height, 1, author, null,
                    handle.AddrOfPinnedObject(), (UIntPtr)(ulong)packet.Length,
                    out length, error, (UIntPtr)error.Length);
            }
            finally
            {
                handle.Free();
            }
            if (code != GreyCardNative.Ok)
            {
                AppLog.Warn("GreyCard", $"metadata packet failed: {GreyCardNative.ErrorText(error)}");
                UserAlerts.WarnOnce("AlertExportMetadataFailed");
                return Array.Empty<byte>();
            }
            return packet;
        }

        private static void ThrowOnExport(int code, byte[] error)
        {
            if (code == GreyCardNative.Ok)
            {
                return;
            }
            if (code == GreyCardNative.ErrCancelled)
            {
                throw new OperationCanceledException("GreyCard export was cancelled.");
            }
            throw new InvalidOperationException(GreyCardNative.ErrorText(error));
        }

        private static uint MapFormat(PhotoExportSettings settings, bool ultraHdr)
        {
            if (ultraHdr || settings.Format == PhotoExportFormat.Heic)
            {
                return GreyCardNative.ExportRgb16;
            }
            return settings.Format switch
            {
                PhotoExportFormat.Jpeg => GreyCardNative.ExportJpeg,
                PhotoExportFormat.Png => GreyCardNative.ExportPng,
                PhotoExportFormat.Tiff => GreyCardNative.ExportTiff16,
                _ => GreyCardNative.ExportJpeg
            };
        }

        private static uint MapSpace(ExportColorSpace space) => space switch
        {
            ExportColorSpace.DisplayP3 => GreyCardNative.SpaceDisplayP3,
            ExportColorSpace.AdobeRgb => GreyCardNative.SpaceAdobeRgb,
            ExportColorSpace.Rec2020 => GreyCardNative.SpaceRec2020,
            ExportColorSpace.ProPhoto => GreyCardNative.SpaceProPhoto,
            _ => GreyCardNative.SpaceSrgb
        };

        private static uint MapSharpen(OutputSharpeningLevel level) => level switch
        {
            OutputSharpeningLevel.Low => GreyCardNative.SharpenLow,
            OutputSharpeningLevel.Standard => GreyCardNative.SharpenStandard,
            OutputSharpeningLevel.High => GreyCardNative.SharpenHigh,
            _ => GreyCardNative.SharpenOff
        };

        private static (int Width, int Height) PredictExportSize(
            ImageMetadata metadata, RawEditParameters edit, int longEdge)
        {
            int width = Math.Max(1, metadata.Width);
            int height = Math.Max(1, metadata.Height);
            if (edit.HasCrop)
            {
                width = Math.Max(1, (int)Math.Round(width * Math.Clamp(edit.CropWidth, 0f, 1f)));
                height = Math.Max(1, (int)Math.Round(height * Math.Clamp(edit.CropHeight, 0f, 1f)));
            }
            int steps = ((edit.Rotation90Steps % 4) + 4) % 4;
            if (steps == 1 || steps == 3)
            {
                (width, height) = (height, width);
            }
            return longEdge > 0
                ? ExportResampler.TargetSize(width, height, longEdge)
                : (width, height);
        }

        private static byte[] Rgb16ToRgba8(byte[] rgb16, int width, int height)
        {
            int pixels = width * height;
            var rgba = new byte[pixels * 4];
            for (int i = 0; i < pixels; i++)
            {
                int s = i * 6;
                int d = i * 4;
                rgba[d] = Scale16(Read16(rgb16, s));
                rgba[d + 1] = Scale16(Read16(rgb16, s + 2));
                rgba[d + 2] = Scale16(Read16(rgb16, s + 4));
                rgba[d + 3] = 255;
            }
            return rgba;
        }

        private static int Read16(byte[] data, int offset) =>
            data[offset] | (data[offset + 1] << 8);

        private static byte Scale16(int v) => (byte)((v * 255 + 32767) / 65535);

        private async Task EncodePixelsAsync(
            byte[] rgba, int width, int height, string outputPath,
            PhotoExportSettings settings, bool ultraHdr, byte[] exif,
            CancellationToken ct)
        {
            int quality = Math.Clamp(settings.Quality, 50, 100);
            string temp = outputPath + $".tmp_{Guid.NewGuid():N}" +
                (ultraHdr || settings.Format == PhotoExportFormat.Heic ? ".heic" : ".jpg");
            try
            {
                if (settings.Format == PhotoExportFormat.Heic && !ultraHdr)
                {
                    await Task.Run(() =>
                    {
                        ImageExportEncoders.EncodeHeic(
                            rgba, width, height, quality, temp, settings.Author);
                        if (exif.Length > 0)
                        {
                            ImageExportEncoders.InjectHeifExif(temp, exif);
                        }
                    }, ct).ConfigureAwait(false);
                }
                else
                {
                    byte[] jpeg = await Task.Run(() =>
                    {
                        using var srgb = SKColorSpace.CreateSrgb();
                        var imageInfo = new SKImageInfo(
                            width, height, SKColorType.Rgba8888, SKAlphaType.Opaque, srgb);
                        // Wrap the existing RGBA buffer instead of copying it (a full-frame copy
                        // was 104 MB at 26 MP); the pin lives only for the encode below.
                        var rgbaHandle = GCHandle.Alloc(rgba, GCHandleType.Pinned);
                        try
                        {
                            using var data = SKData.Create(rgbaHandle.AddrOfPinnedObject(), rgba.Length);
                            using var image = SKImage.FromPixels(imageInfo, data, width * 4)
                                ?? throw new InvalidOperationException(
                                    $"Skia could not make a {width}x{height} image.");
                            using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, quality)
                                ?? throw new InvalidOperationException(
                                    $"Skia could not encode a {width}x{height} JPEG.");
                            byte[] bytes = encoded.ToArray();
                            return exif.Length == 0
                                ? bytes
                                : ImageExportEncoders.InjectJpegExifPacket(bytes, exif);
                        }
                        finally
                        {
                            rgbaHandle.Free();
                        }
                    }, ct).ConfigureAwait(false);
                    if (ultraHdr)
                    {
                        jpeg = await Task.Run(
                            () => UltraHdrJpegEncoder.EncodeFromSdrBytes(
                                jpeg, rgba, width, height, sdrIsBgra: false, 2.2f, Math.Clamp(quality - 5, 78, 95)), ct)
                            .ConfigureAwait(false);
                    }
                    await File.WriteAllBytesAsync(temp, jpeg, ct).ConfigureAwait(false);
                }
                File.Move(temp, outputPath, overwrite: true);
            }
            finally
            {
                if (File.Exists(temp))
                {
                    try { File.Delete(temp); } catch { }
                }
            }
        }

        private async Task<float?> ComputeBaseLiftForExportAsync(
            string rawPath, int fujiDevelopmentDr, CancellationToken ct)
        {
            var (ok, decoded, error) = await DngLabNative.DecodeLinearRgbAsync(rawPath, 1600, ct)
                .ConfigureAwait(false);
            if (!ok || decoded == null)
            {
                AppLog.Warn(
                    "GreyCard",
                    $"Base lift decode failed for '{rawPath}': {(string.IsNullOrWhiteSpace(error) ? "unknown native error" : error)}");
                return null;
            }
            return await Task.Run(
                () => RenderSupport.ComputeNormalizedBaseLiftEv(rawPath, decoded, fujiDevelopmentDr), ct)
                .ConfigureAwait(false);
        }

        public Task<ScopeData?> ComputeScopesAsync(
            byte[] bgra,
            int width,
            int height,
            ScopeKind kind,
            int outWidth,
            int outHeight,
            CancellationToken ct = default)
        {
            ThrowIfUnavailable();
            return Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                byte[]? pixels = ScopeRenderer.Render(
                    bgra, width, height, kind, outWidth, outHeight);
                ct.ThrowIfCancellationRequested();
                return pixels == null
                    ? null
                    : new ScopeData(kind, outWidth, outHeight, outWidth * 4, pixels);
            }, ct);
        }

        public void Cancel()
        {
            long active = Interlocked.Read(ref _activeExportGeneration);
            CancelExportGeneration(active > 0 ? (ulong)active : 0);
            // Only clear the generation this call cancelled: a new export may
            // have started while this call ran.
            if (active > 0)
            {
                Interlocked.CompareExchange(ref _activeExportGeneration, 0, active);
            }
        }

        public void Dispose()
        {
            lock (_nativeGate)
            {
                lock (_lifecycleLock)
                {
                    if (_disposed) return;
                    _disposed = true;
                    // A cancellation may be inside gc_cancel right now; let it
                    // finish before the engine it reads is freed.
                    while (_nativeLeases > 0)
                    {
                        Monitor.Wait(_lifecycleLock);
                    }
                    if (_engine != IntPtr.Zero)
                    {
                        GreyCardNative.gc_engine_destroy(_engine);
                        _engine = IntPtr.Zero;
                    }
                }
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }

        private void SyncEdit(
            RawEditParameters edit,
            float baseLiftEv,
            float frameAspect = GreyCardEditMapper.DefaultFrameAspect,
            bool neutralFrame = false,
            float? asShotKelvin = null,
            float? asShotTint = null)
        {
            Debug.Assert(Monitor.IsEntered(_nativeGate),
                "SyncEdit must run inside WithNative");
            // The engine never sees a control it cannot honor: unsupported
            // groups are returned to their defaults on a copy, while the
            // caller's edit keeps every value for a switch back to Fujify.
            RawEditParameters mapped = EditControlCatalog.ClearUnsupported(
                edit, GreyCardEditControls.Controls);

            // The native open reports an unknown as-shot white balance as
            // zero; the mapper's nullable contract needs it as absent so
            // the shift is skipped rather than mapped from a false target.
            bool asShotKnown = asShotKelvin is > 0f && float.IsFinite(asShotKelvin.Value)
                && asShotTint.HasValue && float.IsFinite(asShotTint.Value);
            float? mappedAsShotKelvin = asShotKnown ? asShotKelvin : null;
            float? mappedAsShotTint = asShotKnown ? asShotTint : null;
            bool shiftSkipped = (mapped.WbShiftRed != 0 || mapped.WbShiftBlue != 0)
                && mapped.WhiteBalance == WhiteBalancePreset.AsShot
                && !asShotKnown;
            if (shiftSkipped)
            {
                if (!_notifiedWbShift)
                {
                    _notifiedWbShift = true;
                    Notice?.Invoke("White-balance fine shift is not applied: the as-shot white balance is not known yet.");
                }
            }
            else
            {
                _notifiedWbShift = false;
            }

            int? fujifilmKindOverride = null;
            bool? preserveHueOverride = null;
            if (GreyCardCustomLutBinder.IsRequested(mapped, neutralFrame))
            {
                if (TryBindCustomLut(mapped, out CustomLutInputSpace space, out string? lutError))
                {
                    // The custom cube occupies PROVIA's native kind; the
                    // official PROVIA table is stale until it is re-uploaded.
                    _loadedLuts.Remove(FilmProfileId.Provia);
                    fujifilmKindOverride = (int)GreyCardCustomLutBinder.SlotKind;
                    if (space != CustomLutInputSpace.FLog2)
                    {
                        // Fujify applies no hue preservation to Rec.709 or
                        // Standard Log custom LUTs.
                        preserveHueOverride = false;
                    }
                    _lastReportedCustomLutError = null;
                }
                else
                {
                    // Fall back to no LUT, never to an official one.
                    mapped = mapped.Clone();
                    mapped.FilmProfile = FilmProfileId.Neutral;
                    mapped.CustomLutId = null;
                    mapped.LutStrength = 0f;
                    if (!string.Equals(_lastReportedCustomLutError, lutError, StringComparison.Ordinal))
                    {
                        _lastReportedCustomLutError = lutError;
                        CustomLutError?.Invoke($"Custom LUT not applied: {lutError}");
                    }
                }
            }
            else if (!neutralFrame)
            {
                _customLuts.Clear();
                if (OfficialLutService.GetSpec(mapped.FilmProfile) != null)
                {
                    EnsureLut(mapped.FilmProfile);
                }
            }

            byte[] json = Encoding.UTF8.GetBytes(GreyCardEditMapper.ToJson(
                mapped, baseLiftEv, frameAspect, fujifilmKindOverride, preserveHueOverride,
                mappedAsShotKelvin, mappedAsShotTint));
            byte[] error = new byte[4096];
            int code = GreyCardNative.gc_edit_set_json(
                _engine, json, (UIntPtr)json.Length, error, (UIntPtr)error.Length);
            if (code != GreyCardNative.Ok)
            {
                throw new InvalidOperationException(GreyCardNative.ErrorText(error));
            }
        }

        private bool TryBindCustomLut(
            RawEditParameters edit,
            out CustomLutInputSpace inputSpace,
            out string? error)
        {
            if (!GreyCardCustomLutAdapter.TryBuildNativeCube(
                    _lutService, edit.CustomLutId, out byte[] bytes,
                    out inputSpace, out string? key, out error))
            {
                return false;
            }
            if (!_customLuts.Ensure(key!, bytes))
            {
                error = _customLuts.LastError ?? "GreyCard rejected the custom LUT.";
                return false;
            }
            return true;
        }

        private void EnsureLut(FilmProfileId profile)
        {
            Debug.Assert(Monitor.IsEntered(_nativeGate),
                "EnsureLut must run inside WithNative");
            if (profile == FilmProfileId.Neutral || profile == FilmProfileId.FLog2Flat) return;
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
            neutral.CustomLutId = null;
            neutral.LutStrength = 0f;
            neutral.MonoFilter = MonoColorFilter.None;
            neutral.WbShiftRed = 0;
            neutral.WbShiftBlue = 0;
            neutral.Spots.Clear();
            neutral.RedEyes.Clear();
            neutral.LensBlur.Reset();
            // The before state keeps the camera white balance and the exposure
            // (base lift + slider); the film look and everything after it drops.
            neutral.Contrast = 0f;
            neutral.Highlights = 0f;
            neutral.Shadows = 0f;
            neutral.Whites = 0f;
            neutral.Blacks = 0f;
            neutral.DynamicRange = DynamicRangeChoice.Dr100;
            neutral.GreyCardDynamicRange = null;
            neutral.Saturation = 0f;
            neutral.Vibrance = 0f;
            neutral.ColorChrome = EffectStrength.Off;
            neutral.ColorChromeBlue = EffectStrength.Off;
            neutral.Clarity = 0f;
            neutral.Texture = 0f;
            neutral.Structure = 0f;
            neutral.Defringe = 0f;
            neutral.Dehaze = 0f;
            neutral.Sharpness = 0f;
            neutral.SharpenRadius = 1.0f;
            neutral.SharpenDetail = 25f;
            neutral.SharpenMasking = 0f;
            neutral.NoiseReduction = 0f;
            neutral.ColorNoiseReduction = 0f;
            neutral.RemoveHotPixels = false;
            neutral.Grain = EffectStrength.Off;
            neutral.GrainAmount = 0f;
            neutral.GreyCardSharpenAmount = 0f;
            neutral.GreyCardSharpenRadius = 1f;
            neutral.GreyCardSharpenThreshold = 0f;
            // The old engine's "before" is unsharpened, so the capture
            // deconvolution is off too.
            neutral.GreyCardCaptureSharpenEnabled = false;
            neutral.GreyCardNoiseEnabled = false;
            neutral.GreyCardNoiseStrength = 1.5f;
            neutral.GreyCardGrainAmount = 0f;
            neutral.GreyCardGrainSize = 0.5f;
            neutral.GreyCardGrainRoughness = 0.5f;
            neutral.GreyCardGrainKind = GrainKind.Cubic;
            neutral.HighlightDiffusion = 0f;
            neutral.Halation = 0f;
            neutral.BleachBypass = 0f;
            neutral.Fade = 0f;
            neutral.Vignette = 0f;
            neutral.VignetteMidpoint = 50f;
            neutral.VignetteRoundness = 0f;
            neutral.VignetteFeather = 50f;
            neutral.VignetteHighlights = 0f;
            neutral.ColorMixer.Reset();
            neutral.PointColors.Clear();
            neutral.ColorGrading.Reset();
            neutral.Calibration.Reset();
            neutral.Film.Reset();
            neutral.ConvertToGrayscale = false;
            neutral.GrayscaleMix.Reset();
            neutral.ParametricCurve.Reset();
            neutral.CurveRgb = [new(0f, 0f), new(1f, 1f)];
            neutral.CurveRed = [new(0f, 0f), new(1f, 1f)];
            neutral.CurveGreen = [new(0f, 0f), new(1f, 1f)];
            neutral.CurveBlue = [new(0f, 0f), new(1f, 1f)];
            neutral.LensCorrectionMode = LensCorrectionMode.Off;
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

        internal static HistogramData BuildHistogram(byte[] bgra)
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
            lock (_nativeGate)
            {
                if (_disposed || _engine == IntPtr.Zero)
                {
                    throw new RenderEngineUnavailableException(
                        _initError ?? "GreyCard native engine is not available.");
                }
            }
        }

        /// <summary>Whether the native engine is alive, read under the gate.</summary>
        private bool EngineAvailable
        {
            get { lock (_nativeGate) { return !_disposed && _engine != IntPtr.Zero; } }
        }

        /// <summary>Runs one native pass with the engine to itself, so the
        /// edit upload, the masks and the preview/export never interleave.</summary>
        private void WithNative(Action action)
        {
            lock (_nativeGate)
            {
                ThrowIfUnavailable();
                action();
            }
        }

        private T WithNative<T>(Func<T> action)
        {
            lock (_nativeGate)
            {
                ThrowIfUnavailable();
                return action();
            }
        }

        /// <summary>Runs one native pass when the engine is alive; returns
        /// false instead of throwing when it is unavailable or disposed.
        /// Takes the gate, so it cannot race <see cref="Dispose"/>.</summary>
        private bool TryWithNative(Action action)
        {
            lock (_nativeGate)
            {
                if (_disposed || _engine == IntPtr.Zero)
                {
                    return false;
                }
                action();
                return true;
            }
        }

        /// <summary>Cancels one export generation without the exclusive
        /// gate, so it runs while the export it targets holds it: gc_cancel
        /// only raises a watermark the export checks at stage boundaries.
        /// The engine is pinned for the call and Dispose waits for the pin,
        /// so the pointer cannot be freed under it. A missing engine is a
        /// no-op.</summary>
        private void CancelExportGeneration(ulong generation)
        {
            if (!TryPinEngine(out IntPtr engine))
            {
                return;
            }
            try
            {
                GreyCardNative.gc_cancel(engine, generation);
            }
            catch
            {
            }
            finally
            {
                UnpinEngine();
            }
        }

        /// <summary>Pins the native engine for a short call that must not
        /// take the exclusive gate. False when the engine is gone.</summary>
        private bool TryPinEngine(out IntPtr engine)
        {
            lock (_lifecycleLock)
            {
                if (_disposed || _engine == IntPtr.Zero)
                {
                    engine = IntPtr.Zero;
                    return false;
                }
                _nativeLeases++;
                engine = _engine;
                return true;
            }
        }

        private void UnpinEngine()
        {
            lock (_lifecycleLock)
            {
                if (_nativeLeases > 0 && --_nativeLeases == 0)
                {
                    Monitor.PulseAll(_lifecycleLock);
                }
            }
        }
    }
}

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
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Fujify.Services.Camera.Fotufilm;
using Fujify.Services.PhotoEditor;

namespace Fujify.Services.Camera
{
    public sealed record CameraBurstGradedFrame(int Index, string Path, int Width, int Height);

    public sealed record CameraBurstGradingResult(
        bool Success,
        string GroupId,
        IReadOnlyList<CameraBurstGradedFrame> Frames,
        string? MainPath,
        string? ErrorMessage = null);

    /// <summary>
    /// Grades a captured YUV/P010/BGRA burst into one staged JPEG per frame. The
    /// recipe is cloned once at entry and the composite cube is baked once, so a
    /// mid-burst recipe change cannot affect queued frames. Conversion is selected
    /// by each frame's <see cref="CameraBurstFrame.SourceFormat"/>: BGRA frames go
    /// through the passthrough copy, YUV/P010 frames through the matrix converter.
    /// Frames are converted and graded sequentially: the processor owns at most one
    /// converted BGRA frame at a time and never materializes RGB for the whole
    /// burst. The caller owns the source plane buffers and drops the frame list
    /// after this returns. Gallery registration is intentionally left to the
    /// capture caller.
    /// </summary>
    public sealed class CameraBurstProcessor
    {
        private readonly RealTimeFilmPreviewRenderer _renderer;
        private readonly FotufilmCaptureRenderer _fotufilmCapture = new();
        private int _inFlight;
        private int _peakInFlight;

        public CameraBurstProcessor(OfficialLutService? lutService = null)
        {
            // Dedicated renderer: the viewfinder's renderer can be re-baked by the
            // UI while a burst is queued, which would break the frozen snapshot.
            _renderer = new RealTimeFilmPreviewRenderer(lutService);
        }

        internal int PeakInFlightFrames => Volatile.Read(ref _peakInFlight);

        public async Task<CameraBurstGradingResult> ProcessAsync(
            RawEditParameters recipe,
            IReadOnlyList<CameraBurstFrame> frames,
            string groupId,
            string outputDirectory,
            int jpegQuality = 95,
            bool exportUltraHdr = false,
            string? aspectRatio = null,
            Action<CameraBurstGradedFrame>? frameGraded = null,
            FotufilmPreviewLut? cachedPreviewLut = null,
            CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(recipe);
            ArgumentNullException.ThrowIfNull(frames);
            ArgumentNullException.ThrowIfNull(groupId);
            ArgumentNullException.ThrowIfNull(outputDirectory);

            var snapshot = recipe.Clone();
            var graded = new List<CameraBurstGradedFrame>(frames.Count);
            Volatile.Write(ref _peakInFlight, 0);

            try
            {
                Directory.CreateDirectory(outputDirectory);

                // The Fotufilm look is resolved once for the whole group: every frame is
                // sampled from this one cube, and a mid-burst compose cannot change it.
                // When the engine is Fotufilm but no cube can be produced (native absent,
                // compose failure), the group falls back to the Fujifier capture path.
                FotufilmPreviewLut? fotufilmLut = null;
                bool useFotufilm = snapshot.RenderingEngine == RenderingEngine.Fotufilm &&
                    FotufilmCaptureRenderer.TryResolveLut(
                        snapshot.RenderingEngine, snapshot.FotufilmStock, snapshot.FotufilmDocument,
                        FotufilmCaptureRenderer.DefaultExpandDisplayLinearToSceneLinear,
                        cachedPreviewLut, FotufilmCaptureRenderer.ComposeViaService, out fotufilmLut);
                if (!useFotufilm)
                {
                    _renderer.RebuildCompositeLut(snapshot);
                }

                string safeGroup = SanitizeGroupId(groupId);
                for (int i = 0; i < frames.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var frame = frames[i];
                    string path = Path.Combine(outputDirectory, $"FUJI_{safeGroup}_{i + 1:D3}.jpg");

                    int current = Interlocked.Increment(ref _inFlight);
                    NoteInFlightPeak(current);

                    byte[]? bgra = null;
                    try
                    {
                        bgra = ArrayPool<byte>.Shared.Rent(frame.Width * frame.Height * 4);
                        if (frame.SourceFormat == CameraBurstSourceFormat.Bgra8888)
                        {
                            CameraBurstYuvConverter.CopyBgraPassthrough(frame, bgra);
                        }
                        else
                        {
                            CameraBurstYuvConverter.ConvertToBgra(frame, bgra);
                        }
                        if (useFotufilm)
                        {
                            await _fotufilmCapture.ApplyLutToBgraJpegFileAsync(
                                bgra, frame.Width, frame.Height, path, fotufilmLut!,
                                jpegQuality, exportUltraHdr, aspectRatio, ct).ConfigureAwait(false);
                        }
                        else
                        {
                            await _renderer.ApplyPreparedRecipeToBgraJpegFileAsync(
                                bgra, frame.Width, frame.Height, path, snapshot,
                                jpegQuality, exportUltraHdr, aspectRatio, ct).ConfigureAwait(false);
                        }
                    }
                    finally
                    {
                        if (bgra != null) ArrayPool<byte>.Shared.Return(bgra);
                        Interlocked.Decrement(ref _inFlight);
                    }

                    var (outW, outH) = CameraAspectRatio.ComputeCropSize(frame.Width, frame.Height, aspectRatio);
                    var frameResult = new CameraBurstGradedFrame(i, path, outW, outH);
                    graded.Add(frameResult);
                    frameGraded?.Invoke(frameResult);
                }

                return new CameraBurstGradingResult(
                    true, groupId, graded, graded.Count > 0 ? graded[0].Path : null);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[CameraBurstProcessor] {ex.Message}");
                return new CameraBurstGradingResult(
                    false, groupId, graded, graded.Count > 0 ? graded[0].Path : null, ex.Message);
            }
        }

        private void NoteInFlightPeak(int current)
        {
            while (true)
            {
                int peak = Volatile.Read(ref _peakInFlight);
                if (current <= peak) return;
                if (Interlocked.CompareExchange(ref _peakInFlight, current, peak) == peak) return;
            }
        }

        private static string SanitizeGroupId(string groupId)
        {
            var chars = new char[groupId.Length];
            for (int i = 0; i < groupId.Length; i++)
            {
                char c = groupId[i];
                chars[i] = char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_';
            }
            string sanitized = new string(chars).Trim('_');
            return sanitized.Length == 0 ? "burst" : sanitized;
        }
    }
}
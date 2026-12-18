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
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Avalonia.Threading;
using Fujify.Common;
using Fujify.Services;
using Fujify.Services.PhotoEditor;

namespace Fujify.Diagnostics
{
    /// <summary>
    /// Stage 1 read-only diagnostics for the live photo-editor viewport.
    ///
    /// The whole subsystem is off unless <see cref="SwitchVariable"/>
    /// (<c>FUJIFY_VIEWPORT_DIAG</c>) names a log directory or a
    /// <c>.jsonl</c> file. Every hook in the product checks the static
    /// <see cref="Enabled"/> flag before allocating, starting a timer or
    /// touching the dispatcher: with the switch off the hooks are a single
    /// static read and rendering is unchanged.
    ///
    /// Output is newline-delimited JSON (one event per line, UTF-8, appended
    /// to the log file). Every line starts with:
    ///   {"run":"&lt;utc&gt;-p&lt;pid&gt;","seq":N,"t":ms,"tid":managed-thread-id,"ev":"name",...}
    /// <c>t</c> is milliseconds on the monotonic <see cref="Stopwatch"/>
    /// timestamp counter since this process started diagnostics (see
    /// <c>stopwatch_freq</c> in <c>diag_start</c>). <c>seq</c> is unique per
    /// run, and <c>run</c> separates runs appended to the same file.
    ///
    /// Nothing in this file changes render decisions, dispatcher priorities,
    /// view state or the C ABI. See Fujify/Diagnostics/README.md for the full
    /// event schema, launch recipe, control-file markers and limitations.
    /// </summary>
    internal static partial class ViewportDiagnostics
    {
        internal const string SwitchVariable = "FUJIFY_VIEWPORT_DIAG";
        internal const string MarkersVariable = "FUJIFY_VIEWPORT_DIAG_MARKERS";
        internal const string FpsOverlayVariable = "FUJIFY_VIEWPORT_DIAG_FPS";
        internal const string OpenEditorVariable = "FUJIFY_VIEWPORT_DIAG_OPEN_EDITOR";
        internal const string LogFileName = "viewport-diag.jsonl";
        internal const string ControlFileName = "viewport-diag-control.txt";

        /// <summary>True when <see cref="SwitchVariable"/> enabled the
        /// diagnostics. Resolved once, in the static constructor.</summary>
        internal static bool Enabled { get; }

        /// <summary>True when the optional RendererDiagnostics FPS overlay
        /// was requested (<c>FUJIFY_VIEWPORT_DIAG_FPS=1</c>).</summary>
        internal static bool FpsOverlayRequested { get; }

        /// <summary>True when the diag-only auto-open-editor convenience was
        /// requested (<c>FUJIFY_VIEWPORT_DIAG_OPEN_EDITOR=1</c>). It only
        /// opens the startup files in the editor; it does not touch
        /// rendering.</summary>
        internal static bool OpenEditorRequested { get; }

        internal static string? LogPath { get; private set; }
        internal static string? ControlPath { get; private set; }
        internal static string RunId { get; private set; } = "unknown";

        /// <summary>Optional callback installed by App to close the main
        /// window when the control file says <c>exit</c>.</summary>
        internal static Action? ExitHandler { get; set; }

        /// <summary>Installed by PhotoEditorView while attached; dumps the
        /// current UI geometry for the control-file <c>dump_ui</c> command.</summary>
        internal static Action<string>? UiDumpHandler { get; set; }

        private static readonly long OriginTicks = Stopwatch.GetTimestamp();
        private static readonly double TicksToMs = 1000.0 / Stopwatch.Frequency;

        // ---- writer state -------------------------------------------------
        private static BlockingCollection<DiagLine>? _queue;
        private static StreamWriter? _writer;
        private static Thread? _writerThread;
        private static Thread? _markerThread;
        private static readonly ManualResetEventSlim FlushDone = new(false);
        private static readonly ManualResetEventSlim MarkerStop = new(false);
        private static long _seq;
        private static long _writtenSeq;
        private static long _flushedSeq;
        private static int _initialized;
        private static int _headerLogged;
        private static int _shutdown;
        private static AppSettings? _headerSettings;
        private static string? _writerFailure;
        private static int _markerLinesSeen;

        // ---- counters (used by scenario/gesture aggregation) --------------
        private static long _renderRequestCount;
        private static long _frameReadyCount;
        private static long _applyEnqueuedCount;
        private static long _applyAcceptedCount;
        private static long _applyDroppedCount;
        private static long _pointerMoveCount;
        private static long _editParamCount;
        private static long _rafTickCount;
        private static long _layoutPassCount;
        private static long _uiGapCount;
        private static long _uiSlowCount;

        private static long _lastRenderRequestTicks;
        private static long _lastFrameReadyTicks;
        private static long _lastApplyEndTicks;
        private static long _lastPointerMoveTicks;
        private static long _lastApplyGen;
        private static string _lastApplyPath = string.Empty;
        private static string _lastApplyRole = string.Empty;
        private static ViewTag? _lastAppliedTag;
        private static readonly List<long> _appliedGensSinceTick = new();
        private static long _lastTickApplyAccepted;
        private static long _rafTickSeq;
        private static int _lastLayoutPassCounter = -1;
        private static long _lastLayoutPassTicks;
        private static long _allocatedBytesBase;
        private static GcSnapshot _lastGcSample;
        // Last target that the user's pointer/edit set. target_t is the
        // monotonic timestamp of the pointer move or edit that produced it.
        private static long _targetTicks = OriginTicks;
        private static string _targetSource = "startup";
        private static string? _targetDetail;
        // Last stage matrix / target view reported by the view's ApplyMatrix
        // and NotifyViewportRoi; logged with applies so the frame can be
        // related to what was actually on screen.
        private static double _stageScale = 1.0;
        private static double _stagePanX;
        private static double _stagePanY;
        private static double _stageZoom = 1.0;
        private static bool _stageIsFit = true;
        private static int _stageRoiX;
        private static int _stageRoiY;
        private static int _stageRoiW;
        private static int _stageRoiH;
        private static long _stageGen;

        // ---- scenario / gesture intervals ---------------------------------
        private sealed class IntervalState
        {
            public string Name = string.Empty;
            public string Kind = string.Empty;
            public long StartTicks;
            public double StartMs;
            public GcSnapshot Gc;
            public DiagCounters Counters;
            public int PointerId;
        }

        private static readonly object IntervalLock = new();
        private static readonly Dictionary<string, IntervalState> ActiveScenarios = new(StringComparer.Ordinal);
        private static IntervalState? _activeGesture;

        internal readonly record struct GcSnapshot(
            long Gen0, long Gen1, long Gen2, double PauseMs, long AllocBytes);

        internal readonly record struct DiagCounters(
            long RenderRequests,
            long FrameReady,
            long ApplyEnqueued,
            long FramesApplied,
            long FramesDropped,
            long PointerMoves,
            long EditParams,
            long RafTicks,
            long LayoutPasses,
            long UiGaps,
            long UiSlow);

        internal static long TargetTicks => Interlocked.Read(ref _targetTicks);

        internal static double TargetMs => (Interlocked.Read(ref _targetTicks) - OriginTicks) * TicksToMs;

        /// <summary>Record the pointer move or edit that set the current
        /// target view. When called from inside a pointer-move dispatch (pan,
        /// slider drag) the pointer-move start timestamp is used, so a frame
        /// applied later can be aged against the gesture that asked for it.</summary>
        internal static void NoteTargetChanged(long ticks, string source, string? detail = null)
        {
            if (!Enabled || _shutdown != 0) return;
            PointerMoveScope? scope = _moveScope;
            long resolved = ticks > 0 ? ticks : scope != null ? scope.StartTicks : Stopwatch.GetTimestamp();
            if (resolved < OriginTicks) resolved = OriginTicks;
            Interlocked.Exchange(ref _targetTicks, resolved);
            Volatile.Write(ref _targetSource, source);
            _targetDetail = detail;
            LogTargetChange(resolved, source, detail);
        }

        private static void LogTargetChange(long targetTicks, string source, string? detail)
        {
            double targetT = (targetTicks - OriginTicks) * TicksToMs;
            var line = NewLine("target_change");
            line.Num("target_t", targetT)
                .Num("target_age_ms", NowMs() - targetT)
                .Str("source", source)
                .Str("detail", detail)
                .Int("gen", Interlocked.Read(ref _stageGen))
                .Bool("is_fit", _stageIsFit)
                .Num("zoom", _stageZoom)
                .Int("roi_x", _stageRoiX)
                .Int("roi_y", _stageRoiY)
                .Int("roi_w", _stageRoiW)
                .Int("roi_h", _stageRoiH)
                .Num("stage_scale", _stageScale)
                .Num("stage_pan_x", _stagePanX)
                .Num("stage_pan_y", _stagePanY);
            Emit(line);
        }

        /// <summary>Report the stage matrix and current target view (called
        /// from PhotoEditorView.ApplyMatrix / NotifyViewportRoi on the UI
        /// thread). Logged with applies that follow.</summary>
        internal static void UpdateStageView(
            double scale, double panX, double panY, double zoom, bool isFit,
            int roiX, int roiY, int roiW, int roiH, long generation)
        {
            if (!Enabled) return;
            _stageScale = scale;
            _stagePanX = panX;
            _stagePanY = panY;
            _stageZoom = zoom;
            _stageIsFit = isFit;
            _stageRoiX = roiX;
            _stageRoiY = roiY;
            _stageRoiW = roiW;
            _stageRoiH = roiH;
            _stageGen = generation;
        }

        static ViewportDiagnostics()
        {
            try
            {
                // Normalize (trim, strip shell quotes) before deciding truthiness,
                // so a quoted "off"/"false"/"0" is still off.
                string raw = NormalizeEnvValue(Environment.GetEnvironmentVariable(SwitchVariable));
                if (IsTruthy(raw))
                {
                    LogPath = ResolveLogPath(raw);
                    ControlPath = ResolveControlPath(LogPath);
                    Enabled = LogPath != null;
                }

                FpsOverlayRequested = IsTruthy(Environment.GetEnvironmentVariable(FpsOverlayVariable));
                OpenEditorRequested = IsTruthy(Environment.GetEnvironmentVariable(OpenEditorVariable));
            }
            catch
            {
                Enabled = false;
                LogPath = null;
                ControlPath = null;
                return;
            }

            if (!Enabled) return;
            string? forcedMarkers = Environment.GetEnvironmentVariable(MarkersVariable);
            if (forcedMarkers != null)
            {
                string trimmed = NormalizeEnvValue(forcedMarkers);
                if (IsFalsy(trimmed) || trimmed.Length == 0)
                {
                    ControlPath = null;
                }
                else
                {
                    try
                    {
                        // Always hand the watcher an absolute path so a relative
                        // override resolves against the process working directory
                        // once, not per refresh.
                        ControlPath = Path.GetFullPath(trimmed);
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[ViewportDiagnostics] invalid {MarkersVariable}='{forcedMarkers}': {ex.Message}");
                        ControlPath = null;
                    }
                }
            }
        }

        /// <summary>Resolved only after <see cref="Enabled"/> is true.</summary>
        private static string? ResolveLogPath(string value)
        {
            string directory;
            if (IsTruthyOnly(value) || IsFalsy(value))
            {
                directory = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Fujifier", "viewport-diag");
                return Path.Combine(directory, LogFileName);
            }

            if (value.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase) ||
                value.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
                value.EndsWith(".log", StringComparison.OrdinalIgnoreCase) ||
                value.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
            {
                return Path.GetFullPath(value);
            }

            return Path.Combine(Path.GetFullPath(value), LogFileName);
        }

        private static string? ResolveControlPath(string? logPath)
        {
            if (logPath == null) return null;
            if (logPath.EndsWith(LogFileName, StringComparison.OrdinalIgnoreCase))
            {
                return Path.Combine(Path.GetDirectoryName(logPath) ?? ".", ControlFileName);
            }
            return Path.ChangeExtension(logPath, ".control.txt");
        }

        private static string NormalizeEnvValue(string? value) =>
            (value ?? string.Empty).Trim().Trim('"');

        private static bool IsTruthy(string? value)
        {
            string v = NormalizeEnvValue(value);
            if (v.Length == 0) return false;
            return !IsFalsy(v);
        }

        private static bool IsTruthyOnly(string value) =>
            value.Equals("1", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("true", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("on", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("yes", StringComparison.OrdinalIgnoreCase);

        private static bool IsFalsy(string value) =>
            value.Length == 0 ||
            value.Equals("0", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("false", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("off", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("no", StringComparison.OrdinalIgnoreCase);

        // ---- clock ---------------------------------------------------------

        /// <summary>Monotonic milliseconds since diagnostics started.
        /// Backed by <see cref="Stopwatch.GetTimestamp"/>.</summary>
        internal static double NowMs() => (Stopwatch.GetTimestamp() - OriginTicks) * TicksToMs;

        /// <summary>Monotonic duration in milliseconds between two
        /// <see cref="Stopwatch.GetTimestamp"/> readings.</summary>
        internal static double ElapsedMs(long startTicks) =>
            (Stopwatch.GetTimestamp() - startTicks) * TicksToMs;

        /// <summary>Monotonic duration between two explicit timestamps.</summary>
        internal static double DurationMs(long startTicks, long endTicks) =>
            (endTicks - startTicks) * TicksToMs;

        internal static GcSnapshot CaptureGc() => new(
            GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2),
            GC.GetTotalPauseDuration().TotalMilliseconds,
            GC.GetTotalAllocatedBytes(precise: false));

        internal static DiagCounters CaptureCounters() => new(
            Interlocked.Read(ref _renderRequestCount),
            Interlocked.Read(ref _frameReadyCount),
            Interlocked.Read(ref _applyEnqueuedCount),
            Interlocked.Read(ref _applyAcceptedCount),
            Interlocked.Read(ref _applyDroppedCount),
            Interlocked.Read(ref _pointerMoveCount),
            Interlocked.Read(ref _editParamCount),
            Interlocked.Read(ref _rafTickCount),
            Interlocked.Read(ref _layoutPassCount),
            Interlocked.Read(ref _uiGapCount),
            Interlocked.Read(ref _uiSlowCount));

        // ---- lifecycle -----------------------------------------------------

        /// <summary>Called once from App startup. Writes the <c>diag_start</c>
        /// header, opens the log/control files and starts the writer and
        /// control-file watcher threads. No-op when the switch is off.</summary>
        internal static void Initialize(AppSettings? settings)
        {
            if (!Enabled) return;
            _headerSettings = settings;
            EnsureStarted();
            EnsureHeader();
        }

        private static void EnsureStarted()
        {
            if (!Enabled) return;
            if (Interlocked.Exchange(ref _initialized, 1) != 0) return;
            RunId = string.Create(CultureInfo.InvariantCulture,
                $"{DateTime.UtcNow:yyyyMMdd'T'HHmmssfff}Z-p{Environment.ProcessId}");
            try
            {
                if (LogPath != null)
                {
                    string? dir = Path.GetDirectoryName(LogPath);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    var stream = new FileStream(
                        LogPath, FileMode.Append, FileAccess.Write,
                        FileShare.ReadWrite | FileShare.Delete, 64 * 1024, useAsync: false);
                    _writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
                    {
                        AutoFlush = false
                    };
                    _queue = new BlockingCollection<DiagLine>(new ConcurrentQueue<DiagLine>());
                    _writerThread = new Thread(WriterLoop)
                    {
                        IsBackground = true,
                        Name = "Fujify.ViewportDiagWriter"
                    };
                    _writerThread.Start();
                }
            }
            catch (Exception ex)
            {
                _writerFailure = ex.Message;
                _writer = null;
                _queue = null;
                Debug.WriteLine($"[ViewportDiagnostics] could not open '{LogPath}': {ex.Message}");
            }

            if (ControlPath != null)
            {
                try
                {
                    string? controlDir = Path.GetDirectoryName(ControlPath);
                    if (!string.IsNullOrEmpty(controlDir)) Directory.CreateDirectory(controlDir);
                    if (!File.Exists(ControlPath))
                    {
                        using (File.Create(ControlPath)) { }
                    }
                    MarkerStop.Reset();
                    _markerThread = new Thread(MarkerLoop)
                    {
                        IsBackground = true,
                        Name = "Fujify.ViewportDiagMarkers"
                    };
                    _markerThread.Start();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[ViewportDiagnostics] control file unavailable: {ex.Message}");
                }
            }

            AppDomain.CurrentDomain.ProcessExit += static (_, _) => Shutdown("process_exit");
        }

        private static void EnsureHeader()
        {
            if (!Enabled) return;
            if (Interlocked.Exchange(ref _headerLogged, 1) != 0) return;
            LogDiagStart(_headerSettings);
        }

        /// <summary>Flush pending lines and stop the diagnostic threads.
        /// Safe to call more than once; App calls it on window close and the
        /// process-exit hook calls it as a fallback.</summary>
        internal static void Shutdown(string reason)
        {
            if (!Enabled) return;
            EnsureStarted();
            if (Interlocked.Exchange(ref _shutdown, 1) != 0) return;

            try
            {
                EndOpenIntervalsForShutdown();
                var line = NewLine("diag_stop");
                line.Str("reason", reason);
                WriteGcFields(line, "gc_");
                WriteCounterFields(line);
                Enqueue(line);
            }
            catch
            {
            }

            try { MarkerStop.Set(); } catch { }
            try { _queue?.CompleteAdding(); } catch { }
            try { _writerThread?.Join(1000); } catch { }
            try
            {
                if (_writer != null)
                {
                    _writer.Flush();
                    _writer.Dispose();
                }
            }
            catch
            {
            }
            _writer = null;
        }

        private static void EndOpenIntervalsForShutdown()
        {
            lock (IntervalLock)
            {
                if (_activeGesture != null)
                {
                    EndGestureLocked("shutdown", auto: true);
                }
                if (ActiveScenarios.Count > 0)
                {
                    var names = new List<string>(ActiveScenarios.Keys);
                    foreach (string name in names)
                    {
                        EndScenarioLocked(name, auto: true);
                    }
                }
            }
        }

        // ---- writer --------------------------------------------------------

        private static void WriterLoop()
        {
            BlockingCollection<DiagLine>? queue = _queue;
            StreamWriter? writer = _writer;
            if (queue == null || writer == null) return;
            try
            {
                while (true)
                {
                    if (queue.TryTake(out DiagLine? line, 20))
                    {
                        try
                        {
                            writer.WriteLine(line.Finish());
                            Interlocked.Increment(ref _writtenSeq);
                        }
                        catch (Exception ex)
                        {
                            _writerFailure = ex.Message;
                        }
                        continue;
                    }
                    FlushWriter(writer);
                    if (queue.IsCompleted) break;
                }
                // CompleteAdding was called: drain the rest.
                while (queue.TryTake(out DiagLine? rest))
                {
                    try
                    {
                        writer.WriteLine(rest.Finish());
                        Interlocked.Increment(ref _writtenSeq);
                    }
                    catch
                    {
                    }
                }
                FlushWriter(writer);
            }
            catch (Exception ex)
            {
                _writerFailure = ex.Message;
            }
        }

        private static void FlushWriter(StreamWriter writer)
        {
            try
            {
                writer.Flush();
            }
            catch (Exception ex)
            {
                _writerFailure = ex.Message;
            }
            Interlocked.Exchange(ref _flushedSeq, Interlocked.Read(ref _writtenSeq));
            try { FlushDone.Set(); } catch { }
        }

        /// <summary>Best-effort flush used by the control-file <c>flush</c>
        /// command and before reading the log from another process.</summary>
        internal static void FlushNow(int timeoutMs = 750)
        {
            if (!Enabled || _shutdown != 0 || _queue == null || _writer == null) return;
            long target = Interlocked.Read(ref _writtenSeq);
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                FlushDone.Wait(10);
                FlushDone.Reset();
                if (Interlocked.Read(ref _flushedSeq) >= target && _queue.Count == 0) break;
            }
        }

        private static void Enqueue(DiagLine line)
        {
            BlockingCollection<DiagLine>? queue = _queue;
            if (queue == null) return;
            try
            {
                queue.Add(line);
            }
            catch (InvalidOperationException)
            {
            }
        }

        // ---- JSON line -----------------------------------------------------

        internal sealed class DiagLine
        {
            private readonly StringBuilder _sb;
            internal long Seq { get; }
            internal double T { get; }

            internal DiagLine(string ev, long seq, double tMs, int tid, string run)
            {
                Seq = seq;
                T = tMs;
                _sb = new StringBuilder(256);
                _sb.Append("{\"run\":\"");
                AppendEscaped(run);
                _sb.Append("\",\"seq\":").Append(seq)
                    .Append(",\"t\":").Append(Fmt(tMs))
                    .Append(",\"utc\":\"").Append(DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture))
                    .Append('"')
                    .Append(",\"tid\":").Append(tid)
                    .Append(",\"ev\":\"").Append(ev).Append('"');
            }

            internal DiagLine Str(string name, string? value)
            {
                _sb.Append(",\"").Append(name).Append("\":");
                if (value == null)
                {
                    _sb.Append("null");
                }
                else
                {
                    _sb.Append('"');
                    AppendEscaped(value);
                    _sb.Append('"');
                }
                return this;
            }

            internal DiagLine Int(string name, long value)
            {
                _sb.Append(",\"").Append(name).Append("\":").Append(value);
                return this;
            }

            internal DiagLine Num(string name, double value, int decimals = 3)
            {
                _sb.Append(",\"").Append(name).Append("\":");
                if (double.IsFinite(value))
                {
                    _sb.Append(value.ToString(decimals <= 0 ? "0" : "0." + new string('#', decimals), CultureInfo.InvariantCulture));
                }
                else
                {
                    _sb.Append("null");
                }
                return this;
            }

            internal DiagLine Num(string name, double? value, int decimals = 3)
            {
                if (value.HasValue) return Num(name, value.Value, decimals);
                _sb.Append(",\"").Append(name).Append("\":null");
                return this;
            }

            internal DiagLine Bool(string name, bool value)
            {
                _sb.Append(",\"").Append(name).Append("\":").Append(value ? "true" : "false");
                return this;
            }

            internal string Finish() => _sb.Append('}').ToString();

            private static string Fmt(double value) =>
                double.IsFinite(value) ? value.ToString("0.###", CultureInfo.InvariantCulture) : "null";

            private void AppendEscaped(string value)
            {
                for (int i = 0; i < value.Length; i++)
                {
                    char c = value[i];
                    switch (c)
                    {
                        case '"': _sb.Append("\\\""); break;
                        case '\\': _sb.Append("\\\\"); break;
                        case '\n': _sb.Append("\\n"); break;
                        case '\r': _sb.Append("\\r"); break;
                        case '\t': _sb.Append("\\t"); break;
                        case '\b': _sb.Append("\\b"); break;
                        case '\f': _sb.Append("\\f"); break;
                        default:
                            if (c < 0x20)
                            {
                                _sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                            }
                            else
                            {
                                _sb.Append(c);
                            }
                            break;
                    }
                }
            }
        }

        private static DiagLine NewLine(string ev)
        {
            EnsureStarted();
            EnsureHeader();
            return new DiagLine(
                ev, Interlocked.Increment(ref _seq), NowMs(),
                Environment.CurrentManagedThreadId, RunId);
        }

        /// <summary>Single funnel for events created by helper methods. A
        /// closed queue simply rejects the add; the per-helper
        /// <c>_shutdown</c> checks keep late timer callbacks from formatting
        /// events at all.</summary>
        private static void Emit(DiagLine line)
        {
            if (_writerFailure != null) return;
            Enqueue(line);
        }

        // ---- marker / control file ----------------------------------------

        private static void MarkerLoop()
        {
            string? path = ControlPath;
            if (path == null) return;
            while (!MarkerStop.Wait(20))
            {
                try
                {
                    if (!File.Exists(path)) continue;
                    string text;
                    using (var stream = new FileStream(
                               path, FileMode.Open, FileAccess.Read,
                               FileShare.ReadWrite | FileShare.Delete, 4096, useAsync: false))
                    using (var reader = new StreamReader(stream, Encoding.UTF8))
                    {
                        text = reader.ReadToEnd();
                    }

                    // Only newline-terminated lines are commands, so a
                    // half-written line is never executed.
                    int lastNewline = text.LastIndexOf('\n');
                    if (lastNewline < 0) continue;
                    string complete = text.Substring(0, lastNewline + 1);
                    string[] lines = complete.Split('\n');
                    int count = lines.Length - 1;
                    if (count < _markerLinesSeen) _markerLinesSeen = 0;
                    for (int i = _markerLinesSeen; i < count; i++)
                    {
                        string command = lines[i].Trim().TrimEnd('\r');
                        if (command.Length > 0) HandleMarkerCommand(command);
                    }
                    _markerLinesSeen = count;
                }
                catch
                {
                    // The control file is a convenience; a transient IO error
                    // must never disturb the UI thread or the editor.
                }
            }
        }

        private static void HandleMarkerCommand(string command)
        {
            string verb = command;
            string argument = string.Empty;
            int split = command.IndexOfAny(new[] { ' ', '\t' });
            if (split > 0)
            {
                verb = command.Substring(0, split);
                argument = command.Substring(split + 1).Trim();
            }

            switch (verb.ToLowerInvariant())
            {
                case "scenario_start":
                case "start":
                case "begin":
                    if (argument.Length == 0) MarkerWarn("scenario_start_without_name", command);
                    else BeginScenario(argument);
                    break;
                case "scenario_end":
                case "end":
                    if (argument.Length == 0) MarkerWarn("scenario_end_without_name", command);
                    else EndScenario(argument);
                    break;
                case "mark":
                case "marker":
                    if (argument.Length == 0) MarkerWarn("mark_without_name", command);
                    else Marker(argument);
                    break;
                case "dump_ui":
                case "dumpui":
                    RequestUiDump(argument.Length > 0 ? argument : "control");
                    break;
                case "flush":
                    Marker(argument.Length > 0 ? argument : "flush");
                    FlushNow(900);
                    break;
                case "exit":
                case "quit":
                    Marker("control_exit");
                    FlushNow(400);
                    RequestExit();
                    break;
                default:
                    MarkerWarn("unknown_control_command", command);
                    break;
            }
        }

        internal static void Marker(string name)
        {
            if (!Enabled || _shutdown != 0) return;
            var line = NewLine("marker");
            line.Str("name", name);
            line.Num("now_ms", NowMs());
            Emit(line);
        }

        internal static void MarkerWarn(string reason, string? detail = null)
        {
            if (!Enabled || _shutdown != 0) return;
            var line = NewLine("diag_warn");
            line.Str("reason", reason);
            if (detail != null) line.Str("detail", detail);
            Emit(line);
        }

        private static void RequestUiDump(string reason)
        {
            Action<string>? handler = UiDumpHandler;
            if (handler == null)
            {
                MarkerWarn("ui_dump_unavailable", reason);
                return;
            }
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    handler(reason);
                }
                catch (Exception ex)
                {
                    MarkerWarn("ui_dump_failed", ex.Message);
                }
            }, DispatcherPriority.Input);
        }

        private static void RequestExit()
        {
            Action? handler = ExitHandler;
            if (handler == null)
            {
                MarkerWarn("exit_unavailable", "no exit handler installed");
                return;
            }
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    handler();
                }
                catch (Exception ex)
                {
                    MarkerWarn("exit_failed", ex.Message);
                }
            });
        }

        // ---- scenarios & gestures -----------------------------------------

        internal static void BeginScenario(string name)
        {
            if (!Enabled) return;
            EnsureStarted();
            lock (IntervalLock)
            {
                if (ActiveScenarios.TryGetValue(name, out IntervalState? existing))
                {
                    EndScenarioLocked(name, auto: true);
                }
                var state = new IntervalState
                {
                    Name = name,
                    Kind = "scenario",
                    StartTicks = Stopwatch.GetTimestamp(),
                    StartMs = NowMs(),
                    Gc = CaptureGc(),
                    Counters = CaptureCounters()
                };
                ActiveScenarios[name] = state;
                var line = NewLine("scenario_start");
                line.Str("name", name)
                    .Num("now_ms", state.StartMs);
                WriteGcFields(line, "gc_");
                WriteGcFields(line, "start_gc_");
                WriteCounterFields(line, "start_");
                Emit(line);
            }
        }

        internal static void EndScenario(string name)
        {
            if (!Enabled) return;
            EnsureStarted();
            lock (IntervalLock)
            {
                if (!ActiveScenarios.ContainsKey(name))
                {
                    MarkerWarn("scenario_end_unknown", name);
                    return;
                }
                EndScenarioLocked(name, auto: false);
            }
        }

        private static void EndScenarioLocked(string name, bool auto)
        {
            if (!ActiveScenarios.TryGetValue(name, out IntervalState? state)) return;
            ActiveScenarios.Remove(name);
            EmitIntervalEnd("scenario_end", state, auto ? "auto" : null);
        }

        private static void EmitIntervalEnd(string ev, IntervalState state, string? autoReason)
        {
            long endTicks = Stopwatch.GetTimestamp();
            double endMs = NowMs();
            GcSnapshot endGc = CaptureGc();
            DiagCounters endCounters = CaptureCounters();
            var line = NewLine(ev);
            line.Str("name", state.Name)
                .Num("duration_ms", DurationMs(state.StartTicks, endTicks))
                .Num("start_ms", state.StartMs)
                .Num("end_ms", endMs)
                .Num("d_gc0", endGc.Gen0 - state.Gc.Gen0)
                .Num("d_gc1", endGc.Gen1 - state.Gc.Gen1)
                .Num("d_gc2", endGc.Gen2 - state.Gc.Gen2)
                .Num("d_gc_pause_ms", endGc.PauseMs - state.Gc.PauseMs)
                .Num("d_alloc_bytes", endGc.AllocBytes - state.Gc.AllocBytes, 0)
                .Num("gc_pause_ms", endGc.PauseMs)
                .Num("alloc_bytes", endGc.AllocBytes, 0)
                .Int("d_render_requests", endCounters.RenderRequests - state.Counters.RenderRequests)
                .Int("d_frame_ready", endCounters.FrameReady - state.Counters.FrameReady)
                .Int("d_apply_enqueued", endCounters.ApplyEnqueued - state.Counters.ApplyEnqueued)
                .Int("d_frames_applied", endCounters.FramesApplied - state.Counters.FramesApplied)
                .Int("d_frames_dropped", endCounters.FramesDropped - state.Counters.FramesDropped)
                .Int("d_pointer_moves", endCounters.PointerMoves - state.Counters.PointerMoves)
                .Int("d_edit_params", endCounters.EditParams - state.Counters.EditParams)
                .Int("d_raf_ticks", endCounters.RafTicks - state.Counters.RafTicks)
                .Int("d_layout_passes", endCounters.LayoutPasses - state.Counters.LayoutPasses)
                .Int("d_ui_gaps", endCounters.UiGaps - state.Counters.UiGaps)
                .Int("d_ui_slow", endCounters.UiSlow - state.Counters.UiSlow);
            if (state.Kind == "gesture")
            {
                line.Str("kind", state.Kind);
            }
            if (autoReason != null) line.Str("auto_end", autoReason);
            Emit(line);
        }

        internal static void BeginGesture(string kind, string? target, int pointerId)
        {
            if (!Enabled) return;
            EnsureStarted();
            lock (IntervalLock)
            {
                if (_activeGesture != null) EndGestureLocked("new_gesture", auto: true);
                var state = new IntervalState
                {
                    Name = target is { Length: > 0 } ? $"{kind}:{target}" : kind,
                    Kind = kind,
                    PointerId = pointerId,
                    StartTicks = Stopwatch.GetTimestamp(),
                    StartMs = NowMs(),
                    Gc = CaptureGc(),
                    Counters = CaptureCounters()
                };
                _activeGesture = state;
                var line = NewLine("gesture_start");
                line.Str("kind", kind)
                    .Str("target", target)
                    .Int("pointer_id", pointerId)
                    .Num("now_ms", state.StartMs);
                WriteGcFields(line, "gc_");
                WriteCounterFields(line, "start_");
                Emit(line);
            }
        }

        internal static void EndGesture(string reason, int? pointerId = null)
        {
            if (!Enabled) return;
            lock (IntervalLock)
            {
                if (_activeGesture == null) return;
                if (pointerId.HasValue && _activeGesture.PointerId != pointerId.Value) return;
                EndGestureLocked(reason, auto: false);
            }
        }

        private static void EndGestureLocked(string reason, bool auto)
        {
            IntervalState? state = _activeGesture;
            if (state == null) return;
            _activeGesture = null;
            long endTicks = Stopwatch.GetTimestamp();
            double endMs = NowMs();
            GcSnapshot endGc = CaptureGc();
            DiagCounters endCounters = CaptureCounters();
            var line = NewLine("gesture_end");
            line.Str("kind", state.Kind)
                .Str("target", state.Name.Contains(':') ? state.Name.Substring(state.Name.IndexOf(':') + 1) : null)
                .Str("name", state.Name)
                .Str("reason", reason)
                .Num("duration_ms", DurationMs(state.StartTicks, endTicks))
                .Num("start_ms", state.StartMs)
                .Num("end_ms", endMs)
                .Num("d_gc0", endGc.Gen0 - state.Gc.Gen0)
                .Num("d_gc1", endGc.Gen1 - state.Gc.Gen1)
                .Num("d_gc2", endGc.Gen2 - state.Gc.Gen2)
                .Num("d_gc_pause_ms", endGc.PauseMs - state.Gc.PauseMs)
                .Num("d_alloc_bytes", endGc.AllocBytes - state.Gc.AllocBytes, 0)
                .Int("d_render_requests", endCounters.RenderRequests - state.Counters.RenderRequests)
                .Int("d_frame_ready", endCounters.FrameReady - state.Counters.FrameReady)
                .Int("d_apply_enqueued", endCounters.ApplyEnqueued - state.Counters.ApplyEnqueued)
                .Int("d_frames_applied", endCounters.FramesApplied - state.Counters.FramesApplied)
                .Int("d_frames_dropped", endCounters.FramesDropped - state.Counters.FramesDropped)
                .Int("d_pointer_moves", endCounters.PointerMoves - state.Counters.PointerMoves)
                .Int("d_edit_params", endCounters.EditParams - state.Counters.EditParams)
                .Int("d_raf_ticks", endCounters.RafTicks - state.Counters.RafTicks)
                .Int("d_layout_passes", endCounters.LayoutPasses - state.Counters.LayoutPasses)
                .Int("d_ui_gaps", endCounters.UiGaps - state.Counters.UiGaps)
                .Int("d_ui_slow", endCounters.UiSlow - state.Counters.UiSlow);
            if (auto) line.Str("auto_end", reason);
            Emit(line);
        }

        // ---- GC / counters field helpers ----------------------------------

        private static void WriteGcFields(DiagLine line, string prefix)
        {
            GcSnapshot gc = CaptureGc();
            line.Int(prefix + "gc0", gc.Gen0)
                .Int(prefix + "gc1", gc.Gen1)
                .Int(prefix + "gc2", gc.Gen2)
                .Num(prefix + "gc_pause_ms", gc.PauseMs)
                .Int(prefix + "alloc_bytes", gc.AllocBytes);
        }

        private static void WriteCounterFields(DiagLine line, string prefix = "")
        {
            DiagCounters c = CaptureCounters();
            line.Int(prefix + "render_requests", c.RenderRequests)
                .Int(prefix + "frame_ready", c.FrameReady)
                .Int(prefix + "frames_applied", c.FramesApplied)
                .Int(prefix + "frames_dropped", c.FramesDropped)
                .Int(prefix + "pointer_moves", c.PointerMoves)
                .Int(prefix + "edit_params", c.EditParams)
                .Int(prefix + "raf_ticks", c.RafTicks)
                .Int(prefix + "layout_passes", c.LayoutPasses)
                .Int(prefix + "ui_gaps", c.UiGaps)
                .Int(prefix + "ui_slow", c.UiSlow);
        }

        // ---- diag_start header --------------------------------------------

        private static void LogDiagStart(AppSettings? settings)
        {
            var line = NewLine("diag_start");
            line.Str("app_version", AppInfo.VersionString)
                .Str("build",
#if DEBUG
                    "Debug"
#else
                    "Release"
#endif
                )
                .Str("runtime", RuntimeInformation.FrameworkDescription)
                .Str("os", RuntimeInformation.OSDescription)
                .Str("os_arch", RuntimeInformation.OSArchitecture.ToString())
                .Str("process_arch", RuntimeInformation.ProcessArchitecture.ToString())
                .Str("machine", Environment.MachineName)
                .Str("user", Environment.UserName)
                .Int("processor_count", Environment.ProcessorCount)
                .Int("process_id", Environment.ProcessId)
                .Num("stopwatch_freq", Stopwatch.Frequency, 0)
                .Str("log_path", LogPath)
                .Str("control_path", ControlPath)
                .Bool("fps_overlay", FpsOverlayRequested)
                .Bool("open_editor", OpenEditorRequested)
                .Str("switch", SwitchVariable)
                .Str("command_line", string.Join(' ', Environment.GetCommandLineArgs()))
                .Num("working_set_mb", Process.GetCurrentProcess().WorkingSet64 / (1024.0 * 1024.0), 1);

            try
            {
                line.Str("editor_mode_setting", settings?.LastWorkspaceMode);
                string? hostEnv = Environment.GetEnvironmentVariable(ViewportHostOptions.EnvironmentVariable);
                line.Str("viewport_host_env", hostEnv ?? string.Empty);
                ViewportHostOptions options = ViewportHostOptions.Resolve(settings);
                line.Str("viewport_pref_requested", options.Preference.ToString())
                    .Bool("viewport_force_two_pass", options.ForceTwoPass)
                    .Bool("viewport_pref_from_env", options.FromEnvironment)
                    .Bool("viewport_pref_enabled", options.Enabled);
            }
            catch (Exception ex)
            {
                line.Str("viewport_pref_error", ex.Message);
            }

            GcSnapshot gc = CaptureGc();
            _lastGcSample = gc;
            _allocatedBytesBase = gc.AllocBytes;
            line.Int("gc0", gc.Gen0)
                .Int("gc1", gc.Gen1)
                .Int("gc2", gc.Gen2)
                .Num("gc_pause_ms", gc.PauseMs)
                .Int("alloc_bytes", gc.AllocBytes)
                .Num("origin_ms", 0);
            if (_writerFailure != null) line.Str("writer_error", _writerFailure);
            Emit(line);
        }

        // ---- periodic state: RAF ticks, GC samples, layout, UI heartbeat ---

        /// <summary>One TopLevel.RequestAnimationFrame callback, logged as a
        /// composition tick. This is an animation-clock callback, not a
        /// presentation callback: it marks which frames were applied before
        /// the tick so the lead can infer the earliest composition cycle that
        /// could include them. <c>applied_since_prev_tick</c> counts accepted
        /// frame apply ends since the previous tick; <c>applied_before_tick</c>
        /// is true when that count is non-zero.</summary>
        internal static void RafTick(long tickSeq, double intervalMs, double clockMs, int layoutPassCounter, double layoutLastMs)
        {
            if (!Enabled) return;
            EnsureStarted();
            double nowMs = NowMs();
            Interlocked.Exchange(ref _rafTickSeq, tickSeq);
            Interlocked.Increment(ref _rafTickCount);
            long accepted = Interlocked.Read(ref _applyAcceptedCount);
            long appliedSince = accepted - Interlocked.Read(ref _lastTickApplyAccepted);
            Interlocked.Exchange(ref _lastTickApplyAccepted, accepted);
            string appliedGens = JoinLongs(_appliedGensSinceTick);
            string appliedFrameIds = JoinLongs(_appliedFrameIdsSinceTick);
            _appliedGensSinceTick.Clear();
            _appliedFrameIdsSinceTick.Clear();
            ViewTag? onScreenTag = _lastAppliedTag;
            long onScreenFrameId = _lastAppliedFrameId;
            long lastApplyTicks = Interlocked.Read(ref _lastApplyEndTicks);
            double lastApplyMs = lastApplyTicks > 0 ? (lastApplyTicks - OriginTicks) * TicksToMs : -1;
            long lastGen = Interlocked.Read(ref _lastApplyGen);
            string lastPath = Volatile.Read(ref _lastApplyPath) ?? string.Empty;
            string lastRole = Volatile.Read(ref _lastApplyRole) ?? string.Empty;

            // RAF callbacks run at the start of Avalonia's render pass
            // (MediaContext.RenderCore -> clock.Pulse), not at presentation.
            // A frame applied before this callback is eligible for this
            // render pass; on_screen_frame_id is the last accepted apply
            // before the callback, i.e. the frame expected to be on screen.
            // The distinct frame ids applied before a tick are listed in
            // applied_frame_ids; tick rate is an upper bound on presented fps.
            var line = NewLine("raf_tick");
            line.Int("tick", tickSeq)
                .Bool("render_pass_start", true)
                .Bool("presentation_ack", false)
                .Num("interval_ms", intervalMs)
                .Num("dt_ms", intervalMs)
                .Num("clock_ms", clockMs)
                .Int("applied_since_prev_tick", appliedSince)
                .Bool("applied_before_tick", appliedSince > 0)
                .Str("applied_gens", appliedGens)
                .Str("applied_frame_ids", appliedFrameIds)
                .Int("applied_total", accepted)
                .Num("on_screen_frame_id", onScreenFrameId > 0 ? (double?)onScreenFrameId : null, 0)
                .Num("on_screen_gen", lastGen >= 0 ? (double?)lastGen : null, 0)
                .Str("on_screen_path", lastPath.Length > 0 ? lastPath : null)
                .Str("on_screen_role", lastRole.Length > 0 ? lastRole : null)
                .Str("on_screen_mode", onScreenTag?.Mode ?? (lastRole.Length > 0 ? lastRole : null))
                .Num("on_screen_t", lastApplyMs >= 0 ? (double?)lastApplyMs : null)
                .Num("on_screen_age_ms", lastApplyMs >= 0 ? (double?)(nowMs - lastApplyMs) : null)
                .Bool("on_screen_stale", _lastAppliedStale)
                .Bool("on_screen_tagged", onScreenTag != null)
                .Num("on_screen_req_seq", onScreenTag != null ? (double?)onScreenTag.ReqSeq : null, 0)
                .Num("on_screen_request_t", onScreenTag != null ? (double?)onScreenTag.RequestMs : null)
                .Num("on_screen_target_t", onScreenTag != null ? (double?)onScreenTag.TargetMs : (double?)TargetMs)
                .Num("on_screen_target_age_ms", onScreenTag != null ? (double?)(nowMs - onScreenTag.TargetMs) : (double?)(nowMs - TargetMs))
                .Num("on_screen_roi_x", onScreenTag != null ? (double?)onScreenTag.RoiX : null, 0)
                .Num("on_screen_roi_y", onScreenTag != null ? (double?)onScreenTag.RoiY : null, 0)
                .Num("on_screen_roi_w", onScreenTag != null ? (double?)onScreenTag.RoiW : null, 0)
                .Num("on_screen_roi_h", onScreenTag != null ? (double?)onScreenTag.RoiH : null, 0)
                .Num("on_screen_target_w", onScreenTag != null ? (double?)onScreenTag.TargetW : null, 0)
                .Num("on_screen_target_h", onScreenTag != null ? (double?)onScreenTag.TargetH : null, 0)
                .Num("on_screen_zoom", onScreenTag != null ? (double?)onScreenTag.Zoom : null)
                .Num("on_screen_center_x", onScreenTag != null ? (double?)onScreenTag.CenterX : null)
                .Num("on_screen_center_y", onScreenTag != null ? (double?)onScreenTag.CenterY : null)
                .Int("layout_pass_counter", layoutPassCounter)
                .Num("layout_last_ms", layoutLastMs);
            GcSnapshot gc = CaptureGc();
            line.Int("gc0", gc.Gen0).Int("gc1", gc.Gen1).Int("gc2", gc.Gen2)
                .Num("gc_pause_ms", gc.PauseMs)
                .Num("alloc_mb", (gc.AllocBytes - _allocatedBytesBase) / (1024.0 * 1024.0), 1);
            Emit(line);

            if (gc.Gen0 != _lastGcSample.Gen0 || gc.Gen1 != _lastGcSample.Gen1 ||
                gc.Gen2 != _lastGcSample.Gen2 || gc.AllocBytes - _lastGcSample.AllocBytes >= 1024 * 1024)
            {
                LogGcSample(gc, "raf");
            }
        }

        private static string JoinLongs(List<long> values)
        {
            if (values.Count == 0) return string.Empty;
            var builder = new StringBuilder(values.Count * 4);
            for (int i = 0; i < values.Count; i++)
            {
                if (i > 0) builder.Append(',');
                builder.Append(values[i].ToString(CultureInfo.InvariantCulture));
            }
            return builder.ToString();
        }

        internal static void LogGcSample(GcSnapshot gc, string reason)
        {
            if (!Enabled) return;
            GcSnapshot previous = _lastGcSample;
            _lastGcSample = gc;
            var line = NewLine("gc_sample");
            line.Str("reason", reason)
                .Int("gc0", gc.Gen0).Int("gc1", gc.Gen1).Int("gc2", gc.Gen2)
                .Int("d_gc0", gc.Gen0 - previous.Gen0)
                .Int("d_gc1", gc.Gen1 - previous.Gen1)
                .Int("d_gc2", gc.Gen2 - previous.Gen2)
                .Num("gc_pause_ms", gc.PauseMs)
                .Num("d_gc_pause_ms", gc.PauseMs - previous.PauseMs)
                .Int("alloc_bytes", gc.AllocBytes)
                .Int("d_alloc_bytes", gc.AllocBytes - previous.AllocBytes);
            Emit(line);
        }

        internal static void LayoutPass(int passCounter, double elapsedMs, string source)
        {
            if (!Enabled) return;
            EnsureStarted();
            long now = Stopwatch.GetTimestamp();
            long previous = Interlocked.Exchange(ref _lastLayoutPassTicks, now);
            Interlocked.Exchange(ref _lastLayoutPassCounter, passCounter);
            Interlocked.Increment(ref _layoutPassCount);
            double elapsed = elapsedMs;
            var line = NewLine("layout_pass");
            line.Int("pass_counter", passCounter)
                .Num("elapsed_ms", elapsed)
                .Num("since_prev_layout_ms", previous > 0 ? DurationMs(previous, now) : -1)
                .Str("source", source)
                .Bool("slow", elapsed >= 8.0);
            Emit(line);
            if (elapsed >= 8.0) UiSlow("layout_pass", elapsed);
        }

        internal static void UiGap(double gapMs, double expectedMs, long tickSeq)
        {
            if (!Enabled) return;
            EnsureStarted();
            Interlocked.Increment(ref _uiGapCount);
            double over = gapMs - expectedMs;
            var line = NewLine("ui_gap");
            line.Num("gap_ms", gapMs)
                .Num("expected_ms", expectedMs)
                .Num("over_ms", over)
                .Num("over_8_ms", over - 8.0)
                .Int("tick", tickSeq)
                .Bool("slow", over > 8.0);
            Emit(line);
        }

        internal static void UiHeartbeat(
            int ticks, double expectedMs, double maxGapMs, double avgGapMs, int gapsOver8, long rafTicks)
        {
            if (!Enabled) return;
            var line = NewLine("ui_heartbeat");
            line.Int("ticks", ticks)
                .Num("expected_ms", expectedMs)
                .Num("max_gap_ms", maxGapMs)
                .Num("avg_gap_ms", avgGapMs)
                .Int("gaps_over_8ms", gapsOver8)
                .Int("raf_ticks", rafTicks);
            Emit(line);
        }

        internal static void UiSlow(string job, double ms, string? detail = null)
        {
            if (!Enabled) return;
            Interlocked.Increment(ref _uiSlowCount);
            var line = NewLine("ui_slow");
            line.Str("job", job)
                .Num("ms", ms)
                .Bool("slow", ms >= 8.0);
            if (detail != null) line.Str("detail", detail);
            Emit(line);
        }
    }
}

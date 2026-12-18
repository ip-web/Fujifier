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
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Threading;
using Fujify.Common;
using Fujify.Diagnostics;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Stage 1 viewport diagnostics: default-off contract, switch and path
    /// resolution, canonical JSONL formatting and the read-only event
    /// helpers. Headless and deterministic: no app/UI host, no render
    /// engine, no sleeps and no claims about live performance. Resolution
    /// tests never call Initialize (so "1" only resolves the AppData path
    /// and never writes it); writer tests use a unique temp directory.
    ///
    /// ViewportDiagnostics resolves its environment once per process, so
    /// each configuration is loaded from a fresh collectible
    /// AssemblyLoadContext copy of Fujifier.dll. The environment variables
    /// are installed only while that copy's static constructor runs and
    /// restored immediately afterwards.
    /// </summary>
    [Trait("Category", "Fast")]
    public sealed class ViewportDiagnosticsTests
    {
        private const BindingFlags StaticFlags = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
        private const BindingFlags InstanceFlags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

        private static readonly string TestTempRoot =
            Path.Combine(Path.GetTempPath(), "FujifyViewportDiagTests");

        private static readonly string[] EnvelopeFields = { "run", "seq", "t", "utc", "tid", "ev" };

        private static readonly string[] CounterNames =
        {
            "RenderRequests", "FrameReady", "ApplyEnqueued", "FramesApplied", "FramesDropped",
            "PointerMoves", "EditParams", "RafTicks", "LayoutPasses", "UiGaps", "UiSlow",
        };

        static ViewportDiagnosticsTests()
        {
            // The default state is "variables unset". Clear any inherited
            // diagnostics switch before the default Fujify copy resolves its
            // static state so this class is deterministic even in a shell
            // that exported the switch. Per-class runner: the process exits
            // after this class; restore on exit for a shared host.
            string[] names =
            {
                ViewportDiagnostics.SwitchVariable,
                ViewportDiagnostics.MarkersVariable,
                ViewportDiagnostics.FpsOverlayVariable,
                ViewportDiagnostics.OpenEditorVariable,
            };
            var saved = new (string Name, string? Value)[names.Length];
            for (int i = 0; i < names.Length; i++)
            {
                saved[i] = (names[i], Environment.GetEnvironmentVariable(names[i]));
                Environment.SetEnvironmentVariable(names[i], null);
            }
            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            {
                foreach ((string name, string? value) in saved)
                {
                    Environment.SetEnvironmentVariable(name, value);
                }
            };
        }

        // ---- reflection / isolated-copy helpers -----------------------------

        private static object? DefaultStaticField(string fieldName)
        {
            FieldInfo? field = typeof(ViewportDiagnostics).GetField(fieldName, StaticFlags);
            Assert.NotNull(field);
            return field!.GetValue(null);
        }

        private static string NewTempRoot() =>
            Path.Combine(TestTempRoot, Guid.NewGuid().ToString("N"));

        private static void DeleteOwnedTempDirectory(string? directory)
        {
            if (string.IsNullOrEmpty(directory)) return;
            string full = Path.GetFullPath(directory);
            string prefix = Path.GetFullPath(TestTempRoot) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return;
            try
            {
                if (Directory.Exists(full)) Directory.Delete(full, recursive: true);
            }
            catch
            {
            }
        }

        private sealed record ParsedLine(string Raw, JsonElement Root)
        {
            public string Ev => Root.GetProperty("ev").GetString()!;
            public long Seq => Root.GetProperty("seq").GetInt64();
        }

        /// <summary>
        /// One fresh copy of Fujifier.dll. ViewportDiagnostics resolves its
        /// environment once per process, so each switch configuration gets
        /// its own collectible load context; the variables are installed only
        /// for that copy's static constructor and restored right after.
        /// </summary>
        private sealed class DiagCopy : IDisposable
        {
            private readonly AssemblyLoadContext _context;
            private readonly Assembly _assembly;
            private readonly Type _diagnostics;
            private readonly string? _cleanupDirectory;
            private bool _shutdownCalled;

            private DiagCopy(
                AssemblyLoadContext context,
                Assembly assembly,
                Type diagnostics,
                string? cleanupDirectory,
                bool enabled,
                string? logPath,
                string? controlPath,
                string? runId,
                bool fpsOverlayRequested,
                bool openEditorRequested)
            {
                _context = context;
                _assembly = assembly;
                _diagnostics = diagnostics;
                _cleanupDirectory = cleanupDirectory;
                Enabled = enabled;
                LogPath = logPath;
                ControlPath = controlPath;
                RunId = runId;
                FpsOverlayRequested = fpsOverlayRequested;
                OpenEditorRequested = openEditorRequested;
            }

            public bool Enabled { get; }
            public string? LogPath { get; }
            public string? ControlPath { get; }
            public string? RunId { get; }
            public bool FpsOverlayRequested { get; }
            public bool OpenEditorRequested { get; }

            public static DiagCopy Load(
                string? switchValue, string? markerValue = null, string? cleanupDirectory = null)
            {
                string? previousSwitch = Environment.GetEnvironmentVariable(ViewportDiagnostics.SwitchVariable);
                string? previousMarkers = Environment.GetEnvironmentVariable(ViewportDiagnostics.MarkersVariable);
                string? previousFps = Environment.GetEnvironmentVariable(ViewportDiagnostics.FpsOverlayVariable);
                string? previousOpen = Environment.GetEnvironmentVariable(ViewportDiagnostics.OpenEditorVariable);
                AssemblyLoadContext? context = null;
                try
                {
                    Environment.SetEnvironmentVariable(ViewportDiagnostics.SwitchVariable, switchValue);
                    Environment.SetEnvironmentVariable(ViewportDiagnostics.MarkersVariable, markerValue);
                    Environment.SetEnvironmentVariable(ViewportDiagnostics.FpsOverlayVariable, null);
                    Environment.SetEnvironmentVariable(ViewportDiagnostics.OpenEditorVariable, null);

                    string assemblyPath = typeof(ViewportDiagnostics).Assembly.Location;
                    string assemblyDirectory = Path.GetDirectoryName(assemblyPath) ?? AppContext.BaseDirectory;
                    context = new AssemblyLoadContext(
                        "fujify-viewport-diag-test-" + Guid.NewGuid().ToString("N"), isCollectible: true);
                    context.Resolving += (loadContext, name) =>
                    {
                        string candidate = Path.Combine(assemblyDirectory, name.Name + ".dll");
                        if (File.Exists(candidate))
                        {
                            return loadContext.LoadFromAssemblyPath(candidate);
                        }
                        try
                        {
                            return Assembly.Load(name);
                        }
                        catch
                        {
                            return null;
                        }
                    };
                    Assembly assembly = context.LoadFromAssemblyPath(assemblyPath);
                    Type diagnostics = assembly.GetType(
                        "Fujify.Diagnostics.ViewportDiagnostics", throwOnError: true)!;

                    // Reading Enabled runs the static constructor while the
                    // environment is installed; the resolved state stays on
                    // this copy after the variables are restored.
                    bool enabled = (bool)diagnostics.GetProperty("Enabled", StaticFlags)!.GetValue(null)!;
                    string? logPath = (string?)diagnostics.GetProperty("LogPath", StaticFlags)!.GetValue(null);
                    string? controlPath = (string?)diagnostics.GetProperty("ControlPath", StaticFlags)!.GetValue(null);
                    string? runId = (string?)diagnostics.GetProperty("RunId", StaticFlags)!.GetValue(null);
                    bool fps = (bool)diagnostics.GetProperty("FpsOverlayRequested", StaticFlags)!.GetValue(null)!;
                    bool open = (bool)diagnostics.GetProperty("OpenEditorRequested", StaticFlags)!.GetValue(null)!;
                    return new DiagCopy(
                        context, assembly, diagnostics, cleanupDirectory,
                        enabled, logPath, controlPath, runId, fps, open);
                }
                catch
                {
                    try { context?.Unload(); } catch { }
                    throw;
                }
                finally
                {
                    Environment.SetEnvironmentVariable(ViewportDiagnostics.SwitchVariable, previousSwitch);
                    Environment.SetEnvironmentVariable(ViewportDiagnostics.MarkersVariable, previousMarkers);
                    Environment.SetEnvironmentVariable(ViewportDiagnostics.FpsOverlayVariable, previousFps);
                    Environment.SetEnvironmentVariable(ViewportDiagnostics.OpenEditorVariable, previousOpen);
                }
            }

            public Type DiagType(string name) =>
                _assembly.GetType("Fujify.Diagnostics." + name, throwOnError: true)!;

            public object? Call(string name, params object?[] args)
            {
                MethodInfo? method = _diagnostics.GetMethod(name, StaticFlags);
                Assert.NotNull(method);
                return method!.Invoke(null, args);
            }

            public object? GetStatic(string propertyName) =>
                _diagnostics.GetProperty(propertyName, StaticFlags)!.GetValue(null);

            public object? Static(string fieldName)
            {
                FieldInfo? field = _diagnostics.GetField(fieldName, StaticFlags);
                Assert.NotNull(field);
                return field!.GetValue(null);
            }

            public object New(string typeName, params object?[] args)
            {
                Type type = DiagType(typeName);
                return args.Length == 0
                    ? Activator.CreateInstance(type, nonPublic: true)!
                    : Activator.CreateInstance(type, args)!;
            }

            public object NewNested(string nestedName, params object?[] args)
            {
                Type type = _assembly.GetType(
                    "Fujify.Diagnostics.ViewportDiagnostics+" + nestedName, throwOnError: true)!;
                return args.Length == 0
                    ? Activator.CreateInstance(type, nonPublic: true)!
                    : Activator.CreateInstance(type, args)!;
            }

            public void Set(object target, string fieldName, object? value)
            {
                FieldInfo? field = target.GetType().GetField(fieldName, InstanceFlags);
                Assert.NotNull(field);
                field!.SetValue(target, value);
            }

            public long Counter(string name)
            {
                object snapshot = Call("CaptureCounters")!;
                return Convert.ToInt64(
                    snapshot.GetType().GetProperty(name, InstanceFlags)!.GetValue(snapshot));
            }

            public void Initialize() => Call("Initialize", new object?[] { null });

            public void FlushNow() => Call("FlushNow", 3000);

            public void Shutdown(string reason)
            {
                Call("Shutdown", reason);
                _shutdownCalled = true;
            }

            public List<ParsedLine> ReadLines()
            {
                Assert.NotNull(LogPath);
                Assert.True(File.Exists(LogPath), $"diagnostics log was not created at '{LogPath}'");
                var lines = new List<ParsedLine>();
                using var stream = new FileStream(
                    LogPath!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                while (reader.ReadLine() is { } raw)
                {
                    if (raw.Length == 0) continue;
                    using JsonDocument document = JsonDocument.Parse(raw);
                    lines.Add(new ParsedLine(raw, document.RootElement.Clone()));
                }
                return lines;
            }

            public void Dispose()
            {
                try
                {
                    if (Enabled && !_shutdownCalled && Convert.ToInt32(Static("_initialized")) == 1)
                    {
                        Shutdown("test_dispose");
                    }
                }
                catch
                {
                }
                try
                {
                    if (Static("_markerThread") is Thread markerThread)
                    {
                        markerThread.Join(1000);
                    }
                }
                catch
                {
                }
                try { _context.Unload(); } catch { }
                DeleteOwnedTempDirectory(_cleanupDirectory);
            }
        }

        private static object NewRenderRequest(DiagCopy copy, ulong generation, string path, string role)
        {
            object request = copy.New("RenderRequestInfo");
            copy.Set(request, "Generation", generation);
            copy.Set(request, "Path", path);
            copy.Set(request, "Role", role);
            copy.Set(request, "TargetWidth", 640);
            copy.Set(request, "TargetHeight", 480);
            copy.Set(request, "SourceWidth", 6000);
            copy.Set(request, "SourceHeight", 4000);
            copy.Set(request, "ViewportWidth", 1600);
            copy.Set(request, "ViewportHeight", 1000);
            return request;
        }

        private static void AssertHasProperties(JsonElement root, params string[] names)
        {
            foreach (string name in names)
            {
                Assert.True(root.TryGetProperty(name, out _), $"missing JSON field '{name}'");
            }
        }

        private static void AssertNonNegativeNumber(JsonElement root, string name)
        {
            Assert.True(root.TryGetProperty(name, out JsonElement value), $"missing JSON field '{name}'");
            Assert.Equal(JsonValueKind.Number, value.ValueKind);
            Assert.True(value.GetDouble() >= 0, $"'{name}' must be a non-negative number");
        }

        private static void AssertCanonicalEnvelope(string raw, JsonElement root)
        {
            Assert.StartsWith("{\"run\":", raw, StringComparison.Ordinal);
            string[] names = root.EnumerateObject().Take(EnvelopeFields.Length)
                .Select(property => property.Name).ToArray();
            Assert.Equal(EnvelopeFields, names);
            Assert.Equal(JsonValueKind.String, root.GetProperty("run").ValueKind);
            Assert.Equal(JsonValueKind.Number, root.GetProperty("seq").ValueKind);
            Assert.Equal(JsonValueKind.Number, root.GetProperty("t").ValueKind);
            Assert.Equal(JsonValueKind.String, root.GetProperty("utc").ValueKind);
            Assert.Equal(JsonValueKind.Number, root.GetProperty("tid").ValueKind);
            Assert.Equal(JsonValueKind.String, root.GetProperty("ev").ValueKind);
            Assert.True(root.GetProperty("seq").GetInt64() >= 1);
            Assert.True(root.GetProperty("t").GetDouble() >= 0);
            Assert.True(root.GetProperty("tid").GetInt32() > 0);
            // Normal events use .fffZ; diag_start's header utc is ISO "O"
            // (7 fractional digits) and wins as the last "utc" property.
            Assert.Matches(
                @"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,7})?Z$",
                root.GetProperty("utc").GetString());
        }

        private static void AssertContiguousSequence(IReadOnlyList<ParsedLine> lines)
        {
            Assert.NotEmpty(lines);
            string run = lines[0].Root.GetProperty("run").GetString()!;
            Assert.Matches(@"^\d{8}T\d{6}\d{3}Z-p\d+$", run);
            double previousT = -1;
            for (int i = 0; i < lines.Count; i++)
            {
                ParsedLine line = lines[i];
                AssertCanonicalEnvelope(line.Raw, line.Root);
                Assert.Equal(run, line.Root.GetProperty("run").GetString());
                Assert.Equal((long)(i + 1), line.Root.GetProperty("seq").GetInt64());
                double t = line.Root.GetProperty("t").GetDouble();
                Assert.True(t >= previousT, $"t must not go backwards at seq {i + 1}");
                previousT = t;
            }
        }

        // ---- default-off ----------------------------------------------------

        [Fact]
        public void DefaultState_IsOff_AndOffPostFrameDispatchesTheOriginalAction()
        {
            Assert.False(ViewportDiagnostics.Enabled);
            Assert.Null(ViewportDiagnostics.LogPath);
            Assert.Null(ViewportDiagnostics.ControlPath);
            Assert.Equal("unknown", ViewportDiagnostics.RunId);
            Assert.False(ViewportDiagnostics.FpsOverlayRequested);
            Assert.False(ViewportDiagnostics.OpenEditorRequested);

            // Initialize and a marker must be no-ops before any writer,
            // marker watcher or log file exists.
            ViewportDiagnostics.Initialize(null);
            ViewportDiagnostics.Marker("off-marker");
            ViewportDiagnostics.BeginScenario("off-scenario");
            ViewportDiagnostics.EndScenario("off-scenario");
            ViewportDiagnostics.LayoutPass(1, 1.0, "off");
            ViewportDiagnostics.UiGap(30.0, 10.0, 1);
            ViewportDiagnostics.UiSlow("off", 9.0);

            Assert.False(ViewportDiagnostics.Enabled);
            Assert.Null(ViewportDiagnostics.LogPath);
            Assert.Null(ViewportDiagnostics.ControlPath);
            Assert.Equal("unknown", ViewportDiagnostics.RunId);
            Assert.Equal(0, Convert.ToInt32(DefaultStaticField("_initialized")));
            Assert.Equal(0, Convert.ToInt32(DefaultStaticField("_headerLogged")));
            Assert.Equal(0, Convert.ToInt32(DefaultStaticField("_shutdown")));
            Assert.Equal(0L, Convert.ToInt64(DefaultStaticField("_seq")));
            Assert.Null(DefaultStaticField("_queue"));
            Assert.Null(DefaultStaticField("_writer"));
            Assert.Null(DefaultStaticField("_writerThread"));
            Assert.Null(DefaultStaticField("_markerThread"));

            // UiDispatch.PostFrame is the product path: when off it must
            // pass the original action straight to Post, never wrap it.
            Action original = static () => { };
            Action? posted = null;
            Action<Action>? previous = UiDispatch.PostOverrideForTests;
            try
            {
                UiDispatch.PostOverrideForTests = action => posted = action;
                FrameApplyContext frame = default;
                UiDispatch.PostFrame(original, frame);
            }
            finally
            {
                UiDispatch.PostOverrideForTests = previous;
            }
            Assert.Same(original, posted);
        }

        [Fact]
        public void OffSwitch_HooksAreNoOps_AndCreateNoFilesOrControlWatcher()
        {
            string root = NewTempRoot();
            string markersPath = Path.Combine(root, "control.txt");
            try
            {
                using DiagCopy copy = DiagCopy.Load("off", markersPath, cleanupDirectory: root);
                Assert.False(copy.Enabled);
                Assert.Null(copy.LogPath);
                Assert.Null(copy.ControlPath);
                Assert.Equal("unknown", copy.RunId);

                copy.Initialize();
                long targetBefore = Convert.ToInt64(copy.GetStatic("TargetTicks"));

                copy.Call("Marker", "off-marker");
                copy.Call("MarkerWarn", "off-warning", "detail");
                copy.Call("BeginScenario", "off-scenario");
                copy.Call("EndScenario", "off-scenario");
                copy.Call("BeginGesture", "viewport_drag", "viewport", 1);
                copy.Call("EndGesture", "up", 1);
                copy.Call("LayoutPass", 1, 1.0, "off");
                copy.Call("UiGap", 30.0, 10.0, 1L);
                copy.Call("UiHeartbeat", 1, 10.0, 10.0, 10.0, 1, 1L);
                copy.Call("UiSlow", "off", 9.0, (object?)null);
                copy.Call("LogGcSample", copy.NewNested("GcSnapshot", 1L, 1L, 1L, 1.0, 100L), "off");
                copy.Call("RafTick", 1L, 16.0, 0.0, 0, 0.0);
                copy.Call("NoteTargetChanged", 0L, "off", (object?)null);
                copy.Call("UpdateStageView", 2.0, 1.0, 1.0, 2.0, false, 0, 0, 10, 10, 9L);
                copy.Call("GpuDraw", 1UL, "fit", 10, 10, 1.0, 0.0, 0.0, 10, 10,
                    "single", "vulkan", "adapter", 1.0, false);
                copy.Call("FitCacheApplied", 1UL, "key", 10, 10);
                copy.Call("ViewAttach", true, 1.0, false, false, (object?)null);
                copy.Call("StatusChange", "host", (object?)null, "CPU: off", 1L, "a.raw");
                copy.Call("InteractiveEdit", true, 1.0, true, 1L, "a.raw");
                copy.Call("ViewportRoi", 0, 0, 10, 10, 0, 0, 0, 0, true, false, false, true, "ignored_fit");
                copy.Call("RoiRefreshSchedule", 1L, true, false, 50, false, false, 0, 0, 10, 10, false, false);
                copy.Call("OpenEditorEvent", new List<string> { "a.raw" }, true, "skipped", (object?)null);
                object request = copy.New("RenderRequestInfo");
                copy.Set(request, "Generation", 1UL);
                copy.Set(request, "Path", "cpu_fit");
                copy.Set(request, "Role", "fit");
                copy.Call("RenderRequest", request);
                object geometry = copy.New("UiGeometryInfo");
                copy.Call("UiGeometry", geometry, null);
                object display = copy.New("ApplyDisplayInfo");
                copy.Call("NoteApplyDisplay", display);
                copy.Call("MarkApplyDropped", "off");
                copy.Call("EndBitmapWrite", 0L);
                copy.Call("FlushNow", 100);
                copy.Call("Shutdown", "off");

                Assert.Null(copy.Call("BeginPointerMove", 0L));
                Assert.Equal(0L, Convert.ToInt64(copy.Call("BeginBitmapWrite")));
                Assert.Equal(0L, Convert.ToInt64(copy.Call(
                    "FrameReady", 1UL, "cpu_fit", "fit", 10, 10, 400, "cpu",
                    null, null, null, null, -1.0)));

                Assert.False(copy.Enabled);
                Assert.Null(copy.LogPath);
                Assert.Null(copy.ControlPath);
                Assert.Equal("unknown", copy.RunId);
                Assert.Equal(targetBefore, Convert.ToInt64(copy.GetStatic("TargetTicks")));
                Assert.Equal(1.0, Convert.ToDouble(copy.Static("_stageScale")));
                foreach (string counter in CounterNames)
                {
                    Assert.Equal(0L, copy.Counter(counter));
                }
                Assert.Equal(0, Convert.ToInt32(copy.Static("_initialized")));
                Assert.Equal(0, Convert.ToInt32(copy.Static("_headerLogged")));
                Assert.Equal(0, Convert.ToInt32(copy.Static("_shutdown")));
                Assert.Equal(0L, Convert.ToInt64(copy.Static("_seq")));
                Assert.Null(copy.Static("_queue"));
                Assert.Null(copy.Static("_writer"));
                Assert.Null(copy.Static("_writerThread"));
                Assert.Null(copy.Static("_markerThread"));
                Assert.False(Directory.Exists(root),
                    "diagnostics off must not create the log or control-file directory");
                Assert.False(File.Exists(markersPath));
            }
            finally
            {
                DeleteOwnedTempDirectory(root);
            }
        }

        // ---- switch / path resolution --------------------------------------

        [Fact]
        public void FalsySwitchValues_KeepDiagnosticsOff()
        {
            string?[] values = { null, "", "   ", "0", "false", "FALSE", "off", "no", " 0 ", " Off " };
            foreach (string? value in values)
            {
                using DiagCopy copy = DiagCopy.Load(value);
                string label = value ?? "<unset>";
                Assert.False(copy.Enabled, $"switch '{label}' must leave diagnostics off");
                Assert.Null(copy.LogPath);
                Assert.Null(copy.ControlPath);
                Assert.Equal("unknown", copy.RunId);
                Assert.Equal(0, Convert.ToInt32(copy.Static("_initialized")));
            }
        }

        [Fact]
        public void TruthySwitchValues_ResolveTheDefaultLocalAppDataPaths()
        {
            string directory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Fujifier", "viewport-diag");
            string expectedLog = Path.Combine(directory, "viewport-diag.jsonl");
            string expectedControl = Path.Combine(directory, "viewport-diag-control.txt");

            foreach (string value in new[] { "1", "true", "on", "yes", "TRUE", " true " })
            {
                using DiagCopy copy = DiagCopy.Load(value);
                Assert.True(copy.Enabled, $"switch '{value}' must enable diagnostics");
                Assert.Equal(expectedLog, copy.LogPath);
                Assert.Equal(expectedControl, copy.ControlPath);
                Assert.Equal("unknown", copy.RunId);
                // Resolution alone (no Initialize) must not start the writer.
                Assert.Equal(0, Convert.ToInt32(copy.Static("_initialized")));
                Assert.Null(copy.Static("_writerThread"));
                Assert.Null(copy.Static("_markerThread"));
            }
        }

        [Fact]
        public void SwitchPaths_ResolveDirectoryAndJsonlTargetsWithoutCreatingThem()
        {
            string root = NewTempRoot();
            try
            {
                using (DiagCopy copy = DiagCopy.Load(root, cleanupDirectory: root))
                {
                    Assert.True(copy.Enabled);
                    Assert.Equal(Path.Combine(root, "viewport-diag.jsonl"), copy.LogPath);
                    Assert.Equal(Path.Combine(root, "viewport-diag-control.txt"), copy.ControlPath);
                    Assert.False(Directory.Exists(root),
                        "resolving a diagnostics directory must not create it before Initialize");
                }

                string jsonl = Path.Combine(root, "custom-trace.jsonl");
                using (DiagCopy copy = DiagCopy.Load(jsonl, cleanupDirectory: root))
                {
                    Assert.True(copy.Enabled);
                    Assert.Equal(jsonl, copy.LogPath);
                    Assert.Equal(Path.Combine(root, "custom-trace.control.txt"), copy.ControlPath);
                    Assert.False(Directory.Exists(root));
                }

                using (DiagCopy copy = DiagCopy.Load("\"" + root + "\"", cleanupDirectory: root))
                {
                    Assert.True(copy.Enabled);
                    Assert.Equal(Path.Combine(root, "viewport-diag.jsonl"), copy.LogPath);
                    Assert.Equal(Path.Combine(root, "viewport-diag-control.txt"), copy.ControlPath);
                }
            }
            finally
            {
                DeleteOwnedTempDirectory(root);
            }
        }

        [Fact]
        public void MarkersOverride_SelectTheControlPath_AndZeroOrOffDisablesIt()
        {
            string root = NewTempRoot();
            string markers = Path.Combine(root, "custom-markers.txt");
            try
            {
                using (DiagCopy copy = DiagCopy.Load(root, markers, cleanupDirectory: root))
                {
                    Assert.True(copy.Enabled);
                    Assert.Equal(Path.Combine(root, "viewport-diag.jsonl"), copy.LogPath);
                    Assert.Equal(markers, copy.ControlPath);
                    Assert.False(Directory.Exists(root),
                        "resolving a marker override must not create it before Initialize");
                }

                using (DiagCopy copy = DiagCopy.Load(root, "\"" + markers + "\"", cleanupDirectory: root))
                {
                    Assert.Equal(markers, copy.ControlPath);
                }

                foreach (string disabled in new[] { "0", "off", "false" })
                {
                    using DiagCopy copy = DiagCopy.Load(root, disabled, cleanupDirectory: root);
                    Assert.True(copy.Enabled);
                    Assert.Equal(Path.Combine(root, "viewport-diag.jsonl"), copy.LogPath);
                    Assert.Null(copy.ControlPath);
                }
            }
            finally
            {
                DeleteOwnedTempDirectory(root);
            }
        }

        // ---- DiagLine formatting --------------------------------------------

        [Fact]
        public void DiagLine_EmitsCanonicalEnvelope_WithValidJsonTypesAndInvariantNumbers()
        {
            CultureInfo previousCulture = CultureInfo.CurrentCulture;
            try
            {
                // Force a comma-decimal culture to prove numeric fields stay
                // locale-independent JSON numbers.
                CultureInfo.CurrentCulture = new CultureInfo("fr-FR");
                string json = new ViewportDiagnostics.DiagLine("evt", 7, 12.3456, 42, "run-1")
                    .Str("s", "hello")
                    .Int("i", -5)
                    .Int("big", long.MaxValue)
                    .Num("d", 1.23456)
                    .Num("d0", 2.6, 0)
                    .Bool("b", true)
                    .Str("nil", null)
                    .Num("maybe", (double?)4.5)
                    .Num("gone", (double?)null)
                    .Finish();

                Assert.EndsWith("}", json, StringComparison.Ordinal);
                Assert.DoesNotContain('\n', json);
                Assert.Matches(
                    "^\\{\"run\":\"run-1\",\"seq\":7,\"t\":12\\.346,\"utc\":\"\\d{4}-\\d{2}-\\d{2}T\\d{2}:\\d{2}:\\d{2}\\.\\d{3}Z\",\"tid\":42,\"ev\":\"evt\"",
                    json);

                using JsonDocument document = JsonDocument.Parse(json);
                JsonElement root = document.RootElement;
                Assert.Equal(
                    new[]
                    {
                        "run", "seq", "t", "utc", "tid", "ev",
                        "s", "i", "big", "d", "d0", "b", "nil", "maybe", "gone",
                    },
                    root.EnumerateObject().Select(property => property.Name).ToArray());

                Assert.Equal("run-1", root.GetProperty("run").GetString());
                Assert.Equal(7, root.GetProperty("seq").GetInt64());
                Assert.Equal(12.346, root.GetProperty("t").GetDouble());
                Assert.Equal(42, root.GetProperty("tid").GetInt32());
                Assert.Equal("evt", root.GetProperty("ev").GetString());
                Assert.Equal("hello", root.GetProperty("s").GetString());
                Assert.Equal(-5, root.GetProperty("i").GetInt64());
                Assert.Equal(long.MaxValue, root.GetProperty("big").GetInt64());
                Assert.Equal(1.235, root.GetProperty("d").GetDouble());
                Assert.Equal(3.0, root.GetProperty("d0").GetDouble());
                Assert.True(root.GetProperty("b").GetBoolean());
                Assert.Equal(JsonValueKind.Null, root.GetProperty("nil").ValueKind);
                Assert.Equal(4.5, root.GetProperty("maybe").GetDouble());
                Assert.Equal(JsonValueKind.Null, root.GetProperty("gone").ValueKind);

                // Raw spellings are invariant and decimals=0 has no fraction.
                Assert.Contains("\"t\":12.346,", json);
                Assert.Contains("\"d\":1.235,", json);
                Assert.Contains("\"d0\":3,", json);
                Assert.Contains("\"maybe\":4.5,", json);
                Assert.Contains("\"gone\":null", json);

                string utc = root.GetProperty("utc").GetString()!;
                Assert.True(
                    DateTime.TryParseExact(
                        utc, "yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture,
                        DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                        out DateTime parsed));
                Assert.Equal(DateTimeKind.Utc, parsed.Kind);

                string nonFinite = new ViewportDiagnostics.DiagLine("evt", 8, 0.0, 1, "run-2")
                    .Num("nan", double.NaN)
                    .Num("pinf", double.PositiveInfinity)
                    .Num("ninf", double.NegativeInfinity)
                    .Num("nan2", (double?)double.NaN)
                    .Bool("no", false)
                    .Finish();
                using JsonDocument nonFiniteDocument = JsonDocument.Parse(nonFinite);
                JsonElement nonFiniteRoot = nonFiniteDocument.RootElement;
                Assert.Equal(JsonValueKind.Null, nonFiniteRoot.GetProperty("nan").ValueKind);
                Assert.Equal(JsonValueKind.Null, nonFiniteRoot.GetProperty("pinf").ValueKind);
                Assert.Equal(JsonValueKind.Null, nonFiniteRoot.GetProperty("ninf").ValueKind);
                Assert.Equal(JsonValueKind.Null, nonFiniteRoot.GetProperty("nan2").ValueKind);
                Assert.False(nonFiniteRoot.GetProperty("no").GetBoolean());
                Assert.Contains("\"nan\":null", nonFinite);
                Assert.Contains("\"no\":false", nonFinite);
            }
            finally
            {
                CultureInfo.CurrentCulture = previousCulture;
            }
        }

        [Fact]
        public void DiagLine_EscapesQuotesBackslashesAndControlCharactersIntoOneLine()
        {
            const string run = "run\"q\\b\n\r\t\b\f\u0001é📷";
            const string value = "line1\nline2\r\t\"quoted\" back\\slash \b\f\u001f é 📷";
            string json = new ViewportDiagnostics.DiagLine("evt", 1, 0.5, 2, run)
                .Str("value", value)
                .Finish();

            Assert.DoesNotContain('\n', json);
            Assert.DoesNotContain('\r', json);
            Assert.DoesNotContain('\t', json);
            Assert.DoesNotContain('\b', json);
            Assert.DoesNotContain('\f', json);
            Assert.All(json, c => Assert.True(c >= 0x20, $"raw control char U+{(int)c:X4} leaked into JSON"));
            Assert.Contains("\\\"", json);
            Assert.Contains("\\\\", json);
            Assert.Contains("\\n", json);
            Assert.Contains("\\r", json);
            Assert.Contains("\\t", json);
            Assert.Contains("\\b", json);
            Assert.Contains("\\f", json);
            Assert.Contains("\\u0001", json);
            Assert.Contains("\\u001f", json);

            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            Assert.Equal(run, root.GetProperty("run").GetString());
            Assert.Equal(value, root.GetProperty("value").GetString());
            Assert.Equal("evt", root.GetProperty("ev").GetString());
            Assert.Equal(1, root.GetProperty("seq").GetInt64());
        }

        // ---- writer lifecycle ------------------------------------------------

        [Fact]
        public void EnabledRun_WritesHeaderFirst_ThenEvents_ThenStopLast()
        {
            string root = NewTempRoot();
            try
            {
                using DiagCopy copy = DiagCopy.Load(root, cleanupDirectory: root);
                Assert.True(copy.Enabled);
                Assert.NotNull(copy.LogPath);
                Assert.NotNull(copy.ControlPath);

                copy.Initialize();
                Assert.True(File.Exists(copy.ControlPath), "the empty control file is created at startup");
                Assert.Equal(0L, new FileInfo(copy.ControlPath!).Length);

                copy.Call("Marker", "first-marker");
                copy.FlushNow();

                // The writer thread is still running: read shared.
                List<ParsedLine> partial = copy.ReadLines();
                Assert.Equal(2, partial.Count);
                Assert.Equal("diag_start", partial[0].Ev);
                Assert.Equal("marker", partial[1].Ev);
                AssertContiguousSequence(partial);
                Assert.Equal(1, partial[0].Seq);
                Assert.Equal(2, partial[1].Seq);

                JsonElement header = partial[0].Root;
                AssertHasProperties(header,
                    "app_version", "build", "runtime", "os", "os_arch", "process_arch", "machine", "user",
                    "processor_count", "process_id", "stopwatch_freq", "log_path", "control_path",
                    "fps_overlay", "open_editor", "switch", "command_line", "working_set_mb",
                    "gc0", "gc1", "gc2", "gc_pause_ms", "alloc_bytes", "origin_ms",
                    "viewport_host_env", "viewport_pref_requested", "viewport_force_two_pass",
                    "viewport_pref_from_env", "viewport_pref_enabled");
                Assert.Contains(
                    header.GetProperty("build").GetString(), new[] { "Debug", "Release" });
                Assert.Equal(copy.LogPath, header.GetProperty("log_path").GetString());
                Assert.Equal(copy.ControlPath, header.GetProperty("control_path").GetString());
                Assert.Equal(0.0, header.GetProperty("origin_ms").GetDouble());
                Assert.True(header.GetProperty("stopwatch_freq").GetDouble() > 0);
                Assert.True(header.GetProperty("process_id").GetInt32() > 0);
                Assert.False(header.GetProperty("fps_overlay").GetBoolean());
                Assert.False(header.GetProperty("open_editor").GetBoolean());
                // origin_ms is always 0; the gc fields are real process counters.
                Assert.True(header.GetProperty("gc0").GetInt64() >= 0);
                Assert.True(header.GetProperty("gc1").GetInt64() >= 0);
                Assert.True(header.GetProperty("gc2").GetInt64() >= 0);
                AssertNonNegativeNumber(header, "gc_pause_ms");

                JsonElement marker = partial[1].Root;
                Assert.Equal("first-marker", marker.GetProperty("name").GetString());
                AssertNonNegativeNumber(marker, "now_ms");

                copy.Shutdown("unit-test-end");
                List<ParsedLine> lines = copy.ReadLines();
                Assert.Equal("diag_stop", lines[^1].Ev);
                Assert.Equal((long)lines.Count, lines[^1].Seq);
                AssertContiguousSequence(lines);
                Assert.Equal(1, lines.Count(line => line.Ev == "diag_start"));
                Assert.Equal(1, lines.Count(line => line.Ev == "diag_stop"));
                Assert.Equal(1, lines.Count(line => line.Ev == "marker"));

                JsonElement stop = lines[^1].Root;
                Assert.Equal("unit-test-end", stop.GetProperty("reason").GetString());
                AssertHasProperties(stop,
                    "render_requests", "frame_ready", "frames_applied", "frames_dropped",
                    "pointer_moves", "edit_params", "raf_ticks", "layout_passes", "ui_gaps", "ui_slow");
                Assert.Equal(0, stop.GetProperty("render_requests").GetInt64());
                Assert.Equal(0, stop.GetProperty("pointer_moves").GetInt64());
                Assert.Equal(0, stop.GetProperty("frames_applied").GetInt64());
                Assert.Equal(0, stop.GetProperty("frames_dropped").GetInt64());
            }
            finally
            {
                DeleteOwnedTempDirectory(root);
            }
        }

        [Fact]
        public void ScenarioAndGesture_ReportCounterAndGcDeltas()
        {
            string root = NewTempRoot();
            try
            {
                using DiagCopy copy = DiagCopy.Load(root, cleanupDirectory: root);
                copy.Initialize();

                const ulong generation = 501UL;
                copy.Call("BeginScenario", "scenario-a");

                object first = NewRenderRequest(copy, generation, "cpu_fit", "fit");
                object second = NewRenderRequest(copy, generation, "cpu_fit", "fit");
                copy.Call("RenderRequest", first);
                copy.Call("RenderRequest", second);
                copy.Call("FrameReady", generation, "cpu_fit", "fit", 640, 480, 1228800, "cpu",
                    null, null, null, null, -1.0);

                double readyAt = Convert.ToDouble(copy.Call("NowMs"));
                object frame = copy.New("FrameApplyContext",
                    generation, "cpu_fit", "fit", 640, 480, readyAt, false, "cpu");
                Action wrapped = (Action)copy.Call(
                    "WrapFrameApply", (Action)(() => { }), frame, "Default", 0)!;
                wrapped();

                copy.Call("EditParam", "a.raw", "ExposureEv", 0.5, 0.75,
                    Stopwatch.GetTimestamp(), 0.1, 0.2, 0.3, 0.4, true, 10L, 11L, true, 128L);
                copy.Call("LayoutPass", 1, 0.0, "unit-test");
                copy.Call("UiGap", 2.0, 2.0, 1L);
                copy.Call("UiSlow", "unit-test", 9.0, (object?)null);
                copy.Call("RafTick", 1L, 0.0, 0.0, 1, 0.0);
                copy.Call("EndScenario", "scenario-a");

                copy.Call("BeginGesture", "viewport_drag", "viewport", 1);
                object scope = copy.Call("BeginPointerMove", 0L)!;
                copy.Set(scope, "Kind", "pan");
                copy.Call("EndPointerMove", scope);
                copy.Call("EndGesture", "up", 1);

                copy.Shutdown("unit-test-end");
                List<ParsedLine> lines = copy.ReadLines();
                AssertContiguousSequence(lines);

                ParsedLine start = lines.Single(line =>
                    line.Ev == "scenario_start" &&
                    line.Root.GetProperty("name").GetString() == "scenario-a");
                ParsedLine end = lines.Single(line =>
                    line.Ev == "scenario_end" &&
                    line.Root.GetProperty("name").GetString() == "scenario-a");
                AssertHasProperties(start.Root,
                    "name", "now_ms", "start_render_requests", "start_frame_ready",
                    "start_frames_applied", "start_frames_dropped", "start_pointer_moves",
                    "start_edit_params", "start_raf_ticks", "start_layout_passes",
                    "start_ui_gaps", "start_ui_slow");
                Assert.Equal(0, start.Root.GetProperty("start_render_requests").GetInt64());
                Assert.Equal(0, start.Root.GetProperty("start_frame_ready").GetInt64());

                JsonElement endRoot = end.Root;
                AssertHasProperties(endRoot,
                    "duration_ms", "start_ms", "end_ms", "d_gc0", "d_gc1", "d_gc2",
                    "d_gc_pause_ms", "d_alloc_bytes", "gc_pause_ms", "alloc_bytes",
                    "d_render_requests", "d_frame_ready", "d_apply_enqueued",
                    "d_frames_applied", "d_frames_dropped", "d_pointer_moves",
                    "d_edit_params", "d_raf_ticks", "d_layout_passes", "d_ui_gaps", "d_ui_slow");
                Assert.Equal(2, endRoot.GetProperty("d_render_requests").GetInt64());
                Assert.Equal(1, endRoot.GetProperty("d_frame_ready").GetInt64());
                Assert.Equal(1, endRoot.GetProperty("d_apply_enqueued").GetInt64());
                Assert.Equal(1, endRoot.GetProperty("d_frames_applied").GetInt64());
                Assert.Equal(0, endRoot.GetProperty("d_frames_dropped").GetInt64());
                Assert.Equal(0, endRoot.GetProperty("d_pointer_moves").GetInt64());
                Assert.Equal(1, endRoot.GetProperty("d_edit_params").GetInt64());
                Assert.Equal(1, endRoot.GetProperty("d_raf_ticks").GetInt64());
                Assert.Equal(1, endRoot.GetProperty("d_layout_passes").GetInt64());
                Assert.Equal(1, endRoot.GetProperty("d_ui_gaps").GetInt64());
                Assert.True(endRoot.GetProperty("d_ui_slow").GetInt64() >= 1,
                    "the explicit UiSlow call must be counted; slower hosts may add apply/edit entries");
                AssertNonNegativeNumber(endRoot, "duration_ms");
                AssertNonNegativeNumber(endRoot, "d_gc0");
                AssertNonNegativeNumber(endRoot, "d_gc1");
                AssertNonNegativeNumber(endRoot, "d_gc2");
                AssertNonNegativeNumber(endRoot, "d_gc_pause_ms");
                AssertNonNegativeNumber(endRoot, "d_alloc_bytes");
                AssertNonNegativeNumber(endRoot, "gc_pause_ms");
                AssertNonNegativeNumber(endRoot, "alloc_bytes");
                Assert.True(endRoot.GetProperty("end_ms").GetDouble() >=
                            endRoot.GetProperty("start_ms").GetDouble());
                Assert.True(end.Seq > start.Seq);

                ParsedLine gestureStart = lines.Single(line => line.Ev == "gesture_start");
                Assert.Equal("viewport_drag", gestureStart.Root.GetProperty("kind").GetString());
                Assert.Equal("viewport", gestureStart.Root.GetProperty("target").GetString());
                Assert.Equal(1, gestureStart.Root.GetProperty("pointer_id").GetInt32());
                AssertHasProperties(gestureStart.Root,
                    "now_ms", "start_render_requests", "start_pointer_moves");

                ParsedLine gestureEnd = lines.Single(line => line.Ev == "gesture_end");
                JsonElement gesture = gestureEnd.Root;
                Assert.Equal("viewport_drag", gesture.GetProperty("kind").GetString());
                Assert.Equal("viewport", gesture.GetProperty("target").GetString());
                Assert.Equal("viewport_drag:viewport", gesture.GetProperty("name").GetString());
                Assert.Equal("up", gesture.GetProperty("reason").GetString());
                Assert.Equal(1, gesture.GetProperty("d_pointer_moves").GetInt64());
                Assert.Equal(0, gesture.GetProperty("d_edit_params").GetInt64());
                Assert.Equal(0, gesture.GetProperty("d_layout_passes").GetInt64());
                Assert.Equal(0, gesture.GetProperty("d_ui_gaps").GetInt64());
                AssertNonNegativeNumber(gesture, "duration_ms");
                AssertNonNegativeNumber(gesture, "d_alloc_bytes");
                AssertNonNegativeNumber(gesture, "d_gc0");
                Assert.True(gestureEnd.Seq > gestureStart.Seq);
            }
            finally
            {
                DeleteOwnedTempDirectory(root);
            }
        }

        [Fact]
        public void GcSample_ReportsDeltasFromThePreviousSyntheticSnapshot()
        {
            string root = NewTempRoot();
            try
            {
                using DiagCopy copy = DiagCopy.Load(root, cleanupDirectory: root);
                copy.Initialize();
                copy.Call("LogGcSample",
                    copy.NewNested("GcSnapshot", 10L, 5L, 2L, 1.5, 1000L), "synthetic-first");
                copy.Call("LogGcSample",
                    copy.NewNested("GcSnapshot", 13L, 6L, 3L, 2.25, 4096L), "synthetic-second");
                copy.Shutdown("unit-test-end");
                List<ParsedLine> lines = copy.ReadLines();
                AssertContiguousSequence(lines);

                ParsedLine first = lines.Single(line =>
                    line.Ev == "gc_sample" &&
                    line.Root.GetProperty("reason").GetString() == "synthetic-first");
                ParsedLine second = lines.Single(line =>
                    line.Ev == "gc_sample" &&
                    line.Root.GetProperty("reason").GetString() == "synthetic-second");
                Assert.Equal(10, first.Root.GetProperty("gc0").GetInt64());
                Assert.Equal(5, first.Root.GetProperty("gc1").GetInt64());
                Assert.Equal(2, first.Root.GetProperty("gc2").GetInt64());
                Assert.Equal(1.5, first.Root.GetProperty("gc_pause_ms").GetDouble());
                Assert.Equal(1000, first.Root.GetProperty("alloc_bytes").GetInt64());

                JsonElement snapshot = second.Root;
                AssertHasProperties(snapshot,
                    "gc0", "gc1", "gc2", "d_gc0", "d_gc1", "d_gc2",
                    "gc_pause_ms", "d_gc_pause_ms", "alloc_bytes", "d_alloc_bytes");
                Assert.Equal(13, snapshot.GetProperty("gc0").GetInt64());
                Assert.Equal(6, snapshot.GetProperty("gc1").GetInt64());
                Assert.Equal(3, snapshot.GetProperty("gc2").GetInt64());
                Assert.Equal(3, snapshot.GetProperty("d_gc0").GetInt64());
                Assert.Equal(1, snapshot.GetProperty("d_gc1").GetInt64());
                Assert.Equal(1, snapshot.GetProperty("d_gc2").GetInt64());
                Assert.Equal(2.25, snapshot.GetProperty("gc_pause_ms").GetDouble());
                Assert.Equal(0.75, snapshot.GetProperty("d_gc_pause_ms").GetDouble());
                Assert.Equal(4096, snapshot.GetProperty("alloc_bytes").GetInt64());
                Assert.Equal(3096, snapshot.GetProperty("d_alloc_bytes").GetInt64());
                Assert.True(second.Seq > first.Seq);
            }
            finally
            {
                DeleteOwnedTempDirectory(root);
            }
        }

        // ---- ui geometry / controls ------------------------------------------

        [Fact]
        public void UiGeometry_AndUiControls_SerializeAllGeometryAndControlFields()
        {
            string root = NewTempRoot();
            try
            {
                using DiagCopy copy = DiagCopy.Load(root, cleanupDirectory: root);
                copy.Initialize();

                object geometry = copy.New("UiGeometryInfo");
                copy.Set(geometry, "Reason", "unit-test");
                copy.Set(geometry, "WindowClientW", 1280.5);
                copy.Set(geometry, "WindowClientH", 800.25);
                copy.Set(geometry, "WindowScreenX", 10.0);
                copy.Set(geometry, "WindowScreenY", 20.0);
                copy.Set(geometry, "WindowScreenW", 1281.0);
                copy.Set(geometry, "WindowScreenH", 801.0);
                copy.Set(geometry, "Scaling", 1.25);
                copy.Set(geometry, "ViewportDipX", 220.0);
                copy.Set(geometry, "ViewportDipY", 90.0);
                copy.Set(geometry, "ViewportDipW", 900.5);
                copy.Set(geometry, "ViewportDipH", 600.25);
                copy.Set(geometry, "ViewportScreenX", 275.0);
                copy.Set(geometry, "ViewportScreenY", 112.5);
                copy.Set(geometry, "ViewportScreenW", 1125.5);
                copy.Set(geometry, "ViewportScreenH", 750.25);
                copy.Set(geometry, "ViewportPhysW", 1126);
                copy.Set(geometry, "ViewportPhysH", 750);
                copy.Set(geometry, "InspectorScrollY", 42.5);
                copy.Set(geometry, "ToneExpanded", true);
                copy.Set(geometry, "Zoom", 1.25);
                copy.Set(geometry, "IsFit", false);
                copy.Set(geometry, "Generation", 7L);

                Type controlType = copy.DiagType("UiControlInfo");
                IList controls = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(controlType))!;

                object slider = copy.New("UiControlInfo");
                copy.Set(slider, "Name", "Exposure slider");
                copy.Set(slider, "Kind", "slider");
                copy.Set(slider, "Visible", true);
                copy.Set(slider, "Enabled", true);
                copy.Set(slider, "X", 100.25);
                copy.Set(slider, "Y", 50.5);
                copy.Set(slider, "W", 200.75);
                copy.Set(slider, "H", 24.5);
                copy.Set(slider, "ScreenX", 125.25);
                copy.Set(slider, "ScreenY", 63.125);
                copy.Set(slider, "ScreenW", 250.5);
                copy.Set(slider, "ScreenH", 30.625);
                copy.Set(slider, "InView", true);
                copy.Set(slider, "Value", (double?)0.5);
                copy.Set(slider, "Min", (double?)(-5));
                copy.Set(slider, "Max", (double?)5);
                controls.Add(slider);

                object button = copy.New("UiControlInfo");
                copy.Set(button, "Name", "Zoom 100%");
                copy.Set(button, "Kind", "button");
                copy.Set(button, "Visible", true);
                copy.Set(button, "Enabled", false);
                copy.Set(button, "X", 10.0);
                copy.Set(button, "Y", 20.0);
                copy.Set(button, "W", 30.0);
                copy.Set(button, "H", 40.0);
                copy.Set(button, "InView", true);
                controls.Add(button);

                object hidden = copy.New("UiControlInfo");
                copy.Set(hidden, "Name", "Contrast slider");
                copy.Set(hidden, "Kind", "slider");
                copy.Set(hidden, "Visible", false);
                copy.Set(hidden, "Enabled", false);
                controls.Add(hidden);

                copy.Call("UiGeometry", geometry, controls);
                copy.Shutdown("unit-test-end");
                List<ParsedLine> lines = copy.ReadLines();
                AssertContiguousSequence(lines);

                ParsedLine geometryLine = lines.Single(line => line.Ev == "ui_geometry");
                JsonElement geo = geometryLine.Root;
                AssertHasProperties(geo,
                    "reason", "file", "window_dip_w", "window_dip_h", "window_client_w", "window_client_h",
                    "window_screen_x", "window_screen_y", "window_screen_w", "window_screen_h", "scaling",
                    "viewport_dip_x", "viewport_dip_y", "viewport_dip_w", "viewport_dip_h",
                    "viewport_screen_x", "viewport_screen_y", "viewport_screen_w", "viewport_screen_h",
                    "viewport_phys_w", "viewport_phys_h", "inspector_scroll_y", "tone_expanded",
                    "zoom", "is_fit", "gen", "stage_scale", "stage_pan_x", "stage_pan_y",
                    "target_t", "target_age_ms");
                Assert.Equal("unit-test", geo.GetProperty("reason").GetString());
                Assert.Equal(JsonValueKind.Null, geo.GetProperty("file").ValueKind);
                Assert.Equal(1280.5, geo.GetProperty("window_dip_w").GetDouble());
                Assert.Equal(1280.5, geo.GetProperty("window_client_w").GetDouble());
                Assert.Equal(800.25, geo.GetProperty("window_client_h").GetDouble());
                Assert.Equal(10.0, geo.GetProperty("window_screen_x").GetDouble());
                Assert.Equal(20.0, geo.GetProperty("window_screen_y").GetDouble());
                Assert.Equal(1281.0, geo.GetProperty("window_screen_w").GetDouble());
                Assert.Equal(801.0, geo.GetProperty("window_screen_h").GetDouble());
                Assert.Equal(1.25, geo.GetProperty("scaling").GetDouble());
                Assert.Equal(220.0, geo.GetProperty("viewport_dip_x").GetDouble());
                Assert.Equal(90.0, geo.GetProperty("viewport_dip_y").GetDouble());
                Assert.Equal(900.5, geo.GetProperty("viewport_dip_w").GetDouble());
                Assert.Equal(600.25, geo.GetProperty("viewport_dip_h").GetDouble());
                Assert.Equal(275.0, geo.GetProperty("viewport_screen_x").GetDouble());
                Assert.Equal(112.5, geo.GetProperty("viewport_screen_y").GetDouble());
                Assert.Equal(1125.5, geo.GetProperty("viewport_screen_w").GetDouble());
                Assert.Equal(750.25, geo.GetProperty("viewport_screen_h").GetDouble());
                Assert.Equal(1126, geo.GetProperty("viewport_phys_w").GetInt32());
                Assert.Equal(750, geo.GetProperty("viewport_phys_h").GetInt32());
                Assert.Equal(42.5, geo.GetProperty("inspector_scroll_y").GetDouble());
                Assert.True(geo.GetProperty("tone_expanded").GetBoolean());
                Assert.Equal(1.25, geo.GetProperty("zoom").GetDouble());
                Assert.False(geo.GetProperty("is_fit").GetBoolean());
                Assert.Equal(7, geo.GetProperty("gen").GetInt64());
                Assert.Equal(1.0, geo.GetProperty("stage_scale").GetDouble());
                Assert.Equal(0.0, geo.GetProperty("stage_pan_x").GetDouble());
                Assert.Equal(0.0, geo.GetProperty("stage_pan_y").GetDouble());
                AssertNonNegativeNumber(geo, "target_t");
                AssertNonNegativeNumber(geo, "target_age_ms");

                List<ParsedLine> controlLines = lines.Where(line => line.Ev == "ui_control").ToList();
                Assert.Equal(3, controlLines.Count);
                Assert.Equal(
                    new[] { "Exposure slider", "Zoom 100%", "Contrast slider" },
                    controlLines.Select(line => line.Root.GetProperty("name").GetString()).ToArray());
                foreach (ParsedLine controlLine in controlLines)
                {
                    AssertHasProperties(controlLine.Root,
                        "reason", "name", "kind", "visible", "enabled", "x", "y", "w", "h",
                        "screen_x", "screen_y", "screen_w", "screen_h", "in_view",
                        "value", "min", "max");
                    Assert.Equal("unit-test", controlLine.Root.GetProperty("reason").GetString());
                    Assert.True(controlLine.Seq > geometryLine.Seq);
                }

                JsonElement sliderRoot = controlLines[0].Root;
                Assert.Equal("slider", sliderRoot.GetProperty("kind").GetString());
                Assert.True(sliderRoot.GetProperty("visible").GetBoolean());
                Assert.True(sliderRoot.GetProperty("enabled").GetBoolean());
                Assert.Equal(100.25, sliderRoot.GetProperty("x").GetDouble());
                Assert.Equal(50.5, sliderRoot.GetProperty("y").GetDouble());
                Assert.Equal(200.75, sliderRoot.GetProperty("w").GetDouble());
                Assert.Equal(24.5, sliderRoot.GetProperty("h").GetDouble());
                Assert.Equal(125.25, sliderRoot.GetProperty("screen_x").GetDouble());
                Assert.Equal(63.125, sliderRoot.GetProperty("screen_y").GetDouble());
                Assert.Equal(250.5, sliderRoot.GetProperty("screen_w").GetDouble());
                Assert.Equal(30.625, sliderRoot.GetProperty("screen_h").GetDouble());
                Assert.True(sliderRoot.GetProperty("in_view").GetBoolean());
                Assert.Equal(0.5, sliderRoot.GetProperty("value").GetDouble());
                Assert.Equal(-5.0, sliderRoot.GetProperty("min").GetDouble());
                Assert.Equal(5.0, sliderRoot.GetProperty("max").GetDouble());

                JsonElement buttonRoot = controlLines[1].Root;
                Assert.Equal("button", buttonRoot.GetProperty("kind").GetString());
                Assert.False(buttonRoot.GetProperty("enabled").GetBoolean());
                Assert.True(buttonRoot.GetProperty("in_view").GetBoolean());
                Assert.Equal(JsonValueKind.Null, buttonRoot.GetProperty("value").ValueKind);
                Assert.Equal(JsonValueKind.Null, buttonRoot.GetProperty("min").ValueKind);
                Assert.Equal(JsonValueKind.Null, buttonRoot.GetProperty("max").ValueKind);

                JsonElement hiddenRoot = controlLines[2].Root;
                Assert.False(hiddenRoot.GetProperty("visible").GetBoolean());
                Assert.False(hiddenRoot.GetProperty("enabled").GetBoolean());
                Assert.Equal(0.0, hiddenRoot.GetProperty("x").GetDouble());
                Assert.Equal(0.0, hiddenRoot.GetProperty("w").GetDouble());
                Assert.False(hiddenRoot.GetProperty("in_view").GetBoolean());
                Assert.Equal(JsonValueKind.Null, hiddenRoot.GetProperty("value").ValueKind);
            }
            finally
            {
                DeleteOwnedTempDirectory(root);
            }
        }

        // ---- apply lifecycle ---------------------------------------------------

        [Fact]
        public void ApplyLifecycle_PropagatesFrameIdentityTagGeometryAndDisplayState()
        {
            string root = NewTempRoot();
            try
            {
                using DiagCopy copy = DiagCopy.Load(root, cleanupDirectory: root);
                copy.Initialize();

                const ulong generation = 777001UL;
                const string path = ViewportDiagPaths.CpuRoiOverscan;
                object request = copy.New("RenderRequestInfo");
                copy.Set(request, "Generation", generation);
                copy.Set(request, "Path", path);
                copy.Set(request, "Role", "roi");
                copy.Set(request, "Interactive", true);
                copy.Set(request, "ViewOnly", false);
                copy.Set(request, "TargetWidth", 640);
                copy.Set(request, "TargetHeight", 480);
                copy.Set(request, "Zoom", 0.5);
                copy.Set(request, "CenterX", 2000.0);
                copy.Set(request, "CenterY", 1500.0);
                copy.Set(request, "RoiX", 100);
                copy.Set(request, "RoiY", 200);
                copy.Set(request, "RoiW", 320);
                copy.Set(request, "RoiH", 240);
                copy.Set(request, "RenderRoiX", 80);
                copy.Set(request, "RenderRoiY", 180);
                copy.Set(request, "RenderRoiW", 360);
                copy.Set(request, "RenderRoiH", 280);
                copy.Set(request, "Overscan", true);
                copy.Set(request, "SourceWidth", 6000);
                copy.Set(request, "SourceHeight", 4000);
                copy.Set(request, "ViewportWidth", 1600);
                copy.Set(request, "ViewportHeight", 1000);
                copy.Set(request, "DraftEdge", 768);
                copy.Call("RenderRequest", request);

                // The GPU host passes its transfer path; the tag stored by the
                // request must win on frame_ready and the apply events.
                long frameId = Convert.ToInt64(copy.Call(
                    "FrameReady", generation, "gpu_host_frame", "roi", 640, 480, 1228800, "cpu",
                    "two-pass", "vulkan", "Test GPU", true, 12.5));
                Assert.True(frameId > 0);

                double readyAt = Convert.ToDouble(copy.Call("NowMs"));
                object context = copy.New("FrameApplyContext",
                    generation, path, "roi", 640, 480, readyAt, true, "cpu");
                object display = copy.New("ApplyDisplayInfo");
                copy.Set(display, "Kind", "roi");
                copy.Set(display, "RoiX", 100);
                copy.Set(display, "RoiY", 200);
                copy.Set(display, "RoiW", 320);
                copy.Set(display, "RoiH", 240);
                copy.Set(display, "BitmapW", 640);
                copy.Set(display, "BitmapH", 480);
                copy.Set(display, "CurrentGen", (long)generation);
                copy.Set(display, "CurrentIsFit", false);
                copy.Set(display, "CurrentZoom", 0.5);
                copy.Set(display, "CurrentRoiX", 100);
                copy.Set(display, "CurrentRoiY", 200);
                copy.Set(display, "CurrentRoiW", 320);
                copy.Set(display, "CurrentRoiH", 240);

                Action apply = (Action)copy.Call(
                    "WrapFrameApply", (Action)(() =>
                    {
                        long bitmapStart = Convert.ToInt64(copy.Call("BeginBitmapWrite"));
                        copy.Call("EndBitmapWrite", bitmapStart);
                        copy.Call("NoteApplyDisplay", display);
                    }), context, "Default", 0)!;
                apply();

                copy.Shutdown("unit-test-end");
                List<ParsedLine> lines = copy.ReadLines();
                AssertContiguousSequence(lines);

                List<ParsedLine> frameLines = lines
                    .Where(line => line.Root.TryGetProperty("gen", out JsonElement gen) &&
                                   gen.ValueKind == JsonValueKind.Number &&
                                   gen.GetInt64() == (long)generation &&
                                   line.Ev != "target_change")
                    .ToList();
                Assert.Equal(
                    new[]
                    {
                        "render_request", "frame_ready", "apply_enqueue", "apply_begin",
                        "bitmap_write_begin", "bitmap_write_end", "apply_end",
                    },
                    frameLines.Select(line => line.Ev).ToArray());
                Assert.Equal(7, frameLines.Select(line => line.Seq).Distinct().Count());
                Assert.True(frameLines.Zip(frameLines.Skip(1), (a, b) => a.Seq < b.Seq).All(ok => ok));

                ParsedLine requestLine = frameLines[0];
                ParsedLine frameLine = frameLines[1];
                ParsedLine enqueueLine = frameLines[2];
                ParsedLine beginLine = frameLines[3];
                ParsedLine writeBeginLine = frameLines[4];
                ParsedLine writeEndLine = frameLines[5];
                ParsedLine endLine = frameLines[6];

                JsonElement req = requestLine.Root;
                AssertHasProperties(req,
                    "path", "mode", "role", "gen", "interactive", "view_only", "target_w", "target_h",
                    "zoom", "center_x", "center_y", "roi_x", "roi_y", "roi_w", "roi_h",
                    "render_roi_x", "render_roi_y", "render_roi_w", "render_roi_h", "overscan",
                    "src_w", "src_h", "viewport_w", "viewport_h", "draft_edge",
                    "target_t", "target_age_ms");
                Assert.Equal(path, req.GetProperty("path").GetString());
                Assert.Equal("roi", req.GetProperty("mode").GetString());
                Assert.Equal("roi", req.GetProperty("role").GetString());
                Assert.Equal(640, req.GetProperty("target_w").GetInt32());
                Assert.Equal(480, req.GetProperty("target_h").GetInt32());
                Assert.Equal(0.5, req.GetProperty("zoom").GetDouble());
                Assert.Equal(2000.0, req.GetProperty("center_x").GetDouble());
                Assert.Equal(1500.0, req.GetProperty("center_y").GetDouble());
                Assert.Equal(100, req.GetProperty("roi_x").GetInt32());
                Assert.Equal(200, req.GetProperty("roi_y").GetInt32());
                Assert.Equal(320, req.GetProperty("roi_w").GetInt32());
                Assert.Equal(240, req.GetProperty("roi_h").GetInt32());
                Assert.Equal(80, req.GetProperty("render_roi_x").GetInt32());
                Assert.Equal(180, req.GetProperty("render_roi_y").GetInt32());
                Assert.Equal(360, req.GetProperty("render_roi_w").GetInt32());
                Assert.Equal(280, req.GetProperty("render_roi_h").GetInt32());
                Assert.True(req.GetProperty("overscan").GetBoolean());
                Assert.Equal(6000, req.GetProperty("src_w").GetInt32());
                Assert.Equal(4000, req.GetProperty("src_h").GetInt32());
                Assert.Equal(1600, req.GetProperty("viewport_w").GetInt32());
                Assert.Equal(1000, req.GetProperty("viewport_h").GetInt32());
                Assert.Equal(768, req.GetProperty("draft_edge").GetInt32());
                Assert.True(req.GetProperty("interactive").GetBoolean());
                Assert.False(req.GetProperty("view_only").GetBoolean());
                AssertNonNegativeNumber(req, "target_t");
                AssertNonNegativeNumber(req, "target_age_ms");

                JsonElement ready = frameLine.Root;
                AssertHasProperties(ready,
                    "src", "path", "mode", "role", "frame_id", "gen", "w", "h", "bytes",
                    "gc_pause_ms", "gpu_mode", "backend", "adapter", "interactive", "render_ms",
                    "tagged", "req_seq", "request_t", "target_t", "target_age_ms",
                    "roi_x", "roi_y", "roi_w", "roi_h", "target_w", "target_h",
                    "zoom", "center_x", "center_y", "render_roi_x", "render_roi_y",
                    "render_roi_w", "render_roi_h", "overscan", "src_w", "src_h",
                    "viewport_w", "viewport_h", "draft_edge", "view_only");
                Assert.Equal("cpu", ready.GetProperty("src").GetString());
                Assert.Equal(path, ready.GetProperty("path").GetString());
                Assert.Equal("roi", ready.GetProperty("mode").GetString());
                Assert.Equal("roi", ready.GetProperty("role").GetString());
                Assert.Equal(frameId, ready.GetProperty("frame_id").GetInt64());
                Assert.Equal(640, ready.GetProperty("w").GetInt32());
                Assert.Equal(480, ready.GetProperty("h").GetInt32());
                Assert.Equal(1228800, ready.GetProperty("bytes").GetInt64());
                Assert.Equal("two-pass", ready.GetProperty("gpu_mode").GetString());
                Assert.Equal("vulkan", ready.GetProperty("backend").GetString());
                Assert.Equal("Test GPU", ready.GetProperty("adapter").GetString());
                Assert.True(ready.GetProperty("interactive").GetBoolean());
                Assert.Equal(12.5, ready.GetProperty("render_ms").GetDouble());
                Assert.True(ready.GetProperty("tagged").GetBoolean());
                Assert.Equal(requestLine.Seq, ready.GetProperty("req_seq").GetInt64());
                Assert.Equal(req.GetProperty("t").GetDouble(), ready.GetProperty("request_t").GetDouble());
                Assert.Equal(req.GetProperty("target_t").GetDouble(), ready.GetProperty("target_t").GetDouble());
                Assert.Equal(100, ready.GetProperty("roi_x").GetInt32());
                Assert.Equal(200, ready.GetProperty("roi_y").GetInt32());
                Assert.Equal(320, ready.GetProperty("roi_w").GetInt32());
                Assert.Equal(240, ready.GetProperty("roi_h").GetInt32());
                Assert.Equal(80, ready.GetProperty("render_roi_x").GetInt32());
                Assert.Equal(360, ready.GetProperty("render_roi_w").GetInt32());
                Assert.True(ready.GetProperty("overscan").GetBoolean());
                Assert.Equal(768, ready.GetProperty("draft_edge").GetInt32());
                AssertNonNegativeNumber(ready, "gc_pause_ms");
                AssertNonNegativeNumber(ready, "target_age_ms");

                JsonElement enqueue = enqueueLine.Root;
                long applySeq = enqueue.GetProperty("apply_seq").GetInt64();
                Assert.True(applySeq > 0);
                Assert.Equal(frameId, enqueue.GetProperty("frame_id").GetInt64());
                Assert.Equal(path, enqueue.GetProperty("path").GetString());
                Assert.Equal("roi", enqueue.GetProperty("mode").GetString());
                Assert.Equal("roi", enqueue.GetProperty("role").GetString());
                Assert.Equal("Default", enqueue.GetProperty("priority").GetString());
                Assert.Equal(0, enqueue.GetProperty("priority_value").GetInt32());
                Assert.True(enqueue.GetProperty("tagged").GetBoolean());
                Assert.Equal(requestLine.Seq, enqueue.GetProperty("req_seq").GetInt64());
                AssertNonNegativeNumber(enqueue, "since_ready_ms");
                Assert.Equal(req.GetProperty("target_t").GetDouble(), enqueue.GetProperty("target_t").GetDouble());

                JsonElement begin = beginLine.Root;
                AssertHasProperties(begin,
                    "apply_seq", "frame_id", "gen", "path", "mode", "role", "w", "h",
                    "queue_ms", "since_ready_ms", "priority", "priority_value", "tick_seq",
                    "tagged", "req_seq", "request_t", "target_t", "target_age_ms",
                    "roi_x", "roi_y", "roi_w", "roi_h", "render_roi_x", "render_roi_y",
                    "render_roi_w", "render_roi_h", "overscan", "view_only");
                Assert.Equal(applySeq, begin.GetProperty("apply_seq").GetInt64());
                Assert.Equal(frameId, begin.GetProperty("frame_id").GetInt64());
                Assert.Equal(0L, begin.GetProperty("tick_seq").GetInt64());
                Assert.True(begin.GetProperty("tagged").GetBoolean());
                Assert.Equal(requestLine.Seq, begin.GetProperty("req_seq").GetInt64());
                AssertNonNegativeNumber(begin, "queue_ms");
                AssertNonNegativeNumber(begin, "since_ready_ms");

                JsonElement writeBegin = writeBeginLine.Root;
                AssertHasProperties(writeBegin, "apply_seq", "frame_id", "gen", "path", "role", "w", "h");
                Assert.Equal(applySeq, writeBegin.GetProperty("apply_seq").GetInt64());
                Assert.Equal(frameId, writeBegin.GetProperty("frame_id").GetInt64());
                Assert.Equal(path, writeBegin.GetProperty("path").GetString());
                Assert.Equal("roi", writeBegin.GetProperty("role").GetString());

                JsonElement writeEnd = writeEndLine.Root;
                AssertHasProperties(writeEnd, "apply_seq", "frame_id", "gen", "path", "role", "ms", "slow");
                Assert.Equal(applySeq, writeEnd.GetProperty("apply_seq").GetInt64());
                AssertNonNegativeNumber(writeEnd, "ms");

                JsonElement end = endLine.Root;
                AssertHasProperties(end,
                    "apply_seq", "frame_id", "gen", "path", "mode", "role", "w", "h",
                    "accepted", "result", "drop_reason", "stale", "stale_reason",
                    "apply_ms", "queue_ms", "bitmap_write_ms", "since_ready_ms", "tick_seq",
                    "priority", "priority_value", "alloc_bytes", "gc_pause_ms",
                    "stage_scale", "stage_pan_x", "stage_pan_y", "target_t", "target_age_ms", "slow",
                    "tagged", "req_seq", "request_t", "roi_x", "roi_y", "roi_w", "roi_h",
                    "render_roi_x", "render_roi_y", "render_roi_w", "render_roi_h", "overscan",
                    "target_w", "target_h", "zoom", "center_x", "center_y",
                    "src_w", "src_h", "viewport_w", "viewport_h", "draft_edge", "interactive", "view_only",
                    "display_kind", "display_roi_valid", "display_roi_x", "display_roi_y",
                    "display_roi_w", "display_roi_h", "display_bitmap_w", "display_bitmap_h",
                    "target_gen", "target_is_fit", "target_zoom",
                    "target_roi_x", "target_roi_y", "target_roi_w", "target_roi_h", "cur_alloc_bytes");
                Assert.Equal(applySeq, end.GetProperty("apply_seq").GetInt64());
                Assert.Equal(frameId, end.GetProperty("frame_id").GetInt64());
                Assert.Equal(path, end.GetProperty("path").GetString());
                Assert.Equal("roi", end.GetProperty("mode").GetString());
                Assert.Equal("roi", end.GetProperty("role").GetString());
                Assert.True(end.GetProperty("accepted").GetBoolean());
                Assert.Equal("applied", end.GetProperty("result").GetString());
                Assert.Equal(JsonValueKind.Null, end.GetProperty("drop_reason").ValueKind);
                Assert.False(end.GetProperty("stale").GetBoolean());
                Assert.Equal(JsonValueKind.Null, end.GetProperty("stale_reason").ValueKind);
                AssertNonNegativeNumber(end, "apply_ms");
                AssertNonNegativeNumber(end, "queue_ms");
                AssertNonNegativeNumber(end, "bitmap_write_ms");
                AssertNonNegativeNumber(end, "since_ready_ms");
                AssertNonNegativeNumber(end, "alloc_bytes");
                AssertNonNegativeNumber(end, "gc_pause_ms");
                AssertNonNegativeNumber(end, "target_t");
                AssertNonNegativeNumber(end, "target_age_ms");
                AssertNonNegativeNumber(end, "cur_alloc_bytes");
                Assert.Equal(0L, end.GetProperty("tick_seq").GetInt64());
                Assert.Equal("Default", end.GetProperty("priority").GetString());
                Assert.Equal(0, end.GetProperty("priority_value").GetInt32());
                Assert.Equal(1.0, end.GetProperty("stage_scale").GetDouble());
                Assert.Equal(0.0, end.GetProperty("stage_pan_x").GetDouble());
                Assert.Equal(0.0, end.GetProperty("stage_pan_y").GetDouble());
                Assert.True(end.GetProperty("tagged").GetBoolean());
                Assert.Equal(requestLine.Seq, end.GetProperty("req_seq").GetInt64());
                Assert.Equal("roi", end.GetProperty("display_kind").GetString());
                Assert.True(end.GetProperty("display_roi_valid").GetBoolean());
                Assert.Equal(100, end.GetProperty("display_roi_x").GetInt32());
                Assert.Equal(200, end.GetProperty("display_roi_y").GetInt32());
                Assert.Equal(320, end.GetProperty("display_roi_w").GetInt32());
                Assert.Equal(240, end.GetProperty("display_roi_h").GetInt32());
                Assert.Equal(640, end.GetProperty("display_bitmap_w").GetInt32());
                Assert.Equal(480, end.GetProperty("display_bitmap_h").GetInt32());
                Assert.Equal((long)generation, end.GetProperty("target_gen").GetInt64());
                Assert.False(end.GetProperty("target_is_fit").GetBoolean());
                Assert.Equal(0.5, end.GetProperty("target_zoom").GetDouble());
                Assert.Equal(100, end.GetProperty("target_roi_x").GetInt32());
                Assert.Equal(200, end.GetProperty("target_roi_y").GetInt32());
                Assert.Equal(320, end.GetProperty("target_roi_w").GetInt32());
                Assert.Equal(240, end.GetProperty("target_roi_h").GetInt32());
            }
            finally
            {
                DeleteOwnedTempDirectory(root);
            }
        }

        [Fact]
        public void ApplyEnd_ReportsDroppedFrame_AndStaleAcceptedGenerationMismatch()
        {
            string root = NewTempRoot();
            try
            {
                using DiagCopy copy = DiagCopy.Load(root, cleanupDirectory: root);
                copy.Initialize();

                const ulong droppedGen = 777101UL;
                copy.Call("RenderRequest", NewRenderRequest(copy, droppedGen, "cpu_fit", "fit"));
                copy.Call("FrameReady", droppedGen, "cpu_fit", "fit", 640, 480, 1228800, "cpu",
                    null, null, null, null, -1.0);
                object dropContext = copy.New("FrameApplyContext",
                    droppedGen, "cpu_fit", "fit", 640, 480,
                    Convert.ToDouble(copy.Call("NowMs")), false, "cpu");
                Action dropApply = (Action)copy.Call(
                    "WrapFrameApply",
                    (Action)(() => copy.Call("MarkApplyDropped", "generation_changed")),
                    dropContext, "Default", 0)!;
                dropApply();

                const ulong staleGen = 777102UL;
                copy.Call("RenderRequest", NewRenderRequest(copy, staleGen, "cpu_fit", "fit"));
                copy.Call("FrameReady", staleGen, "cpu_fit", "fit", 640, 480, 1228800, "cpu",
                    null, null, null, null, -1.0);
                object staleContext = copy.New("FrameApplyContext",
                    staleGen, "cpu_fit", "fit", 640, 480,
                    Convert.ToDouble(copy.Call("NowMs")), false, "cpu");
                object staleDisplay = copy.New("ApplyDisplayInfo");
                copy.Set(staleDisplay, "Kind", "fit");
                copy.Set(staleDisplay, "BitmapW", 640);
                copy.Set(staleDisplay, "BitmapH", 480);
                copy.Set(staleDisplay, "CurrentGen", (long)(staleGen - 1));
                copy.Set(staleDisplay, "CurrentIsFit", true);
                Action staleApply = (Action)copy.Call(
                    "WrapFrameApply",
                    (Action)(() => copy.Call("NoteApplyDisplay", staleDisplay)),
                    staleContext, "Default", 0)!;
                staleApply();

                copy.Shutdown("unit-test-end");
                List<ParsedLine> lines = copy.ReadLines();
                AssertContiguousSequence(lines);

                List<ParsedLine> ends = lines.Where(line => line.Ev == "apply_end").ToList();
                Assert.Equal(2, ends.Count);

                JsonElement dropped = ends[0].Root;
                Assert.False(dropped.GetProperty("accepted").GetBoolean());
                Assert.Equal("dropped", dropped.GetProperty("result").GetString());
                Assert.Equal("generation_changed", dropped.GetProperty("drop_reason").GetString());
                Assert.True(dropped.GetProperty("stale").GetBoolean());
                Assert.Equal("generation_changed", dropped.GetProperty("stale_reason").GetString());
                Assert.False(dropped.TryGetProperty("display_kind", out _),
                    "a dropped apply never reached NoteApplyDisplay; display fields stay absent");

                JsonElement stale = ends[1].Root;
                Assert.True(stale.GetProperty("accepted").GetBoolean());
                Assert.Equal("applied", stale.GetProperty("result").GetString());
                Assert.Equal(JsonValueKind.Null, stale.GetProperty("drop_reason").ValueKind);
                Assert.True(stale.GetProperty("stale").GetBoolean());
                Assert.Equal("gen_mismatch", stale.GetProperty("stale_reason").GetString());
                Assert.Equal((long)(staleGen - 1), stale.GetProperty("target_gen").GetInt64());
            }
            finally
            {
                DeleteOwnedTempDirectory(root);
            }
        }

        // ---- pointer / edit / remaining events --------------------------------

        [Fact]
        public void PointerMove_SerializesSegmentsPanStateAndSliderGeometry()
        {
            string root = NewTempRoot();
            try
            {
                using DiagCopy copy = DiagCopy.Load(root, cleanupDirectory: root);
                copy.Initialize();

                object scope = copy.Call("BeginPointerMove", 0L)!;
                copy.Set(scope, "Kind", "slider");
                copy.Set(scope, "X", 12.5);
                copy.Set(scope, "Y", 13.5);
                copy.Set(scope, "Vx", 1.5);
                copy.Set(scope, "Vy", 2.5);
                copy.Set(scope, "Source", "pointer");
                copy.Set(scope, "PointerType", "mouse");
                copy.Set(scope, "PointerId", 1);
                copy.Set(scope, "Handled", true);
                copy.Set(scope, "ButtonDown", true);
                copy.Set(scope, "PanDown", false);
                copy.Set(scope, "Panning", true);
                copy.Set(scope, "PanX", 40.0);
                copy.Set(scope, "PanY", -25.0);
                copy.Set(scope, "Zoom", 0.5);
                copy.Set(scope, "AppliedScale", 0.25);
                copy.Set(scope, "IsFit", false);
                copy.Set(scope, "RoiX", 10);
                copy.Set(scope, "RoiY", 20);
                copy.Set(scope, "RoiW", 30);
                copy.Set(scope, "RoiH", 40);
                copy.Set(scope, "TunnelMs", 1.5);
                copy.Set(scope, "BubbleMs", 2.5);
                copy.Set(scope, "AllocBefore", 100L);
                copy.Set(scope, "AllocAfter", 180L);
                copy.Set(scope, "PropertyChangedCount", 2);
                copy.Set(scope, "PropertyChangedMs", 1.25);
                copy.Set(scope, "EditParamCount", 1);
                copy.Set(scope, "EditParamMs", 0.75);
                copy.Set(scope, "LayoutPassBefore", 3);
                copy.Set(scope, "LayoutPassAfter", 4);
                copy.Set(scope, "LayoutMs", 0.5);
                copy.Set(scope, "HasSlider", true);
                copy.Set(scope, "SliderName", "Exposure slider");
                copy.Set(scope, "SliderValue", 0.5);
                copy.Set(scope, "SliderValueStart", 0.25);
                copy.Set(scope, "SliderValueEnd", 0.75);
                copy.Set(scope, "SliderMin", -5.0);
                copy.Set(scope, "SliderMax", 5.0);
                copy.Set(scope, "SliderDipX", 100.5);
                copy.Set(scope, "SliderDipY", 200.5);
                copy.Set(scope, "SliderDipW", 180.25);
                copy.Set(scope, "SliderDipH", 24.5);
                copy.Call("EndPointerMove", scope);

                // A second, non-slider move proves the nullable slider fields.
                object pan = copy.Call("BeginPointerMove", 0L)!;
                copy.Set(pan, "Kind", "pan");
                copy.Call("EndPointerMove", pan);

                copy.Shutdown("unit-test-end");
                List<ParsedLine> lines = copy.ReadLines();
                AssertContiguousSequence(lines);
                List<ParsedLine> moves = lines.Where(line => line.Ev == "pointer_move").ToList();
                Assert.Equal(2, moves.Count);

                JsonElement first = moves[0].Root;
                AssertHasProperties(first,
                    "kind", "x", "y", "vx", "vy", "src", "pointer_type", "pointer_id", "handled",
                    "button_down", "t_tunnel", "t_bubble", "dt_ms", "total_ms", "alloc_bytes",
                    "apply_matrix_ms", "overlay_ms", "roi_ms", "property_changed_ms", "property_changed_n",
                    "edit_param_ms", "edit_param_n", "layout_passes", "layout_ms",
                    "pan_down", "panning", "pan_x", "pan_y", "zoom", "is_fit", "applied_scale",
                    "roi_x", "roi_y", "roi_w", "roi_h", "has_slider", "slider_name",
                    "slider_value_start", "slider_value_end", "slider_min", "slider_max",
                    "slider_dip_x", "slider_dip_y", "slider_dip_w", "slider_dip_h",
                    "target_t", "target_age_ms", "slow");
                Assert.Equal("slider", first.GetProperty("kind").GetString());
                Assert.Equal(12.5, first.GetProperty("x").GetDouble());
                Assert.Equal(13.5, first.GetProperty("y").GetDouble());
                Assert.Equal(1.5, first.GetProperty("vx").GetDouble());
                Assert.Equal(2.5, first.GetProperty("vy").GetDouble());
                Assert.Equal("pointer", first.GetProperty("src").GetString());
                Assert.Equal("mouse", first.GetProperty("pointer_type").GetString());
                Assert.Equal(1, first.GetProperty("pointer_id").GetInt32());
                Assert.True(first.GetProperty("handled").GetBoolean());
                Assert.True(first.GetProperty("button_down").GetBoolean());
                Assert.Equal(1.5, first.GetProperty("t_tunnel").GetDouble());
                Assert.Equal(2.5, first.GetProperty("t_bubble").GetDouble());
                Assert.Equal(JsonValueKind.Null, first.GetProperty("dt_ms").ValueKind);
                Assert.Equal(80.0, first.GetProperty("alloc_bytes").GetDouble());
                Assert.Equal(2, first.GetProperty("property_changed_n").GetInt32());
                Assert.Equal(1, first.GetProperty("edit_param_n").GetInt32());
                Assert.Equal(1, first.GetProperty("layout_passes").GetInt32());
                Assert.Equal(0.5, first.GetProperty("layout_ms").GetDouble());
                Assert.False(first.GetProperty("pan_down").GetBoolean());
                Assert.True(first.GetProperty("panning").GetBoolean());
                Assert.Equal(40.0, first.GetProperty("pan_x").GetDouble());
                Assert.Equal(-25.0, first.GetProperty("pan_y").GetDouble());
                Assert.Equal(0.5, first.GetProperty("zoom").GetDouble());
                Assert.False(first.GetProperty("is_fit").GetBoolean());
                Assert.Equal(0.25, first.GetProperty("applied_scale").GetDouble());
                Assert.Equal(10, first.GetProperty("roi_x").GetInt32());
                Assert.Equal(20, first.GetProperty("roi_y").GetInt32());
                Assert.Equal(30, first.GetProperty("roi_w").GetInt32());
                Assert.Equal(40, first.GetProperty("roi_h").GetInt32());
                Assert.True(first.GetProperty("has_slider").GetBoolean());
                Assert.Equal("Exposure slider", first.GetProperty("slider_name").GetString());
                Assert.Equal(0.25, first.GetProperty("slider_value_start").GetDouble());
                Assert.Equal(0.75, first.GetProperty("slider_value_end").GetDouble());
                Assert.Equal(-5.0, first.GetProperty("slider_min").GetDouble());
                Assert.Equal(5.0, first.GetProperty("slider_max").GetDouble());
                Assert.Equal(100.5, first.GetProperty("slider_dip_x").GetDouble());
                Assert.Equal(200.5, first.GetProperty("slider_dip_y").GetDouble());
                Assert.Equal(180.25, first.GetProperty("slider_dip_w").GetDouble());
                Assert.Equal(24.5, first.GetProperty("slider_dip_h").GetDouble());
                AssertNonNegativeNumber(first, "total_ms");
                AssertNonNegativeNumber(first, "target_age_ms");
                Assert.Contains(
                    first.GetProperty("slow").ValueKind,
                    new[] { JsonValueKind.True, JsonValueKind.False });

                JsonElement second = moves[1].Root;
                Assert.Equal("pan", second.GetProperty("kind").GetString());
                Assert.False(second.GetProperty("has_slider").GetBoolean());
                Assert.Equal(JsonValueKind.Null, second.GetProperty("slider_name").ValueKind);
                Assert.Equal(JsonValueKind.Null, second.GetProperty("slider_value_start").ValueKind);
                Assert.Equal(JsonValueKind.Null, second.GetProperty("slider_value_end").ValueKind);
                Assert.Equal(JsonValueKind.Null, second.GetProperty("slider_min").ValueKind);
                Assert.Equal(JsonValueKind.Null, second.GetProperty("slider_max").ValueKind);
                Assert.Equal(JsonValueKind.Null, second.GetProperty("slider_dip_x").ValueKind);
                Assert.Equal(JsonValueKind.Null, second.GetProperty("slider_dip_w").ValueKind);
                AssertNonNegativeNumber(second, "dt_ms");
            }
            finally
            {
                DeleteOwnedTempDirectory(root);
            }
        }

        [Fact]
        public void EditParam_RecordsTargetChangeBeforeTheEdit_WithOldNewValuesAndSegments()
        {
            string root = NewTempRoot();
            try
            {
                using DiagCopy copy = DiagCopy.Load(root, cleanupDirectory: root);
                copy.Initialize();
                copy.Call("EditParam", "a.raw", "ExposureEv", 0.5, 0.75,
                    Stopwatch.GetTimestamp(), 0.1, 0.2, 0.3, 0.4, true, 10L, 11L, true, 128L);
                copy.Shutdown("unit-test-end");
                List<ParsedLine> lines = copy.ReadLines();
                AssertContiguousSequence(lines);

                ParsedLine target = lines.Single(line => line.Ev == "target_change");
                ParsedLine edit = lines.Single(line => line.Ev == "edit_param");
                Assert.Equal(target.Seq + 1, edit.Seq);
                Assert.Equal("edit_param", target.Root.GetProperty("source").GetString());
                Assert.Equal("ExposureEv", target.Root.GetProperty("detail").GetString());
                AssertHasProperties(target.Root,
                    "target_t", "target_age_ms", "gen", "is_fit", "zoom",
                    "roi_x", "roi_y", "roi_w", "roi_h", "stage_scale", "stage_pan_x", "stage_pan_y");
                Assert.Equal(target.Root.GetProperty("target_t").GetDouble(),
                    edit.Root.GetProperty("target_t").GetDouble());

                JsonElement e = edit.Root;
                AssertHasProperties(e,
                    "name", "value_old", "value_new", "file", "gen_before", "gen_after",
                    "explicit_drag", "has_selected_photo", "ms", "undo_ms", "notify_ms",
                    "schedule_ms", "autosync_ms", "alloc_bytes", "target_t", "target_age_ms", "slow");
                Assert.Equal("ExposureEv", e.GetProperty("name").GetString());
                Assert.Equal(0.5, e.GetProperty("value_old").GetDouble());
                Assert.Equal(0.75, e.GetProperty("value_new").GetDouble());
                Assert.Equal("a.raw", e.GetProperty("file").GetString());
                Assert.Equal(10, e.GetProperty("gen_before").GetInt64());
                Assert.Equal(11, e.GetProperty("gen_after").GetInt64());
                Assert.True(e.GetProperty("explicit_drag").GetBoolean());
                Assert.True(e.GetProperty("has_selected_photo").GetBoolean());
                Assert.Equal(0.1, e.GetProperty("undo_ms").GetDouble());
                Assert.Equal(0.2, e.GetProperty("notify_ms").GetDouble());
                Assert.Equal(0.3, e.GetProperty("schedule_ms").GetDouble());
                Assert.Equal(0.4, e.GetProperty("autosync_ms").GetDouble());
                Assert.Equal(128, e.GetProperty("alloc_bytes").GetInt64());
                AssertNonNegativeNumber(e, "ms");
                AssertNonNegativeNumber(e, "target_age_ms");
            }
            finally
            {
                DeleteOwnedTempDirectory(root);
            }
        }

        [Fact]
        public void OtherEvents_UseCanonicalEnvelopeAndDocumentedFields()
        {
            string root = NewTempRoot();
            try
            {
                using DiagCopy copy = DiagCopy.Load(root, cleanupDirectory: root);
                copy.Initialize();
                const ulong generation = 888001UL;
                long gen = (long)generation;

                copy.Call("GpuDraw", generation, "fit", 640, 480, 0.5, 2000.0, 1500.0,
                    6000, 4000, "single", "vulkan", "Test GPU", 3.5, true);
                copy.Call("FitCacheApplied", generation, "fit-key", 640, 480);
                copy.Call("StatusChange", "host", "CPU: old", "CPU: new", gen, "a.raw");
                copy.Call("StatusChange", "timing", (object?)null, "GPU 12.3 ms", gen, (object?)null);
                copy.Call("InteractiveEdit", true, 0.5, true, gen, "a.raw");
                copy.Call("ViewportRoi", 0, 0, 320, 240, 0, 0, 0, 0, true, false, false, true,
                    "scheduled_roi_refresh");
                copy.Call("RoiRefreshSchedule", gen, true, false, 50, false, false, 0, 0, 320, 240,
                    false, true);
                copy.Call("OpenEditorEvent", new List<string> { "a.raw", "b.raw" }, true, "opened", "unit");
                copy.Call("ViewAttach", true, 1.25, false, true, "unit");
                copy.Call("MarkerWarn", "unit_warning", "detail");
                copy.Shutdown("unit-test-end");
                List<ParsedLine> lines = copy.ReadLines();
                AssertContiguousSequence(lines);

                JsonElement gpu = lines.Single(line => line.Ev == "gpu_draw").Root;
                AssertHasProperties(gpu,
                    "role", "mode", "gen", "target_w", "target_h", "zoom", "center_x", "center_y",
                    "src_w", "src_h", "gpu_mode", "backend", "adapter", "draw_ms", "interactive", "warm_reuse");
                Assert.Equal("fit", gpu.GetProperty("mode").GetString());
                Assert.Equal(gen, gpu.GetProperty("gen").GetInt64());
                Assert.Equal("single", gpu.GetProperty("gpu_mode").GetString());
                Assert.Equal("vulkan", gpu.GetProperty("backend").GetString());
                Assert.Equal("Test GPU", gpu.GetProperty("adapter").GetString());
                Assert.Equal(3.5, gpu.GetProperty("draw_ms").GetDouble());
                Assert.True(gpu.GetProperty("interactive").GetBoolean());
                Assert.True(gpu.GetProperty("warm_reuse").GetBoolean());

                JsonElement cache = lines.Single(line => line.Ev == "fit_cache_apply").Root;
                AssertHasProperties(cache,
                    "frame_id", "gen", "path", "mode", "role", "w", "h", "accepted", "stale",
                    "tick_seq", "target_t", "target_age_ms", "stage_scale", "stage_pan_x", "stage_pan_y",
                    "display_bitmap_w", "display_bitmap_h", "cache_key");
                Assert.Equal(ViewportDiagPaths.FitCache, cache.GetProperty("path").GetString());
                Assert.Equal("fit", cache.GetProperty("mode").GetString());
                Assert.True(cache.GetProperty("accepted").GetBoolean());
                Assert.False(cache.GetProperty("stale").GetBoolean());
                Assert.Equal("fit-key", cache.GetProperty("cache_key").GetString());
                Assert.Equal(640, cache.GetProperty("display_bitmap_w").GetInt32());

                List<ParsedLine> statuses = lines.Where(line => line.Ev == "status_change").ToList();
                Assert.Equal(2, statuses.Count);
                Assert.Equal("host", statuses[0].Root.GetProperty("field").GetString());
                Assert.Equal("CPU: old", statuses[0].Root.GetProperty("old").GetString());
                Assert.Equal("CPU: new", statuses[0].Root.GetProperty("text").GetString());
                Assert.Equal("a.raw", statuses[0].Root.GetProperty("file").GetString());
                Assert.Equal("timing", statuses[1].Root.GetProperty("field").GetString());
                Assert.Equal(JsonValueKind.Null, statuses[1].Root.GetProperty("old").ValueKind);
                Assert.Equal("GPU 12.3 ms", statuses[1].Root.GetProperty("text").GetString());
                Assert.Equal(JsonValueKind.Null, statuses[1].Root.GetProperty("file").ValueKind);

                JsonElement interactive = lines.Single(line => line.Ev == "interactive_edit").Root;
                Assert.True(interactive.GetProperty("active").GetBoolean());
                Assert.Equal(0.5, interactive.GetProperty("zoom").GetDouble());
                Assert.True(interactive.GetProperty("is_fit").GetBoolean());
                Assert.Equal("a.raw", interactive.GetProperty("file").GetString());

                JsonElement roi = lines.Single(line => line.Ev == "viewport_roi").Root;
                AssertHasProperties(roi,
                    "x", "y", "w", "h", "old_x", "old_y", "old_w", "old_h", "changed",
                    "is_fit", "is_crop", "has_full_raw", "effect", "target_t", "target_age_ms");
                Assert.Equal(320, roi.GetProperty("w").GetInt32());
                Assert.Equal(240, roi.GetProperty("h").GetInt32());
                Assert.True(roi.GetProperty("changed").GetBoolean());
                Assert.True(roi.GetProperty("has_full_raw").GetBoolean());
                Assert.Equal("scheduled_roi_refresh", roi.GetProperty("effect").GetString());

                JsonElement schedule = lines.Single(line => line.Ev == "roi_refresh_schedule").Root;
                AssertHasProperties(schedule,
                    "gen", "host_can_draw", "covered", "delay_ms", "in_flight", "pending_set",
                    "roi_x", "roi_y", "roi_w", "roi_h", "view_only", "allow_overscan");
                Assert.Equal(50, schedule.GetProperty("delay_ms").GetInt32());
                Assert.True(schedule.GetProperty("host_can_draw").GetBoolean());
                Assert.True(schedule.GetProperty("allow_overscan").GetBoolean());

                JsonElement open = lines.Single(line => line.Ev == "open_editor").Root;
                AssertHasProperties(open, "requested", "result", "file_count", "first_file", "detail");
                Assert.True(open.GetProperty("requested").GetBoolean());
                Assert.Equal("opened", open.GetProperty("result").GetString());
                Assert.Equal(2, open.GetProperty("file_count").GetInt32());
                Assert.Equal("a.raw", open.GetProperty("first_file").GetString());
                Assert.Equal("unit", open.GetProperty("detail").GetString());

                JsonElement attach = lines.Single(line => line.Ev == "view_attach").Root;
                AssertHasProperties(attach, "attached", "scaling", "fps_overlay", "layout_diag", "detail");
                Assert.True(attach.GetProperty("attached").GetBoolean());
                Assert.Equal(1.25, attach.GetProperty("scaling").GetDouble());
                Assert.False(attach.GetProperty("fps_overlay").GetBoolean());
                Assert.True(attach.GetProperty("layout_diag").GetBoolean());

                JsonElement warn = lines.Single(line => line.Ev == "diag_warn").Root;
                Assert.Equal("unit_warning", warn.GetProperty("reason").GetString());
                Assert.Equal("detail", warn.GetProperty("detail").GetString());
            }
            finally
            {
                DeleteOwnedTempDirectory(root);
            }
        }
    }
}

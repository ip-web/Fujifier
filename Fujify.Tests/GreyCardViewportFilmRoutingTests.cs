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
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// S48 Stage 1: the film's path choice at the host. The GPU film stage
    /// draws in pass A now, so auto and gpu route an acting film through
    /// the viewport while <c>FUJIFY_VIEWPORT_FILM=cpu</c> keeps it on the
    /// CPU finish (the reference implementation); a neutral film needs no
    /// stage on any path, and the C# neutral test is stricter than the
    /// native plan, so a zero-amount film with moved shaping fields is still
    /// gated. The host test uses the fake ABI and engine seams of the
    /// existing routing tests, so every assertion is deterministic and
    /// headless.
    /// </summary>
    [Trait("Category", "Fast")]
    public class GreyCardViewportFilmRoutingTests
    {
        private static GreyCardNative.GreyCardViewportPlan Plan() =>
            new(GreyCardNative.GreyCardViewportMode.SinglePass, 100, 80, 1600, 1280,
                GreyCardNative.GreyCardViewportIntermediate.None, 0UL, "test reason");

        private sealed class FakeApi : IGreyCardViewportApi
        {
            public readonly GreyCardNative.GreyCardViewportAdapter Adapter =
                new(true, "Fake GPU", GreyCardNative.GreyCardViewportBackend.Vulkan,
                    GreyCardNative.GreyCardViewportAdapterType.Discrete,
                    16384, 2048, 1UL << 30, 8, 8, 65536,
                    true, true, true, true, true, true);

            public int CreateCalls;
            public int DestroyCalls;
            public int PlanCalls;
            public int SetSourceCalls;
            public int SetViewCalls;
            public int RenderCalls;
            public int LastTargetWidth;
            public int LastTargetHeight;

            private int _nextHandle = 100;

            public GreyCardNative.GreyCardViewportAdapter? QueryViewportAdapter() => Adapter;

            public GreyCardNative.GreyCardViewportPlan? PlanViewport(
                uint sourceWidth, uint sourceHeight, uint maxEdge, uint flags)
            {
                PlanCalls++;
                return Plan();
            }

            public int Create(IntPtr engine, uint mode, out IntPtr viewport, out string error)
            {
                CreateCalls++;
                error = string.Empty;
                viewport = (IntPtr)Interlocked.Increment(ref _nextHandle);
                return GreyCardNative.Ok;
            }

            public void Destroy(IntPtr viewport) => DestroyCalls++;

            public bool SetSource(IntPtr viewport, float[] rgb, int width, int height, out string error)
            {
                SetSourceCalls++;
                error = string.Empty;
                return true;
            }

            public bool SetView(IntPtr viewport, int targetWidth, int targetHeight, float zoom,
                float centerX, float centerY, out string error)
            {
                SetViewCalls++;
                LastTargetWidth = targetWidth;
                LastTargetHeight = targetHeight;
                error = string.Empty;
                return true;
            }

            public int Render(IntPtr viewport, IntPtr engine, byte[] rgba, out int width, out int height,
                long readbackBytes, out string error)
            {
                RenderCalls++;
                width = LastTargetWidth;
                height = LastTargetHeight;
                error = string.Empty;
                return GreyCardNative.Ok;
            }

            public long QueryMemory(IntPtr viewport) => 0;
        }

        private sealed class FakeEngine : IViewportHostEngine
        {
            public IntPtr Handle => (IntPtr)7;
            public bool HasMasks => false;
            public int ReadCalls;

            public void PrepareEdit(RawEditParameters edit, float baseLiftEv, float frameAspect)
            {
            }

            public float[]? ReadDevelopedWorkingPicture(
                IntPtr imageHandle, int displayWidth, int displayHeight,
                out int width, out int height, out string? error)
            {
                ReadCalls++;
                width = Math.Max(1, displayWidth);
                height = Math.Max(1, displayHeight);
                error = null;
                var rgb = new float[width * height * 3];
                for (int i = 0; i < rgb.Length; i++) rgb[i] = 0.25f;
                return rgb;
            }

            public ViewportFrameOutcome RenderViewportFrame(
                IGreyCardViewportApi api, IntPtr viewport,
                RawEditParameters edit, float baseLiftEv, float frameAspect,
                int targetWidth, int targetHeight, float zoom, float centerX, float centerY,
                byte[] rgba, long readbackBytes)
            {
                if (!api.SetView(viewport, targetWidth, targetHeight, zoom, centerX, centerY,
                        out string viewError))
                {
                    return new ViewportFrameOutcome(GreyCardNative.Ok, 0, 0, viewError, true);
                }
                int code = api.Render(viewport, Handle, rgba, out int width, out int height,
                    readbackBytes, out string renderError);
                return new ViewportFrameOutcome(code, width, height, renderError, false);
            }
        }

        private static (GreyCardViewportHost Host, FakeApi Api, FakeEngine Engine) Create()
        {
            var api = new FakeApi();
            var engine = new FakeEngine();
            return (new GreyCardViewportHost(
                api, engine, preferTwoPass: false, ViewportRenderingPreference.Gpu), api, engine);
        }

        private static ViewportHostRequest Request(
            RawEditParameters? edit = null,
            ulong generation = 1,
            ViewportHostRole role = ViewportHostRole.Fit,
            int targetWidth = 50,
            int targetHeight = 40,
            int sourceWidth = 100,
            int sourceHeight = 80,
            string identity = "image-a")
        {
            return new ViewportHostRequest(
                (IntPtr)1, identity, sourceWidth, sourceHeight,
                edit ?? new RawEditParameters(), 0f, targetWidth, targetHeight,
                0.5f, sourceWidth / 2f, sourceHeight / 2f, generation, role, identity);
        }

        /// <summary>Warms the requested viewport through the background
        /// warm and returns the steady GPU frame.</summary>
        private static async Task<ViewportHostResult> WarmAsync(
            GreyCardViewportHost host, ViewportHostRequest request)
        {
            for (int i = 0; i < 4; i++)
            {
                ViewportHostResult result = await host.RenderAsync(request, CancellationToken.None);
                if (!result.Warming) return result;
                host.WarmInBackground(request);
                await host.WaitForWarmAsync();
            }
            return await host.RenderAsync(request, CancellationToken.None);
        }

        private static void WithFilmPath(string? value, Action action)
        {
            string? before = Environment.GetEnvironmentVariable(
                ViewportFilmPath.EnvironmentVariable);
            try
            {
                Environment.SetEnvironmentVariable(ViewportFilmPath.EnvironmentVariable, value);
                action();
            }
            finally
            {
                Environment.SetEnvironmentVariable(
                    ViewportFilmPath.EnvironmentVariable, before);
            }
        }

        private static async Task WithFilmPathAsync(string? value, Func<Task> action)
        {
            string? before = Environment.GetEnvironmentVariable(
                ViewportFilmPath.EnvironmentVariable);
            try
            {
                Environment.SetEnvironmentVariable(ViewportFilmPath.EnvironmentVariable, value);
                await action();
            }
            finally
            {
                Environment.SetEnvironmentVariable(
                    ViewportFilmPath.EnvironmentVariable, before);
            }
        }

        /// <summary>
        /// The path is read on every call (the environment is the only
        /// input), its documented aliases and casing are accepted, and an
        /// unknown value falls back to auto instead of forcing a path.
        /// </summary>
        [Fact]
        public void TheFilmPath_ShouldBeReadOnEveryCallAndIgnoreUnknownValues()
        {
            WithFilmPath(null, () => Assert.Equal(
                ViewportFilmPreference.Auto, ViewportFilmPath.Current));
            WithFilmPath("auto", () => Assert.Equal(
                ViewportFilmPreference.Auto, ViewportFilmPath.Current));
            WithFilmPath("GPU", () => Assert.Equal(
                ViewportFilmPreference.Gpu, ViewportFilmPath.Current));
            WithFilmPath("  cpu  ", () => Assert.Equal(
                ViewportFilmPreference.Cpu, ViewportFilmPath.Current));
            WithFilmPath("off", () => Assert.Equal(
                ViewportFilmPreference.Cpu, ViewportFilmPath.Current));
            WithFilmPath("0", () => Assert.Equal(
                ViewportFilmPreference.Cpu, ViewportFilmPath.Current));
            WithFilmPath("false", () => Assert.Equal(
                ViewportFilmPreference.Cpu, ViewportFilmPath.Current));
            WithFilmPath("nonsense", () => Assert.Equal(
                ViewportFilmPreference.Auto, ViewportFilmPath.Current));

            // Not cached: the same process sees the new value immediately.
            WithFilmPath("cpu", () =>
            {
                Assert.Equal(ViewportFilmPreference.Cpu, ViewportFilmPath.Current);
                WithFilmPath("gpu", () => Assert.Equal(
                    ViewportFilmPreference.Gpu, ViewportFilmPath.Current));
                Assert.Equal(ViewportFilmPreference.Cpu, ViewportFilmPath.Current);
            });
        }

        /// <summary>
        /// Neutral, acting and shaping-only films on each path. A neutral
        /// film is compatible everywhere (there is nothing to draw); an
        /// acting one is compatible in auto/gpu and not in cpu; the
        /// zero-amount film with moved shaping fields is non-neutral to the
        /// C# test (conservative, it writes a film block the native plan
        /// ignores), so cpu keeps it on the CPU finish too.
        /// </summary>
        [Fact]
        public void TheFilmPath_ShouldGateTheFinishForNeutralActiveAndShapingOnlyFilms()
        {
            var neutral = new FilmEffectsSettings();
            var active = new FilmEffectsSettings { HalationAmount = 50f };
            var shaped = new FilmEffectsSettings
            {
                HalationThreshold = 90f,
                HalationRadius = 90f,
                HalationTint = 200f,
                HalationCore = 90f,
                DiffusionThreshold = 10f,
                DiffusionRadius = 90f,
                DiffusionRolloff = 90f,
                DiffusionMidLift = 90f,
                DiffusionReuseHalation = true,
                WbShadow = 50f,
                WbHighlight = -50f
            };
            Assert.True(neutral.IsNeutral);
            Assert.False(active.IsNeutral);
            Assert.False(shaped.IsNeutral);

            var edit = new RawEditParameters();
            Assert.True(GreyCardViewportHost.FinishIsGpuCompatible(edit));

            WithFilmPath("cpu", () =>
            {
                Assert.True(GreyCardViewportHost.FilmIsGpuCompatible(neutral));
                edit.Film = active;
                Assert.True(active.IsNeutral == false);
                Assert.False(GreyCardViewportHost.FilmIsGpuCompatible(active));
                Assert.False(GreyCardViewportHost.FinishIsGpuCompatible(edit));
                edit.Film = shaped;
                Assert.False(GreyCardViewportHost.FilmIsGpuCompatible(shaped));
                Assert.False(GreyCardViewportHost.FinishIsGpuCompatible(edit));
                edit.Film = neutral;
                Assert.True(GreyCardViewportHost.FilmIsGpuCompatible(neutral));
                Assert.True(GreyCardViewportHost.FinishIsGpuCompatible(edit));
            });

            foreach (string? path in new[] { null, "auto", "gpu" })
            {
                WithFilmPath(path, () =>
                {
                    edit.Film = active;
                    Assert.True(GreyCardViewportHost.FilmIsGpuCompatible(active));
                    Assert.True(GreyCardViewportHost.FinishIsGpuCompatible(edit));
                    edit.Film = shaped;
                    Assert.True(GreyCardViewportHost.FilmIsGpuCompatible(shaped));
                    edit.Film = neutral;
                    Assert.True(GreyCardViewportHost.FilmIsGpuCompatible(neutral));
                });
            }
        }

        /// <summary>
        /// S41: the optical finish has no WGSL stage, so any of it acting keeps
        /// the CPU finish on every film path - beside a film the GPU could
        /// draw. Before the film stage a non-neutral film forced the CPU finish
        /// anyway, so a film plus optics edit never reached the viewport
        /// missing its optics; now the optics are the reason themselves.
        /// </summary>
        [Theory]
        [InlineData("highlight-diffusion")]
        [InlineData("halation")]
        [InlineData("bleach-bypass")]
        [InlineData("fade")]
        public void TheOpticalFinish_ShouldKeepTheCpuFinishOnEveryFilmPath(string kind)
        {
            void SetOptics(RawEditParameters e)
            {
                switch (kind)
                {
                    case "highlight-diffusion":
                        e.HighlightDiffusion = 10f;
                        break;
                    case "halation":
                        e.Halation = 10f;
                        break;
                    case "bleach-bypass":
                        e.BleachBypass = 10f;
                        break;
                    case "fade":
                        e.Fade = 10f;
                        break;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(kind));
                }
            }

            foreach (string? path in new[] { null, "auto", "gpu", "cpu" })
            {
                WithFilmPath(path, () =>
                {
                    // A neutral film and no optics: the GPU finish.
                    var edit = new RawEditParameters();
                    Assert.True(GreyCardViewportHost.FinishIsGpuCompatible(edit));
                    SetOptics(edit);
                    Assert.False(
                        GreyCardViewportHost.OpticsAreNeutral(edit),
                        $"{kind}: the optics are read as acting");
                    Assert.False(
                        GreyCardViewportHost.FinishIsGpuCompatible(edit),
                        $"{kind} at {path ?? "unset"}: the optics have no WGSL stage");
                    // Beside a film the GPU stage could draw, the optics
                    // still decide.
                    edit.Film.HalationAmount = 50f;
                    Assert.False(
                        GreyCardViewportHost.FinishIsGpuCompatible(edit),
                        $"{kind} at {path ?? "unset"} with a film: the optics still decide");
                });
            }
        }

        /// <summary>
        /// The optical finish alone (no film) also keeps the CPU finish: the
        /// shader has no stage for it, whichever film path is chosen.
        /// </summary>
        [Fact]
        public void TheOpticalFinish_ShouldKeepTheCpuFinishWithoutAFilmToo()
        {
            var edit = new RawEditParameters();
            Assert.True(GreyCardViewportHost.FinishIsGpuCompatible(edit));
            edit.HighlightDiffusion = 1f;
            Assert.False(GreyCardViewportHost.FinishIsGpuCompatible(edit));
            edit.HighlightDiffusion = 0f;
            edit.Fade = 1f;
            Assert.False(GreyCardViewportHost.FinishIsGpuCompatible(edit));
        }

        /// <summary>
        /// The host's route: with the cpu path an acting film is answered by
        /// the CPU finish (no viewport draw, no develop), while the gpu path
        /// keeps the warm source and draws the film frame - the film is
        /// finish-only and never re-develops the source.
        /// </summary>
        [Fact]
        public async Task TheHost_ShouldRouteAnActingFilmToTheGpuStageOrKeepTheCpuFinishWhenForced()
        {
            await WithFilmPathAsync("cpu", async () =>
            {
                var (host, api, engine) = Create();
                try
                {
                    var edit = new RawEditParameters();
                    Assert.NotNull((await WarmAsync(host, Request(edit, 1))).Frame);
                    int renders = api.RenderCalls;
                    int reads = engine.ReadCalls;
                    int uploads = api.SetSourceCalls;

                    edit.Film.HalationAmount = 60f;
                    ViewportHostResult result = await host.RenderAsync(
                        Request(edit, 2), CancellationToken.None);

                    Assert.Null(result.Frame);
                    Assert.False(result.Warming);
                    Assert.StartsWith("CPU:", result.Status);
                    Assert.Contains("film effects", result.FallbackReason);
                    Assert.Equal(renders, api.RenderCalls);
                    Assert.Equal(reads, engine.ReadCalls);
                    Assert.Equal(uploads, api.SetSourceCalls);

                    // The background warm refuses it too, before any develop.
                    host.WarmInBackground(Request(edit, 2));
                    await host.WaitForWarmAsync();
                    Assert.Equal(reads, engine.ReadCalls);
                }
                finally { host.Dispose(); }
            });

            await WithFilmPathAsync("gpu", async () =>
            {
                var (host, api, engine) = Create();
                try
                {
                    var edit = new RawEditParameters();
                    Assert.NotNull((await WarmAsync(host, Request(edit, 1))).Frame);
                    int renders = api.RenderCalls;
                    int reads = engine.ReadCalls;
                    int uploads = api.SetSourceCalls;

                    edit.Film.HalationAmount = 60f;
                    ViewportHostResult result = await WarmAsync(host, Request(edit, 2));

                    Assert.NotNull(result.Frame);
                    Assert.StartsWith("GPU:", result.Status);
                    // Finish-only: the film change draws again on the warm
                    // source, it does not develop or upload it again.
                    Assert.Equal(reads, engine.ReadCalls);
                    Assert.Equal(uploads, api.SetSourceCalls);
                    Assert.Equal(renders + 1, api.RenderCalls);
                }
                finally { host.Dispose(); }
            });
        }
    }
}

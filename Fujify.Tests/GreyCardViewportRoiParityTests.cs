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
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// Stage 2: the region-limited pass A and its cache, through the C ABI.
    /// A window smaller than the source shades only the source rectangle it
    /// shows (plus a halo), so its pixels must equal the single pass's and
    /// the full-source pass A's; a small pan stays inside the cached region
    /// while a far pan or a develop change leaves it. The FFI exports no
    /// pass A draw counter, so everything here is pixel parity: a stale or
    /// misplaced cached region shows as a code difference, a needless
    /// redraw does not. The host case checks that a finish-only edit keeps
    /// the warm source (no re-develop, no re-upload) while the picture
    /// really changes, and that a develop-affecting edit re-develops it.
    /// </summary>
    [Trait("Category", "Slow")]
    public class GreyCardViewportRoiParityTests : IClassFixture<GcAfterClassFixture>
    {
        private const int WindowWidth = 800;
        private const int WindowHeight = 600;

        // The views whose sampling is not exact (fit and minified) are not
        // the parity gate; split_tests holds its 0.75:1 minified view to 12
        // codes on a smooth synthetic scene. On a real RAW the maximum is a
        // handful of edge pixels (measured max 62 fit, 38 at 0.75:1, mean
        // 0.17 both), the documented two-pass composition-order difference,
        // not the region: the max bound is wide and the mean carries the
        // gate, since a wrong region or texture shifts most pixels.
        private const int FitBound = 128;
        private const int MinifiedBound = 96;
        private const double LooseMeanBound = 1.0;

        private readonly ITestOutputHelper _output;

        public GreyCardViewportRoiParityTests(ITestOutputHelper output) => _output = output;

        private sealed class Opened : IAsyncDisposable
        {
            public Opened(
                GreyCardRenderEngine engine, GreyCardOpenImage image,
                GreyCardNative.GreyCardViewportAdapter adapter, float[] linear,
                RawEditParameters edit)
            {
                Engine = engine;
                Image = image;
                Adapter = adapter;
                Linear = linear;
                Edit = edit;
            }

            public GreyCardRenderEngine Engine { get; }
            public GreyCardOpenImage Image { get; }
            public GreyCardNative.GreyCardViewportAdapter Adapter { get; }
            public float[] Linear { get; }
            public RawEditParameters Edit { get; }
            public int Width => Image.Width;
            public int Height => Image.Height;

            public async ValueTask DisposeAsync()
            {
                Image.Dispose();
                await Engine.DisposeAsync();
            }
        }

        /// <summary>The fixture opened at a preview edge, with the edit
        /// applied and the developed working picture read: the same source
        /// the existing viewport parity test uploads.</summary>
        private async Task<Opened?> OpenFixtureAsync(string raw)
        {
            if (!TestRequirements.Native(
                _output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError))
            {
                return null;
            }
            GreyCardNative.GreyCardViewportAdapter? adapter = GreyCardNative.QueryViewportAdapter();
            if (adapter == null || !TestRequirements.Gpu(
                _output, "usable viewport adapter", adapter.Present && adapter.ShaderCompiled))
            {
                return null;
            }

            var engine = new GreyCardRenderEngine();
            GreyCardOpenImage? image = null;
            try
            {
                IOpenImage opened = await engine.OpenAsync(
                    raw, new RenderOpenOptions(MaxEdge: 1600, DecodeFullResolution: false));
                image = Assert.IsType<GreyCardOpenImage>(opened);
                _output.WriteLine(
                    "fixture {0}x{1}; adapter {2} ({3}/{4})",
                    image.Width, image.Height, adapter.Name, adapter.Backend, adapter.Type);

                var edit = new RawEditParameters { ExposureEv = 0.2f, Contrast = 12f, Saturation = 10f };
                byte[] error = new byte[2048];
                Assert.Equal(GreyCardNative.Ok, SetEdit(engine, image, edit, error));
                float[] linear = ReadLinear(
                    engine.HandleForTests, image, image.Width, image.Height);
                return new Opened(engine, image, adapter, linear, edit);
            }
            catch
            {
                image?.Dispose();
                await engine.DisposeAsync();
                throw;
            }
        }

        private static int SetEdit(
            GreyCardRenderEngine engine, GreyCardOpenImage image,
            RawEditParameters edit, byte[] error)
        {
            string json = GreyCardEditMapper.ToJson(
                edit, baseLiftEv: 0f, frameAspect: (float)image.Width / image.Height);
            byte[] jsonBytes = Encoding.UTF8.GetBytes(json);
            return GreyCardNative.gc_edit_set_json(
                engine.HandleForTests, jsonBytes, (UIntPtr)jsonBytes.Length,
                error, (UIntPtr)error.Length);
        }

        private static float[] ReadLinear(
            IntPtr engine, GreyCardOpenImage image, int width, int height)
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
            byte[] error = new byte[2048];
            var pin = GCHandle.Alloc(pixels, GCHandleType.Pinned);
            try
            {
                int code = GreyCardNative.gc_debug_linear(
                    engine, image.Handle, ref desc, pin.AddrOfPinnedObject(),
                    (UIntPtr)(pixels.Length * sizeof(float)), ref info, error,
                    (UIntPtr)error.Length);
                Assert.Equal(GreyCardNative.Ok, code);
                Assert.Equal((uint)width, info.Width);
                Assert.Equal((uint)height, info.Height);
            }
            finally
            {
                pin.Free();
            }
            return pixels;
        }

        private static void UploadSource(
            IntPtr viewport, float[] linear, int width, int height, byte[] error)
        {
            var source = new GreyCardNative.GcViewportSource
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcViewportSource>(),
                AbiVersion = GreyCardNative.AbiVersion,
                Width = (uint)width,
                Height = (uint)height,
                Role = 0
            };
            var pin = GCHandle.Alloc(linear, GCHandleType.Pinned);
            try
            {
                int code = GreyCardNative.gc_viewport_set_source(
                    viewport, ref source, pin.AddrOfPinnedObject(),
                    (UIntPtr)(linear.Length * sizeof(float)), error, (UIntPtr)error.Length);
                Assert.Equal(GreyCardNative.Ok, code);
            }
            finally
            {
                pin.Free();
            }
        }

        private static IntPtr CreateViewport(
            IntPtr engine, uint mode, float[] linear, int width, int height, byte[] error)
        {
            var create = new GreyCardNative.GcViewportCreate
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcViewportCreate>(),
                AbiVersion = GreyCardNative.AbiVersion,
                Mode = mode
            };
            int code = GreyCardNative.gc_viewport_create(
                engine, ref create, out IntPtr viewport, error, (UIntPtr)error.Length);
            Assert.Equal(GreyCardNative.Ok, code);
            Assert.NotEqual(IntPtr.Zero, viewport);
            UploadSource(viewport, linear, width, height, error);
            return viewport;
        }

        private static void SetView(
            IntPtr viewport, float zoom, float centerX, float centerY, uint flags,
            int targetWidth, int targetHeight, byte[] error)
        {
            var view = new GreyCardNative.GcViewportView
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcViewportView>(),
                AbiVersion = GreyCardNative.AbiVersion,
                TargetWidth = (uint)targetWidth,
                TargetHeight = (uint)targetHeight,
                Zoom = zoom,
                CenterX = centerX,
                CenterY = centerY,
                Flags = flags
            };
            int code = GreyCardNative.gc_viewport_set_view(
                viewport, ref view, error, (UIntPtr)error.Length);
            Assert.Equal(GreyCardNative.Ok, code);
        }

        private static byte[] Render(
            IntPtr viewport, IntPtr engine, int targetWidth, int targetHeight, byte[] error)
        {
            var info = new GreyCardNative.GcViewportInfo
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcViewportInfo>(),
                AbiVersion = GreyCardNative.AbiVersion
            };
            var pixels = new byte[targetWidth * targetHeight * 4];
            var pin = GCHandle.Alloc(pixels, GCHandleType.Pinned);
            try
            {
                int code = GreyCardNative.gc_viewport_render(
                    viewport, engine, pin.AddrOfPinnedObject(), (UIntPtr)pixels.Length,
                    ref info, error, (UIntPtr)error.Length);
                Assert.Equal(GreyCardNative.Ok, code);
                Assert.Equal((ulong)pixels.Length, info.RequiredSize);
            }
            finally
            {
                pin.Free();
            }
            return pixels;
        }

        private static int MaxCode(byte[] a, byte[] b)
        {
            return Worst(a, b).Max;
        }

        /// <summary>The worst channel difference and its mean.</summary>
        private static (int Max, double Mean) Worst(byte[] a, byte[] b)
        {
            Assert.Equal(a.Length, b.Length);
            int max = 0;
            long sum = 0;
            for (int i = 0; i < a.Length; i += 4)
            {
                for (int k = 0; k < 3; k++)
                {
                    int diff = Math.Abs(a[i + k] - b[i + k]);
                    max = Math.Max(max, diff);
                    sum += diff;
                }
            }
            return (max, sum / (a.Length / 4.0 * 3.0));
        }

        /// <summary>The window <paramref name="small"/> against the same view
        /// drawn into <paramref name="big"/>, the window in its middle.</summary>
        private static int MaxCodeWindow(byte[] small, byte[] big, int bigWidth, int bigHeight)
        {
            Assert.Equal(WindowWidth * WindowHeight * 4, small.Length);
            Assert.Equal(bigWidth * bigHeight * 4, big.Length);
            int ox = (bigWidth - WindowWidth) / 2;
            int oy = (bigHeight - WindowHeight) / 2;
            int max = 0;
            for (int y = 0; y < WindowHeight; y++)
            {
                for (int x = 0; x < WindowWidth; x++)
                {
                    int si = (y * WindowWidth + x) * 4;
                    int bi = ((y + oy) * bigWidth + x + ox) * 4;
                    for (int k = 0; k < 3; k++)
                    {
                        max = Math.Max(max, Math.Abs(small[si + k] - big[bi + k]));
                    }
                }
            }
            return max;
        }

        private static string? FindRepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                if (Directory.Exists(Path.Combine(dir.FullName, "test_files")) &&
                    File.Exists(Path.Combine(dir.FullName, "FujifyNET.sln")))
                {
                    return dir.FullName;
                }
                dir = dir.Parent;
            }
            return null;
        }

        /// <summary>
        /// The window's pass A is a region of the source, not the source:
        /// it must draw what the single pass draws, and what the same
        /// renderer draws when the target is large enough to show the whole
        /// source (the full-source pass A path). Whole-pixel centers are the
        /// exact-sampling gate; fit and minified views resample and are held
        /// to a documented wider bound.
        /// </summary>
        [Fact]
        public async Task TheRegionLimitedPassA_ShouldMatchTheSinglePassAndTheFullSource()
        {
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Fujifilm-X-T4.RAF");
            if (!TestRequirements.Fixture(_output, raw, "Fujifilm-X-T4.RAF")) return;
            await using Opened? opened = await OpenFixtureAsync(raw);
            if (opened == null) return;
            if (!TestRequirements.Gpu(
                _output, "16-bit float intermediate for the two-pass viewport",
                opened.Adapter.Float16Renderable && opened.Adapter.Float16Filterable))
            {
                return;
            }

            int width = opened.Width;
            int height = opened.Height;
            IntPtr engine = opened.Engine.HandleForTests;
            byte[] error = new byte[2048];
            IntPtr single = CreateViewport(engine, 1, opened.Linear, width, height, error);
            IntPtr two = CreateViewport(engine, 2, opened.Linear, width, height, error);
            try
            {
                var exactViews = new (string Name, float Zoom, float Cx, float Cy, uint Flags)[]
                {
                    ("100% centered", 1f,
                        MathF.Round(width / 2f), MathF.Round(height / 2f), 0),
                    ("100% left/top edge", 1f, 100f, 80f, 0),
                    ("100% right/bottom edge", 1f, width - 100f, height - 80f, 0),
                    ("2:1 magnified block", 2f,
                        MathF.Round(width / 2f) + 5f, MathF.Round(height / 2f) + 3f,
                        GreyCardNative.ViewportViewBlocks),
                };
                foreach (var view in exactViews)
                {
                    SetView(single, view.Zoom, view.Cx, view.Cy, view.Flags,
                        WindowWidth, WindowHeight, error);
                    SetView(two, view.Zoom, view.Cx, view.Cy, view.Flags,
                        WindowWidth, WindowHeight, error);
                    byte[] reference = Render(
                        single, engine, WindowWidth, WindowHeight, error);
                    byte[] window = Render(two, engine, WindowWidth, WindowHeight, error);
                    int max = MaxCode(reference, window);
                    _output.WriteLine(
                        "{0}: two-pass window vs single pass max {1} codes", view.Name, max);
                    Assert.True(
                        max <= 1,
                        $"{view.Name}: the window differs from the single pass by {max} codes");
                }

                // The full-source reference: the same view into a target big
                // enough that the whole source is shown, so pass A takes the
                // whole-source path. The edit moves first so the window render
                // that follows cannot be served by the previous region's cache.
                var fullViews = new (string Name, float Cx, float Cy)[]
                {
                    ("centered", MathF.Round(width / 2f), MathF.Round(height / 2f)),
                    ("left/top corner", 100f, 80f),
                    ("right/bottom corner", width - 100f, height - 80f),
                };
                foreach (var view in fullViews)
                {
                    opened.Edit.ExposureEv += 0.05f;
                    Assert.Equal(GreyCardNative.Ok, SetEdit(opened.Engine, opened.Image, opened.Edit, error));

                    SetView(two, 1f, view.Cx, view.Cy, 0,
                        WindowWidth, WindowHeight, error);
                    byte[] window = Render(two, engine, WindowWidth, WindowHeight, error);

                    int bigWidth = 2 * (int)MathF.Ceiling(MathF.Max(view.Cx, width - view.Cx)) + 2;
                    int bigHeight = 2 * (int)MathF.Ceiling(MathF.Max(view.Cy, height - view.Cy)) + 2;
                    SetView(two, 1f, view.Cx, view.Cy, 0, bigWidth, bigHeight, error);
                    byte[] full = Render(two, engine, bigWidth, bigHeight, error);
                    int max = MaxCodeWindow(window, full, bigWidth, bigHeight);
                    _output.WriteLine(
                        "{0}: region-limited pass A vs full-source pass A ({1}x{2} target) max {3} codes",
                        view.Name, bigWidth, bigHeight, max);
                    Assert.True(
                        max <= 1,
                        $"{view.Name}: the region differs from the full source by {max} codes");
                }

                // A fit view shows the whole source: the full-source path, but
                // resampled down, so it is not an exact-sampling view.
                float fitZoom = MathF.Min(
                    WindowWidth / (float)width, WindowHeight / (float)height);
                float fitCx = MathF.Round(width / 2f);
                float fitCy = MathF.Round(height / 2f);
                SetView(single, fitZoom, fitCx, fitCy, 0,
                    WindowWidth, WindowHeight, error);
                SetView(two, fitZoom, fitCx, fitCy, 0,
                    WindowWidth, WindowHeight, error);
                var fitWorst = Worst(
                    Render(single, engine, WindowWidth, WindowHeight, error),
                    Render(two, engine, WindowWidth, WindowHeight, error));
                _output.WriteLine(
                    "fit ({0:F4}:1): two-pass vs single pass max {1} codes, mean {2:F4}",
                    fitZoom, fitWorst.Max, fitWorst.Mean);
                Assert.True(
                    fitWorst.Max <= FitBound,
                    $"the fit view differs by {fitWorst.Max} codes (bound {FitBound})");
                Assert.True(
                    fitWorst.Mean <= LooseMeanBound,
                    $"the fit view differs by a mean {fitWorst.Mean:F4} codes " +
                    $"(bound {LooseMeanBound})");

                // A minified view that is not the fit one: the region is still
                // taken, and the sampling is not exact.
                SetView(single, 0.75f, fitCx, fitCy, 0,
                    WindowWidth, WindowHeight, error);
                SetView(two, 0.75f, fitCx, fitCy, 0,
                    WindowWidth, WindowHeight, error);
                var minifiedWorst = Worst(
                    Render(single, engine, WindowWidth, WindowHeight, error),
                    Render(two, engine, WindowWidth, WindowHeight, error));
                _output.WriteLine(
                    "0.75:1 minified: two-pass vs single pass max {0} codes, mean {1:F4}",
                    minifiedWorst.Max, minifiedWorst.Mean);
                Assert.True(
                    minifiedWorst.Max <= MinifiedBound,
                    $"the minified view differs by {minifiedWorst.Max} codes (bound {MinifiedBound})");
                Assert.True(
                    minifiedWorst.Mean <= LooseMeanBound,
                    $"the minified view differs by a mean {minifiedWorst.Mean:F4} codes " +
                    $"(bound {LooseMeanBound})");
            }
            finally
            {
                GreyCardNative.gc_viewport_destroy(single);
                GreyCardNative.gc_viewport_destroy(two);
            }
        }

        /// <summary>
        /// The pass A cache is only reused when it is still the picture the
        /// view would draw: a pan inside the overscan, a far pan that leaves
        /// the region, a pan back, a develop change and a finish-only curve
        /// change each still agree with the single pass. A stale reuse would
        /// show here as a code difference; a needless redraw cannot.
        /// </summary>
        [Fact]
        public async Task ThePassACache_ShouldFollowSmallPansFarPansAndDevelopChanges()
        {
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Fujifilm-X-T4.RAF");
            if (!TestRequirements.Fixture(_output, raw, "Fujifilm-X-T4.RAF")) return;
            await using Opened? opened = await OpenFixtureAsync(raw);
            if (opened == null) return;
            if (!TestRequirements.Gpu(
                _output, "16-bit float intermediate for the two-pass viewport",
                opened.Adapter.Float16Renderable && opened.Adapter.Float16Filterable))
            {
                return;
            }

            int width = opened.Width;
            int height = opened.Height;
            IntPtr engine = opened.Engine.HandleForTests;
            byte[] error = new byte[2048];
            IntPtr single = CreateViewport(engine, 1, opened.Linear, width, height, error);
            IntPtr two = CreateViewport(engine, 2, opened.Linear, width, height, error);
            float cx = MathF.Round(width / 2f);
            float cy = MathF.Round(height / 2f);

            void Check(string name, float centerX, float centerY)
            {
                SetView(single, 1f, centerX, centerY, 0, WindowWidth, WindowHeight, error);
                SetView(two, 1f, centerX, centerY, 0, WindowWidth, WindowHeight, error);
                byte[] reference = Render(single, engine, WindowWidth, WindowHeight, error);
                byte[] window = Render(two, engine, WindowWidth, WindowHeight, error);
                int max = MaxCode(reference, window);
                _output.WriteLine(
                    "{0} ({1}, {2}): two-pass vs single pass max {3} codes",
                    name, centerX, centerY, max);
                Assert.True(max <= 1, $"{name}: the window differs by {max} codes");
            }

            try
            {
                Check("centered", cx, cy);

                // Same view twice: the cached intermediate redraws the same
                // picture.
                byte[] first = Render(two, engine, WindowWidth, WindowHeight, error);
                byte[] second = Render(two, engine, WindowWidth, WindowHeight, error);
                Assert.Equal(first, second);

                // 40 px pan: inside the overscan (an eighth of the window).
                Check("small pan", cx + 40f, cy - 30f);
                // Far enough to leave the shaded region.
                Check("far pan", cx + 440f, cy + 270f);
                Check("pan back", cx, cy);

                opened.Edit.ExposureEv += 0.4f;
                Assert.Equal(GreyCardNative.Ok, SetEdit(opened.Engine, opened.Image, opened.Edit, error));
                Check("develop change", cx, cy);

                // A curve is read by pass B alone: pass A's key is unchanged,
                // so this reuses the cached intermediate and must still match.
                opened.Edit.CurveRgb = [new(0f, 0f), new(0.5f, 0.6f), new(1f, 1f)];
                Assert.Equal(GreyCardNative.Ok, SetEdit(opened.Engine, opened.Image, opened.Edit, error));
                Check("finish-only curve", cx, cy);

                // A new source under the same view: the view cannot tell it
                // from the old one, so the renderer-state generation is in the
                // key. Without it the cached pass A would keep the old picture
                // and disagree with the single pass, which re-reads the source.
                var darker = (float[])opened.Linear.Clone();
                for (int i = 0; i < darker.Length; i++) darker[i] *= 0.8f;
                UploadSource(two, darker, width, height, error);
                UploadSource(single, darker, width, height, error);
                Check("new source, same view", cx, cy);
            }
            finally
            {
                GreyCardNative.gc_viewport_destroy(single);
                GreyCardNative.gc_viewport_destroy(two);
            }
        }

        /// <summary>
        /// The host cache: a finish-only control (Contrast, a tone curve)
        /// keeps the developed, uploaded source and still changes the frame;
        /// a develop-affecting one (Clarity) answers warming and re-develops
        /// and re-uploads once. The counters are the host seams the existing
        /// routing tests read; the pixel comparison proves the finish was not
        /// dropped.
        /// </summary>
        [Fact]
        public async Task TheHost_ShouldKeepTheWarmSourceForFinishEditsAndRedevelopForDevelopEdits()
        {
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Fujifilm-X-T4.RAF");
            if (!TestRequirements.Fixture(_output, raw, "Fujifilm-X-T4.RAF")) return;
            await using Opened? opened = await OpenFixtureAsync(raw);
            if (opened == null) return;

            var api = new CountingApi(new GreyCardViewportApi());
            var engine = new CountingEngine(new GreyCardViewportEngine(opened.Engine));
            using var host = new GreyCardViewportHost(
                api, engine, preferTwoPass: true, ViewportRenderingPreference.Gpu);
            string identity = raw + "|" + opened.Image.Handle.ToInt64();
            var edit = opened.Edit.Clone();
            ulong generation = 1;

            ViewportHostRequest Request() => new(
                opened.Image.Handle, identity, opened.Width, opened.Height, edit, 0f,
                WindowWidth, WindowHeight, 1f,
                MathF.Round(opened.Width / 2f), MathF.Round(opened.Height / 2f),
                ++generation, ViewportHostRole.Roi, identity);

            ViewportHostRequest warmRequest = Request();
            ViewportHostResult warming = await host.RenderAsync(warmRequest, CancellationToken.None);
            Assert.True(warming.Warming);
            host.WarmInBackground(warmRequest);
            await host.WaitForWarmAsync();
            ViewportHostResult warm = await host.RenderAsync(Request(), CancellationToken.None);
            Assert.NotNull(warm.Frame);
            _output.WriteLine(
                "warm frame: {0}, mode {1}, read calls {2}, set source {3}",
                warm.Status, warm.Mode, engine.ReadCalls, api.SetSourceCalls);
            Assert.Equal(1, engine.ReadCalls);
            Assert.Equal(1, api.SetSourceCalls);
            Assert.Equal(1, host.CreatedViewports);
            byte[] before = warm.Frame!.BgraBytes;

            // Same edit again: deterministic.
            ViewportHostResult repeated = await host.RenderAsync(Request(), CancellationToken.None);
            Assert.NotNull(repeated.Frame);
            Assert.Equal(before, repeated.Frame!.BgraBytes);

            // Finish-only: the source stays warm and the picture must change.
            edit.Contrast = 25f;
            ViewportHostResult contrast = await host.RenderAsync(Request(), CancellationToken.None);
            Assert.NotNull(contrast.Frame);
            Assert.False(contrast.Warming);
            Assert.Equal(1, engine.ReadCalls);
            Assert.Equal(1, api.SetSourceCalls);
            int contrastDiff = MaxCode(before, contrast.Frame!.BgraBytes);
            _output.WriteLine(
                "contrast (finish-only): max {0} codes, read calls {1}, set source {2}",
                contrastDiff, engine.ReadCalls, api.SetSourceCalls);
            Assert.True(contrastDiff > 0, "the contrast change did not reach the frame");

            // A tone curve is finish-only too, and read by pass B alone.
            edit.CurveRgb = [new(0f, 0f), new(0.5f, 0.6f), new(1f, 1f)];
            ViewportHostResult curve = await host.RenderAsync(Request(), CancellationToken.None);
            Assert.NotNull(curve.Frame);
            Assert.False(curve.Warming);
            Assert.Equal(1, engine.ReadCalls);
            Assert.Equal(1, api.SetSourceCalls);
            int curveDiff = MaxCode(contrast.Frame!.BgraBytes, curve.Frame!.BgraBytes);
            _output.WriteLine(
                "tone curve (finish-only): max {0} codes, read calls {1}, set source {2}",
                curveDiff, engine.ReadCalls, api.SetSourceCalls);
            Assert.True(curveDiff > 0, "the tone curve did not reach the frame");

            // Develop-affecting: warming now, then one new develop and upload.
            edit.Clarity = 25f;
            ViewportHostRequest clarityRequest = Request();
            ViewportHostResult invalidated = await host.RenderAsync(
                clarityRequest, CancellationToken.None);
            Assert.True(invalidated.Warming);
            Assert.Null(invalidated.Frame);
            Assert.StartsWith("CPU:", invalidated.Status);
            host.WarmInBackground(clarityRequest);
            await host.WaitForWarmAsync();
            ViewportHostResult developed = await host.RenderAsync(
                clarityRequest with { Generation = ++generation }, CancellationToken.None);
            Assert.NotNull(developed.Frame);
            Assert.Equal(2, engine.ReadCalls);
            Assert.Equal(2, api.SetSourceCalls);
            Assert.Equal(1, host.CreatedViewports);
            int clarityDiff = MaxCode(curve.Frame!.BgraBytes, developed.Frame!.BgraBytes);
            _output.WriteLine(
                "clarity (develop): max {0} codes, read calls {1}, set source {2}",
                clarityDiff, engine.ReadCalls, api.SetSourceCalls);
            Assert.True(clarityDiff > 0, "the clarity change did not reach the frame");
        }

        /// <summary>
        /// S48 Stage 1: the film is drawn in pass A on the GPU. A
        /// region-limited render must equal the same view drawn from the
        /// whole source, the mask near the region's edge included, and the
        /// memory report must carry the glow planes while the film acts and
        /// none after it returns to neutral.
        /// </summary>
        [Fact]
        public async Task TheRegionLimitedFilm_ShouldEqualTheFullSourceAndReportItsMemory()
        {
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", "Fujifilm-X-T4.RAF");
            if (!TestRequirements.Fixture(_output, raw, "Fujifilm-X-T4.RAF")) return;
            await using Opened? opened = await OpenFixtureAsync(raw);
            if (opened == null) return;
            if (!TestRequirements.Gpu(
                _output, "16-bit float intermediate for the two-pass viewport",
                opened.Adapter.Float16Renderable && opened.Adapter.Float16Filterable))
            {
                return;
            }

            int width = opened.Width;
            int height = opened.Height;
            IntPtr engine = opened.Engine.HandleForTests;
            byte[] error = new byte[2048];
            IntPtr two = CreateViewport(engine, 2, opened.Linear, width, height, error);
            try
            {
                var film = opened.Edit.Clone();
                film.Film.HalationAmount = 100f;
                film.Film.HalationRadius = 100f;
                film.Film.HalationCore = 30f;
                film.Film.DiffusionAmount = 100f;
                film.Film.DiffusionRadius = 100f;
                film.Film.DiffusionRolloff = 40f;
                film.Film.WbAmount = 60f;
                film.Film.WbShadow = 50f;
                film.Film.WbHighlight = -40f;
                Assert.Equal(GreyCardNative.Ok, SetEdit(opened.Engine, opened.Image, film, error));

                // Whole pixels everywhere: an even window about a whole
                // center, and the full target at the source's own size about
                // its exact center, so every pixel maps 1:1.
                float cx = MathF.Round(width / 2f);
                float cy = MathF.Round(height / 2f);
                int windowWidth = 800;
                int windowHeight = 600;
                SetView(two, 1f, cx, cy, 0, windowWidth, windowHeight, error);
                byte[] window = Render(two, engine, windowWidth, windowHeight, error);
                var memory = Memory(two);
                _output.WriteLine(
                    "film memory: {0} B of {1} B", memory.FilmBytes, memory.TotalBytes);
                Assert.True(memory.FilmBytes > 0, "the acting film holds no glow planes");

                int bigWidth = width;
                int bigHeight = height;
                SetView(two, 1f, width / 2f, height / 2f, 0, bigWidth, bigHeight, error);
                byte[] full = Render(two, engine, bigWidth, bigHeight, error);
                int ox = (int)cx - windowWidth / 2;
                int oy = (int)cy - windowHeight / 2;
                int max = MaxCodeWindowAt(
                    window, full, bigWidth, bigHeight, ox, oy, windowWidth, windowHeight);
                _output.WriteLine(
                    "region-limited film vs full source: max {0} codes", max);
                Assert.True(max <= 2, $"the region differs from the full source by {max} codes");

                // Neutral again: the planes are let go at the next draw.
                Assert.Equal(GreyCardNative.Ok,
                    SetEdit(opened.Engine, opened.Image, opened.Edit, error));
                SetView(two, 1f, cx, cy, 0, windowWidth, windowHeight, error);
                _ = Render(two, engine, windowWidth, windowHeight, error);
                Assert.Equal(0UL, Memory(two).FilmBytes);
            }
            finally
            {
                GreyCardNative.gc_viewport_destroy(two);
            }
        }

        private static GreyCardNative.GcViewportMemory Memory(IntPtr viewport)
        {
            var memory = new GreyCardNative.GcViewportMemory
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcViewportMemory>(),
                AbiVersion = GreyCardNative.AbiVersion
            };
            Assert.Equal(GreyCardNative.Ok, GreyCardNative.gc_viewport_memory(viewport, ref memory));
            return memory;
        }

        /// <summary>The worst channel difference of <paramref name="small"/>
        /// against <paramref name="big"/> at the offset it was drawn at.</summary>
        private static int MaxCodeWindowAt(
            byte[] small, byte[] big, int bigWidth, int bigHeight,
            int ox, int oy, int smallWidth, int smallHeight)
        {
            Assert.Equal(smallWidth * smallHeight * 4, small.Length);
            Assert.Equal(bigWidth * bigHeight * 4, big.Length);
            int max = 0;
            for (int y = 0; y < smallHeight; y++)
            {
                for (int x = 0; x < smallWidth; x++)
                {
                    int si = (y * smallWidth + x) * 4;
                    int bi = ((y + oy) * bigWidth + x + ox) * 4;
                    for (int k = 0; k < 3; k++)
                    {
                        max = Math.Max(max, Math.Abs(small[si + k] - big[bi + k]));
                    }
                }
            }
            return max;
        }

        private sealed class CountingApi : IGreyCardViewportApi
        {
            private readonly IGreyCardViewportApi _inner;

            public CountingApi(IGreyCardViewportApi inner) => _inner = inner;

            public int SetSourceCalls;

            public GreyCardNative.GreyCardViewportAdapter? QueryViewportAdapter() =>
                _inner.QueryViewportAdapter();

            public GreyCardNative.GreyCardViewportPlan? PlanViewport(
                uint sourceWidth, uint sourceHeight, uint maxEdge, uint flags) =>
                _inner.PlanViewport(sourceWidth, sourceHeight, maxEdge, flags);

            public int Create(IntPtr engine, uint mode, out IntPtr viewport, out string error) =>
                _inner.Create(engine, mode, out viewport, out error);

            public void Destroy(IntPtr viewport) => _inner.Destroy(viewport);

            public bool SetSource(
                IntPtr viewport, float[] rgb, int width, int height, out string error)
            {
                SetSourceCalls++;
                return _inner.SetSource(viewport, rgb, width, height, out error);
            }

            public bool SetView(
                IntPtr viewport, int targetWidth, int targetHeight, float zoom,
                float centerX, float centerY, out string error) =>
                _inner.SetView(
                    viewport, targetWidth, targetHeight, zoom, centerX, centerY, out error);

            public int Render(
                IntPtr viewport, IntPtr engine, byte[] rgba, out int width, out int height,
                long readbackBytes, out string error) =>
                _inner.Render(
                    viewport, engine, rgba, out width, out height, readbackBytes, out error);

            public long QueryMemory(IntPtr viewport) => _inner.QueryMemory(viewport);
        }

        private sealed class CountingEngine : IViewportHostEngine
        {
            private readonly IViewportHostEngine _inner;

            public CountingEngine(IViewportHostEngine inner) => _inner = inner;

            public int ReadCalls;

            public IntPtr Handle => _inner.Handle;
            public bool HasMasks => _inner.HasMasks;

            public void PrepareEdit(
                RawEditParameters edit, float baseLiftEv, float frameAspect) =>
                _inner.PrepareEdit(edit, baseLiftEv, frameAspect);

            public float[]? ReadDevelopedWorkingPicture(
                IntPtr imageHandle, int displayWidth, int displayHeight,
                out int width, out int height, out string? error)
            {
                ReadCalls++;
                return _inner.ReadDevelopedWorkingPicture(
                    imageHandle, displayWidth, displayHeight,
                    out width, out height, out error);
            }

            public float[]? DevelopWorkingPicture(
                RawEditParameters edit, float baseLiftEv, float frameAspect,
                IntPtr imageHandle, int displayWidth, int displayHeight,
                out int width, out int height, out string? error)
            {
                ReadCalls++;
                return _inner.DevelopWorkingPicture(
                    edit, baseLiftEv, frameAspect, imageHandle, displayWidth, displayHeight,
                    out width, out height, out error);
            }

            public ViewportFrameOutcome RenderViewportFrame(
                IGreyCardViewportApi api, IntPtr viewport,
                RawEditParameters edit, float baseLiftEv, float frameAspect,
                int targetWidth, int targetHeight, float zoom, float centerX, float centerY,
                byte[] rgba, long readbackBytes) =>
                _inner.RenderViewportFrame(
                    api, viewport, edit, baseLiftEv, frameAspect,
                    targetWidth, targetHeight, zoom, centerX, centerY, rgba, readbackBytes);
        }
    }
}

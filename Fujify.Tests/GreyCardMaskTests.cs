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
using System.Text.Json;
using System.Text.RegularExpressions;
using Fujify.Services.PhotoEditor;
using Xunit.Abstractions;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// M2: the mask set the app serializes for the native ABI, and the
    /// ABI's own answer to it. The model's JSON must be the document the
    /// Rust serde types read, field name by field name.
    /// </summary>
    [Trait("Category", "Fast")]
    public class GreyCardMaskTests
    {
        private readonly ITestOutputHelper _output;

        public GreyCardMaskTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public void WrapperSendsAndClearsOnAConstructedEngine()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            using var engine = new GreyCardRenderEngine();
            Assert.False(engine.HasMasks);
            engine.SetMasks(SampleSet());
            Assert.True(engine.HasMasks);
            engine.ClearMasks();
            Assert.False(engine.HasMasks);
        }

        [Fact]
        public void AZeroOpacityMaskLeavesTheEngineWithoutMasks()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            using var engine = new GreyCardRenderEngine();
            var mask = new ImageMask { Id = "faded", Opacity = 0f };
            mask.Components.Add(new MaskComponent
            {
                Type = MaskComponentType.LinearGradient,
                StartX = 0f,
                StartY = 0f,
                EndX = 1f,
                EndY = 1f
            });
            var (set, _) = GreyCardMaskConverter.Convert(
                new List<ImageMask> { mask }, new RawEditParameters(), 1500, 1000);
            Assert.Empty(set.Masks);

            engine.SetMasks(set);
            Assert.False(engine.HasMasks);
        }

        [Fact]
        public void ModelRoundTripPreservesEveryShapeAndValue()
        {
            GreyCardMaskSet expected = SampleSet();
            GreyCardMaskSet actual = GreyCardMaskSet.FromJson(expected.ToJson());

            AssertSameSet(expected, actual);
        }

        [Fact]
        public void FromJsonRejectsNullCollectionsAndAMissingVersion()
        {
            // Every non-nullable collection can be written as JSON null,
            // which System.Text.Json stores as null.
            Assert.Throws<JsonException>(() =>
                GreyCardMaskSet.FromJson("{\"version\":1,\"masks\":null}"));
            Assert.Throws<JsonException>(() => GreyCardMaskSet.FromJson(
                "{\"version\":1,\"masks\":[{\"id\":1,\"name\":\"a\",\"mask\":null,\"look\":{}}]}"));
            Assert.Throws<JsonException>(() => GreyCardMaskSet.FromJson(
                "{\"version\":1,\"masks\":[{\"id\":1,\"name\":\"a\",\"mask\":{\"components\":null},\"look\":{}}]}"));
            Assert.Throws<JsonException>(() => GreyCardMaskSet.FromJson(
                "{\"version\":1,\"masks\":[{\"id\":1,\"name\":\"a\",\"mask\":{\"components\":[{\"shape\":{\"kind\":\"brush\",\"strokes\":null}}]},\"look\":{}}]}"));
            Assert.Throws<JsonException>(() => GreyCardMaskSet.FromJson(
                "{\"version\":1,\"masks\":[{\"id\":1,\"name\":\"a\",\"mask\":{\"components\":[{\"shape\":{\"kind\":\"brush\",\"strokes\":[{\"points\":null}]}}]},\"look\":{}}]}"));

            // An absent version must not silently mean 1.
            Assert.Throws<JsonException>(() => GreyCardMaskSet.FromJson("{\"masks\":[]}"));
        }

        [Fact]
        public void FromJsonCapsCollectionsAndRanges()
        {
            GreyCardMaskSet many = SampleSet();
            while (many.Masks.Count <= GreyCardMaskSet.MaxMasks)
            {
                many.Masks.Add(new GreyCardMaskEntry { Id = (ulong)many.Masks.Count + 1 });
            }
            Assert.Throws<JsonException>(() => GreyCardMaskSet.FromJson(many.ToJson()));

            var far = SampleSet();
            var brush = (GreyCardBrushMaskShape)far.Masks[0].Mask.Components[2].Shape;
            brush.Strokes.Add(new GreyCardMaskStroke(
                GreyCardMaskStrokeOp.Add,
                new[] { new GreyCardMaskPoint(500.0, 0.0) },
                0.05));
            Assert.Throws<JsonException>(() => GreyCardMaskSet.FromJson(far.ToJson()));

            var mismatched = SampleSet();
            var stroke = new GreyCardMaskStroke(
                GreyCardMaskStrokeOp.Add,
                new[] { new GreyCardMaskPoint(0.1, 0.1), new GreyCardMaskPoint(0.2, 0.2) },
                0.05)
            {
                Pressures = new List<double> { 1.0 }
            };
            ((GreyCardBrushMaskShape)mismatched.Masks[0].Mask.Components[2].Shape)
                .Strokes.Add(stroke);
            Assert.Throws<JsonException>(() => GreyCardMaskSet.FromJson(mismatched.ToJson()));
        }

        [Fact]
        public void JsonMatchesTheRustSchema()
        {
            string json = SampleSet().ToJson();

            Assert.Contains("\"version\":1", json, StringComparison.Ordinal);
            Assert.Contains("\"kind\":\"linear\"", json, StringComparison.Ordinal);
            Assert.Contains("\"kind\":\"radial\"", json, StringComparison.Ordinal);
            Assert.Contains("\"kind\":\"brush\"", json, StringComparison.Ordinal);
            Assert.Contains("\"kind\":\"luminance\"", json, StringComparison.Ordinal);
            Assert.Contains("\"kind\":\"color\"", json, StringComparison.Ordinal);
            Assert.Contains("\"mode\":\"subtract\"", json, StringComparison.Ordinal);
            Assert.Contains("\"op\":\"erase\"", json, StringComparison.Ordinal);
            Assert.Contains("\"low_feather\"", json, StringComparison.Ordinal);
            Assert.Contains("\"sharpen_threshold\"", json, StringComparison.Ordinal);
            Assert.DoesNotContain("\"temperature\":null", json, StringComparison.Ordinal);
            Assert.DoesNotContain("\"sharpen_radius\":null", json, StringComparison.Ordinal);
            Assert.Contains("\"refine\":0.35", json, StringComparison.Ordinal);
            Assert.Contains("\"hue_shift\":24.5", json, StringComparison.Ordinal);
            Assert.Contains("\"colorize_hue\":210", json, StringComparison.Ordinal);
            Assert.Contains("\"colorize_amount\":0.6", json, StringComparison.Ordinal);
        }

        [Fact]
        public void AbiAcceptsAValidSetAndClears()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            IntPtr engine = CreateEngine();
            try
            {
                byte[] json = Encoding.UTF8.GetBytes(SampleSet().ToJson());
                byte[] error = new byte[4096];
                int code = GreyCardNative.gc_masks_set_json(
                    engine, json, (UIntPtr)json.Length, error, (UIntPtr)error.Length);
                Assert.True(code == GreyCardNative.Ok, GreyCardNative.ErrorText(error));

                Assert.Equal(GreyCardNative.Ok, GreyCardNative.gc_masks_clear(engine));
            }
            finally
            {
                GreyCardNative.gc_engine_destroy(engine);
            }
        }

        [Fact]
        public void AbiRejectsInvalidJsonWithAMessage()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            IntPtr engine = CreateEngine();
            try
            {
                const string versionTwo = "{\"version\":2,\"masks\":[]}";
                const string unknownKind =
                    "{\"version\":1,\"masks\":[{\"id\":1,\"mask\":{\"components\":[{\"shape\":{\"kind\":\"vignette\"}}]}}]}";

                AssertRejected(engine, "{");
                AssertRejected(engine, unknownKind);
                string versionError = AssertRejected(engine, versionTwo);
                Assert.Contains("2", versionError, StringComparison.Ordinal);
                Assert.Contains("version", versionError, StringComparison.OrdinalIgnoreCase);

                // The Rust side's own bounds, which the C# model does not
                // pre-empt: a radial with no radius, and more than 16 masks.
                const string zeroRadius =
                    "{\"version\":1,\"masks\":[{\"id\":1,\"mask\":{\"components\":[{\"shape\":{\"kind\":\"radial\",\"center\":[0.5,0.5],\"radius\":[0,0.2],\"feather\":0.5}}]}}]}";
                AssertRejected(engine, zeroRadius);
                GreyCardMaskSet seventeen = SampleSet();
                while (seventeen.Masks.Count < 17)
                {
                    seventeen.Masks.Add(new GreyCardMaskEntry
                    {
                        Id = (ulong)seventeen.Masks.Count + 1,
                    });
                }
                AssertRejected(engine, seventeen.ToJson());

                // The model fails fast before the FFI sees the document.
                JsonException ex = Assert.Throws<JsonException>(() => GreyCardMaskSet.FromJson(versionTwo));
                Assert.Contains("2", ex.Message, StringComparison.Ordinal);
                Assert.Throws<JsonException>(() => GreyCardMaskSet.FromJson(unknownKind));
                Assert.Throws<JsonException>(() => GreyCardMaskSet.FromJson("{"));
            }
            finally
            {
                GreyCardNative.gc_engine_destroy(engine);
            }
        }

        [Fact]
        public void AbiVersionIsTen()
        {
            Assert.Equal(10u, GreyCardNative.AbiVersion);
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            Assert.Equal(10u, GreyCardNative.gc_abi_version());
        }

        [Fact]
        public void TheAbiConstantMatchesTheRustSource()
        {
            string? root = TestPaths.FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string source = File.ReadAllText(Path.Combine(root, "native", "greycard_ffi", "src", "lib.rs"));
            var match = Regex.Match(source, @"GC_ABI_VERSION: u32 = (\d+);");
            Assert.True(match.Success, "GC_ABI_VERSION not found in greycard_ffi's lib.rs");
            Assert.Equal(GreyCardNative.AbiVersion, uint.Parse(match.Groups[1].Value));
        }

        [Fact]
        public void AnOldAbiVersionIsRejected()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            var options = new GreyCardNative.GcEngineOptions
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcEngineOptions>(),
                AbiVersion = GreyCardNative.AbiVersion - 1
            };
            byte[] error = new byte[4096];
            int code = GreyCardNative.gc_engine_create(
                ref options, out IntPtr engine, error, (UIntPtr)error.Length);
            Assert.Equal(GreyCardNative.ErrAbi, code);
            if (code == GreyCardNative.Ok && engine != IntPtr.Zero)
            {
                GreyCardNative.gc_engine_destroy(engine);
            }
            Assert.False(string.IsNullOrWhiteSpace(GreyCardNative.ErrorText(error)));
        }

        private static string AssertRejected(IntPtr engine, string json)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            byte[] error = new byte[4096];
            int code = GreyCardNative.gc_masks_set_json(
                engine, bytes, (UIntPtr)bytes.Length, error, (UIntPtr)error.Length);
            Assert.Equal(GreyCardNative.ErrInvalidArgument, code);
            string text = GreyCardNative.ErrorText(error);
            Assert.False(string.IsNullOrWhiteSpace(text));
            return text;
        }

        private static IntPtr CreateEngine()
        {
            var options = new GreyCardNative.GcEngineOptions
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcEngineOptions>(),
                AbiVersion = GreyCardNative.AbiVersion
            };
            byte[] error = new byte[4096];
            int code = GreyCardNative.gc_engine_create(
                ref options, out IntPtr engine, error, (UIntPtr)error.Length);
            Assert.True(code == GreyCardNative.Ok, GreyCardNative.ErrorText(error));
            return engine;
        }

        private static GreyCardMaskSet SampleSet()
        {
            var mask = new GreyCardMask
            {
                Invert = true,
                Refine = 0.35,
                Components =
                {
                    new GreyCardMaskComponent
                    {
                        Shape = new GreyCardLinearMaskShape(0.0, 0.1, 1.0, 0.1)
                    },
                    new GreyCardMaskComponent
                    {
                        Shape = new GreyCardRadialMaskShape(
                            new GreyCardMaskPoint(0.5, 0.5), new GreyCardMaskPoint(0.25, 0.15), 12.5, 0.4),
                        Mode = GreyCardMaskMode.Subtract
                    },
                    new GreyCardMaskComponent
                    {
                        Shape = new GreyCardBrushMaskShape
                        {
                            Strokes =
                            {
                                new GreyCardMaskStroke(
                                    GreyCardMaskStrokeOp.Erase,
                                    new[]
                                    {
                                        new GreyCardMaskPoint(0.2, 0.3),
                                        new GreyCardMaskPoint(0.25, 0.31)
                                    },
                                    0.07,
                                    0.25,
                                    0.8)
                            }
                        },
                        Mode = GreyCardMaskMode.Intersect,
                        Invert = true
                    },
                    new GreyCardMaskComponent
                    {
                        Shape = new GreyCardLuminanceMaskShape
                        {
                            Low = 0.6,
                            High = 0.95,
                            LowFeather = 0.05,
                            HighFeather = 0.02
                        },
                        Enabled = false
                    },
                    new GreyCardMaskComponent
                    {
                        Shape = new GreyCardColorMaskShape
                        {
                            Hue = 210.0,
                            Width = 40.0,
                            HueFeather = 10.0,
                            Chroma = 0.15,
                            ChromaFeather = 0.05
                        }
                    }
                }
            };

            var look = new GreyCardMaskLook
            {
                Exposure = 0.35,
                Contrast = 1.1,
                Highlights = -0.4,
                Shadows = 0.25,
                Whites = 0.15,
                Blacks = -0.1,
                Temperature = 5200.0,
                Tint = 0.006,
                Saturation = 0.2,
                Vibrance = -0.3,
                HueShift = 24.5,
                ColorizeHue = 210.0,
                ColorizeAmount = 0.6,
                Texture = 0.4,
                Clarity = -0.2,
                Structure = 0.1,
                Dehaze = 0.3,
                Defringe = 0.5,
                Noise = 0.6,
                Sharpen = 1.4,
                SharpenRadius = 1.25,
                SharpenThreshold = 2.5
            };

            var set = new GreyCardMaskSet();
            set.Masks.Add(new GreyCardMaskEntry
            {
                Id = 7,
                Name = "Sky",
                Enabled = true,
                Opacity = 0.75,
                Mask = mask,
                Look = look
            });
            return set;
        }

        private static void AssertSameSet(GreyCardMaskSet expected, GreyCardMaskSet actual)
        {
            Assert.Equal(expected.Version, actual.Version);
            Assert.Equal(expected.Masks.Count, actual.Masks.Count);
            for (int i = 0; i < expected.Masks.Count; i++)
            {
                GreyCardMaskEntry e = expected.Masks[i];
                GreyCardMaskEntry a = actual.Masks[i];
                Assert.Equal(e.Id, a.Id);
                Assert.Equal(e.Name, a.Name);
                Assert.Equal(e.Enabled, a.Enabled);
                Assert.Equal(e.Opacity, a.Opacity);
                Assert.Equal(e.Mask.Invert, a.Mask.Invert);
                Assert.Equal(e.Mask.Refine, a.Mask.Refine);
                Assert.Equal(e.Mask.Components.Count, a.Mask.Components.Count);
                for (int c = 0; c < e.Mask.Components.Count; c++)
                {
                    GreyCardMaskComponent ec = e.Mask.Components[c];
                    GreyCardMaskComponent ac = a.Mask.Components[c];
                    Assert.Equal(ec.Mode, ac.Mode);
                    Assert.Equal(ec.Invert, ac.Invert);
                    Assert.Equal(ec.Enabled, ac.Enabled);
                    AssertSameShape(ec.Shape, ac.Shape);
                }

                AssertSameLook(e.Look, a.Look);
            }
        }

        private static void AssertSameShape(GreyCardMaskShape expected, GreyCardMaskShape actual)
        {
            Assert.Equal(expected.GetType(), actual.GetType());
            switch (expected)
            {
                case GreyCardLinearMaskShape l:
                    var l2 = (GreyCardLinearMaskShape)actual;
                    Assert.Equal(l.From, l2.From);
                    Assert.Equal(l.To, l2.To);
                    break;
                case GreyCardRadialMaskShape r:
                    var r2 = (GreyCardRadialMaskShape)actual;
                    Assert.Equal(r.Center, r2.Center);
                    Assert.Equal(r.Radius, r2.Radius);
                    Assert.Equal(r.Angle, r2.Angle);
                    Assert.Equal(r.Feather, r2.Feather);
                    break;
                case GreyCardBrushMaskShape b:
                    var b2 = (GreyCardBrushMaskShape)actual;
                    Assert.Equal(b.Strokes.Count, b2.Strokes.Count);
                    for (int i = 0; i < b.Strokes.Count; i++)
                    {
                        GreyCardMaskStroke bs = b.Strokes[i];
                        GreyCardMaskStroke ba = b2.Strokes[i];
                        Assert.Equal(bs.Op, ba.Op);
                        Assert.Equal(bs.Points, ba.Points);
                        Assert.Equal(bs.Radius, ba.Radius);
                        Assert.Equal(bs.Feather, ba.Feather);
                        Assert.Equal(bs.Flow, ba.Flow);
                    }
                    break;
                case GreyCardLuminanceMaskShape y:
                    var y2 = (GreyCardLuminanceMaskShape)actual;
                    Assert.Equal(y.Low, y2.Low);
                    Assert.Equal(y.High, y2.High);
                    Assert.Equal(y.LowFeather, y2.LowFeather);
                    Assert.Equal(y.HighFeather, y2.HighFeather);
                    break;
                case GreyCardColorMaskShape c:
                    var c2 = (GreyCardColorMaskShape)actual;
                    Assert.Equal(c.Hue, c2.Hue);
                    Assert.Equal(c.Width, c2.Width);
                    Assert.Equal(c.HueFeather, c2.HueFeather);
                    Assert.Equal(c.Chroma, c2.Chroma);
                    Assert.Equal(c.ChromaFeather, c2.ChromaFeather);
                    break;
                default:
                    throw new InvalidOperationException($"Unexpected shape {expected.GetType().Name}.");
            }
        }

        private static void AssertSameLook(GreyCardMaskLook expected, GreyCardMaskLook actual)
        {
            Assert.Equal(expected.Exposure, actual.Exposure);
            Assert.Equal(expected.Contrast, actual.Contrast);
            Assert.Equal(expected.Highlights, actual.Highlights);
            Assert.Equal(expected.Shadows, actual.Shadows);
            Assert.Equal(expected.Whites, actual.Whites);
            Assert.Equal(expected.Blacks, actual.Blacks);
            Assert.Equal(expected.Temperature, actual.Temperature);
            Assert.Equal(expected.Tint, actual.Tint);
            Assert.Equal(expected.Saturation, actual.Saturation);
            Assert.Equal(expected.Vibrance, actual.Vibrance);
            Assert.Equal(expected.HueShift, actual.HueShift);
            Assert.Equal(expected.ColorizeHue, actual.ColorizeHue);
            Assert.Equal(expected.ColorizeAmount, actual.ColorizeAmount);
            Assert.Equal(expected.Texture, actual.Texture);
            Assert.Equal(expected.Clarity, actual.Clarity);
            Assert.Equal(expected.Structure, actual.Structure);
            Assert.Equal(expected.Dehaze, actual.Dehaze);
            Assert.Equal(expected.Defringe, actual.Defringe);
            Assert.Equal(expected.Noise, actual.Noise);
            Assert.Equal(expected.Sharpen, actual.Sharpen);
            Assert.Equal(expected.SharpenRadius, actual.SharpenRadius);
            Assert.Equal(expected.SharpenThreshold, actual.SharpenThreshold);
        }
    }
}

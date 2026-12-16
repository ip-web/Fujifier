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
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Fujify.Services.Camera.Fotufilm;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// The Fotufilm catalogue-driven recipe controls: catalogue parsing, sparse-document
    /// persistence, control edits, stock resets and the discrete push/pull rule. Native cases
    /// need a locally built fotufilm_ffi.dll and skip cleanly without it.
    /// </summary>
    [Trait("Category", "Fast")]
    public class FotufilmControlsTests
    {
        private readonly ITestOutputHelper _output;

        public FotufilmControlsTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public void CatalogueParsesEveryControlKind()
        {
            FotufilmCatalogue? catalogue = FotufilmCatalogue.TryParse(
                SampleCatalogue("portra400"), out string? error);
            Assert.True(catalogue != null, error);
            Assert.Equal("portra400", catalogue!.StockId);
            Assert.Equal("ektacolor-edge", catalogue.PaperId);

            FotufilmControl push = catalogue.Control("push")!;
            Assert.Equal(FotufilmControlKind.Slider, push.Kind);
            Assert.NotNull(push.Scale);
            Assert.Equal(new[] { 0d, 1d, 2d }, push.Scale!.Stops);
            Assert.Equal("stops", push.Scale.Unit);

            FotufilmControl bleach = catalogue.Control("bleach")!;
            Assert.Equal(FotufilmControlKind.Chips, bleach.Kind);
            Assert.Equal(3, bleach.Chips.Count);
            Assert.Equal("Half", bleach.Chips[1].Label);

            FotufilmControl tone = catalogue.Control("localTone")!;
            Assert.Equal(FotufilmControlKind.Toggle, tone.Kind);
            Assert.True(tone.RestingOn);

            FotufilmControl paper = catalogue.Control("paper")!;
            Assert.Equal(FotufilmControlKind.Menu, paper.Kind);
            Assert.Equal("papers", paper.Menu);
            Assert.Equal("ektacolor-edge", paper.DefaultChoice);
            Assert.Contains(paper.Choices, choice => choice.Id == "lab-scan" && choice.Label == "Lab Scan");

            FotufilmControl fringe = catalogue.Control("chromaticFringeRadius")!;
            Assert.Equal("chromaticFringeAmount", fringe.FoldsUnder);
            Assert.False(fringe.Offered);

            Assert.Equal("+1.0 EV", FotufilmControlFormatting.FormatValue(push.Scale!, 1));
            Assert.Equal("50%", FotufilmControlFormatting.FormatValue(bleach.Scale!, 0.5));
            Assert.Equal("×1.25", FotufilmControlFormatting.FormatValue(
                catalogue.Control("grain")!.Scale!, 1.25));
        }

        [Fact]
        public void DocumentRoundTripsSparseValuesAndSortsKeys()
        {
            var document = new FotufilmEditDocument("portra400")
                .With("push", new FotufilmNumber(1))
                .With("bleach", new FotufilmNumber(0.5))
                .With("localTone", new FotufilmFlag(false))
                .With("paper", new FotufilmChoice("lab-scan"))
                .With("customCurve", new FotufilmCurve(new[] { 0.1, 0.4, 0.9 }));

            string json = document.ToJson();
            Assert.StartsWith("{\"stock\":\"portra400\",\"bleach\":0.5,\"customCurve\":[0.1,0.4,0.9]", json);
            Assert.True(json.IndexOf("\"localTone\":false", StringComparison.Ordinal) <
                        json.IndexOf("\"paper\":", StringComparison.Ordinal));

            FotufilmEditDocument? restored = FotufilmEditDocument.TryParse(json, "fallback", out string? error);
            Assert.True(restored != null, error);
            Assert.True(document.SameAs(restored));
            Assert.Equal(1d, restored!.Number("push"));
            Assert.False(restored.Flag("localTone"));
            Assert.Equal("lab-scan", restored.Choice("paper"));

            // An absent document is the engine default; the fallback names the film.
            FotufilmEditDocument? empty = FotufilmEditDocument.TryParse(null, "astia100f", out _);
            Assert.NotNull(empty);
            Assert.True(empty!.IsEmpty);
            Assert.Equal("astia100f", empty.StockId);
            Assert.Equal("{\"stock\":\"astia100f\"}", empty.ToJson());

            Assert.Null(FotufilmEditDocument.TryParse("{not json", "portra400", out string? malformed));
            Assert.False(string.IsNullOrEmpty(malformed));
        }

        [Fact]
        public void EditingAControlPersistsAndRecomposes()
        {
            var persisted = new List<string?>();
            var composed = new List<string>();
            var controller = new FotufilmRecipeController(
                "portra400", null,
                _ => SampleCatalogue("portra400"),
                json =>
                {
                    persisted.Add(json);
                    composed.Add(json ?? "{}");
                });

            Assert.True(controller.TryLoad(out string? error), error);
            Assert.True(controller.ApplyNumber("push", 1));
            Assert.Equal(1d, controller.Document.Number("push"));
            Assert.Contains("\"push\":1", controller.PersistableDocumentJson);
            Assert.Equal(controller.PersistableDocumentJson, persisted.Last());
            Assert.Equal(controller.PersistableDocumentJson, composed.Last());

            Assert.True(controller.ApplyNumber("bleach", 0.5));
            Assert.True(controller.ApplyFlag("localTone", false));
            Assert.True(controller.ApplyChoice("paper", "lab-scan"));
            Assert.Equal("lab-scan", controller.Document.Choice("paper"));
            Assert.Equal(4, composed.Count);

            // Selecting the neutral/default value clears the field again, as upstream stores it.
            Assert.True(controller.ApplyNumber("push", 0));
            Assert.Null(controller.Document.Number("push"));
            Assert.True(controller.ApplyChoice("paper", "ektacolor-edge"));
            Assert.Null(controller.Document.Choice("paper"));

            Assert.True(controller.Reset());
            Assert.True(controller.Document.IsEmpty);
            Assert.Null(controller.PersistableDocumentJson);
        }

        [Fact]
        public void StockChangeLoadsTheDefaultDocument()
        {
            var persisted = new List<string?>();
            var controller = new FotufilmRecipeController(
                "portra400", "{\"push\":1,\"paper\":\"lab-scan\"}",
                _ => SampleCatalogue("velvia50"),
                json => persisted.Add(json));

            Assert.True(controller.TryLoad(out string? error), error);
            Assert.Equal(1d, controller.Document.Number("push"));

            Assert.True(controller.SetStock("velvia50"));
            Assert.Equal("velvia50", controller.StockId);
            Assert.True(controller.Document.IsEmpty);
            Assert.Null(controller.PersistableDocumentJson);
            Assert.Equal("{\"stock\":\"velvia50\"}", controller.Document.ToJson());
            Assert.Null(persisted.Last());
        }

        [Fact]
        public void PushPullOnlySelectsPublishedDevelopmentStops()
        {
            var controller = new FotufilmRecipeController(
                "portra400", null, _ => SampleCatalogue("portra400"));

            Assert.True(controller.TryLoad(out string? error), error);

            // An interpolated stop is refused: push/pull picks complete curves.
            Assert.False(controller.ApplyNumber("push", 0.5));
            Assert.Null(controller.Document.Number("push"));

            Assert.True(controller.ApplyNumber("push", 2));
            Assert.Equal(2d, controller.Document.Number("push"));
            Assert.True(controller.ApplyNumber("push", 0));
            Assert.Null(controller.Document.Number("push"));

            // Slider values are clamped to the track.
            Assert.True(controller.ApplyNumber("exposure", 9));
            Assert.Equal(2d, controller.Document.Number("exposure"));
        }

        [Fact]
        public void VisibleGroupsSkipGrainAndLightButKeepPreflash()
        {
            var controller = new FotufilmRecipeController(
                "portra400", null, _ => SampleCatalogue("portra400"));
            Assert.True(controller.TryLoad(out _));

            IReadOnlyList<FotufilmControlGroupData> groups = controller.VisibleGroups();
            var fields = groups.SelectMany(group => group.Controls).Select(control => control.Field).ToHashSet();

            Assert.Contains("push", fields);
            Assert.Contains("bleach", fields);
            Assert.Contains("paper", fields);
            Assert.Contains("cameraPreflash", fields);
            Assert.DoesNotContain("grain", fields);       // grain is a spatial stage, not applied here
            Assert.DoesNotContain("exposure", fields);    // light/exposure stays the camera pipeline's
            Assert.DoesNotContain("stock", fields);       // the rail selects the stock
            Assert.DoesNotContain("gauge", fields);       // the camera owns the capture format
            Assert.DoesNotContain("chromaticFringeRadius", fields); // folds under a moved parent

            Assert.True(controller.ApplyNumber("chromaticFringeAmount", 0.5));
            Assert.True(controller.IsControlVisible(controller.Catalogue!.Control("chromaticFringeRadius")!));

            Assert.DoesNotContain(groups, group => group.Section == "filmGrain");
            Assert.DoesNotContain(groups, group => group.Section == "printLamp" && group.Controls.Count == 0);
        }

        [Fact]
        public void CameraGroupsHideTheDuplicateFormatPickerButKeepItsSection()
        {
            var controller = new FotufilmRecipeController(
                "portra400", null, _ => SampleCatalogue("portra400"));
            Assert.True(controller.TryLoad(out string? error), error);

            FotufilmControl gauge = controller.Catalogue!.Control(FotufilmRecipeController.FormatField)!;
            Assert.False(controller.IsControlVisible(gauge));

            IReadOnlyList<FotufilmControlGroupData> groups = controller.VisibleGroups();
            Assert.DoesNotContain(groups.SelectMany(group => group.Controls),
                control => control.Field == FotufilmRecipeController.FormatField);

            // The section itself stays: the film preflash is still offered under Film Stock.
            FotufilmControlGroupData filmStock = groups.First(group => group.Section == "filmStock");
            Assert.DoesNotContain(filmStock.Controls,
                control => control.Field == FotufilmRecipeController.FormatField);
            Assert.Contains(filmStock.Controls,
                control => control.Field == FotufilmRecipeController.CameraPreflashField);
        }

        [Fact]
        public void MissingNativeCatalogueHidesThePanel()
        {
            var controller = new FotufilmRecipeController("portra400", null, _ => null);
            Assert.False(controller.TryLoad(out string? error));
            Assert.NotNull(error);
            Assert.Empty(controller.VisibleGroups());

            // The camera view model starts clean: Fujifier never shows the Fotufilm panel.
            string tempDir = Path.Combine(Path.GetTempPath(), $"ff_controls_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                using var vm = new PhotoCameraViewModel(
                    catalogService: new PhotoCatalogService(Path.Combine(tempDir, "catalog.json"), persistToDisk: false),
                    lutService: new OfficialLutService(tempDir));
                Assert.False(vm.HasFotufilmControls);
                Assert.Empty(vm.FotufilmControlGroups);
                Assert.True(vm.IsFujifierEngine);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void RealCatalogueExposesTheStockControls()
        {
            if (!FotufilmNative.IsAvailable)
            {
                _output.WriteLine("SKIPPED: fotufilm_ffi is unavailable (" +
                                  (FotufilmNative.LoadError ?? "no load path") + ").");
                return;
            }

            var controller = new FotufilmRecipeController(
                "portra400", null,
                json => FotufilmService.Instance.Catalogue("portra400", json));
            Assert.True(controller.TryLoad(out string? error), error);

            Assert.Equal("portra400", controller.Catalogue!.StockId);
            FotufilmControl push = controller.Catalogue.Control("push")!;
            Assert.Equal(FotufilmControlKind.Slider, push.Kind);
            Assert.Equal(new[] { 0d, 1d, 2d }, push.Scale!.Stops);
            Assert.Equal(FotufilmControlKind.Chips, controller.Catalogue.Control("bleach")!.Kind);
            Assert.Equal(FotufilmControlKind.Menu, controller.Catalogue.Control("paper")!.Kind);
            Assert.Equal(FotufilmControlKind.Toggle, controller.Catalogue.Control("localTone")!.Kind);

            var fields = controller.VisibleGroups()
                .SelectMany(group => group.Controls)
                .Select(control => control.Field)
                .ToList();
            _output.WriteLine($"visible: {string.Join(", ", fields)}");
            Assert.Contains("push", fields);
            Assert.Contains("paper", fields);
            Assert.Contains("enlarger", fields);
            // The camera's own format selection is the only one; the catalogue gauge picker is hidden.
            Assert.DoesNotContain("gauge", fields);
            Assert.Contains(controller.VisibleGroups().First(group => group.Section == "filmStock").Controls,
                control => control.Field == "cameraPreflash");
            Assert.DoesNotContain("grain", fields);
            Assert.DoesNotContain("exposure", fields);
        }

        [Fact]
        public async Task CameraPanelLoadsEditsAndResetsOnAStockChange()
        {
            if (!FotufilmNative.IsAvailable)
            {
                _output.WriteLine("SKIPPED: fotufilm_ffi is unavailable (" +
                                  (FotufilmNative.LoadError ?? "no load path") + ").");
                return;
            }

            string tempDir = Path.Combine(Path.GetTempPath(), $"ff_panel_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                using var vm = new PhotoCameraViewModel(
                    catalogService: new PhotoCatalogService(Path.Combine(tempDir, "catalog.json"), persistToDisk: false),
                    lutService: new OfficialLutService(tempDir));
                vm.SelectRenderingEngine(RenderingEngine.Fotufilm);
                vm.SelectFotufilmStock("portra400");
                await vm.FotufilmControlsLoadTask.WaitAsync(TimeSpan.FromSeconds(20));
                Assert.True(vm.HasFotufilmControls, "the Fotufilm control panel did not load");

                // A stock change starts from the engine defaults.
                Assert.Null(vm.FotufilmDocument);
                Assert.NotEmpty(vm.FotufilmControlGroups);

                FotufilmControlItem push = vm.FotufilmControlGroups
                    .SelectMany(group => group.Items)
                    .First(item => item.Field == "push");
                Assert.True(push.IsDiscrete);
                Assert.Equal(3, push.Options.Count);
                Assert.Contains(push.Options, option => option.IsSelected);

                // Selecting a published stop persists the document through the view model.
                push.Options[1].SelectCommand.Execute(null);
                Assert.Contains("\"push\":1", vm.FotufilmDocument);

                FotufilmControlItem preflash = vm.FotufilmControlGroups
                    .SelectMany(group => group.Items)
                    .First(item => item.Field == "cameraPreflash");
                Assert.True(preflash.IsSlider);
                preflash.SliderValue = 0.1;
                Assert.Contains("\"cameraPreflash\":0.1", vm.FotufilmDocument);

                // Another stock loads its own default document again.
                vm.SelectFotufilmStock("velvia50");
                Assert.Null(vm.FotufilmDocument);
                await vm.FotufilmControlsLoadTask.WaitAsync(TimeSpan.FromSeconds(20));
                Assert.True(vm.HasFotufilmControls, "the next stock's Fotufilm control panel did not load");
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void EditingPushRecomposesADifferentPreviewLut()
        {
            if (!FotufilmNative.IsAvailable)
            {
                _output.WriteLine("SKIPPED: fotufilm_ffi is unavailable (" +
                                  (FotufilmNative.LoadError ?? "no load path") + ").");
                return;
            }

            var service = new FotufilmService();
            Assert.True(service.TryComposePreviewLut(
                "portra400", "{}", false, out FotufilmPreviewLut? baseline, out string? baselineError),
                baselineError);
            Assert.NotNull(baseline);

            var controller = new FotufilmRecipeController(
                "portra400", null, json => service.Catalogue("portra400", json));
            Assert.True(controller.TryLoad(out string? error), error);
            Assert.True(controller.ApplyNumber("push", 1));

            string document = controller.PersistableDocumentJson!;
            Assert.True(service.TryComposePreviewLut(
                "portra400", document, false, out FotufilmPreviewLut? pushed, out string? pushedError),
                pushedError);
            Assert.NotNull(pushed);

            int differing = 0;
            float largest = 0f;
            for (int i = 0; i < baseline!.Rgb.Length; i++)
            {
                float delta = MathF.Abs(baseline.Rgb[i] - pushed!.Rgb[i]);
                if (delta > 1e-3f) differing++;
                largest = MathF.Max(largest, delta);
            }
            _output.WriteLine($"push document {document}; {differing} channels differ, largest {largest:F4}");
            Assert.True(differing > baseline.Rgb.Length / 100,
                $"editing push only moved {differing} preview LUT channels");
            Assert.True(largest > 0.02f, $"editing push moved the preview by only {largest:F4}");
        }

        [Fact]
        public async Task DiscreteChoicePaintsTheClickedPillBeforeTheRebuild()
        {
            if (!FotufilmNative.IsAvailable)
            {
                _output.WriteLine("SKIPPED: fotufilm_ffi is unavailable (" +
                                  (FotufilmNative.LoadError ?? "no load path") + ").");
                return;
            }

            string tempDir = Path.Combine(Path.GetTempPath(), $"ff_pill_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                using var vm = new PhotoCameraViewModel(
                    catalogService: new PhotoCatalogService(Path.Combine(tempDir, "catalog.json"), persistToDisk: false),
                    lutService: new OfficialLutService(tempDir));
                vm.SelectRenderingEngine(RenderingEngine.Fotufilm);
                vm.SelectFotufilmStock("portra400");
                await vm.FotufilmControlsLoadTask.WaitAsync(TimeSpan.FromSeconds(20));
                Assert.True(vm.HasFotufilmControls, "the Fotufilm control panel did not load");

                // Menu pill: the clicked item repaints itself in the click, before the owner rebuild.
                FotufilmControlItem paper = vm.FotufilmControlGroups
                    .SelectMany(group => group.Items)
                    .First(item => item.Field == "paper");
                FotufilmControlOption paperChoice = paper.Options.First(option => !option.IsSelected);
                Assert.NotNull(paperChoice.ChoiceId);
                paperChoice.SelectCommand.Execute(null);

                Assert.True(paperChoice.IsSelected);
                Assert.All(paper.Options.Where(option => !ReferenceEquals(option, paperChoice)),
                    option => Assert.False(option.IsSelected));
                // The authoritative rebuild agrees with the document, with no second edit needed.
                Assert.Contains($"\"paper\":\"{paperChoice.ChoiceId}\"", vm.FotufilmDocument);
                FotufilmControlItem rebuiltPaper = vm.FotufilmControlGroups
                    .SelectMany(group => group.Items)
                    .First(item => item.Field == "paper");
                Assert.Equal(paperChoice.Label, Assert.Single(rebuiltPaper.Options, option => option.IsSelected).Label);

                // Chip pill: same immediate rule for a numeric chip control.
                FotufilmControlItem bleach = vm.FotufilmControlGroups
                    .SelectMany(group => group.Items)
                    .First(item => item.Field == "bleach");
                FotufilmControlOption chip = bleach.Options.First(option => !option.IsSelected);
                chip.SelectCommand.Execute(null);

                Assert.True(chip.IsSelected);
                Assert.All(bleach.Options.Where(option => !ReferenceEquals(option, chip)),
                    option => Assert.False(option.IsSelected));
                Assert.NotNull(vm.FotufilmDocument);
                FotufilmControlItem rebuiltBleach = vm.FotufilmControlGroups
                    .SelectMany(group => group.Items)
                    .First(item => item.Field == "bleach");
                Assert.Equal(chip.Label, Assert.Single(rebuiltBleach.Options, option => option.IsSelected).Label);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        /// <summary>A compact catalogue covering every rendered kind plus the filtered sections.</summary>
        private static string SampleCatalogue(string stock) => $$"""
        {
          "stock": "{{stock}}",
          "format": "35mm",
          "paper": "ektacolor-edge",
          "digitalReference": "auto-levels",
          "documentError": null,
          "controls": [
            {
              "field": "gauge", "title": "Gauge", "detail": "", "section": "filmStock",
              "sectionTitle": "Film Stock", "group": "film", "kind": "menu", "menu": "gauges",
              "availability": "always", "persistence": "bespoke",
              "choices": [
                {"id": "35mm", "label": "35 mm", "detail": "", "value": null},
                {"id": "120", "label": "120", "detail": "", "value": null}
              ],
              "defaultChoice": "35mm", "value": "35mm", "isSet": false,
              "admitted": true, "offered": true, "available": true
            },
            {
              "field": "push", "title": "Push", "detail": "", "section": "filmLab",
              "sectionTitle": "Lab", "group": "film", "kind": "slider", "availability": "developmentConditions",
              "persistence": "key", "storedKey": "push", "storedEncoding": "same",
              "scale": {"min": 0, "max": 2, "neutral": 0, "unit": "stops", "stops": [0, 1, 2],
                        "admittedMin": 0, "admittedMax": 2},
              "value": 0, "isSet": false, "moved": false,
              "admitted": true, "offered": true, "available": true
            },
            {
              "field": "bleach", "title": "Bleach Bypass", "detail": "", "section": "filmLab",
              "sectionTitle": "Lab", "group": "film", "kind": "chips", "availability": "colourNegative",
              "persistence": "key", "storedKey": "bleach", "storedEncoding": "same",
              "scale": {"min": 0, "max": 1, "neutral": 0, "unit": "percent", "stops": [],
                        "admittedMin": 0, "admittedMax": 1},
              "chips": [{"value": 0, "label": "Off"}, {"value": 0.5, "label": "Half"}, {"value": 1, "label": "Full"}],
              "value": 0, "isSet": false, "moved": false,
              "admitted": true, "offered": true, "available": true
            },
            {
              "field": "chromaticFringeAmount", "title": "Fringing", "detail": "", "section": "filmEmulsion",
              "sectionTitle": "Emulsion", "group": "film", "kind": "slider", "availability": "interlayerInhibition",
              "persistence": "key", "storedKey": "chromaticFringeAmount", "storedEncoding": "same",
              "scale": {"min": 0, "max": 1, "neutral": 0, "unit": "percent", "stops": [],
                        "admittedMin": 0, "admittedMax": 1},
              "value": 0, "isSet": false, "moved": false,
              "admitted": true, "offered": true, "available": true
            },
            {
              "field": "chromaticFringeRadius", "title": "Fringe Radius", "detail": "", "section": "filmEmulsion",
              "sectionTitle": "Emulsion", "group": "film", "kind": "slider", "availability": "interlayerInhibition",
              "persistence": "key", "storedKey": "chromaticFringeRadius", "storedEncoding": "same",
              "foldsUnder": "chromaticFringeAmount",
              "scale": {"min": 20, "max": 300, "neutral": 100, "unit": "micrometers", "stops": [],
                        "admittedMin": 20, "admittedMax": 300},
              "value": 100, "isSet": false, "moved": false,
              "admitted": true, "offered": false, "available": true
            },
            {
              "field": "localTone", "title": "Regional", "detail": "", "section": "lightExposure",
              "sectionTitle": "Exposure", "group": "light", "kind": "toggle", "availability": "always",
              "persistence": "key", "storedKey": "localTone", "storedEncoding": "same",
              "restingOn": true, "value": true, "isSet": false,
              "admitted": true, "offered": true, "available": true
            },
            {
              "field": "exposure", "title": "Exposure", "detail": "", "section": "lightExposure",
              "sectionTitle": "Exposure", "group": "light", "kind": "slider", "availability": "always",
              "persistence": "key", "storedKey": "exposure", "storedEncoding": "same",
              "scale": {"min": -2, "max": 2, "neutral": 0, "unit": "stops", "stops": [],
                        "admittedMin": -5, "admittedMax": 5},
              "value": 0, "isSet": false, "moved": false,
              "admitted": true, "offered": true, "available": true
            },
            {
              "field": "cameraPreflash", "title": "Camera Preflash", "detail": "", "section": "lightExposure",
              "sectionTitle": "Exposure", "group": "light", "kind": "slider", "availability": "film",
              "persistence": "key", "storedKey": "cameraPreflash", "storedEncoding": "same",
              "scale": {"min": 0, "max": 0.25, "neutral": 0, "unit": "percent", "stops": [],
                        "admittedMin": 0, "admittedMax": 0.25},
              "value": 0, "isSet": false, "moved": false,
              "admitted": true, "offered": true, "available": true
            },
            {
              "field": "grain", "title": "Grain", "detail": "", "section": "filmGrain",
              "sectionTitle": "Grain", "group": "film", "kind": "slider", "availability": "film",
              "persistence": "key", "storedKey": "grain", "storedEncoding": "same",
              "scale": {"min": 0, "max": 2, "neutral": 1, "unit": "multiplier", "stops": [],
                        "admittedMin": 0, "admittedMax": 2},
              "value": 1, "isSet": false, "moved": false,
              "admitted": true, "offered": true, "available": true
            },
            {
              "field": "paper", "title": "Output Medium", "detail": "", "section": "printPaper",
              "sectionTitle": "Output", "group": "print", "kind": "menu", "menu": "papers",
              "availability": "printStage", "persistence": "bespoke",
              "choices": [
                {"id": "ektacolor-edge", "label": "Kodak Ektacolor Edge Paper", "detail": "", "value": null},
                {"id": "lab-scan", "label": "Lab Scan", "detail": "", "value": null}
              ],
              "defaultChoice": "ektacolor-edge", "value": "ektacolor-edge", "isSet": false,
              "admitted": true, "offered": true, "available": true
            },
            {
              "field": "enlarger", "title": "Enlarger", "detail": "", "section": "printLamp",
              "sectionTitle": "Print", "group": "print", "kind": "menu", "menu": "fixed",
              "availability": "printStage", "persistence": "bespoke",
              "choices": [
                {"id": "diffuser", "label": "Diffuser", "detail": "", "value": null},
                {"id": "condenser", "label": "Condenser", "detail": "", "value": null}
              ],
              "defaultChoice": "diffuser", "value": "diffuser", "isSet": false,
              "admitted": true, "offered": true, "available": true
            },
            {
              "field": "stock", "title": "Film", "detail": "", "section": "filmStock",
              "sectionTitle": "Film Stock", "group": "film", "kind": "menu", "menu": "stocks",
              "availability": "always", "persistence": "bespoke",
              "choices": [{"id": "portra400", "label": "Portra 400", "detail": "", "value": null}],
              "defaultChoice": "portra400", "value": "portra400", "isSet": true,
              "admitted": true, "offered": true, "available": true
            }
          ]
        }
        """;
    }
}

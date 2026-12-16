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
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Fujify.Services;
using Fujify.Services.Camera.Fotufilm;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// Camera rendering-engine selection, the per-engine LUT rail and the
    /// embedded Fotufilm install assets. Native cases skip cleanly without a
    /// locally built fotufilm_ffi.dll; the recipe and embedded-asset checks are
    /// pure managed and always run.
    /// </summary>
    [Collection("RecipeSchema")]
    [Trait("Category", "Fast")]
    public class CameraEngineSelectionTests
    {
        private readonly ITestOutputHelper _output;

        public CameraEngineSelectionTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public void RecipeDefaultsToFujifierAndKeepsTheExistingJson()
        {
            var recipe = new RawEditParameters();
            Assert.Equal(RenderingEngine.Fujifier, recipe.RenderingEngine);
            Assert.Null(recipe.FotufilmStock);
            Assert.Null(recipe.FotufilmDocument);

            string json = JsonSerializer.Serialize(recipe);
            Assert.DoesNotContain("RenderingEngine", json);
            Assert.DoesNotContain("FotufilmStock", json);
            Assert.DoesNotContain("FotufilmDocument", json);
        }

        [Fact]
        public void EngineStockAndDocumentRoundTripThroughCloneAndCatalog()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"engine_recipe_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string photoPath = Path.Combine(tempDir, "camera.raw");
                File.WriteAllBytes(photoPath, new byte[64]);
                string catalogPath = Path.Combine(tempDir, "editor-catalog.json");

                var recipe = new RawEditParameters
                {
                    FilmProfile = FilmProfileId.ClassicChrome,
                    RenderingEngine = RenderingEngine.Fotufilm,
                    FotufilmStock = "astia100f",
                    FotufilmDocument = "{\"paper\":\"glossy\"}"
                };

                var cloned = recipe.Clone();
                Assert.Equal(RenderingEngine.Fotufilm, cloned.RenderingEngine);
                Assert.Equal("astia100f", cloned.FotufilmStock);
                Assert.Equal("{\"paper\":\"glossy\"}", cloned.FotufilmDocument);

                var writer = new PhotoCatalogService(catalogPath);
                writer.UpsertEntry(photoPath, cloned);
                writer.FlushSave();

                var reader = new PhotoCatalogService(catalogPath);
                Assert.True(reader.TryGetParameters(photoPath, out var restored));
                Assert.NotNull(restored);
                Assert.Equal(RenderingEngine.Fotufilm, restored!.RenderingEngine);
                Assert.Equal("astia100f", restored.FotufilmStock);
                Assert.Equal("{\"paper\":\"glossy\"}", restored.FotufilmDocument);

                string json = JsonSerializer.Serialize(recipe);
                Assert.Contains("\"RenderingEngine\":1", json);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void ResetAdjustmentsClearsTheEngineSelection()
        {
            var recipe = new RawEditParameters
            {
                RenderingEngine = RenderingEngine.Fotufilm,
                FotufilmStock = "astia100f",
                FotufilmDocument = "{}"
            };

            recipe.ResetAdjustments();

            Assert.Equal(RenderingEngine.Fujifier, recipe.RenderingEngine);
            Assert.Null(recipe.FotufilmStock);
            Assert.Null(recipe.FotufilmDocument);
        }

        [Fact]
        public void RailFollowsTheSelectedEngineAcrossAllThreeEngines()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"engine_rail_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var vm = new PhotoCameraViewModel(
                    catalogService: new PhotoCatalogService(Path.Combine(tempDir, "catalog.json"), persistToDisk: false),
                    lutService: new OfficialLutService(tempDir));
                try
                {
                    Assert.True(vm.IsFujifierEngine);
                    Assert.False(vm.IsSpektrafilmEngine);
                    Assert.Equal(vm.FilmOptions.Count, vm.RailOptions.Count);
                    Assert.All(vm.RailOptions, option => Assert.False(option.IsFotufilmStock));

                    vm.SelectRenderingEngine(RenderingEngine.Spektrafilm);
                    Assert.True(vm.IsSpektrafilmEngine);
                    Assert.False(vm.IsFujifierEngine);
                    // The rail lists the 20 vendored films; the paper selector lists 8 papers.
                    Assert.Equal(20, vm.RailOptions.Count);
                    Assert.All(vm.RailOptions, option =>
                    {
                        Assert.True(option.IsSpektrafilmFilm);
                        Assert.False(option.IsFotufilmStock);
                        Assert.False(string.IsNullOrWhiteSpace(option.SpektrafilmFilmId));
                    });
                    Assert.Equal(8, vm.SpektrafilmPaperOptions.Count);
                    Assert.False(vm.ShowSpektrafilmPaperSelector); // no film selected yet

                    vm.SelectRenderingEngine(RenderingEngine.Fotufilm);
                    Assert.True(vm.IsFotufilmEngine);
                    Assert.False(vm.IsFujifierEngine);

                    if (vm.RailOptions.Count == 0)
                    {
                        _output.WriteLine("SKIPPED rail stock checks: fotufilm_ffi is unavailable (" +
                                          (FotufilmNative.LoadError ?? "no load path") + ").");
                        Assert.False(FotufilmService.Instance.IsAvailable);
                        return;
                    }

                    Assert.Equal(47, vm.RailOptions.Count);
                    Assert.All(vm.RailOptions, option =>
                    {
                        Assert.True(option.IsFotufilmStock);
                        Assert.False(option.IsSpektrafilmFilm);
                        Assert.False(string.IsNullOrWhiteSpace(option.FotufilmStockId));
                        Assert.False(option.IsSelected);
                    });

                    var first = vm.RailOptions[0];
                    vm.SelectRailOptionCommand.Execute(first);
                    Assert.Equal(first.FotufilmStockId, vm.FotufilmStock);
                    Assert.True(first.IsSelected);
                    Assert.All(vm.RailOptions.Skip(1), option => Assert.False(option.IsSelected));

                    vm.SelectRenderingEngine(RenderingEngine.Fujifier);
                    Assert.True(vm.IsFujifierEngine);
                    Assert.Equal(vm.FilmOptions.Count, vm.RailOptions.Count);
                    Assert.All(vm.RailOptions, option => Assert.False(option.IsFotufilmStock));
                    Assert.Equal(first.FotufilmStockId, vm.FotufilmStock);
                }
                finally
                {
                    vm.Dispose();
                }
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void EmbeddedAssetsInstallFortySevenStocks()
        {
            Assert.True(FotufilmAssets.TryLoadEmbedded(out string[] stockJsons, out byte[] prior),
                "the Fotufilm stock JSONs and reflectance prior are not embedded in Fujifier.");
            Assert.Equal(47, stockJsons.Length);
            Assert.True(prior.Length > 0);
            Assert.All(stockJsons, json => Assert.Contains("\"id\"", json));

            if (!FotufilmNative.IsAvailable)
            {
                _output.WriteLine("SKIPPED native install: fotufilm_ffi is unavailable (" +
                                  (FotufilmNative.LoadError ?? "no load path") + ").");
                return;
            }

            var service = FotufilmService.Instance;
            Assert.True(service.InstallOnce(out string? error), error ?? "install returned false");
            var stocks = service.Stocks();
            Assert.NotNull(stocks);
            Assert.Equal(47, stocks!.Count);
        }

        [Fact]
        public async Task RecipeResetKeepsTheEngineAndItsStockOrFilm()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"engine_reset_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var vm = new PhotoCameraViewModel(
                    catalogService: new PhotoCatalogService(Path.Combine(tempDir, "catalog.json"), persistToDisk: false),
                    lutService: new OfficialLutService(tempDir));
                try
                {
                    // Fujifier: the look resets but the selected film profile survives.
                    vm.SelectFilmProfile(FilmProfileId.Acros);
                    vm.LutStrength = 35f;
                    vm.ResetRecipeCommand.Execute(null);
                    Assert.True(vm.IsFujifierEngine);
                    Assert.Equal(FilmProfileId.Acros, vm.FilmProfile);
                    Assert.Equal(100f, vm.LutStrength);

                    // Fotufilm: the stock survives, the edit document clears.
                    vm.SelectRenderingEngine(RenderingEngine.Fotufilm);
                    vm.SelectFotufilmStock("portra400");
                    if (FotufilmNative.IsAvailable)
                    {
                        await vm.FotufilmControlsLoadTask.WaitAsync(TimeSpan.FromSeconds(20));
                        if (vm.HasFotufilmControls)
                        {
                            FotufilmControlItem push = vm.FotufilmControlGroups
                                .SelectMany(group => group.Items)
                                .First(item => item.Field == "push");
                            push.Options[1].SelectCommand.Execute(null);
                            Assert.NotNull(vm.FotufilmDocument);
                        }
                    }
                    vm.ResetRecipeCommand.Execute(null);
                    Assert.True(vm.IsFotufilmEngine);
                    Assert.Equal("portra400", vm.FotufilmStock);
                    Assert.Null(vm.FotufilmDocument);

                    // Spektrafilm: the film and paper survive, the tuning document clears.
                    vm.SelectRenderingEngine(RenderingEngine.Spektrafilm);
                    vm.SelectSpektrafilmFilm("kodak_portra_400");
                    vm.SelectSpektrafilmPaper("kodak_2383");
                    SpektrafilmControlItem choice = vm.SpektrafilmControlGroups
                        .SelectMany(group => group.Items)
                        .First(control => control.IsDiscrete && control.Options.Count > 1);
                    choice.Options.First(option => !option.IsSelected).SelectCommand.Execute(null);
                    Assert.NotNull(vm.SpektrafilmOptionsJson);

                    vm.ResetRecipeCommand.Execute(null);
                    Assert.True(vm.IsSpektrafilmEngine);
                    Assert.Equal("kodak_portra_400", vm.SelectedSpektrafilmFilm);
                    Assert.Equal("kodak_2383", vm.SelectedSpektrafilmPaper);
                    Assert.Null(vm.SpektrafilmOptionsJson);
                    Assert.NotEmpty(vm.SpektrafilmControlGroups);
                }
                finally
                {
                    vm.Dispose();
                }
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void RecipePanelFoldsFromTheHeaderAndReopensExpanded()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"engine_fold_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                using var vm = new PhotoCameraViewModel(
                    catalogService: new PhotoCatalogService(Path.Combine(tempDir, "catalog.json"), persistToDisk: false),
                    lutService: new OfficialLutService(tempDir));

                Assert.True(vm.IsRecipePanelExpanded);

                vm.ToggleRecipePanelCommand.Execute(null);
                Assert.True(vm.IsRecipePanelOpen);
                Assert.True(vm.IsRecipePanelExpanded);

                vm.ToggleRecipeExpandedCommand.Execute(null);
                Assert.False(vm.IsRecipePanelExpanded);

                // Closing keeps the fold, but the next open always shows the body again.
                vm.ToggleRecipePanelCommand.Execute(null);
                Assert.False(vm.IsRecipePanelOpen);
                vm.ToggleRecipePanelCommand.Execute(null);
                Assert.True(vm.IsRecipePanelOpen);
                Assert.True(vm.IsRecipePanelExpanded);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }
    }
}

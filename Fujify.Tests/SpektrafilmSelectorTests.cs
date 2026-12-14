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
using Fujify.Services;
using Fujify.Services.Camera.Spektrafilm;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// Spektrafilm selector: the film/paper catalogue, the paper requirement per
    /// film type, the rail persistence, and compose-on-selection. Catalogue checks
    /// are pure managed (the manifest is embedded); the compose case skips cleanly
    /// without a locally built spektrafilm_ffi.dll.
    /// </summary>
    [Collection("RecipeSchema")]
    [Trait("Category", "Fast")]
    public class SpektrafilmSelectorTests
    {
        private readonly ITestOutputHelper _output;

        public SpektrafilmSelectorTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public void CatalogueListsTwentyFilmsAndEightPapers()
        {
            var service = SpektrafilmService.Instance;
            var films = service.Films();
            var papers = service.Papers();

            Assert.Equal(20, films.Count);
            Assert.Equal(8, papers.Count);
            Assert.Equal(4, films.Count(f => f.IsPositive));
            Assert.Equal(16, films.Count(f => !f.IsPositive));
            Assert.All(films, f => Assert.False(string.IsNullOrWhiteSpace(f.DisplayName)));
            Assert.All(papers, p => Assert.False(string.IsNullOrWhiteSpace(p.DisplayName)));
        }

        [Fact]
        public void PositiveFilmsScanDirectlyAndNegativesRequireTheDefaultPaper()
        {
            var service = SpektrafilmService.Instance;

            Assert.True(service.IsPositiveFilm("fujifilm_provia_100f"));
            Assert.True(service.IsPositiveFilm("kodak_kodachrome_64"));
            Assert.False(service.IsPositiveFilm("fujifilm_c200"));
            Assert.False(service.IsPositiveFilm("kodak_portra_400"));

            Assert.Null(service.RequiredPaper("fujifilm_provia_100f"));
            Assert.Equal(SpektrafilmService.DefaultPaperId, service.RequiredPaper("kodak_portra_400"));
            Assert.Contains(service.Papers(), p => p.Id == SpektrafilmService.DefaultPaperId);
        }

        [Fact]
        public void SelectingANegativeFilmPersistsTheDefaultPaperAndShowsTheSelector()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"spektra_select_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                using var vm = new PhotoCameraViewModel(
                    catalogService: new PhotoCatalogService(Path.Combine(tempDir, "catalog.json"), persistToDisk: false),
                    lutService: new OfficialLutService(tempDir));

                vm.SelectRenderingEngine(RenderingEngine.Spektrafilm);
                Assert.True(vm.IsSpektrafilmEngine);
                Assert.Equal(20, vm.RailOptions.Count);

                var negative = vm.RailOptions.First(o =>
                    string.Equals(o.SpektrafilmFilmId, "kodak_portra_400", StringComparison.Ordinal));
                vm.SelectRailOptionCommand.Execute(negative);

                Assert.Equal("kodak_portra_400", vm.SelectedSpektrafilmFilm);
                Assert.Equal(SpektrafilmService.DefaultPaperId, vm.SelectedSpektrafilmPaper);
                Assert.True(vm.ShowSpektrafilmPaperSelector);
                Assert.True(negative.IsSelected);

                vm.SelectSpektrafilmPaper("kodak_2383");
                Assert.Equal("kodak_2383", vm.SelectedSpektrafilmPaper);
                Assert.Contains(vm.SpektrafilmPaperOptions, p => p.Id == "kodak_2383" && p.IsSelected);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void SelectingAPositiveFilmClearsThePaperAndHidesTheSelector()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"spektra_positive_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                using var vm = new PhotoCameraViewModel(
                    catalogService: new PhotoCatalogService(Path.Combine(tempDir, "catalog.json"), persistToDisk: false),
                    lutService: new OfficialLutService(tempDir));

                vm.SelectRenderingEngine(RenderingEngine.Spektrafilm);

                var negative = vm.RailOptions.First(o =>
                    string.Equals(o.SpektrafilmFilmId, "kodak_portra_400", StringComparison.Ordinal));
                vm.SelectRailOptionCommand.Execute(negative);
                Assert.Equal(SpektrafilmService.DefaultPaperId, vm.SelectedSpektrafilmPaper);

                var positive = vm.RailOptions.First(o =>
                    string.Equals(o.SpektrafilmFilmId, "fujifilm_provia_100f", StringComparison.Ordinal));
                vm.SelectRailOptionCommand.Execute(positive);

                Assert.Equal("fujifilm_provia_100f", vm.SelectedSpektrafilmFilm);
                Assert.Null(vm.SelectedSpektrafilmPaper);
                Assert.False(vm.ShowSpektrafilmPaperSelector);
                Assert.True(positive.IsSelected);

                // A paper cannot be assigned to a direct-scan positive film.
                vm.SelectSpektrafilmPaper("kodak_2383");
                Assert.Null(vm.SelectedSpektrafilmPaper);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void ComposeOnSelectionYieldsASaneDisplaySrgbCube()
        {
            if (!SpektrafilmNative.IsAvailable)
            {
                _output.WriteLine("SKIPPED compose: spektrafilm_ffi is unavailable (" +
                                  (SpektrafilmService.Instance.AvailabilityError ?? "no load path") + ").");
                return;
            }

            string tempDir = Path.Combine(Path.GetTempPath(), $"spektra_compose_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                using var vm = new PhotoCameraViewModel(
                    catalogService: new PhotoCatalogService(Path.Combine(tempDir, "catalog.json"), persistToDisk: false),
                    lutService: new OfficialLutService(tempDir));

                vm.SelectRenderingEngine(RenderingEngine.Spektrafilm);
                var negative = vm.RailOptions.First(o =>
                    string.Equals(o.SpektrafilmFilmId, "kodak_portra_400", StringComparison.Ordinal));
                vm.SelectRailOptionCommand.Execute(negative);

                Assert.True(vm.ComposeSpektrafilmPreviewBlocking(),
                    "compose-on-selection did not produce a preview cube.");

                SpektrafilmPreviewLut? lut = vm.CurrentSpektrafilmPreviewLut;
                Assert.NotNull(lut);
                Assert.Equal("kodak_portra_400", lut!.FilmId);
                Assert.Equal(SpektrafilmService.DefaultPaperId, lut.PaperId);
                Assert.Equal(65, lut.Dimension);
                Assert.Equal(65 * 65 * 65 * 3, lut.Rgb.Length);
                Assert.All(lut.Rgb, value =>
                {
                    Assert.True(float.IsFinite(value));
                    Assert.InRange(value, 0f, 1f);
                });
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void ChoicePillRepaintsItsOwnRowOnTheClick()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"spektra_pill_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                using var vm = new PhotoCameraViewModel(
                    catalogService: new PhotoCatalogService(Path.Combine(tempDir, "catalog.json"), persistToDisk: false),
                    lutService: new OfficialLutService(tempDir));

                vm.SelectRenderingEngine(RenderingEngine.Spektrafilm);
                vm.SelectSpektrafilmFilm("kodak_portra_400");

                SpektrafilmControlItem item = vm.SpektrafilmControlGroups
                    .SelectMany(group => group.Items)
                    .First(control => control.IsDiscrete && control.Options.Count > 1);
                SpektrafilmControlOption option = item.Options.First(candidate => !candidate.IsSelected);
                option.SelectCommand.Execute(null);

                // The click paints its own row synchronously; the owner's refresh stays authoritative.
                Assert.True(option.IsSelected);
                Assert.All(item.Options.Where(candidate => !ReferenceEquals(candidate, option)),
                    candidate => Assert.False(candidate.IsSelected));
                Assert.NotNull(vm.SpektrafilmOptionsJson);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }
    }
}

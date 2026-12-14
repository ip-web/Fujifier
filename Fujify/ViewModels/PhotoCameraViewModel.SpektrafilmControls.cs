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
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Fujify.Services.Camera.Spektrafilm;

namespace Fujify.ViewModels
{
    /// <summary>
    /// The Spektrafilm engine's film rail and print-paper selector: lists the
    /// vendored films and papers, persists the selection into the recipe and
    /// composes the 65^3 preview LUT on selection. The composed cube drives the
    /// CPU and Android GL previews through
    /// <see cref="CurrentSpektrafilmPreviewLut"/>; capture lands in a later step.
    /// </summary>
    public sealed partial class PhotoCameraViewModel
    {
        private readonly SpektrafilmPreviewLutTracker _spektrafilmPreviewLut = new();

        /// <summary>The print papers shown when a negative (non-reversal) film is selected.</summary>
        public ObservableCollection<CameraPaperOption> SpektrafilmPaperOptions { get; } = new();

        public ICommand SelectSpektrafilmPaperCommand { get; private set; } = null!;

        /// <summary>The selected film id, or null when the engine has no film yet.</summary>
        public string? SelectedSpektrafilmFilm => _recipe.SpektrafilmFilm;

        /// <summary>The selected print paper, or null for a direct-scan positive film.</summary>
        public string? SelectedSpektrafilmPaper => _recipe.SpektrafilmPaper;

        public string SelectedSpektrafilmFilmName =>
            string.IsNullOrWhiteSpace(_recipe.SpektrafilmFilm)
                ? string.Empty
                : SpektrafilmService.FilmDisplayName(_recipe.SpektrafilmFilm!);

        /// <summary>
        /// True when the Spektrafilm engine has a negative film selected, so the
        /// paper selector is meaningful. Positive films scan directly and hide it.
        /// </summary>
        public bool ShowSpektrafilmPaperSelector =>
            IsSpektrafilmEngine &&
            !string.IsNullOrWhiteSpace(_recipe.SpektrafilmFilm) &&
            !SpektrafilmService.Instance.IsPositiveFilm(_recipe.SpektrafilmFilm);

        /// <summary>The current composed preview cube (display sRGB, 65^3) read by the CPU and GL previews.</summary>
        public SpektrafilmPreviewLut? CurrentSpektrafilmPreviewLut => _spektrafilmPreviewLut.Current;

        private void InitializeSpektrafilmControls()
        {
            SelectSpektrafilmPaperCommand = new RelayCommand<string>(paperId =>
            {
                if (!string.IsNullOrWhiteSpace(paperId) && IsSpektrafilmEngine)
                {
                    SelectSpektrafilmPaper(paperId);
                }
            });
        }

        /// <summary>
        /// Selects a film from the rail. A positive film clears the paper (it scans
        /// directly); a negative film keeps the current paper or falls back to the
        /// default. Persists the recipe fields and composes the preview cube.
        /// </summary>
        public void SelectSpektrafilmFilm(string filmId)
        {
            if (string.IsNullOrWhiteSpace(filmId)) return;
            _recipe.SpektrafilmFilm = filmId;

            if (SpektrafilmService.Instance.IsPositiveFilm(filmId))
            {
                _recipe.SpektrafilmPaper = null;
            }
            else if (string.IsNullOrWhiteSpace(_recipe.SpektrafilmPaper))
            {
                _recipe.SpektrafilmPaper = SpektrafilmService.DefaultPaperId;
            }

            SyncRailSelection();
            RebuildSpektrafilmPaperOptions();
            OnPropertyChanged(nameof(SelectedSpektrafilmFilm));
            OnPropertyChanged(nameof(SelectedSpektrafilmFilmName));
            OnPropertyChanged(nameof(SelectedSpektrafilmPaper));
            OnPropertyChanged(nameof(ShowSpektrafilmPaperSelector));
            if (IsSpektrafilmEngine) RequestSpektrafilmPreviewLut();
        }

        public void SelectSpektrafilmPaper(string paperId)
        {
            if (string.IsNullOrWhiteSpace(paperId)) return;
            // A positive film scans directly and never carries a paper.
            if (SpektrafilmService.Instance.IsPositiveFilm(_recipe.SpektrafilmFilm)) return;
            _recipe.SpektrafilmPaper = paperId;
            foreach (CameraPaperOption option in SpektrafilmPaperOptions)
            {
                option.IsSelected = string.Equals(option.Id, paperId, StringComparison.Ordinal);
            }
            OnPropertyChanged(nameof(SelectedSpektrafilmPaper));
            if (IsSpektrafilmEngine) RequestSpektrafilmPreviewLut();
        }

        private void RebuildSpektrafilmPaperOptions()
        {
            SpektrafilmPaperOptions.Clear();
            if (!IsSpektrafilmEngine) return;
            string? selected = _recipe.SpektrafilmPaper;
            foreach (SpektrafilmPaperInfo paper in SpektrafilmService.Instance.Papers())
            {
                SpektrafilmPaperOptions.Add(new CameraPaperOption(
                    paper.Id,
                    paper.DisplayName,
                    string.Equals(paper.Id, selected, StringComparison.Ordinal)));
            }
        }

        /// <summary>
        /// Composes (or reuses) the selected film/paper cube off the UI thread and
        /// hands it to the CPU and GL preview paths. Runs on film/paper/engine
        /// selection only; the frame loop reads the cached cube. A missing native
        /// library or a failed compose keeps the Fujifier preview and reports why
        /// instead of breaking the viewfinder.
        /// </summary>
        private void RequestSpektrafilmPreviewLut()
        {
            if (!IsSpektrafilmEngine) return;
            string? film = _recipe.SpektrafilmFilm;
            if (string.IsNullOrWhiteSpace(film))
            {
                _spektrafilmPreviewLut.Reset();
                ApplyBurstStatus(() => StatusMessage = "Select a Spektrafilm film.");
                _ = Task.Run(SyncGpuPreviewShader);
                return;
            }
            string? paper = ResolveSpektrafilmPaper(film!);
            string optionsKey = SpektrafilmOptions.CreateDefault().CacheKey();
            if (!_spektrafilmPreviewLut.TryBeginRequest(film!, paper, optionsKey, out int generation))
            {
                // Cached for this film/paper: reuse it without recomposing.
                return;
            }

            ApplyBurstStatus(() => StatusMessage = "Composing Spektrafilm preview...");
            _ = Task.Run(() => ComposeSpektrafilmPreview(film!, paper, generation));
        }

        /// <summary>
        /// Synchronous compose of the current selection, for tests and headless
        /// hosts. Returns true when a composed cube is in the tracker.
        /// </summary>
        internal bool ComposeSpektrafilmPreviewBlocking()
        {
            if (!IsSpektrafilmEngine) return false;
            string? film = _recipe.SpektrafilmFilm;
            if (string.IsNullOrWhiteSpace(film)) return false;
            string? paper = ResolveSpektrafilmPaper(film!);
            string optionsKey = SpektrafilmOptions.CreateDefault().CacheKey();
            if (!_spektrafilmPreviewLut.TryBeginRequest(film!, paper, optionsKey, out int generation))
            {
                return _spektrafilmPreviewLut.Current != null;
            }
            return ComposeSpektrafilmPreview(film!, paper, generation);
        }

        private string? ResolveSpektrafilmPaper(string film)
        {
            if (SpektrafilmService.Instance.IsPositiveFilm(film))
            {
                _recipe.SpektrafilmPaper = null;
                return null;
            }
            if (string.IsNullOrWhiteSpace(_recipe.SpektrafilmPaper))
            {
                _recipe.SpektrafilmPaper = SpektrafilmService.DefaultPaperId;
            }
            return _recipe.SpektrafilmPaper;
        }

        private bool ComposeSpektrafilmPreview(string film, string? paper, int generation)
        {
            bool ok = SpektrafilmService.Instance.TryComposePreviewLut(
                film, paper, out SpektrafilmPreviewLut? lut, out string? error);
            if (!_spektrafilmPreviewLut.TryComplete(generation, ok ? lut : null)) return ok;
            ApplyBurstStatus(() => StatusMessage = ok && lut != null
                ? $"Spektrafilm ready: {SpektrafilmService.FilmDisplayName(film)}"
                : $"Spektrafilm preview unavailable ({(error ?? "compose failed")}); using the Fujifier preview.");
            SyncGpuPreviewShader();
            return ok && lut != null;
        }
    }
}

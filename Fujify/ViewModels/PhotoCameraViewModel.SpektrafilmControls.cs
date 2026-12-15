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
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Fujify.Services.Camera.Spektrafilm;

namespace Fujify.ViewModels
{
    /// <summary>
    /// The Spektrafilm engine's film rail, print-paper selector and tuning panel.
    /// Lists the vendored films and papers, persists the selection and the sparse
    /// tuning document into the recipe, and composes the 65^3 preview LUT through
    /// the same options the capture path decodes. The composed cube drives the CPU
    /// and Android GL previews through <see cref="CurrentSpektrafilmPreviewLut"/>.
    /// </summary>
    public sealed partial class PhotoCameraViewModel
    {
        /// <summary>Quiet period after the last tuning edit before the 65^3 preview LUT is recomposed.</summary>
        internal static int SpektrafilmRecomposeDebounceMs = 180;

        private readonly SpektrafilmPreviewLutTracker _spektrafilmPreviewLut = new();
        private CancellationTokenSource? _spektrafilmPreviewDebounce;
        private SpektrafilmTuning _spektrafilmTuning = SpektrafilmTuning.CreateDefault();
        private bool _hasSpektrafilmControls;

        /// <summary>The print papers shown when a negative (non-reversal) film is selected.</summary>
        public ObservableCollection<CameraPaperOption> SpektrafilmPaperOptions { get; } = new();

        /// <summary>The Film / Print / Scan tuning blocks, in panel order.</summary>
        public ObservableCollection<SpektrafilmControlGroup> SpektrafilmControlGroups { get; } = new();

        public ICommand SelectSpektrafilmPaperCommand { get; private set; } = null!;
        public ICommand ResetSpektrafilmControlsCommand { get; private set; } = null!;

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

        /// <summary>
        /// True when the engine has a film and the catalogue can offer its tuning
        /// blocks. The panel binds to this, so a missing film leaves no dead controls.
        /// </summary>
        public bool HasSpektrafilmControls
        {
            get => _hasSpektrafilmControls;
            private set => SetProperty(ref _hasSpektrafilmControls, value);
        }

        /// <summary>The current composed preview cube (display sRGB, 65^3) read by the CPU and GL previews.</summary>
        public SpektrafilmPreviewLut? CurrentSpektrafilmPreviewLut => _spektrafilmPreviewLut.Current;

        /// <summary>
        /// The sparse tuning document persisted in the recipe. Exposed for the
        /// capture/preview parity tests, which assert both paths decode it alike.
        /// </summary>
        internal string? SpektrafilmOptionsJson => _recipe.SpektrafilmOptions;

        private void InitializeSpektrafilmControls()
        {
            SelectSpektrafilmPaperCommand = new RelayCommand<string>(paperId =>
            {
                if (!string.IsNullOrWhiteSpace(paperId) && IsSpektrafilmEngine)
                {
                    SelectSpektrafilmPaper(paperId);
                }
            });
            ResetSpektrafilmControlsCommand = new RelayCommand(ResetSpektrafilmControls);
        }

        /// <summary>
        /// Selects a film from the rail. A positive film clears the paper (it scans
        /// directly); a negative film keeps the current paper or falls back to the
        /// default. Persists the recipe fields, refreshes the tuning panel and
        /// composes the preview cube.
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
            RefreshSpektrafilmControls();
            OnPropertyChanged(nameof(SelectedSpektrafilmFilm));
            OnPropertyChanged(nameof(SelectedSpektrafilmFilmName));
            OnPropertyChanged(nameof(SelectedSpektrafilmPaper));
            OnPropertyChanged(nameof(ShowSpektrafilmPaperSelector));
            if (IsSpektrafilmEngine) RequestSpektrafilmPreviewLut();
            PersistCameraLook();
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
            // The paper decides the print block's visibility and scan-correction availability.
            RefreshSpektrafilmControls();
            OnPropertyChanged(nameof(SelectedSpektrafilmPaper));
            if (IsSpektrafilmEngine) RequestSpektrafilmPreviewLut();
            PersistCameraLook();
        }

        /// <summary>
        /// Decodes the recipe's tuning document and rebuilds the control groups.
        /// Runs on film, paper, engine and recipe changes; an edit only refreshes
        /// the existing items so a slider drag keeps its thumb. Pass
        /// <paramref name="resetTuning"/> to fall back to the engine defaults.
        /// </summary>
        internal void RefreshSpektrafilmControls(bool resetTuning = false)
        {
            if (resetTuning) _recipe.SpektrafilmOptions = null;
            if (!IsSpektrafilmEngine || string.IsNullOrWhiteSpace(_recipe.SpektrafilmFilm))
            {
                _spektrafilmTuning = SpektrafilmTuning.CreateDefault();
                SpektrafilmControlGroups.Clear();
                HasSpektrafilmControls = false;
                return;
            }

            _spektrafilmTuning = SpektrafilmTuning.Decode(_recipe.SpektrafilmOptions);
            RebuildSpektrafilmControlGroups();
        }

        private void RebuildSpektrafilmControlGroups()
        {
            SpektrafilmControlGroups.Clear();
            if (!IsSpektrafilmEngine || string.IsNullOrWhiteSpace(_recipe.SpektrafilmFilm))
            {
                HasSpektrafilmControls = false;
                return;
            }

            bool hasPrintPaper = SpektrafilmHasPrintPaper();
            bool directScanAvailable = SpektrafilmDirectScanAvailable();
            foreach (SpektrafilmCatalogueGroup group in SpektrafilmCatalogue.Groups)
            {
                if (!SpektrafilmCatalogue.IsGroupVisible(group.Id, hasPrintPaper)) continue;
                var items = new List<SpektrafilmControlItem>(group.Controls.Count);
                foreach (SpektrafilmControl control in group.Controls)
                {
                    SpektrafilmControlItem item = SpektrafilmControlItem.Create(
                        control,
                        _spektrafilmTuning,
                        OnSpektrafilmNumber,
                        OnSpektrafilmFlag,
                        OnSpektrafilmChoice);
                    item.IsVisible = SpektrafilmCatalogue.IsControlVisible(
                        control, _spektrafilmTuning, directScanAvailable);
                    items.Add(item);
                }
                if (items.Count > 0)
                {
                    SpektrafilmControlGroups.Add(new SpektrafilmControlGroup(group.Title, items));
                }
            }
            HasSpektrafilmControls = SpektrafilmControlGroups.Count > 0;
        }

        /// <summary>
        /// Re-reads every row from the live tuning: a control can appear or vanish
        /// (DIR sliders, preflash shifts, chemistry gammas, scanner levels, knee
        /// bounds) without recreating the item instance.
        /// </summary>
        private void RefreshSpektrafilmItemState()
        {
            if (!IsSpektrafilmEngine || string.IsNullOrWhiteSpace(_recipe.SpektrafilmFilm)) return;
            bool directScanAvailable = SpektrafilmDirectScanAvailable();
            foreach (SpektrafilmControlGroup group in SpektrafilmControlGroups)
            {
                foreach (SpektrafilmControlItem item in group.Items)
                {
                    SpektrafilmControl? control = SpektrafilmCatalogue.Control(item.Field);
                    if (control == null) continue;
                    item.IsVisible = SpektrafilmCatalogue.IsControlVisible(
                        control, _spektrafilmTuning, directScanAvailable);
                    item.Refresh();
                }
            }
        }

        private double OnSpektrafilmNumber(SpektrafilmControl control, double value)
        {
            if (!_spektrafilmTuning.TrySetNumber(control.Id, value))
            {
                return _spektrafilmTuning.Number(control.Id);
            }
            PersistSpektrafilmTuning();
            RefreshSpektrafilmItemState();
            ScheduleSpektrafilmPreviewLut();
            return _spektrafilmTuning.Number(control.Id);
        }

        private bool OnSpektrafilmFlag(SpektrafilmControl control, bool value)
        {
            if (!_spektrafilmTuning.TrySetFlag(control.Id, value))
            {
                return _spektrafilmTuning.Flag(control.Id);
            }
            PersistSpektrafilmTuning();
            RefreshSpektrafilmItemState();
            ScheduleSpektrafilmPreviewLut();
            return _spektrafilmTuning.Flag(control.Id);
        }

        private void OnSpektrafilmChoice(SpektrafilmControl control, string choiceId)
        {
            int code = control.DefaultCode;
            foreach (SpektrafilmChoice choice in control.Choices)
            {
                if (string.Equals(choice.Id, choiceId, StringComparison.Ordinal))
                {
                    code = choice.Code;
                    break;
                }
            }
            if (!_spektrafilmTuning.TrySetChoice(control.Id, code)) return;
            PersistSpektrafilmTuning();
            RefreshSpektrafilmItemState();
            ScheduleSpektrafilmPreviewLut();
        }

        private void ResetSpektrafilmControls()
        {
            if (!IsSpektrafilmEngine) return;
            RefreshSpektrafilmControls(resetTuning: true);
            ScheduleSpektrafilmPreviewLut();
            PersistCameraLook();
        }

        private void PersistSpektrafilmTuning()
        {
            // The recipe carries the edit immediately (capture reads it), while the
            // preview cube is recomposed after the user stops moving the control.
            _recipe.SpektrafilmOptions = _spektrafilmTuning.Encode();
            PersistCameraLook();
        }

        /// <summary>
        /// Coalesces rapid slider moves into one preview recompose. The tracker keys
        /// on (film, paper, options), so a debounced request that matches the live
        /// cube is a cheap no-op.
        /// </summary>
        private void ScheduleSpektrafilmPreviewLut()
        {
            CancellationTokenSource? previous = _spektrafilmPreviewDebounce;
            var cts = new CancellationTokenSource();
            _spektrafilmPreviewDebounce = cts;
            try { previous?.Cancel(); } catch (ObjectDisposedException) { }
            previous?.Dispose();

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(SpektrafilmRecomposeDebounceMs, cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                if (cts.IsCancellationRequested) return;
                ApplyBurstStatus(RequestSpektrafilmPreviewLut);
            });
        }

        private void DisposeSpektrafilmControls()
        {
            try { _spektrafilmPreviewDebounce?.Cancel(); } catch (ObjectDisposedException) { }
            _spektrafilmPreviewDebounce?.Dispose();
            _spektrafilmPreviewDebounce = null;
        }

        /// <summary>
        /// The paper the panel and the preview actually use: a positive film scans
        /// directly, a negative falls back to the default print paper. Pure (unlike
        /// <see cref="ResolveSpektrafilmPaper"/>, which persists the fallback).
        /// </summary>
        private string? PanelSpektrafilmPaper()
        {
            if (string.IsNullOrWhiteSpace(_recipe.SpektrafilmFilm)) return null;
            if (SpektrafilmService.Instance.IsPositiveFilm(_recipe.SpektrafilmFilm)) return null;
            return string.IsNullOrWhiteSpace(_recipe.SpektrafilmPaper)
                ? SpektrafilmService.DefaultPaperId
                : _recipe.SpektrafilmPaper;
        }

        private bool SpektrafilmHasPrintPaper() => PanelSpektrafilmPaper() != null;

        private bool SpektrafilmDirectScanAvailable() =>
            SpektrafilmService.Instance.IsPositiveFilm(_recipe.SpektrafilmFilm) ||
            SpektrafilmHasPrintPaper();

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
        /// Composes (or reuses) the selected film/paper/options cube off the UI
        /// thread and hands it to the CPU and GL preview paths. Runs on selection
        /// and debounced tuning changes; the frame loop reads the cached cube. A
        /// missing native library or a failed compose keeps the Fujifier preview and
        /// reports why instead of breaking the viewfinder.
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
            SpektrafilmOptions options = CurrentSpektrafilmOptions(film!, paper);
            string optionsKey = options.CacheKey();
            if (!_spektrafilmPreviewLut.TryBeginRequest(film!, paper, optionsKey, out int generation))
            {
                // Cached for this film/paper/options: reuse it without recomposing.
                return;
            }

            ApplyBurstStatus(() => StatusMessage = "Composing Spektrafilm preview...");
            _ = Task.Run(() => ComposeSpektrafilmPreview(film!, paper, options, generation));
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
            SpektrafilmOptions options = CurrentSpektrafilmOptions(film!, paper);
            string optionsKey = options.CacheKey();
            if (!_spektrafilmPreviewLut.TryBeginRequest(film!, paper, optionsKey, out int generation))
            {
                return _spektrafilmPreviewLut.Current != null;
            }
            return ComposeSpektrafilmPreview(film!, paper, options, generation);
        }

        /// <summary>
        /// The option arrays the preview composes with, decoded with the same
        /// helper and the same direct-scan rule the capture router uses.
        /// </summary>
        internal SpektrafilmOptions CurrentSpektrafilmOptions(string film, string? paper)
        {
            SpektrafilmTuning tuning = SpektrafilmTuning.Decode(_recipe.SpektrafilmOptions);
            bool directScanAvailable = SpektrafilmService.Instance.IsPositiveFilm(film) || paper != null;
            return tuning.ToOptions(directScanAvailable);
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

        private bool ComposeSpektrafilmPreview(
            string film, string? paper, SpektrafilmOptions options, int generation)
        {
            bool ok = SpektrafilmService.Instance.TryComposePreviewLut(
                film, paper, options, out SpektrafilmPreviewLut? lut, out string? error);
            if (!_spektrafilmPreviewLut.TryComplete(generation, ok ? lut : null)) return ok;
            ApplyBurstStatus(() => StatusMessage = ok && lut != null
                ? $"Spektrafilm ready: {SpektrafilmService.FilmDisplayName(film)}"
                : $"Spektrafilm preview unavailable ({(error ?? "compose failed")}); using the Fujifier preview.");
            SyncGpuPreviewShader();
            return ok && lut != null;
        }
    }
}

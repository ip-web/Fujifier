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
using System.Threading;
using System.Windows.Input;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using Fujify.Services.Camera.Fotufilm;

namespace Fujify.ViewModels
{
    /// <summary>
    /// The Fotufilm engine's catalogue-driven recipe controls: loads the selected stock's
    /// catalogue, edits the sparse document, persists it into the recipe and debounces the
    /// live preview recompose. Fujifier never populates this panel.
    /// </summary>
    public sealed partial class PhotoCameraViewModel
    {
        /// <summary>Quiet period after the last edit before the 65^3 preview LUT is recomposed.</summary>
        internal static int FotufilmRecomposeDebounceMs = 180;

        private FotufilmRecipeController? _fotufilmRecipe;
        private CancellationTokenSource? _fotufilmPreviewDebounce;
        private int _fotufilmControlsGeneration;
        private bool _hasFotufilmControls;
        private Task _fotufilmControlsLoad = Task.CompletedTask;

        /// <summary>Test hook: the latest catalogue load started by
        /// <see cref="RefreshFotufilmControls"/>; completed before any load started.</summary>
        internal Task FotufilmControlsLoadTask => _fotufilmControlsLoad;

        public ObservableCollection<FotufilmControlGroup> FotufilmControlGroups { get; } = new();

        /// <summary>The current Fotufilm edit as persisted in the recipe; null = engine default.</summary>
        public string? FotufilmDocument => _recipe.FotufilmDocument;

        /// <summary>
        /// True when the selected Fotufilm stock has a loaded catalogue. The panel binds to this,
        /// so a missing native engine or failed catalogue leaves no dead controls on screen.
        /// </summary>
        public bool HasFotufilmControls
        {
            get => _hasFotufilmControls;
            private set => SetProperty(ref _hasFotufilmControls, value);
        }

        public ICommand ResetFotufilmControlsCommand { get; private set; } = null!;

        private void InitializeFotufilmControls()
        {
            ResetFotufilmControlsCommand = new RelayCommand(ResetFotufilmControls);
        }

        /// <summary>
        /// Loads the selected stock's catalogue off the UI thread. <paramref name="resetDocument"/>
        /// starts the stock at its engine defaults (stock changes and recipe resets do).
        /// </summary>
        private void RefreshFotufilmControls(bool resetDocument)
        {
            int generation = ++_fotufilmControlsGeneration;

            if (!IsFotufilmEngine || string.IsNullOrWhiteSpace(_recipe.FotufilmStock))
            {
                ClearFotufilmControls();
                return;
            }

            string stock = _recipe.FotufilmStock!;
            if (resetDocument) _recipe.FotufilmDocument = null;
            string? documentJson = _recipe.FotufilmDocument;

            _fotufilmRecipe = null;
            if (HasFotufilmControls)
            {
                FotufilmControlGroups.Clear();
                HasFotufilmControls = false;
            }

            _fotufilmControlsLoad = Task.Run(() =>
            {
                var controller = new FotufilmRecipeController(
                    stock, documentJson, json => FotufilmService.Instance.Catalogue(stock, json));
                bool loaded = controller.TryLoad(out string? error);

                ApplyBurstStatus(() =>
                {
                    if (generation != _fotufilmControlsGeneration) return;
                    if (!loaded)
                    {
                        System.Diagnostics.Debug.WriteLine(
                            $"[PhotoCamera] Fotufilm catalogue unavailable for {stock}: {error ?? "unknown"}");
                        _fotufilmRecipe = null;
                        FotufilmControlGroups.Clear();
                        HasFotufilmControls = false;
                        return;
                    }
                    _fotufilmRecipe = controller;
                    RebuildFotufilmControlGroups();
                });
            });
        }

        private void ClearFotufilmControls()
        {
            _fotufilmControlsGeneration++;
            _fotufilmRecipe = null;
            _fotufilmControlsLoad = Task.CompletedTask;
            FotufilmControlGroups.Clear();
            HasFotufilmControls = false;
        }

        private void RebuildFotufilmControlGroups()
        {
            FotufilmControlGroups.Clear();
            if (_fotufilmRecipe == null)
            {
                HasFotufilmControls = false;
                return;
            }

            foreach (FotufilmControlGroupData group in _fotufilmRecipe.VisibleGroups())
            {
                var items = new System.Collections.Generic.List<FotufilmControlItem>();
                foreach (FotufilmControl control in group.Controls)
                {
                    items.Add(FotufilmControlItem.Create(
                        control,
                        _fotufilmRecipe.Document,
                        OnFotufilmNumber,
                        OnFotufilmFlag,
                        OnFotufilmChoice));
                }
                if (items.Count > 0) FotufilmControlGroups.Add(new FotufilmControlGroup(group.Title, items));
            }
            HasFotufilmControls = FotufilmControlGroups.Count > 0;
        }

        private void OnFotufilmNumber(string field, double value)
        {
            if (_fotufilmRecipe == null || !_fotufilmRecipe.ApplyNumber(field, value)) return;
            AfterFotufilmEdit(structural: false);
        }

        private void OnFotufilmFlag(string field, bool value)
        {
            if (_fotufilmRecipe == null || !_fotufilmRecipe.ApplyFlag(field, value)) return;
            AfterFotufilmEdit(structural: true);
        }

        private void OnFotufilmChoice(string field, string? choice)
        {
            if (_fotufilmRecipe == null || !_fotufilmRecipe.ApplyChoice(field, choice)) return;
            AfterFotufilmEdit(structural: true);
        }

        private void AfterFotufilmEdit(bool structural)
        {
            // The recipe carries the edit immediately (capture reads it), while the preview
            // cube is recomposed after the user stops moving the control.
            _recipe.FotufilmDocument = _fotufilmRecipe!.PersistableDocumentJson;
            if (structural) RebuildFotufilmControlGroups();
            else RefreshFotufilmVisibility();
            ScheduleFotufilmPreviewLut();
            PersistCameraLook();
        }

        private void RefreshFotufilmVisibility()
        {
            if (_fotufilmRecipe?.Catalogue == null) return;
            foreach (FotufilmControlGroup group in FotufilmControlGroups)
            {
                foreach (FotufilmControlItem item in group.Items)
                {
                    FotufilmControl? control = _fotufilmRecipe.Catalogue.Control(item.Field);
                    if (control != null) item.IsVisible = _fotufilmRecipe.IsControlVisible(control);
                }
            }
        }

        private void ResetFotufilmControls()
        {
            if (_fotufilmRecipe == null || !_fotufilmRecipe.Reset()) return;
            _recipe.FotufilmDocument = null;
            RebuildFotufilmControlGroups();
            ScheduleFotufilmPreviewLut();
            PersistCameraLook();
        }

        /// <summary>
        /// Coalesces rapid slider moves into one preview recompose. The tracker already keys on
        /// (stock, document), so a debounced request that matches the live cube is a cheap no-op.
        /// </summary>
        private void ScheduleFotufilmPreviewLut()
        {
            CancellationTokenSource? previous = _fotufilmPreviewDebounce;
            var cts = new CancellationTokenSource();
            _fotufilmPreviewDebounce = cts;
            try { previous?.Cancel(); } catch (ObjectDisposedException) { }
            previous?.Dispose();

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(FotufilmRecomposeDebounceMs, cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                if (cts.IsCancellationRequested) return;
                ApplyBurstStatus(RequestFotufilmPreviewLut);
            });
        }

        private void DisposeFotufilmControls()
        {
            try { _fotufilmPreviewDebounce?.Cancel(); } catch (ObjectDisposedException) { }
            _fotufilmPreviewDebounce?.Dispose();
            _fotufilmPreviewDebounce = null;
        }
    }
}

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
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Fujify.Localization;
using Fujify.Services.PhotoEditor;

namespace Fujify.ViewModels
{
    /// <summary>
    /// The capability table the views bind to. It is built from the
    /// selected engine's capabilities, never from its kind, so a view
    /// cannot accidentally special-case GreyCard.
    /// </summary>
    public sealed class EditorControlAvailability
    {
        private readonly RenderEngineControls _controls;

        public EditorControlAvailability(RenderEngineControls controls)
        {
            _controls = controls ?? throw new ArgumentNullException(nameof(controls));
        }

        public bool IsEnabled(EditControlGroup group) => _controls.IsEnabled(group);
        public bool IsApproximate(EditControlGroup group) => _controls.IsApproximate(group);
        public bool HasDisabledControls => _controls.HasDisabled;
        public bool HasApproximateControls => _controls.Approximate.Count > 0;

        public string Reason(EditControlGroup group) => _controls.Get(group).Reason ?? string.Empty;

        public string DisabledSummary => EditControlCatalog.DisplayNames(
            _controls.Disabled.Select(c => c.Group));

        public string ApproximateSummary => EditControlCatalog.DisplayNames(
            _controls.Approximate.Select(c => c.Group));

        public bool LightEnabled => IsEnabled(EditControlGroup.Light);
        public bool WhiteBalanceEnabled => IsEnabled(EditControlGroup.WhiteBalance);
        public bool ColorGlobalEnabled => IsEnabled(EditControlGroup.ColorGlobal);
        public bool FilmSimulationEnabled => IsEnabled(EditControlGroup.FilmSimulation);
        public bool GeometryEnabled => IsEnabled(EditControlGroup.Geometry);

        public bool DynamicRangeEnabled => IsEnabled(EditControlGroup.DynamicRange);
        public string DynamicRangeReason => Reason(EditControlGroup.DynamicRange);

        public bool WbFineShiftEnabled => IsEnabled(EditControlGroup.WbFineShift);
        public string WbFineShiftReason => Reason(EditControlGroup.WbFineShift);

        public bool ColorMixerApproximate => IsApproximate(EditControlGroup.ColorMixer);
        public string ColorMixerNote => Reason(EditControlGroup.ColorMixer);

        public bool DetailEnabled => IsEnabled(EditControlGroup.Detail);
        public bool DetailApproximate =>
            IsApproximate(EditControlGroup.Defringe) ||
            IsApproximate(EditControlGroup.Sharpen) ||
            IsApproximate(EditControlGroup.NoiseReduction);
        public string DetailReason => string.Join(" ",
            new[]
            {
                IsApproximate(EditControlGroup.Defringe) ? Reason(EditControlGroup.Defringe) : string.Empty,
                IsApproximate(EditControlGroup.Sharpen) ? Reason(EditControlGroup.Sharpen) : string.Empty,
                IsApproximate(EditControlGroup.NoiseReduction) ? Reason(EditControlGroup.NoiseReduction) : string.Empty,
                Reason(EditControlGroup.SharpenDetail),
                Reason(EditControlGroup.NoiseDetail),
                Reason(EditControlGroup.ColorNoise),
                Reason(EditControlGroup.HotPixels)
            }.Where(r => !string.IsNullOrWhiteSpace(r)));

        public bool DefringeEnabled => IsEnabled(EditControlGroup.Defringe);
        public string DefringeReason => Reason(EditControlGroup.Defringe);

        public bool SharpenEnabled => IsEnabled(EditControlGroup.Sharpen);
        public string SharpenReason => Reason(EditControlGroup.Sharpen);

        public bool SharpenDetailEnabled => IsEnabled(EditControlGroup.SharpenDetail);
        public string SharpenDetailReason => Reason(EditControlGroup.SharpenDetail);

        public bool NoiseReductionEnabled => IsEnabled(EditControlGroup.NoiseReduction);
        public string NoiseReductionReason => Reason(EditControlGroup.NoiseReduction);

        public bool NoiseDetailEnabled => IsEnabled(EditControlGroup.NoiseDetail);
        public string NoiseDetailReason => Reason(EditControlGroup.NoiseDetail);

        public bool ColorNoiseEnabled => IsEnabled(EditControlGroup.ColorNoise);
        public string ColorNoiseReason => Reason(EditControlGroup.ColorNoise);

        public bool HotPixelsEnabled => IsEnabled(EditControlGroup.HotPixels);
        public string HotPixelsReason => Reason(EditControlGroup.HotPixels);

        public bool DehazeEnabled => IsEnabled(EditControlGroup.Dehaze);
        public string DehazeReason => Reason(EditControlGroup.Dehaze);

        public bool ColorChromeEnabled => IsEnabled(EditControlGroup.ColorChrome);
        public string ColorChromeReason => Reason(EditControlGroup.ColorChrome);

        public bool ToneCurveEnabled => IsEnabled(EditControlGroup.ToneCurve);
        public string ToneCurveReason => Reason(EditControlGroup.ToneCurve);

        public bool PointColorEnabled => IsEnabled(EditControlGroup.PointColor);
        public string PointColorReason => Reason(EditControlGroup.PointColor);

        public bool ColorGradingEnabled => IsEnabled(EditControlGroup.ColorGrading);
        public string ColorGradingReason => Reason(EditControlGroup.ColorGrading);

        public bool CalibrationEnabled => IsEnabled(EditControlGroup.Calibration);
        public string CalibrationReason => Reason(EditControlGroup.Calibration);

        public bool GrayscaleEnabled => IsEnabled(EditControlGroup.Grayscale);
        public string GrayscaleReason => Reason(EditControlGroup.Grayscale);

        public bool CustomLutEnabled => IsEnabled(EditControlGroup.CustomLut);
        public string CustomLutReason => Reason(EditControlGroup.CustomLut);

        public bool MonoFilterEnabled => IsEnabled(EditControlGroup.MonoFilter);
        public string MonoFilterReason => Reason(EditControlGroup.MonoFilter);

        public bool VignetteEnabled => IsEnabled(EditControlGroup.Vignette);
        public string VignetteReason => Reason(EditControlGroup.Vignette);

        public bool GrainEnabled => IsEnabled(EditControlGroup.Grain);
        public string GrainReason => Reason(EditControlGroup.Grain);

        public bool OpticalEffectsEnabled => IsEnabled(EditControlGroup.OpticalEffects);
        public string OpticalEffectsReason => Reason(EditControlGroup.OpticalEffects);

        /// <summary>True when the active engine exposes its own Detail
        /// controls (GreyCard); the view swaps the Fujify rows for the
        /// native ones.</summary>
        public bool UsesNativeDetailControls => _controls.UsesNativeDetailControls;

        public bool GeometryFineEnabled => IsEnabled(EditControlGroup.GeometryFine);
        public string GeometryFineReason => Reason(EditControlGroup.GeometryFine);

        public bool GeometryKeystoneEnabled => IsEnabled(EditControlGroup.GeometryKeystone);
        public string GeometryKeystoneReason => Reason(EditControlGroup.GeometryKeystone);

        public bool LensCorrectionEnabled => IsEnabled(EditControlGroup.LensCorrection);
        public string LensCorrectionReason => Reason(EditControlGroup.LensCorrection);

        public bool MasksEnabled => IsEnabled(EditControlGroup.Masks);
        public string MasksReason => Reason(EditControlGroup.Masks);

        public bool RetouchEnabled => IsEnabled(EditControlGroup.Retouch);
        public string RetouchReason => Reason(EditControlGroup.Retouch);

        public bool LensBlurEnabled => IsEnabled(EditControlGroup.LensBlur);
        public string LensBlurReason => Reason(EditControlGroup.LensBlur);

        internal IReadOnlyList<EditControlDefinition> Unapplied(RawEditParameters edit) =>
            EditControlCatalog.Unapplied(edit, _controls);
    }

    public sealed partial class PhotoEditorViewModel
    {
        private RenderEngineControls _controlSet = RenderEngineControls.AllSupported;
        private bool _hasUnappliedControls;
        private string _unappliedControlsSummary = string.Empty;
        private string _unappliedControlsBadge = string.Empty;

        public EditorControlAvailability Controls { get; private set; } =
            new(RenderEngineControls.AllSupported);

        public string ActiveRenderEngineName { get; private set; } = "Fujify";

        /// <summary>S-L4: which rail is active, for the lens calls that
        /// must never cross over (the GreyCard database vs Fujify's).</summary>
        public RenderEngineKind ActiveEngineKind { get; private set; } = RenderEngineKind.Fujify;

        public bool IsRenderEngineFujifyActive => ActiveEngineKind == RenderEngineKind.Fujify;

        public bool IsRenderEngineGreyCardActive => ActiveEngineKind == RenderEngineKind.GreyCard;

        public bool IsRenderEngineLimited => Controls.HasDisabledControls;

        /// <summary>The ACROS filter is only meaningful with the ACROS LUT,
        /// so the control is enabled only when that LUT is the active
        /// one, exactly as Fujify applies it.</summary>
        public bool MonoFilterAvailable => Controls.MonoFilterEnabled && IsAcrosSelected;

        public string EngineLimitationsSummary { get; private set; } = string.Empty;

        public string EngineBadgeTooltip => IsRenderEngineLimited
            ? $"{LocalizationManager.Tr("EditorEngineLimitedTitle")}. {EngineLimitationsSummary}"
            : $"{LocalizationManager.Tr("EditorEngineLabel")}: {ActiveRenderEngineName}";

        public bool HasUnappliedControls => _hasUnappliedControls;
        public string UnappliedControlsSummary => _unappliedControlsSummary;
        public string UnappliedControlsBadge => _unappliedControlsBadge;

        public bool CanUseMasks => HasSelectedPhoto && Controls.MasksEnabled;
        public bool CanUseRetouch => HasSelectedPhoto && Controls.RetouchEnabled;

        /// <summary>Test hook: supplies the seam a live switch installs,
        /// so the switch can be exercised without the native engines.</summary>
        internal Func<RenderEngineKind, IRenderEngine>? RenderEngineFactoryOverride { get; set; }

        internal void InitializeControlSupport(IRenderEngine seam)
        {
            ArgumentNullException.ThrowIfNull(seam);
            RenderEngineCapabilities caps = seam.Capabilities;
            _controlSet = caps.Controls;
            Controls = new EditorControlAvailability(_controlSet);
            ActiveRenderEngineName = caps.IsAvailable
                ? seam.Kind.ToString()
                : $"Fujify (fallback from {seam.Kind})";
            ActiveEngineKind = caps.IsAvailable ? seam.Kind : RenderEngineKind.Fujify;
            EngineLimitationsSummary = Controls.HasDisabledControls
                ? $"{LocalizationManager.Tr("EditorControlNotApplied")}: {Controls.DisabledSummary}"
                : string.Empty;
            OnPropertyChanged(nameof(Controls));
            OnPropertyChanged(nameof(MonoFilterAvailable));
            OnPropertyChanged(nameof(ActiveRenderEngineName));
            OnPropertyChanged(nameof(ActiveEngineKind));
            OnPropertyChanged(nameof(IsRenderEngineFujifyActive));
            OnPropertyChanged(nameof(IsRenderEngineGreyCardActive));
            OnPropertyChanged(nameof(CanUseMasks));
            OnPropertyChanged(nameof(CanUseRetouch));
            OnPropertyChanged(nameof(SupportsLcpImport));
            OnPropertyChanged(nameof(IsRenderEngineFallbackActive));
            OnPropertyChanged(nameof(RenderEngineFallbackReason));
            OnPropertyChanged(nameof(IsRenderEngineLimited));
            OnPropertyChanged(nameof(EngineLimitationsSummary));
            OnPropertyChanged(nameof(EngineBadgeTooltip));
            RaiseGreyCardBrushBindings();
            RefreshUnappliedControls();
        }

        internal void RefreshUnappliedControls()
        {
            RefreshGreyCardMigrationNotice();
            IReadOnlyList<EditControlDefinition> unapplied =
                Controls.Unapplied(CurrentEdit);
            bool has = unapplied.Count > 0;
            string summary = has
                ? $"{LocalizationManager.Tr("EditorControlNotApplied")}: " +
                  EditControlCatalog.DisplayNames(unapplied.Select(d => d.Group))
                : string.Empty;
            string badge = has
                ? LocalizationManager.TrFormat("EditorEngineLimitedBadge", unapplied.Count)
                : string.Empty;

            if (has != _hasUnappliedControls)
            {
                _hasUnappliedControls = has;
                OnPropertyChanged(nameof(HasUnappliedControls));
            }
            if (!string.Equals(summary, _unappliedControlsSummary, StringComparison.Ordinal))
            {
                _unappliedControlsSummary = summary;
                OnPropertyChanged(nameof(UnappliedControlsSummary));
            }
            if (!string.Equals(badge, _unappliedControlsBadge, StringComparison.Ordinal))
            {
                _unappliedControlsBadge = badge;
                OnPropertyChanged(nameof(UnappliedControlsBadge));
            }
        }

        private async Task SwitchRenderEngineAsync(string? parameter)
        {
            if (!RenderEngineFactory.TryParseKind(parameter, out var kind))
            {
                return;
            }
            if (_renderEngineSeam.Kind == kind)
            {
                return;
            }

            if (_settingsService != null)
            {
                _settingsService.Settings.EditorRenderEngine = kind.ToString();
                _settingsService.Save();
            }

            StatusMessage = LocalizationManager.TrFormat("EditorEngineSwitching", kind);
            _suppressRender = true;
            try
            {
                Interlocked.Increment(ref _renderGeneration);

                CancellationTokenSource? decode;
                CancellationTokenSource? render;
                lock (_ctsLock)
                {
                    decode = _decodeCts;
                    render = _renderCts;
                }
                try { decode?.Cancel(); } catch { }
                try { render?.Cancel(); } catch { }

                // S44: the old engine's native calls run on worker threads and
                // the FFI destroy has no global lock; wait for the decode and
                // the whole-frame retouch settle before releasing the old engine.
                CancellationTokenSource? retouchPreview = Volatile.Read(ref _retouchPreviewCts);
                try { retouchPreview?.Cancel(); } catch { }
                CancellationTokenSource? retouchSettle = Volatile.Read(ref _retouchSettleCts);
                try { retouchSettle?.Cancel(); } catch { }
                Task? pendingDecode = _decodeTask;
                Task? pendingSettle = _retouchSettleTask;
                if (pendingDecode != null)
                {
                    try { await pendingDecode.ConfigureAwait(true); } catch { }
                }
                if (pendingSettle != null)
                {
                    try { await pendingSettle.ConfigureAwait(true); } catch { }
                }

                ClearScopeBitmap();
                DisposeViewportHost();
                ReplaceActiveImages(null, null);
                RebuildSeamImages();

                IRenderEngine previous = _renderEngineSeam;
                IRenderEngine next = RenderEngineFactoryOverride?.Invoke(kind)
                    ?? RenderEngineFactory.Create(kind, _renderEngine);
                _renderEngineSeam = next;
                try { await previous.DisposeAsync(); } catch { }
                InitializeControlSupport(_renderEngineSeam);

                StatusMessage = _renderEngineSeam.Capabilities.IsAvailable
                    ? LocalizationManager.TrFormat("EditorEngineActive", _renderEngineSeam.Kind)
                    : RenderEngineFallbackReason
                        ?? LocalizationManager.TrFormat("EditorEngineUnavailable", kind);
            }
            catch (Exception ex)
            {
                StatusMessage = LocalizationManager.TrFormat("EditorEngineSwitchFailed", ex.Message);
                return;
            }
            finally
            {
                _suppressRender = false;
            }

            if (SelectedPhoto != null)
            {
                await LoadAndDecodePhotoAsync(SelectedPhoto);
            }
        }
    }
}

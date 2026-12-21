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

namespace Fujify.Services
{
    public enum ViewportRenderingPreference
    {
        Cpu = 0,
        Auto = 1,
        Gpu = 2
    }

    public class AppSettings
    {
        public string ThemeMode { get; set; } = "Automatic"; // "Automatic", "Dark", "Amoled", "Light"
        // Null means the user never chose: the OS preferred language decides on
        // startup (English when the platform reports none or an unknown one).
        // An explicit saved code always wins, including the "en" older files carry.
        [System.Text.Json.Serialization.JsonIgnore(
            Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? Language { get; set; }

        [System.Text.Json.Serialization.JsonIgnore]
        public bool IsDarkTheme
        {
            get => !ThemeMode.Equals("Light", System.StringComparison.OrdinalIgnoreCase);
            set
            {
                if (value)
                {
                    if (ThemeMode.Equals("Light", System.StringComparison.OrdinalIgnoreCase))
                    {
                        ThemeMode = "Dark";
                    }
                }
                else
                {
                    ThemeMode = "Light";
                }
            }
        }
        public double WindowHeight { get; set; } = 800;
        public double WindowWidth { get; set; } = 1180;
        public double? WindowX { get; set; }
        public double? WindowY { get; set; }
        public bool WindowIsMaximized { get; set; }
        public bool HasSavedWindowBounds { get; set; }
        public bool BackupOriginalFile { get; set; } = true;
        public bool EmbedOriginalRaw { get; set; } = false;
        public int MaxConcurrentConversions { get; set; } = 0;
        public bool SkipThumbnailGeneration { get; set; } = false;
        public bool AutoOpenInLightroom { get; set; } = false;
        public bool AppendSuffix { get; set; } = false;
        public string Suffix { get; set; } = "-fujified";
        public bool CreateSubfolder { get; set; } = false;
        public bool SubfolderUseOriginalName { get; set; } = true;
        public string SubfolderSuffix { get; set; } = "-fujified";
        public string SubfolderCustomName { get; set; } = "Fujified";
        public bool AutoOpenOutputFolder { get; set; } = false;
        public string? CustomOutputFolder { get; set; }
        public bool LosslessCompression { get; set; } = true;
        public bool VerifyFileIntegrity { get; set; } = false;
        public bool EnableWindowsContextMenu { get; set; } = false;
        public bool ExportFailedConversionsLog { get; set; } = false;
        public string? LicenseKey { get; set; }
        public string? LicenseeEmail { get; set; }
        public string? LicenseSignature { get; set; }
        public string? DeviceId { get; set; }
        public string? OfflineToken { get; set; }
        public System.DateTime? OfflineTokenExpires { get; set; }
        public string? AccessToken { get; set; }
        public string? RefreshToken { get; set; }
        public string? AccountEmail { get; set; }
        public string? AccountDisplayName { get; set; }
        public string? AccountLicenseKey { get; set; }
        public int MaxActivations { get; set; } = 3;
        public int UsedActivations { get; set; } = 0;
        public string LicenseApiBaseUrl { get; set; } = "https://fujifier.cc/wp-json/fujifier/v1";
        public bool CheckForUpdatesOnStartup { get; set; } = true;
        public bool IsQuickSettingsExpanded { get; set; } = true;
        public string? SkippedVersion { get; set; }
        public System.DateTime? LastUpdateCheck { get; set; }

        // Capture One (RAF) Experimental Mode
        public bool EnableCaptureOneMode { get; set; } = false;
        public string? RafContainerPath { get; set; }
        public string ConversionTargetMode { get; set; } = "Lightroom"; // "Lightroom" (DNG) or "CaptureOne" (RAF)
        public bool AutoOpenInCaptureOne { get; set; } = false;

        // Photo Editor Preferences
        public string EditorRenderEngine { get; set; } = "GreyCard"; // legacy key; "Fujify" from older files resolves to GreyCard
        // Null means the user never chose a viewport-rendering mode: the
        // platform default applies (Auto on Windows x64, Android and iOS;
        // CPU elsewhere).
        // An explicit CPU (or Auto/GPU) is persisted and always wins. The
        // property is omitted while null so merely opening the preferences
        // never turns the effective default into a stored choice.
        [System.Text.Json.Serialization.JsonIgnore(
            Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public ViewportRenderingPreference? ViewportRendering { get; set; }
        // Internal migration-only carry-over for the removed
        // EditorViewportHostTwoPass developer switch. It is never saved.
        [System.Text.Json.Serialization.JsonIgnore]
        internal bool LegacyViewportTwoPass { get; set; }
        public bool EditorCompactView { get; set; } = false;
        // Null means the user never chose: native backdrop blur follows the
        // platform default (on desktop, off mobile). Explicit true/false wins.
        [System.Text.Json.Serialization.JsonIgnore(
            Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public bool? BackdropBlur { get; set; }
        public string LastWorkspaceMode { get; set; } = "Batch"; // "Batch" or "Editor"
        public System.Collections.Generic.List<PhotoEditor.SavedFilmRecipe> SavedRecipes { get; set; } = new();
        // One-time seed marker for the built-in film-stock presets: they are
        // inserted into SavedRecipes on the first load and never again, so a
        // user who deletes them does not get them back.
        public bool FilmPresetsSeeded { get; set; } = false;
        public string EditorExportFormat { get; set; } = "Jpeg"; // "Jpeg", "Heic", "Tiff", "Dng"
        public int EditorExportQuality { get; set; } = 95;
        public int EditorExportLongEdge { get; set; } = 0;
        public string EditorExportColorSpace { get; set; } = "Srgb";
        public string EditorExportOutputSharpening { get; set; } = "Standard";
        public string EditorExportAuthor { get; set; } = string.Empty;
        public bool EditorExportToSameFolder { get; set; } = true;
        public string? EditorExportFolder { get; set; }
        public bool EditorExportCreateSubfolder { get; set; } = false;
        public string EditorExportSubfolderName { get; set; } = "Export";
        public string EditorPostExportAction { get; set; } = "DoNothing"; // "DoNothing", "OpenFolder", "OpenImage"
        public bool EditorInspectorExpanded { get; set; } = true;
        public double EditorInspectorWidth { get; set; } = 288.0;
        public bool EditorFilmstripExpanded { get; set; } = true;
        public bool LibraryIncludeSubfolders { get; set; } = true;
        public System.Collections.Generic.List<string> LibraryFolders { get; set; } = new();
        public bool EditorSoloAccordionMode { get; set; } = false;
        public bool HasSavedEditorSections { get; set; } = false;
        public System.Collections.Generic.List<string> EditorExpandedSections { get; set; } = new()
        {
            "FilmSimulation",
            "RecipeWhiteBalance",
            "RecipeToneEffects",
            "WhiteBalance",
            "Tone",
            "ColorEffects"
        };

        // Live camera defaults. A new nested object keeps older settings.json
        // files loadable: the serializer leaves the defaults untouched when the
        // property is absent.
        public CameraSettings Camera { get; set; } = new();
    }

    /// <summary>
    /// Persisted defaults for the live camera session. Values are consumed by
    /// the camera chain when a session starts; no rendering math lives here.
    /// </summary>
    public class CameraSettings
    {
        public const int MinBurstFrameCount = 1;
        public const int MaxBurstFrameCount = 8;

        /// <summary>Canonical grid mode names, matching Camera.FrameGridMode.</summary>
        public static readonly System.Collections.Generic.IReadOnlyList<string> GridModes = new[]
        {
            "Off", "RuleOfThirds", "GoldenRatio", "Crosshair", "Diagonal"
        };

        /// <summary>Canonical preview quality names.</summary>
        public static readonly System.Collections.Generic.IReadOnlyList<string> PreviewQualities = new[]
        {
            "Auto", "High", "Balanced", "Performance"
        };

        /// <summary>Canonical flash mode names, matching CameraFlashMode.</summary>
        public static readonly System.Collections.Generic.IReadOnlyList<string> FlashModes = new[]
        {
            "Off", "Auto", "On"
        };

        /// <summary>Canonical camera rendering engine names, matching RenderingEngine.</summary>
        public static readonly System.Collections.Generic.IReadOnlyList<string> RenderingEngines = new[]
        {
            "Fujifier", "Fotufilm", "Spektrafilm"
        };

        // Capture defaults
        public bool CaptureRaw { get; set; } = false;
        public bool UltraHdr { get; set; } = false;
        public int BurstFrameCount { get; set; } = 6;
        // Legacy pre-FlashMode flag, kept so an older settings.json still reads. New writes live in
        // FlashMode; SettingsService maps Flash=true without a FlashMode property to "On".
        public bool Flash { get; set; } = false;
        public string FlashMode { get; set; } = "Off"; // see FlashModes
        public bool RecordAudio { get; set; } = true;

        // Opt-in hardware video stabilization on the JPEG burst frames. Default off: it crops and
        // resamples the still pipeline, so the identical-pixel capture path stays the default.
        public bool StabilizeBurst { get; set; } = false;

        // Preview defaults
        public string GridMode { get; set; } = "RuleOfThirds"; // see GridModes
        public bool ShowLevel { get; set; } = true;
        public bool ShowHistogram { get; set; } = false;
        public string PreviewQuality { get; set; } = "Auto"; // see PreviewQualities

        // Shooting defaults (batch 1). Encode/geometry/preview only: no color pipeline math.
        public int SelfTimerSeconds { get; set; } = 0; // 0=Off, 3, 5, 10; see CameraSelfTimer
        public string JpegQuality { get; set; } = "High"; // see CameraJpegQuality
        // Preview framing and still/burst JPEG aspect. Geometry only: DNG output stays full-frame.
        public string AspectRatio { get; set; } = "4:3"; // see CameraAspectRatio
        public bool MirrorFrontCapture { get; set; } = false;
        public bool ShutterSound { get; set; } = true;
        public bool VolumeButtonShutter { get; set; } = false; // Android only; hidden on iOS

        // Video recording defaults. The settings hub shows only options the device advertises
        // (see CameraVideoCapabilities); unsupported persisted values fall back at record time.
        public string VideoResolution { get; set; } = "1080p"; // see CameraVideoSettingsPlanner.Resolutions
        public string VideoCodec { get; set; } = "HEVC"; // H.264 forced when HEVC is unavailable
        public int VideoFrameRate { get; set; } = 30;
        public string VideoBitrateQuality { get; set; } = "High"; // see BitrateQualities
        public bool VideoStabilization { get; set; } = true;
        public string VideoOrientation { get; set; } = "Auto"; // see Orientations

        // Rendering engine + look defaults. Persisted whenever the camera look changes so the
        // next session opens on the last selected engine and look. The look fields mirror
        // RawEditParameters; invalid strings and out-of-range numbers are normalised below and
        // catalogue ids are validated when the camera restores them.
        public string RenderingEngine { get; set; } = "Fujifier"; // see RenderingEngines
        public string? FotufilmStock { get; set; }
        public string? FotufilmDocument { get; set; }
        public string? SpektrafilmFilm { get; set; }
        public string? SpektrafilmPaper { get; set; }
        public string? SpektrafilmOptions { get; set; }
        public string FilmProfile { get; set; } = "Provia";
        // Supporting id for the CustomLut film profile; required for that profile to restore
        // the user's LUT rather than a generic/custom-header fallback.
        public string? CustomLutId { get; set; }
        public float LutStrength { get; set; } = 100f;
        public int DynamicRange { get; set; } = 100;
        public int WbShiftR { get; set; } = 0;
        public int WbShiftB { get; set; } = 0;
        public float Tint { get; set; } = 0f;

        // Exposure defaults
        public bool AutoExposure { get; set; } = true;
        public float ExposureCompensationEv { get; set; } = 0f;
        public bool WhiteBalanceAuto { get; set; } = true;
        public float WhiteBalanceKelvin { get; set; } = 5500f;
        public int Iso { get; set; } = 200;
        public double ShutterSeconds { get; set; } = 1.0 / 125.0;

        public static int ClampBurstFrameCount(int value) =>
            System.Math.Clamp(value, MinBurstFrameCount, MaxBurstFrameCount);

        public static string NormalizeGridMode(string? value)
        {
            foreach (var mode in GridModes)
            {
                if (string.Equals(mode, value?.Trim(), System.StringComparison.OrdinalIgnoreCase))
                {
                    return mode;
                }
            }
            return "RuleOfThirds";
        }

        public static string NormalizePreviewQuality(string? value)
        {
            foreach (var quality in PreviewQualities)
            {
                if (string.Equals(quality, value?.Trim(), System.StringComparison.OrdinalIgnoreCase))
                {
                    return quality;
                }
            }
            return "Auto";
        }

        public static string NormalizeFlashMode(string? value)
        {
            foreach (var mode in FlashModes)
            {
                if (string.Equals(mode, value?.Trim(), System.StringComparison.OrdinalIgnoreCase))
                {
                    return mode;
                }
            }
            return "Off";
        }

        public static string NormalizeRenderingEngine(string? value)
        {
            foreach (var engine in RenderingEngines)
            {
                if (string.Equals(engine, value?.Trim(), System.StringComparison.OrdinalIgnoreCase))
                {
                    return engine;
                }
            }
            return "Fujifier";
        }

        public static string NormalizeFilmProfile(string? value)
        {
            foreach (var profile in System.Enum.GetNames<PhotoEditor.FilmProfileId>())
            {
                if (string.Equals(profile, value?.Trim(), System.StringComparison.OrdinalIgnoreCase))
                {
                    return profile;
                }
            }
            return "Provia";
        }

        public static string? NormalizeOptionalId(string? value) =>
            string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        public static float NormalizeLutStrength(float value) =>
            float.IsFinite(value) ? System.Math.Clamp(value, 0f, 100f) : 100f;

        public static int NormalizeDynamicRange(int value) =>
            value is 200 or 400 ? value : 100;

        public static int NormalizeWbShift(int value) => System.Math.Clamp(value, -9, 9);

        public static float NormalizeTint(float value) =>
            float.IsFinite(value) ? System.Math.Clamp(value, -100f, 100f) : 0f;

        /// <summary>
        /// Clamps persisted numeric defaults into sane bounds. Hardware-specific
        /// limits (ISO range, exposure bias range) are applied by the camera VM.
        /// </summary>
        public void Normalize()
        {
            BurstFrameCount = ClampBurstFrameCount(BurstFrameCount);
            GridMode = NormalizeGridMode(GridMode);
            PreviewQuality = NormalizePreviewQuality(PreviewQuality);
            FlashMode = NormalizeFlashMode(FlashMode);
            SelfTimerSeconds = Camera.CameraSelfTimer.NormalizeSeconds(SelfTimerSeconds);
            JpegQuality = Camera.CameraJpegQuality.Normalize(JpegQuality);
            AspectRatio = Camera.CameraAspectRatio.Normalize(AspectRatio);
            VideoResolution = Camera.CameraVideoSettingsPlanner.NormalizeResolution(VideoResolution);
            VideoCodec = string.Equals(VideoCodec?.Trim(), "HEVC", System.StringComparison.OrdinalIgnoreCase) ? "HEVC" : "H264";
            VideoFrameRate = VideoFrameRate >= 60 ? 60 : 30;
            VideoBitrateQuality = Camera.CameraVideoSettingsPlanner.NormalizeBitrateQuality(VideoBitrateQuality);
            VideoOrientation = Camera.CameraVideoSettingsPlanner.NormalizeOrientation(VideoOrientation);
            RenderingEngine = NormalizeRenderingEngine(RenderingEngine);
            FilmProfile = NormalizeFilmProfile(FilmProfile);
            CustomLutId = NormalizeOptionalId(CustomLutId);
            FotufilmStock = NormalizeOptionalId(FotufilmStock);
            FotufilmDocument = string.IsNullOrWhiteSpace(FotufilmDocument) ? null : FotufilmDocument;
            SpektrafilmFilm = NormalizeOptionalId(SpektrafilmFilm);
            SpektrafilmPaper = NormalizeOptionalId(SpektrafilmPaper);
            SpektrafilmOptions = string.IsNullOrWhiteSpace(SpektrafilmOptions) ? null : SpektrafilmOptions;
            LutStrength = NormalizeLutStrength(LutStrength);
            DynamicRange = NormalizeDynamicRange(DynamicRange);
            WbShiftR = NormalizeWbShift(WbShiftR);
            WbShiftB = NormalizeWbShift(WbShiftB);
            Tint = NormalizeTint(Tint);
            Iso = System.Math.Clamp(Iso, 25, 409600);
            ExposureCompensationEv = System.Math.Clamp(ExposureCompensationEv, -5f, 5f);
            WhiteBalanceKelvin = System.Math.Clamp(WhiteBalanceKelvin, 2500f, 9500f);
            ShutterSeconds = System.Math.Clamp(ShutterSeconds, 1.0 / 8000.0, 30.0);
        }
    }

    public interface ISettingsService
    {
        AppSettings Settings { get; }
        void Save();
        void Load();

        /// <summary>
        /// Persists the current settings after a short debounce so a burst of UI
        /// changes (typing a suffix, dragging a camera slider) writes the file once.
        /// Implementations without a debounce may keep saving immediately.
        /// </summary>
        void SaveDebounced() => Save();

        /// <summary>Writes a pending debounced save immediately, if there is one.</summary>
        void FlushPendingSave()
        {
        }
    }
}

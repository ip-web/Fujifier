using System.Linq;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Fujify.Diagnostics;
using Fujify.ViewModels;
using Fujify.Views;

[assembly: Avalonia.Metadata.XmlnsDefinition("using:Fujify.ViewModels", "Fujify.ViewModels")]
[assembly: Avalonia.Metadata.XmlnsDefinition("using:Fujify.Models", "Fujify.Models")]
[assembly: Avalonia.Metadata.XmlnsDefinition("using:Fujify.Views", "Fujify.Views")]

namespace Fujify;

public partial class App : Application
{
    public override void Initialize()
    {
        StartupTrace.Mark("app:initialize:begin");
        AvaloniaXamlLoader.Load(this);
        StartupTrace.Mark("app:initialize:end");
    }

    public static readonly Avalonia.Media.Color FallbackAccentPurple = Avalonia.Media.Color.Parse("#C4B5FD");

    public static Avalonia.Media.Color GetEffectiveAccentColor()
    {
        return FallbackAccentPurple;
    }

    public static void UpdateAccentBrush()
    {
        if (Current == null) return;
        var accentColor = GetEffectiveAccentColor();
        SetOrUpdateBrush("AppAccentBrush", accentColor);
    }

    private static void SetOrUpdateBrush(string key, Avalonia.Media.Color color)
    {
        if (Current == null) return;
        if (Current.Resources.TryGetResource(key, null, out var obj) && obj is Avalonia.Media.SolidColorBrush scb)
        {
            scb.Color = color;
        }
        Current.Resources[key] = new Avalonia.Media.SolidColorBrush(color);
    }

    private static void SetBrush(string key, Avalonia.Media.IBrush brush)
    {
        if (Current == null) return;
        Current.Resources[key] = brush;
    }

    public static bool SupportsMica => System.OperatingSystem.IsWindows() && System.Environment.OSVersion.Version.Build >= 22000;

    private static System.Threading.Tasks.Task? _shutdownDisposal;

    /// <summary>The view-model teardown the window close started, or null
    /// when the app never had a shell to dispose.</summary>
    public static System.Threading.Tasks.Task? ShutdownDisposal =>
        System.Threading.Volatile.Read(ref _shutdownDisposal);

    /// <summary>
    /// Starts (once) the shell's disposal and returns the shared task. The
    /// window close calls it; the entry point drains the same task before
    /// the process exits.
    /// </summary>
    public static System.Threading.Tasks.Task BeginShutdownDisposal(MainViewModel? viewModel)
    {
        if (viewModel == null)
        {
            return System.Threading.Tasks.Task.CompletedTask;
        }
        System.Threading.Tasks.Task? running = ShutdownDisposal;
        if (running != null)
        {
            return running;
        }
        System.Threading.Tasks.Task started = viewModel.DisposeAsync().AsTask();
        return System.Threading.Interlocked.CompareExchange(ref _shutdownDisposal, started, null) ?? started;
    }

    /// <summary>
    /// Waits (bounded) for the shell teardown the close started. Runs after
    /// the UI loop is gone, so it never waits on UI-thread work.
    /// </summary>
    public static void DrainShutdownDisposal(System.TimeSpan timeout)
    {
        System.Threading.Tasks.Task? running = ShutdownDisposal;
        if (running == null || running.IsCompleted)
        {
            return;
        }
        try
        {
            if (!running.Wait(timeout))
            {
                Services.AppLog.Warn(
                    "App",
                    $"View-model disposal did not finish within {timeout.TotalSeconds:F0}s");
            }
        }
        catch (System.Exception ex)
        {
            Services.AppLog.Warn("App", "View-model disposal failed", ex);
        }
    }

    public static void ApplyTheme(string themeMode)
    {
        if (Current == null) return;

        if (!Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() => ApplyTheme(themeMode));
            return;
        }

        bool isAuto = themeMode.Equals("Automatic", System.StringComparison.OrdinalIgnoreCase) ||
                      themeMode.Equals("Auto", System.StringComparison.OrdinalIgnoreCase);

        bool isSystemLight = Current.PlatformSettings?.GetColorValues().ThemeVariant == Avalonia.Platform.PlatformThemeVariant.Light;
        bool isLight = themeMode.Equals("Light", System.StringComparison.OrdinalIgnoreCase) || (isAuto && isSystemLight);
        bool isAmoled = themeMode.Equals("Amoled", System.StringComparison.OrdinalIgnoreCase);

        Current.RequestedThemeVariant = isLight
            ? Avalonia.Styling.ThemeVariant.Light
            : Avalonia.Styling.ThemeVariant.Dark;

        bool useMica = SupportsMica;

        // When Mica / Acrylic is enabled on Windows 11, translucent background allows the desktop backdrop to tint through.
        // On mobile/non-Mica platforms, adapt Obsidian Glass obsidian/alabaster tokens across Automatic, Dark, AMOLED, and Light.
        var bgColor = useMica
            ? (isLight
                ? Avalonia.Media.Color.Parse("#B8F2F2F7")
                : (isAmoled ? Avalonia.Media.Color.Parse("#000000") : Avalonia.Media.Color.Parse("#B807070A")))
            : (isLight
                ? Avalonia.Media.Color.Parse("#FFF2F2F7")
                : (isAmoled ? Avalonia.Media.Color.Parse("#FF000000") : Avalonia.Media.Color.Parse("#FF07070A")));

        var surfColor = useMica
            ? (isLight
                ? Avalonia.Media.Color.Parse("#E6FFFFFF")
                : (isAmoled ? Avalonia.Media.Color.Parse("#D00C0C10") : Avalonia.Media.Color.Parse("#B8181822")))
            : (isLight
                ? Avalonia.Media.Color.Parse("#E8FFFFFF")
                : (isAmoled ? Avalonia.Media.Color.Parse("#D80C0C10") : Avalonia.Media.Color.Parse("#B8181822")));

        var surf2Color = isLight
            ? Avalonia.Media.Color.Parse("#FFE6E6EE")
            : (isAmoled ? Avalonia.Media.Color.Parse("#FF14141A") : Avalonia.Media.Color.Parse("#FF222230"));

        var headerColor = useMica
            ? (isLight
                ? Avalonia.Media.Color.Parse("#A0F2F2F7")
                : (isAmoled ? Avalonia.Media.Color.Parse("#EE000000") : Avalonia.Media.Color.Parse("#A80B0B10")))
            : (isLight
                ? Avalonia.Media.Color.Parse("#DCF2F2F7")
                : (isAmoled ? Avalonia.Media.Color.Parse("#EB000000") : Avalonia.Media.Color.Parse("#CC0B0B10")));

        var footerColor = useMica
            ? (isLight
                ? Avalonia.Media.Color.Parse("#A0F2F2F7")
                : (isAmoled ? Avalonia.Media.Color.Parse("#EE000000") : Avalonia.Media.Color.Parse("#CC101018")))
            : (isLight
                ? Avalonia.Media.Color.Parse("#DCF2F2F7")
                : (isAmoled ? Avalonia.Media.Color.Parse("#EB000000") : Avalonia.Media.Color.Parse("#CC101018")));

        var text1Color = isLight ? Avalonia.Media.Color.Parse("#FF0D0B14") : Avalonia.Media.Color.Parse("#FFF4F4F8");
        var text2Color = isLight ? Avalonia.Media.Color.Parse("#FF5C5C6B") : Avalonia.Media.Color.Parse("#FF9A9AB0");
        var text3Color = isLight ? Avalonia.Media.Color.Parse("#FF8B8B99") : Avalonia.Media.Color.Parse("#FF66667A");
        var glassPill = isLight ? Avalonia.Media.Color.Parse("#14000000") : Avalonia.Media.Color.Parse("#14FFFFFF");

        // Obsidian Glass Translucent Material Tokens (paired with Skia GlassBlurBackdrop)
        var glassPillBg = isLight
            ? Avalonia.Media.Color.Parse("#B8F2F2F8")
            : (isAmoled ? Avalonia.Media.Color.Parse("#AD08080D") : Avalonia.Media.Color.Parse("#A614141C"));
        var glassSheetBg = isLight
            ? Avalonia.Media.Color.Parse("#D6F7F7FC")
            : (isAmoled ? Avalonia.Media.Color.Parse("#C80A0A0F") : Avalonia.Media.Color.Parse("#BF12121A"));
        var glassHudBg = isLight
            ? Avalonia.Media.Color.Parse("#8A14141C")
            : (isAmoled ? Avalonia.Media.Color.Parse("#9906060A") : Avalonia.Media.Color.Parse("#940E0E14"));
        var glassSurfaceHover = isLight
            ? Avalonia.Media.Color.Parse("#1A000000")
            : Avalonia.Media.Color.Parse("#1CFFFFFF");

        // Solid fully-opaque backgrounds for panels and modals
        var solidBgColor = isLight
            ? Avalonia.Media.Color.Parse("#FFF2F2F7")
            : (isAmoled ? Avalonia.Media.Color.Parse("#FF000000") : Avalonia.Media.Color.Parse("#FF0B0B10"));

        var solidHeaderColor = isLight
            ? Avalonia.Media.Color.Parse("#FFF2F2F7")
            : (isAmoled ? Avalonia.Media.Color.Parse("#FF000000") : Avalonia.Media.Color.Parse("#FF0B0B10"));

        var edgeColor = isLight ? Avalonia.Media.Color.Parse("#18000000") : Avalonia.Media.Color.Parse("#14FFFFFF");
        var glassEdgeColor = isLight ? Avalonia.Media.Color.Parse("#24000000") : Avalonia.Media.Color.Parse("#20FFFFFF");
        var glassTopEdgeColor = isLight ? Avalonia.Media.Color.Parse("#CCFFFFFF") : Avalonia.Media.Color.Parse("#30FFFFFF");

        var accentStrong = isLight ? Avalonia.Media.Color.Parse("#FF6D28D9") : Avalonia.Media.Color.Parse("#FFA78BFA");
        var accentLight = isLight ? Avalonia.Media.Color.Parse("#FF5B21B6") : Avalonia.Media.Color.Parse("#FFDCD1FF");
        var accentSoft = isLight ? Avalonia.Media.Color.Parse("#1F6D28D9") : Avalonia.Media.Color.Parse("#24C4B5FD");
        var accentBorder = isLight ? Avalonia.Media.Color.Parse("#596D28D9") : Avalonia.Media.Color.Parse("#6BC4B5FD");
        var accentInk = isLight ? Avalonia.Media.Color.Parse("#FFFFFFFF") : Avalonia.Media.Color.Parse("#FF0D0B14");

        var primaryBtnBg = isLight ? Avalonia.Media.Color.Parse("#FF1F1E26") : Avalonia.Media.Color.Parse("#FFFAF9FC");
        var primaryBtnFg = isLight ? Avalonia.Media.Color.Parse("#FFFFFFFF") : Avalonia.Media.Color.Parse("#FF0D0B14");

        var accentCtaBrush = new Avalonia.Media.LinearGradientBrush
        {
            StartPoint = new Avalonia.RelativePoint(0, 0, Avalonia.RelativeUnit.Relative),
            EndPoint = new Avalonia.RelativePoint(1, 1, Avalonia.RelativeUnit.Relative),
            GradientStops = new Avalonia.Media.GradientStops
            {
                new Avalonia.Media.GradientStop(isLight ? Avalonia.Media.Color.Parse("#FF7C3AED") : Avalonia.Media.Color.Parse("#FFD8CCFF"), 0.0),
                new Avalonia.Media.GradientStop(isLight ? Avalonia.Media.Color.Parse("#FF5B21B6") : Avalonia.Media.Color.Parse("#FFB39DFA"), 1.0)
            }
        };

        SetOrUpdateBrush("AppBackgroundBrush", bgColor);
        SetOrUpdateBrush("AppSolidBackgroundBrush", solidBgColor);
        SetOrUpdateBrush("AppSurfaceBrush", surfColor);
        SetOrUpdateBrush("AppSurfaceSecondaryBrush", surf2Color);
        SetOrUpdateBrush("AppHeaderBrush", headerColor);
        SetOrUpdateBrush("AppSolidHeaderBrush", solidHeaderColor);
        SetOrUpdateBrush("AppFooterBrush", footerColor);
        SetOrUpdateBrush("AppTextPrimaryBrush", text1Color);
        SetOrUpdateBrush("AppTextSecondaryBrush", text2Color);
        SetOrUpdateBrush("AppTextMutedBrush", text3Color);
        SetOrUpdateBrush("AppTextTertiaryBrush", text3Color);
        SetOrUpdateBrush("AppGlassPillBrush", glassPill);
        SetOrUpdateBrush("AppGlassPillBgBrush", glassPillBg);
        SetOrUpdateBrush("AppGlassSheetBgBrush", glassSheetBg);
        SetOrUpdateBrush("AppGlassHudBgBrush", glassHudBg);
        SetOrUpdateBrush("AppGlassHoverBrush", glassSurfaceHover);
        SetOrUpdateBrush("AppEdgeBrush", edgeColor);
        SetOrUpdateBrush("AppBorderGlassBrush", glassEdgeColor);
        SetOrUpdateBrush("AppBorderGlassTopBrush", glassTopEdgeColor);
        SetOrUpdateBrush("AppPrimaryBtnBgBrush", primaryBtnBg);
        SetOrUpdateBrush("AppPrimaryBtnFgBrush", primaryBtnFg);
        SetOrUpdateBrush("AppAccentLightBrush", accentLight);
        SetOrUpdateBrush("AppAccentStrongBrush", accentStrong);
        SetOrUpdateBrush("AppAccentSoftBrush", accentSoft);
        SetOrUpdateBrush("AppAccentBorderBrush", accentBorder);
        SetOrUpdateBrush("AppAccentInkBrush", accentInk);
        SetBrush("AppAccentCtaBrush", accentCtaBrush);
        SetOrUpdateBrush("AppStatusOkBrush", Avalonia.Media.Color.Parse("#FF34D399"));
        SetOrUpdateBrush("AppStatusWarnBrush", Avalonia.Media.Color.Parse("#FFFBBF24"));

        var selectedRowColor = isLight
            ? Avalonia.Media.Color.Parse("#207C3AED")
            : (isAmoled ? Avalonia.Media.Color.Parse("#28C4B5FD") : Avalonia.Media.Color.Parse("#24C4B5FD"));
        var selectedBorderColor = isLight
            ? Avalonia.Media.Color.Parse("#606D28D9")
            : (isAmoled ? Avalonia.Media.Color.Parse("#70C4B5FD") : Avalonia.Media.Color.Parse("#5EC4B5FD"));
        SetOrUpdateBrush("AppSelectedRowBrush", selectedRowColor);
        SetOrUpdateBrush("AppSelectedBorderBrush", selectedBorderColor);

        if (isLight)
        {
            SetOrUpdateBrush("AppAccentBrush", accentStrong);
        }
        else
        {
            UpdateAccentBrush();
        }
    }

    public static void ApplyTheme(bool isDark) => ApplyTheme(isDark ? "Dark" : "Light");

    public static Common.CommandLineArgs? InitialCommandLineArgs { get; set; }
    private static MainViewModel? _activeViewModel;
    private static MainWindow? _activeMainWindow;
    private static QuickProcessViewModel? _activeQuickViewModel;
    private static QuickProcessWindow? _activeQuickWindow;
    private static readonly object _startupLock = new();
    private static readonly System.Collections.Concurrent.ConcurrentQueue<string> _pendingStartupFiles = new();

    public static void HandleIncomingPayload(Services.IpcPayload payload)
    {
        if (payload == null || payload.Files == null || payload.Files.Count == 0) return;

        lock (_startupLock)
        {
            if (_activeQuickViewModel != null)
            {
                var files = payload.Files;
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (_activeQuickWindow != null)
                    {
                        _activeQuickWindow.Show();
                        if (_activeQuickWindow.WindowState == Avalonia.Controls.WindowState.Minimized)
                        {
                            _activeQuickWindow.WindowState = Avalonia.Controls.WindowState.Normal;
                        }
                        _activeQuickWindow.Activate();
                    }

                    _activeQuickViewModel.AddFiles(files);
                });
                return;
            }

            if (InitialCommandLineArgs?.IsQuickProcess == true)
            {
                // Quick process is initializing; buffer files until _activeQuickViewModel is ready
                foreach (var f in payload.Files)
                {
                    _pendingStartupFiles.Enqueue(f);
                }
                return;
            }

            HandleIncomingFiles(payload.Files);
        }
    }

    public static void HandleIncomingFiles(System.Collections.Generic.IReadOnlyList<string> files)
    {
        if (files == null || files.Count == 0) return;

        var existingFiles = files.Where(System.IO.File.Exists).ToList();
        if (existingFiles.Count == 0) return;

        lock (_startupLock)
        {
            if (_activeViewModel != null)
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
                {
                    if (_activeMainWindow != null)
                    {
                        _activeMainWindow.Show();
                        if (_activeMainWindow.WindowState == Avalonia.Controls.WindowState.Minimized)
                        {
                            _activeMainWindow.WindowState = Avalonia.Controls.WindowState.Normal;
                        }
                        _activeMainWindow.Activate();
                    }

                    await _activeViewModel.AddFilesAsync(existingFiles);
                });
            }
            else
            {
                foreach (var f in existingFiles)
                {
                    _pendingStartupFiles.Enqueue(f);
                }
            }
        }
    }

    public override void OnFrameworkInitializationCompleted()
    {
        StartupTrace.Mark("app:framework-init:begin");
        var settingsService = new Services.SettingsService();
        Services.SettingsService.Shared = settingsService;
        ViewportDiagnostics.Initialize(settingsService.Settings);

        if (PlatformSettings != null)
        {
            PlatformSettings.ColorValuesChanged += (s, e) =>
            {
                UpdateAccentBrush();
                // A high-contrast change must also drop or restore backdrop blur.
                Controls.BackdropBlur.Configure(settingsService.Settings.BackdropBlur);
                var currentTheme = settingsService.Settings.ThemeMode;
                if (currentTheme.Equals("Automatic", System.StringComparison.OrdinalIgnoreCase) ||
                    currentTheme.Equals("Auto", System.StringComparison.OrdinalIgnoreCase))
                {
                    ApplyTheme(currentTheme);
                }
            };
        }

        string? platformPreferredLanguage = null;
        try
        {
            platformPreferredLanguage = PlatformSettings?.PreferredApplicationLanguage;
        }
        catch
        {
            // A platform without a language preference keeps English.
        }
        Localization.LocalizationManager.Instance.SetLanguage(
            Localization.LocalizationManager.ResolveStartupLanguage(
                settingsService.Settings.Language, platformPreferredLanguage));
        ApplyTheme(settingsService.Settings.ThemeMode);
        UpdateAccentBrush();
        // Backdrop blur is a policy: user setting (null = platform default),
        // system high contrast, and the live-image exclusion guard decide per
        // overlay at layout time. Unsupported renderers are a silent no-op.
        Controls.BackdropBlur.Configure(settingsService.Settings.BackdropBlur);

        // Reclaim staged import copies left over from earlier sessions (SAF sources are copied
        // into the staging directory and would otherwise accumulate forever).
        Services.DialogService.CleanupStagingDirectory();

        // Remove update packages downloaded by an earlier session that were never launched.
        Services.UpdateService.CleanupStaleUpdateDownloads();

        var licenseService = new Services.LicenseService(settingsService);
        Services.LicenseService.Instance = licenseService;

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // Direct Quick Process Mode: Do not boot up full UI
            if (InitialCommandLineArgs?.IsQuickProcess == true)
            {
                var initialFiles = new System.Collections.Generic.List<string>(InitialCommandLineArgs.Files);
                lock (_startupLock)
                {
                    while (_pendingStartupFiles.TryDequeue(out var pendingFile))
                    {
                        if (!initialFiles.Contains(pendingFile, System.StringComparer.OrdinalIgnoreCase))
                        {
                            initialFiles.Add(pendingFile);
                        }
                    }
                }

                var quickVm = new QuickProcessViewModel(
                    initialFiles,
                    showOptions: InitialCommandLineArgs.Mode == Common.LaunchMode.ConvertWithOptions,
                    settingsService: settingsService,
                    licenseService: licenseService);

                var quickWindow = new QuickProcessWindow
                {
                    DataContext = quickVm
                };
                quickVm.OwnerWindow = quickWindow;
                desktop.MainWindow = quickWindow;

                lock (_startupLock)
                {
                    _activeQuickViewModel = quickVm;
                    _activeQuickWindow = quickWindow;

                    // Drain any files that arrived while constructors were running
                    var lateFiles = new System.Collections.Generic.List<string>();
                    while (_pendingStartupFiles.TryDequeue(out var lateFile))
                    {
                        lateFiles.Add(lateFile);
                    }
                    if (lateFiles.Count > 0)
                    {
                        quickVm.AddFiles(lateFiles);
                    }
                }

                SyncContextMenuIntegration(settingsService, licenseService);

                quickWindow.Show();
                base.OnFrameworkInitializationCompleted();
                return;
            }

            SyncContextMenuIntegration(settingsService, licenseService);

            var dialogService = new Services.DialogService(settingsService, licenseService);
            var vm = new MainViewModel(dialogService: dialogService, settingsService: settingsService, licenseService: licenseService);

            var mainWindow = new MainWindow
            {
                DataContext = vm,
            };
            mainWindow.AttachAndRestoreSettings(settingsService);
            vm.OwnerWindow = mainWindow;
            desktop.MainWindow = mainWindow;

            var startupFiles = new System.Collections.Generic.List<string>();
            if (InitialCommandLineArgs != null && InitialCommandLineArgs.Files.Count > 0)
            {
                startupFiles.AddRange(InitialCommandLineArgs.Files.Where(System.IO.File.Exists));
            }
            else if (desktop.Args != null && desktop.Args.Length > 0)
            {
                startupFiles.AddRange(desktop.Args.Where(System.IO.File.Exists));
            }

            lock (_startupLock)
            {
                _activeMainWindow = mainWindow;
                _activeViewModel = vm;

                while (_pendingStartupFiles.TryDequeue(out var pending))
                {
                    if (System.IO.File.Exists(pending) && !startupFiles.Contains(pending, System.StringComparer.OrdinalIgnoreCase))
                    {
                        startupFiles.Add(pending);
                    }
                }
            }

            if (startupFiles.Count > 0)
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(async () => await vm.AddFilesAsync(startupFiles));
            }

            if (ViewportDiagnostics.Enabled)
            {
                ViewportDiagnostics.ExitHandler = () =>
                {
                    if (Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime lifetime &&
                        lifetime.MainWindow != null)
                    {
                        lifetime.MainWindow.Close();
                    }
                    else
                    {
                        System.Environment.Exit(0);
                    }
                };
                mainWindow.Closed += (_, _) => ViewportDiagnostics.Shutdown("main_window_closed");
                if (ViewportDiagnostics.OpenEditorRequested)
                {
                    var diagFiles = new System.Collections.Generic.List<string>();
                    string? diagEnv = System.Environment.GetEnvironmentVariable("FUJIFY_VIEWPORT_DIAG_FILES");
                    if (!string.IsNullOrWhiteSpace(diagEnv))
                    {
                        foreach (string part in diagEnv.Split(new[] { ';' }, System.StringSplitOptions.RemoveEmptyEntries))
                        {
                            string path = part.Trim().Trim('"');
                            if (path.Length > 0 && System.IO.File.Exists(path))
                            {
                                diagFiles.Add(System.IO.Path.GetFullPath(path));
                            }
                        }
                    }
                    if (diagFiles.Count == 0) diagFiles.AddRange(startupFiles);
                    Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
                    {
                        try
                        {
                            // Let the window finish opening before switching workspace.
                            await System.Threading.Tasks.Task.Delay(300);
                            vm.IsPhotoEditorActive = true;
                            if (diagFiles.Count > 0)
                            {
                                vm.PhotoEditor.OpenPaths(diagFiles, selectFirst: true);
                            }
                            ViewportDiagnostics.OpenEditorEvent(
                                diagFiles, true, diagFiles.Count > 0 ? "opened" : "no_files");
                        }
                        catch (System.Exception ex)
                        {
                            ViewportDiagnostics.OpenEditorEvent(diagFiles, true, "error", ex.Message);
                        }
                    });
                }
                else
                {
                    ViewportDiagnostics.OpenEditorEvent(startupFiles, false, "not_requested");
                }
            }

            // Automated verification screenshot captures
            if (System.Environment.GetEnvironmentVariable("FUJIFIER_SCREENSHOT_MAIN") is { Length: > 0 } mainPath)
            {
                mainWindow.Loaded += async (s, e) =>
                {
                    await System.Threading.Tasks.Task.Delay(1000);
                    int mw = System.Math.Max(1180, (int)mainWindow.Bounds.Width);
                    int mh = System.Math.Max(800, (int)mainWindow.Bounds.Height);
                    var rtb = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize(mw, mh), new Avalonia.Vector(96, 96));
                    rtb.Render(mainWindow);
                    rtb.Save(mainPath, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                    System.Environment.Exit(0);
                };
            }
            else if (System.Environment.GetEnvironmentVariable("FUJIFIER_SCREENSHOT_GRID") is { Length: > 0 } gridPath)
            {
                mainWindow.Loaded += async (s, e) =>
                {
                    await System.Threading.Tasks.Task.Delay(1000);
                    vm.SetGridViewCommand.Execute(null);
                    await System.Threading.Tasks.Task.Delay(500);
                    int mw = System.Math.Max(1180, (int)mainWindow.Bounds.Width);
                    int mh = System.Math.Max(800, (int)mainWindow.Bounds.Height);
                    var rtb = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize(mw, mh), new Avalonia.Vector(96, 96));
                    rtb.Render(mainWindow);
                    rtb.Save(gridPath, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                    System.Environment.Exit(0);
                };
            }
            else if (System.Environment.GetEnvironmentVariable("FUJIFIER_SCREENSHOT_GRID_CONTEXT") is { Length: > 0 } gridCtxPath)
            {
                mainWindow.Loaded += async (s, e) =>
                {
                    await System.Threading.Tasks.Task.Delay(1000);
                    vm.SetGridViewCommand.Execute(null);
                    await System.Threading.Tasks.Task.Delay(500);
                    if (mainWindow.Content is Views.MainView mainView)
                    {
                        var borders = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(mainView).OfType<Avalonia.Controls.Border>();
                        var border = borders.FirstOrDefault(b => b.Classes.Contains("grid-card"));
                        if (border?.ContextMenu != null)
                        {
                            border.ContextMenu.Open(border);
                        }
                    }
                    await System.Threading.Tasks.Task.Delay(600);
                    int mw = System.Math.Max(1180, (int)mainWindow.Bounds.Width);
                    int mh = System.Math.Max(800, (int)mainWindow.Bounds.Height);
                    var rtb = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize(mw, mh), new Avalonia.Vector(96, 96));
                    rtb.Render(mainWindow);
                    rtb.Save(gridCtxPath, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                    System.Environment.Exit(0);
                };
            }
            else if (System.Environment.GetEnvironmentVariable("FUJIFIER_SCREENSHOT_PHOTOINFO") is { Length: > 0 } piPath)
            {
                mainWindow.Loaded += async (s, e) =>
                {
                    await System.Threading.Tasks.Task.Delay(1000);
                    vm.SelectInspectorInfoTabCommand.Execute(null);
                    if (vm.Files.Count > 0)
                    {
                        vm.SelectedFile = vm.Files[0];
                    }
                    await System.Threading.Tasks.Task.Delay(500);
                    int mw = System.Math.Max(1180, (int)mainWindow.Bounds.Width);
                    int mh = System.Math.Max(800, (int)mainWindow.Bounds.Height);
                    var rtb = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize(mw, mh), new Avalonia.Vector(96, 96));
                    rtb.Render(mainWindow);
                    rtb.Save(piPath, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                    System.Environment.Exit(0);
                };
            }
            else if (System.Environment.GetEnvironmentVariable("FUJIFIER_SCREENSHOT_PREFS") is { Length: > 0 } prefsPath)
            {
                mainWindow.Loaded += async (s, e) =>
                {
                    await System.Threading.Tasks.Task.Delay(500);
                    var prefsVm = new ViewModels.PreferencesViewModel(settingsService, licenseService, updateService: null, dialogService);
                    // Screenshot runs can ask for one tab, e.g. FUJIFIER_SCREENSHOT_PREFS_TAB=Editor.
                    if (System.Environment.GetEnvironmentVariable("FUJIFIER_SCREENSHOT_PREFS_TAB") is { Length: > 0 } tabName &&
                        System.Enum.TryParse<ViewModels.PreferencesTab>(tabName, ignoreCase: true, out var tab))
                    {
                        prefsVm.SelectTab(tab);
                    }
                    var prefsWin = new PreferencesWindow
                    {
                        DataContext = prefsVm
                    };
                    prefsWin.Loaded += async (s2, e2) =>
                    {
                        await System.Threading.Tasks.Task.Delay(800);
                        int pw = System.Math.Max(660, (int)prefsWin.Bounds.Width);
                        int ph = System.Math.Max(700, (int)prefsWin.Bounds.Height);
                        var prtb = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize(pw, ph), new Avalonia.Vector(96, 96));
                        prtb.Render(prefsWin);
                        prtb.Save(prefsPath, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                        System.Environment.Exit(0);
                    };
                    prefsWin.Show(mainWindow);
                };
            }
            else if (System.Environment.GetEnvironmentVariable("FUJIFIER_SCREENSHOT_ABOUT") is { Length: > 0 } aboutPath)
            {
                mainWindow.Loaded += async (s, e) =>
                {
                    await System.Threading.Tasks.Task.Delay(500);
                    var aboutWin = new AboutWindow();
                    aboutWin.Loaded += async (s2, e2) =>
                    {
                        await System.Threading.Tasks.Task.Delay(800);
                        int aw = System.Math.Max(440, (int)aboutWin.Bounds.Width);
                        int ah = System.Math.Max(470, (int)aboutWin.Bounds.Height);
                        var artb = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize(aw, ah), new Avalonia.Vector(96, 96));
                        artb.Render(aboutWin);
                        artb.Save(aboutPath, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                        System.Environment.Exit(0);
                    };
                    aboutWin.Show(mainWindow);
                };
            }
            else if (System.Environment.GetEnvironmentVariable("FUJIFIER_SCREENSHOT_MOBILE") is { Length: > 0 } mobPath)
            {
                mainWindow.Loaded += async (s, e) =>
                {
                    mainWindow.Width = 480;
                    mainWindow.Height = 720;
                    await System.Threading.Tasks.Task.Delay(1000);
                    int mw = (int)mainWindow.Bounds.Width;
                    int mh = (int)mainWindow.Bounds.Height;
                    if (mw <= 0) mw = 480;
                    if (mh <= 0) mh = 720;
                    var rtb = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize(mw, mh), new Avalonia.Vector(96, 96));
                    rtb.Render(mainWindow);
                    rtb.Save(mobPath, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                    System.Environment.Exit(0);
                };
            }
            else if (System.Environment.GetEnvironmentVariable("FUJIFIER_SCREENSHOT_MOBILE_OPEN") is { Length: > 0 } mobOpenPath)
            {
                mainWindow.Loaded += async (s, e) =>
                {
                    mainWindow.Width = 480;
                    mainWindow.Height = 720;
                    await System.Threading.Tasks.Task.Delay(1000);
                    vm.OpenMobileSidebarCommand.Execute(null);
                    await System.Threading.Tasks.Task.Delay(600);
                    int mw = (int)mainWindow.Bounds.Width;
                    int mh = (int)mainWindow.Bounds.Height;
                    if (mw <= 0) mw = 480;
                    if (mh <= 0) mh = 720;
                    var rtb = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize(mw, mh), new Avalonia.Vector(96, 96));
                    rtb.Render(mainWindow);
                    rtb.Save(mobOpenPath, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                    System.Environment.Exit(0);
                };
            }
            else if (System.Environment.GetEnvironmentVariable("FUJIFIER_SCREENSHOT_MOBILE_INFO") is { Length: > 0 } mobInfoPath)
            {
                mainWindow.Loaded += async (s, e) =>
                {
                    mainWindow.Width = 480;
                    mainWindow.Height = 720;
                    await System.Threading.Tasks.Task.Delay(1000);
                    vm.OpenMobileSidebarCommand.Execute(null);
                    vm.SelectInspectorInfoTabCommand.Execute(null);
                    await System.Threading.Tasks.Task.Delay(600);
                    int mw = (int)mainWindow.Bounds.Width;
                    int mh = (int)mainWindow.Bounds.Height;
                    if (mw <= 0) mw = 480;
                    if (mh <= 0) mh = 720;
                    var rtb = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize(mw, mh), new Avalonia.Vector(96, 96));
                    rtb.Render(mainWindow);
                    rtb.Save(mobInfoPath, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                    System.Environment.Exit(0);
                };
            }
            else if (System.Environment.GetEnvironmentVariable("FUJIFIER_SCREENSHOT_MOBILE_SETTINGS") is { Length: > 0 } mobSettingsPath)
            {
                mainWindow.Loaded += async (s, e) =>
                {
                    mainWindow.Width = 480;
                    mainWindow.Height = 720;
                    await System.Threading.Tasks.Task.Delay(1000);
                    if (vm.OpenPreferencesCommand is CommunityToolkit.Mvvm.Input.IAsyncRelayCommand asyncCmd)
                    {
                        await asyncCmd.ExecuteAsync(null);
                    }
                    else
                    {
                        vm.OpenPreferencesCommand.Execute(null);
                    }
                    await System.Threading.Tasks.Task.Delay(600);
                    int mw = (int)mainWindow.Bounds.Width;
                    int mh = (int)mainWindow.Bounds.Height;
                    if (mw <= 0) mw = 480;
                    if (mh <= 0) mh = 720;
                    var rtb = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize(mw, mh), new Avalonia.Vector(96, 96));
                    rtb.Render(mainWindow);
                    rtb.Save(mobSettingsPath, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                    System.Environment.Exit(0);
                };
            }
            System.Threading.Tasks.Task? desktopDelayTask = null;
            if (!licenseService.IsPro)
            {
                desktopDelayTask = Views.FreeTierDelayDialog.ShowDelayDialogAsync(mainWindow, licenseService, isPostConversion: false);
            }

            // Automatic update check on startup (if enabled)
            if (settingsService.Settings.CheckForUpdatesOnStartup)
            {
                _ = System.Threading.Tasks.Task.Run(async () =>
                {
                    try
                    {
                        if (desktopDelayTask != null)
                        {
                            await desktopDelayTask;
                            await System.Threading.Tasks.Task.Delay(500);
                        }
                        else
                        {
                            await System.Threading.Tasks.Task.Delay(2500);
                        }

                        var updateService = new Services.UpdateService(settingsService);
                        var result = await updateService.CheckForUpdateAsync(force: false);
                        if (result.IsUpdateAvailable && result.UpdateInfo != null)
                        {
                            Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
                            {
                                await Views.UpdateDialog.ShowUpdateDialogAsync(mainWindow, result.UpdateInfo, updateService, settingsService);
                            });
                        }
                    }
                    catch (System.Exception ex)
                    {
                        Services.AppLog.Warn("App", "Background update check error", ex);
                    }
                });
            }
        }
        else if (ApplicationLifetime is ISingleViewApplicationLifetime singleView)
        {
            var dialogService = new Services.DialogService(settingsService, licenseService);
            StartupTrace.Mark("app:vm-ctor:begin");
            var vm = new MainViewModel(dialogService: dialogService, settingsService: settingsService, licenseService: licenseService);
            StartupTrace.Mark("app:vm-ctor:end");
            var mainView = new MainView
            {
                DataContext = vm,
            };
            singleView.MainView = mainView;
            StartupTrace.Mark("app:mainview-set");

            // First layout is the closest managed signal to the frame the OS
            // counts as "Displayed", so it anchors the render half of startup.
            bool firstLayoutMarked = false;
            void MarkFirstLayout(object? sender, System.EventArgs e)
            {
                if (firstLayoutMarked)
                {
                    return;
                }

                firstLayoutMarked = true;
                StartupTrace.Mark("ui:first-layout");
                mainView.LayoutUpdated -= MarkFirstLayout;
            }

            mainView.LayoutUpdated += MarkFirstLayout;
            Avalonia.Threading.Dispatcher.UIThread.Post(
                () => StartupTrace.Mark("ui:render-turn"),
                Avalonia.Threading.DispatcherPriority.Render);

            // Free Tier Launch Delay Modal for mobile
            System.Threading.Tasks.Task? freeTierDelayTask = null;
            if (!licenseService.IsPro)
            {
                vm.ShowSplashAd();
                freeTierDelayTask = Views.FreeTierDelayDialog.ShowDelayDialogAsync(null, licenseService, isPostConversion: false);
            }

            // Automatic update check on startup (if enabled)
            if (settingsService.Settings.CheckForUpdatesOnStartup)
            {
                _ = System.Threading.Tasks.Task.Run(async () =>
                {
                    try
                    {
                        if (freeTierDelayTask != null)
                        {
                            await freeTierDelayTask;
                            await System.Threading.Tasks.Task.Delay(500);
                        }
                        else
                        {
                            await System.Threading.Tasks.Task.Delay(3000);
                        }

                        var updateService = new Services.UpdateService(settingsService);
                        var result = await updateService.CheckForUpdateAsync(force: false);
                        if (result.IsUpdateAvailable && result.UpdateInfo != null)
                        {
                            Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
                            {
                                await Views.UpdateDialog.ShowUpdateDialogAsync(null, result.UpdateInfo, updateService, settingsService);
                            });
                        }
                    }
                    catch (System.Exception ex)
                    {
                        Services.AppLog.Warn("App", "Background update check error", ex);
                    }
                });
            }
        }

        base.OnFrameworkInitializationCompleted();
        StartupTrace.Mark("app:framework-init:end");
    }

    private static void SyncContextMenuIntegration(Services.ISettingsService settingsService, Services.ILicenseService licenseService)
    {
        try
        {
            if (System.OperatingSystem.IsWindows())
            {
                Services.WindowsContextMenuService.RegisterOpenWith();
                if (settingsService.Settings.EnableWindowsContextMenu && licenseService.IsPro)
                {
                    Services.WindowsContextMenuService.RegisterContextMenu();
                }
                else if (Services.WindowsContextMenuService.IsContextMenuRegistered())
                {
                    Services.WindowsContextMenuService.UnregisterContextMenu();
                }
            }
            else if (System.OperatingSystem.IsMacOS())
            {
                if (settingsService.Settings.EnableWindowsContextMenu && licenseService.IsPro)
                {
                    Services.MacQuickActionService.RegisterQuickActions();
                }
                else if (Services.MacQuickActionService.AreQuickActionsRegistered())
                {
                    Services.MacQuickActionService.UnregisterQuickActions();
                }
            }
        }
        catch (System.Exception ex)
        {
            Services.AppLog.Warn("App", "Error syncing context menu", ex);
        }
    }
}

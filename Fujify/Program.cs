using Avalonia;
using Avalonia.Threading;
using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using Fujify.Common;
using Fujify.Services;

namespace Fujify;

sealed class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        if (NativeSelfTest.IsRequested(args))
        {
            Environment.Exit(NativeSelfTest.Run(Console.Out));
        }

        var parsed = CommandLineArgs.Parse(args);

        if (parsed.UnregisterContextMenu)
        {
            if (OperatingSystem.IsWindows())
            {
                WindowsContextMenuService.UnregisterContextMenu();
                WindowsContextMenuService.UnregisterOpenWith();
            }
            else if (OperatingSystem.IsMacOS())
            {
                MacQuickActionService.UnregisterQuickActions();
            }
            Environment.Exit(0);
            return;
        }

        if (parsed.RegisterContextMenu)
        {
            if (OperatingSystem.IsWindows())
            {
                WindowsContextMenuService.RegisterContextMenu();
                WindowsContextMenuService.RegisterOpenWith();
            }
            else if (OperatingSystem.IsMacOS())
            {
                MacQuickActionService.RegisterQuickActions();
            }
            Environment.Exit(0);
            return;
        }

        // Headless Linux detection: running on Linux with no DISPLAY or WAYLAND_DISPLAY
        bool isHeadlessLinux = OperatingSystem.IsLinux() &&
            string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")) &&
            string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));

        if (parsed.IsCliMode || parsed.ShowHelp || parsed.ShowVersion || parsed.ListModels || parsed.ListSimulations || (isHeadlessLinux && parsed.Files.Count > 0))
        {
            int exitCode = CliRunner.Run(parsed);
            Environment.Exit(exitCode);
            return;
        }

        string channel = parsed.IsQuickProcess ? SingleInstanceService.ChannelQuick : SingleInstanceService.ChannelMain;

        if (OperatingSystem.IsWindows())
        {
            if (!SingleInstanceService.TryAcquireMutex(channel))
            {
                // Another instance of Fujify is already running on this channel.
                // Forward files to the running instance via IPC and exit immediately.
                SingleInstanceService.SendPayloadToExistingInstance(new IpcPayload
                {
                    Mode = parsed.Mode.ToString().ToLowerInvariant(),
                    Files = parsed.Files
                }, channel);
                return;
            }

            // Primary instance: start Named Pipe listener
            SingleInstanceService.StartServer(payload =>
            {
                App.HandleIncomingPayload(payload);
            }, channel);
        }

        ConfigureCrashLogging();

        try
        {
            App.InitialCommandLineArgs = parsed;
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            // The window close starts the shell teardown; hold the process
            // until it finishes (bounded) so the render engine and its native
            // resources are released in order.
            App.DrainShutdownDisposal(TimeSpan.FromSeconds(5));
            if (OperatingSystem.IsWindows())
            {
                SingleInstanceService.Release(channel);
            }
        }
    }

    private const long MaxCrashLogBytes = 4L * 1024 * 1024;

    private static void ConfigureCrashLogging()
    {
        AppLog.EnsureSessionHeader(BuildEngineInfo());

        AppDomain.CurrentDomain.UnhandledException += (sender, e) =>
        {
            LogFatalException("AppDomain.UnhandledException", e.ExceptionObject as Exception);
        };

        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (sender, e) =>
        {
            LogFatalException("TaskScheduler.UnobservedTaskException", e.Exception);
        };

        // UI-thread exceptions are otherwise only handled by Avalonia's default trace
        // logging, which has no listener in a shipped build.
        try
        {
            Dispatcher.UIThread.UnhandledException += (sender, e) =>
            {
                LogFatalException("Dispatcher.UIThread.UnhandledException", e.Exception);
            };
        }
        catch (Exception ex)
        {
            AppLog.Warn("App", "Could not hook the UI dispatcher unhandled exception handler", ex);
        }
    }

    private static string? BuildEngineInfo()
    {
        try
        {
            var parts = new System.Collections.Generic.List<string>();
            try
            {
                if (DngLabNative.IsAvailable) parts.Add($"dnglab={DngLabNative.GetVersion() ?? "unknown"}");
            }
            catch { }
            try
            {
                if (Raw2RafNative.IsAvailable) parts.Add($"raw2raf={Raw2RafNative.GetVersion() ?? "unknown"}");
            }
            catch { }
            return parts.Count > 0 ? string.Join(", ", parts) : null;
        }
        catch
        {
            return null;
        }
    }

    private static void LogFatalException(string source, Exception? ex)
    {
        try
        {
            AppLog.Fatal(source, "Unhandled exception", ex);
        }
        catch
        {
            // AppLog never throws, but a crash handler must not either.
        }

        try
        {
            string logDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Fujifier");
            Directory.CreateDirectory(logDir);
            string logFile = Path.Combine(logDir, "crash.log");

            // Keep the crash artifact bounded: one previous file is enough to diagnose a report.
            var info = new FileInfo(logFile);
            if (info.Exists && info.Length > MaxCrashLogBytes)
            {
                File.Move(logFile, logFile + ".old", overwrite: true);
            }

            Version? version = typeof(Program).Assembly.GetName().Version;
            string versionText = version != null
                ? $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}"
                : "unknown";
            string entry =
                $"[{DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}] " +
                $"FATAL ({source}) Fujifier {versionText} on {RuntimeInformation.OSDescription} " +
                $"({RuntimeInformation.ProcessArchitecture}, {RuntimeInformation.RuntimeIdentifier}):\n" +
                $"{ex?.ToString() ?? "Unknown exception"}\n\n";
            File.AppendAllText(logFile, entry);
        }
        catch
        {
            // Suppress secondary crash logging errors
        }
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
    {
        AppBuilder builder = AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

        // Opt-in developer switch only: a composition swap chain can allow lower
        // latency independent flips on Windows, but it needs an opaque ANGLE/EGL
        // surface (our Mica/transparency path defeats the benefit) and a failure
        // throws RenderTargetCorruptedException with no framework fallback.
        if (OperatingSystem.IsWindows() &&
            Environment.GetEnvironmentVariable("FUJIFY_WIN32_COMPOSITION_SWAPCHAIN") == "1")
        {
            builder = builder.With(new Win32PlatformOptions { UseCompositionSwapChain = true });
        }

        return builder;
    }
}

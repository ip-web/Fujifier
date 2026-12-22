using Android.App;
using Android.Runtime;
using Avalonia;
using Avalonia.Android;
using Avalonia.Skia;
using System;

namespace Fujify.Android;

[Application]
public class MainApplication : AvaloniaAndroidApplication<App>
{
    public MainApplication(IntPtr javaReference, JniHandleOwnership transfer)
        : base(javaReference, transfer)
    {
        Fujify.Diagnostics.StartupTrace.SetSink(
            line => global::Android.Util.Log.Info("FujifierStartup", line));
        Fujify.Diagnostics.StartupTrace.Mark("process:application-ctor");
    }

    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
    {
        return base.CustomizeAppBuilder(builder)
            .WithInterFont()
            .With(new SkiaOptions
            {
                MaxGpuResourceSizeBytes = 256 * 1024 * 1024
            });
    }

    public override void OnCreate()
    {
        Fujify.Diagnostics.StartupTrace.Mark("process:application-oncreate:begin");

        if (Fujify.Services.NativeSelfTest.IsRequested())
        {
            Environment.Exit(Fujify.Services.NativeSelfTest.Run(Console.Out));
        }

        base.OnCreate();
        Fujify.Diagnostics.StartupTrace.Mark("process:application-oncreate:end");

        try
        {
            var settings = new Fujify.Services.SettingsService().Settings;
            var kind = Fujify.Services.PhotoEditor.RenderEngineFactory.ResolveKind(settings);
            global::Android.Util.Log.Debug("FujifierGreyCard",
                $"[Fujify] engine={kind} greycardAvailable={Fujify.Services.PhotoEditor.GreyCardRenderEngine.IsNativeAvailable}");
        }
        catch (Exception ex)
        {
            global::Android.Util.Log.Debug("FujifierGreyCard", $"[Fujify] engine probe failed: {ex.Message}");
        }

        Fujify.Diagnostics.StartupTrace.Mark("process:application-engine-probe:done");
    }
}


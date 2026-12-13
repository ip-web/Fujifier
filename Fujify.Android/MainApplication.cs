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
        if (Fujify.Services.NativeSelfTest.IsRequested())
        {
            Environment.Exit(Fujify.Services.NativeSelfTest.Run(Console.Out));
        }

        base.OnCreate();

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
    }
}


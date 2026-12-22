using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Avalonia;
using Avalonia.Android;
using Avalonia.Skia;
using Fujify.Services;
using Fujify.Services.Camera;
using Fujify.ViewModels;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Fujify.Android;

[Activity(
    Label = "Fujifier",
    Theme = "@style/MyTheme.NoActionBar",
    Icon = "@drawable/icon",
    MainLauncher = true,
    LaunchMode = LaunchMode.SingleTop,
    HardwareAccelerated = true,
    WindowSoftInputMode = SoftInput.AdjustResize | SoftInput.StateHidden,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize)]
[IntentFilter(
    new[] { Intent.ActionSend },
    Categories = new[] { Intent.CategoryDefault },
    DataMimeType = "image/*")]
[IntentFilter(
    new[] { Intent.ActionSend },
    Categories = new[] { Intent.CategoryDefault },
    DataMimeType = "application/octet-stream")]
[IntentFilter(
    new[] { Intent.ActionSendMultiple },
    Categories = new[] { Intent.CategoryDefault },
    DataMimeType = "image/*")]
[IntentFilter(
    new[] { Intent.ActionSendMultiple },
    Categories = new[] { Intent.CategoryDefault },
    DataMimeType = "application/octet-stream")]
[IntentFilter(
    new[] { Intent.ActionView },
    Categories = new[] { Intent.CategoryDefault, Intent.CategoryBrowsable },
    DataMimeType = "image/*")]
[IntentFilter(
    new[] { Intent.ActionView },
    Categories = new[] { Intent.CategoryDefault, Intent.CategoryBrowsable },
    DataMimeType = "application/octet-stream")]
[IntentFilter(
    new[] { Intent.ActionView },
    Categories = new[] { Intent.CategoryDefault, Intent.CategoryBrowsable },
    DataScheme = "fujifier",
    DataHost = "oauth-callback")]
public class MainActivity : AvaloniaMainActivity
{
    public static MainActivity? Instance { get; private set; }
    private const int StoragePermissionRequestCode = 2001;
    private const int CameraPermissionRequestCode = 2002;
    private const int AudioPermissionRequestCode = 2003;
    private const string FileProviderAuthority = "com.ipweb.fujifier.fileprovider";
    private const string ShareDirectoryName = "Fujifier_Share";
    private TaskCompletionSource<bool>? _cameraPermissionTcs;
    private TaskCompletionSource<bool>? _audioPermissionTcs;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        Fujify.Diagnostics.StartupTrace.Mark("activity:oncreate:begin");
        Instance = this;
        Fujify.Controls.CameraViewfinderPlatformBridge.Factory = new AndroidCameraViewfinderFactory();
        WirePlatformStorageAndCameraBridges();
        ApplyEdgeToEdgeWindow();
        AdManager.Instance.PreInitialize(this);
        Fujify.Diagnostics.StartupTrace.Mark("activity:pre-base:done");
        base.OnCreate(savedInstanceState);
        Fujify.Diagnostics.StartupTrace.Mark("activity:after-base:done");
        ApplyEdgeToEdgeWindow();
        Window?.DecorView?.Post(() => ApplyEdgeToEdgeWindow());
        Window?.SetSoftInputMode(SoftInput.AdjustResize | SoftInput.StateHidden);
        EnableHighRefreshRate();
        RequestRuntimeStoragePermissions();
        MainViewModel.Instance?.Library.RefreshCatalogFolders();
        Fujify.Diagnostics.StartupTrace.Mark("activity:catalog-refresh:done");

        Fujify.Services.DeviceIdentityService.PlatformDeviceNameProvider = () =>
        {
            try
            {
                var resolver = ApplicationContext?.ContentResolver;
                if (resolver != null)
                {
                    string? name = global::Android.Provider.Settings.Global.GetString(resolver, "device_name");
                    if (!string.IsNullOrWhiteSpace(name)) return name;
                }
            }
            catch { }

            try
            {
                string model = global::Android.OS.Build.Model ?? "";
                string manufacturer = global::Android.OS.Build.Manufacturer ?? "";
                if (!string.IsNullOrWhiteSpace(model))
                {
                    if (!string.IsNullOrWhiteSpace(manufacturer) && !model.StartsWith(manufacturer, StringComparison.OrdinalIgnoreCase))
                    {
                        return $"{manufacturer} {model}";
                    }
                    return model;
                }
            }
            catch { }

            return "Android Device";
        };

        try
        {
            OnBackPressedDispatcher.AddCallback(this, new AndroidXBackCallback(HandleBackNavigation));
        }
        catch (Exception ex)
        {
            global::Android.Util.Log.Warn("Fujifier", $"Could not register OnBackPressedDispatcher callback: {ex.Message}");
        }

        if (OperatingSystem.IsAndroidVersionAtLeast(33))
        {
            try
            {
                OnBackInvokedDispatcher.RegisterOnBackInvokedCallback(0, new BackInvokedCallback(HandleBackNavigation));
            }
            catch (Exception ex)
            {
                global::Android.Util.Log.Warn("Fujifier", $"Could not register OnBackInvokedCallback: {ex.Message}");
            }
        }

        // Crash interceptor: log exception without swallowing fatal crashes into broken state
        global::Android.Runtime.AndroidEnvironment.UnhandledExceptionRaiser += (sender, args) =>
        {
            var ex = args.Exception;
            global::Android.Util.Log.Error("FujifierCrash", $"[Fujifier Crash Interceptor]: {ex}");
            AppLog.Fatal("Android", "Unhandled exception", ex);
            try
            {
                string logPath = Path.Combine(CacheDir?.AbsolutePath ?? "", "crash.log");
                var info = new FileInfo(logPath);
                if (info.Exists && info.Length > 1024 * 1024)
                {
                    File.Move(logPath, logPath + ".old", overwrite: true);
                }
                File.AppendAllText(logPath, $"[{DateTime.UtcNow:O}] {ex}\n\n");
            }
            catch { }
        };

        AppDomain.CurrentDomain.UnhandledException += (sender, args) =>
        {
            var ex = args.ExceptionObject as Exception;
            global::Android.Util.Log.Error("FujifierCrash", $"[Fujifier AppDomain Interceptor]: {ex}");
            AppLog.Fatal("Android", "Unhandled exception", ex);
        };

        // Process any incoming share or view intent
        HandleIncomingIntent(Intent);

        // Initialize Google Mobile Ads (Banner, Splash Video, Interstitial)
        AdManager.Instance.Initialize(this);
    }

    /// <summary>
    /// Flat, app-private directory holding the camera outputs (<c>FUJI_*</c>). Prefers the external files
    /// directory so the files survive cache eviction and app updates; falls back to internal
    /// <c>files/Documents</c>. The directory is created on demand and stays a flat list of files, which the
    /// in-app gallery (<see cref="CameraCaptureGalleryService"/>) relies on.
    /// </summary>
    private string ResolveCameraCaptureDirectory()
    {
        try
        {
            string? external = GetExternalFilesDir(global::Android.OS.Environment.DirectoryDocuments)?.AbsolutePath;
            string? files = FilesDir?.AbsolutePath;
            string directory = !string.IsNullOrWhiteSpace(external)
                ? external!
                : !string.IsNullOrWhiteSpace(files)
                    ? Path.Combine(files!, "Documents")
                    : Path.Combine(CacheDir?.AbsolutePath ?? Path.GetTempPath(), "Documents");

            Directory.CreateDirectory(directory);
            return directory;
        }
        catch (Exception ex)
        {
            global::Android.Util.Log.Warn("Fujifier", $"Could not resolve camera capture directory: {ex.Message}");
            string fallbackBase = !string.IsNullOrWhiteSpace(FilesDir?.AbsolutePath)
                ? FilesDir!.AbsolutePath
                : CacheDir?.AbsolutePath ?? Path.GetTempPath();
            string fallback = Path.Combine(fallbackBase, "Documents");
            try
            {
                Directory.CreateDirectory(fallback);
            }
            catch
            {
                // The caller still gets the best candidate path; later IO reports the failure.
            }

            return fallback;
        }
    }

    /// <summary>
    /// Moves camera captures written by older builds into the cache staging directory to the persistent
    /// capture directory. Runs in the background and is idempotent; only <c>FUJI_*</c> camera outputs move.
    /// </summary>
    private void MigrateLegacyCameraCaptures(string? legacyDirectory)
    {
        if (string.IsNullOrWhiteSpace(legacyDirectory))
        {
            return;
        }

        string target = ResolveCameraCaptureDirectory();
        if (string.IsNullOrWhiteSpace(target))
        {
            return;
        }

        string legacy = legacyDirectory!;
        if (string.Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(legacy)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(target)),
                StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                var result = CameraCaptureStorage.MigrateLegacyCaptures(legacy, target);
                if (result.Total > 0)
                {
                    global::Android.Util.Log.Info(
                        "Fujifier",
                        $"Camera capture migration: moved={result.Moved}, skipped={result.Skipped}.");
                }
            }
            catch (Exception ex)
            {
                global::Android.Util.Log.Warn("Fujifier", $"Camera capture migration failed: {ex.Message}");
            }
        });
    }

    private void WirePlatformStorageAndCameraBridges()
    {
        // Camera captures live in an app-private, persistent Documents directory (not the evictable cache dir).
        // Both the camera output path and the in-app gallery resolve this same flat directory.
        DialogService.PlatformStagingDirectoryResolver = ResolveCameraCaptureDirectory;
        MigrateLegacyCameraCaptures(CacheDir?.AbsolutePath);

        // Wire folder resolver to translate Android SAF tree URIs into real POSIX storage paths
        DialogService.PlatformFolderResolver = (uri) =>
        {
            try
            {
                if (uri == null) return null;
                var androidUri = global::Android.Net.Uri.Parse(uri.ToString());
                if (androidUri != null)
                {
                    if (Build.VERSION.SdkInt >= BuildVersionCodes.Kitkat &&
                        global::Android.Provider.DocumentsContract.IsTreeUri(androidUri))
                    {
                        string? docId = global::Android.Provider.DocumentsContract.GetTreeDocumentId(androidUri);
                        if (!string.IsNullOrEmpty(docId))
                        {
                            var treeUri = !string.IsNullOrEmpty(androidUri.Authority)
                                ? global::Android.Provider.DocumentsContract.BuildTreeDocumentUri(androidUri.Authority, docId) ?? androidUri
                                : androidUri;
                            TryTakePersistableReadWritePermission(treeUri);
                            if (!ReferenceEquals(treeUri, androidUri))
                            {
                                TryTakePersistableReadWritePermission(androidUri);
                            }

                            string resolved = DialogService.ResolveAndroidStoragePathString(docId);
                            if (string.IsNullOrWhiteSpace(resolved) || resolved == docId)
                            {
                                resolved = $"/saf/{Uri.EscapeDataString(docId)}";
                            }
                            RegisterSafTree(resolved, treeUri, docId);
                            return resolved;
                        }
                    }

                    TryTakePersistableReadWritePermission(androidUri);
                }
                return DialogService.ResolveAndroidStoragePathString(uri.ToString());
            }
            catch
            {
                return null;
            }
        };

        DialogService.PlatformDirectoryExistsResolver = (path) =>
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            try
            {
                if (Directory.Exists(path)) return true;
            }
            catch { }
            return TryFindSafTreeForPath(path, out _, out _, out _);
        };

        DialogService.PlatformDirectoryEnumerator = EnumerateAndroidDirectoryWithSaf;
        DialogService.PlatformFileMaterializer = MaterializeAndroidFileFromSaf;

        // Wire default public Pictures directory for Android
        DialogService.PlatformDefaultOutputDirectoryResolver = () =>
        {
            try
            {
                var pictures = global::Android.OS.Environment.GetExternalStoragePublicDirectory(
                    global::Android.OS.Environment.DirectoryPictures);
                if (pictures != null)
                {
                    return Path.Combine(pictures.AbsolutePath, "Fujifier");
                }
            }
            catch { }
            return "/storage/emulated/0/Pictures/Fujifier";
        };

        // Wire permission prompt hook
        DialogService.PlatformEnsurePermissionsCallback = () =>
        {
            RequestRuntimeStoragePermissions();
        };

        // Wire media scanner and photo album export for newly converted DNG files
        MainViewModel.PlatformFileCreatedCallback = (filePath) =>
        {
            SaveConvertedPhotoToGallery(this, filePath);
        };

        // Wire native Android Camera2 service & gallery export
        Fujify.Services.Camera.MobileCameraServiceRegistry.PlatformFactory = () => new AndroidCameraService(this);
        Fujify.Services.Camera.MobileCameraServiceRegistry.PlatformSaveToGalleryCallback = (filePath) =>
        {
            SaveConvertedPhotoToGallery(this, filePath);
        };
        Fujify.Services.Camera.MobileCameraServiceRegistry.PlatformShareFileCallback = ShareCameraFile;
        Fujify.Services.Camera.MobileCameraServiceRegistry.PlatformShareFilesCallback = ShareCameraFiles;

        // Wire Open in Lightroom handler
        MainViewModel.PlatformOpenInLightroomCallback = OpenInLightroom;

        // Wire native URL opening handler (Default Browser)
        MainViewModel.PlatformOpenUrlCallback = (url) =>
        {
            try
            {
                var uri = global::Android.Net.Uri.Parse(url);
                var browserIntent = new Intent(Intent.ActionView, uri);
                browserIntent.AddFlags(ActivityFlags.NewTask);
                StartActivity(browserIntent);
            }
            catch (Exception ex)
            {
                global::Android.Util.Log.Error("Fujifier", $"Error opening url {url}: {ex}");
            }
        };
    }

    private void ApplyEdgeToEdgeWindow()
    {
        try
        {
            AndroidX.Activity.EdgeToEdge.Enable(this);
        }
        catch { }

        try
        {
            if (Window != null)
            {
                AndroidX.Core.View.WindowCompat.SetDecorFitsSystemWindows(Window, false);
                if (OperatingSystem.IsAndroidVersionAtLeast(28) && Window.Attributes != null)
                {
                    Window.Attributes.LayoutInDisplayCutoutMode = LayoutInDisplayCutoutMode.ShortEdges;
                }
                Window.DecorView?.RequestApplyInsets();
            }
        }
        catch (Exception ex)
        {
            global::Android.Util.Log.Warn("Fujifier", $"Could not apply edge-to-edge insets: {ex.Message}");
        }
    }

    protected override void OnResume()
    {
        base.OnResume();
        ApplyEdgeToEdgeWindow();
        EnableHighRefreshRate();
        AdManager.Instance.Resume();
        NotifyCameraAppLifecycle(paused: false);
    }

    public override void OnWindowFocusChanged(bool hasFocus)
    {
        base.OnWindowFocusChanged(hasFocus);
        if (hasFocus)
        {
            ApplyEdgeToEdgeWindow();
        }
    }

    public override void OnConfigurationChanged(global::Android.Content.Res.Configuration newConfig)
    {
        base.OnConfigurationChanged(newConfig);
        EnableHighRefreshRate();
        NotifyCameraOrientationChanged();
    }

    /// <summary>
    /// A rotation does not recreate the activity (the manifest keeps orientation changes), so the
    /// camera has to be told. The view model forwards this to the running service, which only
    /// re-reads the display rotation for the viewfinder and level: no capture-session rebuild.
    /// </summary>
    private void NotifyCameraOrientationChanged()
    {
        void Invoke()
        {
            var main = MainViewModel.Instance;
            if (main == null || !main.IsCameraActive) return;
            main.Camera.RefreshCameraOrientation();
        }

        if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            Invoke();
        }
        else
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(Invoke);
        }
    }

    protected override void OnPause()
    {
        base.OnPause();
        AdManager.Instance.Pause();
        NotifyCameraAppLifecycle(paused: true);
        FlushPendingPersistence();
    }

    /// <summary>
    /// Writes debounced settings and catalog edits before Android can freeze or kill the
    /// process. Runs on the activity (UI) thread; failures stay non-fatal.
    /// </summary>
    private static void FlushPendingPersistence()
    {
        try
        {
            MainViewModel.Instance?.HandleAppSuspending();
        }
        catch (Exception ex)
        {
            global::Android.Util.Log.Warn("Fujifier", $"Suspend flush failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Releases the camera when the activity leaves the foreground and reopens it when it comes
    /// back, but only while the camera workspace is the active screen. Hooks are fire-and-forget:
    /// activity lifecycle callbacks must not block, and the view model serializes its own opens.
    /// </summary>
    private void NotifyCameraAppLifecycle(bool paused)
    {
        void Invoke()
        {
            var main = MainViewModel.Instance;
            if (main == null || !main.IsCameraActive) return;

            var camera = main.Camera;
            Task Hook() => paused ? camera.HandleAppPausedAsync() : camera.HandleAppResumedAsync();
            _ = RunCameraLifecycleHookAsync(Hook, paused ? "pause" : "resume");
        }

        if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            Invoke();
        }
        else
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(Invoke);
        }
    }

    private static async Task RunCameraLifecycleHookAsync(Func<Task> hook, string name)
    {
        try
        {
            await hook().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            global::Android.Util.Log.Warn("Fujifier", $"Camera {name} lifecycle hook failed: {ex.Message}");
        }
    }

    protected override void OnDestroy()
    {
        if (Instance == this) Instance = null;
        AdManager.Instance.Destroy();
        base.OnDestroy();
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        Intent = intent;
        HandleIncomingIntent(intent);
    }

    private void HandleIncomingIntent(Intent? intent)
    {
        if (intent == null) return;
        string? action = intent.Action;
        if (string.IsNullOrEmpty(action)) return;

        var uris = new List<global::Android.Net.Uri>();

        if (action == Intent.ActionSend)
        {
            global::Android.Net.Uri? streamUri = null;
            if (OperatingSystem.IsAndroidVersionAtLeast(33))
            {
#pragma warning disable CA1416
                streamUri = intent.GetParcelableExtra(Intent.ExtraStream, Java.Lang.Class.FromType(typeof(global::Android.Net.Uri))) as global::Android.Net.Uri;
#pragma warning restore CA1416
            }
            else
            {
#pragma warning disable CA1422
                streamUri = intent.GetParcelableExtra(Intent.ExtraStream) as global::Android.Net.Uri;
#pragma warning restore CA1422
            }

            if (streamUri != null)
            {
                uris.Add(streamUri);
            }
            else if (intent.Data != null)
            {
                uris.Add(intent.Data);
            }
            else if (intent.ClipData != null && intent.ClipData.ItemCount > 0)
            {
                for (int i = 0; i < intent.ClipData.ItemCount; i++)
                {
                    var u = intent.ClipData.GetItemAt(i)?.Uri;
                    if (u != null) uris.Add(u);
                }
            }
        }
        else if (action == Intent.ActionSendMultiple)
        {
            System.Collections.IList? list = null;
            if (OperatingSystem.IsAndroidVersionAtLeast(33))
            {
#pragma warning disable CA1416
                list = intent.GetParcelableArrayListExtra(Intent.ExtraStream, Java.Lang.Class.FromType(typeof(global::Android.Net.Uri)));
#pragma warning restore CA1416
            }
            else
            {
#pragma warning disable CA1422
                list = intent.GetParcelableArrayListExtra(Intent.ExtraStream);
#pragma warning restore CA1422
            }

            if (list != null)
            {
                foreach (var item in list)
                {
                    if (item is global::Android.Net.Uri u)
                    {
                        uris.Add(u);
                    }
                }
            }
            if (intent.ClipData != null && intent.ClipData.ItemCount > 0)
            {
                for (int i = 0; i < intent.ClipData.ItemCount; i++)
                {
                    var u = intent.ClipData.GetItemAt(i)?.Uri;
                    if (u != null && !uris.Contains(u)) uris.Add(u);
                }
            }
        }
        else if (action == Intent.ActionView)
        {
            if (intent.Data != null && string.Equals(intent.Data.Scheme, "fujifier", StringComparison.OrdinalIgnoreCase))
            {
                string? code = intent.Data.GetQueryParameter("code");
                string? state = intent.Data.GetQueryParameter("state");
                if (!string.IsNullOrEmpty(code))
                {
                    LicenseService.OnOAuthCallbackReceived?.Invoke(code, state);
                }
                return;
            }

            if (intent.Data != null)
            {
                uris.Add(intent.Data);
            }
            else if (intent.ClipData != null && intent.ClipData.ItemCount > 0)
            {
                for (int i = 0; i < intent.ClipData.ItemCount; i++)
                {
                    var u = intent.ClipData.GetItemAt(i)?.Uri;
                    if (u != null) uris.Add(u);
                }
            }
        }

        if (uris.Count == 0) return;

        // Process incoming URIs on a background thread so UI doesn't block while streaming
        Task.Run(async () =>
        {
            var stagedPaths = new List<string>();
            string stagingDir = DialogService.GetStagingDirectory();

            foreach (var uri in uris)
            {
                try
                {
                    string staged = await StageUriAsync(uri, stagingDir).ConfigureAwait(false);
                    if (!string.IsNullOrEmpty(staged) && File.Exists(staged))
                    {
                        stagedPaths.Add(staged);
                    }
                }
                catch (Exception ex)
                {
                    global::Android.Util.Log.Warn("Fujifier", $"Failed to stage incoming shared URI {uri}: {ex.Message}");
                }
            }

            if (stagedPaths.Count > 0)
            {
                if (MainViewModel.Instance != null)
                {
                    MainViewModel.Instance.ImportSharedFiles(stagedPaths);
                }
                else
                {
                    lock (MainViewModel.PendingInitialFiles)
                    {
                        MainViewModel.PendingInitialFiles.AddRange(stagedPaths);
                    }
                }
            }
        });
    }

    private async Task<string> StageUriAsync(global::Android.Net.Uri uri, string stagingDir)
    {
        if (uri.Scheme == "file")
        {
            string localPath = uri.Path ?? "";
            if (!string.IsNullOrEmpty(localPath) && File.Exists(localPath))
            {
                return localPath;
            }
        }

        string fileName = string.Empty;
        try
        {
            if (ContentResolver != null)
            {
                using var cursor = ContentResolver.Query(uri, null, null, null, null);
                if (cursor != null && cursor.MoveToFirst())
                {
                    int nameIdx = cursor.GetColumnIndex(global::Android.Provider.IOpenableColumns.DisplayName);
                    if (nameIdx >= 0)
                    {
                        string? name = cursor.GetString(nameIdx);
                        if (!string.IsNullOrWhiteSpace(name))
                        {
                            fileName = Path.GetFileName(name);
                        }
                    }
                }
            }
        }
        catch { }

        if (string.IsNullOrWhiteSpace(fileName))
        {
            string lastSegment = uri.LastPathSegment ?? "";
            if (!string.IsNullOrWhiteSpace(lastSegment))
            {
                fileName = Path.GetFileName(lastSegment);
            }
        }

        if (string.IsNullOrWhiteSpace(fileName))
        {
            fileName = $"shared_{Guid.NewGuid():N}.raw";
        }

        string destFilePath;
        if (ContentResolver != null)
        {
            using var inStream = ContentResolver.OpenInputStream(uri);
            if (inStream == null)
            {
                return string.Empty;
            }
            destFilePath = await DialogService.StageFileAsync(inStream, fileName, stagingDir).ConfigureAwait(false);
        }
        else
        {
            return string.Empty;
        }

        if (!File.Exists(destFilePath))
        {
            return string.Empty;
        }

        string ext = Path.GetExtension(destFilePath);
        if (string.IsNullOrEmpty(ext) || ext.Equals(".raw", StringComparison.OrdinalIgnoreCase))
        {
            string detected = DialogService.DetectRawExtension(destFilePath);
            if (!string.IsNullOrEmpty(detected) && !detected.Equals(".raw", StringComparison.OrdinalIgnoreCase))
            {
                string renamed = DialogService.GetUniqueStagingPath(
                    stagingDir,
                    Path.ChangeExtension(Path.GetFileName(destFilePath), detected));
                File.Move(destFilePath, renamed);
                destFilePath = renamed;
            }
        }

        return destFilePath;
    }

    private void OpenInLightroom(IReadOnlyList<string> targetFiles)
    {
        if (targetFiles == null || targetFiles.Count == 0) return;
        _ = OpenInLightroomAsync(targetFiles);
    }

    private async Task OpenInLightroomAsync(IReadOnlyList<string> targetFiles)
    {
        try
        {
            var uris = new List<global::Android.Net.Uri>(targetFiles.Count);
            int skipped = 0;
            foreach (string path in targetFiles)
            {
                var uri = await PrepareShareUriAsync(path, CancellationToken.None).ConfigureAwait(false);
                if (uri != null)
                {
                    uris.Add(uri);
                }
                else
                {
                    skipped++;
                }
            }

            if (uris.Count == 0)
            {
                ShowShareErrorToast();
                return;
            }

            if (skipped > 0)
            {
                ShowShareErrorToast();
            }

            RunOnUiThreadSafe(() => LaunchShareIntent(
                uris,
                "image/*",
                "Converted Photo",
                "Open in Adobe Lightroom",
                preferLightroom: true));
        }
        catch (System.OperationCanceledException)
        {
            // Sharing was canceled; the photos stay saved in the app.
        }
        catch (Exception ex)
        {
            AppLog.Error("Android", "Error opening files in Lightroom", ex);
            ShowShareErrorToast();
        }
    }

    private void EnableHighRefreshRate()
    {
        try
        {
            if (Window == null) return;
            var layoutParams = Window.Attributes;
            if (layoutParams == null) return;

            Display? display = null;
#pragma warning disable CA1416
            if (Build.VERSION.SdkInt >= BuildVersionCodes.R)
            {
                display = Display;
            }
#pragma warning restore CA1416
            else
            {
#pragma warning disable CS0618
                display = WindowManager?.DefaultDisplay;
#pragma warning restore CS0618
            }

            if (display != null)
            {
                var currentMode = display.GetMode();
                int currentWidth = currentMode?.PhysicalWidth ?? 0;
                int currentHeight = currentMode?.PhysicalHeight ?? 0;

                var supportedModes = display.GetSupportedModes();
                int matchingTargetModeId = 0;
                float maxRefreshRate = 0f;

                if (supportedModes != null && supportedModes.Length > 0)
                {
                    foreach (var mode in supportedModes)
                    {
                        if (mode.RefreshRate > maxRefreshRate)
                        {
                            maxRefreshRate = mode.RefreshRate;
                        }

                        // On foldable dual-screen devices (e.g. Galaxy Z Fold), ONLY match modes
                        // with the physical resolution of the currently active display (folded vs unfolded)
                        // to avoid SurfaceFlinger mode rejection falling back to 30Hz!
                        if (currentWidth > 0 && currentHeight > 0 &&
                            mode.PhysicalWidth == currentWidth && mode.PhysicalHeight == currentHeight)
                        {
                            if (mode.RefreshRate >= maxRefreshRate)
                            {
                                matchingTargetModeId = mode.ModeId;
                            }
                        }
                    }
                }

                if (maxRefreshRate < 60f)
                {
                    maxRefreshRate = 120f;
                }

                // PreferredRefreshRate directly requests 120Hz from the display hardware on the current resolution
                layoutParams.PreferredRefreshRate = maxRefreshRate;

                // PreferredDisplayModeId only if resolution strictly matches current screen
                if (matchingTargetModeId != 0)
                {
                    layoutParams.PreferredDisplayModeId = matchingTargetModeId;
                }
                else
                {
                    layoutParams.PreferredDisplayModeId = 0;
                }

                Window.Attributes = layoutParams;
                global::Android.Util.Log.Info("Fujifier", $"EnableHighRefreshRate: PreferredRefreshRate={maxRefreshRate}Hz, ModeId={matchingTargetModeId}");
            }
        }
        catch (Exception ex)
        {
            global::Android.Util.Log.Warn("Fujifier", $"EnableHighRefreshRate warning: {ex.Message}");
        }
    }

    public override bool DispatchKeyEvent(KeyEvent? e)
    {
        if (e?.KeyCode == Keycode.Back && e.Action == KeyEventActions.Down)
        {
            HandleBackNavigation();
            return true;
        }
        // Volume-button shutter: the camera screen installs the bridge while attached and only
        // consumes the key when the setting is on, photo mode is active and nothing is capturing.
        if (e != null && e.Action == KeyEventActions.Down &&
            (e.KeyCode == Keycode.VolumeUp || e.KeyCode == Keycode.VolumeDown) &&
            Fujify.Services.Camera.CameraVolumeShutterBridge.TryTriggerShutter?.Invoke() == true)
        {
            return true;
        }
        return base.DispatchKeyEvent(e);
    }

    public override void OnBackPressed()
    {
        HandleBackNavigation();
    }

    public override bool OnKeyDown(Keycode keyCode, KeyEvent? e)
    {
        if (keyCode == Keycode.Back && e?.Action == KeyEventActions.Down)
        {
            HandleBackNavigation();
            return true;
        }
        return base.OnKeyDown(keyCode, e);
    }

    private void HandleBackNavigation()
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
        {
            var vm = MainViewModel.Instance;
            if (vm == null)
            {
                FinishAffinity();
                return;
            }

            bool handled = vm.HandleBackAction();
            if (!handled)
            {
                // Main view: ask the user if they want to close the app as a pop up
                bool confirmExit = await vm.ShowConfirmationModalAsync(
                    Fujify.Localization.LocalizationManager.Tr("ExitAppTitle"),
                    Fujify.Localization.LocalizationManager.Tr("ExitAppMessage"),
                    confirmText: Fujify.Localization.LocalizationManager.Tr("ExitAppConfirm"),
                    cancelText: Fujify.Localization.LocalizationManager.Tr("Cancel"));

                if (confirmExit)
                {
                    FinishAffinity();
                }
            }
        });
    }

    public void RequestRuntimeStoragePermissions()
    {
        // No runtime storage permissions needed; Scoped Storage and SAF (ActionOpenDocument / ActionOpenDocumentTree)
        // grant transient read URI permissions without broad media library access.
    }

    public Task<bool> RequestCameraPermissionAsync()
    {
        if (CheckSelfPermission(global::Android.Manifest.Permission.Camera) == Permission.Granted)
        {
            return Task.FromResult(true);
        }

        _cameraPermissionTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        RequestPermissions(new[] { global::Android.Manifest.Permission.Camera }, CameraPermissionRequestCode);
        return _cameraPermissionTcs.Task;
    }

    public Task<bool> RequestAudioPermissionAsync()
    {
        if (CheckSelfPermission(global::Android.Manifest.Permission.RecordAudio) == Permission.Granted)
        {
            return Task.FromResult(true);
        }

        _audioPermissionTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        RequestPermissions(new[] { global::Android.Manifest.Permission.RecordAudio }, AudioPermissionRequestCode);
        return _audioPermissionTcs.Task;
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, [global::Android.Runtime.GeneratedEnum] Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode == StoragePermissionRequestCode)
        {
            MainViewModel.Instance?.Library.RefreshCatalogFolders();
        }
        else if (requestCode == CameraPermissionRequestCode)
        {
            bool granted = grantResults.Length > 0 && grantResults[0] == Permission.Granted;
            _cameraPermissionTcs?.TrySetResult(granted);
            _cameraPermissionTcs = null;
        }
        else if (requestCode == AudioPermissionRequestCode)
        {
            bool granted = grantResults.Length > 0 && grantResults[0] == Permission.Granted;
            _audioPermissionTcs?.TrySetResult(granted);
            _audioPermissionTcs = null;
        }
    }

    public void PromptAllFilesAccessPermission()
    {
        RequestRuntimeStoragePermissions();
    }

    private static string SanitizeSubfolderName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        string cleaned = raw.Replace('/', '_').Replace('\\', '_').Trim().Trim('.');
        foreach (char c in Path.GetInvalidFileNameChars())
        {
            cleaned = cleaned.Replace(c, '_');
        }
        return cleaned;
    }

    private void ShareCameraFile(Fujify.Services.Camera.CameraShareFile request)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.FilePath)) return;
        _ = ShareCameraFileAsync(request);
    }

    private async Task ShareCameraFileAsync(Fujify.Services.Camera.CameraShareFile request)
    {
        try
        {
            if (!File.Exists(request.FilePath)) return;

            var contentUri = await PrepareShareUriAsync(request.FilePath, CancellationToken.None).ConfigureAwait(false);
            if (contentUri == null)
            {
                ShowShareErrorToast();
                return;
            }

            string mime = string.IsNullOrWhiteSpace(request.MimeType) ? "application/octet-stream" : request.MimeType;
            RunOnUiThreadSafe(() => LaunchShareIntent(
                new[] { contentUri },
                mime,
                request.DisplayName ?? "Fujifier",
                request.DisplayName ?? string.Empty,
                preferLightroom: false));
        }
        catch (System.OperationCanceledException)
        {
            // Sharing was canceled; the capture stays saved in the app.
        }
        catch (Exception ex)
        {
            AppLog.Error("Android", $"Error sharing camera capture {request.FilePath}", ex);
            ShowShareErrorToast();
        }
    }

    private void LaunchShareIntent(
        IReadOnlyList<global::Android.Net.Uri> uris,
        string mimeType,
        string clipLabel,
        string chooserTitle,
        bool preferLightroom)
    {
        if (uris.Count == 0) return;

        Intent intent;
        if (uris.Count == 1)
        {
            intent = new Intent(Intent.ActionSend);
            intent.SetType(mimeType);
            intent.PutExtra(Intent.ExtraStream, uris[0]);
            intent.ClipData = ClipData.NewRawUri(clipLabel, uris[0]);
        }
        else
        {
            var parcelableUris = new List<IParcelable>(uris.Count);
            ClipData? clipData = null;
            foreach (var uri in uris)
            {
                parcelableUris.Add(uri);
                if (clipData == null)
                {
                    clipData = ClipData.NewUri(ContentResolver, clipLabel, uri);
                }
                else
                {
                    clipData.AddItem(new ClipData.Item(uri));
                }
            }

            intent = new Intent(Intent.ActionSendMultiple);
            intent.SetType(mimeType);
            intent.PutParcelableArrayListExtra(Intent.ExtraStream, parcelableUris);
            if (clipData != null)
            {
                intent.ClipData = clipData;
            }
        }

        intent.AddFlags(ActivityFlags.GrantReadUriPermission);

        if (preferLightroom && IsLightroomInstalled())
        {
            intent.SetPackage("com.adobe.lrmobile");
            try
            {
                StartActivity(intent);
                return;
            }
            catch (ActivityNotFoundException)
            {
                intent.SetPackage(null);
            }
        }

        var chooser = Intent.CreateChooser(intent, chooserTitle);
        if (chooser != null)
        {
            chooser.AddFlags(ActivityFlags.GrantReadUriPermission);
            StartActivity(chooser);
        }
        else
        {
            StartActivity(intent);
        }
    }

    private bool IsLightroomInstalled()
    {
        try
        {
            return PackageManager?.GetPackageInfo("com.adobe.lrmobile", 0) != null;
        }
        catch
        {
            return false;
        }
    }

    private void ShareCameraFiles(IReadOnlyList<Fujify.Services.Camera.CameraShareFile> requests)
    {
        if (requests == null || requests.Count == 0) return;
        if (requests.Count == 1)
        {
            ShareCameraFile(requests[0]);
            return;
        }

        _ = ShareCameraFilesAsync(requests);
    }

    private async Task ShareCameraFilesAsync(IReadOnlyList<Fujify.Services.Camera.CameraShareFile> requests)
    {
        try
        {
            var resolved = new List<(Fujify.Services.Camera.CameraShareFile Request, global::Android.Net.Uri Uri)>(requests.Count);
            int skipped = 0;
            foreach (var request in requests)
            {
                if (request == null || string.IsNullOrWhiteSpace(request.FilePath) || !File.Exists(request.FilePath))
                {
                    skipped++;
                    continue;
                }

                var uri = await PrepareShareUriAsync(request.FilePath, CancellationToken.None).ConfigureAwait(false);
                if (uri != null)
                {
                    resolved.Add((request, uri));
                }
                else
                {
                    skipped++;
                }
            }

            if (resolved.Count == 0)
            {
                ShowShareErrorToast();
                return;
            }

            if (skipped > 0)
            {
                ShowShareErrorToast();
            }

            var uris = new List<global::Android.Net.Uri>(resolved.Count);
            foreach (var entry in resolved)
            {
                uris.Add(entry.Uri);
            }

            string mime = resolved.Count == 1
                ? (string.IsNullOrWhiteSpace(resolved[0].Request.MimeType) ? "application/octet-stream" : resolved[0].Request.MimeType)
                : ResolveSharedMimeType(resolved);
            RunOnUiThreadSafe(() => LaunchShareIntent(
                uris,
                mime,
                resolved[0].Request.DisplayName ?? "Fujifier",
                resolved[0].Request.DisplayName ?? string.Empty,
                preferLightroom: false));
        }
        catch (System.OperationCanceledException)
        {
            // Sharing was canceled; the captures stay saved in the app.
        }
        catch (Exception ex)
        {
            AppLog.Error("Android", $"Error sharing {requests.Count} camera captures", ex);
            ShowShareErrorToast();
        }
    }

    private static string ResolveSharedMimeType(
        List<(Fujify.Services.Camera.CameraShareFile Request, global::Android.Net.Uri Uri)> resolved)
    {
        string? mime = null;
        foreach (var entry in resolved)
        {
            string current = string.IsNullOrWhiteSpace(entry.Request.MimeType)
                ? "application/octet-stream"
                : entry.Request.MimeType;
            if (mime == null)
            {
                mime = current;
            }
            else if (!string.Equals(mime, current, StringComparison.OrdinalIgnoreCase))
            {
                return "*/*";
            }
        }

        return mime ?? "*/*";
    }

    /// <summary>
    /// Returns a FileProvider URI for <paramref name="filePath"/>. Paths already inside one of the
    /// served Documents roots are shared in place; everything else is copied (off the UI thread)
    /// into the served share directory first, so the manifest roots stay narrow.
    /// </summary>
    private async Task<global::Android.Net.Uri?> PrepareShareUriAsync(string? filePath, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return null;
        }

        string source = CanonicalizeForFileProvider(filePath!);
        if (!File.Exists(source))
        {
            return null;
        }

        IReadOnlyList<string> servedRoots = ResolveFileProviderRoots();
        if (FileSharePreparation.IsUnderServedRoot(source, servedRoots))
        {
            try
            {
                return AndroidX.Core.Content.FileProvider.GetUriForFile(
                    this,
                    FileProviderAuthority,
                    new Java.IO.File(source));
            }
            catch (Exception ex)
            {
                AppLog.Warn("Android", $"FileProvider rejected in-root path '{source}'; copying to the share directory: {ex.Message}");
            }
        }

        string shareDirectory = ResolveShareDirectory();
        string sharedPath = await Task.Run(
            () =>
            {
                try
                {
                    FileSharePreparation.CleanupShareDirectory(
                        shareDirectory,
                        DateTime.UtcNow,
                        FileSharePreparation.DefaultShareRetention,
                        FileSharePreparation.DefaultShareMaxBytes);
                }
                catch (Exception ex)
                {
                    AppLog.Warn("Android", $"Share directory cleanup failed: {ex.Message}");
                }

                return FileSharePreparation.CopyToShareDirectory(source, shareDirectory, cancellationToken);
            },
            cancellationToken).ConfigureAwait(false);

        return AndroidX.Core.Content.FileProvider.GetUriForFile(
            this,
            FileProviderAuthority,
            new Java.IO.File(sharedPath));
    }

    /// <summary>
    /// The directories the manifest FileProvider actually serves: each configured base
    /// (external files, files, cache) plus its <c>Documents</c> path. Canonicalized to match
    /// FileProvider's own comparison.
    /// </summary>
    private IReadOnlyList<string> ResolveFileProviderRoots()
    {
        var roots = new List<string>(3);
        AddFileProviderRoot(roots, () =>
            GetExternalFilesDir(global::Android.OS.Environment.DirectoryDocuments)?.AbsolutePath);
        AddFileProviderRoot(roots, () =>
            FilesDir?.AbsolutePath is { Length: > 0 } files ? Path.Combine(files, "Documents") : null);
        AddFileProviderRoot(roots, () =>
            CacheDir?.AbsolutePath is { Length: > 0 } cache ? Path.Combine(cache, "Documents") : null);
        return roots;
    }

    private static void AddFileProviderRoot(List<string> roots, Func<string?> resolver)
    {
        try
        {
            string? path = resolver();
            if (!string.IsNullOrWhiteSpace(path))
            {
                roots.Add(CanonicalizeForFileProvider(path!));
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("Android", $"Could not resolve a FileProvider root: {ex.Message}");
        }
    }

    private string ResolveShareDirectory()
    {
        string baseDirectory = CacheDir?.AbsolutePath ?? FilesDir?.AbsolutePath ?? Path.GetTempPath();
        return Path.Combine(baseDirectory, "Documents", ShareDirectoryName);
    }

    private static string CanonicalizeForFileProvider(string path)
    {
        try
        {
            string? canonical = new Java.IO.File(path).CanonicalPath;
            if (!string.IsNullOrWhiteSpace(canonical))
            {
                return canonical!;
            }
        }
        catch
        {
            // Fall through to the lexical path.
        }

        try
        {
            return Path.GetFullPath(path);
        }
        catch
        {
            return path;
        }
    }

    private void ShowShareErrorToast()
    {
        try
        {
            string message = Fujify.Localization.LocalizationManager.Tr("SharePrepareFailed");
            RunOnUiThread(() =>
                global::Android.Widget.Toast.MakeText(this, message, global::Android.Widget.ToastLength.Long)?.Show());
        }
        catch (Exception ex)
        {
            global::Android.Util.Log.Warn("Fujifier", $"Could not show the share error message: {ex.Message}");
        }
    }

    private void RunOnUiThreadSafe(Action action)
    {
        void Guarded()
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                AppLog.Error("Android", "Share UI action failed", ex);
                ShowShareErrorToast();
            }
        }

        try
        {
            RunOnUiThread(Guarded);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Android", $"Could not post a share action to the UI thread: {ex.Message}");
            ShowShareErrorToast();
        }
    }

    public static void SaveConvertedPhotoToGallery(Context context, string filePath)
    {
        try
        {
            string fileName = Path.GetFileName(filePath);
            var vm = MainViewModel.Instance;

            // Determine if a subfolder is requested:
            // Check if the staged filePath is located inside a subfolder under staging dir
            string subfolder = string.Empty;
            string? parentDir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(parentDir))
            {
                string dirName = Path.GetFileName(parentDir);
                if (!string.IsNullOrEmpty(dirName) &&
                    !dirName.Equals("Fujifier_Staging", StringComparison.OrdinalIgnoreCase) &&
                    !dirName.Equals("cache", StringComparison.OrdinalIgnoreCase))
                {
                    subfolder = SanitizeSubfolderName(dirName);
                }
            }

            if (string.IsNullOrEmpty(subfolder) && vm != null && vm.CreateSubfolder)
            {
                string resolvedSubdir = OutputLocationHelper.ComputeTargetDirectory(
                    filePath,
                    customOutputFolder: null,
                    createSubfolder: true,
                    subfolderUseOriginalName: vm.SubfolderUseOriginalName,
                    subfolderSuffix: vm.SubfolderSuffix,
                    subfolderCustomName: vm.SubfolderCustomName);
                subfolder = SanitizeSubfolderName(Path.GetFileName(resolvedSubdir));
            }

            bool mediaStoreSaved = false;

            // 1. On Android 10+ (API >= 29), insert into MediaStore under Pictures/Fujifier (or Pictures/Fujifier/<subfolder>)
            if (OperatingSystem.IsAndroidVersionAtLeast(29))
            {
                mediaStoreSaved = SaveToMediaStore(context, filePath, fileName, subfolder);
            }

            // 2. Direct POSIX copy fallback only on pre-Android 10 or if MediaStore insert failed (avoids duplicate gallery entries)
            string targetPosixPath = string.Empty;
            if (!mediaStoreSaved)
            {
                string picturesDir = global::Android.OS.Environment.GetExternalStoragePublicDirectory(
                    global::Android.OS.Environment.DirectoryPictures)?.AbsolutePath ?? "";

                if (!string.IsNullOrEmpty(picturesDir))
                {
                    try
                    {
                        string targetFolder = !string.IsNullOrEmpty(subfolder)
                            ? Path.Combine(picturesDir, "Fujifier", subfolder)
                            : Path.Combine(picturesDir, "Fujifier");
                        if (!Directory.Exists(targetFolder))
                        {
                            Directory.CreateDirectory(targetFolder);
                        }
                        targetPosixPath = Path.Combine(targetFolder, fileName);
                        if (!string.Equals(filePath, targetPosixPath, StringComparison.OrdinalIgnoreCase))
                        {
                            File.Copy(filePath, targetPosixPath, overwrite: true);
                        }
                    }
                    catch (Exception ex)
                    {
                        global::Android.Util.Log.Warn("Fujifier", $"Direct POSIX copy to Pictures/Fujifier not permitted: {ex.Message}");
                    }
                }

                if (!string.IsNullOrEmpty(targetPosixPath) && File.Exists(targetPosixPath))
                {
                    global::Android.Media.MediaScannerConnection.ScanFile(
                        context,
                        new[] { targetPosixPath },
                        new[] { "image/x-adobe-dng" },
                        null);
                }
            }

            // 3. Prune temporary staged copy after successful gallery export to avoid leaking app cache storage
            if ((mediaStoreSaved || (!string.IsNullOrEmpty(targetPosixPath) && File.Exists(targetPosixPath))) &&
                filePath.Contains("Fujifier_Staging", StringComparison.OrdinalIgnoreCase) &&
                File.Exists(filePath))
            {
                try { File.Delete(filePath); } catch { }
            }

            global::Android.Util.Log.Info("Fujifier", $"SaveConvertedPhotoToGallery completed: fileName={fileName}, subfolder={subfolder}, mediaStoreSaved={mediaStoreSaved}, posixExists={!string.IsNullOrEmpty(targetPosixPath) && File.Exists(targetPosixPath)}");
        }
        catch (Exception ex)
        {
            global::Android.Util.Log.Error("Fujifier", $"Error in SaveConvertedPhotoToGallery: {ex}");
        }
    }

    private static bool SaveToMediaStore(Context context, string sourceFilePath, string fileName, string subfolder = "")
    {
        try
        {
            var resolver = context.ContentResolver;
            if (resolver == null) return false;

            var values = new ContentValues();
            values.Put(global::Android.Provider.MediaStore.IMediaColumns.DisplayName, fileName);
            string ext = Path.GetExtension(fileName)?.ToLowerInvariant() ?? ".dng";
            bool isVideo = ext is ".mp4" or ".mov";
            string mime = ext switch
            {
                ".jpg" or ".jpeg" => "image/jpeg",
                ".png" => "image/png",
                ".tif" or ".tiff" => "image/tiff",
                ".heic" or ".heif" => "image/heif",
                ".mp4" or ".mov" => "video/mp4",
                _ => "image/x-adobe-dng"
            };
            values.Put(global::Android.Provider.MediaStore.IMediaColumns.MimeType, mime);
            values.Put(global::Android.Provider.MediaStore.IMediaColumns.DateAdded, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            values.Put(global::Android.Provider.MediaStore.IMediaColumns.DateModified, DateTimeOffset.UtcNow.ToUnixTimeSeconds());

            if (OperatingSystem.IsAndroidVersionAtLeast(29))
            {
                string rootRel = isVideo ? "Movies/Fujifier" : "Pictures/Fujifier";
                string relPath = !string.IsNullOrWhiteSpace(subfolder)
                    ? $"{rootRel}/{subfolder}"
                    : rootRel;
                values.Put(global::Android.Provider.MediaStore.IMediaColumns.RelativePath, relPath);
                values.Put(global::Android.Provider.MediaStore.IMediaColumns.IsPending, 1);
            }

            var externalUri = isVideo
                ? global::Android.Provider.MediaStore.Video.Media.ExternalContentUri
                : global::Android.Provider.MediaStore.Images.Media.ExternalContentUri;
            if (externalUri == null)
            {
                global::Android.Util.Log.Error("Fujifier", "MediaStore.Images.Media.ExternalContentUri is null");
                return false;
            }

            var uri = resolver.Insert(externalUri, values);
            if (uri == null)
            {
                global::Android.Util.Log.Error("Fujifier", $"ContentResolver.Insert returned null for {fileName}");
                return false;
            }

            using (var inStream = File.OpenRead(sourceFilePath))
            using (var outStream = resolver.OpenOutputStream(uri))
            {
                if (outStream == null)
                {
                    global::Android.Util.Log.Error("Fujifier", $"OpenOutputStream returned null for {uri}");
                    return false;
                }
                inStream.CopyTo(outStream);
                outStream.Flush();
            }

            if (OperatingSystem.IsAndroidVersionAtLeast(29))
            {
                values.Clear();
                values.Put(global::Android.Provider.MediaStore.IMediaColumns.IsPending, 0);
                resolver.Update(uri, values, null, null);
            }

            global::Android.Util.Log.Info("Fujifier", $"SaveToMediaStore successfully saved {fileName} to URI: {uri}");
            return true;
        }
        catch (Exception ex)
        {
            global::Android.Util.Log.Error("Fujifier", $"SaveToMediaStore failed for {fileName}: {ex}");
            return false;
        }
    }

    private readonly object _safSync = new();
    private readonly Dictionary<string, (global::Android.Net.Uri TreeUri, string RootDocId)> _safTrees = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (global::Android.Net.Uri TreeUri, string DocId)> _safDirDocCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (global::Android.Net.Uri DocUri, long SizeBytes)> _safFileCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _materializeLock = new();
    private bool _safTreesLoadedFromPersisted;

    private static string NormalizeLogicalPath(string path) =>
        path.Replace('\\', '/').TrimEnd('/');

    private void TryTakePersistableReadWritePermission(global::Android.Net.Uri uri)
    {
        if (!string.Equals(uri.Scheme, "content", StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            ApplicationContext?.ContentResolver?.TakePersistableUriPermission(
                uri,
                ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantWriteUriPermission);
        }
        catch
        {
            try
            {
                ApplicationContext?.ContentResolver?.TakePersistableUriPermission(
                    uri,
                    ActivityFlags.GrantReadUriPermission);
            }
            catch { }
        }
    }

    private const string SafPrefsName = "FujifierSafTrees";

    private void RegisterSafTree(string logicalRoot, global::Android.Net.Uri treeUri, string rootDocId)
    {
        string norm = NormalizeLogicalPath(logicalRoot);
        if (string.IsNullOrEmpty(norm)) return;
        lock (_safSync)
        {
            _safTrees[norm] = (treeUri, rootDocId);
            _safDirDocCache[norm] = (treeUri, rootDocId);
        }
        try
        {
            var prefs = ApplicationContext?.GetSharedPreferences(SafPrefsName, FileCreationMode.Private);
            prefs?.Edit()?.PutString(norm, treeUri.ToString())?.Apply();
        }
        catch { }
    }

    private void EnsurePersistedSafTreesLoadedLocked()
    {
        if (_safTreesLoadedFromPersisted) return;
        _safTreesLoadedFromPersisted = true;
        try
        {
            var perms = ApplicationContext?.ContentResolver?.PersistedUriPermissions;
            if (perms != null)
            {
                foreach (var perm in perms)
                {
                    if (!perm.IsReadPermission || perm.Uri == null) continue;
                    RegisterPersistedTreeUriLocked(perm.Uri, explicitLogicalRoot: null);
                }
            }

            var prefs = ApplicationContext?.GetSharedPreferences(SafPrefsName, FileCreationMode.Private);
            if (prefs?.All != null)
            {
                foreach (var kv in prefs.All)
                {
                    if (kv.Value is string uriStr && !string.IsNullOrWhiteSpace(uriStr))
                    {
                        var parsed = global::Android.Net.Uri.Parse(uriStr);
                        if (parsed != null)
                        {
                            RegisterPersistedTreeUriLocked(parsed, kv.Key);
                        }
                    }
                }
            }
        }
        catch { }
    }

    private void RegisterPersistedTreeUriLocked(global::Android.Net.Uri u, string? explicitLogicalRoot)
    {
        if (!global::Android.Provider.DocumentsContract.IsTreeUri(u)) return;
        string? docId = global::Android.Provider.DocumentsContract.GetTreeDocumentId(u);
        if (string.IsNullOrEmpty(docId)) return;

        var treeUri = !string.IsNullOrEmpty(u.Authority)
            ? global::Android.Provider.DocumentsContract.BuildTreeDocumentUri(u.Authority, docId) ?? u
            : u;

        string resolved = !string.IsNullOrWhiteSpace(explicitLogicalRoot)
            ? explicitLogicalRoot
            : DialogService.ResolveAndroidStoragePathString(docId);
        if (string.IsNullOrWhiteSpace(resolved) || resolved == docId)
        {
            resolved = $"/saf/{Uri.EscapeDataString(docId)}";
        }
        string norm = NormalizeLogicalPath(resolved);
        if (!string.IsNullOrEmpty(norm) && !_safTrees.ContainsKey(norm))
        {
            _safTrees[norm] = (treeUri, docId);
            _safDirDocCache[norm] = (treeUri, docId);
        }
    }

    private bool TryFindSafTreeForPath(string path, out global::Android.Net.Uri treeUri, out string rootDocId, out string relativeSubpath)
    {
        treeUri = null!;
        rootDocId = string.Empty;
        relativeSubpath = string.Empty;

        string norm = NormalizeLogicalPath(path);
        if (string.IsNullOrEmpty(norm)) return false;

        lock (_safSync)
        {
            EnsurePersistedSafTreesLoadedLocked();

            string? bestRoot = null;
            foreach (var kv in _safTrees)
            {
                string root = kv.Key;
                if (string.Equals(norm, root, StringComparison.OrdinalIgnoreCase) ||
                    norm.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase))
                {
                    if (bestRoot == null || root.Length > bestRoot.Length)
                    {
                        bestRoot = root;
                        treeUri = kv.Value.TreeUri;
                        rootDocId = kv.Value.RootDocId;
                    }
                }
            }

            if (bestRoot == null) return false;
            relativeSubpath = norm.Length == bestRoot.Length
                ? string.Empty
                : norm.Substring(bestRoot.Length + 1);
            return true;
        }
    }

    private bool TryResolveSafDirDocId(string dirPath, out global::Android.Net.Uri treeUri, out string dirDocId)
    {
        treeUri = null!;
        dirDocId = string.Empty;
        string normDir = NormalizeLogicalPath(dirPath);

        lock (_safSync)
        {
            EnsurePersistedSafTreesLoadedLocked();
            if (_safDirDocCache.TryGetValue(normDir, out var cached))
            {
                treeUri = cached.TreeUri;
                dirDocId = cached.DocId;
                return true;
            }
        }

        if (!TryFindSafTreeForPath(normDir, out treeUri, out string rootDocId, out string rel))
        {
            return false;
        }

        if (string.IsNullOrEmpty(rel))
        {
            dirDocId = rootDocId;
            return true;
        }

        // Walk segments from tree root so any document provider (primary, SD, Downloads, etc.) resolves accurately
        string curDocId = rootDocId;
        string curPath = normDir.Substring(0, normDir.Length - rel.Length - 1);
        var resolver = ApplicationContext?.ContentResolver;
        if (resolver == null) return false;

        string[] segments = rel.Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (string seg in segments)
        {
            string? nextDocId = null;
            try
            {
                var childrenUri = global::Android.Provider.DocumentsContract.BuildChildDocumentsUriUsingTree(treeUri, curDocId);
                if (childrenUri == null) return false;
                string[] projection =
                {
                    global::Android.Provider.DocumentsContract.Document.ColumnDocumentId,
                    global::Android.Provider.DocumentsContract.Document.ColumnDisplayName,
                    global::Android.Provider.DocumentsContract.Document.ColumnMimeType
                };
                using var cursor = resolver.Query(childrenUri, projection, null, null, null);
                if (cursor != null)
                {
                    int idIdx = cursor.GetColumnIndex(global::Android.Provider.DocumentsContract.Document.ColumnDocumentId);
                    int nameIdx = cursor.GetColumnIndex(global::Android.Provider.DocumentsContract.Document.ColumnDisplayName);
                    int mimeIdx = cursor.GetColumnIndex(global::Android.Provider.DocumentsContract.Document.ColumnMimeType);
                    while (cursor.MoveToNext())
                    {
                        string? name = nameIdx >= 0 ? cursor.GetString(nameIdx) : null;
                        string? mime = mimeIdx >= 0 ? cursor.GetString(mimeIdx) : null;
                        if (!string.Equals(mime, global::Android.Provider.DocumentsContract.Document.MimeTypeDir, StringComparison.OrdinalIgnoreCase))
                            continue;
                        if (string.Equals(name, seg, StringComparison.OrdinalIgnoreCase))
                        {
                            nextDocId = idIdx >= 0 ? cursor.GetString(idIdx) : null;
                            break;
                        }
                    }
                }
            }
            catch
            {
                return false;
            }

            if (string.IsNullOrEmpty(nextDocId)) return false;
            curDocId = nextDocId;
            curPath = $"{curPath}/{seg}";
            lock (_safSync)
            {
                _safDirDocCache[curPath] = (treeUri, curDocId);
            }
        }

        dirDocId = curDocId;
        return true;
    }

    private IReadOnlyList<PlatformDirectoryEntry>? EnumerateAndroidDirectoryWithSaf(string dirPath)
    {
        if (string.IsNullOrWhiteSpace(dirPath)) return null;
        if (!TryResolveSafDirDocId(dirPath, out var treeUri, out string dirDocId))
        {
            return null;
        }

        var resolver = ApplicationContext?.ContentResolver;
        if (resolver == null) return null;

        string normDir = NormalizeLogicalPath(dirPath);
        var entries = new List<PlatformDirectoryEntry>();
        try
        {
            var childrenUri = global::Android.Provider.DocumentsContract.BuildChildDocumentsUriUsingTree(treeUri, dirDocId);
            if (childrenUri == null) return null;

            string[] projection =
            {
                global::Android.Provider.DocumentsContract.Document.ColumnDocumentId,
                global::Android.Provider.DocumentsContract.Document.ColumnDisplayName,
                global::Android.Provider.DocumentsContract.Document.ColumnMimeType,
                global::Android.Provider.DocumentsContract.Document.ColumnSize
            };

            using var cursor = resolver.Query(childrenUri, projection, null, null, null);
            if (cursor == null) return entries;

            int idIdx = cursor.GetColumnIndex(global::Android.Provider.DocumentsContract.Document.ColumnDocumentId);
            int nameIdx = cursor.GetColumnIndex(global::Android.Provider.DocumentsContract.Document.ColumnDisplayName);
            int mimeIdx = cursor.GetColumnIndex(global::Android.Provider.DocumentsContract.Document.ColumnMimeType);
            int sizeIdx = cursor.GetColumnIndex(global::Android.Provider.DocumentsContract.Document.ColumnSize);

            while (cursor.MoveToNext())
            {
                string? childId = idIdx >= 0 ? cursor.GetString(idIdx) : null;
                string? name = nameIdx >= 0 ? cursor.GetString(nameIdx) : null;
                string? mime = mimeIdx >= 0 ? cursor.GetString(mimeIdx) : null;
                long size = sizeIdx >= 0 && !cursor.IsNull(sizeIdx) ? cursor.GetLong(sizeIdx) : 0L;

                if (string.IsNullOrWhiteSpace(childId) || string.IsNullOrWhiteSpace(name)) continue;
                if (name.StartsWith('.')) continue;

                bool isDir = string.Equals(mime, global::Android.Provider.DocumentsContract.Document.MimeTypeDir, StringComparison.OrdinalIgnoreCase);
                string childPath = $"{normDir}/{name}";

                if (isDir)
                {
                    lock (_safSync)
                    {
                        _safDirDocCache[childPath] = (treeUri, childId);
                    }
                }
                else
                {
                    var docUri = global::Android.Provider.DocumentsContract.BuildDocumentUriUsingTree(treeUri, childId);
                    if (docUri != null)
                    {
                        lock (_safSync)
                        {
                            _safFileCache[childPath] = (docUri, size);
                        }
                    }
                }

                entries.Add(new PlatformDirectoryEntry(childPath, name, isDir, size));
            }
        }
        catch (Exception ex)
        {
            global::Android.Util.Log.Warn("Fujifier", $"SAF directory query failed for {dirPath}: {ex.Message}");
        }

        return entries;
    }

    private string? MaterializeAndroidFileFromSaf(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return null;

        try
        {
            if (File.Exists(filePath))
            {
                using var probe = File.OpenRead(filePath);
                if (probe.Length > 0) return filePath;
            }
        }
        catch
        {
            // Scoped Storage prevents direct POSIX open; stream via SAF below
        }

        string normPath = NormalizeLogicalPath(filePath);
        global::Android.Net.Uri? docUri = null;
        long expectedSize = 0;

        lock (_safSync)
        {
            if (_safFileCache.TryGetValue(normPath, out var cached))
            {
                docUri = cached.DocUri;
                expectedSize = cached.SizeBytes;
            }
        }

        if (docUri == null)
        {
            string? parentDir = Path.GetDirectoryName(normPath);
            if (!string.IsNullOrEmpty(parentDir))
            {
                EnumerateAndroidDirectoryWithSaf(parentDir);
                lock (_safSync)
                {
                    if (_safFileCache.TryGetValue(normPath, out var cached))
                    {
                        docUri = cached.DocUri;
                        expectedSize = cached.SizeBytes;
                    }
                }
            }
        }

        if (docUri == null) return filePath;

        var resolver = ApplicationContext?.ContentResolver;
        if (resolver == null) return filePath;

        string stagingDir = Path.Combine(DialogService.GetStagingDirectory(), "lib_cache");
        Directory.CreateDirectory(stagingDir);

        string fileName = Path.GetFileName(normPath);
        foreach (char c in Path.GetInvalidFileNameChars())
        {
            fileName = fileName.Replace(c, '_');
        }
        byte[] hashBytes = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(normPath));
        string hashPrefix = Convert.ToHexString(hashBytes, 0, 6).ToLowerInvariant();
        string cachedFilePath = Path.Combine(stagingDir, $"{hashPrefix}_{fileName}");

        lock (_materializeLock)
        {
            try
            {
                if (File.Exists(cachedFilePath))
                {
                    long existingLen = new FileInfo(cachedFilePath).Length;
                    if (existingLen > 0 && (expectedSize <= 0 || existingLen == expectedSize))
                    {
                        return cachedFilePath;
                    }
                }

                string tmpPath = cachedFilePath + ".tmp";
                using (var inStream = resolver.OpenInputStream(docUri))
                {
                    if (inStream == null) return filePath;
                    using var outStream = File.Create(tmpPath);
                    inStream.CopyTo(outStream);
                }

                if (File.Exists(tmpPath) && new FileInfo(tmpPath).Length > 0)
                {
                    File.Move(tmpPath, cachedFilePath, overwrite: true);
                    return cachedFilePath;
                }
            }
            catch (Exception ex)
            {
                global::Android.Util.Log.Warn("Fujifier", $"SAF file materialization failed for {filePath}: {ex.Message}");
            }
        }

        return filePath;
    }

    private class AndroidXBackCallback : AndroidX.Activity.OnBackPressedCallback
    {
        private readonly Action _action;
        public AndroidXBackCallback(Action action) : base(true) => _action = action;
        public override void HandleOnBackPressed() => _action();
    }

    private class BackInvokedCallback : Java.Lang.Object, global::Android.Window.IOnBackInvokedCallback
    {
        private readonly Action _action;
        public BackInvokedCallback(Action action) => _action = action;
        public void OnBackInvoked() => _action();
    }
}

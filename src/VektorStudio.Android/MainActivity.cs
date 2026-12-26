using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Provider;
using Android.Runtime;
using AndroidX.Core.View;
using Avalonia;
using Avalonia.Android;

namespace VektorStudio.Droid;

[Activity(Label = "VektorStudio", Theme = "@style/VektorStudio", Icon = "@drawable/icon", MainLauncher = true, Exported = true, LaunchMode = LaunchMode.SingleTask,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.SmallestScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.UiMode | ConfigChanges.Density)]
[IntentFilter([Intent.ActionSend], Categories = [Intent.CategoryDefault], DataMimeType = "image/*", Label = "In SVG umwandeln")]
public class MainActivity : AvaloniaMainActivity
{
    internal const string ResultExtra = "ergebnis";
    internal const int AskRunning = 4101, AskTest = 4102;

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode == AskTest)
        {
            if (grantResults is [Permission.Granted, ..]) JobService.ShowTest();
            // Android zeigt die Frage nicht (mehr): direkt zu den Einstellungen
            else if (OperatingSystem.IsAndroidVersionAtLeast(33) && !ShouldShowRequestPermissionRationale(Android.Manifest.Permission.PostNotifications)) VektorStudio.App.App.Notifier?.OpenSettings();
        }
        if (requestCode is AskTest or AskRunning) VektorStudio.App.App.NotifierChanged();
    }
    /// <summary>Die App ist gerade zu sehen; null = im Hintergrund.</summary>
    internal static MainActivity? Visible { get; private set; }

    protected override void OnResume()
    {
        base.OnResume();
        Visible = this;
        VektorStudio.App.App.NotifierChanged();
        JobService.ClearFinished();
    }

    protected override void OnPause()
    {
        if (Visible == this) Visible = null;
        base.OnPause();
    }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        VektorStudio.App.App.DarkChanged += ShowBars;
        ShowBars(VektorStudio.App.App.IsDark);
        // Nach einem Neuaufbau der Ansicht nicht noch einmal öffnen
        if (savedInstanceState == null) OpenShared(Intent);
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        OpenShared(intent);
    }

    protected override void OnDestroy()
    {
        VektorStudio.App.App.DarkChanged -= ShowBars;
        base.OnDestroy();
    }

    /// <summary>Bild aus „Teilen“ einer anderen App oder Ergebnis aus der Benachrichtigung.</summary>
    private void OpenShared(Intent? intent)
    {
        if (intent?.GetStringExtra(ResultExtra) is { } id) { VektorStudio.App.App.OpenResult(id); return; }
        if (intent?.Action != Intent.ActionSend || intent.ClipData?.GetItemAt(0)?.Uri is not { Scheme: "content" } uri || ContentResolver is not { } resolver) return;
        try
        {
            string name = "Bild";
            using (var c = resolver.Query(uri, [IOpenableColumns.DisplayName], null, null, null))
                if (c?.MoveToFirst() == true && c.GetString(0) is { Length: > 0 } n) name = n;
            using var stream = resolver.OpenInputStream(uri);
            if (stream == null) return;
            using var mem = new MemoryStream();
            stream.CopyTo(mem);
            VektorStudio.App.App.OpenShared(mem.ToArray(), name);
        }
        catch (Exception e) when (e is IOException or Java.Lang.Exception) { Android.Widget.Toast.MakeText(this, "Das Bild lässt sich nicht öffnen.", Android.Widget.ToastLength.Long)?.Show(); }
    }

    /// <summary>Uhr und Akku auf hellem Grund dunkel zeichnen und umgekehrt.</summary>
    private void ShowBars(bool dark)
    {
        if (Window is not { } w || WindowCompat.GetInsetsController(w, w.DecorView) is not { } bars) return;
        bars.AppearanceLightStatusBars = bars.AppearanceLightNavigationBars = !dark;
    }
}

[Application]
public class MainApplication(nint handle, JniHandleOwnership transfer) : AvaloniaAndroidApplication<VektorStudio.App.App>(handle, transfer)
{
    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
    {
        VektorStudio.App.App.Notifier = new JobNotifier();
        return base.CustomizeAppBuilder(builder).WithInterFont();
    }
}

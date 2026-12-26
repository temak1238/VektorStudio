using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Net.Wifi;
using Android.OS;
using VektorStudio.App;

namespace VektorStudio.Droid;

/// <summary>Vordergrunddienst, solange eine Umwandlung läuft: Android friert die App im Hintergrund sonst ein und kappt die
/// Verbindung. Er tut selbst nichts, hält aber Prozessor und WLAN wach und zeigt den Stand als Benachrichtigung.</summary>
[Service(Exported = false, ForegroundServiceType = ForegroundService.TypeDataSync)]
public sealed class JobService : Service
{
    internal const int RunningId = 1, FinishedId = 2;
    private const string RunningChannel = "laeuft", FinishedChannel = "fertig";
    private static bool _active;
    /// <summary>Letzter Fehler, zum Anzeigen im Prüffenster.</summary>
    internal static string? Problem { get; set; }
    private PowerManager.WakeLock? _wake;
    private WifiManager.WifiLock? _wifi;

    private static Context Ctx => Android.App.Application.Context;
    private static NotificationManager Manager => (NotificationManager)Ctx.GetSystemService(NotificationService)!;

    internal static void Show(string name, string text, DateTime startedUtc)
    {
        try
        {
            if (_active) { Manager.Notify(RunningId, Running(name, text, startedUtc)); return; }
            var intent = new Intent(Ctx, typeof(JobService)).PutExtra("name", name).PutExtra("text", text).PutExtra("start", startedUtc.Ticks);
            if (OperatingSystem.IsAndroidVersionAtLeast(26)) Ctx.StartForegroundService(intent); else Ctx.StartService(intent);
            _active = true;
        }
        // Aus dem Hintergrund darf der Dienst nicht starten. Dann läuft es ohne ihn weiter
        catch (Exception e) when (e is Java.Lang.Throwable or InvalidOperationException) { Problem = "Dienst: " + e.Message; }
    }

    internal static void End()
    {
        if (!_active) return;
        _active = false;
        try { Ctx.StopService(new Intent(Ctx, typeof(JobService))); }
        catch (Java.Lang.Exception) { }
    }

    internal static void ShowFinished(string name, string text, string? resultId)
    {
        try
        {
            var n = Builder(FinishedChannel, "Umwandlung fertig", NotificationImportance.Default, Open(resultId))
                .SetContentTitle(resultId == null ? "Umwandlung fehlgeschlagen" : "SVG ist fertig").SetContentText(resultId == null ? $"{name}: {text}" : name)
                .SetStyle(new Notification.BigTextStyle().BigText(resultId == null ? $"{name}: {text}" : name)).SetAutoCancel(true);
            Manager.Notify(FinishedId, n.Build());
        }
        catch (Exception e) when (e is Java.Lang.Throwable or InvalidOperationException) { Problem = "Meldung: " + e.Message; }
    }

    /// <summary>Hat der Benutzer die Benachrichtigungen oder die Art „fertig“ abgeschaltet?</summary>
    internal static bool Enabled
    {
        get
        {
            try { return Manager.AreNotificationsEnabled() && Manager.GetNotificationChannel(FinishedChannel)?.Importance != NotificationImportance.None; }
            catch (Java.Lang.Exception) { return false; }
        }
    }

    internal static void ClearFinished()
    {
        try { Manager.Cancel(FinishedId); }
        catch (Java.Lang.Exception) { }
    }

    internal static void ShowTest()
    {
        try
        {
            Manager.Notify(FinishedId, Builder(FinishedChannel, "Umwandlung fertig", NotificationImportance.Default, Open(null))
                .SetContentTitle("Test").SetContentText("Benachrichtigungen funktionieren.").SetAutoCancel(true).Build());
        }
        catch (Exception e) when (e is Java.Lang.Throwable or InvalidOperationException) { Problem = "Meldung: " + e.Message; }
    }

    private static PendingIntent Open(string? resultId)
    {
        var intent = new Intent(Ctx, typeof(MainActivity)).SetFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop | ActivityFlags.NewTask);
        if (resultId != null) intent.PutExtra(MainActivity.ResultExtra, resultId);
        // Eigene Nummer, sonst überschriebe die laufende Meldung das Ziel der fertigen
        return PendingIntent.GetActivity(Ctx, resultId == null ? 0 : 1, intent, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent)!;
    }

    private static Notification.Builder Builder(string channel, string title, NotificationImportance importance, PendingIntent open)
    {
#pragma warning disable CA1416, CA1422   // Kanäle ab Android 8, das ist die Mindestversion
        if (Manager.GetNotificationChannel(channel) == null) Manager.CreateNotificationChannel(new NotificationChannel(channel, title, importance));
        return new Notification.Builder(Ctx, channel).SetSmallIcon(Resource.Drawable.ic_notify).SetContentIntent(open);
#pragma warning restore CA1416, CA1422
    }

    private static Notification Running(string name, string text, DateTime startedUtc) =>
        Builder(RunningChannel, "Laufende Umwandlung", NotificationImportance.Low, Open(null))
            .SetContentTitle(name).SetContentText(text).SetOngoing(true).SetOnlyAlertOnce(true)
            .SetForegroundNow()
            .SetShowWhen(true).SetUsesChronometer(true).SetWhen(new DateTimeOffset(startedUtc, TimeSpan.Zero).ToUnixTimeMilliseconds())
            .Build();

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        var n = Running(intent?.GetStringExtra("name") ?? "VektorStudio", intent?.GetStringExtra("text") ?? "", new DateTime(intent?.GetLongExtra("start", DateTime.UtcNow.Ticks) ?? DateTime.UtcNow.Ticks, DateTimeKind.Utc));
        try
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(29)) StartForeground(RunningId, n, ForegroundService.TypeDataSync);
            else StartForeground(RunningId, n);
        }
        catch (Java.Lang.Exception e) { Problem = "Dienst: " + e.Message; _active = false; }
        // Inzwischen schon fertig oder abgebrochen
        if (!_active) { StopSelf(); return StartCommandResult.NotSticky; }
        try
        {
            _wake ??= ((PowerManager)GetSystemService(PowerService)!).NewWakeLock(WakeLockFlags.Partial, "VektorStudio:job")!;
            _wake.SetReferenceCounted(false);
            _wake.Acquire(3 * 60 * 60 * 1000L);
#pragma warning disable CA1422   // ab Android 14 veraltet, schadet aber nicht
            _wifi ??= ((WifiManager)GetSystemService(WifiService)!).CreateWifiLock(Android.Net.WifiMode.FullHighPerf, "VektorStudio:job")!;
#pragma warning restore CA1422
            _wifi.SetReferenceCounted(false);
            _wifi.Acquire();
        }
        catch (Java.Lang.Exception) { }   // ohne Sperren klappt es meistens auch
        return StartCommandResult.NotSticky;
    }

    public override void OnDestroy()
    {
        try { if (_wake?.IsHeld == true) _wake.Release(); if (_wifi?.IsHeld == true) _wifi.Release(); }
        catch (Java.Lang.Exception) { }
        _active = false;
        base.OnDestroy();
    }

    /// <summary>Android 15 begrenzt solche Dienste auf 6 Stunden am Tag: selbst enden, statt abgeschossen zu werden.</summary>
    public override void OnTimeout(int startId, ForegroundService fgsType) => StopSelf();
}

internal static class NotificationExtensions
{
    /// <summary>Android 12 und neuer zeigen die laufende Meldung sonst erst nach zehn Sekunden.</summary>
    public static Notification.Builder SetForegroundNow(this Notification.Builder b) =>
        OperatingSystem.IsAndroidVersionAtLeast(31) ? b.SetForegroundServiceBehavior((int)NotificationForegroundService.Immediate) : b;
}

internal sealed class JobNotifier : IJobNotifier
{
#pragma warning disable CA1416   // die Berechtigung gibt es ab Android 13, vorher wird nicht gefragt
    private bool _asked;
    private (string?, string?, bool) _shown;

    public void Running(string name, string text, DateTime startedUtc)
    {
        // Erst fragen, wenn es etwas zu melden gibt
        bool allowed = !OperatingSystem.IsAndroidVersionAtLeast(33) || Android.App.Application.Context.CheckSelfPermission(Android.Manifest.Permission.PostNotifications) == Permission.Granted;
        // Beim Start der App ist sie noch nicht zu sehen: dann später fragen, nicht als gefragt abhaken
        if (!allowed && !_asked && MainActivity.Visible is { } activity) { _asked = true; activity.RequestPermissions([Android.Manifest.Permission.PostNotifications], MainActivity.AskRunning); }
        // Kommt jede Sekunde; neu zeigen nur, wenn sich etwas ändert. Die Uhr läuft in der Benachrichtigung von selbst
        if (_shown == (name, text, allowed)) return;
        _shown = (name, text, allowed);
        JobService.Show(name, text, startedUtc);
    }

    public NotifierStatus Check()
    {
        bool free = Android.App.Application.Context.GetSystemService(Context.PowerService) is not PowerManager p || p.IsIgnoringBatteryOptimizations(Android.App.Application.Context.PackageName);
        return new(JobService.Enabled, free, JobService.Problem);
    }

    public void Test()
    {
        JobService.Problem = null;
        if (!JobService.Enabled && MainActivity.Visible is { } activity && OperatingSystem.IsAndroidVersionAtLeast(33) && activity.CheckSelfPermission(Android.Manifest.Permission.PostNotifications) != Permission.Granted)
        {
            activity.RequestPermissions([Android.Manifest.Permission.PostNotifications], MainActivity.AskTest);
            return;
        }
        JobService.ShowTest();
    }

    public void OpenSettings()
    {
        try
        {
            var intent = new Intent(Android.Provider.Settings.ActionApplicationDetailsSettings, Android.Net.Uri.FromParts("package", Android.App.Application.Context.PackageName, null));
            Android.App.Application.Context.StartActivity(intent.AddFlags(ActivityFlags.NewTask));
        }
        catch (Java.Lang.Exception e) { JobService.Problem = "Einstellungen: " + e.Message; }
    }

    public void Stopped() { _shown = default; JobService.End(); }

    public void Finished(string name, string text, string? resultId)
    {
        if (MainActivity.Visible == null) JobService.ShowFinished(name, text, resultId);
    }
}

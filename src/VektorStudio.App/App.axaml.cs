using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;

namespace VektorStudio.App;

public partial class App : Application
{
    /// <summary>Gezeigtes Design (true = dunkel), für Teile außerhalb von Avalonia wie die Android-Statusleiste.</summary>
    public static event Action<bool>? DarkChanged;
    public static bool IsDark { get; private set; }
    internal static void ReportTheme(bool dark) { IsDark = dark; DarkChanged?.Invoke(dark); }

    private static MainView? _view;
    private static bool _activated;
    private static string? _result;
    /// <summary>Benachrichtigungen des Systems; null = gibt es hier nicht.</summary>
    public static IJobNotifier? Notifier { get; set; }

    /// <summary>Erlaubnis oder Einstellungen können sich geändert haben.</summary>
    public static void NotifierChanged() => _view?.ShowNotifier();

    /// <summary>Ergebnis aus einer Benachrichtigung öffnen.</summary>
    public static void OpenResult(string id)
    {
        if (_view == null) _result = id; else _view.OpenResult(id);
    }
    private static (byte[] Data, string Name)? _shared;

    /// <summary>Bild aus einer anderen App („Teilen“). Kommt es vor der Oberfläche an, wartet es.</summary>
    public static void OpenShared(byte[] data, string name)
    {
        if (_view == null) { _shared = (data, name); return; }
        _ = _view.OpenAsync(new MemoryStream(data), name);
    }

    /// <summary>null = wie das Gerät, auch wenn es später umschaltet.</summary>
    internal static ThemeVariant ThemeOf(bool? dark) => dark switch { true => ThemeVariant.Dark, false => ThemeVariant.Light, _ => ThemeVariant.Default };

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var view = Create();
            desktop.MainWindow = new Window { Title = "VektorStudio", Width = 1200, Height = 760, MinWidth = 420, MinHeight = 560, Content = view };
            // Mitten im Update zu enden, ließe ein halb ersetztes Programm zurück
            desktop.MainWindow.Closing += (_, e) => e.Cancel = view.Installing;
            if (desktop.Args is [var file, ..] && File.Exists(file)) OpenShared(File.ReadAllBytes(file), Path.GetFileName(file));
            if (Updater.ForApp() is { } updater)
            {
                updater.CleanUp();
                view.UseUpdater(updater);
                view.RestartRequested += () => { updater.StartNew(); desktop.Shutdown(); };
                desktop.MainWindow.Opened += async (_, _) => { await Task.Delay(1500); await view.SearchUpdateAsync(false); };
            }
        }
        else if (ApplicationLifetime is IActivityApplicationLifetime activity)
            activity.MainViewFactory = Create;
        else if (ApplicationLifetime is ISingleViewApplicationLifetime single)
            single.MainView = Create();
        base.OnFrameworkInitializationCompleted();
    }

    private MainView Create()
    {
        var store = AppStore.ForApp();
        RequestedThemeVariant = ThemeOf(store.Settings.Dark);
        _view?.Stop();
        _view = new MainView(store);
        _view.Start();
        // Auf Android: Beim Zurückkehren sofort nachsehen, was inzwischen fertig wurde
        if (this.TryGetFeature<IActivatableLifetime>() is { } life && !_activated) { _activated = true; life.Activated += (_, _) => _view?.RetryJob(); }
        if (_result is { } id) { _result = null; _view.OpenResult(id); }
        if (_shared is { } s) { _shared = null; OpenShared(s.Data, s.Name); }
        return _view;
    }
}

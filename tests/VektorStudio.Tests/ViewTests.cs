using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using SkiaSharp;
using VektorStudio.App;
using VektorStudio.Core;

namespace VektorStudio.Tests;

public static class HeadlessApp
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<VektorStudio.App.App>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont();
}

/// <summary>Oberfläche ohne Bildschirm. VEKTORSTUDIO_BILDER = Ordner für Bildschirmfotos.</summary>
public sealed class ViewTests : IDisposable
{
    private static readonly HeadlessUnitTestSession Session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
    private readonly string _dir = Directory.CreateTempSubdirectory("vektorstudio-test").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    // Func<Task<T>> statt Func<Task>: sonst wartet Dispatch nicht auf das Ende und verschluckt Fehler
    internal static Task Run(Func<Task> test) => Session.Dispatch(async () => { await test(); return true; }, CancellationToken.None);

    internal static byte[] TestImage()
    {
        using var bmp = new SKBitmap(600, 400);
        using (var c = new SKCanvas(bmp))
        using (var paint = new SKPaint { IsAntialias = true })
        {
            c.Clear(new SKColor(120, 180, 230));
            paint.Color = new SKColor(60, 140, 60); c.DrawRect(0, 280, 600, 120, paint);
            paint.Color = new SKColor(200, 30, 40); c.DrawCircle(220, 240, 90, paint);
        }
        using var data = bmp.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    internal static void Shot(Window w, string name)
    {
        var frame = w.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (Environment.GetEnvironmentVariable("VEKTORSTUDIO_BILDER") is { Length: > 0 } dir) frame.Save(Path.Combine(dir, name + ".png"), new PngBitmapEncoderOptions());
    }

    private static async Task Until(Func<bool> done, string what, int tries = 500)
    {
        for (int i = 0; i < tries; i++) { if (done()) return; await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
        Assert.Fail("Kam nicht: " + what);
    }

    private static T Get<T>(MainView v, string name) where T : Control => v.FindControl<T>(name)!;
    private static void Click(MainView v, string name) => Get<Button>(v, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private (MainView, Window) Open(AppStore store, int w = 1200, int h = 760)
    {
        var main = new MainView(store) { PollInterval = TimeSpan.FromMilliseconds(20) };
        var win = new Window { Width = w, Height = h, Content = main };
        win.Show();
        main.Start();
        return (main, win);
    }

    [Fact]
    public Task Vom_Server_bis_zum_Verlauf() => Run(async () =>
    {
        using var f = new FakeComfy { HasNode = false };
        var store = new AppStore(_dir);
        var (main, win) = Open(store);
        Shot(win, "0-start");
        Click(main, "WelcomeServer");
        Get<TextBox>(main, "ServerInput").Text = f.Url[7..];
        Click(main, "ServerCheck");
        await Until(() => Get<StackPanel>(main, "SetupHelp").IsVisible, "Hinweis auf fehlende Node");
        Shot(win, "1-node-fehlt");
        f.HasNode = true;
        Click(main, "ServerCheck");
        await Until(() => Get<TextBlock>(main, "ServerText").Text!.Contains("kann losgehen"), "Verbindung");
        Click(main, "ServerClose");
        Assert.Equal(f.Url, new AppStore(_dir).Settings.Server);

        await main.OpenAsync(new MemoryStream(TestImage()), "ball.png");
        Shot(win, "2-bild");
        Click(main, "ConvertButton");
        await Until(() => store.Settings.Pending != null, "gemerkter Auftrag");
        Assert.True(main.IsRunning);
        f.Job = FakeComfy.State.Running;
        await f.SendPreviewAsync(FakeComfy.Svg);
        await Until(() => Get<CompareView>(main, "View").Svg != null, "Vorschau");
        Assert.Null(main.CurrentSvg);
        Shot(win, "3-vorschau");
        f.Job = FakeComfy.State.Done;
        await Until(() => !main.IsRunning, "Ergebnis");
        Assert.Contains("<circle", main.CurrentSvg);
        Assert.Null(store.Settings.Pending);
        Assert.Single(store.List());

        var view = Get<CompareView>(main, "View");
        Get<ListBox>(main, "ModeBox").SelectedIndex = 1;
        Shot(win, "4-vergleich");
        var center = view.TranslatePoint(new Point(view.Bounds.Width / 2, view.Bounds.Height / 2), win)!.Value;
        win.MouseDown(center, MouseButton.Left); win.MouseMove(center + new Vector(-150, 0)); win.MouseUp(center + new Vector(-150, 0), MouseButton.Left);
        Assert.InRange(view.Split, 0.2, 0.4);
        for (int i = 0; i < 5; i++) win.MouseWheel(center, new Vector(0, 1));
        Assert.True(view.Zoom > 2);
        Click(main, "FitButton");
        Assert.Equal(1, view.Zoom);

        Get<ListBox>(main, "DesignBox").SelectedIndex = 2;
        win.Width = 400; win.Height = 860;
        await Task.Delay(50); Dispatcher.UIThread.RunJobs();
        Shot(win, "5-handy-dunkel");
        win.Close();

        // Neustart: Verlauf ist da und lässt sich öffnen und löschen
        (main, win) = Open(new AppStore(_dir));
        Get<ListBox>(main, "History").SelectedIndex = 0;
        Assert.Contains("<circle", main.CurrentSvg);
        Click(main, "DeleteResult");
        Assert.True(Get<Border>(main, "AskPanel").IsVisible);
        Click(main, "AskYes");
        await Until(() => main.CurrentSvg == null, "Löschen");
        Assert.Empty(new AppStore(_dir).List());
        Get<ListBox>(main, "DesignBox").SelectedIndex = 0;
        win.Close();
    });

    [Fact]
    public Task Auftrag_übersteht_einen_Neustart_und_Abbrechen_räumt_auf() => Run(async () =>
    {
        using var f = new FakeComfy();
        var store = new AppStore(_dir);
        store.Settings.Server = f.Url;
        var (main, win) = Open(store);
        await main.OpenAsync(new MemoryStream(TestImage()), "ball.png");
        Click(main, "ConvertButton");
        await Until(() => store.Settings.Pending != null, "gemerkter Auftrag");
        main.Stop();
        await Until(() => !main.IsRunning, "Ende der Ansicht");
        Assert.DoesNotContain(f.Posts, p => p.StartsWith("queue"));
        win.Close();

        f.Job = FakeComfy.State.Done;
        (main, win) = Open(store = new AppStore(_dir));
        await Until(() => main.CurrentSvg != null, "Ergebnis nach Neustart");
        Assert.Equal("ball", store.List().Single().Name);

        f.Job = FakeComfy.State.Running;
        Click(main, "VariantButton");
        await Until(() => store.Settings.Pending != null, "zweiter Auftrag");
        Assert.True(f.Prompt!["prompt"]!["3"]!["inputs"]!["temperature"]!.GetValue<double>() >= 0.3);
        Click(main, "CancelButton");
        await Until(() => !main.IsRunning && f.Posts.Any(p => p.StartsWith("interrupt")), "Abbruch");
        Assert.Null(store.Settings.Pending);
        Assert.Single(store.List());

        f.Job = FakeComfy.State.Error;
        Click(main, "ConvertButton");
        await Until(() => Get<TextBlock>(main, "Status").Text!.Contains("keine brauchbare SVG"), "Fehlermeldung");
        Assert.False(main.IsRunning);
        win.Close();
    });

    [Fact]
    public Task Plotter_Fenster_mit_Lagen_und_Größe() => Run(async () =>
    {
        var store = new AppStore(_dir);
        string svg = Environment.GetEnvironmentVariable("VEKTORSTUDIO_PLOTSVG") is { Length: > 0 } file ? File.ReadAllText(file) : FakeComfy.Svg;
        store.Add("ball", SvgText.Clean(svg), TestImage());
        var (main, win) = Open(store);
        Get<ListBox>(main, "History").SelectedIndex = 0;
        Click(main, "PlotButton");
        Assert.True(Get<Grid>(main, "PlotPanel").IsVisible);
        Assert.False(Get<Button>(main, "PlotSave").IsEnabled);
        await Until(() => Get<Button>(main, "PlotSave").IsEnabled, "Schnittpfade", 3000);
        int layers = main.CurrentPlot!.Layers.Count;
        Assert.True(layers >= 2);
        var list = Get<StackPanel>(main, "PlotLayers");
        Assert.Equal(layers, list.Children.Count);
        Shot(win, "6-plotter");

        ((CheckBox)list.Children[0]).IsChecked = false;
        Assert.Contains($"{layers - 1} Lage", Get<TextBlock>(main, "PlotInfo").Text);
        Get<NumberSlider>(main, "PlotWidth").Value = 40;
        Assert.False(Get<Button>(main, "PlotSave").IsEnabled);   // alte Größe nicht speichern
        await Until(() => Get<Button>(main, "PlotSave").IsEnabled, "neue Größe", 3000);
        Assert.Equal(40, main.CurrentPlot.WidthMm);
        Assert.False(((CheckBox)list.Children[0]).IsChecked);    // Auswahl bleibt
        Assert.Equal(40, new AppStore(_dir).Settings.PlotWidth);
        Shot(win, "8-plotter-klein");
        foreach (CheckBox c in list.Children) c.IsChecked = false;
        Assert.False(Get<Button>(main, "PlotSave").IsEnabled);
        foreach (CheckBox c in list.Children) c.IsChecked = true;

        win.Width = 400; win.Height = 860;
        await Task.Delay(50); Dispatcher.UIThread.RunJobs();
        Shot(win, "7-plotter-handy");
        Click(main, "PlotClose");
        Assert.False(Get<Grid>(main, "PlotPanel").IsVisible);
        win.Close();
    });

    [Fact]
    public Task Zeichnung_direkt_nachzeichnen_ohne_Server() => Run(async () =>
    {
        var (main, win) = Open(new AppStore(_dir));
        Assert.False(Get<Button>(main, "TraceButton").IsEnabled);
        byte[] image = Environment.GetEnvironmentVariable("VEKTORSTUDIO_FOTO") is { Length: > 0 } file ? File.ReadAllBytes(file) : TestImage();
        await main.OpenAsync(new MemoryStream(image), "zeichnung.png");
        Click(main, "TraceButton");
        Assert.True(Get<StackPanel>(main, "LineSettings").IsVisible);
        Assert.False(Get<NumberSlider>(main, "PlotColors").IsVisible);
        await Until(() => Get<Button>(main, "PlotSave").IsEnabled, "Linien", 3000);
        Assert.Equal("#000000", Assert.Single(main.CurrentPlot!.Layers).Color);
        Get<ListBox>(main, "PlotMode").SelectedIndex = 1;
        Assert.NotNull(Get<CompareView>(main, "PlotView").Original);
        Shot(win, "9-nachzeichnen");
        Get<CheckBox>(main, "LineStrengthen").IsChecked = true;
        Assert.True(Get<NumberSlider>(main, "LineMin").IsVisible);
        await Until(() => Get<Button>(main, "PlotSave").IsEnabled, "verstärkte Linien", 3000);
        Assert.True(new AppStore(_dir).Settings.LineStrengthen);
        Shot(win, "10-verstaerkt");
        Get<NumberSlider>(main, "LineThicken").Value = 10;
        Assert.False(Get<Button>(main, "PlotSave").IsEnabled);
        await Until(() => Get<Button>(main, "PlotSave").IsEnabled, "breitere Linien", 3000);
        Assert.Equal(10, new AppStore(_dir).Settings.LineThicken);
        Click(main, "PlotClose");
        Assert.Null(main.CurrentSvg);
        win.Close();
    });

    [Fact]
    public Task Zurück_zur_laufenden_Umwandlung_nach_Blick_in_den_Verlauf() => Run(async () =>
    {
        using var f = new FakeComfy();
        var store = new AppStore(_dir);
        store.Settings.Server = f.Url;
        store.Add("alt", SvgText.Clean(FakeComfy.Svg), TestImage());
        var (main, win) = Open(store);
        var history = Get<ListBox>(main, "History");
        var view = Get<CompareView>(main, "View");
        await main.OpenAsync(new MemoryStream(TestImage()), "neu.png");
        Click(main, "ConvertButton");
        await Until(() => store.Settings.Pending != null, "Auftrag");
        f.Job = FakeComfy.State.Running;
        await f.SendPreviewAsync(FakeComfy.Svg);
        await Until(() => view.Svg != null, "Vorschau");
        Assert.Equal(2, history.ItemCount);
        Assert.True(((HistoryRow)history.SelectedItem!).IsJob);

        history.SelectedIndex = 1;   // altes Ergebnis ansehen
        Assert.False(main.ShowsJob);
        Assert.NotNull(main.CurrentSvg);
        Assert.True(Get<Button>(main, "ShowJobButton").IsVisible);
        Shot(win, "11-altes-bild-offen");
        history.SelectedIndex = 0;   // zurück über die Kachel
        Assert.True(main.ShowsJob);
        Assert.Null(main.CurrentSvg);
        Assert.NotNull(view.Svg);    // Vorschau ist sofort wieder da
        Assert.False(Get<Button>(main, "ShowJobButton").IsVisible);
        history.SelectedIndex = 1;
        Click(main, "ShowJobButton");   // zurück über den Knopf
        Assert.True(main.ShowsJob);
        Assert.Equal("neu", Get<TextBlock>(main, "TitleText").Text);

        history.SelectedIndex = 1;   // fertig werden, während das alte Bild offen ist
        f.Job = FakeComfy.State.Done;
        await Until(() => !main.HasJob, "Ergebnis");
        Assert.Equal("alt", Get<TextBlock>(main, "TitleText").Text);
        Assert.Equal("alt", ((HistoryRow)history.SelectedItem!).Entry!.Name);
        Assert.Equal(["neu", "alt"], history.Items.Cast<HistoryRow>().Select(r => r.Entry!.Name));
        win.Close();
    });

    [Fact]
    public Task Holt_das_Ergebnis_nach_wenn_der_Server_weg_war() => Run(async () =>
    {
        using var f = new FakeComfy();
        var store = new AppStore(_dir);
        store.Settings.Server = f.Url;
        store.Add("alt", SvgText.Clean(FakeComfy.Svg), TestImage());
        var main = new MainView(store) { PollInterval = TimeSpan.FromMilliseconds(20), OfflineLimit = TimeSpan.FromMilliseconds(100), RetryInterval = TimeSpan.FromHours(1) };
        var win = new Window { Width = 1200, Height = 760, Content = main };
        win.Show(); main.Start();
        await main.OpenAsync(new MemoryStream(TestImage()), "neu.png");
        Click(main, "ConvertButton");
        await Until(() => store.Settings.Pending != null, "Auftrag");
        f.Down = true;
        await Until(() => !main.IsRunning, "aufgegeben", 1500);
        Assert.True(main.HasJob);
        Assert.NotNull(store.Settings.Pending);
        Assert.Contains("wartet", Get<TextBlock>(main, "JobText").Text);
        main.RetryJob();   // Server noch weg: bleibt gemerkt
        await Until(() => !main.IsRunning, "zweiter Versuch", 1500);
        Assert.True(main.HasJob);

        Get<ListBox>(main, "History").SelectedIndex = 1;
        f.Down = false; f.Job = FakeComfy.State.Done;
        main.RetryJob();   // wie beim Zurückkehren in die App
        await Until(() => !main.HasJob, "nachgeholt");
        Assert.Equal("alt", Get<TextBlock>(main, "TitleText").Text);   // stört nicht beim Ansehen
        Assert.Equal(2, store.List().Count);
        Assert.Null(store.Settings.Pending);
        win.Close();
    });

    private sealed class FakeNotifier : IJobNotifier
    {
        public readonly List<string> Log = [];
        private string? _text;
        public bool Active;
        public void Running(string name, string text, DateTime startedUtc) { Active = true; if (_text != text) Log.Add($"läuft {name}: {_text = text}"); }
        public void Stopped() { Active = false; _text = null; }
        public NotifierStatus Status = new(false, false, null);
        public NotifierStatus Check() => Status;
        public void Test() => Log.Add("Test");
        public void OpenSettings() => Log.Add("Einstellungen");
        public void Finished(string name, string text, string? resultId) => Log.Add(resultId == null ? $"Fehler {name}: {text}" : $"fertig {name} {resultId}");
    }

    [Fact]
    public Task Benachrichtigt_über_Lauf_Ergebnis_und_Fehler() => Run(async () =>
    {
        using var f = new FakeComfy();
        var store = new AppStore(_dir);
        store.Settings.Server = f.Url;
        var note = new FakeNotifier();
        VektorStudio.App.App.Notifier = note;
        try
        {
            var main = new MainView(store) { PollInterval = TimeSpan.FromMilliseconds(20), OfflineLimit = TimeSpan.FromMilliseconds(100), RetryInterval = TimeSpan.FromHours(1) };
            var win = new Window { Width = 1200, Height = 760, Content = main };
            win.Show(); main.Start();
            Click(main, "MenuNotifier");
            Assert.Contains("✗ Android zeigt", Get<TextBlock>(main, "NotifierText").Text);
            Shot(win, "13-benachrichtigungen");
            note.Status = new(true, true, "Dienst: kaputt");
            Click(main, "NotifierTest");
            Assert.Equal("Test", note.Log[^1]);
            Assert.StartsWith("✓", Get<TextBlock>(main, "NotifierText").Text);
            Assert.Contains("Dienst: kaputt", Get<TextBlock>(main, "NotifierText").Text);
            Click(main, "NotifierClose");
            note.Status = new(false, true, null);
            main.HintDelay = TimeSpan.FromMilliseconds(50);
            await main.OpenAsync(new MemoryStream(TestImage()), "ball.png");
            Click(main, "ConvertButton");
            await Until(() => note.Log.Any(l => l.Contains("Wartet auf 2")), "Meldung zur Warteschlange");
            Assert.True(note.Active);
            await Until(() => Get<TextBlock>(main, "Status").Text?.Contains("Benachrichtigungen sind aus") == true, "Hinweis");
            f.Job = FakeComfy.State.Done;
            await Until(() => !main.HasJob, "Ergebnis");
            Assert.False(note.Active);
            string id = store.List().Single().Id;
            Assert.Equal("fertig ball " + id, note.Log[^1]);

            // Antippen öffnet genau dieses Ergebnis, auch aus dem Plotter-Fenster heraus
            await main.OpenAsync(new MemoryStream(TestImage()), "anderes.png");
            Click(main, "TraceButton");
            main.OpenResult(id);
            Assert.Equal("ball", Get<TextBlock>(main, "TitleText").Text);
            Assert.False(Get<Grid>(main, "PlotPanel").IsVisible);
            main.OpenResult("gibt-es-nicht");
            Assert.NotNull(main.CurrentSvg);

            f.Job = FakeComfy.State.Error;
            Click(main, "VariantButton");
            await Until(() => note.Log[^1].StartsWith("Fehler ball"), "Fehlermeldung");
            Assert.False(note.Active);

            // Server lange weg: Der Dienst endet, der Auftrag bleibt
            f.Job = FakeComfy.State.Running;
            Click(main, "ConvertButton");
            await Until(() => store.Settings.Pending != null, "Auftrag");
            f.Down = true;
            await Until(() => !main.IsRunning, "aufgegeben", 1500);
            Assert.True(note.Active);
            main.KeepAlive = TimeSpan.Zero;
            main.RetryJob();
            await Until(() => !note.Active && !main.IsRunning, "Dienst beendet", 1500);
            Assert.True(main.HasJob);
            Click(main, "CancelButton");
            Assert.False(main.HasJob);
            win.Close();
        }
        finally { VektorStudio.App.App.Notifier = null; }
    });

    [Fact]
    public Task Größe_der_Bedienung() => Run(async () =>
    {
        var store = new AppStore(_dir);
        store.Add("ball", SvgText.Clean(FakeComfy.Svg), TestImage());
        var (main, win) = Open(store);
        Get<ListBox>(main, "History").SelectedIndex = 0;
        Rect Seen(string name) { var c = Get<Control>(main, name); var a = c.TranslatePoint(default, win)!.Value; var b = c.TranslatePoint(new Point(c.Bounds.Width, c.Bounds.Height), win)!.Value; return new(a, b); }
        foreach (var (w, h) in new[] { (1280, 800), (800, 1280), (411, 890) })
            foreach (int scale in new[] { 60, 100, 130 })
            {
                win.Width = w; win.Height = h;
                Get<NumberSlider>(main, "ScaleInput").Value = scale;
                // Die Anordnung folgt erst nach dem laufenden Layoutdurchgang
                await Until(() => Get<Button>(main, "FitButton").IsVisible == (w * 100.0 / scale >= 350), "Anordnung");
                for (int i = 0; i < 3; i++) { await Task.Delay(15); Dispatcher.UIThread.RunJobs(); }
                Assert.Equal(48 * scale / 100.0, Seen("MenuButton").Width, 0.6);
                foreach (string name in new[] { "MenuButton", "ModeBox", "FitButton", "OpenButton", "View", "History" })
                {
                    if (!Get<Control>(main, name).IsVisible) { Assert.Equal("FitButton", name); continue; }
                    var a = Seen(name);
                    Assert.True(a.X >= -1 && a.Right <= w + 1.5 && a.Bottom <= h + 1.5 && a.Width > 0, $"{w} × {h}, {scale} %, {name}: {a}");
                }
                Assert.True(Seen("MenuButton").Right <= Seen("ModeBox").X && Seen("View").Height > 120, $"{w} × {h}, {scale} %: {Seen("ModeBox")} {Seen("View")}");
                Shot(win, $"12-größe-{scale}-{w}x{h}");
            }
        // Beim Schließen des Menüs wird die Größe gemerkt
        var menu = Get<Button>(main, "MenuButton");
        menu.Flyout!.ShowAt(menu); Dispatcher.UIThread.RunJobs();
        Get<NumberSlider>(main, "ScaleInput").Value = 80;
        menu.Flyout.Hide(); Dispatcher.UIThread.RunJobs();
        Assert.Equal(80, new AppStore(_dir).Settings.Scale);
        Assert.Equal(80, new MainView(new AppStore(_dir)).FindControl<NumberSlider>("ScaleInput")!.Value);
        win.Close();
    });

    [Fact]
    public Task Kaputtes_Bild_und_PNG() => Run(async () =>
    {
        var main = new MainView();
        var win = new Window { Width = 800, Height = 600, Content = main };
        win.Show();
        await main.OpenAsync(new MemoryStream([1, 2, 3]), "x.png");
        Assert.Contains("nicht lesen", Get<TextBlock>(main, "Status").Text);
        win.Close();
        using var png = SKBitmap.Decode(SvgImage.Load(SvgText.Clean(FakeComfy.Svg))!.ToPng(1200));
        Assert.Equal((1200, 800), (png.Width, png.Height));
        Assert.Equal(new SKColor(0xc8, 0x1e, 0x28), png.GetPixel(440, 468));
    });
}

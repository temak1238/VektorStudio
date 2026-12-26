using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using VektorStudio.Core;

namespace VektorStudio.App;

/// <summary>Kachel im Verlauf.</summary>
public sealed record HistoryRow(ResultEntry Entry, Bitmap? Thumb)
{
    public string Label => $"{Entry.Name}\n{Entry.Created.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture)}";
}

public partial class MainView : UserControl
{
    private static readonly CultureInfo De = CultureInfo.GetCultureInfo("de-DE");
    // Vorgaben des Modells: 0 bis 0,3 für Grafiken, 0,5 bis 0,8 für Fotos
    private static readonly (double Temperature, string Hint)[] Motifs =
    [
        (0, "Logos, Diagramme, technische Zeichnungen. Dasselbe Bild ergibt immer dasselbe Ergebnis."),
        (0.3, "Illustrationen, Comics, Skizzen."),
        (0.6, "Fotos und gemalte Szenen. Wird vereinfacht und kann je nach Grafikkarte über 20 Minuten dauern."),
    ];
    private static readonly (int Tokens, string Hint)[] Lengths =
    [
        (8000, "Bricht früh ab, für einfache Bilder. Reicht es nicht, fehlt ein Teil des Bildes."),
        (16000, "Für die meisten Bilder genug."),
        (30000, "Auch für detailreiche Bilder. Einfache Bilder sind genauso schnell fertig wie bei „Kurz“."),
    ];

    private readonly AppStore? _store;
    private readonly DispatcherTimer _statusDelay = new();
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly List<HistoryRow> _rows = [];
    private SourceImage? _source;
    private ResultEntry? _entry;
    private string? _svg;
    private bool _syncing;

    private CancellationTokenSource? _running;
    private ServerJob? _job;
    private bool _userCancel;
    private DateTime _started;
    private JobProgress? _progress;
    private SourceImage? _jobSource;
    private int _previewBusy;
    private TaskCompletionSource<bool>? _asking;

    public bool IsRunning => _running != null;
    public string? CurrentSvg => _svg;
    /// <summary>Für Tests: Abstand der Statusabfragen.</summary>
    internal TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

    public MainView() : this(null) { }

    /// <param name="store">Einstellungen und Verlauf; null = nichts merken.</param>
    public MainView(AppStore? store)
    {
        _store = store;
        InitializeComponent();
        var s = store?.Settings ?? new Settings();
        MotifBox.SelectedIndex = Math.Clamp(s.Motif, 0, 2);
        LengthBox.SelectedIndex = Math.Clamp(s.Length, 0, 2);
        DesignBox.SelectedIndex = s.Dark switch { false => 1, true => 2, _ => 0 };
        ShowHints();
        MotifBox.SelectionChanged += (_, _) => { Remember(x => x.Motif = MotifBox.SelectedIndex); ShowHints(); };
        LengthBox.SelectionChanged += (_, _) => { Remember(x => x.Length = LengthBox.SelectedIndex); ShowHints(); };
        DesignBox.SelectionChanged += (_, _) =>
        {
            bool? dark = DesignBox.SelectedIndex switch { 1 => false, 2 => true, _ => null };
            Remember(x => x.Dark = dark);
            if (Application.Current is { } app) app.RequestedThemeVariant = App.ThemeOf(dark);
        };
        ActualThemeVariantChanged += (_, _) => ShowTheme();

        _statusDelay.Tick += (_, _) => { _statusDelay.Stop(); StatusPill.IsVisible = false; };
        _clock.Tick += (_, _) => ShowJob();
        foreach (var b in new[] { OpenButton, WelcomeOpen, MenuOpen }) b.Click += async (_, _) => { MenuButton.Flyout?.Hide(); await PickAsync(); };
        foreach (var b in new[] { WelcomeServer, MenuServer }) b.Click += (_, _) => { MenuButton.Flyout?.Hide(); ShowServer(); };
        ConvertButton.Click += async (_, _) => await ConvertAsync(false);
        VariantButton.Click += async (_, _) => await ConvertAsync(true);
        CancelButton.Click += (_, _) => Cancel();
        SaveSvg.Click += async (_, _) => await SaveAsync(false);
        SavePng.Click += async (_, _) => await SaveAsync(true);
        DeleteResult.Click += async (_, _) => { MenuButton.Flyout?.Hide(); await DeleteAsync(); };
        ModeBox.SelectionChanged += (_, _) => View.Mode = (ViewMode)Math.Max(0, ModeBox.SelectedIndex);
        FitButton.Click += (_, _) => View.Fit();
        History.SelectionChanged += (_, _) => { if (!_syncing && History.SelectedItem is HistoryRow r) OpenEntry(r.Entry); };
        ServerCheck.Click += async (_, _) => await CheckServerAsync();
        ServerInput.KeyDown += async (_, e) => { if (e.Key == Key.Enter) await CheckServerAsync(); };
        ServerClose.Click += (_, _) => ServerPanel.IsVisible = false;
        NodeLink.Click += async (_, _) => await LinkAsync("https://github.com/jtydhr88/ComfyUI-UnlimitedSVG");
        ModelLink.Click += async (_, _) => await LinkAsync("https://huggingface.co/jtydhr88/Unlimited-SVG-ComfyUI/blob/main/unlimited_svg.safetensors");
        AskYes.Click += (_, _) => _asking?.TrySetResult(true);
        AskNo.Click += (_, _) => _asking?.TrySetResult(false);
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DropEvent, OnDrop);
        InitUpdate();
        InitPlot(s);
        ShowState();
    }

    /// <summary>Verlauf laden und einen noch laufenden Auftrag weiterverfolgen.</summary>
    public void Start()
    {
        if (_store == null) return;
        foreach (var e in _store.List()) _rows.Add(Row(e));
        ShowHistory();
        if (_store.Settings.Pending is { } p) _ = ResumeAsync(p);
    }

    /// <summary>Diese Ansicht wird ersetzt; der Auftrag bleibt gemerkt und läuft auf dem Server weiter.</summary>
    public void Stop() => _running?.Cancel();

    private void Remember(Action<Settings> change)
    {
        if (_store == null) return;
        change(_store.Settings);
        _store.SaveSettings();
    }

    // ------------------------------------------------------------------ Bild öffnen

    private async Task PickAsync()
    {
        if (TopLevel.GetTopLevel(this) is not { } top) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Bild öffnen", FileTypeFilter = [FilePickerFileTypes.ImageAll] });
        if (files.Count > 0) await OpenFileAsync(files[0]);
    }

    private async Task OpenFileAsync(IStorageFile file)
    {
        try
        {
            await using var stream = await file.OpenReadAsync();
            await OpenAsync(stream, file.Name);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Say("Das Bild lässt sich nicht öffnen: " + e.Message, 10); }
    }

    public async Task OpenAsync(Stream stream, string fileName)
    {
        try
        {
            var image = await Task.Run(async () =>
            {
                using var mem = new MemoryStream();
                await stream.CopyToAsync(mem);
                mem.Position = 0;
                return SourceImage.Load(mem, Path.GetFileNameWithoutExtension(fileName));
            });
            _source = image; _entry = null; _svg = null;
            Select(null);
            View.Original = image.Image; View.Svg = null;
            View.Fit();
            ShowState();
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { Say(e.Message, 10); }
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.TryGetFiles()?.OfType<IStorageFile>().FirstOrDefault() is { } file) await OpenFileAsync(file);
    }

    protected override async void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || ServerPanel.IsVisible) return;
        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.O) { e.Handled = true; await PickAsync(); }
        else if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.V) { e.Handled = true; await PasteAsync(); }
        else if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.S && _svg != null) { e.Handled = true; await SaveAsync(false); }
    }

    private async Task PasteAsync()
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } board) return;
        try
        {
            if ((await board.TryGetFilesAsync())?.OfType<IStorageFile>().FirstOrDefault() is { } file) { await OpenFileAsync(file); return; }
            if (await board.TryGetBitmapAsync() is not { } bitmap) { Say("In der Zwischenablage ist kein Bild."); return; }
            using var mem = new MemoryStream();
            using (bitmap) bitmap.Save(mem, new PngBitmapEncoderOptions());
            mem.Position = 0;
            await OpenAsync(mem, "Zwischenablage.png");
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or System.Runtime.InteropServices.COMException) { Say("Das Bild ließ sich nicht einfügen: " + e.Message, 10); }
    }

    // ------------------------------------------------------------------ Umwandeln

    private async Task ConvertAsync(bool variant)
    {
        if (_source is not { } source || IsRunning) return;
        if (ComfyClient.Normalize(_store?.Settings.Server ?? ServerInput.Text) is not { } server) { ShowServer(); return; }
        double temperature = Motifs[Math.Max(0, MotifBox.SelectedIndex)].Temperature;
        // Ohne Zufall käme bei „Neue Variante“ dasselbe heraus
        if (variant) temperature = Math.Max(0.3, temperature);
        var options = new ConvertOptions(temperature, Lengths[Math.Max(0, LengthBox.SelectedIndex)].Tokens, temperature > 0 ? Random.Shared.NextInt64(1, int.MaxValue) : 0);
        await RunAsync(server, source, DateTime.UtcNow, (client, progress, ct) => client.ConvertAsync(source.Png, options, job =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                _job = job;
                _store?.SetPending(new(server, job, source.Name, _started), source.Png);
            });
        }, progress, ct));
    }

    private async Task ResumeAsync(PendingJob p)
    {
        SourceImage? source = null;
        try { if (_store?.PendingImage() is { } png) source = SourceImage.Load(new MemoryStream(png), p.Name); }
        catch (InvalidDataException) { }
        if (source == null) { _store?.SetPending(null, null); return; }
        _source = source;
        View.Original = source.Image;
        _job = p.Job;
        await RunAsync(p.Server, source, p.Started, (client, progress, ct) => client.ResumeAsync(p.Job, progress, ct));
    }

    private async Task RunAsync(string server, SourceImage source, DateTime started, Func<ComfyClient, IProgress<JobProgress>, CancellationToken, Task<string>> work)
    {
        using var client = new ComfyClient(server) { PollInterval = PollInterval };
        using var cancel = _running = new CancellationTokenSource();
        _started = started; _progress = null; _jobSource = source; _userCancel = false;
        View.Svg = null; _svg = null; _entry = null;
        Select(null);
        _clock.Start();
        ShowState();
        string? error = null;
        bool keep = false;   // Auftrag läuft auf dem Server weiter
        try
        {
            // Hier anlegen, nicht im Task: Progress meldet auf dem Thread, auf dem es entsteht
            var progress = new Progress<JobProgress>(OnProgress);
            string svg = await Task.Run(() => work(client, progress, cancel.Token));
            Finished(source, svg);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            keep = !_userCancel;
            // Erst hier: Beim Abbrechen während des Einreihens steht die Nummer des Auftrags vorher noch nicht fest
            if (_userCancel && _job is { } job) _ = CancelOnServerAsync(server, job);
        }
        catch (JobFailedException e) { error = e.Message; }
        catch (HttpRequestException e) when (_job != null) { error = e.Message + " Der Auftrag bleibt gemerkt, beim nächsten Start geht es weiter."; keep = true; }
        catch (HttpRequestException) { error = "Der Server ist nicht erreichbar. Läuft SwarmUI, und stimmt die Adresse?"; }
        catch (Exception e) { error = e.Message; }
        finally
        {
            _clock.Stop();
            _running = null; _job = null; _progress = null; _jobSource = null;
        }
        if (!keep) _store?.SetPending(null, null);
        // Eine unfertige Vorschau nicht stehen lassen, sie sähe aus wie ein Ergebnis
        if (_svg == null && _entry == null) View.Svg = null;
        ShowState();
        if (error != null) Say(error, 15);
    }

    private void OnProgress(JobProgress p)
    {
        if (!IsRunning) return;
        // Statusabfragen tragen keine Vorschau
        _progress = p;
        ShowJob();
        if (p.Preview is not { } text || Interlocked.Exchange(ref _previewBusy, 1) == 1) return;
        var source = _jobSource;
        _ = Task.Run(() =>
        {
            SvgImage? image = null;
            try { image = SvgImage.Load(SvgText.Clean(text)); }
            catch (InvalidDataException) { }
            Dispatcher.UIThread.Post(() =>
            {
                _previewBusy = 0;
                if (image != null && IsRunning && ReferenceEquals(_source, source) && _entry == null) View.Svg = image;
            });
        });
    }

    private void Finished(SourceImage source, string svg)
    {
        if (_store != null)
        {
            try
            {
                var entry = _store.Add(source.Name, svg, source.Png);
                _rows.Insert(0, Row(entry));
                ShowHistory();
                // Inzwischen ein anderes Bild offen? Dann dort nicht stören
                if (!ReferenceEquals(_source, source) || _entry != null) { Say($"„{source.Name}“ ist fertig und steht im Verlauf."); return; }
                _entry = entry;
                Select(entry);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Say("Das Ergebnis ließ sich nicht im Verlauf ablegen. Bitte gleich speichern: " + e.Message, 20); }
        }
        ShowSvg(svg);
    }

    private void ShowSvg(string svg)
    {
        _svg = svg;
        View.Svg = SvgImage.Load(svg);
        if (View.Svg == null) Say("Die SVG lässt sich hier nicht anzeigen, aber speichern.", 10);
        ShowState();
    }

    private void Cancel()
    {
        _userCancel = true;
        _running?.Cancel();
    }

    private async Task CancelOnServerAsync(string server, ServerJob job)
    {
        try { using var client = new ComfyClient(server); await client.CancelAsync(job); Say("Abgebrochen."); }
        catch (Exception) { Say("Der Server ließ sich nicht erreichen, dort läuft der Auftrag eventuell noch zu Ende.", 10); }
    }
    // ------------------------------------------------------------------ Speichern und Verlauf

    private async Task SaveAsync(bool png)
    {
        if (_svg is not { } svg) return;
        string name = _entry?.Name ?? _source?.Name ?? "Bild";
        var file = png
            ? await SaveFileAsync("PNG-Bild", name, "png", () => (SvgImage.Load(svg) ?? throw new InvalidDataException("Die SVG lässt sich nicht zeichnen.")).ToPng(2048))
            : await SaveFileAsync("SVG-Grafik", name, "svg", () => new System.Text.UTF8Encoding(false).GetBytes(svg));
        if (file != null) Say($"Gespeichert: {file}");
    }

    /// <returns>Name der Datei; null = abgebrochen oder fehlgeschlagen (dann schon gemeldet).</returns>
    private async Task<string?> SaveFileAsync(string kind, string name, string ext, Func<byte[]> content)
    {
        if (TopLevel.GetTopLevel(this) is not { } top) return null;
        var type = new FilePickerFileType(kind) { Patterns = ["*." + ext], MimeTypes = [ext == "png" ? "image/png" : "image/svg+xml"] };
        name = string.Concat(name.Split(Path.GetInvalidFileNameChars()));
        try
        {
            // Name ohne Endung, Avalonia hängt sie selbst an
            var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = kind + " speichern", SuggestedFileName = name, DefaultExtension = ext, FileTypeChoices = [type] });
            if (file == null) return null;
            byte[] data = await Task.Run(content);
            await using (var stream = await file.OpenWriteAsync())
            {
                if (stream.CanSeek) stream.SetLength(0);
                await stream.WriteAsync(data);
            }
            return file.Name;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { Say("Speichern fehlgeschlagen: " + e.Message, 10); return null; }
    }

    private HistoryRow Row(ResultEntry e)
    {
        try { using var s = _store!.Source(e); return new(e, Bitmap.DecodeToWidth(s, 160)); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException) { return new(e, null); }
    }

    private void OpenEntry(ResultEntry entry)
    {
        try
        {
            string svg = _store!.Svg(entry);
            using (var s = _store.Source(entry)) _source = SourceImage.Load(s, entry.Name);
            _entry = entry;
            View.Original = _source.Image;
            View.Fit();
            ShowSvg(svg);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { Say("Das Ergebnis lässt sich nicht öffnen: " + e.Message, 10); }
    }

    private async Task DeleteAsync()
    {
        if (_entry is not { } entry || !await AskAsync($"„{entry.Name}“ aus dem Verlauf löschen? Gespeicherte Dateien bleiben.", "Löschen")) return;
        try { _store!.Delete(entry); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Say("Löschen fehlgeschlagen: " + e.Message, 10); return; }
        _rows.RemoveAll(r => r.Entry == entry);
        _entry = null; _svg = null; _source = null;
        View.Original = null; View.Svg = null;
        ShowHistory();
        ShowState();
    }

    private void ShowHistory()
    {
        _syncing = true;
        try { History.ItemsSource = _rows.ToArray(); History.SelectedItem = _rows.FirstOrDefault(r => r.Entry == _entry); }
        finally { _syncing = false; }
        HistoryPanel.IsVisible = _rows.Count > 0;
    }

    private void Select(ResultEntry? entry)
    {
        _syncing = true;
        try { History.SelectedItem = _rows.FirstOrDefault(r => r.Entry == entry); }
        finally { _syncing = false; }
    }

    private async Task<bool> AskAsync(string text, string yes)
    {
        AskText.Text = text; AskYes.Content = yes;
        AskPanel.IsVisible = true;
        _asking = new();
        try { return await _asking.Task; }
        finally { AskPanel.IsVisible = false; }
    }

    // ------------------------------------------------------------------ Server

    private void ShowServer()
    {
        ServerInput.Text = _store?.Settings.Server is { Length: > 0 } s ? s : ServerInput.Text;
        ServerText.IsVisible = SetupHelp.IsVisible = false;
        ServerPanel.IsVisible = true;
        ServerInput.Focus();
    }

    private async Task CheckServerAsync()
    {
        if (!ServerCheck.IsEnabled) return;
        SetupHelp.IsVisible = false;
        ServerText.IsVisible = true;
        if (ComfyClient.Normalize(ServerInput.Text) is not { } server) { ServerText.Text = "Das ist keine gültige Adresse."; return; }
        ServerCheck.IsEnabled = false;
        ServerText.Text = "Verbinde …";
        try
        {
            using var client = new ComfyClient(server);
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var state = await Task.Run(() => client.CheckAsync(limit.Token));
            // Auch ohne Node merken: Die Adresse stimmt ja
            Remember(x => x.Server = server);
            ServerInput.Text = server;
            SetupHelp.IsVisible = !state.Ready;
            ServerText.Text = state switch
            {
                { Ready: true } => $"Verbunden (ComfyUI {state.ComfyVersion}). Node und Modell sind da, es kann losgehen.",
                { HasNode: false } => $"Verbunden (ComfyUI {state.ComfyVersion}), aber die Node „ComfyUI-UnlimitedSVG“ fehlt. Sie gehört in den Ordner custom_nodes von ComfyUI, das Modell nach text_encoders. Danach das Backend neu starten.",
                _ => $"Verbunden (ComfyUI {state.ComfyVersion}), die Node ist da, aber das Modell „unlimited_svg.safetensors“ fehlt im Ordner text_encoders.",
            };
            ShowState();
        }
        catch (InvalidOperationException e) { ServerText.Text = e.Message; }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { ServerText.Text = "Der Server ist nicht erreichbar. Läuft SwarmUI, und ist das Gerät im selben Netz?"; }
        finally { ServerCheck.IsEnabled = true; }
    }

    private async Task LinkAsync(string url)
    {
        if (TopLevel.GetTopLevel(this) is { } top) await top.Launcher.LaunchUriAsync(new Uri(url));
    }

    // ------------------------------------------------------------------ Anzeige

    private void ShowHints()
    {
        MotifHint.Text = Motifs[Math.Max(0, MotifBox.SelectedIndex)].Hint;
        LengthHint.Text = Lengths[Math.Max(0, LengthBox.SelectedIndex)].Hint;
    }

    private void ShowState()
    {
        bool open = _source != null;
        Welcome.IsVisible = !open;
        View.IsVisible = FitButton.IsVisible = ModeBox.IsVisible = open;
        TitleText.Text = _source?.Name ?? "VektorStudio";
        bool server = _store?.Settings.Server is { Length: > 0 };
        WelcomeServer.IsVisible = !server;
        WelcomeHint.Text = server ? "Umgewandelt wird auf deinem SwarmUI-Server." : "Umgewandelt wird auf deinem SwarmUI-Server. Richte ihn zuerst ein.";
        ConvertButton.IsEnabled = open && !IsRunning;
        JobPanel.IsVisible = IsRunning;
        ConvertButton.IsVisible = !IsRunning;
        VariantButton.IsEnabled = !IsRunning;
        TraceButton.IsEnabled = open;
        ResultPanel.IsVisible = _svg != null;
        DeleteResult.IsEnabled = _entry != null;
        if (_svg != null)
        {
            var info = SvgText.Describe(_svg);
            string texts = info.Texts > 0 ? $" (Texte: {info.Texts.ToString("N0", De)})" : "";
            ResultText.Text = $"{info.Width:0} × {info.Height:0} Punkte, {info.Shapes.ToString("N0", De)} Elemente{texts}, {(_svg.Length / 1024.0).ToString("N0", De)} KB";
        }
        ShowJob();
    }

    private void ShowJob()
    {
        if (!IsRunning) return;
        JobText.Text = _progress switch
        {
            { Phase: JobPhase.Upload } => "Bild wird hochgeladen …",
            { Phase: JobPhase.Queued, Ahead: 0 } => "Gleich geht es los …",
            { Phase: JobPhase.Queued, Ahead: 1 } => "Wartet auf einen anderen Auftrag …",
            { Phase: JobPhase.Queued } q => $"Wartet auf {q.Ahead} andere Aufträge …",
            { Phase: JobPhase.Running } => View.Svg == null ? "Modell wird geladen …" : "Die SVG wird geschrieben …",
            { Phase: JobPhase.Offline } => "Verbindung unterbrochen, neuer Versuch …",
            _ => "Verbinde …",
        };
        var time = DateTime.UtcNow - _started;
        JobDetail.Text = $"{(int)time.TotalMinutes}:{time.Seconds:00} Minuten. Die App darf geschlossen werden, der Server rechnet weiter.";
    }

    private void Arrange()
    {
        bool portrait = Bounds.Width > 0 && Bounds.Width < Bounds.Height;
        // Einzeln ändern: Eine neue Liste misst Avalonia nicht neu
        Body.ColumnDefinitions[0].Width = portrait ? new GridLength(1, GridUnitType.Star) : new GridLength(300);
        Body.ColumnDefinitions[1].Width = portrait ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        Body.RowDefinitions[1].Height = portrait ? new GridLength(Math.Min(400, Bounds.Height * 0.44)) : new GridLength(0);
        Grid.SetColumn(Main, portrait ? 0 : 1);
        Grid.SetRow(Side, portrait ? 1 : 0);
        PlotMode.Width = Bounds.Width < 480 ? 220 : 250;
        ModeBox.Width = Bounds.Width < 480 ? 216 : 264;
        PlotBody.ColumnDefinitions[0].Width = Body.ColumnDefinitions[0].Width;
        PlotBody.ColumnDefinitions[1].Width = Body.ColumnDefinitions[1].Width;
        PlotBody.RowDefinitions[1].Height = Body.RowDefinitions[1].Height;
        Grid.SetColumn(PlotMain, portrait ? 0 : 1);
        Grid.SetRow(PlotSide, portrait ? 1 : 0);
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        // Erst nach diesem Layoutdurchgang: Änderungen mittendrin übergeht Avalonia
        Dispatcher.UIThread.Post(Arrange, DispatcherPriority.Loaded);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // Zurück-Taste auf Android
        if (TopLevel.GetTopLevel(this) is { } top) { top.BackRequested -= OnBack; top.BackRequested += OnBack; }
        ShowTheme();
    }

    private void ShowTheme()
    {
        if (TopLevel.GetTopLevel(this) is not { } top) return;
        App.ReportTheme(ActualThemeVariant == ThemeVariant.Dark);
        // Auf Android liegt dieser Grund unter der Statusleiste
        if (this.TryFindResource("Panel", ActualThemeVariant, out var brush) && brush is Avalonia.Media.IBrush b) top.Background = b;
    }

    /// <summary>Hinweis über dem Bild, verschwindet von selbst.</summary>
    private void Say(string text, int seconds = 5)
    {
        Status.Text = text;
        StatusPill.IsVisible = true;
        _statusDelay.Stop();
        _statusDelay.Interval = TimeSpan.FromSeconds(seconds);
        _statusDelay.Start();
    }
}

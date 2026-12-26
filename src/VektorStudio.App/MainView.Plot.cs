using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using SkiaSharp;
using VektorStudio.Core.Plot;

namespace VektorStudio.App;

/// <summary>Export für den Plotter: Vorschau, Größe und Auswahl der Lagen.</summary>
public partial class MainView
{
    private readonly DispatcherTimer _plotDelay = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private CancellationTokenSource? _plotting;
    private string? _plotSvg;
    /// <summary>Ausgangsbild zum Vergleichen.</summary>
    private SourceImage? _plotSource;
    /// <summary>Zeichnung direkt nachzeichnen statt die SVG zu zerlegen.</summary>
    private bool _tracing;
    private string _plotName = "Bild";
    private PlotResult? _plot;
    /// <summary>Abgewählte Lagen nach Farbe, damit die Wahl eine Größenänderung übersteht.</summary>
    private readonly HashSet<string> _plotOff = [];

    /// <summary>Fertige Schnittpfade; null = noch nicht berechnet.</summary>
    public PlotResult? CurrentPlot => _plot;

    private void InitPlot(Settings s)
    {
        PlotWidth.Value = s.PlotWidth; PlotColors.Value = s.PlotColors; PlotDetail.Value = s.PlotDetail;
        PlotBackground.IsChecked = s.PlotBackground; PlotUnderlap.IsChecked = s.PlotUnderlap;
        LineInk.Value = s.LineInk; LineThicken.Value = s.LineThicken; LineSmooth.Value = s.LineSmooth; LineMin.Value = s.LineMin; LineStrengthen.IsChecked = s.LineStrengthen; LineEvenLight.IsChecked = s.LineEvenLight;
        PlotButton.Click += (_, _) => OpenPlot(false);
        TraceButton.Click += (_, _) => OpenPlot(true);
        PlotMode.SelectionChanged += (_, _) => PlotView.Mode = (ViewMode)Math.Max(0, PlotMode.SelectedIndex);
        PlotClose.Click += (_, _) => ClosePlot();
        PlotSave.Click += async (_, _) => await SavePlotAsync();
        foreach (var n in new[] { PlotWidth, PlotColors, PlotDetail, LineInk, LineThicken, LineSmooth, LineMin }) n.ValueChanged += _ => PlotChanged();
        foreach (var c in new[] { PlotBackground, PlotUnderlap, LineEvenLight, LineInvert, LineStrengthen }) c.IsCheckedChanged += (_, _) => PlotChanged();
        _plotDelay.Tick += (_, _) => { _plotDelay.Stop(); _ = BuildPlotAsync(); };
    }

    private void OpenPlot(bool trace)
    {
        if (trace ? _source == null : _svg == null) return;
        if (_tracing != trace || _plotSource != _source || _plotSvg != _svg) { _plotOff.Clear(); LineInvert.IsChecked = false; ShowPlot(null); }
        _tracing = trace;
        _plotSource = _source;
        _plotSvg = _svg;
        PlotTitle.Text = trace ? "Direkt nachzeichnen" : "Für den Plotter";
        LineSettings.IsVisible = LineEvenLight.IsVisible = LineInvert.IsVisible = trace;
        PlotColors.IsVisible = PlotBackground.IsVisible = UnderlapRow.IsVisible = !trace;
        PlotMode.SelectedIndex = 0;
        _plotName = _entry?.Name ?? _source?.Name ?? "Bild";
        PlotPanel.IsVisible = true;
        PlotView.Fit();
        _ = BuildPlotAsync();
    }

    private void ClosePlot()
    {
        _plotDelay.Stop();
        _plotting?.Cancel();
        PlotPanel.IsVisible = false;
    }

    private void PlotChanged()
    {
        Remember(s =>
        {
            s.PlotWidth = PlotWidth.Value; s.PlotColors = PlotColors.Value; s.PlotDetail = PlotDetail.Value;
            s.PlotBackground = PlotBackground.IsChecked == true; s.PlotUnderlap = PlotUnderlap.IsChecked == true;
            s.LineInk = LineInk.Value; s.LineThicken = LineThicken.Value; s.LineSmooth = LineSmooth.Value; s.LineMin = LineMin.Value; s.LineStrengthen = LineStrengthen.IsChecked == true; s.LineEvenLight = LineEvenLight.IsChecked == true;
        });
        if (!PlotPanel.IsVisible) return;
        // Bis zur neuen Berechnung nichts speichern, was nicht zu den Einstellungen passt
        PlotSave.IsEnabled = false;
        _plotDelay.Stop();
        _plotDelay.Start();
    }

    private async Task BuildPlotAsync()
    {
        if (_tracing ? _plotSource == null : _plotSvg == null) return;
        _plotting?.Cancel();
        using var cancel = _plotting = new CancellationTokenSource();
        var options = new PlotOptions(PlotWidth.Value, PlotColors.Value, PlotBackground.IsChecked == true, PlotUnderlap.IsChecked == true, PlotDetail.Value);
        var lines = new LineOptions(PlotWidth.Value, LineInk.Value, LineThicken.Value / 10.0, PlotDetail.Value, LineEvenLight.IsChecked == true, LineInvert.IsChecked == true, LineSmooth.Value * .03, LineStrengthen.IsChecked == true ? LineMin.Value / 10.0 : 0);
        var (trace, svg, source) = (_tracing, _plotSvg, _plotSource);
        PlotBusy.IsVisible = true;
        PlotSave.IsEnabled = false;
        try
        {
            var result = await Task.Run(() => trace ? PlotRender.Trace(source!.Image, lines, cancel.Token) : PlotRender.Build(svg!, options, cancel.Token));
            if (!cancel.IsCancellationRequested) ShowPlot(result);
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (!cancel.IsCancellationRequested) { ShowPlot(null); PlotInfo.Text = "Die Schnittpfade ließen sich nicht berechnen: " + e.Message; }
        catch (Exception) { }   // überholt, die neue Berechnung läuft schon
        finally { if (_plotting == cancel) { _plotting = null; PlotBusy.IsVisible = false; ShowPlotSave(); } }
    }

    private void ShowPlot(PlotResult? result)
    {
        _plot = result;
        PlotLayers.Children.Clear();
        PlotWarning.IsVisible = false;
        PlotSave.IsEnabled = false;
        PlotInfo.Text = result == null ? "" : "Es bleibt nichts zum Schneiden übrig. Vielleicht „Hintergrund weglassen“ ausschalten oder kleinere Teile zulassen.";
        if (_tracing && result != null) PlotInfo.Text = "Es wurden keine Linien gefunden. Den Schwarzanteil erhöhen oder kleinere Teile zulassen.";
        if (result is not { Layers.Count: > 0 }) { PlotView.Svg = null; PlotView.Original = null; return; }
        PlotView.Original = _plotSource == null ? null : Part(_plotSource.Image, result.Area);
        PlotLayers.IsVisible = result.Layers.Count > 1;
        for (int i = 0; i < result.Layers.Count; i++)
        {
            var l = result.Layers[i];
            var row = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 10, Height = 30, Children =
            {
                new Border { Width = 34, Height = 26, CornerRadius = new(6), Background = Brush.Parse(l.Color), BorderBrush = Brush.Parse("#60808080"), BorderThickness = new(1) },
                new TextBlock { Text = $"Lage {i + 1}: {l.Pieces} {(l.Pieces == 1 ? "Teil" : "Teile")}", FontSize = 15, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center },
            } };
            var box = new CheckBox { Content = row, IsChecked = !_plotOff.Contains(l.Color) };
            box.IsCheckedChanged += (_, _) => { if (box.IsChecked == true) _plotOff.Remove(l.Color); else _plotOff.Add(l.Color); DrawPlot(); };
            PlotLayers.Children.Add(box);
        }
        DrawPlot();
    }

    /// <summary>Derselbe Ausschnitt des Ausgangsbildes, den die Schnittdatei zeigt; außerhalb des Bildes weiß.</summary>
    private static SKImage Part(SKImage image, PlotArea a)
    {
        var from = new SKRect((float)(a.X * image.Width), (float)(a.Y * image.Height), (float)((a.X + a.Width) * image.Width), (float)((a.Y + a.Height) * image.Height));
        using var surface = SKSurface.Create(new SKImageInfo(Math.Max(1, (int)from.Width), Math.Max(1, (int)from.Height)));
        surface.Canvas.Clear(SKColors.White);
        surface.Canvas.Translate(-from.Left, -from.Top);
        surface.Canvas.DrawImage(image, 0, 0);
        return surface.Snapshot();
    }

    private bool PlotUses(int layer) => !_plotOff.Contains(_plot!.Layers[layer].Color);

    private void DrawPlot()
    {
        if (_plot is not { } plot) return;
        PlotView.Svg = SvgImage.Load(plot.ToSvg("Vorschau", PlotUses, marks: true));
        var used = plot.Layers.Where((_, i) => PlotUses(i)).ToList();
        int pieces = used.Sum(l => l.Pieces), thin = used.Sum(l => l.ThinSpots.Count);
        PlotInfo.Text = $"{plot.WidthMm.ToString("0", De)} × {plot.HeightMm.ToString("0", De)} mm, {used.Count} {(used.Count == 1 ? "Lage" : "Lagen")}, {pieces} {(pieces == 1 ? "Teil" : "Teile")}";
        var hints = new List<string>();
        if (thin > 0) hints.Add($"{thin} {(thin == 1 ? "Stelle ist" : "Stellen sind")} schmaler als {PlotBuilder.MinBridgeMm:0} mm (rot eingekreist) und können beim Entgittern reißen." + (_tracing ? " „Dünne Linien verstärken“ hilft." : ""));
        if (plot.Dropped > 0) hints.Add($"{plot.Dropped} {(plot.Dropped == 1 ? "Teil oder Loch war" : "Teile oder Löcher waren")} kleiner als {PlotDetail.Value} mm² und {(plot.Dropped == 1 ? "fehlt" : "fehlen")}.");
        if (plot.Closed > 0) hints.Add($"{plot.Closed} {(plot.Closed == 1 ? "Zwischenraum ist" : "Zwischenräume sind")} durch das Verbreitern zugelaufen. Weniger verstärken oder größer schneiden hilft.");
        PlotWarning.IsVisible = hints.Count > 0;
        PlotWarning.Text = string.Join("\n", hints);
        ShowPlotSave();
    }

    /// <summary>Speichern erst, wenn die Pfade zu den Einstellungen passen.</summary>
    private void ShowPlotSave() =>
        PlotSave.IsEnabled = _plot is { } p && !PlotBusy.IsVisible && !_plotDelay.IsEnabled && Enumerable.Range(0, p.Layers.Count).Any(PlotUses);

    private void OnBack(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (!PlotPanel.IsVisible) return;
        ClosePlot();
        e.Handled = true;
    }

    private async Task SavePlotAsync()
    {
        if (_plot is not { } plot) return;
        if (await SaveFileAsync("Schnittdatei", _plotName + "-plotter", "svg", () => new System.Text.UTF8Encoding(false).GetBytes(plot.ToSvg(_plotName, PlotUses))) is { } file)
            Say($"Gespeichert: {file}. In Design Space die Breite prüfen: {plot.WidthMm.ToString("0.#", De)} mm.", 12);
    }
}

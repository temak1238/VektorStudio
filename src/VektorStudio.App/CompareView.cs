using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;

namespace VektorStudio.App;

public enum ViewMode { Svg, Compare, Original }

/// <summary>Zeigt Ausgangsbild und SVG übereinander: verschieben, zoomen (Rad, zwei Finger, Doppelklick = einpassen) und
/// beim Vergleichen den Trennstrich ziehen.</summary>
public sealed class CompareView : Control
{
    private const double Reach = 28;   // so nah am Strich zählt es als Greifen
    private SKImage? _original;
    private SvgImage? _svg;
    private ViewMode _mode = ViewMode.Svg;
    private double _zoom = 1, _split = 0.5;
    private Vector _pan;
    private bool _dragSplit;
    private readonly Dictionary<int, Point> _fingers = [];

    public CompareView() => ClipToBounds = true;

    public SKImage? Original { get => _original; set { _original = value; InvalidateVisual(); } }
    public SvgImage? Svg { get => _svg; set { _svg = value; InvalidateVisual(); } }
    public ViewMode Mode { get => _mode; set { _mode = value; InvalidateVisual(); } }
    /// <summary>1 = eingepasst.</summary>
    public double Zoom => _zoom;
    /// <summary>Lage des Trennstrichs, 0 bis 1 über die Breite der Ansicht.</summary>
    public double Split => _split;

    public void Fit() { _zoom = 1; _pan = default; InvalidateVisual(); }

    /// <summary>Bildfläche in der Ansicht.</summary>
    private Rect Target()
    {
        double w = _original?.Width ?? _svg?.Area.Width ?? 0, h = _original?.Height ?? _svg?.Area.Height ?? 0;
        if (w <= 0 || h <= 0) return default;
        double s = Math.Min((Bounds.Width - 24) / w, (Bounds.Height - 24) / h) * _zoom;
        if (s <= 0) return default;
        var c = new Point(Bounds.Width / 2, Bounds.Height / 2) + _pan;
        return new(c.X - w * s / 2, c.Y - h * s / 2, w * s, h * s);
    }

    private void ZoomAt(Point p, double factor)
    {
        double next = Math.Clamp(_zoom * factor, 0.5, 60);
        factor = next / _zoom;
        var c = new Point(Bounds.Width / 2, Bounds.Height / 2);
        _pan = (p - c) - ((p - c) - _pan) * factor;
        _zoom = next;
        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        ZoomAt(e.GetPosition(this), Math.Pow(1.2, e.Delta.Y));
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        var p = e.GetPosition(this);
        if (e.ClickCount == 2) { Fit(); return; }
        _fingers[e.Pointer.Id] = p;
        e.Pointer.Capture(this);
        _dragSplit = _fingers.Count == 1 && _mode == ViewMode.Compare && _svg != null && _original != null && Math.Abs(p.X - _split * Bounds.Width) < Reach;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        var p = e.GetPosition(this);
        if (!_fingers.TryGetValue(e.Pointer.Id, out var last)) return;
        if (_dragSplit) _split = Math.Clamp(p.X / Bounds.Width, 0.02, 0.98);
        else if (_fingers.Count == 1) _pan += p - last;
        else
        {
            var other = _fingers.First(f => f.Key != e.Pointer.Id).Value;
            double before = Distance(last, other), after = Distance(p, other);
            _pan += (p - last) / 2;
            if (before > 10 && after > 10) ZoomAt(new((p.X + other.X) / 2, (p.Y + other.Y) / 2), after / before);
        }
        _fingers[e.Pointer.Id] = p;
        InvalidateVisual();
    }

    private static double Distance(Point a, Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    protected override void OnPointerReleased(PointerReleasedEventArgs e) => Drop(e.Pointer.Id);
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) => Drop(e.Pointer.Id);
    private void Drop(int id) { _fingers.Remove(id); _dragSplit = false; }

    public override void Render(DrawingContext context)
    {
        // Durchsichtige Fläche, damit auch neben dem Bild gezogen werden kann
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        var target = Target();
        if (target.Width <= 0) return;
        // Solange es noch keine SVG gibt, das Ausgangsbild zeigen
        var mode = _svg == null ? ViewMode.Original : _original == null ? ViewMode.Svg : _mode;
        context.Custom(new Draw(new Rect(Bounds.Size), target, _original, _svg, mode, _split * Bounds.Width));
    }

    private sealed class Draw(Rect bounds, Rect target, SKImage? original, SvgImage? svg, ViewMode mode, double split) : ICustomDrawOperation
    {
        public Rect Bounds => bounds;
        public bool HitTest(Point p) => bounds.Contains(p);
        public bool Equals(ICustomDrawOperation? other) => false;
        public void Dispose() { }

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature) return;
            using var lease = feature.Lease();
            var c = lease.SkCanvas;
            var t = new SKRect((float)target.Left, (float)target.Top, (float)target.Right, (float)target.Bottom);
            c.Save();
            c.ClipRect(new SKRect(0, 0, (float)bounds.Width, (float)bounds.Height));
            c.Save();
            c.ClipRect(t);
            Checker(c, t);
            if (mode != ViewMode.Svg && original != null)
            {
                c.Save();
                if (mode == ViewMode.Compare) c.ClipRect(new SKRect(0, 0, (float)split, (float)bounds.Height));
                c.DrawImage(original, t, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
                c.Restore();
            }
            if (mode != ViewMode.Original && svg != null)
            {
                c.Save();
                if (mode == ViewMode.Compare) c.ClipRect(new SKRect((float)split, 0, (float)bounds.Width, (float)bounds.Height));
                c.Translate(t.Left, t.Top);
                c.Scale(t.Width / svg.Area.Width, t.Height / svg.Area.Height);
                c.Translate(-svg.Area.Left, -svg.Area.Top);
                c.DrawPicture(svg.Picture);
                c.Restore();
            }
            c.Restore();
            if (mode == ViewMode.Compare) Handle(c);
            c.Restore();
        }

        /// <summary>Karomuster, damit durchsichtige Stellen auffallen.</summary>
        private void Checker(SKCanvas c, SKRect t)
        {
            c.DrawColor(SKColors.White);
            const int size = 12;
            using var paint = new SKPaint { Color = new SKColor(0xE6, 0xE8, 0xEC) };
            float left = Math.Max(0, t.Left), top = Math.Max(0, t.Top), right = Math.Min((float)bounds.Width, t.Right), bottom = Math.Min((float)bounds.Height, t.Bottom);
            for (int y = (int)(top / size); y * size < bottom; y++)
                for (int x = (int)(left / size); x * size < right; x++)
                    if (((x + y) & 1) == 0) c.DrawRect(x * size, y * size, size, size, paint);
        }

        private void Handle(SKCanvas c)
        {
            float x = (float)split, y = (float)bounds.Height / 2;
            using var line = new SKPaint { Color = new SKColor(0x2B, 0x59, 0xC8), StrokeWidth = 3, IsAntialias = true };
            using var white = new SKPaint { Color = SKColors.White, StrokeWidth = 2.5f, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
            c.DrawLine(x, 0, x, (float)bounds.Height, line);
            c.DrawCircle(x, y, 18, line);
            using var builder = new SKPath();
            builder.MoveTo(x - 5, y - 6); builder.LineTo(x - 11, y); builder.LineTo(x - 5, y + 6);
            builder.MoveTo(x + 5, y - 6); builder.LineTo(x + 11, y); builder.LineTo(x + 5, y + 6);
            c.DrawPath(builder, white);
        }
    }
}

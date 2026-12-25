using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Blackjack.Application;
using Blackjack.Desktop.Views;

namespace Blackjack.Desktop;

internal static class ResultsMoney
{
    internal static string Format(double? value, int digits = 2, bool positiveSign = false) =>
        value is double v && double.IsFinite(v)
            ? (v < 0 ? "−" : v > 0 && positiveSign ? "+" : "") + Math.Abs(v).ToString($"C{digits}")
            : "—";
}

/// <summary>Draws an already calculated series. Layout, resizing and reading off a point only redraw it.
/// Hover the graph, or focus it and use the arrow keys, to read a point's values.</summary>
public sealed class ResultsPlot : Control
{
    public static readonly StyledProperty<ProjectionSeries?> SeriesProperty =
        AvaloniaProperty.Register<ResultsPlot, ProjectionSeries?>(nameof(Series));

    public ProjectionSeries? Series
    {
        get => GetValue(SeriesProperty);
        set => SetValue(SeriesProperty, value);
    }

    private static readonly Pen GridPen = new(Palette.Line);
    private static readonly Pen ZeroPen = new(Palette.PlotZero);
    private static readonly Pen MeanPen = new(Palette.Accent, 2);
    private static readonly Pen GuidePen = new(Palette.Muted);
    private static readonly Pen DotPen = new(Palette.Popup, 1.5);
    private static readonly Pen BoxPen = new(Palette.PopupLine);
    private static readonly Pen FocusPen = new(Palette.Focus, 2);
    private readonly Dictionary<string, TextLayout> _labels = new();
    // The box for the selected point: its hours, then a name and a value for each line. Replaced, never accumulated.
    private TextLayout[] _box = [];
    private int? _selected;
    private double _left, _right;

    static ResultsPlot() => AffectsRender<ResultsPlot>(SeriesProperty, IsFocusedProperty);

    public ResultsPlot()
    {
        Focusable = true;
        FocusAdorner = null;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    // A plain control is left out of the accessibility tree.
    private sealed class Peer(Control owner) : ControlAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Image;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsFocusedProperty && !IsFocused) Select(null);
        if (change.Property != SeriesProperty) return;
        foreach (var label in _labels.Values) label.Dispose();
        _labels.Clear();
        Select(Series is { Points.Count: > 1 } series && _selected is { } index ? Math.Min(index, series.Points.Count - 1) : null);
    }

    private void Select(int? index)
    {
        _selected = index;
        foreach (var text in _box) text.Dispose();
        _box = [];
        string name;
        if (Series is { } series && index is { } i)
        {
            var p = series.Points[i];
            var hours = $"{p.Hours:0.###}";
            hours += hours == "1" ? " hour" : " hours";
            (string Name, string Value)[] lines =
            [
                ("Good luck (95th percentile)", ResultsMoney.Format(p.Upper, 0)),
                ("Expected", ResultsMoney.Format(p.Expected, 0)),
                ("Bad luck (5th percentile)", ResultsMoney.Format(p.Lower, 0))
            ];
            _box = [Text(hours, Palette.Ink, FontWeight.SemiBold),
                ..lines.SelectMany(line => new[] { Text(line.Name, Palette.Muted), Text(line.Value, Palette.Ink, FontWeight.SemiBold) })];
            name = $"{hours}. {string.Join(" ", lines.Select(line => $"{line.Name} {line.Value}."))}";
        }
        else name = Series?.Endpoint is { } p
            ? $"Profit over {p.Hours:0.##} hours. Expected {ResultsMoney.Format(p.Expected, 0)}. 90 percent of outcomes land between {ResultsMoney.Format(p.Lower, 0)} and {ResultsMoney.Format(p.Upper, 0)}."
            : "Profit projection unavailable";
        var previous = AutomationProperties.GetName(this);
        AutomationProperties.SetName(this, name);
        ControlAutomationPeer.FromElement(this)?.RaisePropertyChangedEvent(AutomationElementIdentifiers.NameProperty, previous, name);
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (Series is not { Points.Count: > 1 } series || _right <= _left) return;
        var share = Math.Clamp((e.GetPosition(this).X - _left) / (_right - _left), 0, 1);
        var index = (int)Math.Round(share * (series.Points.Count - 1));
        if (index != _selected) Select(index);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_selected != null) Select(null);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.KeyModifiers != KeyModifiers.None || Series is not { Points.Count: > 1 } series) return;
        var last = series.Points.Count - 1;
        switch (e.Key)
        {
            case Key.Left: Select(_selected is { } before ? Math.Max(0, before - 1) : last); break;
            case Key.Right: Select(_selected is { } after ? Math.Min(last, after + 1) : 0); break;
            case Key.Home: Select(0); break;
            case Key.End: Select(last); break;
            case Key.Escape when _selected != null: Select(null); break;
            default: return;
        }
        e.Handled = true;
    }

    private static TextLayout Text(string text, IBrush brush, FontWeight weight = FontWeight.Normal) =>
        new(text, new Typeface(FontFamily.Default, weight: weight), 11, brush);

    private TextLayout Label(string text)
    {
        if (!_labels.TryGetValue(text, out var label))
            _labels.Add(text, label = new TextLayout(text, Typeface.Default, 11, Palette.Muted));
        return label;
    }

    private static string MoneyTick(double value)
    {
        var abs = Math.Abs(value);
        var (scale, suffix) = abs >= 1e12 ? (1e12, "T") : abs >= 1e9 ? (1e9, "B") :
            abs >= 1e6 ? (1e6, "M") : abs >= 1e3 ? (1e3, "k") : (1d, "");
        var number = (abs / scale).ToString(abs / scale < 10 ? "0.##" : "0.#", CultureInfo.InvariantCulture);
        return $"{(value < 0 ? "−" : "")}${number}{suffix}";
    }

    private static double NiceStep(double raw)
    {
        var power = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        if (power == 0 || !double.IsFinite(power)) return raw;
        return power * ((raw / power) switch { <= 1 => 1, <= 2 => 2, <= 5 => 5, _ => 10 });
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        // Without a fill, only the drawn lines and text would notice the pointer.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (Classes.Contains(":focus-visible")) context.DrawRectangle(null, FocusPen, new Rect(Bounds.Size).Deflate(1), 4, 4);
        _left = _right = 0;
        if (Series is not { Points.Count: > 1 } series || Bounds.Width < 140 || Bounds.Height < 75) return;
        var points = series.Points;
        var low = Math.Min(0, points.Min(p => p.Lower));
        var high = Math.Max(0, points.Max(p => p.Upper));
        if (low == high) high = 1;
        var step = NiceStep((high - low) / 3);
        if (!double.IsFinite(step) || step <= 0) return;
        var first = Math.Floor(low / step);
        var last = Math.Ceiling(high / step);
        if (last <= first || last - first > 12) return;
        const double top = 10;
        var bottom = Bounds.Height - 23;
        var left = Math.Max(Label(MoneyTick(first * step)).Width, Label(MoneyTick(last * step)).Width) + 9;
        var right = Bounds.Width - 10;
        if (right <= left + 25) return;
        (_left, _right) = (left, right);
        double X(double hours) => left + (right - left) * (series.Hours == 0 ? 0 : hours / series.Hours);
        double Y(double value) => bottom - (bottom - top) * ((value / step - first) / (last - first));

        for (var i = 0; i <= (int)(last - first); i++)
        {
            var value = (first + i) * step;
            var y = Y(value);
            context.DrawLine(GridPen, new Point(left, y), new Point(right, y));
            var label = Label(MoneyTick(value));
            label.Draw(context, new Point(left - label.Width - 6, y - label.Height / 2));
        }

        var band = new StreamGeometry();
        using (var path = band.Open())
        {
            path.BeginFigure(new Point(X(points[0].Hours), Y(points[0].Upper)), true);
            for (var i = 1; i < points.Count; i++)
                path.LineTo(new Point(X(points[i].Hours), Y(points[i].Upper)), true);
            for (var i = points.Count - 1; i >= 0; i--)
                path.LineTo(new Point(X(points[i].Hours), Y(points[i].Lower)), true);
            path.EndFigure(true);
        }
        context.DrawGeometry(Palette.PlotBand, null, band);
        context.DrawLine(ZeroPen, new Point(left, Y(0)), new Point(right, Y(0)));
        var mean = new StreamGeometry();
        using (var path = mean.Open())
        {
            path.BeginFigure(new Point(X(points[0].Hours), Y(points[0].Expected)), false);
            for (var i = 1; i < points.Count; i++)
                path.LineTo(new Point(X(points[i].Hours), Y(points[i].Expected)), true);
            path.EndFigure(false);
        }
        context.DrawGeometry(null, MeanPen, mean);
        context.DrawEllipse(Palette.Accent, null, new Point(X(series.Hours), Y(series.Endpoint.Expected)), 3, 3);
        foreach (var time in new[] { 0, series.Hours / 2, series.Hours })
        {
            var label = Label($"{time:0.##} h");
            var x = X(time) - (time == 0 ? 0 : time == series.Hours ? label.Width : label.Width / 2);
            label.Draw(context, new Point(x, bottom + 5));
        }
        if (_selected is not { } selected) return;
        var point = points[selected];
        var guide = X(point.Hours);
        context.DrawLine(GuidePen, new Point(guide, top), new Point(guide, bottom));
        foreach (var value in new[] { point.Upper, point.Expected, point.Lower })
            context.DrawEllipse(Palette.Accent, DotPen, new Point(guide, Y(value)), 4, 4);
        DrawBox(context, guide);
    }

    // Beside the guide line, on whichever side has room, and always within the control.
    private void DrawBox(DrawingContext context, double guide)
    {
        const double padX = 8, padY = 5, gap = 12, offset = 10;
        double names = 0, values = 0, height = _box[0].Height + 2 * padY;
        for (var i = 1; i < _box.Length; i += 2)
        {
            names = Math.Max(names, _box[i].Width);
            values = Math.Max(values, _box[i + 1].Width);
            height += _box[i].Height;
        }
        var width = Math.Max(_box[0].Width, names + gap + values) + 2 * padX;
        var x = guide + offset + width <= Bounds.Width ? guide + offset : guide - offset - width;
        x = Math.Clamp(x, 0, Math.Max(0, Bounds.Width - width));
        var y = Math.Clamp((Bounds.Height - height) / 2, 0, 10);
        context.DrawRectangle(Palette.Popup, BoxPen, new Rect(x, y, width, height), 6, 6);
        _box[0].Draw(context, new Point(x + padX, y + padY));
        y += padY + _box[0].Height;
        for (var i = 1; i < _box.Length; i += 2)
        {
            _box[i].Draw(context, new Point(x + padX, y));
            _box[i + 1].Draw(context, new Point(x + width - padX - _box[i + 1].Width, y));
            y += _box[i].Height;
        }
    }
}

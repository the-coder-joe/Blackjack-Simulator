using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Blackjack.Application;

namespace Blackjack.Desktop;

internal static class ResultsMoney
{
    internal static string Format(double? value, int digits = 2, bool positiveSign = false) =>
        value is double v && double.IsFinite(v)
            ? (v < 0 ? "−" : v > 0 && positiveSign ? "+" : "") + Math.Abs(v).ToString($"C{digits}")
            : "—";
}

/// <summary>Draws an already calculated series. Layout and resizing only redraw it.</summary>
public sealed class ResultsPlot : Control
{
    public static readonly StyledProperty<ProjectionSeries?> SeriesProperty =
        AvaloniaProperty.Register<ResultsPlot, ProjectionSeries?>(nameof(Series));

    public ProjectionSeries? Series
    {
        get => GetValue(SeriesProperty);
        set => SetValue(SeriesProperty, value);
    }

    private static readonly IBrush Ink = Brush.Parse("#526860");
    private static readonly IBrush Band = Brush.Parse("#DCEFE4");
    private static readonly IBrush Green = Brush.Parse("#006B53");
    private static readonly Pen GridPen = new(Brush.Parse("#E0EBE4"));
    private static readonly Pen ZeroPen = new(Brush.Parse("#8DAC9C"));
    private static readonly Pen MeanPen = new(Green, 2);
    private readonly Dictionary<string, TextLayout> _labels = new();

    static ResultsPlot() => AffectsRender<ResultsPlot>(SeriesProperty);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != SeriesProperty) return;
        foreach (var label in _labels.Values) label.Dispose();
        _labels.Clear();
        var endpoint = Series?.Endpoint;
        AutomationProperties.SetName(this, endpoint is { } p
            ? $"Profit over {p.Hours:0.##} hours. Expected {ResultsMoney.Format(p.Expected, 0)}. 90 percent of outcomes land between {ResultsMoney.Format(p.Lower, 0)} and {ResultsMoney.Format(p.Upper, 0)}."
            : "Profit projection unavailable");
    }

    private TextLayout Label(string text)
    {
        if (!_labels.TryGetValue(text, out var label))
            _labels.Add(text, label = new TextLayout(text, Typeface.Default, 11, Ink));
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
        context.DrawGeometry(Band, null, band);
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
        context.DrawEllipse(Green, null, new Point(X(series.Hours), Y(series.Endpoint.Expected)), 3, 3);
        foreach (var time in new[] { 0, series.Hours / 2, series.Hours })
        {
            var label = Label($"{time:0.##} h");
            var x = X(time) - (time == 0 ? 0 : time == series.Hours ? label.Width : label.Width / 2);
            label.Draw(context, new Point(x, bottom + 5));
        }
    }
}

/// <summary>Keyboard-accessible equivalent of the plotted points, built when opened.</summary>
public sealed class ResultsProjectionTable : Expander
{
    protected override Type StyleKeyOverride => typeof(Expander);

    public static readonly StyledProperty<ProjectionSeries?> SeriesProperty =
        AvaloniaProperty.Register<ResultsProjectionTable, ProjectionSeries?>(nameof(Series));

    public ProjectionSeries? Series
    {
        get => GetValue(SeriesProperty);
        set => SetValue(SeriesProperty, value);
    }

    public ResultsProjectionTable()
    {
        Classes.Add("projection-table");
        Header = "Show as table";
        HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SeriesProperty || change.Property == IsExpandedProperty)
            RefreshTable();
    }

    private void RefreshTable()
    {
        if (!IsExpanded || Series == null)
        {
            Content = null;
            return;
        }
        var rows = new StackPanel { Spacing = 2 };
        AddRow(rows, ["Hours", "5th percentile", "Expected", "95th percentile"], true);
        foreach (var p in Series.Points)
            AddRow(rows, [$"{p.Hours:0.##}", ResultsMoney.Format(p.Lower), ResultsMoney.Format(p.Expected), ResultsMoney.Format(p.Upper)], false);
        Content = new ScrollViewer { MaxHeight = 260, Content = rows, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
    }

    private static void AddRow(StackPanel rows, string[] values, bool header)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*,*") };
        for (var i = 0; i < values.Length; i++)
        {
            var cell = new TextBlock { Text = values[i], Margin = new Thickness(4, 2),
                FontWeight = header ? FontWeight.SemiBold : FontWeight.Normal };
            Grid.SetColumn(cell, i);
            row.Children.Add(cell);
        }
        rows.Children.Add(row);
    }
}

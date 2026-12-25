using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;

namespace Blackjack.Desktop;

public sealed class Plot : Control
{
    private static readonly IBrush Ink = Brush.Parse("#425670");
    private static readonly Pen Grid = new(Brush.Parse("#E4EAF1"));
    private static readonly Pen Baseline = new(Brush.Parse("#9BAEC4"));
    private static readonly Pen Curve = new(Brush.Parse("#2361AB"), 2);
    private static readonly IBrush Shade = Brush.Parse("#192361AB");
    private static readonly IBrush Positive = Brush.Parse("#087D72");
    private static readonly IBrush Negative = Brush.Parse("#D47A71");

    private readonly Dictionary<string, TextLayout> _labels = new();
    private double[] _values = [];
    private bool _bars;
    private string _unit = "";

    public void SetSeries(double[] values, bool bars, string unit)
    {
        _values = [.. values];
        _bars = bars;
        _unit = unit;
        foreach (var label in _labels.Values) label.Dispose();
        _labels.Clear();
        InvalidateVisual();
    }

    private TextLayout Label(string text)
    {
        if (!_labels.TryGetValue(text, out var label))
        {
            label = new TextLayout(text, Typeface.Default, 11, Ink);
            _labels.Add(text, label);
        }
        return label;
    }

    private TextLayout ValueLabel(double value, double step)
    {
        var decimals = Math.Max(0, -(int)Math.Floor(Math.Log10(step)));
        var number = Math.Abs(value).ToString($"N{decimals}", CultureInfo.InvariantCulture);
        var sign = value < 0 ? "−" : "";
        return Label(_unit == "$" ? $"{sign}${number}" : $"{sign}{number}{_unit}");
    }

    // Round the grid spacing to 1, 2 or 5 times a power of ten.
    private static double GridStep(double target)
    {
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(target)));
        return magnitude * ((target / magnitude) switch
        {
            <= 1 => 1,
            <= 2 => 2,
            <= 5 => 5,
            _ => 10
        });
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (_values.Length < 2 || Bounds.Height < 70 || Bounds.Width < 140)
            return;

        const double top = 10;
        var bottom = Bounds.Height - 25;
        var height = bottom - top;
        var low = _values.Min();
        var high = _values.Max();
        if (_bars || low == high)
        {
            low = Math.Min(low, 0);
            high = Math.Max(high, 0);
        }
        if (low == high)
            high = 1;

        var step = GridStep((high - low) / Math.Clamp((int)(height / 24), 2, 7));
        var first = (int)Math.Floor(low / step);
        var last = (int)Math.Ceiling(high / step);
        var left = Math.Max(ValueLabel(first * step, step).Width,
            ValueLabel(last * step, step).Width) + 10;
        var right = Bounds.Width - 14;
        var slot = (right - left) / _values.Length;
        if (slot <= 0)
            return;

        double X(int index) => left + (index + 0.5) * slot;
        double Y(double value) => bottom - height * (value / step - first) / (last - first);

        for (var tick = first; tick <= last; tick++)
        {
            var y = Math.Floor(Y(tick * step)) + 0.5;
            var label = ValueLabel(tick * step, step);
            context.DrawLine(tick == 0 ? Baseline : Grid, new Point(left, y), new Point(right, y));
            label.Draw(context, new Point(left - label.Width - 8, y - label.Height / 2));
        }

        var stride = slot >= 16 ? 2 : slot >= 7 ? 5 : 10;
        for (var i = 0; i < _values.Length; i++)
        {
            var count = i - _values.Length / 2;
            if (count % stride != 0)
                continue;
            var label = Label(count.ToString("+0;−0;0", CultureInfo.InvariantCulture));
            label.Draw(context, new Point(X(i) - label.Width / 2, bottom + 6));
        }

        var zero = Math.Clamp(Y(0), top, bottom);
        if (_bars)
        {
            var width = slot * 0.74;
            for (var i = 0; i < _values.Length; i++)
            {
                var y = Y(_values[i]);
                var rect = new Rect(X(i) - width / 2, Math.Min(y, zero), width, Math.Abs(y - zero));
                context.DrawRectangle(_values[i] >= 0 ? Positive : Negative, null, rect, 1, 1);
            }
            return;
        }

        var area = new StreamGeometry();
        using (var path = area.Open())
        {
            path.BeginFigure(new Point(X(0), zero), true);
            for (var i = 0; i < _values.Length; i++)
                path.LineTo(new Point(X(i), Y(_values[i])), true);
            path.LineTo(new Point(X(_values.Length - 1), zero), true);
            path.EndFigure(true);
        }
        context.DrawGeometry(Shade, null, area);
        var line = new StreamGeometry();
        using (var path = line.Open())
        {
            path.BeginFigure(new Point(X(0), Y(_values[0])), false);
            for (var i = 1; i < _values.Length; i++)
                path.LineTo(new Point(X(i), Y(_values[i])), true);
            path.EndFigure(false);
        }
        context.DrawGeometry(null, Curve, line);
    }
}

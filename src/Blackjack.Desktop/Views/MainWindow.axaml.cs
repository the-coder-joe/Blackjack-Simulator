using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Blackjack.Contracts;

namespace Blackjack.Desktop.Views;

public partial class MainWindow : Window
{
    private const int Count = 41;
    private const string EditHint = "Edit a bet to reprice the ramp. Enter moves down.";
    private readonly IPrototypeAnalysis _analysis;
    private readonly CpuLoad _load = new();
    private readonly TextBox[] _editors = new TextBox[Count];
    private readonly TextBlock[] _wins = new TextBlock[Count];
    private readonly int[] _bets = new int[Count];
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private CancellationTokenSource? _pending;
    private bool _settingText, _closed;
    private double _editMs;
    private long _rateStart, _lastIterations;
    private int _updates;
    private static readonly IBrush Positive = Brush.Parse("#087D72");
    private static readonly IBrush Negative = Brush.Parse("#AA4739");

    public MainWindow() : this(new Blackjack.Prototype.PrototypeAnalysis()) { }

    public MainWindow(IPrototypeAnalysis analysis)
    {
        _analysis = analysis;
        InitializeComponent();
        // Leave the 41 editors at their chosen width while the plots flex.
        // A previously widened table still has to fit after the window shrinks.
        Workspace.SizeChanged += (_, e) =>
        {
            var columns = Workspace.ColumnDefinitions;
            double available = e.NewSize.Width - columns[1].Width.Value - columns[2].MinWidth;
            if (columns[0].Width.Value > available)
                columns[0].Width = new GridLength(Math.Max(columns[0].MinWidth, available));
        };
        Workers.Maximum = Environment.ProcessorCount;
        Workers.Value = Math.Max(1, Environment.ProcessorCount / 2);
        Opened += async (_, _) =>
        {
            SetDefaults();
            var initial = await _analysis.EvaluateAsync(_bets, CancellationToken.None);
            if (_closed) return;
            CreateRows(initial);
            Display(initial);
            Scroller.Offset = new Vector(0, 16 * 36);
            _timer.Tick += Refresh;
            _timer.Start();
            BeginSampling();
            RequestAnimationFrame(Frame);
            if (Environment.GetCommandLineArgs().Contains("--verify-prototype"))
                await VerifyAsync();
        };
        Closed += (_, _) =>
        {
            _closed = true;
            _pending?.Cancel();
            _timer.Stop();
            _load.Dispose();
        };
    }

    private void SetDefaults()
    {
        for (int i = 0; i < Count; i++)
            _bets[i] = (i - 20) switch
            {
                <= 0 => 10, 1 => 15, 2 => 30, 3 => 50, 4 => 80, _ => 120
            };
    }

    private void CreateRows(PrototypeResult result)
    {
        var alternate = Brush.Parse("#F7F9FC");
        var highlight = Brush.Parse("#EAF3FF");
        for (int i = 0; i < Count; i++)
        {
            int index = i;
            var row = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,1.2*,1.1*,86,1.25*"),
                Height = 36, Margin = new Thickness(6, 0, 8, 0),
                Background = i == 20 ? highlight : i % 2 == 0 ? alternate : Brushes.White
            };
            TextBlock Label(int column, string value)
            {
                var label = new TextBlock
                {
                    Text = value, Width = column == 0 ? 42 : 74,
                    TextAlignment = column == 0 ? TextAlignment.Center : TextAlignment.Right,
                    HorizontalAlignment = column == 0 ? HorizontalAlignment.Center : HorizontalAlignment.Right
                };
                Grid.SetColumn(label, column);
                row.Children.Add(label);
                return label;
            }
            string count = (i - 20).ToString("+0;-0;0");
            Label(0, count).FontWeight = FontWeight.SemiBold;
            Label(1, result.Frequencies[i].ToString("0.00%"));
            Label(2, result.Edges[i].ToString("+0.00%;-0.00%;0.00%"));
            var box = _editors[i] = new TextBox
            {
                Text = _bets[i].ToString(), TextAlignment = TextAlignment.Right, Width = 76,
                BorderBrush = Brush.Parse("#C6D3E2"), BorderThickness = new Thickness(1),
                Margin = new Thickness(10, 3, 0, 3), MinHeight = 0, Padding = new Thickness(3, 2),
                VerticalContentAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetName(box, $"Wager at count {count}");
            Grid.SetColumn(box, 3);
            row.Children.Add(box);
            box.TextChanging += (_, _) => { if (!_settingText) Reprice(); };
            box.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    var next = _editors[Math.Min(Count - 1, index + 1)];
                    next.Focus();
                    next.SelectAll();
                    e.Handled = true;
                }
                if (e.Key == Key.Escape)
                {
                    box.Text = _bets[index].ToString();
                    e.Handled = true;
                }
            };
            _wins[i] = Label(4, "");
            Rows.Children.Add(row);
        }
    }

    private void ResetBets(object? sender, RoutedEventArgs e)
    {
        if (_editors[0] is null) return;
        _settingText = true;
        SetDefaults();
        for (int i = 0; i < Count; i++) _editors[i].Text = _bets[i].ToString();
        _settingText = false;
        Reprice();
    }

    private async void Reprice()
    {
        var start = Stopwatch.GetTimestamp();
        _pending?.Cancel();
        var bets = new int[Count];
        for (int i = 0; i < Count; i++)
        {
            if (!int.TryParse(_editors[i].Text, NumberStyles.None, CultureInfo.CurrentCulture, out bets[i])
                || bets[i] is < 1 or > 9999)
            {
                Hint.Text = $"Count {i - 20:+0;-0;0} needs $1–9,999. Showing last valid result.";
                Hint.Foreground = Negative;
                return;
            }
        }
        using var request = new CancellationTokenSource();
        _pending = request;
        try
        {
            var result = await _analysis.EvaluateAsync(bets, request.Token);
            if (request.IsCancellationRequested) return;
            bets.CopyTo(_bets, 0);
            Display(result);
            Hint.Foreground = Foreground;
            Hint.Text = EditHint;
            _editMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            _updates++;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally { if (_pending == request) _pending = null; }
    }

    private static string Dollars(double value) => value.ToString("'$'0.00;'-$'0.00;'$'0.00");

    private void Display(PrototypeResult result)
    {
        Win.Text = Dollars(result.WinPerHour);
        Win.Foreground = result.WinPerHour < 0 ? Negative : Positive;
        Deviation.Text = Dollars(result.SdPerHour);
        Average.Text = Dollars(result.AverageBet);
        Edge.Text = result.Advantage.ToString("0.00%");
        for (int i = 0; i < Count; i++)
        {
            var amount = result.Contributions[i];
            _wins[i].Text = Dollars(amount);
            _wins[i].Foreground = amount < 0 ? Negative : Positive;
        }
        Wagers.SetSeries(Array.ConvertAll(_bets, x => (double)x), false, "$");
        Profit.SetSeries(result.Contributions, true, "$");
    }

    private void ToggleLoad(object? sender, RoutedEventArgs e)
    {
        if (_load.Workers == 0)
        {
            _lastIterations = 0;
            _rateStart = Stopwatch.GetTimestamp();
            _load.Start((int)(Workers.Value ?? 1));
            LoadButton.Content = "Stop load";
            Rate.Text = "Starting…";
        }
        else
        {
            _load.Stop();
            LoadButton.Content = "Start load";
            Rate.Text = "CPU load off";
        }
        Workers.IsEnabled = _load.Workers == 0;
    }
}

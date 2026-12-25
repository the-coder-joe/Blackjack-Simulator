using System.Collections.Immutable;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Blackjack.Application;
using static Blackjack.Desktop.Views.Setup.EditorParts;

namespace Blackjack.Desktop.Views.Setup;

/// <summary>The counting system editor: tags, count type and insurance on one page, deviations on the other.
/// It changes a draft; Save writes it to the library.</summary>
public sealed partial class CountEditor : ItemEditor<CountingSystem>
{
    static readonly string[] Ranks = ["A", "2", "3", "4", "5", "6", "7", "8", "9", "10–K"];

    /// <summary>The deviation numbers were accepted under this system's tags and count type.</summary>
    CountingSystem accepted;
    bool showingDeviations;
    readonly List<Action> shows = [];
    readonly List<Border> tagCards = [];
    readonly Button countTab = EditorButton("Count", "Count tab"), deviationTab = EditorButton("Deviations", "Deviations tab");
    readonly ScrollViewer countPage;

    public CountEditor(SetupViewModel model, Guid playerId, CountingSystem count) : base(model, playerId, count)
    {
        accepted = count;
        var settings = model.Library.Settings(model.Setup.Players.Find(p => p.Id == playerId)!)!;
        strategy = model.Library.Strategy(settings.StrategyId) ?? SetupLibrary.Basic;
        var game = model.Setup.Game;
        stands = StrategyChart.BuiltIn(game.Decks, false, game.DoubleAfterSplit).With(strategy, false);
        hits = StrategyChart.BuiltIn(game.Decks, true, game.DoubleAfterSplit).With(strategy, true);
        chart = new(Describe) { MultiSelect = false };
        page = new(chart, game.HitSoft17, NewUndo(), "Deviations for the selected square");
        BuildDeviations();
        countPage = BuildCountPage();
        BuildTabs();
        Body = new Panel { Children = { countPage, page } };
        ShowTab(false);
        chart.Select(new(HandKind.Hard, 16, 10));
        Refresh();
    }

    internal CountingSystem Draft => draft;

    protected override string Kind => "Counting system";
    protected override Guid IdOf(CountingSystem item) => item.Id;
    protected override string NameOf(CountingSystem item) => item.Name;
    protected override CountingSystem Renamed(CountingSystem item, string name) => item with { Name = name };
    protected override bool Same(CountingSystem a, CountingSystem b) => SetupEditing.SameCount(a, b);
    protected override ImmutableList<SetupUser> Users() => SetupEditing.CountUsers(model.Setup, model.Library, original.Id);
    protected override int Reach() => SetupEditing.Reach(model.Setup, model.Library, draft.Id, count: true);
    protected override SetupLibrary Stored(SetupLibrary library, CountingSystem item) => library.Save(item);
    protected override (GameSetup, SetupLibrary) StoredAsNew(GameSetup setup, SetupLibrary library, string name) =>
        SetupEditing.SaveCountAsNew(setup, library, playerId, draft with { Id = Guid.NewGuid(), Name = name });
    protected override (Guid? Id, string Name)[] Replacements() =>
    [
        .. model.Library.Counts.Prepend(SetupLibrary.KnockOut).Prepend(SetupLibrary.HiLo)
            .Where(c => c.Id != original.Id).Select(c => ((Guid?)c.Id, c.Name)),
        (null, "None")
    ];
    protected override SetupDeleteResult Deleted(GameSetup setup, SetupLibrary library, Guid? replacement) =>
        replacement == null ? SetupEditing.DeleteCountToNone(setup, library, original.Id) :
            SetupEditing.DeleteCount(setup, library, original.Id, replacement);

    protected override void FocusPage(NavigationMethod method)
    {
        if (showingDeviations) chart.FocusCursor(method);
        else countTab.Focus(method);
    }

    protected override void Resized(bool narrow, bool low)
    {
        page.Resize(narrow, low);
        foreach (var card in tagCards) (card.Width, card.Height) = narrow ? (54, 76) : (62, 86);
    }

    public override void Escape()
    {
        if (!Asking && !page.StopPainting()) base.Escape();
    }

    protected override void ShowDraft()
    {
        foreach (var show in shows) show();
        var deviations = draft.Deviations.Count;
        deviationTab.Content = deviations > 0 ? $"Deviations ({deviations})" : "Deviations";
        chart.Refresh();
        RefreshSide();
    }

    void BuildTabs()
    {
        var row = SegmentRow();
        foreach (var (tab, deviations) in new[] { (countTab, false), (deviationTab, true) })
        {
            tab.Classes.Add("segment");
            tab.Click += (_, _) => ShowTab(deviations);
            row.Children.Add(tab);
        }
        HeaderActions.Children.Insert(0, new Border
        {
            Child = row, Background = Brush.Parse("#edf3ef"), BorderBrush = Brush.Parse("#dce7e0"),
            BorderThickness = new(1), CornerRadius = new(8), Padding = new(2)
        });
    }

    void ShowTab(bool deviations)
    {
        if (!deviations && chart.Painting) page.SetPaint(false);
        showingDeviations = deviations;
        countPage.IsVisible = !deviations;
        page.IsVisible = deviations;
        SetupView.SetSelected(countTab, !deviations);
        SetupView.SetSelected(deviationTab, deviations);
    }

    // ---- Count page ----

    void Set(Func<CountingSystem, CountingSystem> edit) => Change(() => draft = edit(draft));

    /// <summary>Shown on both pages while the deviation numbers may be wrong.</summary>
    Border StaleNote(Action<bool> visible)
    {
        var text = new TextBlock
        {
            Text = "The card tags or count type changed. The deviation numbers may no longer be right.",
            TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center
        };
        var keep = EditorButton("Numbers are fine");
        keep.Click += (_, _) =>
        {
            accepted = draft;
            Refresh();
            FocusPage(NavigationMethod.Tab);
        };
        var row = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 8, Children = { text, keep } };
        Grid.SetColumn(keep, 1);
        var note = new Border { Child = row, Classes = { "warn" } };
        AutomationProperties.SetLiveSetting(note, AutomationLiveSetting.Polite);
        // The numbers are right for what was opened and for what was last accepted.
        shows.Add(() => visible(note.IsVisible =
            SetupEditing.NumbersInDoubt(original, draft) && SetupEditing.NumbersInDoubt(accepted, draft)));
        return note;
    }

    ScrollViewer BuildCountPage()
    {
        var column = new StackPanel { Spacing = 14, MaxWidth = 1000, Margin = new(16, 10, 16, 9) };
        column.Children.Add(StaleNote(_ => { }));

        var heading = new Grid { ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = 8 };
        var balance = Text("balance");
        var undo = NewUndo();
        heading.Children.Add(Text("count-title", "What each card is worth"));
        Grid.SetColumn(balance, 1);
        heading.Children.Add(balance);
        Grid.SetColumn(undo, 2);
        heading.Children.Add(undo);
        shows.Add(() =>
        {
            var sum = SetupEditing.DeckSum(draft);
            balance.Text = sum == 0 ? "✓ Balanced" : $"Unbalanced · a deck adds to {Signed(sum)}";
            balance.Classes.Set("off", sum != 0);
        });

        var cards = new Grid { ColumnDefinitions = new(string.Join(',', Enumerable.Repeat("*", 10))), ColumnSpacing = 6 };
        for (var index = 0; index < 10; index++)
        {
            var tag = TagColumn(index);
            Grid.SetColumn(tag, index);
            cards.Children.Add(tag);
        }
        column.Children.Add(new StackPanel { Spacing = 10, Children = { heading, cards } });

        var options = new Grid { ColumnDefinitions = new("*,*,*"), ColumnSpacing = 12 };
        BuildCountType(Option(options, 0, "Count type"));
        BuildStartingCounts(Option(options, 1, "Starting count"));
        BuildInsurance(Option(options, 2, "Insurance"));
        column.Children.Add(options);
        return new() { Content = column, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    StackPanel TagColumn(int index)
    {
        var rank = Ranks[index];
        var red = index % 2 == 0;
        var face = new Grid { Children = {
            new TextBlock { Text = rank.Split('–')[0], HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top },
            new TextBlock { Text = red ? "♥" : "♠", FontSize = 20, HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom }
        } };
        var card = new Border { Child = face, Classes = { "playing", "tag" } };
        if (red) card.Classes.Add("red");
        tagCards.Add(card);

        var box = NumberBox($"Tag for {rank}", () => draft.Tags[index],
            value => draft = draft with { Tags = draft.Tags.SetItem(index, value) });
        box.Classes.Add("tagbox");
        Button Step(string text, string name, int by)
        {
            var button = EditorButton(text, name);
            button.Classes.Add("step");
            button.Click += (_, _) => Set(c => c with { Tags = c.Tags.SetItem(index, c.Tags[index] + by) });
            return button;
        }
        var stepper = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 2, HorizontalAlignment = HorizontalAlignment.Center,
            Children = { Step("−", $"Lower tag for {rank}", -1), box, Step("+", $"Raise tag for {rank}", 1) }
        };
        return new() { Spacing = 9, Children = { card, Text("card-rank", rank), stepper } };
    }

    static StackPanel Option(Grid parent, int column, string title)
    {
        var panel = new StackPanel { Spacing = 9, Children = { Text("opt-title", title) } };
        var box = new Border { Child = panel, Classes = { "opt" } };
        AutomationProperties.SetName(box, title);
        Grid.SetColumn(box, column);
        parent.Children.Add(box);
        return panel;
    }

    void BuildCountType(StackPanel panel)
    {
        var row = SegmentRow();
        var running = Segment(row, "Running count", "Running count", () => Set(c => c with { Mode = CountMode.RunningCount }));
        var counted = Segment(row, "True count", "True count", () => Set(c => c with { Mode = CountMode.TrueCount }));
        var rounding = Menu("Rounding",
            [("Round down", CountRounding.Floor), ("Toward zero", CountRounding.Truncate),
                ("Nearest, half up", CountRounding.NearestUp), ("Nearest, half even", CountRounding.NearestEven)],
            () => draft.Rounding, value => Set(c => c with { Rounding = value }));
        var estimate = Menu("Deck estimate",
            [("Exact cards", 1), ("Quarter deck", 13), ("Half deck", 26), ("Full deck", 52)],
            () => draft.EstimateCards, value => Set(c => c with { EstimateCards = value }));
        var plain = Text("dim", "The plain total of the cards seen.");
        panel.Children.AddRange([Segments(row), rounding, estimate, plain]);
        shows.Add(() =>
        {
            var isRunning = draft.Mode == CountMode.RunningCount;
            running.IsChecked = isRunning;
            counted.IsChecked = !isRunning;
            rounding.IsVisible = estimate.IsVisible = !isRunning;
            plain.IsVisible = isRunning;
        });
    }

    void BuildStartingCounts(StackPanel panel)
    {
        panel.Children.Add(Text("dim", "After each shuffle, by number of decks."));
        var grid = new Grid { ColumnDefinitions = new("*,*,*"), RowDefinitions = new("Auto,Auto"), ColumnSpacing = 8, RowSpacing = 8 };
        foreach (var (decks, index) in new[] { 1, 2, 4, 6, 8 }.Select((decks, index) => (decks, index)))
        {
            var box = NumberBox($"Starting count, {decks} decks", () => draft.StartingCounts.GetValueOrDefault(decks),
                value => draft = draft with { StartingCounts = value == 0
                    ? draft.StartingCounts.Remove(decks) : draft.StartingCounts.SetItem(decks, value) });
            box.Width = double.NaN;
            box.HorizontalAlignment = HorizontalAlignment.Stretch;
            var field = new StackPanel { Spacing = 3, Children = { Text("label", $"{decks} deck{(decks == 1 ? "" : "s")}"), box } };
            Grid.SetColumn(field, index % 3);
            Grid.SetRow(field, index / 3);
            grid.Children.Add(field);
        }
        panel.Children.Add(grid);
    }

    void BuildInsurance(StackPanel panel)
    {
        var row = SegmentRow();
        var never = Segment(row, "Never", "Insurance: Never", () => Set(c => c with { InsuranceAt = null }));
        var at = Segment(row, "At a count", "Insurance: At a count", () => Set(c => c with { InsuranceAt = c.InsuranceAt ?? 3 }));
        var box = NumberBox("Insurance count", () => draft.InsuranceAt ?? 0, value =>
        {
            if (draft.InsuranceAt != null) draft = draft with { InsuranceAt = value };
        });
        var threshold = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { box, new TextBlock { Text = "or higher", VerticalAlignment = VerticalAlignment.Center } }
        };
        panel.Children.AddRange([Segments(row), threshold, Text("dim", "Used only when the player uses deviations.")]);
        shows.Add(() =>
        {
            never.IsChecked = draft.InsuranceAt == null;
            at.IsChecked = draft.InsuranceAt != null;
            threshold.IsVisible = draft.InsuranceAt != null;
        });
    }

    /// <summary>A whole-number box. It applies as it is typed, and one visit to the box is one Undo step.</summary>
    TextBox NumberBox(string name, Func<int> get, Action<int> set)
    {
        var box = new TextBox();
        AutomationProperties.SetName(box, name);
        box.TextChanging += (_, _) =>
        {
            if (box.IsFocused && int.TryParse(box.Text, out var value) && value != get()) Change(() => set(value), box);
        };
        box.LostFocus += (_, _) =>
        {
            EndTyping();
            box.Text = get().ToString();
        };
        shows.Add(() => { if (!box.IsFocused) box.Text = get().ToString(); });
        return box;
    }

    StackPanel Menu<T>(string label, (string Label, T Value)[] options, Func<T> get, Action<T> set)
    {
        var box = new ComboBox
        {
            ItemsSource = options.Select(o => o.Label).ToArray(), Width = double.NaN,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(box, label);
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedIndex >= 0 && !EqualityComparer<T>.Default.Equals(options[box.SelectedIndex].Value, get()))
                set(options[box.SelectedIndex].Value);
        };
        shows.Add(() => box.SelectedIndex = Array.FindIndex(options, o => EqualityComparer<T>.Default.Equals(o.Value, get())));
        return new() { Spacing = 3, Children = { Text("label", label), box } };
    }

    static string Signed(long value) => value > 0 ? $"+{value}" : value < 0 ? $"−{-value}" : "0";
}

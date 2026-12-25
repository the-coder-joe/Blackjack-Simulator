using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Blackjack.Application;

namespace Blackjack.Desktop.Views.Setup;

/// <summary>What an editor shows on one square. Colour is a style class in EditorStyles; Name is read aloud.</summary>
public sealed record ChartCell(string Text, string Colour, bool Marked, string Name, bool Outlined = false);

/// <summary>
/// The hand by dealer card grid shared by the chart editors: tabs, cursor, selection and painting strokes.
/// It only knows coordinates. The editor says what each square shows through Describe and calls Refresh.
/// </summary>
public sealed class ChartGrid : UserControl
{
    static readonly int[] Upcards = [2, 3, 4, 5, 6, 7, 8, 9, 10, 1];
    static readonly (HandKind Hand, string Label, int[] Rows)[] Hands =
    [
        (HandKind.Hard, "Hard", [.. Enumerable.Range(4, 17)]),
        (HandKind.Soft, "Soft", [.. Enumerable.Range(12, 9)]),
        (HandKind.Pair, "Pairs", Upcards)
    ];
    enum Drag { None, Select, Paint }

    readonly Func<StrategySquare, ChartCell> describe;
    readonly Board board;
    readonly Dictionary<HandKind, RadioButton> tabs = [];
    Drag drag;
    bool painting, keyHeld;
    (int Row, int Column) anchor, cursor;
    Point last;

    public ChartGrid(Func<StrategySquare, ChartCell> describe)
    {
        this.describe = describe;
        board = new(this);
        var segment = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        foreach (var (hand, label, _) in Hands)
        {
            var tab = new RadioButton { Content = label, Classes = { "segment" } };
            AutomationProperties.SetName(tab, label);
            tab.IsCheckedChanged += (_, _) => { if (tab.IsChecked == true) Show(hand); };
            tabs.Add(hand, tab);
            segment.Children.Add(tab);
        }
        Tools.Children.Add(new Border { Child = segment, Classes = { "segments" } });
        var bar = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 12 };
        bar.Children.Add(Tools);
        Grid.SetColumn(EndTools, 1);
        bar.Children.Add(EndTools);
        var page = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        DockPanel.SetDock(Notice, Dock.Top);
        DockPanel.SetDock(Legend, Dock.Bottom);
        page.Children.Add(bar);
        page.Children.Add(Notice);
        page.Children.Add(Legend);
        page.Children.Add(board);
        Content = page;
        tabs[HandKind.Hard].IsChecked = true;
    }

    /// <summary>The row above the grid. The tabs come first; editors add their own controls after them.</summary>
    public WrapPanel Tools { get; } = new() { ItemSpacing = 12, LineSpacing = 6 };
    /// <summary>Room for a message between the tools and the grid.</summary>
    public ContentControl Notice { get; } = new() { IsVisible = false };
    public StackPanel EndTools { get; } = new()
        { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Top };
    public WrapPanel Legend { get; } = new()
        { ItemSpacing = 13, LineSpacing = 3, HorizontalAlignment = HorizontalAlignment.Center };

    /// <summary>The cursor or selection moved, including to another tab. A stroke reports through Stroked alone, so
    /// an editor updates once for each move; CursorSquare is already current then.</summary>
    public event Action? SelectionChanged;
    public event Action? StrokeStarted;
    /// <summary>Squares the brush has just crossed, in order. Raised between StrokeStarted and StrokeEnded.</summary>
    public event Action<IReadOnlyList<StrategySquare>>? Stroked;
    public event Action? StrokeEnded;
    /// <summary>Enter or Space on a square while not painting.</summary>
    public event Action? Activated;

    public HandKind Hand { get; private set; }
    int[] Rows => Hands[(int)Hand].Rows;
    StrategySquare At((int Row, int Column) cell) => new(Hand, Rows[cell.Row], Upcards[cell.Column]);
    public StrategySquare CursorSquare => At(cursor);
    public bool MultiSelect { get; set; } = true;

    public IReadOnlyList<StrategySquare> Selection =>
    [
        .. from row in Enumerable.Range(Math.Min(anchor.Row, cursor.Row), Math.Abs(anchor.Row - cursor.Row) + 1)
           from column in Enumerable.Range(Math.Min(anchor.Column, cursor.Column), Math.Abs(anchor.Column - cursor.Column) + 1)
           select At((row, column))
    ];

    /// <summary>While on, pressing and dragging reports strokes instead of selecting.</summary>
    public bool Painting
    {
        get => painting;
        set
        {
            EndDrag();
            painting = value;
            anchor = cursor;
            board.SetCursorShape(value);
            UpdateSelection();
        }
    }

    /// <summary>The visible control for a square of the shown hand.</summary>
    public ChartSquare SquareFor(StrategySquare square) => board.Squares[Index(square)];

    int Index(StrategySquare square) => Array.IndexOf(Rows, square.Row) * 10 + Array.IndexOf(Upcards, square.Upcard);

    public void Select(StrategySquare square)
    {
        if (square.Hand != Hand) tabs[square.Hand].IsChecked = true;
        Move((Array.IndexOf(Rows, square.Row), Array.IndexOf(Upcards, square.Upcard)), extend: false);
    }

    public void FocusCursor(NavigationMethod method = NavigationMethod.Unspecified) =>
        board.Squares[cursor.Row * 10 + cursor.Column].Focus(method);

    /// <summary>Asks the editor again for every visible square. Only squares that differ are redrawn.</summary>
    public void Refresh()
    {
        for (var row = 0; row < Rows.Length; row++)
            for (var column = 0; column < 10; column++)
                board.Squares[row * 10 + column].Show(At((row, column)), describe(At((row, column))));
    }

    /// <summary>The same for squares of the shown hand that are known to be the only ones affected.</summary>
    public void Refresh(IReadOnlyList<StrategySquare> squares)
    {
        foreach (var square in squares)
            if (square.Hand == Hand) SquareFor(square).Show(square, describe(square));
    }

    void Show(HandKind hand)
    {
        EndDrag();
        Hand = hand;
        anchor = cursor = default;
        board.ShowRows(hand, Rows);
        Refresh();
        UpdateSelection();
        SelectionChanged?.Invoke();
    }

    void Move((int Row, int Column) cell, bool extend)
    {
        cursor = cell;
        if (!extend) anchor = cell;
        UpdateSelection();
        SelectionChanged?.Invoke();
    }

    void UpdateSelection()
    {
        for (var row = 0; row < Rows.Length; row++)
            for (var column = 0; column < 10; column++)
            {
                var square = board.Squares[row * 10 + column];
                square.IsSelected = row >= Math.Min(anchor.Row, cursor.Row) && row <= Math.Max(anchor.Row, cursor.Row) &&
                    column >= Math.Min(anchor.Column, cursor.Column) && column <= Math.Max(anchor.Column, cursor.Column);
                KeyboardNavigation.SetIsTabStop(square, (row, column) == cursor);
            }
    }

    void Stroke(IReadOnlyList<StrategySquare> squares)
    {
        anchor = cursor;
        UpdateSelection();
        Stroked?.Invoke(squares);
    }

    void Activate(ChartSquare square)
    {
        Select(square.Square);
        if (painting)
        {
            StrokeStarted?.Invoke();
            Stroke([square.Square]);
            StrokeEnded?.Invoke();
        }
        else Activated?.Invoke();
    }

    void PressPointer(PointerPressedEventArgs e)
    {
        var point = e.GetCurrentPoint(board);
        if (drag != Drag.None || !point.Properties.IsLeftButtonPressed || board.CellAt(point.Position) is not { } cell) return;
        e.Handled = true;
        e.Pointer.Capture(board);
        var extend = !painting && MultiSelect && e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        Move(cell, extend);
        FocusCursor(NavigationMethod.Pointer);
        last = point.Position;
        if (painting)
        {
            drag = Drag.Paint;
            StrokeStarted?.Invoke();
            Stroke([At(cell)]);
        }
        else if (MultiSelect) drag = Drag.Select;
    }

    void Follow(PointerEventArgs e)
    {
        if (drag == Drag.Select)
        {
            var cell = board.NearestCell(e.GetPosition(board));
            if (cell == cursor) return;
            Move(cell, extend: true);
            FocusCursor(NavigationMethod.Pointer);
        }
        else if (drag == Drag.Paint)
        {
            // Walk the whole path since the last event, so a fast drag leaves no square out.
            var crossed = new List<(int, int)>();
            foreach (var next in e.GetIntermediatePoints(board).Select(point => point.Position))
            {
                var steps = Math.Max(1, (int)Math.Ceiling(Point.Distance(last, next) / 2));
                for (var step = 1; step <= steps; step++)
                    if (board.CellAt(last + (next - last) * ((double)step / steps)) is { } cell && cell != cursor)
                    {
                        cursor = cell;
                        crossed.Add(cell);
                    }
                last = next;
            }
            if (crossed.Count == 0) return;
            Stroke([.. crossed.Select(At)]);
            FocusCursor(NavigationMethod.Pointer);
        }
    }

    void EndDrag()
    {
        var ended = drag;
        drag = Drag.None;
        if (ended == Drag.Paint) StrokeEnded?.Invoke();
    }

    void PressKey(KeyEventArgs e)
    {
        var (rowStep, columnStep) = e.Key switch
        {
            Key.Up => (-1, 0), Key.Down => (1, 0), Key.Left => (0, -1), Key.Right => (0, 1), _ => (0, 0)
        };
        if ((rowStep, columnStep) != (0, 0))
        {
            e.Handled = true;
            Move((Math.Clamp(cursor.Row + rowStep, 0, Rows.Length - 1), Math.Clamp(cursor.Column + columnStep, 0, 9)),
                !painting && MultiSelect && e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            FocusCursor(NavigationMethod.Directional);
        }
        else if (e.Key is Key.Enter or Key.Space)
        {
            e.Handled = true;
            // Activating moves the focus away, so the release that would end a hold never arrives here.
            if (!painting) Activated?.Invoke();
            else if (!keyHeld)
            {
                keyHeld = true;
                Activate(board.Squares[cursor.Row * 10 + cursor.Column]);
            }
        }
    }

    /// <summary>The headings and squares, laid out to fill the space without ever scrolling.</summary>
    sealed class Board : Panel
    {
        const double Gap = 3, Header = 17, Corner = 70, Widest = 760;
        readonly ChartGrid owner;
        readonly TextBlock corner = Label("You / Dealer", "corner");
        readonly TextBlock[] columns = [.. Upcards.Select(card => Label(card == 1 ? "A" : card.ToString(), "column"))];
        readonly TextBlock[] rows = [.. Enumerable.Range(0, 17).Select(_ => Label("", "row"))];
        public ChartSquare[] Squares { get; }
        int count;
        double left, cellWidth, cellHeight;

        public Board(ChartGrid owner)
        {
            this.owner = owner;
            Background = Brushes.Transparent;
            Squares = [.. Enumerable.Range(0, 170).Select(_ => new ChartSquare(owner))];
            Children.Add(corner);
            Children.AddRange(columns);
            Children.AddRange(rows);
            Children.AddRange(Squares);
        }

        static TextBlock Label(string text, string style) => new() { Text = text, Classes = { "axis", style } };

        public void SetCursorShape(bool painting)
        {
            var shape = new Cursor(painting ? StandardCursorType.Cross : StandardCursorType.Hand);
            foreach (var square in Squares) square.Cursor = shape;
        }

        public void ShowRows(HandKind hand, int[] values)
        {
            count = values.Length;
            for (var row = 0; row < rows.Length; row++)
            {
                rows[row].IsVisible = row < count;
                if (row < count) rows[row].Text = RowLabel(hand, values[row]);
                for (var column = 0; column < 10; column++) Squares[row * 10 + column].IsVisible = row < count;
            }
            AutomationProperties.SetName(this, $"{Hands[(int)hand].Label} hands against the dealer card");
            InvalidateMeasure();
        }

        static string RowLabel(HandKind hand, int row) => hand switch
        {
            HandKind.Hard => row.ToString(),
            HandKind.Soft => row == 12 ? "A,A 12" : $"A,{row - 11} {row}",
            _ => row == 1 ? "A,A" : $"{row},{row}"
        };

        protected override Size MeasureOverride(Size available)
        {
            foreach (var child in Children) child.Measure(Size.Infinity);
            return default;
        }

        protected override Size ArrangeOverride(Size size)
        {
            var width = Math.Min(Widest, size.Width);
            left = (size.Width - width) / 2;
            cellWidth = Math.Max(0, (width - Corner - 12 * Gap) / 10);
            cellHeight = Math.Clamp((size.Height - 20 - (count + 2) * Gap) / count, 17, 40);
            void Place(Control control, double x, double y, double w, double h)
            {
                var text = control.DesiredSize.Height;
                control.Arrange(new(x, y + (h - text) / 2, w, text));
            }
            Place(corner, left + Gap, Gap, Corner - 5, Header);
            for (var column = 0; column < 10; column++) Place(columns[column], X(column), Gap, cellWidth, Header);
            for (var row = 0; row < count; row++)
            {
                Place(rows[row], left + Gap, Y(row), Corner - 5, cellHeight);
                for (var column = 0; column < 10; column++)
                    Squares[row * 10 + column].Arrange(new(X(column), Y(row), cellWidth, cellHeight));
            }
            return size;
        }

        double X(int column) => left + 2 * Gap + Corner + column * (cellWidth + Gap);
        double Y(int row) => Header + 2 * Gap + row * (cellHeight + Gap);

        public (int, int)? CellAt(Point point)
        {
            var cell = NearestCell(point);
            var (row, column) = cell;
            return new Rect(X(column), Y(row), cellWidth, cellHeight).Contains(point) ? cell : null;
        }

        public (int Row, int Column) NearestCell(Point point) => (
            Math.Clamp((int)Math.Floor((point.Y - Y(0)) / (cellHeight + Gap)), 0, count - 1),
            Math.Clamp((int)Math.Floor((point.X - X(0)) / (cellWidth + Gap)), 0, 9));

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            owner.PressPointer(e);
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            owner.Follow(e);
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            owner.Follow(e);
            owner.EndDrag();
            e.Pointer.Capture(null);
        }

        // Also reached when another window takes the pointer, so a stroke never stays open.
        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            owner.EndDrag();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            owner.PressKey(e);
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            base.OnKeyUp(e);
            if (e.Key is Key.Enter or Key.Space) owner.keyHeld = false;
        }
    }

    internal void ActivateFromAutomation(ChartSquare square) => Activate(square);
    internal void SelectFromAutomation(ChartSquare square, bool extend) =>
        Move((Array.IndexOf(Rows, square.Square.Row), Array.IndexOf(Upcards, square.Square.Upcard)), extend && MultiSelect);
}

/// <summary>One square. It draws itself, so changing it costs a single redraw.</summary>
public sealed class ChartSquare : TemplatedControl
{
    static readonly IBrush Hover = Palette.FeltHover;
    static readonly Pen Halo = new(Palette.FeltRingGap, 2), Ring = new(Palette.FeltRing, 2);
    static readonly Pen MarkEdge = new(Palette.MarkEdge, 1);
    readonly ChartGrid grid;
    bool selected;

    static ChartSquare() => AffectsRender<ChartSquare>(BackgroundProperty, ForegroundProperty, IsFocusedProperty, IsPointerOverProperty);

    internal ChartSquare(ChartGrid grid)
    {
        this.grid = grid;
        Focusable = true;
        // The selection ring is drawn just outside the square.
        ClipToBounds = false;
        Cursor = new(StandardCursorType.Hand);
        FontFamily = new("Segoe UI");
    }

    public StrategySquare Square { get; private set; }
    public ChartCell? Cell { get; private set; }

    public bool IsSelected
    {
        get => selected;
        set
        {
            if (selected == value) return;
            selected = value;
            ZIndex = value ? 1 : 0;
            InvalidateVisual();
        }
    }

    internal void Show(StrategySquare square, ChartCell cell)
    {
        Square = square;
        if (Cell == cell) return;
        if (Cell?.Colour != cell.Colour)
        {
            if (Cell != null) Classes.Remove(Cell.Colour);
            Classes.Add(cell.Colour);
        }
        Cell = cell;
        AutomationProperties.SetName(this, cell.Name);
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        if (Cell == null) return;
        var bounds = new Rect(Bounds.Size);
        context.DrawRectangle(Background, null, bounds, 6, 6);
        if (IsPointerOver) context.DrawRectangle(Hover, null, bounds, 6, 6);
        if (selected)
        {
            context.DrawRectangle(null, Halo, bounds.Inflate(1), 7, 7);
            context.DrawRectangle(null, Ring, bounds.Inflate(3), 9, 9);
        }
        // Tells the keyboard cursor apart inside a larger selection.
        if (Classes.Contains(":focus-visible")) context.DrawRectangle(null, Ring, bounds.Deflate(2), 4, 4);
        if (Cell.Outlined)
        {
            // At full strength the outline glares on a dark page.
            using var soften = context.PushOpacity(Palette.Dark ? .55 : 1);
            context.DrawRectangle(null, new Pen(Foreground, 1.5), bounds.Deflate(2.75), 4, 4);
        }
        var text = new FormattedText(Cell.Text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(FontFamily, weight: Cell.Colour == "a-F" ? FontWeight.SemiBold : FontWeight.Bold),
            Cell.Outlined ? 11 : 12, Foreground);
        context.DrawText(text, new((bounds.Width - text.Width) / 2, (bounds.Height - text.Height) / 2));
        if (Cell.Marked) context.DrawEllipse(Brushes.White, MarkEdge, new Point(bounds.Width - 6.5, 6.5), 3, 3);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    sealed class Peer(ChartSquare owner) : ControlAutomationPeer(owner), IInvokeProvider, ISelectionItemProvider
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.DataItem;
        protected override bool IsControlElementCore() => true;
        protected override bool IsContentElementCore() => true;
        public void Invoke() => owner.grid.ActivateFromAutomation(owner);
        public bool IsSelected => owner.IsSelected;
        public ISelectionProvider? SelectionContainer => null;
        public void Select() => owner.grid.SelectFromAutomation(owner, false);
        public void AddToSelection() => owner.grid.SelectFromAutomation(owner, true);
        public void RemoveFromSelection() { }
    }
}

using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Blackjack.Application;

namespace Blackjack.Desktop.Views.Setup;

public sealed partial class SetupView
{
    static readonly IBrush Muted = Brush.Parse("#526860");
    static readonly IBrush Line = Brush.Parse("#dce7e0");
    static readonly IBrush Loss = Brush.Parse("#a74234");

    static TextBlock Small(string text = "") => new()
    {
        Text = text, Foreground = Muted, FontSize = 12, LineHeight = 17,
        VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap
    };

    static TextBlock Heading(string text) => new()
    {
        Text = text, FontWeight = FontWeight.Bold, FontSize = 14, LineHeight = 20
    };

    static Button ActionButton(string text, string? name = null, string? style = null)
    {
        var button = new Button { Content = text };
        AutomationProperties.SetName(button, name ?? text);
        if (style != null) button.Classes.Add(style);
        return button;
    }

    internal static void SetSelected(Button button, bool selected)
    {
        button.Classes.Set("selected", selected);
        AutomationProperties.SetItemStatus(button, selected ? "Selected" : "");
    }

    static void Add(Grid grid, Control child, int column = 0, int row = 0)
    {
        Grid.SetColumn(child, column);
        Grid.SetRow(child, row);
        grid.Children.Add(child);
    }

    static StackPanel Card(Panel parent, string? title = null)
    {
        var panel = new StackPanel { Spacing = 8 };
        if (title != null) panel.Children.Add(Heading(title));
        parent.Children.Add(new Border
        {
            Child = panel, BorderBrush = Line, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(11), Padding = new Thickness(13, 11)
        });
        return panel;
    }

    static StackPanel Advanced(Panel parent, string name)
    {
        var card = Card(parent);
        var button = ActionButton("▶  Advanced", name, "disclosure");
        var group = new StackPanel { Spacing = 8, IsVisible = false };
        AutomationProperties.SetItemStatus(button, "Collapsed");
        button.Click += (_, _) => group.IsVisible = !group.IsVisible;
        group.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty)
            {
                button.Content = group.IsVisible ? "▼  Advanced" : "▶  Advanced";
                AutomationProperties.SetItemStatus(button, group.IsVisible ? "Expanded" : "Collapsed");
            }
        };
        card.Children.Add(button);
        card.Children.Add(group);
        ((Border)card.Parent!).MinHeight = 52;
        return group;
    }

    static Grid Row(Panel parent, string label, Control control)
    {
        var grid = new Grid { ColumnDefinitions = new("112,*"), ColumnSpacing = 8, MinHeight = 31 };
        Add(grid, Small(label));
        Add(grid, control, 1);
        parent.Children.Add(grid);
        return grid;
    }

    Grid Editor(SetupInput input, string label, SetupField? field = null, Control? hint = null)
    {
        var box = new TextBox();
        if (input is SetupInput.Seed or SetupInput.Amount) box.Width = 130;
        AutomationProperties.SetName(box, label);
        inputs[input] = box;
        if (field != null) fields[field.Value] = box;
        box.TextChanging += (_, _) => { if (!updating) model.SetText(input, box.Text ?? ""); };
        var grid = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 8 };
        Add(grid, box);
        var error = Small();
        error.Foreground = Loss;
        Add(grid, error, 1);
        if (hint != null) Add(grid, hint, 1);
        refresh.Add(() =>
        {
            var text = model.Text(input);
            if (!box.IsFocused && box.Text != text) box.Text = text;
            var message = model.InputError(input) ?? model.Problems.FirstOrDefault(p =>
                p.Input == null && field != null && p.Issue.Field == field && p.Issue.Severity == SetupSeverity.Error)?.Issue.Message;
            error.Text = message;
            error.IsVisible = message != null;
            box.Classes.Set("invalid", message != null);
            if (hint != null) hint.IsVisible = message == null;
        });
        return grid;
    }

    Grid Typed(Panel parent, string label, SetupInput input, SetupField? field = null, Control? hint = null)
        => Row(parent, label, Editor(input, label, field, hint));

    ComboBox Menu<T>(string name, double width, (string Label, T Value)[] options, Func<T> get, Action<T> set, SetupField? field = null)
    {
        var box = new ComboBox { ItemsSource = options.Select(x => x.Label).ToArray(), Width = width };
        AutomationProperties.SetName(box, name);
        if (field != null) fields[field.Value] = box;
        box.SelectionChanged += (_, _) =>
        {
            if (!updating && box.SelectedIndex >= 0) set(options[box.SelectedIndex].Value);
        };
        refresh.Add(() => box.SelectedIndex = Array.FindIndex(options, x => EqualityComparer<T>.Default.Equals(x.Value, get())));
        return box;
    }

    Control Choice<T>(string name, (string Label, T Value)[] options, Func<T> get, Action<T> set, SetupField? field = null)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        foreach (var option in options)
        {
            var button = ActionButton(option.Label, $"{name}: {option.Label}", "segment");
            bool Selected() => EqualityComparer<T>.Default.Equals(option.Value, get());
            button.Click += (_, _) => { if (!Selected()) set(option.Value); };
            refresh.Add(() => SetSelected(button, Selected()));
            panel.Children.Add(button);
            if (field != null) fields.TryAdd(field.Value, button);
        }
        return new Border
        {
            Child = panel, HorizontalAlignment = name == "Amount" ? HorizontalAlignment.Stretch : HorizontalAlignment.Left,
            Background = Brush.Parse("#edf3ef"), BorderBrush = Line, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8), Padding = new Thickness(2)
        };
    }

    CheckBox Toggle(string name, Func<bool> get, Action<bool> set, SetupField? field = null)
    {
        var box = new CheckBox { Content = name };
        AutomationProperties.SetName(box, name);
        if (field != null) fields[field.Value] = box;
        box.IsCheckedChanged += (_, _) => { if (!updating) set(box.IsChecked == true); };
        refresh.Add(() => box.IsChecked = get());
        return box;
    }
}

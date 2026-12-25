using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Automation;
using Avalonia.Threading;
using Avalonia.Layout;
using Blackjack.Desktop.Views.Setup;

namespace Blackjack.Desktop.Views;

public partial class Workbench
{
    SetupViewModel setup = null!;
    SetupView setupView = null!;
    bool closeReady;
    bool closePending;

    void SetupGame()
    {
        setup = new(repo, root);
        var view = setupView = new SetupView(setup);
        GameSetupHost.Child = view;
        view.OpenResultRequested += (id, player, limits, names) => Guard(async () =>
        {
            SetResultsVisible(true);
            await SelectResultsRun(id, player, limits, names);
        });
        Closing += async (_, e) =>
        {
            if (closeReady) return;
            e.Cancel = true;
            if (closePending) return;
            closePending = true;
            try
            {
                // Let Avalonia finish the cancelled close before a synchronous save can re-enter Close.
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                // Both questions come before either answer takes effect, so "stay" loses nothing.
                var leaveEditor = await setupView.AskLeaveEditorAsync();
                if (leaveEditor == null) return;
                var active = setup.IsRunActive;
                var choice = 0;
                if (active && !setup.IsStopping)
                {
                    if (setup.Run.Phase == SetupRunPhase.Saving) choice = 1;
                    else if ((choice = await AskCloseRun()) == 0) return;
                }
                leaveEditor();
                if (choice == 1 || (choice == 2 && setup.Run.Phase == SetupRunPhase.Saving)) setup.StopAndSave();
                else if (choice == 2) setup.CancelAndDiscard();
                IsEnabled = false;
                await setup.RunFinished;
                if (active && setup.Run.Phase == SetupRunPhase.Failed)
                {
                    IsEnabled = true;
                    if (await Ask("Run failed", setup.Run.Error ?? "No result could be saved.",
                        [("Close anyway", 1), ("Keep open", 0)]).Answer == 0) return;
                    IsEnabled = false;
                }
                await setup.QueueEditFinished;
                await setup.SaveNowAsync();
                if (setup.HasUnsavedChanges)
                {
                    IsEnabled = true;
                    if (await Ask("Changes not saved", $"{setup.StorageProblem} Closing now loses your latest changes.",
                        [("Close anyway", 1), ("Keep open", 0)]).Answer == 0) return;
                    IsEnabled = false;
                }
                await setup.DisposeAsync();
                closeReady = true;
                Close();
            }
            catch (Exception ex)
            {
                IsEnabled = true;
                SetResultsVisible(true);
                Notice.Text = ex.Message;
            }
            finally { closePending = false; }
        };
    }

    Task<bool> LeaveEditor() => setupView.LeaveEditorAsync();

    async Task<int> AskCloseRun()
    {
        var (dialog, answer) = Ask(setup.IsQueueRunning ? "Queue running" : "Simulation running",
            setup.IsQueueRunning
                ? "What would you like to do with the current scenario? Scenarios that haven’t started stay queued."
                : "What would you like to do with the running simulation?",
            [("Stop and save", 1), ("Stop and discard", 2), ("Keep running", 0)]);
        var closingForSave = false;
        setup.Changed += OnRunChanged;
        try
        {
            await Task.WhenAny(answer, setup.RunFinished);
            if (!answer.IsCompleted) dialog.Close(setup.Run.Phase == SetupRunPhase.Failed ? 0 : 1);
            return await answer;
        }
        finally { setup.Changed -= OnRunChanged; }

        void OnRunChanged(SetupChange change)
        {
            if (!change.HasFlag(SetupChange.Run) || setup.Run.Phase != SetupRunPhase.Saving ||
                answer.IsCompleted || closingForSave) return;
            closingForSave = true;
            if (setup.IsQueueRunning) setup.StopAndSave();
            dialog.Close(1);
        }
    }

    /// <summary>The last choice is the safe one: it has the focus, and Escape or closing the dialog chooses it.</summary>
    (Window Dialog, Task<int> Answer) Ask(string title, string question, (string Label, int Result)[] choices) =>
        Ask(this, title, new TextBlock { Text = question, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
            [.. choices.Select(choice => (choice.Label, choice.Result, (string?)null))]);

    /// <summary>A question over the window. Result 0 is the safe choice: Escape or closing the dialog gives it,
    /// and it has the focus unless the body has something to fill in.</summary>
    internal static (Window Dialog, Task<int> Answer) Ask(Window owner, string title, Control body,
        (string Label, int Result, string? Style)[] choices)
    {
        var dialog = new Window
        {
            Title = title, Width = 480, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var panel = new StackPanel { Margin = new Avalonia.Thickness(18), Spacing = 16 };
        panel.Children.Add(body);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var input = body.GetSelfAndLogicalDescendants().OfType<Control>().FirstOrDefault(c => c is TextBox or ComboBox);
        if (input != null) dialog.Opened += (_, _) =>
        {
            input.Focus(Avalonia.Input.NavigationMethod.Tab);
            (input as TextBox)?.SelectAll();
        };
        foreach (var (label, result, style) in choices)
        {
            var button = new Button { Content = label, IsCancel = result == 0, IsDefault = style == "primary" };
            AutomationProperties.SetName(button, label);
            if (style != null) button.Classes.Add(style);
            button.Click += (_, _) => dialog.Close(result);
            if (result == 0 && input == null) dialog.Opened += (_, _) => button.Focus();
            buttons.Children.Add(button);
        }
        panel.Children.Add(buttons);
        dialog.Content = new UserControl { Content = panel, Classes = { "setup" } };
        if (owner is Workbench { verify: true }) KeepOffScreen(dialog);
        return (dialog, dialog.ShowDialog<int>(owner));
    }
}

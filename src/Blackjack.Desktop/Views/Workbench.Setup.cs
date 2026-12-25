using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Threading;
using Avalonia.Layout;
using Blackjack.Desktop.Views.Setup;

namespace Blackjack.Desktop.Views;

public partial class Workbench
{
    SetupViewModel setup = null!;
    bool closeReady;
    bool closePending;

    void SetupGame()
    {
        setup = new(repo, root);
        var view = new SetupView(setup);
        GameSetupHost.Child = view;
        view.OpenResultRequested += (id, player) => Guard(async () =>
        {
            SetOutlookVisible(true);
            await SelectOutlookRun(id, player);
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
                if (setup.Run.Phase == SetupRunPhase.Running)
                {
                    var choice = await AskCloseRun();
                    if (choice == 0) return;
                    if (choice == 1) setup.StopAndSave(); else setup.CancelAndDiscard();
                }
                IsEnabled = false;
                await setup.RunFinished;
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
                SetOutlookVisible(true);
                Notice.Text = ex.Message;
            }
            finally { closePending = false; }
        };
    }

    async Task<int> AskCloseRun()
    {
        var (dialog, answer) = Ask("Simulation running", "What would you like to do with the running simulation?",
            [("Save partial result", 1), ("Discard", 2), ("Keep running", 0)]);
        // The run can finish while the question is open. Its result is saved, so nothing is left to ask.
        await Task.WhenAny(answer, setup.RunFinished);
        if (!answer.IsCompleted) dialog.Close(setup.Run.Phase == SetupRunPhase.Failed ? 0 : 1);
        return await answer;
    }

    /// <summary>The last choice is the safe one: it has the focus, and Escape or closing the dialog chooses it.</summary>
    internal (Window Dialog, Task<int> Answer) Ask(string title, string question, (string Label, int Result)[] choices,
        Control? details = null)
    {
        var dialog = new Window
        {
            Title = title, Width = 480, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var panel = new StackPanel { Margin = new Avalonia.Thickness(18), Spacing = 16 };
        panel.Children.Add(new TextBlock { Text = question, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        if (details != null) panel.Children.Add(details);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var (label, result) in choices)
        {
            var button = new Button { Content = label, IsCancel = result == 0 };
            AutomationProperties.SetName(button, label);
            button.Click += (_, _) => dialog.Close(result);
            if (result == 0) dialog.Opened += (_, _) => button.Focus();
            buttons.Children.Add(button);
        }
        panel.Children.Add(buttons);
        dialog.Content = new UserControl { Content = panel, Classes = { "setup" } };
        if (verify) KeepOffScreen(dialog);
        return (dialog, dialog.ShowDialog<int>(this));
    }
}

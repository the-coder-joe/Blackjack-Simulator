using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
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
                if (setup.Run.Phase == SetupRunPhase.Running)
                {
                    var choice = await AskCloseRun();
                    if (choice == 0) return;
                    if (choice == 1) setup.StopAndSave(); else setup.CancelAndDiscard();
                    await setup.RunFinished;
                }
                else if (setup.Run.Phase == SetupRunPhase.Stopping) await setup.RunFinished;
                await setup.SaveNowAsync();
                await setup.DisposeAsync();
                closeReady = true;
                Close();
            }
            catch (Exception ex) { Notice.Text = ex.Message; }
            finally { closePending = false; }
        };
    }

    async Task<int> AskCloseRun()
    {
        var dialog = new Window { Title = "Simulation running", Width = 480, Height = 170, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var panel = new StackPanel { Margin = new Avalonia.Thickness(18), Spacing = 16 };
        panel.Children.Add(new TextBlock { Text = "What would you like to do with the running simulation?", TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var (label, result) in new[] { ("Save partial result", 1), ("Discard", 2), ("Keep running", 0) })
        {
            var button = new Button { Content = label };
            button.Click += (_, _) => dialog.Close(result);
            buttons.Children.Add(button);
        }
        panel.Children.Add(buttons); dialog.Content = panel;
        return await dialog.ShowDialog<int>(this);
    }
}

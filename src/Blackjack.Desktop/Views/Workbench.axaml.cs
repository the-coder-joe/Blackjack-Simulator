using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using Blackjack.Application;

namespace Blackjack.Desktop.Views;

public partial class Workbench : Window
{
    readonly RunRepository repo;
    readonly string root;
    readonly bool verify;
    int selection;
    Task evaluation = Task.CompletedTask;
    Func<Task>? replyGate;

    public Workbench() : this(null) { }

    private Workbench(string? verificationRoot, RunRepository? repository = null)
    {
        InitializeComponent();
        var args = Environment.GetCommandLineArgs();
        int index = Array.IndexOf(args, "--verify-results");
        int setupIndex = Array.IndexOf(args, "--verify-setup");
        verify = index >= 0 || setupIndex >= 0;
        if (setupIndex >= 0) index = setupIndex;
        root = verificationRoot ?? (verify ? Path.GetFullPath(args[index + 1]) :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BlackjackSimulator"));
        if (verify) KeepOffScreen(this);
        else Opened += (_, _) =>
        {
            // At 150% scaling a 1080p screen is shorter than the normal window.
            if (Screens.ScreenFromWindow(this) is { } screen && screen.WorkingArea.Height / screen.Scaling < Height + 32)
                WindowState = WindowState.Maximized;
        };
        Directory.CreateDirectory(root);
        repo = repository ?? new(Path.Combine(root, "runs"));
        SetupGame();
        SetupResults();
        SetupTheme();
        SetResultsVisible(true);
        // One part of the setup walkthrough on its own, for checking it without the rest.
        var strategyOnly = args.Contains("--strategy-only");
        if (verify && verificationRoot == null) Opened += async (_, _) =>
        {
            int code = 0;
            try
            {
                if (strategyOnly) await WalkthroughStrategy();
                else if (args.Contains("--players-only")) await WalkthroughPlayers();
                else if (args.Contains("--count-only")) await WalkthroughCount();
                else if (args.Contains("--queue-only")) await WalkthroughQueue();
                else if (args.Contains("--run-lock-only")) await WalkthroughRunLock();
                else if (setupIndex >= 0) await WalkthroughSetup();
                else await WalkthroughResults(args[index + 2]);
            }
            catch (Exception ex) { code = 1; File.WriteAllText(Path.Combine(root, "failure.txt"), ex.ToString()); }
            finally
            {
                setup.CancelAndDiscard();
                await setup.RunFinished;
                await setup.DisposeAsync();
                closeReady = true;
                if (Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                    desktop.Shutdown(code);
            }
        };
    }

    void SetupTheme()
    {
        var felts = Palette.Felts.Select(felt => (Felt: felt, Item: new MenuItem
        {
            Header = $"{felt.Name} felt", ToggleType = MenuItemToggleType.Radio, GroupName = "Felt"
        })).ToList();
        void Check()
        {
            (ThemeDark.IsChecked, ThemeLight.IsChecked) = (Palette.Dark, !Palette.Dark);
            foreach (var (felt, item) in felts) item.IsChecked = felt == Palette.Felt;
        }
        void Choose(bool dark, Felt felt)
        {
            Palette.Apply(dark, felt);
            Check();
            if (!verify) Guard(() => { Palette.Save(root); return Task.CompletedTask; });
        }
        foreach (var (felt, item) in felts)
        {
            ((MenuFlyout)ThemeButton.Flyout!).Items.Add(item);
            item.Click += (_, _) => Choose(Palette.Dark, felt);
        }
        Check();
        ThemeLight.Click += (_, _) => Choose(false, Palette.Felt);
        ThemeDark.Click += (_, _) => Choose(true, Palette.Felt);
    }

    // A visible test window takes the user's keyboard, and their clicks break the test.
    static void KeepOffScreen(Window window)
    {
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        var screens = window.Screens.All;
        var outside = new Avalonia.PixelPoint(screens.Max(s => s.Bounds.Right) + 100, screens.Min(s => s.Bounds.Y));
        window.Position = outside;
        // Windows can pull a new window back onto a screen as it opens.
        window.Opened += (_, _) => window.Position = outside;
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
    }

    async void Guard(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) { Notice.Text = ex.Message; results.Invalidate(ex.Message); }
    }

    async Task OpenResultFile()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new() { Title = "Open result file", AllowMultiple = false });
        if (files.FirstOrDefault()?.TryGetLocalPath() is not string path) return;
        RunSummary summary;
        try { summary = await repo.ImportAsync(path); }
        catch (Exception error) when (error is InvalidDataException or NotSupportedException)
        {
            throw new InvalidOperationException(error is NotSupportedException
                ? "This result file was made by a different version of Blackjack Simulator."
                : "This isn't a Blackjack Simulator result file, or the file is damaged.", error);
        }
        SetResultsVisible(true);
        await SelectResultsRun(summary.Run.RunId);
    }
}

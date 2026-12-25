using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Blackjack.Desktop.Views;

namespace Blackjack.Desktop;

public partial class App : Avalonia.Application
{
    private FileStream? dataFolderLock;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var args = Environment.GetCommandLineArgs();
            var folder = Path.Combine(Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData), "BlackjackSimulator");
            if (args.Any(arg => arg.StartsWith("--verify-", StringComparison.Ordinal)))
                Palette.Apply(args.Contains("--dark"), Palette.Felts.FirstOrDefault(felt => args.Contains("--" + felt.Name.ToLowerInvariant())));
            else Palette.Load(folder);
            if (args.Contains("--prototype"))
                desktop.MainWindow = new MainWindow();
            else if (!args.Skip(1).Any(arg => arg.StartsWith("--verify-", StringComparison.Ordinal)) &&
                !DataFolderLock.TryAcquire(folder, out dataFolderLock))
                desktop.MainWindow = AlreadyOpenWindow();
            else
            {
                desktop.Exit += (_, _) => dataFolderLock?.Dispose();
                desktop.MainWindow = new Workbench();
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static Window AlreadyOpenWindow()
    {
        var close = new Button { Content = "Close", HorizontalAlignment = HorizontalAlignment.Right, IsCancel = true };
        var window = new Window
        {
            Title = "Blackjack Simulator",
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = new StackPanel
            {
                Margin = new Thickness(24),
                Spacing = 16,
                Children = { new TextBlock { Text = "Blackjack Simulator is already open." }, close }
            }
        };
        close.Click += (_, _) => window.Close();
        return window;
    }
}

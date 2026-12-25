using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Blackjack.Desktop.Views;

namespace Blackjack.Desktop;

public partial class App : Avalonia.Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var args = Environment.GetCommandLineArgs();
            desktop.MainWindow = args.Contains("--prototype") || args.Contains("--verify-prototype")
                ? new MainWindow() : new Workbench();
        }

        base.OnFrameworkInitializationCompleted();
    }
}

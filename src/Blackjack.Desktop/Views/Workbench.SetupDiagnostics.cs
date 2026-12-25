using Avalonia;
using Avalonia.Media.Imaging;
using Blackjack.Application;
using Blackjack.Desktop.Views.Setup;

namespace Blackjack.Desktop.Views;

public partial class Workbench
{
    async Task WalkthroughSetup()
    {
        var log = Path.Combine(root, "setup-walkthrough.txt");
        File.WriteAllText(log, "");
        void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
            File.AppendAllText(log, message + Environment.NewLine);
        }
        async Task Capture(string name)
        {
            await Task.Delay(150);
            using var bitmap = new RenderTargetBitmap(PixelSize.FromSize(ClientSize, 1));
            bitmap.Render(this);
            bitmap.Save(Path.Combine(root, name), PngBitmapEncoderOptions.Default);
        }
        await SetupStateChecks.RunAsync(Path.Combine(root, "state-checks"));
        Check(true, "Setup state checks passed");
        var view = (SetupView)GameSetupHost.Child!;
        ShowGameSetup.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        foreach (var (width, height) in new[] { (1210, 830), (1010, 680) })
        {
            Width = width; Height = height;
            foreach (var section in new[] { SetupSection.Players, SetupSection.Table, SetupSection.Run })
            {
                view.DiagnosticSelect(section);
                await Capture($"{width}x{height}-{section.ToString().ToLowerInvariant()}.png");
            }
        }
        view.DiagnosticSelect(SetupSection.Table);
        var cut = view.DiagnosticInput(SetupInput.Cut);
        cut.Focus(); cut.Text = "invalid";
        await Task.Delay(100);
        view.DiagnosticRun();
        Check(!setup.CanRun && view.DiagnosticProblemsOpen, "Invalid cut blocks Run and opens problems");
        await Capture("invalid.png");
        view.DiagnosticNavigateFirst();
        Check(cut.IsFocused, "Problem navigation focuses cut");
        cut.Text = "78";
        await Task.Delay(100);
        Check(setup.CanRun, "Valid cut restores Run");
        await setup.SaveNowAsync();
        throw new InvalidOperationException("Setup walkthrough is incomplete: run, result, and close-prompt cases are not yet covered.");
    }
}

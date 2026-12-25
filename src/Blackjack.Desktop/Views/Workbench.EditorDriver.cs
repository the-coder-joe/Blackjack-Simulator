using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;

namespace Blackjack.Desktop.Views;

public partial class Workbench
{
    /// <summary>Drives the real window for an editor walkthrough and logs each check.</summary>
    sealed class EditorDriver
    {
        readonly Workbench app;
        readonly string part, log;
        int failures;

        public EditorDriver(Workbench app, string part)
        {
            this.app = app;
            this.part = part;
            log = Path.Combine(app.root, $"{part}-walkthrough.txt");
            File.WriteAllText(log, "");
            Lifetime = Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime ??
                throw new InvalidOperationException("The walkthrough needs the desktop application.");
        }

        public IClassicDesktopStyleApplicationLifetime Lifetime { get; }

        public void Note(string line) => File.AppendAllText(log, line + Environment.NewLine);

        public void Check(bool ok, string message)
        {
            Note((ok ? "PASS " : "FAIL ") + message);
            if (!ok) failures++;
        }

        public void Finish()
        {
            Note($"{failures} failures");
            if (failures > 0) throw new InvalidOperationException($"{failures} {part} checks failed. See {log}");
        }

        public Window? Dialog(Window owner) => Lifetime.Windows.FirstOrDefault(w => w.Owner == owner);
        public Control Named(string name, Window? window = null) => Find<Control>(window ?? app, name);
        public bool Shown(string name) => app.GetVisualDescendants().OfType<Control>()
            .Any(c => c.IsEffectivelyVisible && AutomationProperties.GetName(c) == name);
        public bool Says(string text, Window? window = null) => (window ?? app).GetVisualDescendants().OfType<TextBlock>()
            .Any(t => t.IsEffectivelyVisible && t.Text == text);
        public bool Checked(string name) => ((ToggleButton)Named(name)).IsChecked == true;
        public Control? Focused() => app.FocusManager?.GetFocusedElement() as Control;

        public async Task ClickOn(Control control, Window? window = null, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            var top = window ?? app;
            control.BringIntoView();
            top.UpdateLayout();
            await Rendered(top);
            if (!control.IsEffectivelyEnabled || !control.IsEffectivelyVisible)
                throw new InvalidOperationException($"Cannot click {AutomationProperties.GetName(control)}");
            var at = Centre(control, top);
            Send.Pointer(top, RawPointerEventType.Move, at, modifiers);
            Send.Pointer(top, RawPointerEventType.LeftButtonDown, at, modifiers | Held);
            Send.Pointer(top, RawPointerEventType.LeftButtonUp, at, modifiers);
            await Settle();
        }

        public Task Click(string name, Window? window = null) => ClickOn(Named(name, window), window);

        public async Task Key(Avalonia.Input.Key key, RawInputModifiers modifiers = RawInputModifiers.None, Window? window = null)
        {
            Send.Key(window ?? app, key, modifiers);
            await Settle();
        }

        public async Task Drag(params Point[] path)
        {
            await Rendered(app);
            Send.Pointer(app, RawPointerEventType.Move, path[0]);
            Send.Pointer(app, RawPointerEventType.LeftButtonDown, path[0], Held);
            foreach (var point in path[1..]) Send.Pointer(app, RawPointerEventType.Move, point, Held);
            Send.Pointer(app, RawPointerEventType.LeftButtonUp, path[^1]);
            await Settle();
        }

        public async Task Answer(string choice, Window? window = null)
        {
            var owner = window ?? app;
            await WaitForResults(() => Dialog(owner) != null);
            await Settle();
            var dialog = Dialog(owner)!;
            await Click(choice, dialog);
            await WaitForResults(() => !Lifetime.Windows.Contains(dialog));
            await Settle();
        }

        public async Task Closed()
        {
            await WaitForResults(() => app.setupView.OpenedEditor == null);
            await Settle();
        }

        public async Task Section(string name, Func<Task> body)
        {
            Note("== " + name);
            try { await body(); }
            catch (Exception error) { Check(false, $"{name}: {error.Message}{Environment.NewLine}{error.StackTrace}"); }
            // Leave nothing behind for the next section.
            foreach (var dialog in Lifetime.Windows.Where(w => w.Owner == app).ToArray()) dialog.Close(0);
            await Settle();
            if (app.setupView.OpenedEditor != null)
            {
                var leaving = app.setupView.LeaveEditorAsync();
                await Settle();
                if (Dialog(app) != null) await Answer("Discard changes");
                await leaving;
            }
        }

        public void Shoot(Window window, string state)
        {
            window.UpdateLayout();
            var size = new PixelSize((int)Math.Round(window.ClientSize.Width), (int)Math.Round(window.ClientSize.Height));
            using var bitmap = new RenderTargetBitmap(size);
            bitmap.Render(window);
            bitmap.Save(Path.Combine(app.root, $"{size.Width}x{size.Height}-{part}-{state}.png"), PngBitmapEncoderOptions.Default);
        }

        public async Task Resize(int width, int height)
        {
            app.Width = width;
            app.Height = height;
            await WaitForResults(() => Math.Abs(app.ClientSize.Width - width) < 1 && Math.Abs(app.ClientSize.Height - height) < 1);
            await Task.Delay(80);
            app.UpdateLayout();
        }
    }
}

using System.Text;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;

namespace WebcamWindows.WinUI;

// The menu and dialogs check of the automated smoke test. It opens each one the way the user does, waits until it
// is laid out, closes it again and reports what it saw, so a control that fails to load (for example under Native
// AOT) shows up before a person finds it. Lines use the "Modes" prefix so the smoke script fails on any FAILED.
public sealed partial class MainWindow
{
    private async Task<bool> RunUiChecksAsync(StringBuilder report)
    {
        bool ok = true;
        void Check(string name, bool passed, string detail)
        {
            report.AppendLine($"Modes {name}: {(passed ? "ok" : "FAILED")} ({detail})");
            ok &= passed;
        }

        MenuFlyout menu = CreateMenu();
        menu.ShowAt(Root, new FlyoutShowOptions { Position = new Point(40, 40) });
        bool open = await WaitUntilAsync(() => menu.IsOpen);
        int items = menu.Items.Count;
        int layoutItems = menu.Items.OfType<MenuFlyoutSubItem>().FirstOrDefault()?.Items.Count ?? 0;
        menu.Hide();
        bool menuClosed = await WaitUntilAsync(() => !menu.IsOpen);
        Check("menu", open && menuClosed && items >= 15 && layoutItems > 0,
            $"opened {open}, closed {menuClosed}, {items} items, {layoutItems} layout entries");

        async Task<(bool Opened, bool Closed, double Height)> Probe(Func<Task> show)
        {
            Task shown = show();
            bool opened = await WaitUntilAsync(() => activeDialog is { IsLoaded: true, ActualHeight: > 0 });
            double height = activeDialog?.ActualHeight ?? 0;
            activeDialog?.Hide();
            bool closed = await WaitUntilAsync(() => shown.IsCompleted);
            return (opened, closed, height);
        }

        var shortcuts = await Probe(ShowShortcutsAsync);
        Check("dialog shortcuts", shortcuts.Opened && shortcuts.Closed, $"opened {shortcuts.Opened}, closed {shortcuts.Closed}, height {shortcuts.Height:0}");

        string diagnostics = BuildDiagnostics();
        var diagnosticsDialog = await Probe(ShowDiagnosticsAsync);
        Check("dialog diagnostics", diagnosticsDialog.Opened && diagnosticsDialog.Closed
                && System.Text.RegularExpressions.Regex.IsMatch(diagnostics, @"Webcam Viewer \d+\.\d+\.\d+ ") && diagnostics.Contains("Renderer: "),
            $"opened {diagnosticsDialog.Opened}, closed {diagnosticsDialog.Closed}, first line \"{diagnostics.Split('\n')[0].Trim()}\"");

        var background = await Probe(PickBackgroundAsync);
        Check("dialog background", background.Opened && background.Closed, $"opened {background.Opened}, closed {background.Closed}, height {background.Height:0}");

        // The data package is read back without touching the user's clipboard.
        var package = new DataPackage();
        package.SetText("clipboard probe");
        string text = await package.GetView().GetTextAsync();
        Check("clipboard package", text == "clipboard probe", $"read back \"{text}\"");
        return ok;
    }
}

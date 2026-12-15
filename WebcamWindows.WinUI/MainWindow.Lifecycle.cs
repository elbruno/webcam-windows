using System.Text;
using Microsoft.UI.Windowing;
using WinRT.Interop;
using Windows.Win32;
using Windows.Win32.Foundation;

namespace WebcamWindows.WinUI;

// The lifecycle check of the automated smoke test: the tray icon, its menu, hiding to the tray, the close button,
// and bringing the picture back. It reports what it saw, and the smoke script decides what is acceptable.
public sealed partial class MainWindow
{
    private static readonly TimeSpan LifecycleStep = TimeSpan.FromSeconds(15);

    private bool CamerasReleased => slots.Take(ExpectedTiles).All(slot => slot.Phase == SlotPhase.Idle);

    private static async Task<bool> WaitUntilAsync(Func<bool> condition)
    {
        long deadline = Environment.TickCount64 + (long)LifecycleStep.TotalMilliseconds;
        while (Environment.TickCount64 < deadline)
        {
            if (condition())
                return true;
            await Task.Delay(50);
        }
        return condition();
    }

    private async Task<bool> RunLifecycleAsync(StringBuilder report)
    {
        settings.MinimizeToTrayEnabled = true;
        UpdateTray();
        if (tray is not { IsRegistered: true } icon)
        {
            report.AppendLine("Tray: the notification area icon could not be added.");
            return false;
        }
        report.AppendLine("Tray: icon added");

        icon.SimulateContextMenu();
        report.AppendLine($"Tray menu: shown {icon.MenusShown} time");

        CameraSession?[] before = slots.Select(slot => slot.Session).ToArray();
        overlapped.Minimize();
        bool hidden = await WaitUntilAsync(() => !AppWindow.IsVisible && CamerasReleased);
        report.AppendLine($"Minimize: window hidden {hidden}, cameras released {CamerasReleased}");

        icon.SimulateSelect();
        bool shown = await WaitUntilAsync(() => AppWindow.IsVisible && ImagesFresh(before));
        report.AppendLine($"Tray click: window visible {AppWindow.IsVisible}, picture back {shown}, activations {icon.Activations}");

        before = slots.Select(slot => slot.Session).ToArray();
        // WM_CLOSE is what the close button sends.
        PInvoke.SendMessage(new HWND(WindowNative.GetWindowHandle(this)), PInvoke.WM_CLOSE, default, default);
        bool closedToTray = await WaitUntilAsync(() => !AppWindow.IsVisible && CamerasReleased);
        report.AppendLine($"Close button: window hidden {closedToTray}, process alive True");

        icon.SimulateSelect();
        bool again = await WaitUntilAsync(() => AppWindow.IsVisible && ImagesFresh(before));
        report.AppendLine($"Tray click again: window visible {AppWindow.IsVisible}, picture back {again}, activations {icon.Activations}");

        await Task.Delay(500);
        RefreshScene();
        await Task.Delay(300);
        AppendTileLines(report, await compositor.CaptureAsync(), "Restored tile");
        return hidden && shown && closedToTray && again;
    }

    // True once every tile shows a picture from a new camera session, not the one released when the window hid.
    private bool ImagesFresh(CameraSession?[] before)
    {
        for (int i = 0; i < ExpectedTiles; i++)
        {
            if (slots[i].Session is not { FramesCaptured: > 0 } session || ReferenceEquals(session, before[i]) || !tiles[i].HasPicture)
                return false;
        }
        return true;
    }
}

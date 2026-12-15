using Microsoft.UI.Windowing;
using WinRT.Interop;
using Windows.Win32.Foundation;

namespace WebcamWindows.WinUI;

// Minimize to tray. The icon exists while the setting is on. Hiding the window releases the cameras, because
// the cameras only run while the window can be seen, and showing it again brings them back.
public sealed partial class MainWindow
{
    private TrayIcon? tray;
    private bool restoringFromTray;

    private void UpdateTray()
    {
        if (closing)
            return;

        if (!settings.MinimizeToTrayEnabled)
        {
            tray?.Dispose();
            tray = null;
            return;
        }

        tray ??= new TrayIcon(
            new HWND(WindowNative.GetWindowHandle(this)),
            "Webcam Viewer",
            Path.Combine(AppContext.BaseDirectory, IconFileName),
            ShowFromTray,
            BuildMenu,
            action => ui.TryEnqueue(() => RunAction(action)));
        tray.Visible = true;
    }

    private void HideToTray()
    {
        // Without a notification area icon a hidden window could never be found again.
        if (tray is not { IsRegistered: true })
            return;

        AppWindow.Hide();
        tray.ShowBalloon("Webcam Viewer", "Application minimized to tray");
    }

    private void ShowFromTray()
    {
        if (closing)
            return;
        restoringFromTray = true;
        try
        {
            if (PresenterState == OverlappedPresenterState.Minimized)
                overlapped.Restore();
            AppWindow.Show();
            Activate();
        }
        finally
        {
            restoringFromTray = false;
        }
        UpdateVisibility();
    }

    private void DisposeTray()
    {
        tray?.Dispose();
        tray = null;
    }
}

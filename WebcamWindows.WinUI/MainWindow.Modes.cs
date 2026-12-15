using System.Text;
using Microsoft.UI.Windowing;
using Windows.Graphics;

namespace WebcamWindows.WinUI;

// The window modes check of the automated smoke test: borderless, always on top, full screen, fitting the window
// to the picture and remembering the window size. Each line says what was measured, and the run fails if any
// line says FAILED.
public sealed partial class MainWindow
{
    private static bool Near(SizeInt32 a, SizeInt32 b, int tolerance = 2) =>
        Math.Abs(a.Width - b.Width) <= tolerance && Math.Abs(a.Height - b.Height) <= tolerance;

    private async Task<bool> RunModesAsync(StringBuilder report)
    {
        bool ok = true;
        void Check(string name, bool passed, string detail)
        {
            report.AppendLine($"Modes {name}: {(passed ? "ok" : "FAILED")} ({detail})");
            ok &= passed;
        }
        static string Describe(SizeInt32 size) => $"{size.Width}x{size.Height}";
        string Both()
        {
            var hwnd = new Windows.Win32.Foundation.HWND(WinRT.Interop.WindowNative.GetWindowHandle(this));
            Windows.Win32.PInvoke.GetClientRect(hwnd, out var client);
            Windows.Win32.PInvoke.GetWindowRect(hwnd, out var outer);
            nint style = Windows.Win32.PInvoke.GetWindowLongPtr(hwnd, Windows.Win32.UI.WindowsAndMessaging.WINDOW_LONG_PTR_INDEX.GWL_STYLE);
            bool caption = (style & 0xC00000) == 0xC00000;
            return $"client {Describe(AppWindow.ClientSize)}, outer {Describe(AppWindow.Size)}; win32 client {client.Width}x{client.Height}, outer {outer.Width}x{outer.Height}, caption {caption}";
        }

        SizeInt32 start = AppWindow.ClientSize;
        Check("start", PresenterState == OverlappedPresenterState.Restored && !TitleBarHidden,
            $"{Both()}, state {PresenterState}, title bar hidden {TitleBarHidden}");

        ToggleBorderless();
        await Task.Delay(300);
        Check("borderless", settings.IsBorderless && TitleBarHidden && Near(AppWindow.ClientSize, start),
            $"title bar hidden {TitleBarHidden}, {Both()}");

        ToggleTopMost();
        await Task.Delay(300);
        Check("always on top", settings.TopMost && overlapped.IsAlwaysOnTop, $"always on top {overlapped.IsAlwaysOnTop}");

        ToggleFullScreen();
        bool full = await WaitUntilAsync(() => AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen);
        await Task.Delay(300);
        SizeInt32 screen = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).OuterBounds is var bounds
            ? new SizeInt32(bounds.Width, bounds.Height)
            : default;
        Check("full screen", full && Near(AppWindow.Size, screen, 4), $"window {Describe(AppWindow.Size)}, screen {Describe(screen)}");

        ToggleFullScreen();
        bool back = await WaitUntilAsync(() => AppWindow.Presenter.Kind == AppWindowPresenterKind.Overlapped);
        await Task.Delay(500);
        Check("leave full screen", back && overlapped.IsAlwaysOnTop && TitleBarHidden && Near(AppWindow.ClientSize, start, 8),
            $"{Both()}, always on top {overlapped.IsAlwaysOnTop}, title bar hidden {TitleBarHidden}");

        ToggleBorderless();
        ToggleTopMost();
        await Task.Delay(300);
        Check("restore frame", !TitleBarHidden && !overlapped.IsAlwaysOnTop && Near(AppWindow.ClientSize, start),
            $"title bar hidden {TitleBarHidden}, always on top {overlapped.IsAlwaysOnTop}, {Both()}");

        SetClientArea(new SizeInt32(start.Width, start.Width));
        await Task.Delay(300);
        FitWindowToView();
        await Task.Delay(300);
        SizeInt32 fitted = AppWindow.ClientSize;
        double expected = AspectOf(0);
        Check("fit to picture", expected > 0 && Math.Abs((double)fitted.Width / fitted.Height - expected) < 0.02,
            $"client {Describe(fitted)}, picture aspect {expected:0.###}");

        var target = new SizeInt32(700, 420);
        SetClientArea(target);
        bool remembered = await WaitUntilAsync(() => settings.WindowWidth == AppWindow.Size.Width && settings.WindowHeight == AppWindow.Size.Height);
        Check("remember size", remembered && Near(AppWindow.ClientSize, target), $"client {Describe(AppWindow.ClientSize)}, saved {settings.WindowWidth}x{settings.WindowHeight}");

        ToggleBorderless();
        await Task.Delay(300);
        bool hidden = TitleBarHidden && Near(AppWindow.ClientSize, target);
        string hiddenDetail = Both();
        ToggleBorderless();
        await Task.Delay(300);
        Check("borderless round trip", hidden && !TitleBarHidden && Near(AppWindow.ClientSize, target),
            $"hidden: {hiddenDetail}; restored: {Both()}");

        SaveNow();
        report.AppendLine($"Modes saved client: {AppWindow.ClientSize.Width}x{AppWindow.ClientSize.Height}");
        return await RunUiChecksAsync(report) && ok;
    }
}

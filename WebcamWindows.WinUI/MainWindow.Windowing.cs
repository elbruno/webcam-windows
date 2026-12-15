using System.Reflection;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using WebcamWindows.Core;
using WinRT.Interop;
using Windows.Graphics;
using Windows.Win32;
using Windows.Win32.Foundation;

namespace WebcamWindows.WinUI;

// Window placement and presentation: remembered bounds, full screen, borderless, always on top, fitting the
// window to the picture, and the title. The window follows the settings, and the settings follow the window.
public sealed partial class MainWindow
{
    private const int DefaultClientWidth = 960;
    private const int DefaultClientHeight = 540;
    private const int MinimumRestoredWidth = 200;
    private const int MinimumRestoredHeight = 150;
    private const string IconFileName = "webcam_78357.ico";

    private bool applyingMode;
    private bool lastShown = true;
    // The presenter is created here and handed to the window, so no cast from AppWindow.Presenter is needed
    // (the cast fails under Native AOT).
    private readonly OverlappedPresenter overlapped = OverlappedPresenter.Create();
    private readonly string versionText =
        Assembly.GetExecutingAssembly().GetName().Version?.ToString(2) ?? "0.7";

    private OverlappedPresenterState? PresenterState =>
        AppWindow.Presenter.Kind == AppWindowPresenterKind.Overlapped ? overlapped.State : null;

    private bool TitleBarHidden =>
        AppWindow.TitleBar is { ExtendsContentIntoTitleBar: true, PreferredHeightOption: TitleBarHeightOption.Collapsed };

    private void InitializeWindowing()
    {
        string icon = Path.Combine(AppContext.BaseDirectory, IconFileName);
        if (File.Exists(icon))
            AppWindow.SetIcon(icon);
        AppWindow.SetPresenter(overlapped);
        ApplyTitleBar();
        AppWindow.Closing += OnAppWindowClosing;
        AppWindow.Changed += OnAppWindowChanged;
        UpdateTitle();

        if (!TryRestoreBounds())
            ResizeClient(DefaultClientWidth, DefaultClientHeight);
    }

    private double DpiScale
    {
        get
        {
            uint dpi = PInvoke.GetDpiForWindow(new HWND(WindowNative.GetWindowHandle(this)));
            return dpi == 0 ? 1 : dpi / 96.0;
        }
    }

    private void ResizeClient(int width, int height)
    {
        double scale = DpiScale;
        SetClientArea(new SizeInt32((int)Math.Round(width * scale), (int)Math.Round(height * scale)));
    }

    // AppWindow.ResizeClient assumes the standard title bar, so it is a few dozen pixels off once the title bar
    // is collapsed. This one uses the frame the window has right now.
    private void SetClientArea(SizeInt32 client)
    {
        SizeInt32 currentClient = AppWindow.ClientSize;
        SizeInt32 outer = AppWindow.Size;
        AppWindow.Resize(new SizeInt32(
            client.Width + outer.Width - currentClient.Width,
            client.Height + outer.Height - currentClient.Height));
    }

    private bool TryRestoreBounds()
    {
        if (settings is not { WindowX: { } x, WindowY: { } y, WindowWidth: { } width, WindowHeight: { } height } ||
            width < MinimumRestoredWidth || height < MinimumRestoredHeight)
        {
            return false;
        }

        var rect = new RectInt32(x, y, width, height);
        // A window saved on a monitor that is gone would open off screen.
        if (DisplayArea.GetFromRect(rect, DisplayAreaFallback.None) is null)
            return false;
        AppWindow.MoveAndResize(rect);
        return true;
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (closing || applyingMode)
            return;

        if (args.DidSizeChange || args.DidPositionChange)
            RememberBounds();
        if (args.DidVisibilityChange || args.DidPresenterChange || args.DidSizeChange)
            UpdateVisibility();
    }

    private void RememberBounds()
    {
        if (!loaded || PresenterState != OverlappedPresenterState.Restored)
            return;
        PointInt32 position = AppWindow.Position;
        SizeInt32 size = AppWindow.Size;
        if (size.Width < MinimumRestoredWidth || size.Height < MinimumRestoredHeight)
            return;
        (settings.WindowX, settings.WindowY) = (position.X, position.Y);
        (settings.WindowWidth, settings.WindowHeight) = (size.Width, size.Height);
        QueueSave();
    }

    // Cameras are only held while the window can be seen. Minimizing to the tray also hides the window.
    private void UpdateVisibility()
    {
        if (PresenterState == OverlappedPresenterState.Minimized &&
            settings.MinimizeToTrayEnabled && AppWindow.IsVisible && !restoringFromTray)
        {
            HideToTray();
        }

        bool shown = IsShown;
        if (shown == lastShown)
            return;
        lastShown = shown;
        Reconcile();
    }

    private void ApplyWindowMode()
    {
        applyingMode = true;
        try
        {
            if (settings.IsFullScreen)
            {
                AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
                return;
            }

            if (AppWindow.Presenter.Kind != AppWindowPresenterKind.Overlapped)
                AppWindow.SetPresenter(overlapped);
            overlapped.IsAlwaysOnTop = settings.TopMost;
            ApplyTitleBar();
        }
        finally
        {
            applyingMode = false;
        }
        UpdateTitle();
    }

    // A collapsed title bar keeps the resize border. Switching the presenter frame on and off instead leaves
    // stale frame metrics behind.
    private void ApplyTitleBar()
    {
        AppWindowTitleBar titleBar = AppWindow.TitleBar;
        if (settings.IsBorderless)
        {
            titleBar.ExtendsContentIntoTitleBar = true;
            titleBar.PreferredHeightOption = TitleBarHeightOption.Collapsed;
        }
        else if (titleBar.ExtendsContentIntoTitleBar)
        {
            titleBar.PreferredHeightOption = TitleBarHeightOption.Standard;
            titleBar.ExtendsContentIntoTitleBar = false;
        }
    }

    private void ToggleFullScreen()
    {
        settings.IsFullScreen = !settings.IsFullScreen;
        ApplyWindowMode();
        QueueSave();
    }

    private void ToggleBorderless()
    {
        if (settings.IsFullScreen)
            return;
        SizeInt32 client = AppWindow.ClientSize;
        settings.IsBorderless = !settings.IsBorderless;
        ApplyWindowMode();
        // Removing or restoring the title bar should not change how big the picture is.
        if (client.Width > 0 && client.Height > 0 && PresenterState == OverlappedPresenterState.Restored)
            SetClientArea(client);
        QueueSave();
    }

    private void ToggleTopMost()
    {
        settings.TopMost = !settings.TopMost;
        ApplyWindowMode();
        QueueSave();
    }

    // Keeps the width and changes the height so the window has no empty bands around the picture.
    private void FitWindowToView()
    {
        if (settings.IsFullScreen || PresenterState is null)
        {
            Notify("Leave full screen to fit the window.");
            return;
        }
        if (overlapped.State != OverlappedPresenterState.Restored)
            overlapped.Restore();

        double aspect = CameraLayout.FitAspect(effectiveLayout, AspectOf(0), AspectOf(1));
        if (aspect <= 0)
            return;

        SizeInt32 client = AppWindow.ClientSize;
        SizeInt32 outer = AppWindow.Size;
        SizeInt32 work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea is var area
            ? new SizeInt32(area.Width, area.Height)
            : outer;
        int maxWidth = Math.Max(1, work.Width - (outer.Width - client.Width));
        int maxHeight = Math.Max(1, work.Height - (outer.Height - client.Height));

        int width = Math.Clamp(client.Width, 1, maxWidth);
        int height = (int)Math.Round(width / aspect);
        if (height > maxHeight)
        {
            height = maxHeight;
            width = Math.Max(1, (int)Math.Round(height * aspect));
        }
        SetClientArea(new SizeInt32(width, height));
    }

    private void UpdateTitle()
    {
        if (closing)
            return;
        var names = new List<string>(2);
        for (int i = 0; i < tiles.Length; i++)
        {
            if (tiles[i].Shown && HasSource(i))
                names.Add(SourceName(i));
        }
        string source = names.Count > 0 ? $" - {string.Join(" + ", names)}" : "";
        string state = settings.IsWebcamEnabled ? "" : " [DISABLED]";
        string title = $"[{DateTime.Now:HH:mm:ss}] Webcam Viewer{source}{state} v{versionText}";
        if (Title != title)
            Title = title;
    }
}

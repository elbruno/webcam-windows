using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using WebcamWindows.Core;
using Windows.Foundation;

namespace WebcamWindows.WinUI;

// The right-click menu, and the actions it shares with the keyboard shortcuts and the tray menu. A menu is
// described as MenuNode values and rebuilt whenever it opens, so it always shows the current state.
public sealed partial class MainWindow
{
    private static readonly int[] PreviewRates = [10, 15, 30, 60];
    private static readonly int[] CaptureRates = [15, 30, 60];

    private static readonly (string Name, uint Argb)[] BackgroundChoices =
    [
        ("Black", 0xFF000000),
        ("Dark gray", 0xFF202020),
        ("White", 0xFFFFFFFF),
        ("Green screen", 0xFF00B140)
    ];

    private int menuGroup;
    private int menusOpened;
    private bool menuOpen;
    private bool CanDual => options.Videos.Count > 0 ? options.Videos.Count >= 2 : devices.Count >= 2;

    private void OnContextRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        if (gesture != Gesture.None)
            return;
        DismissHint();
        Point position = e.TryGetPosition(Root, out Point at) ? at : new Point(Root.ActualWidth / 2, Root.ActualHeight / 2);
        CreateMenu().ShowAt(Root, new FlyoutShowOptions { Position = position });
        e.Handled = true;
    }

    private MenuFlyout CreateMenu()
    {
        var flyout = new MenuFlyout();
        FillFlyout(flyout.Items, BuildMenu());
        flyout.Opened += (_, _) =>
        {
            menusOpened++;
            menuOpen = true;
        };
        flyout.Closed += (_, _) =>
        {
            menuOpen = false;
            Root.Focus(FocusState.Programmatic);
        };
        return flyout;
    }

    private void FillFlyout(IList<MenuFlyoutItemBase> items, IEnumerable<MenuNode> nodes)
    {
        string group = $"menu-{++menuGroup}";
        foreach (MenuNode node in nodes)
        {
            switch (node.Kind)
            {
                case MenuKind.Separator:
                    items.Add(new MenuFlyoutSeparator());
                    break;
                case MenuKind.Submenu:
                    var sub = new MenuFlyoutSubItem { Text = node.Text, IsEnabled = node.Enabled };
                    FillFlyout(sub.Items, node.Children);
                    items.Add(sub);
                    break;
                case MenuKind.Toggle:
                    var toggle = new ToggleMenuFlyoutItem { Text = node.Text, IsChecked = node.Checked, IsEnabled = node.Enabled };
                    Hook(toggle, node);
                    items.Add(toggle);
                    break;
                case MenuKind.Radio:
                    var radio = new RadioMenuFlyoutItem { Text = node.Text, IsChecked = node.Checked, IsEnabled = node.Enabled, GroupName = group };
                    Hook(radio, node);
                    items.Add(radio);
                    break;
                default:
                    var command = new MenuFlyoutItem { Text = node.Text, IsEnabled = node.Enabled };
                    Hook(command, node);
                    items.Add(command);
                    break;
            }
        }
    }

    private void Hook(MenuFlyoutItem item, MenuNode node)
    {
        if (node.Shortcut is not null)
            item.KeyboardAcceleratorTextOverride = node.Shortcut;
        item.Click += (_, _) => RunAction(node.Invoke);
    }

    // A failing menu action reports itself and leaves the viewer running.
    private void RunAction(Action? action)
    {
        try
        {
            action?.Invoke();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or InvalidDataException)
        {
            Notify($"That did not work: {ex.Message}");
        }
    }

    internal List<MenuNode> BuildMenu()
    {
        bool dual = effectiveLayout != CameraLayoutMode.Single;
        var menu = new List<MenuNode>
        {
            MenuNode.Submenu("Layout", LayoutNodes()),
            MenuNode.Command("Swap cameras", SwapCameras, "S", dual),
            MenuNode.Separator(),
            MenuNode.Submenu("Camera", CameraNodes(0), options.Videos.Count == 0 && devices.Count > 0)
        };
        menu.Add(MenuNode.Submenu("Second camera", SecondCameraNodes(), options.Videos.Count == 0 && devices.Count >= 2));
        menu.Add(MenuNode.Command("Refresh camera list", () => _ = RefreshDevicesAsync(), enabled: options.Videos.Count == 0));
        menu.Add(MenuNode.Separator());
        menu.Add(MenuNode.Submenu("Focus", FocusNodes()));
        menu.Add(MenuNode.Submenu("Preview frame rate", PreviewRateNodes()));
        menu.Add(MenuNode.Submenu("Camera frame rate", CaptureRates.Select(rate =>
            MenuNode.Radio($"{rate} fps", settings.CaptureFrameRate == rate, () => SetCaptureRate(rate)))));
        menu.Add(MenuNode.Separator());
        menu.Add(MenuNode.Command("Fit window to view", FitWindowToView, "F"));
        menu.Add(MenuNode.Submenu("Background color", BackgroundNodes()));
        menu.Add(MenuNode.Toggle("Full screen", settings.IsFullScreen, ToggleFullScreen, "F11"));
        menu.Add(MenuNode.Toggle("Borderless", settings.IsBorderless, ToggleBorderless, "B / double-click", !settings.IsFullScreen));
        menu.Add(MenuNode.Toggle("Always on top", settings.TopMost, ToggleTopMost, "Ctrl+T"));
        menu.Add(MenuNode.Toggle("Minimize to tray", settings.MinimizeToTrayEnabled, ToggleMinimizeToTray));
        menu.Add(MenuNode.Toggle("Show FPS", settings.ShowFps, ToggleFps, "F3"));
        menu.Add(MenuNode.Separator());
        menu.Add(MenuNode.Command(settings.IsWebcamEnabled ? "Disable camera" : "Enable camera", ToggleWebcam));
        menu.Add(MenuNode.Command("Restart cameras", RestartCameras, "F5", settings.IsWebcamEnabled));
        menu.Add(MenuNode.Command("Diagnostics...", () => _ = ShowDiagnosticsAsync()));
        menu.Add(MenuNode.Command("Keyboard shortcuts...", () => _ = ShowShortcutsAsync(), "F1"));
        menu.Add(MenuNode.Separator());
        menu.Add(MenuNode.Command("Exit", RequestExit));
        return menu;
    }

    private IEnumerable<MenuNode> LayoutNodes()
    {
        string[] shortcuts = ["Ctrl+1", "Ctrl+2", "Ctrl+3", "Ctrl+4"];
        CameraLayoutMode[] modes =
        [
            CameraLayoutMode.Single,
            CameraLayoutMode.SideBySide,
            CameraLayoutMode.Vertical,
            CameraLayoutMode.PictureInPicture
        ];
        for (int i = 0; i < modes.Length; i++)
        {
            CameraLayoutMode mode = modes[i];
            bool enabled = mode == CameraLayoutMode.Single || CanDual;
            yield return MenuNode.Radio(CameraLayout.DisplayName(mode), effectiveLayout == mode, () => SetLayout(mode), enabled, shortcuts[i]);
        }
        if (!CanDual)
            yield return MenuNode.Command("Two cameras are needed for the other layouts", () => { }, enabled: false);
    }

    private string DeviceLabel(CameraDeviceInfo device) => failedDevices.Contains(device.Id) ? $"{device.Name} [ERROR]" : device.Name;

    private IEnumerable<MenuNode> CameraNodes(int slot)
    {
        int other = 1 - slot;
        bool excludeOther = effectiveLayout != CameraLayoutMode.Single;
        foreach (CameraDeviceInfo device in devices)
        {
            bool taken = excludeOther && resolved[other]?.Id == device.Id;
            if (!taken)
                yield return MenuNode.Radio(DeviceLabel(device), resolved[slot]?.Id == device.Id, () => SelectCamera(slot, device));
        }
        yield return MenuNode.Separator();
        yield return MenuNode.Submenu("Resolution", ResolutionNodes(slot), resolved[slot] is not null);
    }

    private IEnumerable<MenuNode> SecondCameraNodes()
    {
        bool dual = effectiveLayout != CameraLayoutMode.Single;
        yield return MenuNode.Radio("None (single camera)", !dual, () => SetLayout(CameraLayoutMode.Single));
        foreach (CameraDeviceInfo device in devices)
        {
            if (resolved[0]?.Id == device.Id)
                continue;
            yield return MenuNode.Radio(DeviceLabel(device), dual && resolved[1]?.Id == device.Id, () => SelectCamera(1, device));
        }
        if (dual)
        {
            yield return MenuNode.Separator();
            yield return MenuNode.Submenu("Resolution", ResolutionNodes(1), resolved[1] is not null);
        }
    }

    private IEnumerable<MenuNode> ResolutionNodes(int slot)
    {
        SizeI current = slot == 0 ? settings.PrimaryResolution : settings.SecondaryResolution;
        yield return MenuNode.Radio("Smallest (default)", current.IsEmpty, () => SetResolution(slot, SizeI.Empty));
        IReadOnlyList<SizeI> sizes = resolved[slot] is { } device && formatCache.TryGetValue(device.Id, out var formats)
            ? FormatChooser.Resolutions(formats)
            : [];
        if (sizes.Count == 0)
        {
            yield return MenuNode.Command("Resolutions appear once the camera is open", () => { }, enabled: false);
            yield break;
        }
        foreach (SizeI size in sizes)
            yield return MenuNode.Radio($"{size.Width} x {size.Height}", size == current, () => SetResolution(slot, size));
    }

    private IEnumerable<MenuNode> FocusNodes()
    {
        int tile = KeyboardTile();
        yield return MenuNode.Command("Select focus area", () => ArmSelect(tile), "Shift+drag");
        yield return MenuNode.Command("Zoom in", () => ZoomTile(tile, 1 / KeyboardZoomStep), "+ / wheel up");
        yield return MenuNode.Command("Zoom out", () => ZoomTile(tile, KeyboardZoomStep), "- / wheel down");
        yield return MenuNode.Command("Reset view", () => ResetView(tile), "0", !tiles[tile].View.IsFullFrame);
        yield return MenuNode.Separator();
        yield return MenuNode.Command("Bot preset (15 fps, select area)", () =>
        {
            SetPreviewRate(tile, 15);
            ArmSelect(tile);
        });
    }

    private IEnumerable<MenuNode> PreviewRateNodes()
    {
        if (effectiveLayout == CameraLayoutMode.Single)
        {
            foreach (MenuNode node in PreviewRatesFor(0))
                yield return node;
            yield break;
        }
        yield return MenuNode.Submenu("Camera A", PreviewRatesFor(0));
        yield return MenuNode.Submenu("Camera B", PreviewRatesFor(1));
    }

    private IEnumerable<MenuNode> PreviewRatesFor(int index)
    {
        int current = (int)Math.Round(settings.ViewFor(KeyFor(index)).PreviewFrameRate);
        IEnumerable<int> rates = PreviewRates.Contains(current) ? PreviewRates : PreviewRates.Append(current).Order();
        foreach (int rate in rates)
            yield return MenuNode.Radio($"{rate} fps", rate == current, () => SetPreviewRate(index, rate));
    }

    private IEnumerable<MenuNode> BackgroundNodes()
    {
        uint current = BackgroundArgb;
        bool custom = true;
        foreach ((string name, uint argb) in BackgroundChoices)
        {
            bool match = argb == current;
            custom &= !match;
            yield return MenuNode.Radio(name, match, () => SetBackground(argb));
        }
        yield return MenuNode.Radio("Custom...", custom, () => _ = PickBackgroundAsync());
    }

    private void SetLayout(CameraLayoutMode mode)
    {
        if (mode != CameraLayoutMode.Single && !CanDual)
        {
            Notify("A second camera is needed for this layout.");
            return;
        }
        settings.Layout = mode;
        if (mode != CameraLayoutMode.Single)
            settings.LastDualLayout = mode;
        Reconcile();
        QueueSave();
    }

    private void SelectCamera(int slot, CameraDeviceInfo device)
    {
        if (slot == 0)
        {
            settings.PrimaryDeviceId = device.Id;
            settings.LastWebcamName = device.Name;
        }
        else
        {
            settings.SecondaryDeviceId = device.Id;
            settings.SecondaryWebcamName = device.Name;
            if (settings.Layout == CameraLayoutMode.Single)
                settings.Layout = settings.LastDualLayout;
        }
        SetResolutionValues(slot, SizeI.Empty);
        Reconcile();
        QueueSave();
    }

    private void SetResolution(int slot, SizeI size)
    {
        SetResolutionValues(slot, size);
        Reconcile();
        QueueSave();
    }

    private void SetResolutionValues(int slot, SizeI size)
    {
        if (slot == 0)
            (settings.ResolutionWidth, settings.ResolutionHeight) = (size.Width, size.Height);
        else
            (settings.SecondaryResolutionWidth, settings.SecondaryResolutionHeight) = (size.Width, size.Height);
    }

    private void SwapCameras()
    {
        if (effectiveLayout == CameraLayoutMode.Single || resolved[0] is not { } first || resolved[1] is not { } second)
        {
            Notify(options.Videos.Count > 0 ? "Swapping applies to real cameras." : "Swapping needs two cameras in a two camera layout.");
            return;
        }
        (SizeI primarySize, SizeI secondarySize) = (settings.PrimaryResolution, settings.SecondaryResolution);
        settings.PrimaryDeviceId = second.Id;
        settings.LastWebcamName = second.Name;
        settings.SecondaryDeviceId = first.Id;
        settings.SecondaryWebcamName = first.Name;
        SetResolutionValues(0, secondarySize);
        SetResolutionValues(1, primarySize);
        Reconcile();
        QueueSave();
    }

    private void SetPreviewRate(int index, int rate)
    {
        string key = KeyFor(index);
        StoreView(key, settings.ViewFor(key) with { PreviewFrameRate = rate });
        Reconcile();
        QueueSave();
    }

    private void SetCaptureRate(int rate)
    {
        settings.CaptureFrameRate = rate;
        Reconcile();
        QueueSave();
    }

    private void SetBackground(uint argb)
    {
        settings.BackgroundColorArgb = unchecked((int)argb);
        RefreshScene();
        QueueSave();
    }

    private void ToggleFps()
    {
        settings.ShowFps = !settings.ShowFps;
        UpdateHud();
        QueueSave();
    }

    private void ToggleWebcam()
    {
        settings.IsWebcamEnabled = !settings.IsWebcamEnabled;
        Reconcile();
        QueueSave();
    }

    private void ToggleMinimizeToTray()
    {
        settings.MinimizeToTrayEnabled = !settings.MinimizeToTrayEnabled;
        UpdateTray();
        QueueSave();
    }
}

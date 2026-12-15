using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;

namespace WebcamWindows.WinUI;

// The notification area icon. It is a plain Shell_NotifyIcon registration that reports to the main window through
// a window subclass, so it needs no extra window, no reflection and nothing the Native AOT compiler removes.
internal sealed unsafe class TrayIcon : IDisposable
{
    private const uint CallbackMessage = PInvoke.WM_APP + 1;
    private const uint IconId = 1;
    private const uint NotifyIconVersion4 = 4;
    private const uint SelectEvent = 0x400;
    private const uint KeySelectEvent = 0x401;
    private const nuint SubclassId = 0x57435452;
    private const uint ReturnCommand = 0x0100;
    private const uint RightButton = 0x0002;
    private const uint BottomAlign = 0x0020;
    private const int FirstCommand = 100;

    private readonly HWND window;
    private readonly string tooltip;
    private readonly Action show;
    private readonly Func<List<MenuNode>> buildMenu;
    private readonly Action<Action> run;
    private readonly uint taskbarCreated;
    private GCHandle self;
    private HICON icon;
    private bool subclassed;
    private bool registered;
    private bool wanted;
    private bool disposed;

    public TrayIcon(HWND window, string tooltip, string iconPath, Action show, Func<List<MenuNode>> buildMenu, Action<Action> run)
    {
        this.window = window;
        this.tooltip = tooltip;
        this.show = show;
        this.buildMenu = buildMenu;
        this.run = run;
        taskbarCreated = PInvoke.RegisterWindowMessage("TaskbarCreated");
        icon = LoadIcon(iconPath);
        self = GCHandle.Alloc(this);
        subclassed = PInvoke.SetWindowSubclass(window, &Callback, SubclassId, (nuint)GCHandle.ToIntPtr(self));
    }

    // The icon is on screen and the shell knows about it.
    public bool IsRegistered => registered;

    // Messages the subclass has handled, so a test can prove the routing end to end.
    public int Activations { get; private set; }
    public int MenusShown { get; private set; }

    public bool Visible
    {
        get => wanted;
        set
        {
            if (disposed || wanted == value)
                return;
            wanted = value;
            Apply();
        }
    }

    public void ShowBalloon(string title, string text)
    {
        if (!registered)
            return;
        NOTIFYICONDATAW data = NewData(NOTIFY_ICON_DATA_FLAGS.NIF_INFO);
        Copy(title, data.szInfoTitle.AsSpan());
        Copy(text, data.szInfo.AsSpan());
        data.dwInfoFlags = NOTIFY_ICON_INFOTIP_FLAGS.NIIF_INFO;
        PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_MODIFY, &data);
    }

    // Delivers the same message the shell sends, which lets a test exercise the whole path without a mouse.
    public void SimulateSelect() =>
        PInvoke.SendMessage(window, CallbackMessage, new WPARAM(0), new LPARAM((nint)SelectEvent));

    // Opens the real menu and closes it again after a moment, which proves the native menu can be built and shown.
    public void SimulateContextMenu()
    {
        using var cancel = new Timer(_ => PInvoke.SendMessage(window, PInvoke.WM_CANCELMODE, default, default), null, 600, Timeout.Infinite);
        PInvoke.SendMessage(window, CallbackMessage, new WPARAM(0), new LPARAM((nint)PInvoke.WM_CONTEXTMENU));
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        wanted = false;
        Apply();
        if (subclassed)
        {
            PInvoke.RemoveWindowSubclass(window, &Callback, SubclassId);
            subclassed = false;
        }
        if (self.IsAllocated)
            self.Free();
        if (!icon.IsNull)
        {
            PInvoke.DestroyIcon(icon);
            icon = default;
        }
    }

    private void Apply()
    {
        if (wanted && !registered)
        {
            NOTIFYICONDATAW data = NewData(NOTIFY_ICON_DATA_FLAGS.NIF_MESSAGE | NOTIFY_ICON_DATA_FLAGS.NIF_ICON | NOTIFY_ICON_DATA_FLAGS.NIF_TIP);
            data.uCallbackMessage = CallbackMessage;
            data.hIcon = icon;
            Copy(tooltip, data.szTip.AsSpan());
            registered = PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_ADD, &data);
            if (registered)
            {
                data.uVersion = NotifyIconVersion4;
                PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_SETVERSION, &data);
            }
            else
            {
                Trace.TraceWarning("The notification area icon could not be added. It is retried when the taskbar restarts.");
            }
        }
        else if (!wanted && registered)
        {
            NOTIFYICONDATAW data = NewData(0);
            PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_DELETE, &data);
            registered = false;
        }
    }

    private NOTIFYICONDATAW NewData(NOTIFY_ICON_DATA_FLAGS flags) => new()
    {
        cbSize = (uint)sizeof(NOTIFYICONDATAW),
        hWnd = window,
        uID = IconId,
        uFlags = flags
    };

    private static void Copy(string text, Span<char> destination)
    {
        int length = Math.Min(text.Length, destination.Length - 1);
        text.AsSpan(0, length).CopyTo(destination);
        destination[length..].Clear();
    }

    private static HICON LoadIcon(string path)
    {
        if (File.Exists(path))
        {
            int width = PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CXSMICON);
            int height = PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CYSMICON);
            fixed (char* name = path)
            {
                HANDLE handle = PInvoke.LoadImage(default, name, GDI_IMAGE_TYPE.IMAGE_ICON, width, height, IMAGE_FLAGS.LR_LOADFROMFILE);
                if (!handle.IsNull)
                    return new HICON(handle.Value);
            }
        }
        return default;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static LRESULT Callback(HWND hwnd, uint message, WPARAM wParam, LPARAM lParam, nuint id, nuint data)
    {
        try
        {
            if (GCHandle.FromIntPtr((nint)data).Target is TrayIcon tray)
            {
                if (message == CallbackMessage)
                {
                    tray.OnNotify(wParam, lParam);
                    return default;
                }
                if (message == tray.taskbarCreated && tray.taskbarCreated != 0)
                {
                    tray.registered = false;
                    tray.Apply();
                    return default;
                }
            }
        }
        catch (Exception ex)
        {
            Trace.TraceError($"The tray callback failed: {ex}");
        }
        return PInvoke.DefSubclassProc(hwnd, message, wParam, lParam);
    }

    private void OnNotify(WPARAM wParam, LPARAM lParam)
    {
        uint notification = (uint)((nint)lParam & 0xFFFF);
        switch (notification)
        {
            case SelectEvent:
            case KeySelectEvent:
            case PInvoke.WM_LBUTTONDBLCLK:
                Activations++;
                run(show);
                break;
            case PInvoke.WM_CONTEXTMENU:
                int x = (short)((nuint)wParam & 0xFFFF);
                int y = (short)(((nuint)wParam >> 16) & 0xFFFF);
                ShowMenu(x, y);
                break;
        }
    }

    private void ShowMenu(int x, int y)
    {
        MenusShown++;
        var commands = new List<Action>();
        HMENU menu = PInvoke.CreatePopupMenu();
        if (menu.IsNull)
            return;
        try
        {
            Add(menu, "Show Webcam Viewer", false, true, show, commands);
            PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_SEPARATOR, 0, default(PCWSTR));
            Fill(menu, buildMenu(), commands);

            PInvoke.SetForegroundWindow(window);
            uint chosen = (uint)PInvoke.TrackPopupMenuEx(menu, ReturnCommand | RightButton | BottomAlign, x, y, window, null).Value;
            // The documented fix for a menu that does not close when the user clicks elsewhere.
            PInvoke.PostMessage(window, PInvoke.WM_NULL, default, default);
            int index = (int)chosen - FirstCommand;
            if (chosen != 0 && index >= 0 && index < commands.Count)
                run(commands[index]);
        }
        finally
        {
            PInvoke.DestroyMenu(menu);
        }
    }

    private static void Fill(HMENU menu, List<MenuNode> nodes, List<Action> commands)
    {
        foreach (MenuNode node in nodes)
        {
            switch (node.Kind)
            {
                case MenuKind.Separator:
                    PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_SEPARATOR, 0, default(PCWSTR));
                    break;
                case MenuKind.Submenu:
                    HMENU sub = PInvoke.CreatePopupMenu();
                    Fill(sub, node.Children, commands);
                    AppendText(menu, MENU_ITEM_FLAGS.MF_POPUP | (node.Enabled ? 0 : MENU_ITEM_FLAGS.MF_GRAYED), (nuint)sub.Value, node.Text);
                    break;
                default:
                    Add(menu, node.Text, node.Checked, node.Enabled, node.Invoke, commands);
                    break;
            }
        }
    }

    private static void Add(HMENU menu, string text, bool isChecked, bool enabled, Action? invoke, List<Action> commands)
    {
        MENU_ITEM_FLAGS flags = MENU_ITEM_FLAGS.MF_STRING;
        if (isChecked)
            flags |= MENU_ITEM_FLAGS.MF_CHECKED;
        if (!enabled)
            flags |= MENU_ITEM_FLAGS.MF_GRAYED;
        commands.Add(invoke ?? (() => { }));
        AppendText(menu, flags, (nuint)(FirstCommand + commands.Count - 1), text);
    }

    private static void AppendText(HMENU menu, MENU_ITEM_FLAGS flags, nuint id, string text)
    {
        fixed (char* chars = text)
            PInvoke.AppendMenu(menu, flags | MENU_ITEM_FLAGS.MF_STRING, id, chars);
    }
}

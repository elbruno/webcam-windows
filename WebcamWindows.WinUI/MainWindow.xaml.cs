using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using WebcamWindows.Core;
using VirtualKey = Windows.System.VirtualKey;

namespace WebcamWindows.WinUI;

// The viewer window. The video fills it, and everything else is a right-click menu, keyboard shortcuts and the
// notification area icon. This file owns the lifecycle, the settings and the cameras. The other parts of the
// class draw the scene (MainWindow.Scene), handle pointer and keyboard input (MainWindow.Input), build the
// menus (MainWindow.Menu), manage the window itself (MainWindow.Windowing) and drive automated runs.
public sealed partial class MainWindow : Window
{
    private const string SettingsFileName = "WebcamWindows.WinUI.json";
    private const string LegacySettingsFileName = "WebcamWindows.json";
    private const string InstalledMarkerFileName = "WebcamWindows.WinUI.installed";
    private static readonly long DeviceRefreshInterval = TimeSpan.FromSeconds(5).Ticks;

    private readonly LaunchOptions options;
    private readonly ViewerSettings settings;
    private readonly string? settingsPath;
    private readonly bool firstRun;
    private readonly List<string> startupNotes = [];
    private readonly DispatcherQueue ui;
    private readonly DeviceLeaseManager leases = new();
    private readonly CameraSlot[] slots;
    private readonly Compositor compositor;
    private readonly DispatcherQueueTimer saveTimer;
    private readonly DispatcherQueueTimer tickTimer;
    private readonly Dictionary<string, IReadOnlyList<CameraFormat>> formatCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly CameraDeviceInfo?[] resolved = new CameraDeviceInfo?[2];
    private readonly HashSet<string> failedDevices = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<CameraDeviceInfo> devices = [];
    private CameraLayoutMode effectiveLayout;
    private bool devicesLoaded;
    private bool refreshing;
    private long lastEnumeration;
    private string? platformError;
    private bool platformStarted;
    private bool loaded;
    private bool closing;
    private bool closeRequested;
    private bool settingsWarningShown;
    private int sceneQueued;

    public MainWindow() : this(new LaunchOptions())
    {
    }

    internal MainWindow(LaunchOptions options)
    {
        this.options = options;
        (settingsPath, settings, firstRun) = LoadSettings(options, startupNotes);
        if (options.IsAutomated)
        {
            settings.IsWebcamEnabled = true;
            settings.IsFullScreen = false;
            if (options.Videos.Count > 0 || settings.Layout == CameraLayoutMode.Single)
                settings.Layout = options.Layout;
        }

        InitializeComponent();
        ui = DispatcherQueue;
        slots = [new CameraSlot("Camera A", leases, ui), new CameraSlot("Camera B", leases, ui)];
        for (int i = 0; i < slots.Length; i++)
        {
            tiles[i].Slot = slots[i];
            slots[i].Changed += OnSlotChanged;
            slots[i].Idle += OnSlotIdle;
            slots[i].Mailbox.PictureChanged = QueueSceneRefresh;
        }

        compositor = new Compositor(Surface);
        Surface.CompositionScaleChanged += (_, _) => OnViewportChanged();
        saveTimer = ui.CreateTimer();
        saveTimer.Interval = TimeSpan.FromMilliseconds(500);
        saveTimer.IsRepeating = false;
        saveTimer.Tick += (_, _) => SaveNow();
        tickTimer = ui.CreateTimer();
        tickTimer.Interval = TimeSpan.FromMilliseconds(500);
        tickTimer.Tick += (_, _) => OnTick();

        BuildOverlay();
        InitializeWindowing();
        Root.KeyDown += OnKeyDown;
        Root.KeyUp += (_, e) =>
        {
            if (e.Key == VirtualKey.Shift)
                UpdateCursor();
        };
        Activated += OnActivated;
        Closed += OnClosed;
        StartPlatform();
    }

    // Cameras run only while the window can be seen, so a hidden window never holds a camera.
    private bool IsShown => Visible && AppWindow.IsVisible && PresenterState != OverlappedPresenterState.Minimized;

    private static (string? Path, ViewerSettings Settings, bool FirstRun) LoadSettings(LaunchOptions options, List<string> notes)
    {
        bool installed = options.SettingsFile is null && !options.IsAutomated &&
            File.Exists(Path.Combine(AppContext.BaseDirectory, InstalledMarkerFileName));
        string? path = ResolveSettingsPath(options, installed);
        if (path is null)
            return (null, new ViewerSettings(), false);

        string? legacy = null;
        if (!installed)
        {
            string directory = Path.GetDirectoryName(path) ?? AppContext.BaseDirectory;
            legacy = Path.Combine(directory, LegacySettingsFileName);
            if (!File.Exists(legacy))
                legacy = Path.Combine(AppContext.BaseDirectory, LegacySettingsFileName);
        }
        SettingsLoadResult result = SettingsStore.Load(path, legacy);
        notes.AddRange(result.Warnings);
        if (result.ImportedLegacy)
            notes.Add($"Imported your settings from {LegacySettingsFileName}. Changes are saved to {SettingsFileName}.");
        return (path, result.Settings, !File.Exists(path) && !result.ImportedLegacy);
    }

    private static string? ResolveSettingsPath(LaunchOptions options, bool installed)
    {
        if (options.SettingsFile is not null)
            return Path.GetFullPath(options.SettingsFile);
        if (options.IsAutomated)
            return null;
        if (installed)
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WebcamWindows", "Installed", SettingsFileName);

        string beside = Path.Combine(AppContext.BaseDirectory, SettingsFileName);
        if (File.Exists(beside) || CanWrite(AppContext.BaseDirectory))
            return beside;
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WebcamWindows", SettingsFileName);
    }

    private static bool CanWrite(string directory)
    {
        try
        {
            string probe = Path.Combine(directory, $".write-test-{Guid.NewGuid():N}");
            using (File.Create(probe))
            {
            }
            File.Delete(probe);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void QueueSave()
    {
        if (settingsPath is null || closing)
            return;
        saveTimer.Stop();
        saveTimer.Start();
    }

    private void SaveNow()
    {
        saveTimer.Stop();
        if (settingsPath is null)
            return;
        try
        {
            SettingsStore.Save(settingsPath, settings);
            settingsWarningShown = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Trace.TraceError($"Could not save settings to {settingsPath}: {ex}");
            if (!settingsWarningShown)
            {
                settingsWarningShown = true;
                Notify($"Settings could not be saved: {ex.Message}");
            }
        }
    }

    private void StartPlatform()
    {
        try
        {
            MediaFoundation.Start();
            platformStarted = true;
        }
        catch (Exception ex) when (MediaFoundation.IsExpectedFailure(ex))
        {
            platformError = ex.Message;
            Trace.TraceError($"Media Foundation did not start: {ex}");
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        if (loaded)
            return;
        loaded = true;
        Root.Focus(FocusState.Programmatic);
        ApplyWindowMode();
        UpdateTray();
        ApplyViewport();
        tickTimer.Start();

        if (startupNotes.Count > 0 && !options.IsAutomated)
            Notify(string.Join(" ", startupNotes));
        else if (firstRun)
            ShowHint("Right-click for options. Scroll to zoom. Press F1 for shortcuts.");

        if (!platformStarted)
        {
            RefreshScene();
            if (options.IsAutomated)
                FinishAutomation(false, $"Could not start Media Foundation: {platformError}");
            return;
        }

        if (options.Videos.Count > 0)
            Reconcile();
        else
            _ = RefreshDevicesAsync();
        if (options.IsAutomated)
            BeginAutomation();
    }

    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated || options.Videos.Count > 0)
            return;
        if (Clock.Ticks - lastEnumeration > DeviceRefreshInterval)
            _ = RefreshDevicesAsync();
    }

    private void OnTick()
    {
        UpdateTitle();
        UpdateHud();
    }

    // Reads the camera list off the UI thread, then lets the cameras follow the result.
    private async Task RefreshDevicesAsync()
    {
        if (refreshing || closing || !platformStarted)
            return;
        refreshing = true;
        try
        {
            IReadOnlyList<CameraDeviceInfo> found = options.PhantomCameras ? PhantomDevices : await Task.Run(MediaFoundation.Enumerate);
            if (closing)
                return;
            devices = found;
            devicesLoaded = true;
            lastEnumeration = Clock.Ticks;
        }
        catch (Exception ex) when (MediaFoundation.IsExpectedFailure(ex))
        {
            devicesLoaded = true;
            lastEnumeration = Clock.Ticks;
            Notify($"Could not list cameras: {ex.Message}");
        }
        finally
        {
            refreshing = false;
        }

        if (closing)
        {
            CloseWhenReleased();
            return;
        }
        Reconcile();
    }

    private bool HasSource(int index) => options.Videos.Count > 0 ? options.Videos.Count > index : resolved[index] is not null;

    private void ResolveDevices()
    {
        resolved[0] = resolved[1] = null;
        if (options.Videos.Count > 0 || devices.Count == 0)
            return;

        int primary = CameraDeviceInfo.FindIndex(devices, settings.PrimaryDeviceId, settings.LastWebcamName);
        int secondary = CameraDeviceInfo.FindIndex(devices, settings.SecondaryDeviceId, settings.SecondaryWebcamName);
        if (primary == secondary)
            secondary = -1;
        if (primary < 0)
            primary = FirstOtherThan(secondary);
        if (secondary < 0 && settings.Layout != CameraLayoutMode.Single)
            secondary = FirstOtherThan(primary);

        resolved[0] = primary >= 0 ? devices[primary] : null;
        resolved[1] = secondary >= 0 ? devices[secondary] : null;
    }

    private int FirstOtherThan(int excluded)
    {
        for (int i = 0; i < devices.Count; i++)
        {
            if (i != excluded)
                return i;
        }
        return -1;
    }

    private string KeyFor(int index) => resolved[index]?.Id ?? $"test-video-{index}";

    private string SourceName(int index) =>
        resolved[index]?.Name ?? (options.Videos.Count > index ? Path.GetFileName(options.Videos[index]) : "the camera");

    private SlotSpec? BuildSpec(int index)
    {
        CameraDeviceInfo? device = resolved[index];
        string? video = options.Videos.Count > index ? options.Videos[index] : null;
        if (device is null && video is null)
            return null;
        return new SlotSpec(device, video, index == 0 ? settings.PrimaryResolution : settings.SecondaryResolution,
            settings.CaptureFrameRate, settings.ViewFor(KeyFor(index)).PreviewFrameRate, options.Output,
            options.IsBenchmark || options.Lifecycle || options.HoldSeconds > 0);
    }

    // Makes the two camera slots match the settings, the camera list and the window state.
    private void Reconcile()
    {
        if (!loaded || closing)
            return;

        ResolveDevices();
        bool dual = settings.Layout != CameraLayoutMode.Single && HasSource(1);
        effectiveLayout = dual ? settings.Layout : CameraLayoutMode.Single;
        bool ready = options.Videos.Count > 0 || devicesLoaded;
        bool run = settings.IsWebcamEnabled && IsShown && ready;
        slots[0].Apply(run ? BuildSpec(0) : null);
        slots[1].Apply(run && dual ? BuildSpec(1) : null);
        RefreshScene();
        UpdateTitle();
    }

    private void RestartCameras()
    {
        if (!settings.IsWebcamEnabled)
            return;
        ResolveDevices();
        _ = RefreshDevicesAsync();
        for (int i = 0; i < slots.Length; i++)
        {
            if (slots[i].Phase == SlotPhase.Failed || slots[i].Phase == SlotPhase.Finished)
                slots[i].Apply(i == 0 || effectiveLayout != CameraLayoutMode.Single ? BuildSpec(i) : null, retry: true);
        }
        RefreshScene();
    }

    private void OnSlotChanged()
    {
        for (int i = 0; i < slots.Length; i++)
        {
            CameraSlot slot = slots[i];
            if (slot.Session is { Device: { } device, Formats.Count: > 0 } session)
                formatCache[device.Id] = session.Formats;

            // The menu marks a camera that failed to open, like the WinForms build did, until it opens again.
            if (resolved[i] is { } source)
            {
                if (slot.Phase == SlotPhase.Failed)
                    failedDevices.Add(source.Id);
                else if (slot.Phase == SlotPhase.Live)
                    failedDevices.Remove(source.Id);
            }
        }
        RefreshScene();
        UpdateTitle();
        if (!closing && !refreshing && options.Videos.Count == 0 && slots.Any(slot => slot.Phase == SlotPhase.Failed) &&
            Clock.Ticks - lastEnumeration > DeviceRefreshInterval)
        {
            _ = RefreshDevicesAsync();
        }
    }

    private void OnSlotIdle() => CloseWhenReleased();

    private bool AllSlotsIdle => !slots.Any(slot => slot.IsBusy) && !refreshing;

    private void CloseWhenReleased()
    {
        if (closeRequested && AllSlotsIdle)
            Close();
    }

    // Closing waits for the cameras to be released so the next launch can open them straight away.
    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        // The close button keeps the viewer running in the tray when that is what the user asked for.
        if (!closing && !closeRequested && settings.MinimizeToTrayEnabled && tray is { IsRegistered: true })
        {
            args.Cancel = true;
            HideToTray();
            return;
        }

        BeginClosing();
        if (AllSlotsIdle)
            return;
        args.Cancel = true;
        closeRequested = true;
        ShowStatusOnly("Closing. Waiting for the cameras to be released...");
    }

    private void BeginClosing()
    {
        if (closing)
            return;
        SaveNow();
        closing = true;
        DisposeTray();
        foreach (CameraSlot slot in slots)
            slot.Apply(null);
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        closing = true;
        shutDown = true;
        tickTimer.Stop();
        saveTimer.Stop();
        DisposeTray();
        foreach (CameraSlot slot in slots)
            slot.Dispose();
        compositor.Dispose();
        if (platformStarted)
        {
            platformStarted = false;
            try { MediaFoundation.Stop(); }
            catch (Exception ex) when (MediaFoundation.IsExpectedFailure(ex)) { Trace.TraceError($"Media Foundation shutdown failed: {ex}"); }
        }
    }

    // The exit path releases the cameras itself before the window is closed.
    private void RequestExit()
    {
        closeRequested = true;
        BeginClosing();
        if (AllSlotsIdle)
            Close();
        else
            ShowStatusOnly("Closing. Waiting for the cameras to be released...");
    }
}

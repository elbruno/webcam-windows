using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace WebcamWindows.WinUI;

public sealed partial class MainWindow : Window
{
    private readonly PreviewRenderer renderer;
    private readonly string? resultFile;
    private readonly string? testVideo;
    private IReadOnlyList<CameraDevice> devices = [];
    private CaptureRun? active;
    private bool loaded;
    private bool refreshing;
    private bool enabled;
    private bool closing;
    private bool closeRequested;
    private bool platformStarted;
    private int cameraCount;
    private int submitted;
    private string? smokeFrame;

    public MainWindow() : this(null, null)
    {
    }

    internal MainWindow(string? resultFile, string? testVideo)
    {
        this.resultFile = resultFile;
        this.testVideo = testVideo;
        InitializeComponent();
        renderer = new PreviewRenderer(Preview);
        AppWindow.Resize(new Windows.Graphics.SizeInt32(840, 550));
        AppWindow.Changed += OnAppWindowChanged;
        AppWindow.Closing += OnAppWindowClosing;
        VisibilityChanged += (_, _) => ReconcileCapture();
        Closed += OnClosed;
    }

    private bool CanPreview => loaded && !closing && Visible &&
        AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Minimized };

    private async void OnLoaded(object sender, RoutedEventArgs args)
    {
        if (loaded)
            return;
        loaded = true;
        try
        {
            CameraCapture.StartPlatform();
            platformStarted = true;
        }
        catch (Exception ex) when (IsPreviewError(ex))
        {
            RefreshButton.IsEnabled = false;
            ReportError("Could not start Media Foundation", ex);
            if (testVideo is not null)
                CompleteSmoke(Status.Text, false);
            return;
        }

        await RefreshCamerasAsync();
        if (testVideo is not null && !closing)
        {
            enabled = true;
            ReconcileCapture();
        }
    }

    private async void OnRefresh(object sender, RoutedEventArgs args) => await RefreshCamerasAsync();

    private async Task RefreshCamerasAsync()
    {
        if (refreshing || closing || !platformStarted)
            return;

        refreshing = true;
        string? selectedLink = SelectedCamera?.SymbolicLink;
        RefreshButton.IsEnabled = false;
        Devices.IsEnabled = false;
        ToggleButton.IsEnabled = false;
        Status.Text = "Finding cameras...";
        try
        {
            var cameras = await Task.Run(CameraCapture.Enumerate);
            if (closing)
                return;
            cameraCount = cameras.Count;
            Devices.Items.Clear();
            foreach (CameraDevice camera in cameras)
            {
                // Add plain XAML strings rather than passing managed camera objects across WinRT.
                Devices.Items.Add(camera.Name);
            }
            devices = cameras;
            int previousIndex = selectedLink is null ? -1 : FindCamera(selectedLink);
            Devices.SelectedIndex = previousIndex >= 0 ? previousIndex : selectedLink is null && cameraCount > 0 ? 0 : -1;
            if (previousIndex < 0 && selectedLink is not null)
                enabled = false;
            Status.Text = cameraCount == 0
                ? "No cameras found. Connect a camera, then select Refresh."
                : enabled && active is not null ? active.Status :
                    Devices.SelectedIndex >= 0 ? "Select Start to preview this camera." : "Select a camera.";
        }
        catch (Exception ex) when (IsPreviewError(ex))
        {
            enabled = false;
            ReportError("Could not list cameras", ex);
            if (testVideo is not null && !closing)
                CompleteSmoke(Status.Text, false);
        }
        finally
        {
            refreshing = false;
            if (!closing)
            {
                RefreshButton.IsEnabled = true;
                Devices.IsEnabled = cameraCount > 0;
                UpdateToggle();
                ReconcileCapture();
            }
            else
            {
                CloseWhenReleased();
            }
        }
    }

    private CameraDevice? SelectedCamera
    {
        get
        {
            int index = Devices.SelectedIndex;
            return index >= 0 && index < devices.Count ? devices[index] : null;
        }
    }

    private int FindCamera(string symbolicLink)
    {
        for (int i = 0; i < devices.Count; i++)
            if (SameCamera(devices[i].SymbolicLink, symbolicLink))
                return i;
        return -1;
    }

    private static bool SameCamera(string? first, string? second) =>
        string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

    private void OnDeviceChanged(object sender, SelectionChangedEventArgs args)
    {
        if (refreshing)
            return;
        if (!enabled)
            Status.Text = "Select Start to preview this camera.";
        UpdateToggle();
        ReconcileCapture();
    }

    private void OnToggle(object sender, RoutedEventArgs args)
    {
        enabled = !enabled;
        UpdateToggle();
        ReconcileCapture();
    }

    private void UpdateToggle()
    {
        ToggleButton.Content = enabled ? "Stop" : "Start";
        ToggleButton.IsEnabled = testVideo is null && !refreshing && (enabled || SelectedCamera is not null);
    }

    private void OnTopmostChanged(object sender, RoutedEventArgs args)
    {
        if (sender is ToggleButton toggle && AppWindow.Presenter is OverlappedPresenter presenter)
            presenter.IsAlwaysOnTop = toggle.IsChecked == true;
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args) => ReconcileCapture();

    private void ReconcileCapture()
    {
        if (refreshing || closing)
            return;
        CameraDevice? camera = testVideo is null ? SelectedCamera : null;
        bool shouldRun = enabled && CanPreview && (camera is not null || testVideo is not null);
        if (active is not null)
        {
            if (!shouldRun || !SameCamera(active.Device?.SymbolicLink, camera?.SymbolicLink))
            {
                if (!active.Cancellation.IsCancellationRequested)
                {
                    active.Cancellation.Cancel();
                    ClearPreview();
                    Status.Text = "Stopping preview. Waiting for the camera to release...";
                }
            }
            return;
        }

        if (shouldRun)
            StartCapture(camera);
    }

    private async void StartCapture(CameraDevice? device)
    {
        var run = new CaptureRun(device);
        active = run;
        Status.Text = run.Status;
        var dispatcher = DispatcherQueue;
        CancellationToken token = run.Cancellation.Token;
        Exception? failure = null;
        try
        {
            await Task.Factory.StartNew(() => CameraCapture.Run(run.Device, testVideo, run.Frames,
                () => dispatcher.TryEnqueue(() => DisplayLatest(run)), token),
                token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (IsPreviewError(ex))
        {
            failure = ex;
            enabled = false;
            if (!closing)
            {
                ClearPreview();
                ReportError("Preview stopped", ex);
            }
            else
            {
                Trace.TraceError($"Preview failed while closing: {ex}");
            }
        }
        finally
        {
            active = null;
            run.Cancellation.Dispose();
        }

        if (closing)
        {
            CloseWhenReleased();
            return;
        }
        if (testVideo is not null)
        {
            string result = $"Media Foundation cameras: {cameraCount}{Environment.NewLine}" +
                $"Presented video frames: {submitted}{Environment.NewLine}{smokeFrame}";
            bool passed = failure is null && !run.RenderFailed && submitted >= 2;
            CompleteSmoke(passed ? result : $"{Status.Text}{Environment.NewLine}{failure}{Environment.NewLine}{result}",
                passed);
            return;
        }
        if (failure is null && !run.RenderFailed && (!enabled || !CanPreview))
            Status.Text = enabled && !CanPreview ? "Preview paused while the window is hidden." : "Preview stopped.";
        UpdateToggle();
        ReconcileCapture();
    }

    private void DisplayLatest(CaptureRun run)
    {
        if (closing || !ReferenceEquals(active, run) || run.Cancellation.IsCancellationRequested || !CanPreview)
            return;
        PreviewFrame? frame = run.Frames.TakeLatest();
        if (frame is null)
            return;
        try
        {
            if (!renderer.Present(frame, PreviewArea.ActualWidth, PreviewArea.ActualHeight))
                return;
            if (testVideo is not null)
            {
                submitted++;
                int bottom = (frame.Height - 1) * frame.Width * 4;
                smokeFrame = $"Frame: {frame.Width} x {frame.Height}; " +
                    $"top BGR={Convert.ToHexString(frame.Pixels.AsSpan(0, 3))}; " +
                    $"bottom BGR={Convert.ToHexString(frame.Pixels.AsSpan(bottom, 3))}";
            }
            string status = $"{frame.Width} x {frame.Height} | RGB32 CPU upload | {renderer.Name}";
            if (run.Status != status)
                Status.Text = run.Status = status;
        }
        catch (Exception ex) when (IsPreviewError(ex))
        {
            StopAfterRenderError(ex);
        }
    }

    private void OnPreviewSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (active is not { Cancellation.IsCancellationRequested: false })
            return;
        try { renderer.Resize(args.NewSize.Width, args.NewSize.Height); }
        catch (Exception ex) when (IsPreviewError(ex)) { StopAfterRenderError(ex); }
    }

    private void StopAfterRenderError(Exception ex)
    {
        enabled = false;
        if (active is not null)
        {
            active.RenderFailed = true;
            active.Cancellation.Cancel();
        }
        ClearPreview();
        ReportError("Could not display video", ex);
        UpdateToggle();
    }

    private void ClearPreview()
    {
        try { renderer.Clear(); }
        catch (Exception ex) when (IsPreviewError(ex)) { ReportError("Could not detach the preview", ex); }
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        closing = true;
        AppWindow.Changed -= OnAppWindowChanged;
        AppWindow.Closing -= OnAppWindowClosing;
        active?.Cancellation.Cancel();
        ClearPreview();
        if (active is null && !refreshing)
            StopPlatform();
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (active is null && !refreshing)
            return;
        args.Cancel = true;
        closing = true;
        closeRequested = true;
        enabled = false;
        active?.Cancellation.Cancel();
        ClearPreview();
        RefreshButton.IsEnabled = Devices.IsEnabled = ToggleButton.IsEnabled = false;
        Status.Text = "Closing. Waiting for Media Foundation to release the video source...";
    }

    private void CloseWhenReleased()
    {
        if (closeRequested && active is null && !refreshing)
            Close();
    }

    private bool StopPlatform()
    {
        if (!platformStarted)
            return true;
        platformStarted = false;
        try
        {
            CameraCapture.StopPlatform();
            return true;
        }
        catch (Exception ex) when (IsPreviewError(ex))
        {
            ReportError("Could not shut down Media Foundation", ex);
            return false;
        }
    }

    private void CompleteSmoke(string result, bool passed)
    {
        closing = true;
        ClearPreview();
        if (!StopPlatform())
        {
            passed = false;
            result = $"{Status.Text}{Environment.NewLine}{result}";
        }
        Environment.ExitCode = passed ? 0 : 1;
        try
        {
            if (resultFile is not null)
                File.WriteAllText(resultFile, result);
        }
        catch (Exception ex) when (IsPreviewError(ex))
        {
            Environment.ExitCode = 1;
            ReportError("Could not write smoke-test result", ex);
        }
        Application.Current.Exit();
    }

    private void ReportError(string operation, Exception ex)
    {
        string message = $"{operation} (0x{ex.HResult:X8}): {ex.Message}";
        Status.Text = message;
        Trace.TraceError(message);
    }

    private static bool IsPreviewError(Exception ex) => ex is COMException or IOException or InvalidDataException
        or TimeoutException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException
        || ex.HResult < 0 && (ex.HResult & unchecked((int)0xFFFF0000)) is
            unchecked((int)0xC00D0000) or unchecked((int)0x887A0000) or unchecked((int)0x80070000);

    private sealed class CaptureRun(CameraDevice? device)
    {
        public CameraDevice? Device { get; } = device;
        public CancellationTokenSource Cancellation { get; } = new();
        public PreviewFrames Frames { get; } = new();
        public bool RenderFailed { get; set; }
        public string Status { get; set; } = device is null ? "Opening smoke-test video..." : $"Opening {device.Name}...";
    }
}

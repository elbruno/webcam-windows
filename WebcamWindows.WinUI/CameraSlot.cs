using Microsoft.UI.Dispatching;
using WebcamWindows.Core;

namespace WebcamWindows.WinUI;

// What a slot should be showing. The window builds one from its settings and hands it to the slot.
internal sealed record SlotSpec(
    CameraDeviceInfo? Device, string? TestVideo, SizeI Resolution, double CameraFrameRate, double PreviewFrameRate,
    FrameOutput Output, bool Loop = false)
{
    // The preview rate can change while the camera keeps running. Everything else needs a restart.
    public bool SameSource(SlotSpec? other) => other is not null &&
        string.Equals(Device?.Id, other.Device?.Id, StringComparison.OrdinalIgnoreCase) &&
        TestVideo == other.TestVideo && Resolution == other.Resolution &&
        CameraFrameRate == other.CameraFrameRate && Output == other.Output && Loop == other.Loop;
}

internal enum SlotPhase
{
    Idle,
    WaitingForCamera,
    Opening,
    Live,
    Releasing,
    Failed,
    Finished
}

// One camera position in the window. It owns the frame mailbox and runs one capture session at a time.
// Everything except the capture thread runs on the UI thread, so no locking is needed here.
internal sealed class CameraSlot(string label, DeviceLeaseManager leases, DispatcherQueue dispatcher)
{
    private SlotSpec? desired;
    private SlotSpec? running;
    private SlotSpec? terminal;
    private bool pumping;
    private bool waitingForLease;
    private int changedQueued;
    private bool disposed;
    private PixelFormat? keptOutput;

    public string Label { get; } = label;
    public FrameMailbox Mailbox { get; } = new();
    public CameraSession? Session { get; private set; }

    // The pixel format of the picture the slot is showing. It outlives a finished test video, like the picture does.
    public PixelFormat? Output => Session?.Output ?? keptOutput;
    public string? FailureText { get; private set; }
    public bool IsBusy => pumping;
    public SlotSpec? Desired => desired;

    // Raised on the UI thread when the phase, the formats or the status text may have changed.
    public event Action? Changed;

    // Raised on the UI thread when the slot has released its camera and has nothing left to start.
    public event Action? Idle;

    public SlotPhase Phase
    {
        get
        {
            if (waitingForLease)
                return SlotPhase.WaitingForCamera;
            if (FailureText is not null)
                return SlotPhase.Failed;
            return Session?.State switch
            {
                CameraSessionState.Starting => SlotPhase.Opening,
                CameraSessionState.Running => SlotPhase.Live,
                CameraSessionState.Stopping => SlotPhase.Releasing,
                CameraSessionState.Failed => SlotPhase.Failed,
                _ => terminal is not null ? SlotPhase.Finished : pumping ? SlotPhase.Opening : SlotPhase.Idle
            };
        }
    }

    // Makes the slot show this spec, or nothing when it is null. Calling it again with the same spec is cheap.
    public void Apply(SlotSpec? spec, bool retry = false)
    {
        if (disposed)
            return;
        if (spec is null)
        {
            terminal = null;
            FailureText = null;
            desired = null;
            Session?.Cancel();
            return;
        }
        if (!retry && spec.SameSource(terminal))
        {
            desired = null;
            return;
        }

        terminal = null;
        if (retry)
            FailureText = null;
        desired = spec;
        if (running is not null && running.SameSource(spec))
        {
            running = spec;
            if (Session is not null)
                Session.PreviewFrameRate = spec.PreviewFrameRate;
            return;
        }

        Session?.Cancel();
        if (!pumping)
        {
            pumping = true;
            _ = PumpAsync();
        }
    }

    public void Dispose()
    {
        disposed = true;
        desired = null;
        Session?.Cancel();
    }

    private async Task PumpAsync()
    {
        try
        {
            while (!disposed && desired is { } spec)
            {
                running = spec;
                FailureText = null;
                IDisposable? lease = null;
                CameraSession? session = null;
                bool faulted = false;
                try
                {
                    if (spec.Device is not null)
                    {
                        waitingForLease = true;
                        RaiseChanged();
                        lease = await leases.AcquireAsync(spec.Device.Id);
                        waitingForLease = false;
                    }
                    if (disposed || desired is null || !desired.SameSource(spec))
                        continue;

                    session = new CameraSession(Label, spec.Device, spec.TestVideo, Mailbox, spec.Resolution,
                        spec.CameraFrameRate, desired.PreviewFrameRate, spec.Output, spec.Loop);
                    session.Changed += OnSessionChanged;
                    Session = session;
                    keptOutput = null;
                    session.Start();
                    RaiseChanged();
                    await session.Completion;
                }
                catch (Exception ex)
                {
                    FailureText = ex.Message;
                    terminal = spec;
                    desired = null;
                    session?.Cancel();
                    faulted = true;
                }
                finally
                {
                    waitingForLease = false;
                    lease?.Dispose();
                }

                if (session is null && !faulted)
                    continue;

                bool keepPicture = false;
                if (session is not null)
                {
                    session.Changed -= OnSessionChanged;
                    bool endedOnItsOwn = !faulted && desired is not null && desired.SameSource(spec);
                    if (endedOnItsOwn)
                    {
                        terminal = spec;
                        desired = null;
                        FailureText = session.State == CameraSessionState.Failed ? session.Error : null;
                    }

                    // A finished test video keeps its last picture so a smoke test can inspect it.
                    keepPicture = endedOnItsOwn && session.EndedNormally && spec.TestVideo is not null;
                }
                if (!keepPicture)
                    Mailbox.Clear();
                keptOutput = keepPicture ? session?.Output : null;
                Session = null;
                RaiseChanged();
            }
        }
        finally
        {
            running = null;
            pumping = false;
            waitingForLease = false;
            RaiseChanged();
            Idle?.Invoke();
        }
    }

    private void OnSessionChanged()
    {
        if (Interlocked.Exchange(ref changedQueued, 1) == 1)
            return;
        dispatcher.TryEnqueue(() =>
        {
            Volatile.Write(ref changedQueued, 0);
            RaiseChanged();
        });
    }

    private void RaiseChanged() => Changed?.Invoke();
}

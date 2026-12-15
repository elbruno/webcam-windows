namespace WebcamWindows.WinUI;

internal sealed record PreviewFrame(int Width, int Height)
{
    public byte[] Pixels { get; } = new byte[checked(Width * Height * 4)];
}

internal sealed class PreviewFrames
{
    private readonly object gate = new();
    private PreviewFrame? writer;
    private PreviewFrame? latest;
    private PreviewFrame? display;
    private bool pending;

    public PreviewFrame GetWriteBuffer(int width, int height)
    {
        if (writer is null || writer.Width != width || writer.Height != height)
            writer = new PreviewFrame(width, height);
        return writer;
    }

    // At most one UI notification is pending; the camera can replace only the unread frame.
    public bool Publish()
    {
        lock (gate)
        {
            (writer, latest) = (latest, writer);
            bool notify = !pending;
            pending = true;
            return notify;
        }
    }

    public PreviewFrame? TakeLatest()
    {
        lock (gate)
        {
            if (!pending)
                return null;
            (display, latest) = (latest, display);
            pending = false;
            return display;
        }
    }
}

using System.Diagnostics;
using WebcamWindows.Core;

namespace WebcamWindows.WinUI;

internal static class Clock
{
    // Monotonic time in 100 ns units, the unit RateCounter expects.
    public static long Ticks => (long)(Stopwatch.GetTimestamp() * ((double)TimeSpan.TicksPerSecond / Stopwatch.Frequency));
}

internal enum PixelFormat
{
    // Packed B, G, R, X bytes. One plane.
    Bgra,
    // Full-resolution Y plane followed by an interleaved half-resolution UV plane.
    Nv12,
    // Packed Y0 U Y1 V. One plane of half-width RGBA texels.
    Yuy2
}

internal sealed class VideoFrame(int width, int height, PixelFormat format)
{
    public int Width { get; } = width;
    public int Height { get; } = height;
    public PixelFormat Format { get; } = format;
    public byte[] Data { get; } = new byte[ByteCount(width, height, format)];

    // Bytes in one row of the first plane. The NV12 chroma plane uses the same pitch.
    public int Pitch => Format == PixelFormat.Bgra ? Width * 4 : Format == PixelFormat.Yuy2 ? Width * 2 : Width;

    public int ChromaOffset => Format == PixelFormat.Nv12 ? Width * Height : 0;

    public static int ByteCount(int width, int height, PixelFormat format) => checked(format switch
    {
        PixelFormat.Bgra => width * height * 4,
        PixelFormat.Yuy2 => width * height * 2,
        _ => width * height * 3 / 2
    });

    public bool Matches(int otherWidth, int otherHeight, PixelFormat otherFormat) =>
        Width == otherWidth && Height == otherHeight && Format == otherFormat;
}

// Hands the newest camera frame to the renderer. The camera thread can replace a frame the renderer has not
// taken yet, so a slow display never queues frames or delays the live picture.
internal sealed class FrameMailbox
{
    private readonly object gate = new();
    private VideoFrame? writer;
    private VideoFrame? latest;
    private VideoFrame? display;
    private bool pending;
    private SizeI pictureSize;
    private long sequence;
    private Action? published;

    // Frames the renderer actually uploaded, as opposed to frames the camera delivered.
    public RateCounter DisplayRate { get; } = new();

    // Raised on the camera thread after a frame becomes available. It must not block.
    public Action? Published
    {
        get { lock (gate) return published; }
        set { lock (gate) published = value; }
    }

    // Raised on the camera thread when the picture size changes or the picture is cleared. It must not block.
    public Action? PictureChanged { get; set; }

    // Increases every time the picture is replaced or cleared, so a consumer can tell the content changed.
    public long Sequence
    {
        get { lock (gate) return sequence; }
    }

    public bool HasPicture
    {
        get { lock (gate) return latest is not null || display is not null; }
    }

    // Size of the newest published picture, or empty when there is none.
    public SizeI PictureSize
    {
        get { lock (gate) return pictureSize; }
    }

    public VideoFrame GetWriteBuffer(int width, int height, PixelFormat format)
    {
        if (writer is null || !writer.Matches(width, height, format))
            writer = new VideoFrame(width, height, format);
        return writer;
    }

    public void Publish()
    {
        Action? notify;
        bool resized;
        lock (gate)
        {
            var size = new SizeI(writer!.Width, writer.Height);
            resized = size != pictureSize;
            pictureSize = size;
            (writer, latest) = (latest, writer);
            pending = true;
            sequence++;
            notify = published;
        }
        notify?.Invoke();
        if (resized)
            PictureChanged?.Invoke();
    }

    public VideoFrame? TakeLatest()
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

    // The frame the renderer showed last. A renderer that lost its textures uses it to redraw a picture that is not
    // being updated, such as after a graphics device reset. The camera thread never writes to this buffer.
    public VideoFrame? Displayed
    {
        get { lock (gate) return display; }
    }

    // Drops the picture, for example when the camera stops, so stale video is never shown as live.
    public void Clear()
    {
        Action? notify;
        bool resized;
        lock (gate)
        {
            latest = null;
            display = null;
            pending = false;
            resized = !pictureSize.IsEmpty;
            pictureSize = default;
            sequence++;
            notify = published;
        }
        notify?.Invoke();
        if (resized)
            PictureChanged?.Invoke();
    }
}

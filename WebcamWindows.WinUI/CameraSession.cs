using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Media.MediaFoundation;
using Windows.Win32.System.Com;
using Windows.Win32.System.Com.StructuredStorage;
using Windows.Win32.System.Variant;
using WebcamWindows.Core;

namespace WebcamWindows.WinUI;

internal enum CameraSessionState
{
    // The thread is opening the device or waiting for the first frame.
    Starting,
    Running,
    // Cancellation was requested. The device is still held until the thread finishes.
    Stopping,
    Stopped,
    Failed
}

// How the camera frames reach the GPU. Rgb32 lets Media Foundation convert on the CPU.
internal enum FrameOutput
{
    Rgb32,
    Gpu
}

// One camera feeding one mailbox. All device access happens on a dedicated thread that owns the source reader.
internal sealed unsafe class CameraSession
{
    private const uint FirstVideoStream = unchecked((uint)-4);
    private const uint AllStreams = unchecked((uint)-2);
    private const int MaxDimension = 4096;
    private const int MaxFrameBytes = 4096 * 2160 * 4;
    private const int MaximumLogLines = 64;
    private static readonly long TestVideoFrameTicks = Stopwatch.Frequency / 25;

    private readonly CancellationTokenSource cancellation = new();
    private readonly ConcurrentQueue<string> events = new();
    private readonly SizeI preferredSize;
    private readonly double cameraFrameRate;
    private readonly FrameOutput output;
    private readonly string? testVideo;
    private readonly bool loop;
    private long previewIntervalTicks;
    private int state;
    private Task? completion;

    public CameraSession(string label, CameraDeviceInfo? device, string? testVideo, FrameMailbox mailbox,
        SizeI preferredSize, double cameraFrameRate, double previewFrameRate, FrameOutput output, bool loop = false)
    {
        Label = label;
        Device = device;
        this.testVideo = testVideo;
        this.loop = loop && testVideo is not null;
        Mailbox = mailbox;
        this.preferredSize = preferredSize;
        this.cameraFrameRate = cameraFrameRate;
        this.output = output;
        PreviewFrameRate = previewFrameRate;
    }

    public string Label { get; }
    public CameraDeviceInfo? Device { get; }
    public FrameMailbox Mailbox { get; }
    public RateCounter CaptureRate { get; } = new();
    public CameraSessionState State => (CameraSessionState)Volatile.Read(ref state);
    public string? Error { get; private set; }
    public IReadOnlyList<CameraFormat> Formats { get; private set; } = [];
    public CameraFormat? NativeFormat { get; private set; }
    public PixelFormat? Output { get; private set; }
    public bool EndedNormally { get; private set; }
    public Task Completion => completion ?? Task.CompletedTask;
    public bool IsActive => State is CameraSessionState.Starting or CameraSessionState.Running
        or CameraSessionState.Stopping;
    public long FramesCaptured { get; private set; }

    // Raised on the capture thread whenever the state, the formats or the error changes.
    public event Action? Changed;

    public double PreviewFrameRate
    {
        get => previewIntervalTicks == 0 ? 0 : (double)Stopwatch.Frequency / Interlocked.Read(ref previewIntervalTicks);
        set => Interlocked.Exchange(ref previewIntervalTicks,
            value > 0 ? (long)(Stopwatch.Frequency / Math.Clamp(value, 1, 240)) : 0);
    }

    public IReadOnlyList<string> Events => events.ToArray();

    public void Start()
    {
        if (completion is not null)
            throw new InvalidOperationException("A camera session can only run once.");
        CancellationToken token = cancellation.Token;
        completion = Task.Factory.StartNew(() => Run(token), token, TaskCreationOptions.LongRunning,
            TaskScheduler.Default).ContinueWith(_ => cancellation.Dispose(), TaskScheduler.Default);
    }

    public void Cancel()
    {
        if (State is CameraSessionState.Starting or CameraSessionState.Running)
            Transition(CameraSessionState.Stopping);
        try { cancellation.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private void Transition(CameraSessionState next)
    {
        int previous = Interlocked.Exchange(ref state, (int)next);
        if (previous != (int)next)
            Changed?.Invoke();
    }

    private void Log(string message)
    {
        events.Enqueue($"{DateTime.Now:HH:mm:ss.fff} {message}");
        while (events.Count > MaximumLogLines && events.TryDequeue(out _))
        {
        }
    }

    private void Run(CancellationToken token)
    {
        Transition(CameraSessionState.Starting);
        try
        {
            Capture(token);
            EndedNormally = !token.IsCancellationRequested;
            Log(EndedNormally ? "Video source ended." : "Stopped.");
            Transition(CameraSessionState.Stopped);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            Log("Stopped.");
            Transition(CameraSessionState.Stopped);
        }
        catch (Exception ex) when (MediaFoundation.IsExpectedFailure(ex))
        {
            Error = Describe(ex);
            Log($"Failed: {ex}");
            Transition(CameraSessionState.Failed);
        }
        catch (Exception ex)
        {
            Error = $"Unexpected error: {ex.Message}";
            Log($"Failed: {ex}");
            Transition(CameraSessionState.Failed);
        }
    }

    private static string Describe(Exception ex) => ex switch
    {
        TimeoutException => "The camera stopped delivering frames. Check that no other app is using it.",
        UnauthorizedAccessException => "Camera access is blocked. Allow desktop apps to use the camera in Windows settings.",
        COMException { HResult: unchecked((int)0xC00D3704) or unchecked((int)0xC00D3EA2) } =>
            $"The camera is in use by another app or was disconnected ({ex.Message}).",
        _ => ex.Message
    };

    private void Capture(CancellationToken token)
    {
        using var apartment = new MediaFoundation.Apartment();
        var callback = new ReaderCallback(token);
        IMFAttributes* attributes = null;
        IMFMediaSource* source = null;
        IMFSourceReader* reader = null;
        string operation = "configuring the asynchronous source reader";
        try
        {
            PInvoke.MFCreateAttributes(&attributes, 3).ThrowOnFailure();
            Guid processing = PInvoke.MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING;
            attributes->SetUINT32(&processing, 1);
            Guid callbackKey = PInvoke.MF_SOURCE_READER_ASYNC_CALLBACK;
            IUnknown* callbackPointer = callback.CreateComPointer();
            try { attributes->SetUnknown(&callbackKey, callbackPointer); }
            finally { callbackPointer->Release(); }

            token.ThrowIfCancellationRequested();
            operation = "opening the video source";
            if (testVideo is not null)
            {
                PInvoke.MFCreateSourceReaderFromURL(Path.GetFullPath(testVideo), attributes, &reader).ThrowOnFailure();
            }
            else if (Device is not null)
            {
                Guid disconnect = PInvoke.MF_SOURCE_READER_DISCONNECT_MEDIASOURCE_ON_SHUTDOWN;
                attributes->SetUINT32(&disconnect, 1);
                using var sourceAttributes = new MediaFoundation.VideoSourceAttributes();
                Guid link = PInvoke.MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_SYMBOLIC_LINK;
                fixed (char* value = Device.Id)
                    sourceAttributes.Pointer->SetString(&link, new PCWSTR(value));
                PInvoke.MFCreateDeviceSource(sourceAttributes.Pointer, &source).ThrowOnFailure();
                token.ThrowIfCancellationRequested();
                PInvoke.MFCreateSourceReaderFromMediaSource(source, attributes, &reader).ThrowOnFailure();
            }
            else
            {
                throw new ArgumentException("A camera or a smoke-test video is required.");
            }

            operation = "selecting the video stream";
            reader->SetStreamSelection(AllStreams, false);
            reader->SetStreamSelection(FirstVideoStream, true);
            operation = "negotiating the video format";
            var negotiated = Negotiate(reader);
            Changed?.Invoke();
            Log($"Opened {Label}: {NativeFormat?.Width}x{NativeFormat?.Height} {NativeFormat?.Subtype} " +
                $"@ {NativeFormat?.FrameRate:0.##} fps, output {negotiated.Format}.");

            operation = "reading a video frame";
            long lastFrame = Stopwatch.GetTimestamp();
            long nextPreview = lastFrame;
            long due = lastFrame;
            while (!token.IsCancellationRequested)
            {
                IMFSample* sample = callback.Read(reader, FirstVideoStream, out var flags);
                try
                {
                    if ((flags & MF_SOURCE_READER_FLAG.MF_SOURCE_READERF_ERROR) != 0)
                        throw new IOException("Media Foundation stopped the video stream.");
                    if ((flags & MF_SOURCE_READER_FLAG.MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED) != 0)
                    {
                        negotiated = ReadOutputFormat(reader, negotiated.Format);
                        Log($"Format changed to {negotiated.Width}x{negotiated.Height} {negotiated.Format}.");
                    }

                    long now = Stopwatch.GetTimestamp();
                    if (sample != null)
                    {
                        lastFrame = now;
                        FramesCaptured++;
                        CaptureRate.Record(Clock.Ticks);
                        if (State == CameraSessionState.Starting)
                            Transition(CameraSessionState.Running);
                        long interval = Interlocked.Read(ref previewIntervalTicks);
                        if (now >= nextPreview)
                        {
                            CopySample(sample, negotiated, Mailbox.GetWriteBuffer(negotiated.Width, negotiated.Height,
                                negotiated.Format));
                            Mailbox.Publish();
                            // Never schedule in the past, so a late frame does not cause a burst of previews.
                            nextPreview = Math.Max(now, nextPreview + interval);
                        }
                    }
                    else if (Stopwatch.GetElapsedTime(lastFrame) >= TimeSpan.FromSeconds(5))
                    {
                        throw new TimeoutException("Media Foundation did not deliver a video frame within five seconds.");
                    }

                    if ((flags & MF_SOURCE_READER_FLAG.MF_SOURCE_READERF_ENDOFSTREAM) != 0)
                    {
                        if (loop)
                        {
                            operation = "rewinding the test video";
                            RewindTestVideo(reader, token);
                            operation = "reading a video frame";
                            continue;
                        }
                        if (testVideo is not null)
                            return;
                        throw new IOException("The camera ended its video stream.");
                    }
                    if (sample != null && testVideo is not null)
                    {
                        // A file is read as fast as possible, so pace it like a 25 fps camera.
                        due += TestVideoFrameTicks;
                        TimeSpan wait = Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), due);
                        if (wait > TimeSpan.Zero)
                            token.WaitHandle.WaitOne(wait);
                        else
                            due = Stopwatch.GetTimestamp();
                    }
                }
                finally
                {
                    if (sample != null)
                        sample->Release();
                }
            }
        }
        catch (Exception ex) when (ex is COMException or FileNotFoundException)
        {
            throw new COMException($"Media Foundation failed while {operation}: {ex.Message}", ex.HResult);
        }
        finally
        {
            callback.Dispose();
            if (reader != null)
                reader->Release();
            if (attributes != null)
                attributes->Release();
            if (source != null)
            {
                try
                {
                    HRESULT shutdown = source->Shutdown();
                    if (shutdown != HRESULT.MF_E_SHUTDOWN)
                        shutdown.ThrowOnFailure();
                }
                finally { source->Release(); }
            }
        }
    }

    // Restarts a test video at its first frame so a benchmark can run longer than the file. Media Foundation
    // occasionally refuses a seek issued right after the end of the stream, and accepts it a moment later.
    private static void RewindTestVideo(IMFSourceReader* reader, CancellationToken token)
    {
        Guid timeFormat = Guid.Empty;
        var position = new PROPVARIANT();
        position.vt = VARENUM.VT_I8;
        position.hVal = 0;
        const int InvalidRequest = unchecked((int)0xC00D36B2);
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                reader->SetCurrentPosition(&timeFormat, &position);
                return;
            }
            catch (COMException ex) when (ex.HResult == InvalidRequest && attempt < 20)
            {
                token.WaitHandle.WaitOne(10);
            }
        }
    }

    private readonly record struct NativeType(int Index, CameraFormat Format);

    private readonly record struct OutputFormat(PixelFormat Format, int Width, int Height, int Stride);

    private OutputFormat Negotiate(IMFSourceReader* reader)
    {
        var natives = ListNativeTypes(reader);
        Formats = natives.Select(n => n.Format).ToArray();
        NativeType? chosen = null;
        if (natives.Count > 0)
        {
            CameraFormat? best = FormatChooser.Choose(Formats, preferredSize, cameraFrameRate);
            chosen = natives.First(n => n.Format == best);
            NativeFormat = chosen.Value.Format;
            SelectNative(reader, chosen.Value.Index);
        }

        PixelFormat[] wanted = output == FrameOutput.Gpu
            ? [PixelFormat.Nv12, PixelFormat.Yuy2, PixelFormat.Bgra]
            : [PixelFormat.Bgra];
        Exception? lastFailure = null;
        foreach (PixelFormat format in wanted)
        {
            try
            {
                RequestOutput(reader, format, chosen?.Format);
                OutputFormat result = ReadOutputFormat(reader, format);
                Output = format;
                return result;
            }
            catch (Exception ex) when (ex is COMException or InvalidDataException)
            {
                lastFailure = ex;
                Log($"Output {format} was not accepted: {ex.Message}");
            }
        }
        throw lastFailure ?? new InvalidDataException("The camera offers no usable video format.");
    }

    private static List<NativeType> ListNativeTypes(IMFSourceReader* reader)
    {
        var list = new List<NativeType>();
        for (uint index = 0; index < 512; index++)
        {
            IMFMediaType* type = null;
            HRESULT result = reader->GetNativeMediaType(FirstVideoStream, index, &type);
            if (result == HRESULT.MF_E_NO_MORE_TYPES || result.Failed)
                break;
            try
            {
                Guid subtypeKey = PInvoke.MF_MT_SUBTYPE;
                Guid subtype;
                Guid sizeKey = PInvoke.MF_MT_FRAME_SIZE;
                ulong size;
                var attributes = (IMFAttributes*)type;
                if (attributes->GetGUID(&subtypeKey, &subtype).Failed || attributes->GetUINT64(&sizeKey, &size).Failed)
                    continue;
                int width = (int)(size >> 32);
                int height = (int)(uint)size;
                if (width <= 0 || height <= 0 || width > MaxDimension || height > MaxDimension)
                    continue;
                double fps = 0;
                Guid rateKey = PInvoke.MF_MT_FRAME_RATE;
                ulong rate;
                if (attributes->GetUINT64(&rateKey, &rate).Succeeded && (uint)rate != 0)
                    fps = (double)(rate >> 32) / (uint)rate;
                list.Add(new NativeType((int)index, new CameraFormat(width, height, fps, SubtypeName(subtype))));
            }
            finally { type->Release(); }
        }
        return list;
    }

    // Picks the camera mode. The output conversion is requested separately afterwards.
    private static void SelectNative(IMFSourceReader* reader, int index)
    {
        IMFMediaType* type = null;
        reader->GetNativeMediaType(FirstVideoStream, (uint)index, &type);
        try { reader->SetCurrentMediaType(FirstVideoStream, null, type); }
        finally { type->Release(); }
    }

    private void RequestOutput(IMFSourceReader* reader, PixelFormat format, CameraFormat? native)
    {
        IMFMediaType* type = null;
        PInvoke.MFCreateMediaType(&type).ThrowOnFailure();
        try
        {
            Guid major = PInvoke.MF_MT_MAJOR_TYPE;
            Guid video = PInvoke.MFMediaType_Video;
            Guid subtypeKey = PInvoke.MF_MT_SUBTYPE;
            Guid subtype = format switch
            {
                PixelFormat.Nv12 => PInvoke.MFVideoFormat_NV12,
                PixelFormat.Yuy2 => PInvoke.MFVideoFormat_YUY2,
                _ => PInvoke.MFVideoFormat_RGB32
            };
            type->SetGUID(&major, &video);
            type->SetGUID(&subtypeKey, &subtype);
            if (native is not null)
            {
                Guid sizeKey = PInvoke.MF_MT_FRAME_SIZE;
                type->SetUINT64(&sizeKey, ((ulong)(uint)native.Width << 32) | (uint)native.Height);
            }
            reader->SetCurrentMediaType(FirstVideoStream, null, type);
        }
        finally { type->Release(); }
    }

    private OutputFormat ReadOutputFormat(IMFSourceReader* reader, PixelFormat expected)
    {
        IMFMediaType* type = null;
        reader->GetCurrentMediaType(FirstVideoStream, &type);
        try
        {
            Guid subtypeKey = PInvoke.MF_MT_SUBTYPE;
            Guid subtype;
            var attributes = (IMFAttributes*)type;
            attributes->GetGUID(&subtypeKey, &subtype).ThrowOnFailure();
            Guid expectedSubtype = expected switch
            {
                PixelFormat.Nv12 => PInvoke.MFVideoFormat_NV12,
                PixelFormat.Yuy2 => PInvoke.MFVideoFormat_YUY2,
                _ => PInvoke.MFVideoFormat_RGB32
            };
            if (subtype != expectedSubtype)
                throw new InvalidDataException($"Media Foundation did not negotiate {expected} video.");

            Guid sizeKey = PInvoke.MF_MT_FRAME_SIZE;
            ulong size;
            attributes->GetUINT64(&sizeKey, &size).ThrowOnFailure();
            uint width = (uint)(size >> 32);
            uint height = (uint)size;
            if (width is 0 or > MaxDimension || height is 0 or > MaxDimension || (ulong)width * height * 4 > MaxFrameBytes)
                throw new InvalidDataException($"Unsupported video size: {width} x {height}.");
            if (expected != PixelFormat.Bgra && (width % 2 != 0 || height % 2 != 0))
                throw new InvalidDataException($"Video size {width} x {height} is not even, so {expected} cannot be used.");

            Guid strideKey = PInvoke.MF_MT_DEFAULT_STRIDE;
            int stride;
            HRESULT result = attributes->GetUINT32(&strideKey, (uint*)&stride);
            if (result == HRESULT.MF_E_ATTRIBUTENOTFOUND)
                stride = expected == PixelFormat.Bgra ? (int)width * 4 : expected == PixelFormat.Yuy2 ? (int)width * 2 : (int)width;
            else
                result.ThrowOnFailure();
            return new OutputFormat(expected, (int)width, (int)height, stride);
        }
        finally { type->Release(); }
    }

    private static void CopySample(IMFSample* sample, OutputFormat format, VideoFrame frame)
    {
        IMFMediaBuffer* buffer = null;
        sample->ConvertToContiguousBuffer(&buffer);
        try
        {
            Guid id = IMF2DBuffer2.IID_Guid;
            IMF2DBuffer2* buffer2D = null;
            HRESULT query = buffer->QueryInterface(&id, (void**)&buffer2D);
            if (query.Succeeded)
            {
                try
                {
                    byte* scanline;
                    byte* start;
                    int pitch;
                    uint length;
                    buffer2D->Lock2DSize(MF2DBuffer_LockFlags.MF2DBuffer_LockFlags_Read, &scanline, &pitch, &start, &length);
                    try { CopyPlanes(start, length, scanline - start, pitch, frame); }
                    finally { buffer2D->Unlock2D(); }
                }
                finally { buffer2D->Release(); }
                return;
            }

            if (query != HRESULT.E_NOINTERFACE)
                query.ThrowOnFailure();
            byte* bytes;
            uint currentLength;
            buffer->Lock(&bytes, null, &currentLength);
            try
            {
                long top = format.Stride < 0 ? -(long)format.Stride * (frame.Height - 1) : 0;
                CopyPlanes(bytes, currentLength, top, format.Stride, frame);
            }
            finally { buffer->Unlock(); }
        }
        finally { buffer->Release(); }
    }

    private static void CopyPlanes(byte* buffer, uint length, long firstRow, int pitch, VideoFrame frame)
    {
        if (buffer == null)
            throw new InvalidDataException("The video sample had no data.");
        int rowBytes = frame.Format == PixelFormat.Bgra ? frame.Width * 4 : frame.Format == PixelFormat.Yuy2
            ? frame.Width * 2 : frame.Width;
        CopyRows(buffer, length, firstRow, pitch, rowBytes, frame.Height, frame.Data, 0);
        if (frame.Format != PixelFormat.Nv12)
            return;

        // Hardware-aligned buffers can pad the luma plane, so locate the chroma plane from the buffer length.
        long alignedHeight = frame.Height;
        foreach (int alignment in new[] { 16, 32, 64 })
        {
            long candidate = (frame.Height + alignment - 1) / alignment * alignment;
            if (candidate != frame.Height && (long)pitch * candidate * 3 / 2 == length)
            {
                alignedHeight = candidate;
                break;
            }
        }
        CopyRows(buffer, length, firstRow + (long)pitch * alignedHeight, pitch, rowBytes, frame.Height / 2,
            frame.Data, frame.ChromaOffset);
    }

    private static void CopyRows(byte* buffer, uint length, long firstRow, int pitch, int rowBytes, int rows,
        byte[] destination, int destinationOffset)
    {
        long lastRow = firstRow + (long)(rows - 1) * pitch;
        if (Math.Abs((long)pitch) < rowBytes || Math.Min(firstRow, lastRow) < 0 ||
            Math.Max(firstRow, lastRow) > (long)length - rowBytes)
            throw new InvalidDataException("The video sample did not contain complete rows.");

        if (pitch == rowBytes)
        {
            new ReadOnlySpan<byte>(buffer + firstRow, rowBytes * rows).CopyTo(destination.AsSpan(destinationOffset));
            return;
        }

        for (int row = 0; row < rows; row++)
            new ReadOnlySpan<byte>(buffer + firstRow + (long)row * pitch, rowBytes)
                .CopyTo(destination.AsSpan(destinationOffset + row * rowBytes, rowBytes));
    }

    // Media Foundation subtype GUIDs embed a FOURCC (or a D3DFORMAT value for RGB formats) in the first field.
    private static string SubtypeName(Guid subtype)
    {
        if (subtype == PInvoke.MFVideoFormat_NV12) return "NV12";
        if (subtype == PInvoke.MFVideoFormat_YUY2) return "YUY2";
        if (subtype == PInvoke.MFVideoFormat_RGB32) return "RGB32";
        Span<byte> bytes = stackalloc byte[16];
        subtype.TryWriteBytes(bytes);
        uint first = BitConverter.ToUInt32(bytes[..4]);
        if (first == 21) return "ARGB32";
        if (first == 20) return "RGB24";
        char[] chars = [(char)(first & 0xFF), (char)((first >> 8) & 0xFF), (char)((first >> 16) & 0xFF),
            (char)((first >> 24) & 0xFF)];
        return chars.All(c => c is >= ' ' and < (char)127) ? new string(chars).Trim() : "Unknown";
    }
}

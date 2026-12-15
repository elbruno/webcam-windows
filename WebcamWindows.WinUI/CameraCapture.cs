using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Media.MediaFoundation;
using Windows.Win32.System.Com;

namespace WebcamWindows.WinUI;

internal sealed record CameraDevice(string Name, string SymbolicLink)
{
    public override string ToString() => Name;
}

internal static unsafe class CameraCapture
{
    private const uint MediaFoundationVersion = 0x00020070;
    private const uint FirstVideoStream = unchecked((uint)-4);
    private const uint AllStreams = unchecked((uint)-2);
    private const uint Rgb32BitmapFormat = 22; // D3DFMT_X8R8G8B8
    private const int MaxFrameBytes = 4096 * 2160 * 4;
    private const int PreviewFramesPerSecond = 30;

    public static void StartPlatform() => PInvoke.MFStartup(MediaFoundationVersion, 0).ThrowOnFailure();

    public static void StopPlatform() => PInvoke.MFShutdown().ThrowOnFailure();

    public static IReadOnlyList<CameraDevice> Enumerate()
    {
        using var apartment = new CaptureApartment();
        using var attributes = new VideoSourceAttributes();
        IMFActivate** devices = null;
        uint count = 0;
        try
        {
            PInvoke.MFEnumDeviceSources(attributes.Pointer, &devices, &count).ThrowOnFailure();
            var cameras = new List<CameraDevice>();
            for (uint i = 0; i < count; i++)
            {
                string name = ReadDeviceString(devices[i], PInvoke.MF_DEVSOURCE_ATTRIBUTE_FRIENDLY_NAME);
                string link = ReadDeviceString(devices[i], PInvoke.MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_SYMBOLIC_LINK);
                cameras.Add(new CameraDevice(name, link));
            }

            return cameras.Select(camera => cameras.Count(other =>
                    string.Equals(camera.Name, other.Name, StringComparison.OrdinalIgnoreCase)) > 1
                ? camera with { Name = $"{camera.Name} ({camera.SymbolicLink})" }
                : camera).ToArray();
        }
        finally
        {
            if (devices != null)
            {
                for (uint i = 0; i < count; i++)
                    devices[i]->Release();
                PInvoke.CoTaskMemFree(devices);
            }
        }
    }

    public static void Run(CameraDevice? device, string? testVideo, PreviewFrames frames, Action notify,
        CancellationToken token)
    {
        using var apartment = new CaptureApartment();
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
            try
            {
                attributes->SetUnknown(&callbackKey, callbackPointer);
            }
            finally
            {
                callbackPointer->Release();
            }

            token.ThrowIfCancellationRequested();
            operation = "opening the video source";
            if (testVideo is not null)
            {
                PInvoke.MFCreateSourceReaderFromURL(Path.GetFullPath(testVideo), attributes, &reader).ThrowOnFailure();
            }
            else if (device is not null)
            {
                Guid disconnect = PInvoke.MF_SOURCE_READER_DISCONNECT_MEDIASOURCE_ON_SHUTDOWN;
                attributes->SetUINT32(&disconnect, 1);
                using var sourceAttributes = new VideoSourceAttributes();
                Guid link = PInvoke.MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_SYMBOLIC_LINK;
                fixed (char* value = device.SymbolicLink)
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
            operation = "negotiating RGB32 video";
            RequestRgb32(reader);
            var format = ReadFormat(reader);
            operation = "reading a video frame";
            long lastFrame = Stopwatch.GetTimestamp();
            long nextPreview = lastFrame;
            while (!token.IsCancellationRequested)
            {
                IMFSample* sample = callback.Read(reader, FirstVideoStream, out var flags);
                try
                {
                    if ((flags & MF_SOURCE_READER_FLAG.MF_SOURCE_READERF_ERROR) != 0)
                        throw new IOException("Media Foundation stopped the video stream.");
                    if ((flags & MF_SOURCE_READER_FLAG.MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED) != 0)
                        format = ReadFormat(reader);

                    long now = Stopwatch.GetTimestamp();
                    if (sample != null)
                    {
                        lastFrame = now;
                        if (now >= nextPreview)
                        {
                            CopySample(sample, format, frames.GetWriteBuffer(format.Width, format.Height));
                            if (frames.Publish())
                                notify();
                            nextPreview = Math.Max(now, nextPreview + Stopwatch.Frequency / PreviewFramesPerSecond);
                        }
                    }
                    else if (Stopwatch.GetElapsedTime(lastFrame) >= TimeSpan.FromSeconds(5))
                    {
                        throw new TimeoutException("Media Foundation did not deliver a video frame within five seconds.");
                    }

                    if ((flags & MF_SOURCE_READER_FLAG.MF_SOURCE_READERF_ENDOFSTREAM) != 0)
                    {
                        if (testVideo is not null)
                            return;
                        throw new IOException("The camera ended its video stream. Refresh or restart to retry.");
                    }
                    if (sample != null && testVideo is not null)
                        token.WaitHandle.WaitOne(40);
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

    private static string ReadDeviceString(IMFActivate* device, Guid key)
    {
        PWSTR value = default;
        uint length;
        device->GetAllocatedString(&key, &value, &length);
        try { return new string(value.Value, 0, checked((int)length)); }
        finally { PInvoke.CoTaskMemFree(value.Value); }
    }

    private static void RequestRgb32(IMFSourceReader* reader)
    {
        IMFMediaType* type = null;
        PInvoke.MFCreateMediaType(&type).ThrowOnFailure();
        try
        {
            Guid major = PInvoke.MF_MT_MAJOR_TYPE;
            Guid video = PInvoke.MFMediaType_Video;
            Guid subtype = PInvoke.MF_MT_SUBTYPE;
            Guid rgb = PInvoke.MFVideoFormat_RGB32;
            type->SetGUID(&major, &video);
            type->SetGUID(&subtype, &rgb);
            reader->SetCurrentMediaType(FirstVideoStream, null, type);
        }
        finally { type->Release(); }
    }

    private static (int Width, int Height, int Stride) ReadFormat(IMFSourceReader* reader)
    {
        IMFMediaType* type = null;
        reader->GetCurrentMediaType(FirstVideoStream, &type);
        try
        {
            Guid subtypeKey = PInvoke.MF_MT_SUBTYPE;
            Guid subtype;
            type->GetGUID(&subtypeKey, &subtype);
            if (subtype != PInvoke.MFVideoFormat_RGB32)
                throw new InvalidDataException("Media Foundation did not negotiate RGB32 video.");

            Guid sizeKey = PInvoke.MF_MT_FRAME_SIZE;
            ulong size;
            type->GetUINT64(&sizeKey, &size);
            uint width = (uint)(size >> 32);
            uint height = (uint)size;
            if (width is 0 or > 4096 || height is 0 or > 4096 || (ulong)width * height * 4 > MaxFrameBytes)
                throw new InvalidDataException($"Unsupported video size: {width} x {height}.");

            Guid strideKey = PInvoke.MF_MT_DEFAULT_STRIDE;
            int stride;
            HRESULT result = ((IMFAttributes*)type)->GetUINT32(&strideKey, (uint*)&stride);
            if (result == HRESULT.MF_E_ATTRIBUTENOTFOUND)
                PInvoke.MFGetStrideForBitmapInfoHeader(Rgb32BitmapFormat, width, &stride).ThrowOnFailure();
            else
                result.ThrowOnFailure();
            return ((int)width, (int)height, stride);
        }
        finally { type->Release(); }
    }

    private static void CopySample(IMFSample* sample, (int Width, int Height, int Stride) format, PreviewFrame frame)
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
                    try { CopyRows(start, length, scanline - start, pitch, frame); }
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
                long top = format.Stride < 0 ? -(long)format.Stride * (format.Height - 1) : 0;
                CopyRows(bytes, currentLength, top, format.Stride, frame);
            }
            finally { buffer->Unlock(); }
        }
        finally { buffer->Release(); }
    }

    private static void CopyRows(byte* buffer, uint length, long top, int stride, PreviewFrame frame)
    {
        int rowBytes = frame.Width * 4;
        long bottom = top + (long)(frame.Height - 1) * stride;
        if (buffer == null || Math.Abs((long)stride) < rowBytes ||
            Math.Min(top, bottom) < 0 || Math.Max(top, bottom) > (long)length - rowBytes)
            throw new InvalidDataException("The video sample did not contain complete RGB32 rows.");

        if (stride == rowBytes)
        {
            new ReadOnlySpan<byte>(buffer + top, frame.Pixels.Length).CopyTo(frame.Pixels);
            return;
        }

        for (int row = 0; row < frame.Height; row++)
            new ReadOnlySpan<byte>(buffer + top + (long)row * stride, rowBytes)
                .CopyTo(frame.Pixels.AsSpan(row * rowBytes, rowBytes));
    }

    private sealed class VideoSourceAttributes : IDisposable
    {
        public IMFAttributes* Pointer { get; }

        public VideoSourceAttributes()
        {
            IMFAttributes* attributes;
            PInvoke.MFCreateAttributes(&attributes, 2).ThrowOnFailure();
            Pointer = attributes;
            bool configured = false;
            try
            {
                Guid key = PInvoke.MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE;
                Guid value = PInvoke.MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_GUID;
                Pointer->SetGUID(&key, &value);
                configured = true;
            }
            finally
            {
                if (!configured)
                    Dispose();
            }
        }

        public void Dispose() => Pointer->Release();
    }

    private sealed class CaptureApartment : IDisposable
    {
        public CaptureApartment() =>
            PInvoke.CoInitializeEx(COINIT.COINIT_MULTITHREADED).ThrowOnFailure();

        public void Dispose() => PInvoke.CoUninitialize();
    }
}

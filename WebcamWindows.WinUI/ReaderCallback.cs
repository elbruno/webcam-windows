using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Windows.Win32.Foundation;
using Windows.Win32.Media.MediaFoundation;
using Windows.Win32.System.Com;

namespace WebcamWindows.WinUI;

internal sealed unsafe class ReaderCallback : IMFSourceReaderCallback.Interface, IDisposable
{
    private readonly object gate = new();
    private readonly AutoResetEvent ready = new(false);
    private readonly CancellationToken token;
    private readonly WaitHandle[] waitHandles;
    private bool closed;
    private HRESULT status;
    private MF_SOURCE_READER_FLAG flags;
    private IMFSample* pending;

    public ReaderCallback(CancellationToken token)
    {
        this.token = token;
        waitHandles = [token.WaitHandle, ready];
    }

    public IUnknown* CreateComPointer() => (IUnknown*)CallbackWrappers.Instance
        .GetOrCreateComInterfaceForObject(this, CreateComInterfaceFlags.None);

    public IMFSample* Read(IMFSourceReader* reader, uint stream, out MF_SOURCE_READER_FLAG streamFlags)
    {
        token.ThrowIfCancellationRequested();
        reader->ReadSample(stream, 0, null, null, null, null);
        int signaled = WaitHandle.WaitAny(waitHandles, TimeSpan.FromSeconds(5));
        token.ThrowIfCancellationRequested();
        if (signaled == WaitHandle.WaitTimeout)
            throw new TimeoutException("Media Foundation did not deliver a sample within five seconds.");

        lock (gate)
        {
            status.ThrowOnFailure();
            streamFlags = flags;
            IMFSample* sample = pending;
            pending = null;
            return sample;
        }
    }

    public HRESULT OnReadSample(HRESULT hrStatus, uint stream, uint streamFlags, long timestamp, IMFSample* sample)
    {
        lock (gate)
        {
            if (closed)
                return default;

            if (sample != null)
                sample->AddRef();
            if (pending != null)
                pending->Release();
            pending = sample;
            status = hrStatus;
            flags = (MF_SOURCE_READER_FLAG)streamFlags;
            ready.Set();
        }
        return default;
    }

    public HRESULT OnFlush(uint stream) => default;

    public HRESULT OnEvent(uint stream, IMFMediaEvent* mediaEvent) => default;

    public void Dispose()
    {
        lock (gate)
        {
            closed = true;
            ready.Dispose();
            if (pending != null)
            {
                pending->Release();
                pending = null;
            }
        }
    }

    private sealed class CallbackWrappers : ComWrappers
    {
        public static readonly CallbackWrappers Instance = new();
        private static readonly ComInterfaceEntry* Entry = CreateEntry();

        private static ComInterfaceEntry* CreateEntry()
        {
            var table = (IMFSourceReaderCallback.Vtbl*)RuntimeHelpers.AllocateTypeAssociatedMemory(
                typeof(CallbackWrappers), sizeof(IMFSourceReaderCallback.Vtbl));
            GetIUnknownImpl(out nint query, out nint addRef, out nint release);
            ((nint*)table)[0] = query;
            ((nint*)table)[1] = addRef;
            ((nint*)table)[2] = release;
            IMFSourceReaderCallback.PopulateVTable(table);

            var entry = (ComInterfaceEntry*)RuntimeHelpers.AllocateTypeAssociatedMemory(
                typeof(CallbackWrappers), sizeof(ComInterfaceEntry));
            *entry = new ComInterfaceEntry { IID = IMFSourceReaderCallback.IID_Guid, Vtable = (nint)table };
            return entry;
        }

        protected override ComInterfaceEntry* ComputeVtables(object obj, CreateComInterfaceFlags flags, out int count)
        {
            count = 1;
            return Entry;
        }

        protected override object CreateObject(nint externalComObject, CreateObjectFlags flags) =>
            throw new NotSupportedException();

        protected override void ReleaseObjects(System.Collections.IEnumerable objects) =>
            throw new NotSupportedException();
    }
}

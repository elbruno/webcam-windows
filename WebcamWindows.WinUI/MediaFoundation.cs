using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Media.MediaFoundation;
using Windows.Win32.System.Com;
using WebcamWindows.Core;

namespace WebcamWindows.WinUI;

internal static unsafe class MediaFoundation
{
    private const uint Version = 0x00020070;

    // MFStartup and MFShutdown are process-wide. Call them from the UI thread, once.
    public static void Start() => PInvoke.MFStartup(Version, 0).ThrowOnFailure();

    public static void Stop() => PInvoke.MFShutdown().ThrowOnFailure();

    public static IReadOnlyList<CameraDeviceInfo> Enumerate()
    {
        using var apartment = new Apartment();
        using var attributes = new VideoSourceAttributes();
        IMFActivate** devices = null;
        uint count = 0;
        try
        {
            PInvoke.MFEnumDeviceSources(attributes.Pointer, &devices, &count).ThrowOnFailure();
            var found = new List<(string Name, string Link)>();
            for (uint i = 0; i < count; i++)
            {
                found.Add((ReadString(devices[i], PInvoke.MF_DEVSOURCE_ATTRIBUTE_FRIENDLY_NAME),
                    ReadString(devices[i], PInvoke.MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_SYMBOLIC_LINK)));
            }

            // Two cameras with the same friendly name stay distinguishable in menus.
            var cameras = new List<CameraDeviceInfo>(found.Count);
            for (int i = 0; i < found.Count; i++)
            {
                string name = found[i].Name;
                bool duplicate = found.Count(other => string.Equals(other.Name, name, StringComparison.OrdinalIgnoreCase)) > 1;
                cameras.Add(new CameraDeviceInfo(duplicate ? $"{name} ({found[i].Link})" : name, found[i].Link, i));
            }
            return cameras;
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

    private static string ReadString(IMFActivate* device, Guid key)
    {
        PWSTR value = default;
        uint length;
        device->GetAllocatedString(&key, &value, &length);
        try { return new string(value.Value, 0, checked((int)length)); }
        finally { PInvoke.CoTaskMemFree(value.Value); }
    }

    internal sealed class VideoSourceAttributes : IDisposable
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

    // Media Foundation objects used by a capture thread need that thread to be in the multithreaded apartment.
    internal sealed class Apartment : IDisposable
    {
        public Apartment() => PInvoke.CoInitializeEx(COINIT.COINIT_MULTITHREADED).ThrowOnFailure();

        public void Dispose() => PInvoke.CoUninitialize();
    }

    public static bool IsExpectedFailure(Exception ex) => ex is COMException or IOException or InvalidDataException
        or TimeoutException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException
        or NotSupportedException
        || ex.HResult < 0 && (ex.HResult & unchecked((int)0xFFFF0000)) is
            unchecked((int)0xC00D0000) or unchecked((int)0x887A0000) or unchecked((int)0x80070000);
}

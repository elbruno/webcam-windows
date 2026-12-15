using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Direct3D;
using Windows.Win32.Graphics.Direct3D11;
using Windows.Win32.Graphics.Dxgi;
using Windows.Win32.Graphics.Dxgi.Common;
using Windows.Win32.Media.MediaFoundation;
using Windows.Win32.System.Com;

namespace WebcamWindows.AotProbe;

internal static unsafe class NativeProbe
{
    public static uint CountCameras()
    {
        const uint mediaFoundationVersion = 0x00020070; // MF_VERSION in mfapi.h.
        PInvoke.MFStartup(mediaFoundationVersion, 0).ThrowOnFailure();
        IMFAttributes* attributes = null;
        IMFActivate** devices = null;
        uint count = 0;
        try
        {
            PInvoke.MFCreateAttributes(&attributes, 1).ThrowOnFailure();
            Guid key = PInvoke.MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE;
            Guid value = PInvoke.MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_GUID;
            attributes->SetGUID(&key, &value);
            PInvoke.MFEnumDeviceSources(attributes, &devices, &count).ThrowOnFailure();
            return count;
        }
        finally
        {
            if (devices != null)
            {
                for (uint i = 0; i < count; i++)
                    devices[i]->Release();
                PInvoke.CoTaskMemFree(devices);
            }
            if (attributes != null)
                attributes->Release();
            PInvoke.MFShutdown().ThrowOnFailure();
        }
    }

    public static string PresentTestFrame(nint panel, uint width, uint height)
    {
        ID3D11Device* device = null;
        ID3D11DeviceContext* context = null;
        IDXGIFactory2* factory = null;
        IDXGISwapChain1* swapChain = null;
        ID3D11Texture2D* buffer = null;
        ID3D11RenderTargetView* target = null;
        try
        {
            D3D_FEATURE_LEVEL featureLevel;
            HRESULT result = PInvoke.D3D11CreateDevice(null, D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_HARDWARE, default,
                D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_BGRA_SUPPORT, null, 0,
                PInvoke.D3D11_SDK_VERSION, &device, &featureLevel, &context);
            bool hardware = result.Succeeded;
            if (!hardware)
            {
                PInvoke.D3D11CreateDevice(null, D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_WARP, default,
                    D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_BGRA_SUPPORT, null, 0,
                    PInvoke.D3D11_SDK_VERSION, &device, &featureLevel, &context).ThrowOnFailure();
            }

            Guid factoryId = IDXGIFactory2.IID_Guid;
            PInvoke.CreateDXGIFactory1(&factoryId, (void**)&factory).ThrowOnFailure();
            var description = new DXGI_SWAP_CHAIN_DESC1
            {
                Width = width,
                Height = height,
                Format = DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM,
                SampleDesc = new DXGI_SAMPLE_DESC { Count = 1 },
                BufferUsage = DXGI_USAGE.DXGI_USAGE_RENDER_TARGET_OUTPUT,
                BufferCount = 2,
                Scaling = DXGI_SCALING.DXGI_SCALING_STRETCH,
                SwapEffect = DXGI_SWAP_EFFECT.DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL,
                AlphaMode = DXGI_ALPHA_MODE.DXGI_ALPHA_MODE_IGNORE
            };
            factory->CreateSwapChainForComposition((IUnknown*)device, &description, null, &swapChain);
            Guid bufferId = ID3D11Texture2D.IID_Guid;
            swapChain->GetBuffer(0, &bufferId, (void**)&buffer);
            device->CreateRenderTargetView((ID3D11Resource*)buffer, null, &target);
            float* color = stackalloc float[] { 0.12f, 0.43f, 0.75f, 1f };
            context->ClearRenderTargetView(target, color);
            AttachSwapChain((IUnknown*)panel, (IDXGISwapChain*)swapChain);
            swapChain->Present(1, 0).ThrowOnFailure();
            return hardware ? $"hardware ({featureLevel})" :
                $"WARP software fallback ({featureLevel}); hardware creation failed with 0x{result.Value:X8}";
        }
        finally
        {
            if (target != null) target->Release();
            if (buffer != null) buffer->Release();
            if (swapChain != null) swapChain->Release();
            if (factory != null) factory->Release();
            if (context != null) context->Release();
            if (device != null) device->Release();
        }
    }

    private static void AttachSwapChain(IUnknown* panel, IDXGISwapChain* swapChain)
    {
        // WinUI's ISwapChainPanelNative ABI differs from the inbox XAML interface.
        Guid panelId = new("63aad0b8-7c24-40ff-85a8-640d944cc325");
        IUnknown* nativePanel = null;
        panel->QueryInterface(&panelId, (void**)&nativePanel).ThrowOnFailure();
        try
        {
            var setSwapChain = (delegate* unmanaged[Stdcall]<IUnknown*, IDXGISwapChain*, HRESULT>)(*(void***)nativePanel)[3];
            setSwapChain(nativePanel, swapChain).ThrowOnFailure();
        }
        finally
        {
            nativePanel->Release();
        }
    }
}

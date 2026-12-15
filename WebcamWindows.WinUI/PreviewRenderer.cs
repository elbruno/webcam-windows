using Microsoft.UI.Xaml.Controls;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Direct3D;
using Windows.Win32.Graphics.Direct3D11;
using Windows.Win32.Graphics.Dxgi;
using Windows.Win32.Graphics.Dxgi.Common;
using Windows.Win32.System.Com;
using WinRT;

namespace WebcamWindows.WinUI;

internal sealed unsafe class PreviewRenderer(SwapChainPanel panel) : IDisposable
{
    private ID3D11Device* device;
    private ID3D11DeviceContext* context;
    private IDXGISwapChain2* swapChain;
    private int width;
    private int height;

    public string Name { get; private set; } = "";

    public bool Present(PreviewFrame frame, double availableWidth, double availableHeight)
    {
        if (availableWidth <= 0 || availableHeight <= 0)
            return false;
        if (device == null)
            CreateDevice();
        if (swapChain == null || width != frame.Width || height != frame.Height)
            CreateSwapChain(frame.Width, frame.Height);
        Resize(availableWidth, availableHeight);

        Guid bufferId = ID3D11Texture2D.IID_Guid;
        ID3D11Texture2D* buffer = null;
        swapChain->GetBuffer(0, &bufferId, (void**)&buffer);
        try
        {
            fixed (byte* pixels = frame.Pixels)
                context->UpdateSubresource((ID3D11Resource*)buffer, 0, null, pixels, (uint)width * 4, 0);
        }
        finally { buffer->Release(); }

        HRESULT result = swapChain->Present(1, DXGI_PRESENT.DXGI_PRESENT_DO_NOT_WAIT);
        if (result == HRESULT.DXGI_ERROR_WAS_STILL_DRAWING)
            return false;
        result.ThrowOnFailure();
        return result.Value == 0;
    }

    public void Resize(double availableWidth, double availableHeight)
    {
        if (swapChain == null || availableWidth <= 0 || availableHeight <= 0)
            return;

        double scale = Math.Min(availableWidth / width, availableHeight / height);
        double panelWidth = width * scale;
        double panelHeight = height * scale;
        if (panel.Width == panelWidth && panel.Height == panelHeight)
            return;

        var transform = new DXGI_MATRIX_3X2_F { _11 = (float)scale, _22 = (float)scale };
        swapChain->SetMatrixTransform(&transform);
        panel.Width = panelWidth;
        panel.Height = panelHeight;
    }

    private void CreateDevice()
    {
        ID3D11Device* newDevice = null;
        ID3D11DeviceContext* newContext = null;
        HRESULT hardware = PInvoke.D3D11CreateDevice(null, D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_HARDWARE, default,
            D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_BGRA_SUPPORT, null, 0, PInvoke.D3D11_SDK_VERSION,
            &newDevice, null, &newContext);
        if (hardware.Failed)
        {
            PInvoke.D3D11CreateDevice(null, D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_WARP, default,
                D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_BGRA_SUPPORT, null, 0, PInvoke.D3D11_SDK_VERSION,
                &newDevice, null, &newContext).ThrowOnFailure();
            Name = $"D3D11 WARP fallback (hardware failed: 0x{hardware.Value:X8})";
        }
        else
        {
            Name = "D3D11 hardware renderer";
        }
        device = newDevice;
        context = newContext;
    }

    private void CreateSwapChain(int frameWidth, int frameHeight)
    {
        ReleaseSwapChain();
        IDXGIDevice* dxgi = null;
        IDXGIAdapter* adapter = null;
        IDXGIFactory2* factory = null;
        IDXGISwapChain1* chain = null;
        IDXGISwapChain2* chain2 = null;
        try
        {
            Guid dxgiId = IDXGIDevice.IID_Guid;
            device->QueryInterface(&dxgiId, (void**)&dxgi).ThrowOnFailure();
            dxgi->GetAdapter(&adapter);
            Guid factoryId = IDXGIFactory2.IID_Guid;
            adapter->GetParent(&factoryId, (void**)&factory);

            var description = new DXGI_SWAP_CHAIN_DESC1
            {
                Width = (uint)frameWidth,
                Height = (uint)frameHeight,
                Format = DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM,
                SampleDesc = new DXGI_SAMPLE_DESC { Count = 1 },
                BufferUsage = DXGI_USAGE.DXGI_USAGE_RENDER_TARGET_OUTPUT,
                BufferCount = 2,
                Scaling = DXGI_SCALING.DXGI_SCALING_STRETCH,
                SwapEffect = DXGI_SWAP_EFFECT.DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL,
                AlphaMode = DXGI_ALPHA_MODE.DXGI_ALPHA_MODE_IGNORE
            };
            factory->CreateSwapChainForComposition((IUnknown*)device, &description, null, &chain);
            Guid chainId = IDXGISwapChain2.IID_Guid;
            chain->QueryInterface(&chainId, (void**)&chain2).ThrowOnFailure();
            Attach(chain);
            swapChain = chain2;
            chain2 = null;
            width = frameWidth;
            height = frameHeight;
            panel.Width = 0;
            panel.Height = 0;
        }
        finally
        {
            if (chain2 != null) chain2->Release();
            if (chain != null) chain->Release();
            if (factory != null) factory->Release();
            if (adapter != null) adapter->Release();
            if (dxgi != null) dxgi->Release();
        }
    }

    private void Attach(IDXGISwapChain1* chain)
    {
        nint inspectable = MarshalInspectable<SwapChainPanel>.FromManaged(panel);
        IUnknown* native = null;
        try
        {
            // This is the WinUI 3 ISwapChainPanelNative IID, not the inbox XAML IID.
            Guid id = new("63aad0b8-7c24-40ff-85a8-640d944cc325");
            ((IUnknown*)inspectable)->QueryInterface(&id, (void**)&native).ThrowOnFailure();
            var setSwapChain = (delegate* unmanaged[Stdcall]<IUnknown*, IDXGISwapChain1*, HRESULT>)(*(void***)native)[3];
            setSwapChain(native, chain).ThrowOnFailure();
        }
        finally
        {
            if (native != null)
                native->Release();
            MarshalInspectable<SwapChainPanel>.DisposeAbi(inspectable);
        }
    }

    public void Clear()
    {
        Dispose();
        panel.Width = 0;
        panel.Height = 0;
    }

    public void Dispose()
    {
        try { ReleaseSwapChain(); }
        finally
        {
            if (context != null) context->Release();
            if (device != null) device->Release();
            context = null;
            device = null;
        }
    }

    private void ReleaseSwapChain()
    {
        if (swapChain == null)
            return;
        try { Attach(null); }
        finally
        {
            swapChain->Release();
            swapChain = null;
        }
    }
}

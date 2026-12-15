using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Win32.SafeHandles;
using WebcamWindows.Core;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Direct3D;
using Windows.Win32.Graphics.Direct3D11;
using Windows.Win32.Graphics.Dxgi;
using Windows.Win32.Graphics.Dxgi.Common;
using Windows.Win32.System.Com;
using WinRT;

namespace WebcamWindows.WinUI;

// One camera picture placed in the window. Destination is in device independent pixels and the crop is
// normalized to the camera picture, so a zoomed or focused view only changes these numbers.
internal readonly record struct SceneTile(
    FrameMailbox Mailbox, RectI Destination, float CropLeft, float CropTop, float CropRight, float CropBottom);

internal sealed class Scene(uint backgroundArgb, IReadOnlyList<SceneTile> tiles)
{
    public uint BackgroundArgb { get; } = backgroundArgb;
    public IReadOnlyList<SceneTile> Tiles { get; } = tiles;
}

internal sealed record CapturedImage(int Width, int Height, byte[] Bgra);

// Draws the cameras with Direct3D 11 on a dedicated thread. The UI thread only publishes immutable scenes, so
// layout, menus and input never wait for the GPU, and a slow display never delays the camera.
internal sealed unsafe class Compositor : IDisposable
{
    private const int MaxSize = 16384;
    private const uint MicrosoftVendorId = 0x1414;
    private const uint FrameLatencyFlag = (uint)DXGI_SWAP_CHAIN_FLAG.DXGI_SWAP_CHAIN_FLAG_FRAME_LATENCY_WAITABLE_OBJECT;

    private readonly SwapChainPanel panel;
    private readonly DispatcherQueue queue;
    private readonly Thread thread;
    private readonly ManualResetEventSlim stop = new();
    private readonly AutoResetEvent wake = new(false);
    private readonly Action wakeAction;
    private readonly object gate = new();
    private readonly ConcurrentQueue<TaskCompletionSource<CapturedImage>> captures = new();
    private readonly Dictionary<FrameMailbox, TileTextures> textures = [];
    private readonly HashSet<FrameMailbox> hooked = [];
    private Scene? scene;
    private int sceneVersion;
    private int appliedSceneVersion = -1;
    private int requestedWidth;
    private int requestedHeight;
    private float requestedScaleX = 1;
    private float requestedScaleY = 1;
    private bool disposed;
    private volatile string description = "Starting";
    private volatile string? lastError;

    private ID3D11Device* device;
    private ID3D11DeviceContext* context;
    private IDXGISwapChain2* swapChain;
    private ID3D11RenderTargetView* backBufferView;
    private ID3D11VertexShader* vertexShader;
    private ID3D11PixelShader* pixelShader;
    private ID3D11SamplerState* sampler;
    private ID3D11Buffer* constants;
    private ManualResetEvent? latencyWait;
    private int chainWidth;
    private int chainHeight;
    private float chainScaleX;
    private float chainScaleY;
    private bool useWarp;
    private int deviceFailures;
    private int deviceLosses;
    private int simulatedLoss;

    public Compositor(SwapChainPanel panel)
    {
        this.panel = panel;
        queue = panel.DispatcherQueue;
        wakeAction = () => wake.Set();
        thread = new Thread(Run) { IsBackground = true, Name = "Compositor" };
        thread.Start();
    }

    // Frames shown per second, as opposed to frames the cameras delivered.
    public RateCounter PresentRate { get; } = new();

    public string Description => description;

    public string? LastError => lastError;

    // How many times the graphics device was lost and rebuilt.
    public int DeviceLosses => Volatile.Read(ref deviceLosses);

    // Makes the next frame fail like a removed graphics device, so the recovery path can be tested without a driver reset.
    public void SimulateDeviceLoss()
    {
        Volatile.Write(ref simulatedLoss, 1);
        wake.Set();
    }

    public void SetViewport(int pixelWidth, int pixelHeight, double scaleX, double scaleY)
    {
        lock (gate)
        {
            requestedWidth = Math.Clamp(pixelWidth, 0, MaxSize);
            requestedHeight = Math.Clamp(pixelHeight, 0, MaxSize);
            requestedScaleX = (float)Math.Max(scaleX, 0.25);
            requestedScaleY = (float)Math.Max(scaleY, 0.25);
        }
        wake.Set();
    }

    public void SetScene(Scene newScene)
    {
        lock (gate)
        {
            var wanted = newScene.Tiles.Select(tile => tile.Mailbox).ToHashSet();
            foreach (FrameMailbox mailbox in hooked.Where(mailbox => !wanted.Contains(mailbox)).ToList())
            {
                mailbox.Published = null;
                hooked.Remove(mailbox);
            }
            foreach (FrameMailbox mailbox in wanted)
            {
                if (hooked.Add(mailbox))
                    mailbox.Published = wakeAction;
            }
            scene = newScene;
            sceneVersion++;
        }
        wake.Set();
    }

    // Returns the next presented frame as a BGRA bitmap. Used by the automated smoke tests.
    public Task<CapturedImage> CaptureAsync()
    {
        var completion = new TaskCompletionSource<CapturedImage>(TaskCreationOptions.RunContinuationsAsynchronously);
        captures.Enqueue(completion);
        wake.Set();
        return completion.Task;
    }

    private void Run()
    {
        while (true)
        {
            WaitHandle.WaitAny([stop.WaitHandle, wake]);
            if (stop.IsSet)
                break;

            try
            {
                Render();
                deviceFailures = 0;
            }
            catch (Exception ex)
            {
                bool lost = IsDeviceLoss(ex);
                if (lost)
                    Interlocked.Increment(ref deviceLosses);
                lastError = lost ? $"Graphics device lost (0x{ex.HResult:X8}). Recovering." : ex.Message;
                description = lost ? "Recovering" : "Error";
                ReleaseDevice();
                deviceFailures++;
                useWarp = useWarp || deviceFailures >= 3;
                if (stop.Wait(Math.Min(1000, 100 * deviceFailures)))
                    break;
                wake.Set();
            }
        }

        FailCaptures(new OperationCanceledException());
        ReleaseDevice();
    }

    private void Render()
    {
        int width, height;
        float scaleX, scaleY;
        Scene? current;
        int version;
        lock (gate)
        {
            (width, height, scaleX, scaleY) = (requestedWidth, requestedHeight, requestedScaleX, requestedScaleY);
            current = scene;
            version = sceneVersion;
        }
        if (width <= 0 || height <= 0 || current is null)
        {
            FailCaptures(new InvalidOperationException("Nothing is shown yet."));
            return;
        }

        EnsureDevice();
        bool changed = EnsureSwapChain(width, height, scaleX, scaleY) || version != appliedSceneVersion;
        if (Interlocked.Exchange(ref simulatedLoss, 0) == 1)
            throw new COMException("Simulated graphics device loss.", HRESULT.DXGI_ERROR_DEVICE_REMOVED.Value);
        latencyWait?.WaitOne(250);

        foreach (SceneTile tile in current.Tiles)
        {
            bool fresh = !textures.TryGetValue(tile.Mailbox, out TileTextures? tileTextures);
            if (fresh)
                textures[tile.Mailbox] = tileTextures = new TileTextures();

            long sequence = tile.Mailbox.Sequence;
            VideoFrame? frame = tile.Mailbox.TakeLatest() ?? (fresh ? tile.Mailbox.Displayed : null);
            if (frame is not null)
            {
                tileTextures!.Upload(device, context, frame);
                tile.Mailbox.DisplayRate.Record(Clock.Ticks);
                changed = true;
            }
            if (sequence != tileTextures!.Sequence)
            {
                tileTextures.Sequence = sequence;
                if (!tile.Mailbox.HasPicture)
                    tileTextures.Invalidate();
                changed = true;
            }
        }
        if (textures.Count > current.Tiles.Count)
            DropUnusedTextures(current);

        if (!changed && captures.IsEmpty)
            return;

        Draw(current, scaleX, scaleY);
        CompleteCaptures();
        HRESULT result = swapChain->Present(1, 0);
        if (result.Failed)
            Marshal.ThrowExceptionForHR(result.Value);
        appliedSceneVersion = version;
        PresentRate.Record(Clock.Ticks);
        lastError = null;
    }

    private void Draw(Scene current, float scaleX, float scaleY)
    {
        uint argb = current.BackgroundArgb;
        float* color = stackalloc float[4]
        {
            ((argb >> 16) & 0xFF) / 255f, ((argb >> 8) & 0xFF) / 255f, (argb & 0xFF) / 255f, 1f
        };
        ID3D11RenderTargetView* targetView = backBufferView;
        context->OMSetRenderTargets(1, &targetView, null);
        context->ClearRenderTargetView(backBufferView, color);

        context->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY.D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        context->VSSetShader(vertexShader, null, 0);
        context->PSSetShader(pixelShader, null, 0);
        ID3D11SamplerState* samplerState = sampler;
        context->PSSetSamplers(0, 1, &samplerState);
        ID3D11Buffer* buffer = constants;
        context->VSSetConstantBuffers(0, 1, &buffer);
        context->PSSetConstantBuffers(0, 1, &buffer);

        ID3D11ShaderResourceView** views = stackalloc ID3D11ShaderResourceView*[2];
        foreach (SceneTile tile in current.Tiles)
        {
            if (!textures.TryGetValue(tile.Mailbox, out TileTextures? tileTextures) || !tileTextures.HasContent)
                continue;

            int left = Math.Clamp((int)Math.Round(tile.Destination.X * scaleX), 0, chainWidth);
            int top = Math.Clamp((int)Math.Round(tile.Destination.Y * scaleY), 0, chainHeight);
            int right = Math.Clamp((int)Math.Round(tile.Destination.Right * scaleX), 0, chainWidth);
            int bottom = Math.Clamp((int)Math.Round(tile.Destination.Bottom * scaleY), 0, chainHeight);
            if (right <= left || bottom <= top)
                continue;

            var viewport = new D3D11_VIEWPORT
            {
                TopLeftX = left,
                TopLeftY = top,
                Width = right - left,
                Height = bottom - top,
                MinDepth = 0,
                MaxDepth = 1
            };
            context->RSSetViewports(1, &viewport);

            var values = new TileConstants
            {
                Left = tile.CropLeft,
                Top = tile.CropTop,
                Right = tile.CropRight,
                Bottom = tile.CropBottom,
                Format = (uint)tileTextures.Format,
                Width = (uint)tileTextures.Width,
                Height = (uint)tileTextures.Height,
                HighDefinition = tileTextures.Height >= 720 ? 1u : 0u
            };
            context->UpdateSubresource((ID3D11Resource*)constants, 0, null, &values, 0, 0);

            views[0] = tileTextures.View0;
            views[1] = tileTextures.View1;
            context->PSSetShaderResources(0, 2, views);
            context->Draw(3, 0);
        }

        ID3D11ShaderResourceView** none = stackalloc ID3D11ShaderResourceView*[2] { null, null };
        context->PSSetShaderResources(0, 2, none);
    }

    private void CompleteCaptures()
    {
        if (captures.IsEmpty)
            return;

        ID3D11Texture2D* backBuffer = null;
        ID3D11Texture2D* staging = null;
        try
        {
            Guid id = ID3D11Texture2D.IID_Guid;
            swapChain->GetBuffer(0, &id, (void**)&backBuffer);
            D3D11_TEXTURE2D_DESC description;
            backBuffer->GetDesc(&description);
            description.Usage = D3D11_USAGE.D3D11_USAGE_STAGING;
            description.BindFlags = 0;
            description.CPUAccessFlags = D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_READ;
            description.MiscFlags = 0;
            device->CreateTexture2D(&description, null, &staging);
            context->CopyResource((ID3D11Resource*)staging, (ID3D11Resource*)backBuffer);

            D3D11_MAPPED_SUBRESOURCE mapped;
            context->Map((ID3D11Resource*)staging, 0, D3D11_MAP.D3D11_MAP_READ, 0, &mapped);
            var bytes = new byte[(int)description.Width * (int)description.Height * 4];
            try
            {
                for (int row = 0; row < description.Height; row++)
                {
                    new ReadOnlySpan<byte>((byte*)mapped.pData + (long)row * mapped.RowPitch, (int)description.Width * 4)
                        .CopyTo(bytes.AsSpan(row * (int)description.Width * 4));
                }
            }
            finally { context->Unmap((ID3D11Resource*)staging, 0); }

            var image = new CapturedImage((int)description.Width, (int)description.Height, bytes);
            while (captures.TryDequeue(out var completion))
                completion.TrySetResult(image);
        }
        catch (Exception ex) when (!IsDeviceLoss(ex))
        {
            FailCaptures(ex);
        }
        finally
        {
            if (staging != null) staging->Release();
            if (backBuffer != null) backBuffer->Release();
        }
    }

    private void FailCaptures(Exception error)
    {
        while (captures.TryDequeue(out var completion))
            completion.TrySetException(error);
    }

    private void DropUnusedTextures(Scene current)
    {
        var used = current.Tiles.Select(tile => tile.Mailbox).ToHashSet();
        foreach (FrameMailbox mailbox in textures.Keys.Where(mailbox => !used.Contains(mailbox)).ToList())
        {
            textures[mailbox].Dispose();
            textures.Remove(mailbox);
        }
    }

    // Names the adapter that really draws. A machine without a GPU, such as a virtual machine, reports a hardware device
    // that is the Microsoft Basic Render Driver, which runs on the CPU.
    private static string DescribeAdapter(ID3D11Device* created)
    {
        IDXGIDevice* dxgi = null;
        IDXGIAdapter* adapter = null;
        try
        {
            Guid id = IDXGIDevice.IID_Guid;
            created->QueryInterface(&id, (void**)&dxgi).ThrowOnFailure();
            dxgi->GetAdapter(&adapter);
            DXGI_ADAPTER_DESC adapterDescription = adapter->GetDesc();
            string name = adapterDescription.Description.ToString().TrimEnd('\0', ' ');
            bool software = adapterDescription.VendorId == MicrosoftVendorId;
            return software ? $"Direct3D 11 software renderer ({name})" : $"Direct3D 11 on {name}";
        }
        catch (COMException)
        {
            return "Direct3D 11 hardware renderer";
        }
        finally
        {
            if (adapter != null) adapter->Release();
            if (dxgi != null) dxgi->Release();
        }
    }

    private void EnsureDevice()
    {
        if (device != null)
            return;

        ID3D11Device* newDevice = null;
        ID3D11DeviceContext* newContext = null;
        HRESULT hardware = useWarp ? new HRESULT(unchecked((int)0x80004005)) : PInvoke.D3D11CreateDevice(null,
            D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_HARDWARE, default, D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_BGRA_SUPPORT,
            null, 0, PInvoke.D3D11_SDK_VERSION, &newDevice, null, &newContext);
        if (hardware.Failed)
        {
            PInvoke.D3D11CreateDevice(null, D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_WARP, default,
                D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_BGRA_SUPPORT, null, 0, PInvoke.D3D11_SDK_VERSION,
                &newDevice, null, &newContext).ThrowOnFailure();
            description = useWarp ? "Direct3D 11 software renderer (WARP)" : $"Direct3D 11 software renderer (hardware failed: 0x{hardware.Value:X8})";
        }
        else
        {
            description = DescribeAdapter(newDevice);
        }
        device = newDevice;
        context = newContext;

        fixed (byte* vertex = ShaderBytecode.Vertex)
        fixed (byte* pixel = ShaderBytecode.Pixel)
        {
            ID3D11VertexShader* createdVertex = null;
            ID3D11PixelShader* createdPixel = null;
            device->CreateVertexShader(vertex, (nuint)ShaderBytecode.Vertex.Length, null, &createdVertex);
            device->CreatePixelShader(pixel, (nuint)ShaderBytecode.Pixel.Length, null, &createdPixel);
            vertexShader = createdVertex;
            pixelShader = createdPixel;
        }

        var samplerDescription = new D3D11_SAMPLER_DESC
        {
            Filter = D3D11_FILTER.D3D11_FILTER_MIN_MAG_MIP_LINEAR,
            AddressU = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP,
            AddressV = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP,
            AddressW = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP,
            ComparisonFunc = D3D11_COMPARISON_FUNC.D3D11_COMPARISON_NEVER,
            MaxLOD = float.MaxValue
        };
        ID3D11SamplerState* createdSampler = null;
        device->CreateSamplerState(&samplerDescription, &createdSampler);
        sampler = createdSampler;

        var bufferDescription = new D3D11_BUFFER_DESC
        {
            ByteWidth = (uint)sizeof(TileConstants),
            Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT,
            BindFlags = D3D11_BIND_FLAG.D3D11_BIND_CONSTANT_BUFFER
        };
        ID3D11Buffer* createdBuffer = null;
        device->CreateBuffer(&bufferDescription, null, &createdBuffer);
        constants = createdBuffer;
    }

    // Returns true when the swap chain was created or resized, which means the picture must be drawn again.
    private bool EnsureSwapChain(int width, int height, float scaleX, float scaleY)
    {
        if (swapChain == null)
        {
            CreateSwapChain(width, height);
        }
        else if (width != chainWidth || height != chainHeight)
        {
            backBufferView->Release();
            backBufferView = null;
            swapChain->ResizeBuffers(0, (uint)width, (uint)height, DXGI_FORMAT.DXGI_FORMAT_UNKNOWN, FrameLatencyFlag);
            CreateBackBufferView();
        }
        else if (scaleX == chainScaleX && scaleY == chainScaleY)
        {
            return false;
        }

        // The buffer holds device pixels, so the compositor shrinks it by the DPI scale to land 1:1 on screen.
        var transform = new DXGI_MATRIX_3X2_F { _11 = 1f / scaleX, _22 = 1f / scaleY };
        swapChain->SetMatrixTransform(&transform);
        (chainWidth, chainHeight, chainScaleX, chainScaleY) = (width, height, scaleX, scaleY);
        return true;
    }

    private void CreateSwapChain(int width, int height)
    {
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

            var swapChainDescription = new DXGI_SWAP_CHAIN_DESC1
            {
                Width = (uint)width,
                Height = (uint)height,
                Format = DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM,
                SampleDesc = new DXGI_SAMPLE_DESC { Count = 1 },
                BufferUsage = DXGI_USAGE.DXGI_USAGE_RENDER_TARGET_OUTPUT,
                BufferCount = 2,
                Scaling = DXGI_SCALING.DXGI_SCALING_STRETCH,
                SwapEffect = DXGI_SWAP_EFFECT.DXGI_SWAP_EFFECT_FLIP_DISCARD,
                AlphaMode = DXGI_ALPHA_MODE.DXGI_ALPHA_MODE_IGNORE,
                Flags = DXGI_SWAP_CHAIN_FLAG.DXGI_SWAP_CHAIN_FLAG_FRAME_LATENCY_WAITABLE_OBJECT
            };
            factory->CreateSwapChainForComposition((IUnknown*)device, &swapChainDescription, null, &chain);
            Guid chainId = IDXGISwapChain2.IID_Guid;
            chain->QueryInterface(&chainId, (void**)&chain2).ThrowOnFailure();

            chain2->SetMaximumFrameLatency(1);
            HANDLE handle = chain2->GetFrameLatencyWaitableObject();
            latencyWait?.Dispose();
            latencyWait = new ManualResetEvent(false) { SafeWaitHandle = new SafeWaitHandle(handle, true) };

            swapChain = chain2;
            chain2 = null;
            CreateBackBufferView();
            AttachOnUiThread(swapChain);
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

    private void CreateBackBufferView()
    {
        ID3D11Texture2D* buffer = null;
        Guid id = ID3D11Texture2D.IID_Guid;
        swapChain->GetBuffer(0, &id, (void**)&buffer);
        try
        {
            ID3D11RenderTargetView* view = null;
            device->CreateRenderTargetView((ID3D11Resource*)buffer, null, &view);
            backBufferView = view;
        }
        finally { buffer->Release(); }
    }

    // SwapChainPanel is a XAML object, so only the UI thread may attach a swap chain to it.
    private void AttachOnUiThread(IDXGISwapChain2* chain)
    {
        chain->AddRef();
        nint pointer = (nint)chain;
        bool queued = queue.TryEnqueue(() =>
        {
            var owned = (IDXGISwapChain2*)pointer;
            try
            {
                if (!disposed)
                    Attach((IDXGISwapChain1*)owned);
            }
            catch (Exception ex) { lastError = ex.Message; }
            finally { owned->Release(); }
        });
        if (!queued)
            chain->Release();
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

    private void ReleaseDevice()
    {
        foreach (TileTextures tileTextures in textures.Values)
            tileTextures.Dispose();
        textures.Clear();
        appliedSceneVersion = -1;

        if (backBufferView != null) backBufferView->Release();
        if (swapChain != null) swapChain->Release();
        if (constants != null) constants->Release();
        if (sampler != null) sampler->Release();
        if (pixelShader != null) pixelShader->Release();
        if (vertexShader != null) vertexShader->Release();
        if (context != null)
        {
            context->ClearState();
            context->Flush();
            context->Release();
        }
        if (device != null) device->Release();
        backBufferView = null;
        swapChain = null;
        constants = null;
        sampler = null;
        pixelShader = null;
        vertexShader = null;
        context = null;
        device = null;
        latencyWait?.Dispose();
        latencyWait = null;
        chainWidth = chainHeight = 0;
    }

    private static bool IsDeviceLoss(Exception ex) =>
        ex.HResult == HRESULT.DXGI_ERROR_DEVICE_REMOVED.Value || ex.HResult == HRESULT.DXGI_ERROR_DEVICE_RESET.Value;

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;

        lock (gate)
        {
            foreach (FrameMailbox mailbox in hooked)
                mailbox.Published = null;
            hooked.Clear();
        }
        stop.Set();
        wake.Set();
        thread.Join(TimeSpan.FromSeconds(3));
        try { Attach(null); }
        catch (Exception) { }
    }

    private struct TileConstants
    {
        public float Left;
        public float Top;
        public float Right;
        public float Bottom;
        public uint Format;
        public uint Width;
        public uint Height;
        public uint HighDefinition;
    }
}

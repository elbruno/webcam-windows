using Windows.Win32;
using Windows.Win32.Graphics.Direct3D11;
using Windows.Win32.Graphics.Dxgi.Common;

namespace WebcamWindows.WinUI;

// The GPU copy of one camera picture. NV12 uses two planes, the other formats use one.
internal sealed unsafe class TileTextures : IDisposable
{
    private ID3D11Texture2D* plane0;
    private ID3D11Texture2D* plane1;
    private ID3D11ShaderResourceView* view0;
    private ID3D11ShaderResourceView* view1;
    private int width;
    private int height;
    private PixelFormat format;

    public ID3D11ShaderResourceView* View0 => view0;
    public ID3D11ShaderResourceView* View1 => view1;
    public PixelFormat Format => format;
    public int Width => width;
    public int Height => height;
    public bool HasContent { get; private set; }
    public long Sequence { get; set; }

    public void Upload(ID3D11Device* device, ID3D11DeviceContext* context, VideoFrame frame)
    {
        if (plane0 == null || !frame.Matches(width, height, format))
        {
            Release();
            Create(device, frame);
        }

        fixed (byte* data = frame.Data)
        {
            context->UpdateSubresource((ID3D11Resource*)plane0, 0, null, data, (uint)frame.Pitch, 0);
            if (frame.Format == PixelFormat.Nv12)
                context->UpdateSubresource((ID3D11Resource*)plane1, 0, null, data + frame.ChromaOffset, (uint)frame.Pitch, 0);
        }
        HasContent = true;
    }

    public void Invalidate() => HasContent = false;

    private void Create(ID3D11Device* device, VideoFrame frame)
    {
        switch (frame.Format)
        {
            case PixelFormat.Bgra:
                CreatePlane(device, frame.Width, frame.Height, DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM, out plane0, out view0);
                break;
            case PixelFormat.Yuy2:
                CreatePlane(device, frame.Width / 2, frame.Height, DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM, out plane0, out view0);
                break;
            default:
                CreatePlane(device, frame.Width, frame.Height, DXGI_FORMAT.DXGI_FORMAT_R8_UNORM, out plane0, out view0);
                CreatePlane(device, frame.Width / 2, frame.Height / 2, DXGI_FORMAT.DXGI_FORMAT_R8G8_UNORM, out plane1, out view1);
                break;
        }
        width = frame.Width;
        height = frame.Height;
        format = frame.Format;
    }

    private static void CreatePlane(ID3D11Device* device, int planeWidth, int planeHeight, DXGI_FORMAT planeFormat,
        out ID3D11Texture2D* texture, out ID3D11ShaderResourceView* view)
    {
        var description = new D3D11_TEXTURE2D_DESC
        {
            Width = (uint)planeWidth,
            Height = (uint)planeHeight,
            MipLevels = 1,
            ArraySize = 1,
            Format = planeFormat,
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1 },
            Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT,
            BindFlags = D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE
        };
        ID3D11Texture2D* createdTexture = null;
        device->CreateTexture2D(&description, null, &createdTexture);
        ID3D11ShaderResourceView* createdView = null;
        try { device->CreateShaderResourceView((ID3D11Resource*)createdTexture, null, &createdView); }
        catch
        {
            createdTexture->Release();
            throw;
        }
        texture = createdTexture;
        view = createdView;
    }

    private void Release()
    {
        HasContent = false;
        if (view1 != null) view1->Release();
        if (view0 != null) view0->Release();
        if (plane1 != null) plane1->Release();
        if (plane0 != null) plane0->Release();
        view0 = view1 = null;
        plane0 = plane1 = null;
        width = height = 0;
    }

    public void Dispose() => Release();
}

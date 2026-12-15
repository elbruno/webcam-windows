// Composites one camera into a rectangle of the window. A single triangle covers the viewport, and the crop
// rectangle selects the visible part of the camera picture, so zoom and focus areas cost no CPU time.

cbuffer Tile : register(b0)
{
    float4 crop;  // left, top, right, bottom in texture coordinates
    uint4 info;   // x: format (0 BGRA, 1 NV12, 2 YUY2), y: frame width, z: frame height, w: 1 for BT.709 colors
};

Texture2D<float4> plane0 : register(t0);  // BGRA picture, NV12 luma, or packed YUY2 texels
Texture2D<float2> plane1 : register(t1);  // NV12 chroma
SamplerState linearClamp : register(s0);

struct VertexOutput
{
    float4 position : SV_Position;
    float2 uv : TEXCOORD0;
};

VertexOutput VertexMain(uint id : SV_VertexID)
{
    float2 corner = float2((id << 1) & 2, id & 2);
    VertexOutput output;
    output.position = float4(corner.x * 2 - 1, 1 - corner.y * 2, 0, 1);
    output.uv = lerp(crop.xy, crop.zw, corner);
    return output;
}

// Limited-range YCbCr, which is what cameras and the Media Foundation converters produce.
float3 YuvToRgb(float y, float2 chroma, bool highDefinition)
{
    float c = (y - 16.0 / 255.0) * 1.164383;
    float d = chroma.x - 128.0 / 255.0;
    float e = chroma.y - 128.0 / 255.0;
    if (highDefinition)
        return float3(c + 1.792741 * e, c - 0.213249 * d - 0.532909 * e, c + 2.112402 * d);
    return float3(c + 1.596027 * e, c - 0.391762 * d - 0.812968 * e, c + 2.017232 * d);
}

float4 PixelMain(VertexOutput input) : SV_Target
{
    [branch]
    if (info.x == 0)
        return float4(plane0.Sample(linearClamp, input.uv).rgb, 1);

    [branch]
    if (info.x == 1)
    {
        float y = plane0.Sample(linearClamp, input.uv).r;
        float2 chroma = plane1.Sample(linearClamp, input.uv).rg;
        return float4(saturate(YuvToRgb(y, chroma, info.w != 0)), 1);
    }

    int2 pixel = (int2)clamp(input.uv * float2(info.y, info.z), 0, float2(info.y - 1, info.z - 1));
    float4 packedTexel = plane0.Load(int3(pixel.x >> 1, pixel.y, 0));
    float luma = (pixel.x & 1) ? packedTexel.b : packedTexel.r;
    return float4(saturate(YuvToRgb(luma, packedTexel.ga, info.w != 0)), 1);
}

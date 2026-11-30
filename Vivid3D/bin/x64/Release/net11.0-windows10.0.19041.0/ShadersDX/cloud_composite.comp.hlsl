// Ported from ShadersVK/cloud_composite.comp
// Full-res composite with bilinear upsample from half-res cloud buffer.
RWTexture2D<float4> ioHdr : register(u0);
Texture2D uCloudHalf : register(t1);
SamplerState sCloudHalf : register(s1);

[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    int2 coords = int2(id.xy);
    uint w, h;
    ioHdr.GetDimensions(w, h);
    if (coords.x >= (int)w || coords.y >= (int)h) return;

    float2 uv = (float2(coords) + 0.5) / float2(w, h);
    float4 cloud = uCloudHalf.SampleLevel(sCloudHalf, uv, 0.0);
    if (cloud.a < 1e-4) return;

    float a = saturate(cloud.a);
    float4 hdr = ioHdr[coords];
    float3 outRgb = hdr.rgb * (1.0 - a) + max(cloud.rgb, float3(0.0, 0.0, 0.0));
    ioHdr[coords] = float4(outRgb, hdr.a);
}

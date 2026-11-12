// Ported from ShadersVK/hiz_downsample.comp
// Bindings:
//   t0/s0 (space0) - uInputMip  (binding 0)
//   u1    (space0) - uOutputMip (r32f, write-only storage image -> RWTexture2D<float>, binding 1)
//   b0             - PushConstants (push_constant Constants)

Texture2D uInputMip : register(t0, space0);
SamplerState uInputMip_s : register(s0, space0);
RWTexture2D<float> uOutputMip : register(u1, space0);

cbuffer PushConstants : register(b0)
{
    float2 uInvSize; // 1.0 / inputMipSize
};

[numthreads(16, 16, 1)]
void main(uint3 dispatchThreadID : SV_DispatchThreadID)
{
    int2 pos = int2(dispatchThreadID.xy);
    uint outW, outH;
    uOutputMip.GetDimensions(outW, outH);
    int2 outSize = int2(outW, outH);
    if (pos.x >= outSize.x || pos.y >= outSize.y) return;

    // We sample the 4 parent texels from the previous mip level using Load (texelFetch)
    int2 srcPos = pos * 2;
    float d0 = uInputMip.Load(int3(srcPos + int2(0, 0), 0)).r;
    float d1 = uInputMip.Load(int3(srcPos + int2(1, 0), 0)).r;
    float d2 = uInputMip.Load(int3(srcPos + int2(0, 1), 0)).r;
    float d3 = uInputMip.Load(int3(srcPos + int2(1, 1), 0)).r;

    // Filter out skybox depth (values >= 9999.0) when calculating the max occluder depth
    float v0 = (d0 < 9999.0) ? d0 : 0.0;
    float v1 = (d1 < 9999.0) ? d1 : 0.0;
    float v2 = (d2 < 9999.0) ? d2 : 0.0;
    float v3 = (d3 < 9999.0) ? d3 : 0.0;

    float maxDepth = max(max(v0, v1), max(v2, v3));
    if (maxDepth == 0.0)
    {
        maxDepth = 10000.0; // All 4 pixels were skybox
    }

    uOutputMip[pos] = maxDepth;
}

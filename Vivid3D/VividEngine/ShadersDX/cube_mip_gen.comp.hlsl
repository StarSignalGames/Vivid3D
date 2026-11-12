// Explicit 2×2 box downsample — matches Vulkan GenerateCubeMipmaps linear blit
// (SampleLevel from previous mip at half-res destinations).
TextureCube uSrc : register(t0, space0);
SamplerState uSrc_s : register(s0, space0);
RWTexture2DArray<float4> oDst : register(u1, space0);

float3 GetCubeDirection(float2 uv, int face)
{
    float2 tex = uv * 2.0 - 1.0;
    float3 dir = float3(0, 0, 1);
    if (face == 0) dir = float3(1.0, -tex.y, -tex.x);
    else if (face == 1) dir = float3(-1.0, -tex.y, tex.x);
    else if (face == 2) dir = float3(tex.x, 1.0, tex.y);
    else if (face == 3) dir = float3(tex.x, -1.0, -tex.y);
    else if (face == 4) dir = float3(tex.x, -tex.y, 1.0);
    else if (face == 5) dir = float3(-tex.x, -tex.y, -1.0);
    return normalize(dir);
}

[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    uint w, h, layers;
    oDst.GetDimensions(w, h, layers);
    if (id.x >= w || id.y >= h || id.z >= layers)
        return;

    // Center of destination texel in [0,1], then 2×2 taps in parent mip (Vulkan blit linear).
    float2 uv = (float2(id.xy) + 0.5) / float2(w, h);
    float2 texel = 1.0 / float2(max(w * 2u, 1u), max(h * 2u, 1u));
    float2 base = uv - texel * 0.5;
    float3 c0 = uSrc.SampleLevel(uSrc_s, GetCubeDirection(base + float2(0, 0) * texel, (int)id.z), 0).rgb;
    float3 c1 = uSrc.SampleLevel(uSrc_s, GetCubeDirection(base + float2(1, 0) * texel, (int)id.z), 0).rgb;
    float3 c2 = uSrc.SampleLevel(uSrc_s, GetCubeDirection(base + float2(0, 1) * texel, (int)id.z), 0).rgb;
    float3 c3 = uSrc.SampleLevel(uSrc_s, GetCubeDirection(base + float2(1, 1) * texel, (int)id.z), 0).rgb;
    oDst[id] = float4(0.25 * (c0 + c1 + c2 + c3), 1.0);
}

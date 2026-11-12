// Equirectangular HDR → cubemap (face array as Texture2DArray UAV).
Texture2D uEquirectangularMap : register(t0, space0);
SamplerState uEquirectangularMap_s : register(s0, space0);
RWTexture2DArray<float4> oCubemap : register(u1, space0);

static const float PI = 3.14159265359;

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

[numthreads(16, 16, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    uint w, h, layers;
    oCubemap.GetDimensions(w, h, layers);
    if (id.x >= w || id.y >= h || id.z >= layers)
        return;

    float2 uv = float2(id.xy) / float2(w, h);
    float3 v = GetCubeDirection(uv, (int)id.z);
    float phi = atan2(v.z, v.x);
    float theta = acos(clamp(v.y, -1.0, 1.0));
    float2 equiUV = float2((phi + PI) / (2.0 * PI), theta / PI);
    // Match Vulkan equi_to_cube.comp — no peak compression (that crushed the cyan hemisphere).
    float3 color = uEquirectangularMap.SampleLevel(uEquirectangularMap_s, equiUV, 0).rgb;
    if (any(isnan(color)) || any(isinf(color)))
        color = float3(0.0, 0.0, 0.0);
    else
        color = max(color, float3(0.0, 0.0, 0.0));
    oCubemap[id] = float4(color, 1.0);
}

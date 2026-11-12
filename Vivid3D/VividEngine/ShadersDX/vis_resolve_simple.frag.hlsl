// DX12 vis resolve — maths aligned with ShadersVK/vis_resolve.frag (non-ODO path).
// Analytic UV grads + SampleGrad via ResourceDescriptorHeap (map indices = heap indices).
//
// Bindings:
//   t1–t4 space0 — indices / meshes / instances / materials
//   t0 space1    — uVisBuffer (Texture2D<uint2>)
//   b0           — PushConstants
//
// MRTs match DX12 deferred lighting: AlbedoRough, NormalMetallic, VelocityAO (view-pos + AO).

#include "Common/Bindings.hlsli"

StructuredBuffer<uint> indices : register(t1, space0);
StructuredBuffer<MeshData> meshes : register(t2, space0);
StructuredBuffer<InstanceData> instances : register(t3, space0);
StructuredBuffer<MaterialData> materials : register(t4, space0);
Texture2D<uint2> uVisBuffer : register(t0, space1);

SamplerState gLinearWrap : register(s0);

cbuffer PushConstants : register(b0)
{
    float2 uScreenSize;
    float2 uJitter;
    float4x4 uView;
    float4x4 uInverseProjection;
    float4x4 uPrevViewProj;
    uint uEnableTileSkip;
    uint uPad0;
    uint uPad1;
    uint uPad2;
};

struct PSInput
{
    float4 position : SV_Position;
    float2 vTexCoord : TEXCOORD0;
};

struct PSOutput
{
    float4 AlbedoRough : SV_Target0;
    float4 NormalMetallic : SV_Target1;
    float4 VelocityAO : SV_Target2;
    float  LinearDepth : SV_Target3;
};

struct ResolvedVertex
{
    float3 pos;
    float3 normal;
    float3 tangent;
    float2 uv;
};

ResolvedVertex LoadVertex(StructuredBuffer<VertexData> vBuf, uint index)
{
    ResolvedVertex v;
    v.pos = vBuf[index].pos;
    uint pn = vBuf[index].packedNormal;
    v.normal = float3(float(pn & 1023u), float((pn >> 10u) & 1023u), float((pn >> 20u) & 1023u)) / 1023.0 * 2.0 - 1.0;
    v.uv = vBuf[index].uv;
    uint pt = vBuf[index].packedTangent;
    v.tangent = float3(float(pt & 1023u), float((pt >> 10u) & 1023u), float((pt >> 20u) & 1023u)) / 1023.0 * 2.0 - 1.0;
    return v;
}

// Matches Vulkan vis_resolve.frag GetUV — ray/plane barycentric UV at an offset pixel.
float2 GetUV(float2 pixelPos, float2 res, float4x4 invProj,
             float3 v0vs, float3 v1vs, float3 v2vs, float3 N_plane, float area,
             float2 uv0, float2 uv1, float2 uv2, float d)
{
    float2 snc = (pixelPos / res) * 2.0 - 1.0;
    snc.y = -snc.y;
    float4 target = mul(invProj, float4(snc, 1.0, 1.0));
    float3 D = target.xyz / max(target.w, 1e-6);
    float denom = dot(D, N_plane);
    if (abs(denom) < 1e-6)
        return uv0;
    float3 P = D * (d / denom);
    float b1 = dot(cross(v2vs - P, v0vs - P), N_plane) / area;
    float b2 = dot(cross(v0vs - P, v1vs - P), N_plane) / area;
    float b0 = 1.0 - b1 - b2;
    return uv0 * b0 + uv1 * b1 + uv2 * b2;
}

Texture2D LoadTex(int heapIndex)
{
    return ResourceDescriptorHeap[NonUniformResourceIndex((uint)heapIndex)];
}

PSOutput main(PSInput input)
{
    PSOutput o;
    o.AlbedoRough = float4(0, 0, 0, 1);
    o.NormalMetallic = float4(0.5, 0.5, 1, 0);
    o.VelocityAO = float4(0, 0, 0, 1);
    // Match Vulkan resolve clear (10000) so sky pixels don't clip volumetric clouds.
    o.LinearDepth = 10000.0;

    uint visW, visH;
    uVisBuffer.GetDimensions(visW, visH);
    float2 resolveRes = max(uScreenSize, float2(1.0, 1.0));
    // Map resolve pixel → vis texel (Vulkan vis_resolve.frag).
    int2 screenCoord = clamp(
        int2((input.position.xy + 0.5) * float2(visW, visH) / resolveRes - 0.5),
        int2(0, 0), int2(visW, visH) - 1);

    uint2 vis = uVisBuffer.Load(int3(screenCoord, 0));
    if (vis.x == 0)
        discard;

    uint instIdx = (vis.x - 1u) & 0xFFFFFu;
    uint primId = vis.y;
    InstanceData inst = instances[instIdx];
    MaterialData mat = materials[inst.materialIndex];
    MeshData mesh = meshes[inst.meshIndex];

    if ((mat.flags & 2) != 0)
        discard;

    StructuredBuffer<VertexData> vBuf = LoadVertexBuffer(inst.vertexAddress);
    uint i0 = indices[mesh.indexOffset + primId * 3u + 0u];
    uint i1 = indices[mesh.indexOffset + primId * 3u + 1u];
    uint i2 = indices[mesh.indexOffset + primId * 3u + 2u];

    ResolvedVertex rv0 = LoadVertex(vBuf, i0);
    ResolvedVertex rv1 = LoadVertex(vBuf, i1);
    ResolvedVertex rv2 = LoadVertex(vBuf, i2);

    // View-space verts — same as Vulkan: modelView * pos
    float3 v0vs = mul(uView, mul(inst.model, float4(rv0.pos, 1.0))).xyz;
    float3 v1vs = mul(uView, mul(inst.model, float4(rv1.pos, 1.0))).xyz;
    float3 v2vs = mul(uView, mul(inst.model, float4(rv2.pos, 1.0))).xyz;

    float2 pixelPos = input.position.xy;
    // Same derivScale as Vulkan vis_resolve.frag (resolve/vis size ratio, min 1).
    float derivScale = max(max(resolveRes.x, resolveRes.y) / max(float(visW), 1.0), 1.0);
    float2 snc = (pixelPos / resolveRes) * 2.0 - 1.0;
    snc.y = -snc.y;

    float4 target = mul(uInverseProjection, float4(snc, 1.0, 1.0));
    float3 viewRay = normalize(target.xyz / max(target.w, 1e-6));

    float3 e1 = v1vs - v0vs;
    float3 e2 = v2vs - v0vs;
    float3 triN = cross(e1, e2);
    float area = length(triN);
    if (area < 1e-8)
        discard;
    float3 N_plane = triN / area;

    float denom = dot(viewRay, N_plane);
    if (abs(denom) < 1e-6)
        discard;

    float tHit = dot(v0vs, N_plane) / denom;
    float3 P = viewRay * tHit;

    float b1 = dot(cross(v2vs - P, v0vs - P), N_plane) / area;
    float b2 = dot(cross(v0vs - P, v1vs - P), N_plane) / area;
    float b0 = 1.0 - b1 - b2;

    float2 uv = rv0.uv * b0 + rv1.uv * b1 + rv2.uv * b2;
    float3 modelNormal = normalize(rv0.normal * b0 + rv1.normal * b1 + rv2.normal * b2);
    float3 modelTangent = normalize(rv0.tangent * b0 + rv1.tangent * b1 + rv2.tangent * b2);

    float3x3 normalMat = mul((float3x3)uView, (float3x3)inst.normalMatrix);
    float3 N = normalize(mul(normalMat, modelNormal));
    float3 T = normalize(mul(normalMat, modelTangent));
    T = normalize(T - N * dot(N, T));
    float3 B = cross(N, T);

    if ((uEnableTileSkip & 4u) != 0u)
    {
        float3 wireColor = float3(0.82, 0.85, 0.88);
        o.AlbedoRough = float4(wireColor, 1.0);
        o.NormalMetallic = float4(N * 0.5 + 0.5, 0.0);
        o.VelocityAO = float4(P, 1.0);
        o.LinearDepth = abs(P.z);
        return o;
    }

    // Stable analytic UV grads — same formula as Vulkan vis_resolve.frag.
    // Hardware ddx/ddy across vis-primitive edges under-filters (dirt stays sharp at distance).
    float d_plane = dot(v0vs, N_plane);
    float2 uv_dx = GetUV(pixelPos + float2(derivScale, 0.0), resolveRes, uInverseProjection,
                         v0vs, v1vs, v2vs, N_plane, area, rv0.uv, rv1.uv, rv2.uv, d_plane);
    float2 uv_dy = GetUV(pixelPos + float2(0.0, derivScale), resolveRes, uInverseProjection,
                         v0vs, v1vs, v2vs, N_plane, area, rv0.uv, rv1.uv, rv2.uv, d_plane);
    float2 duv_dx = uv_dx - uv;
    float2 duv_dy = uv_dy - uv;

    if (mat.normalMapIdx >= 0)
    {
        float3 tangentNormal = LoadTex(mat.normalMapIdx).SampleGrad(gLinearWrap, uv, duv_dx, duv_dy).xyz * 2.0 - 1.0;
        if (length(tangentNormal) > 0.01)
        {
            float3x3 tbn = float3x3(
                T.x, B.x, N.x,
                T.y, B.y, N.y,
                T.z, B.z, N.z);
            N = normalize(mul(tbn, tangentNormal));
        }
    }

    float3 albedo = pow(max(mat.albedoColor.rgb, 0.0), 2.2);
    if (mat.albedoMapIdx >= 0)
    {
        float4 sampled = LoadTex(mat.albedoMapIdx).SampleGrad(gLinearWrap, uv, duv_dx, duv_dy);
        albedo *= pow(max(sampled.rgb, 0.0), 2.2);
    }

    float roughness = mat.roughness;
    if (mat.roughnessMapIdx >= 0)
        roughness = LoadTex(mat.roughnessMapIdx).SampleGrad(gLinearWrap, uv, duv_dx, duv_dy).r;
    if ((mat.flags & 1) != 0)
        roughness = 1.0 - roughness;
    roughness = clamp(roughness, 0.04, 1.0);

    float metallic = mat.metallic;
    if (mat.metallicMapIdx >= 0)
        metallic = LoadTex(mat.metallicMapIdx).SampleGrad(gLinearWrap, uv, duv_dx, duv_dy).r;
    metallic = saturate(metallic);

    float ao = mat.ao;
    if (mat.aoMapIdx >= 0)
        ao *= LoadTex(mat.aoMapIdx).SampleGrad(gLinearWrap, uv, duv_dx, duv_dy).r;
    ao = saturate(ao);

    // Match Vulkan vis_resolve albedo dither (interleaved gradient noise).
    float dither = frac(52.9829189 * frac(dot(input.position.xy, float2(0.06711056, 0.00583715))));
    albedo += (dither - 0.5) / 255.0;

    uint instanceFlags = (uint)inst.flags;
    bool skipEnv = (instanceFlags & 2u) != 0u;
    float aoOut = skipEnv ? -max(ao, 1e-4) : ao;

    // Skeletal bit is for alpha discard only — do NOT overwrite metallic with -1.
    // That sentinel skipped IBL and forced dielectric hemi fill, which is unscaled by
    // EnvironmentIntensity (0.35 in SceneView) while the floor uses IBL@0.35 → ~2× brighter character.
    o.AlbedoRough = float4(albedo, roughness);
    o.NormalMetallic = float4(N * 0.5 + 0.5, metallic);
    o.VelocityAO = float4(P, aoOut);
    o.LinearDepth = abs(P.z);
    return o;
}

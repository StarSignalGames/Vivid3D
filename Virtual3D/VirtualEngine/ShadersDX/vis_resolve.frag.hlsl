// Ported from ShadersVK/vis_resolve.frag
//
// Bindings:
//   t0 (space0) - OdoVisibleClusterBuffer (StructuredBuffer<OdoVisibleClusterInstance>, binding 0)
//   t1 (space0) - GlobalIndexBuffer        (StructuredBuffer<uint>, binding 1)
//   t2 (space0) - MeshDataBuffer            (StructuredBuffer<MeshData>, binding 2)
//   t3 (space0) - InstanceDataBuffer         (StructuredBuffer<InstanceData>, binding 3)
//   t4 (space0) - MaterialBuffer              (StructuredBuffer<MaterialData>, binding 4)
//   t5 (space0) - OdoClusterBuffer             (StructuredBuffer<OdoClusterData>, binding 5)
//   b6 (space0) - ResolveData                   (cbuffer, binding 6)
//   t7 (space0) - OdoIndexBuffer                 (StructuredBuffer<uint>, binding 7)
//   t8 (space0) - OdoClusterVertexBuffer          (StructuredBuffer<OdoClusterVertexData>, binding 8)
//   t0/s0 (space1) - uTextures[1024]               (bindless Texture2D array, binding 0)
//   t0 (space2) - uVisBuffer                        (readonly rg32ui storage image -> Texture2D<uint2> SRV, binding 0)
//   b0          - PushConstants (push_constant Constants)

#include "Common/Bindings.hlsli"

struct OdoVisibleClusterInstance
{
    float4x4 model;
    uint     taggedInstanceId;
    float    morphFactor;
    uint     materialIndex;
    uint     clusterIndex;
    float4x4 normalMatrix;
    float4x4 prevModel;
    uint     flags;
};

struct OdoClusterData
{
    uint   firstIndex;
    uint   indexCount;
    uint   vertexStart;
    uint   vertexCount;
    int    groupIndex;
    int    refinedGroupIndex;
    float  padding0;
    float  padding1;
    float4 localSphere;
};

struct OdoClusterVertexData
{
    uint   sourceVertexIndex;
    float3 position;
    float3 morphTargetPosition;
    uint   packedNormal;
    float2 uv;
    uint   packedTangent;
    uint   packedColor;
    float2 lightmapUV;
};

StructuredBuffer<OdoVisibleClusterInstance> odoVisibleClusters : register(t0, space0);
StructuredBuffer<uint> indices : register(t1, space0);
StructuredBuffer<MeshData> meshes : register(t2, space0);
StructuredBuffer<InstanceData> instances : register(t3, space0);
StructuredBuffer<MaterialData> materials : register(t4, space0);
StructuredBuffer<OdoClusterData> odoClusters : register(t5, space0);

cbuffer ResolveData : register(b6, space0)
{
    float4x4 uView;
    float4x4 uProjection;
    float4x4 uInverseProjection;
    float4x4 uPrevViewProj;
};

StructuredBuffer<uint> odoIndices : register(t7, space0);
StructuredBuffer<OdoClusterVertexData> odoVertices : register(t8, space0);

Texture2D uTextures[1024] : register(t0, space1);
SamplerState uTextures_s : register(s0, space1);

Texture2D<uint2> uVisBuffer : register(t0, space2);

cbuffer PushConstants : register(b0)
{
    float2 uScreenSize;
    float2 uJitter;
    uint   uTargetMaterialIndex;
    uint   uVisSampleScale;
    uint   uEnableTileSkip;
    uint   _padding;
};

struct ResolvedVertex
{
    float3 pos;
    float3 normal;
    float3 tangent;
    float2 uv;
    float2 lightmapUv;
};

ResolvedVertex LoadVertex(StructuredBuffer<VertexData> vBuf, uint index)
{
    ResolvedVertex v;
    v.pos = vBuf[index].pos;

    uint pn = vBuf[index].packedNormal;
    v.normal = float3(float(pn & 1023u), float((pn >> 10u) & 1023u), float((pn >> 20u) & 1023u)) / 1023.0 * 2.0 - 1.0;

    v.uv = vBuf[index].uv;
    v.lightmapUv = vBuf[index].boneWeights.xy;

    uint pt = vBuf[index].packedTangent;
    v.tangent = float3(float(pt & 1023u), float((pt >> 10u) & 1023u), float((pt >> 20u) & 1023u)) / 1023.0 * 2.0 - 1.0;

    return v;
}

ResolvedVertex LoadOdoVertex(OdoClusterVertexData clusterVertex, float morphFactor)
{
    ResolvedVertex v;
    v.pos = lerp(clusterVertex.position, clusterVertex.morphTargetPosition, morphFactor);
    uint pn = clusterVertex.packedNormal;
    v.normal = float3(float(pn & 1023u), float((pn >> 10u) & 1023u), float((pn >> 20u) & 1023u)) / 1023.0 * 2.0 - 1.0;
    v.uv = clusterVertex.uv;
    v.lightmapUv = clusterVertex.lightmapUV;
    uint pt = clusterVertex.packedTangent;
    v.tangent = float3(float(pt & 1023u), float((pt >> 10u) & 1023u), float((pt >> 20u) & 1023u)) / 1023.0 * 2.0 - 1.0;
    return v;
}

float2 GetUV(float2 pixelPos, float2 res, float4x4 invProj, float3 v0vs, float3 v1vs, float3 v2vs, float3 N_plane, float area, float2 uv0, float2 uv1, float2 uv2, float d)
{
    float2 snc = (pixelPos / res) * 2.0 - 1.0;
    snc.y = -snc.y;
    float4 target = mul(invProj, float4(snc, 1.0, 1.0));
    float3 D = target.xyz / target.w;
    float denom = dot(D, N_plane);
    if (abs(denom) < 1e-6) return uv0;
    float3 P = D * (d / denom);
    float b1 = dot(cross(v2vs - P, v0vs - P), N_plane) / area;
    float b2 = dot(cross(v0vs - P, v1vs - P), N_plane) / area;
    float b0 = 1.0 - b1 - b2;
    return uv0 * b0 + uv1 * b1 + uv2 * b2;
}

struct PSInput
{
    float4 position : SV_Position;
};

struct PSOutput
{
    float4 outLitColor        : SV_Target0;
    float4 outAlbedoRough      : SV_Target1;
    float4 outNormalMetallic    : SV_Target2;
    float4 outVelocityAO         : SV_Target3;
    float  outLinearDepth         : SV_Target4;
};

PSOutput main(PSInput input)
{
    PSOutput result;
    const uint kOdoVisTag = 0x80000000u;

    uint visW, visH;
    uVisBuffer.GetDimensions(visW, visH);
    int2 visSize = int2(visW, visH);
    float2 resolveRes = max(uScreenSize, float2(1.0, 1.0));
    // Map resolve pixel -> full-res vis texel (matches deferred gbuf/depth ratio mapping).
    int2 screenCoord = clamp(
        int2((input.position.xy + 0.5) * float2(visSize) / resolveRes - 0.5),
        int2(0, 0), visSize - int2(1, 1));

    if ((uEnableTileSkip & 1u) != 0u)
    {
        const int kTileSize = 8;
        int2 tileBase = (screenCoord / kTileSize) * kTileSize;
        int2 visMax = visSize - int2(1, 1);
        bool anyHit = false;
        for (int i = 0; i < 4 && !anyHit; ++i)
        {
            int2 corner = tileBase + int2((i & 1) * (kTileSize - 1), (i >> 1) * (kTileSize - 1));
            corner = clamp(corner, int2(0, 0), visMax);
            if (uVisBuffer.Load(int3(corner, 0)).x != 0u)
                anyHit = true;
        }
        if (!anyHit)
            discard;
    }

    uint2 vis = uVisBuffer.Load(int3(screenCoord, 0)).xy;
    if (vis.x == 0) discard;

    uint primitiveID = vis.y;
    bool isOdo = (vis.x & kOdoVisTag) != 0u;

    float4x4 modelMat;
    float4x4 normalMatrixMat;
    float4x4 prevModelMat;
    uint materialIndex;
    uint64_t vertexAddress;
    uint instanceFlags;
    float morphFactor = 0.0;
    uint i0;
    uint i1;
    uint i2;

    MaterialData mat;
    if (isOdo)
    {
        uint visibleClusterIdx = (vis.x & ~kOdoVisTag) - 1u;
        OdoVisibleClusterInstance clusterInst = odoVisibleClusters[visibleClusterIdx];
        OdoClusterData cluster = odoClusters[clusterInst.clusterIndex];
        uint clusterPrimitiveOffset = primitiveID * 3u;

        materialIndex = clusterInst.materialIndex;
        mat = materials[materialIndex];
        modelMat = clusterInst.model;
        normalMatrixMat = clusterInst.normalMatrix;
        prevModelMat = clusterInst.prevModel;
        instanceFlags = clusterInst.flags;
        morphFactor = clusterInst.morphFactor;

        if (clusterPrimitiveOffset + 2u >= cluster.indexCount)
            discard;

        uint clusterFirstIndex = cluster.firstIndex + clusterPrimitiveOffset;
        i0 = odoIndices[clusterFirstIndex + 0u];
        i1 = odoIndices[clusterFirstIndex + 1u];
        i2 = odoIndices[clusterFirstIndex + 2u];
    }
    else
    {
        uint instIdx = vis.x - 1u;
        InstanceData instance = instances[instIdx];
        MeshData mesh = meshes[instance.meshIndex];

        materialIndex = instance.materialIndex;
        mat = materials[materialIndex];
        modelMat = instance.model;
        normalMatrixMat = instance.normalMatrix;
        prevModelMat = instance.prevModel;
        vertexAddress = instance.vertexAddress;
        instanceFlags = uint(instance.flags);

        uint meshFirstIndex = mesh.indexOffset + primitiveID * 3u;
        i0 = indices[meshFirstIndex + 0u];
        i1 = indices[meshFirstIndex + 1u];
        i2 = indices[meshFirstIndex + 2u];
    }

    if ((mat.flags & 2) != 0) discard;

    float2 uv;
    float3 N;
    float3 T;
    float3 B;
    float2 duv_dx;
    float2 duv_dy;
    float2 vel;
    float linearDepth;

    ResolvedVertex v0;
    ResolvedVertex v1;
    ResolvedVertex v2;
    if (isOdo)
    {
        uint visibleClusterIdx = (vis.x & ~kOdoVisTag) - 1u;
        OdoVisibleClusterInstance clusterInst = odoVisibleClusters[visibleClusterIdx];
        OdoClusterData cluster = odoClusters[clusterInst.clusterIndex];
        v0 = LoadOdoVertex(odoVertices[cluster.vertexStart + i0], morphFactor);
        v1 = LoadOdoVertex(odoVertices[cluster.vertexStart + i1], morphFactor);
        v2 = LoadOdoVertex(odoVertices[cluster.vertexStart + i2], morphFactor);
    }
    else
    {
        StructuredBuffer<VertexData> vBuf = LoadVertexBuffer(vertexAddress);
        v0 = LoadVertex(vBuf, i0);
        v1 = LoadVertex(vBuf, i1);
        v2 = LoadVertex(vBuf, i2);
    }

    // Transform vertices to View Space dynamically
    float4x4 modelView = mul(uView, modelMat);
    float3 v0vs = mul(modelView, float4(v0.pos, 1.0)).xyz;
    float3 v1vs = mul(modelView, float4(v1.pos, 1.0)).xyz;
    float3 v2vs = mul(modelView, float4(v2.pos, 1.0)).xyz;

    // View Ray reconstruction - use resolve render size (half or full), not vis buffer extent
    float2 res = uScreenSize;
    float2 pixelPos = input.position.xy;
    float derivScale = max(max(res.x, res.y) / max(float(visSize.x), 1.0), 1.0);
    float2 snc = (pixelPos / res) * 2.0 - 1.0;
    snc.y = -snc.y;

    float4 target = mul(uInverseProjection, float4(snc, 1.0, 1.0));
    float3 viewRay = normalize(target.xyz / target.w);

    // Ray-Triangle Plane Intersection
    float3 e1 = v1vs - v0vs;
    float3 e2 = v2vs - v0vs;
    float3 triN = cross(e1, e2);
    float area = length(triN);
    float3 N_plane = triN / area;

    float denom = dot(viewRay, N_plane);
    if (abs(denom) < 1e-6) discard;

    float t = dot(v0vs, N_plane) / denom;
    float3 P = viewRay * t;

    // 3D Barycentrics
    float b1 = dot(cross(v2vs - P, v0vs - P), N_plane) / area;
    float b2 = dot(cross(v0vs - P, v1vs - P), N_plane) / area;
    float b0 = 1.0 - b1 - b2;

    uv = v0.uv * b0 + v1.uv * b1 + v2.uv * b2;
    float3 modelNormal = normalize(v0.normal * b0 + v1.normal * b1 + v2.normal * b2);
    float3 modelTangent = normalize(v0.tangent * b0 + v1.tangent * b1 + v2.tangent * b2);

    // Transform normals to View Space
    float3x3 normalMat = mul((float3x3) uView, (float3x3) normalMatrixMat);
    N = normalize(mul(normalMat, modelNormal));
    T = normalize(mul(normalMat, modelTangent));
    B = normalize(cross(N, T));

    // --- Stable Analytic Derivatives for Mipmapping ---
    float d_plane = dot(v0vs, N_plane);
    float2 uv_dx = GetUV(pixelPos + float2(derivScale, 0.0), res, uInverseProjection, v0vs, v1vs, v2vs, N_plane, area, v0.uv, v1.uv, v2.uv, d_plane);
    float2 uv_dy = GetUV(pixelPos + float2(0.0, derivScale), res, uInverseProjection, v0vs, v1vs, v2vs, N_plane, area, v0.uv, v1.uv, v2.uv, d_plane);
    duv_dx = uv_dx - uv;
    duv_dy = uv_dy - uv;
    linearDepth = abs(P.z);

    // Velocity
    float3 PprevWorld = mul(prevModelMat, float4(v0.pos * b0 + v1.pos * b1 + v2.pos * b2, 1.0)).xyz;
    float4 prevClip = mul(uPrevViewProj, float4(PprevWorld, 1.0));
    float4 currClip = mul(uProjection, float4(P, 1.0));

    vel = float2(0.0, 0.0);
    if (prevClip.w > 0.0001 && currClip.w > 0.0001)
    {
        vel = (currClip.xy / currClip.w - prevClip.xy / prevClip.w) * 0.5;
        vel.y = -vel.y; // Match Vulkan compute UV space (Y points down)
    }

    if ((uEnableTileSkip & 4u) != 0u)
    {
        float3 wireColor = float3(0.82, 0.85, 0.88);
        result.outLitColor = float4(wireColor, 1.0);
        result.outAlbedoRough = float4(wireColor, 1.0);
        result.outNormalMetallic = float4(normalize(N) * 0.5 + 0.5, 0.0);
        result.outVelocityAO = float4(vel, 1.0, 1.0);
        result.outLinearDepth = linearDepth;
        return result;
    }

    if (isOdo && (uEnableTileSkip & 2u) != 0u)
    {
        float3 wireColor = float3(0.10, 1.00, 0.18);
        result.outLitColor = float4(wireColor, 1.0);
        result.outAlbedoRough = float4(wireColor, 1.0);
        result.outNormalMetallic = float4(normalize(N) * 0.5 + 0.5, 0.0);
        result.outVelocityAO = float4(vel, 1.0, 1.0);
        result.outLinearDepth = linearDepth;
        return result;
    }

    if (mat.normalMapIdx >= 0)
    {
        float3x3 TBN = float3x3(T, B, N); // rows == GLSL mat3(T,B,N) columns; use mul(v, TBN)
        uint nIdx = NonUniformResourceIndex((uint) mat.normalMapIdx);
        float3 tangentNormal = uTextures[nIdx].SampleGrad(uTextures_s, uv, duv_dx, duv_dy).xyz * 2.0 - 1.0;
        if (length(tangentNormal) > 0.01)
        {
            N = normalize(mul(tangentNormal, TBN));
        }
    }

    float4 albedo = float4(pow(mat.albedoColor.rgb, float3(2.2, 2.2, 2.2)), mat.albedoColor.a);
    if (mat.albedoMapIdx >= 0)
    {
        uint aIdx = NonUniformResourceIndex((uint) mat.albedoMapIdx);
        float4 sampled = uTextures[aIdx].SampleGrad(uTextures_s, uv, duv_dx, duv_dy);
        albedo.rgb *= pow(sampled.rgb, float3(2.2, 2.2, 2.2));
        albedo.a *= sampled.a;

        uint texWidth, texHeight;
        uTextures[aIdx].GetDimensions(texWidth, texHeight);
        float2 texSize = float2(texWidth, texHeight);
        float2 dx = duv_dx * texSize;
        float2 dy = duv_dy * texSize;
        float maxD = max(dot(dx, dx), dot(dy, dy));
        float lod = max(0.0, 0.5 * log2(maxD));
        albedo.a = clamp(albedo.a * (1.0 + lod * 0.75), 0.0, 1.0);
    }

    if ((instanceFlags & 1u) == 0u && albedo.a < 0.5) discard;

    float roughness = mat.roughness;
    if (mat.roughnessMapIdx >= 0)
    {
        roughness = uTextures[NonUniformResourceIndex((uint) mat.roughnessMapIdx)].SampleGrad(uTextures_s, uv, duv_dx, duv_dy).r;
    }
    if ((mat.flags & 1) != 0) roughness = 1.0 - roughness;
    roughness = clamp(roughness, 0.04, 1.0);

    float metallic = mat.metallic;
    if (mat.metallicMapIdx >= 0)
    {
        metallic = uTextures[NonUniformResourceIndex((uint) mat.metallicMapIdx)].SampleGrad(uTextures_s, uv, duv_dx, duv_dy).r;
    }
    metallic = clamp(metallic, 0.0, 1.0);

    float ao = mat.ao;
    if (mat.aoMapIdx >= 0)
    {
        ao *= uTextures[NonUniformResourceIndex((uint) mat.aoMapIdx)].SampleGrad(uTextures_s, uv, duv_dx, duv_dy).r;
    }

    // Dithering - interleaved gradient noise avoids the expensive sin() transcendental
    float dither = frac(52.9829189 * frac(dot(input.position.xy, float2(0.06711056, 0.00583715))));
    albedo.rgb += (dither - 0.5) / 255.0;

    float3 emissive = mat.emissiveColor;
    if (mat.emissiveMapIdx >= 0)
    {
        float3 emissiveSample = pow(uTextures[NonUniformResourceIndex((uint) mat.emissiveMapIdx)].SampleLevel(uTextures_s, uv, 0.0).rgb, float3(2.2, 2.2, 2.2));
        if (length(abs(emissive)) <= 1e-4)
            emissive = emissiveSample;
        else
            emissive *= emissiveSample;
    }

    if ((mat.flags & 4) != 0)
    {
        float2 lightmapUv = v0.lightmapUv * b0 + v1.lightmapUv * b1 + v2.lightmapUv * b2;
        float2 lm_dx = GetUV(pixelPos + float2(derivScale, 0.0), res, uInverseProjection, v0vs, v1vs, v2vs, N_plane, area, v0.lightmapUv, v1.lightmapUv, v2.lightmapUv, d_plane);
        float2 lm_dy = GetUV(pixelPos + float2(0.0, derivScale), res, uInverseProjection, v0vs, v1vs, v2vs, N_plane, area, v0.lightmapUv, v1.lightmapUv, v2.lightmapUv, d_plane);
        float2 dlm_dx = lm_dx - lightmapUv;
        float2 dlm_dy = lm_dy - lightmapUv;

        emissive = uTextures[NonUniformResourceIndex((uint) mat.lightmapMapIdx)].SampleGrad(uTextures_s, lightmapUv, dlm_dx, dlm_dy).rgb * albedo.rgb;
        albedo.rgb = float3(0.0, 0.0, 0.0);
        roughness = 1.0;
        metallic = -2.0;
    }

    result.outLitColor = float4(emissive, 1.0);
    result.outAlbedoRough = float4(albedo.rgb, roughness);
    // Keep authored metallic for skeletal — -1 sentinel skipped IBL (hemi@1 vs IBL@envIntensity).
    result.outNormalMetallic = float4(N * 0.5 + 0.5, metallic);
    float skipEnv = ((instanceFlags & 2u) != 0u) ? 1.0 : 0.0;
    result.outVelocityAO = float4(vel, skipEnv, ao);
    result.outLinearDepth = linearDepth;

    return result;
}

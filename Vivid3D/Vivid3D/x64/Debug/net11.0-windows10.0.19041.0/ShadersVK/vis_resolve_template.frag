#version 450
#extension GL_EXT_buffer_reference : require
#extension GL_EXT_buffer_reference2 : require
#extension GL_EXT_scalar_block_layout : require
#extension GL_EXT_nonuniform_qualifier : require
#extension GL_EXT_shader_explicit_arithmetic_types_int64 : require
#extension GL_EXT_shader_explicit_arithmetic_types_float16 : require
#extension GL_GOOGLE_include_directive : require
#include "specular_aa.glsl"
#include "vis_barycentric.glsl"

layout(location = 0) out vec4 outLitColor;
layout(location = 1) out vec4 outAlbedoRough;
layout(location = 2) out vec4 outNormalMetallic;
layout(location = 3) out vec4 outVelocityAO;
layout(location = 4) out float outLinearDepth;

layout(buffer_reference, scalar) readonly buffer VertexBuffer {
    vec3 pos;
    uint packedNormal;
    vec2 uv;
    uint packedTangent;
    uint packedColor;
    ivec4 boneIndices;
    vec4 boneWeights;
};

struct MeshData {
    uint vertexOffset;
    uint indexOffset;
    uint padding1, padding2;
};

struct InstanceData {
    mat4 model;
    mat4 normalMatrix;
    mat4 prevModel;
    uint meshIndex;
    uint materialIndex;
    uint64_t vertexAddress;
    uint64_t prevVertexAddress;
    uint64_t flags;
};

struct OdoVisibleClusterInstance {
    mat4 model;
    uint taggedInstanceId;
    float morphFactor;
    uint materialIndex;
    uint clusterIndex;
    mat4 normalMatrix;
    mat4 prevModel;
    uint flags;
};

struct OdoClusterData {
    uint firstIndex;
    uint indexCount;
    uint vertexStart;
    uint vertexCount;
    int groupIndex;
    int refinedGroupIndex;
    float padding0;
    float padding1;
    vec4 localSphere;
};

struct OdoClusterVertexData {
    uint sourceVertexIndex;
    vec3 position;
    vec3 morphTargetPosition;
    uint packedNormal;
    vec2 uv;
    uint packedTangent;
    uint packedColor;
    vec2 lightmapUV;
};

struct MaterialData {
    vec4 albedoColor;   // 0
    vec3 emissiveColor; // 16
    float metallic;     // 28
    float roughness;    // 32
    float ao;           // 36
    float heightScale;  // 40
    int albedoMapIdx;   // 44
    int normalMapIdx;   // 48
    int metallicMapIdx; // 52
    int roughnessMapIdx;// 56
    int aoMapIdx;       // 60
    int flags;          // 64 (bit 0: invert roughness, bit 1: custom graph resolve)
    int emissiveMapIdx; // 68
    int heightMapIdx;   // 72
    int lightmapMapIdx; // 76
};

layout(std430, scalar, set = 0, binding = 0) readonly buffer OdoVisibleClusterBuffer { OdoVisibleClusterInstance odoVisibleClusters[]; };
layout(std430, set = 0, binding = 1) readonly buffer GlobalIndexBuffer { uint indices[]; };
layout(std430, set = 0, binding = 2) readonly buffer MeshDataBuffer { MeshData meshes[]; };
layout(std430, set = 0, binding = 3) readonly buffer InstanceDataBuffer { InstanceData instances[]; };
layout(std430, set = 0, binding = 4) readonly buffer MaterialBuffer { MaterialData materials[]; };
layout(std430, scalar, set = 0, binding = 5) readonly buffer OdoClusterBuffer { OdoClusterData odoClusters[]; };
layout(set = 0, binding = 6) uniform ResolveData {
    mat4 uView;
    mat4 uProjection;
    mat4 uInverseProjection;
    mat4 uPrevViewProj;
} resData;
layout(std430, scalar, set = 0, binding = 7) readonly buffer OdoIndexBuffer { uint odoIndices[]; };
layout(std430, scalar, set = 0, binding = 8) readonly buffer OdoClusterVertexBuffer { OdoClusterVertexData odoVertices[]; };

struct ClodCluster {
    vec4 sphere;
    vec4 cone;
    vec4 apex;
    float selfError;
    float parentError;
    uint vertexOffset;
    uint vertexCount;
    uint triOffset;
    uint triCount;
    uint pad0;
    uint pad1;
};
layout(std430, set = 0, binding = 9) readonly buffer ClodClusters { ClodCluster clodClusters[]; };
layout(std430, set = 0, binding = 10) readonly buffer ClodVertexIds { uint clodVertexIds[]; };
layout(std430, set = 0, binding = 11) readonly buffer ClodTris { uint clodTris[]; };

layout(set = 1, binding = 0) uniform sampler2D uTextures[1024];

layout(push_constant) uniform Constants {
    vec2 uScreenSize;
    vec2 uJitter;
    uint uTargetMaterialIndex;
    uint uVisSampleScale;
    uint uEnableTileSkip;
    uint uMsaaSamples;
} push;

layout(rg32ui, set = 2, binding = 0) uniform readonly uimage2D uVisBuffer;
layout(set = 2, binding = 1) uniform usampler2DMS uVisBufferMS;

// [USER_GRAPH_UNIFORMS]

struct ResolvedVertex {
    vec3 pos;
    vec3 normal;
    vec3 tangent;
    vec2 uv;
    vec2 lightmapUv;
};

ResolvedVertex LoadVertex(VertexBuffer vBuf, uint index) {
    ResolvedVertex v;
    v.pos = vBuf[index].pos;

    uint pn = vBuf[index].packedNormal;
    v.normal = vec3(float(pn & 1023u), float((pn >> 10u) & 1023u), float((pn >> 20u) & 1023u)) / 1023.0 * 2.0 - 1.0;

    v.uv = vBuf[index].uv;
    v.lightmapUv = vBuf[index].boneWeights.xy;

    uint pt = vBuf[index].packedTangent;
    v.tangent = vec3(float(pt & 1023u), float((pt >> 10u) & 1023u), float((pt >> 20u) & 1023u)) / 1023.0 * 2.0 - 1.0;

    return v;
}

ResolvedVertex LoadOdoVertex(OdoClusterVertexData clusterVertex, float morphFactor) {
    ResolvedVertex v;
    v.pos = mix(clusterVertex.position, clusterVertex.morphTargetPosition, morphFactor);
    uint pn = clusterVertex.packedNormal;
    v.normal = vec3(float(pn & 1023u), float((pn >> 10u) & 1023u), float((pn >> 20u) & 1023u)) / 1023.0 * 2.0 - 1.0;
    v.uv = clusterVertex.uv;
    v.lightmapUv = clusterVertex.lightmapUV;
    uint pt = clusterVertex.packedTangent;
    v.tangent = vec3(float(pt & 1023u), float((pt >> 10u) & 1023u), float((pt >> 20u) & 1023u)) / 1023.0 * 2.0 - 1.0;
    return v;
}

vec2 GetUV(vec2 pixelPos, vec2 res, mat4 invProj, vec3 v0vs, vec3 v1vs, vec3 v2vs, vec3 N_plane, float area, vec2 uv0, vec2 uv1, vec2 uv2, float d) {
    vec2 snc = (pixelPos / res) * 2.0 - 1.0;
    snc.y = -snc.y;
    vec4 target = invProj * vec4(snc, 1.0, 1.0);
    vec3 D = target.xyz / target.w;
    float denom = dot(D, N_plane);
    if (abs(denom) < 1e-6) return uv0;
    vec3 P = D * (d / denom);
    float b1 = dot(cross(v2vs - P, v0vs - P), N_plane) / area;
    float b2 = dot(cross(v0vs - P, v1vs - P), N_plane) / area;
    float b0 = 1.0 - b1 - b2;
    // Offset rays for dFdx/dFdy can miss the triangle at mid-range / grazing —
    // unconstrained barycentrics explode UVs and textureGrad hits the top mip (flat color).
    b0 = clamp(b0, 0.0, 1.0);
    b1 = clamp(b1, 0.0, 1.0);
    b2 = clamp(b2, 0.0, 1.0);
    float bSum = max(b0 + b1 + b2, 1e-5);
    b0 /= bSum; b1 /= bSum; b2 /= bSum;
    return uv0 * b0 + uv1 * b1 + uv2 * b2;
}

// [USER_GRAPH_FUNCTIONS]

bool ShadeVis(uvec2 vis, ivec2 screenCoord, ivec2 visSize, vec2 samplePx,
              out vec4 lit, out vec4 albedoRough, out vec4 normalMetallic,
              out vec4 velocityAO, out float linearDepth) {
    const uint kOdoVisTag = 0x80000000u;

    lit = vec4(0.0);
    albedoRough = vec4(0.0);
    normalMetallic = vec4(0.0);
    velocityAO = vec4(0.0);
    linearDepth = 0.0;
    float fluxErr = 0.0;

    if (vis.x == 0u)
        return false;

    uint primitiveID = vis.y;
    bool isOdo = (vis.x & kOdoVisTag) != 0u;

    mat4 modelMat;
    mat4 normalMatrixMat;
    mat4 prevModelMat;
    uint materialIndex;
    VertexBuffer vBuf;
    uint instanceFlags;
    float morphFactor = 0.0;
    uint i0;
    uint i1;
    uint i2;

    MaterialData mat;
    if (isOdo) {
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
            return false;

        uint clusterFirstIndex = cluster.firstIndex + clusterPrimitiveOffset;
        i0 = odoIndices[clusterFirstIndex + 0u];
        i1 = odoIndices[clusterFirstIndex + 1u];
        i2 = odoIndices[clusterFirstIndex + 2u];
    } else if ((vis.x & 0x40000000u) != 0u) {
        uint instIdx = (vis.x & 0xFFFFFu) - 1u;
        InstanceData instance = instances[instIdx];
        materialIndex = instance.materialIndex;
        mat = materials[materialIndex];
        modelMat = instance.model;
        normalMatrixMat = instance.normalMatrix;
        prevModelMat = instance.prevModel;
        vBuf = VertexBuffer(instance.vertexAddress);
        instanceFlags = uint(instance.flags);

        uint clusterIndex = primitiveID >> 8u;
        uint localTri = primitiveID & 255u;
        ClodCluster cluster = clodClusters[clusterIndex];
        float scale = max(length(modelMat[0].xyz), max(length(modelMat[1].xyz), length(modelMat[2].xyz)));
        fluxErr = cluster.selfError * 2.0 * scale;
        uint packed = clodTris[cluster.triOffset + localTri];
        i0 = clodVertexIds[cluster.vertexOffset + (packed & 255u)];
        i1 = clodVertexIds[cluster.vertexOffset + ((packed >> 8u) & 255u)];
        i2 = clodVertexIds[cluster.vertexOffset + ((packed >> 16u) & 255u)];
    } else {
        uint instIdx = vis.x - 1u;
        InstanceData instance = instances[instIdx];
        MeshData mesh = meshes[instance.meshIndex];

        materialIndex = instance.materialIndex;
        mat = materials[materialIndex];
        modelMat = instance.model;
        normalMatrixMat = instance.normalMatrix;
        prevModelMat = instance.prevModel;
        vBuf = VertexBuffer(instance.vertexAddress);
        instanceFlags = uint(instance.flags);

        uint meshFirstIndex = mesh.indexOffset + primitiveID * 3u;
        i0 = indices[meshFirstIndex + 0u];
        i1 = indices[meshFirstIndex + 1u];
        i2 = indices[meshFirstIndex + 2u];
    }

    if (push.uTargetMaterialIndex != 0xFFFFFFFFu && materialIndex != push.uTargetMaterialIndex)
        return false;

    ResolvedVertex v0;
    ResolvedVertex v1;
    ResolvedVertex v2;
    if (isOdo) {
        uint visibleClusterIdx = (vis.x & ~kOdoVisTag) - 1u;
        OdoVisibleClusterInstance clusterInst = odoVisibleClusters[visibleClusterIdx];
        OdoClusterData cluster = odoClusters[clusterInst.clusterIndex];
        v0 = LoadOdoVertex(odoVertices[cluster.vertexStart + i0], morphFactor);
        v1 = LoadOdoVertex(odoVertices[cluster.vertexStart + i1], morphFactor);
        v2 = LoadOdoVertex(odoVertices[cluster.vertexStart + i2], morphFactor);
    } else {
        v0 = LoadVertex(vBuf, i0);
        v1 = LoadVertex(vBuf, i1);
        v2 = LoadVertex(vBuf, i2);
    }

    mat4 modelView = resData.uView * modelMat;
    vec3 v0vs = (modelView * vec4(v0.pos, 1.0)).xyz;
    vec3 v1vs = (modelView * vec4(v1.pos, 1.0)).xyz;
    vec3 v2vs = (modelView * vec4(v2.pos, 1.0)).xyz;

    vec2 res = push.uScreenSize;
    vec2 pixelPos = gl_FragCoord.xy + samplePx;
    vec2 pixelNdc = (pixelPos / res) * 2.0 - 1.0;
    pixelNdc.y = -pixelNdc.y;

    vec4 c0 = resData.uProjection * vec4(v0vs, 1.0);
    vec4 c1 = resData.uProjection * vec4(v1vs, 1.0);
    vec4 c2 = resData.uProjection * vec4(v2vs, 1.0);
    BarycentricDeriv bary = CalcFullBary(c0, c1, c2, pixelNdc, res);
    bary.lambda = BaryOnTriangle(c0, c1, c2, pixelNdc, bary.lambda);
    float b0 = bary.lambda.x;
    float b1 = bary.lambda.y;
    float b2 = bary.lambda.z;

    vec2 uv = v0.uv * b0 + v1.uv * b1 + v2.uv * b2;
    vec3 modelNormal = v0.normal * b0 + v1.normal * b1 + v2.normal * b2;
    float normalLen = length(modelNormal);
    if (normalLen < 1e-8)
        modelNormal = v0.normal;
    else
        modelNormal = modelNormal / normalLen;

    // Cotangent TBN from triangle geometry (stable on spheres; vertex tangents are not).
    vec3 dp1 = v1.pos - v0.pos;
    vec3 dp2 = v2.pos - v0.pos;
    vec2 duv1 = v1.uv - v0.uv;
    vec2 duv2 = v2.uv - v0.uv;
    vec3 modelT = dp1 * duv2.y - dp2 * duv1.y;
    vec3 modelB = dp2 * duv1.x - dp1 * duv2.x;

    mat3 normalMat = mat3(resData.uView) * mat3(normalMatrixMat);
    vec3 N = normalize(normalMat * modelNormal);
    vec3 T;
    vec3 B;
    if (length(modelT) > 1e-6 && length(modelB) > 1e-6) {
        T = normalize(normalMat * modelT);
        B = normalize(normalMat * modelB);
    } else {
        vec3 modelTangent = normalize(v0.tangent * b0 + v1.tangent * b1 + v2.tangent * b2);
        T = normalize(normalMat * modelTangent);
        T = normalize(T - N * dot(N, T));
        B = normalize(cross(N, T));
    }
    vec3 orientN = N;
    mat3 vTBN = mat3(T, B, N);

    vec3 uvX = vec3(v0.uv.x, v1.uv.x, v2.uv.x);
    vec3 uvY = vec3(v0.uv.y, v1.uv.y, v2.uv.y);
    vec2 duv_dx = vec2(dot(uvX, bary.ddx), dot(uvY, bary.ddx));
    vec2 duv_dy = vec2(dot(uvX, bary.ddy), dot(uvY, bary.ddy));
    vec2 uvAcrossX = dFdx(uv);
    vec2 uvAcrossY = dFdy(uv);
    if (!GradOk(duv_dx)) duv_dx = uvAcrossX;
    if (!GradOk(duv_dy)) duv_dy = uvAcrossY;
    vec3 P = v0vs * b0 + v1vs * b1 + v2vs * b2;
    linearDepth = abs(P.z);

    vec3 PprevWorld = (prevModelMat * vec4(v0.pos * b0 + v1.pos * b1 + v2.pos * b2, 1.0)).xyz;
    vec4 prevClip = resData.uPrevViewProj * vec4(PprevWorld, 1.0);

    // FSR/AMD: MV = prevUV − currUV (prevUV = currUV + MV). No Halton subtract.
    vec2 vel = vec2(0.0);
    if (prevClip.w > 0.0001) {
        vec2 currUv = pixelPos / res;
        vec2 prevUv = (prevClip.xy / prevClip.w) * vec2(0.5, -0.5) + 0.5;
        vel = prevUv - currUv;
    }

    if ((push.uEnableTileSkip & 4u) != 0u) {
        vec3 wireColor = vec3(0.82, 0.85, 0.88);
        lit = vec4(wireColor, 1.0);
        albedoRough = vec4(wireColor, 1.0);
        normalMetallic = vec4(N * 0.5 + 0.5, 0.0);
        velocityAO = vec4(vel, 1.0, 1.0);
        return true;
    }

    if (isOdo && (push.uEnableTileSkip & 2u) != 0u) {
        // ODO wireframe early-out: write debug color and skip material shading.
        vec3 wireColor = vec3(0.10, 1.00, 0.18);
        lit = vec4(wireColor, 1.0);
        albedoRough = vec4(wireColor, 1.0);
        normalMetallic = vec4(N * 0.5 + 0.5, 0.0);
        velocityAO = vec4(vel, 1.0, 1.0);
        return true;
    }

    if (mat.normalMapIdx >= 0) {
        vec3 tangentNormal = textureGrad(uTextures[nonuniformEXT(mat.normalMapIdx)], uv, duv_dx, duv_dy).xyz * 2.0 - 1.0;
        if (length(tangentNormal) > 0.01) {
            N = normalize(vTBN * tangentNormal);
            if (dot(N, orientN) < 0.0)
                N = -N;
        }
    }

    vec3 albedo = pow(mat.albedoColor.rgb, vec3(2.2));
    float alpha = mat.albedoColor.a;
    if (mat.albedoMapIdx >= 0) {
        vec4 sampled = textureGrad(uTextures[nonuniformEXT(mat.albedoMapIdx)], uv, duv_dx, duv_dy);
        albedo *= pow(sampled.rgb, vec3(2.2));
        alpha *= sampled.a;

        ivec2 texSize = textureSize(uTextures[nonuniformEXT(mat.albedoMapIdx)], 0);
        vec2 dx = duv_dx * vec2(texSize);
        vec2 dy = duv_dy * vec2(texSize);
        float maxD = max(dot(dx, dx), dot(dy, dy));
        float lod = max(0.0, 0.5 * log2(maxD));
        alpha = clamp(alpha * (1.0 + lod * 0.75), 0.0, 1.0);
    }

    // Separate metal/rough: REPLACE with .r (not max RGB — that blows character IBL).
    float roughness = mat.roughness;
    if (mat.roughnessMapIdx >= 0) {
        roughness = textureGrad(uTextures[nonuniformEXT(mat.roughnessMapIdx)], uv, duv_dx, duv_dy).r;
    }
    if ((mat.flags & 1) != 0) roughness = 1.0 - roughness;
    roughness = SpecularAARoughness(N, roughness);

    // Preserve sentinels: metallic < -1.5 = skipLighting, (-1.5, 0) = skeletal.
    float metallicRaw = mat.metallic;
    float metallic = metallicRaw;
    if (metallicRaw >= 0.0 && mat.metallicMapIdx >= 0) {
        metallic = textureGrad(uTextures[nonuniformEXT(mat.metallicMapIdx)], uv, duv_dx, duv_dy).r;
        metallic = clamp(metallic, 0.0, 1.0);
    } else if (metallicRaw >= 0.0) {
        metallic = clamp(metallic, 0.0, 1.0);
    }

    float ao = mat.ao;
    if (mat.aoMapIdx >= 0) {
        ao *= textureGrad(uTextures[nonuniformEXT(mat.aoMapIdx)], uv, duv_dx, duv_dy).r;
    }

    vec3 emissive = mat.emissiveColor;
    if (mat.emissiveMapIdx >= 0) {
        vec3 emissiveSample = pow(textureGrad(uTextures[nonuniformEXT(mat.emissiveMapIdx)], uv, duv_dx, duv_dy).rgb, vec3(2.2));
        if (dot(abs(emissive), vec3(1.0)) <= 1e-4)
            emissive = emissiveSample;
        else
            emissive *= emissiveSample;
    }

    vec3 vWorldPos = (modelMat * vec4(v0.pos * b0 + v1.pos * b1 + v2.pos * b2, 1.0)).xyz;
    vec3 vNormal = normalize(mat3(normalMatrixMat) * modelNormal);
    vec2 vTexCoord = uv;
    vec4 vColor = vec4(1.0);
    vec3 uCamPos = (inverse(resData.uView) * vec4(0.0, 0.0, 0.0, 1.0)).xyz;

    if ((mat.flags & 2) != 0)
    {
    // [USER_GRAPH_CODE]
    }

    float dither = fract(52.9829189 * fract(dot(gl_FragCoord.xy, vec2(0.06711056, 0.00583715))));
    if ((instanceFlags & 1u) == 0u && alpha < 0.1)
        return false;

    albedo += (dither - 0.5) / 255.0;

    // Pure emissive → RenderColor for bloom prefilter (before deferred overwrites it).
    // Alpha is the bloom mask: 0.5 = this instance opted out of bloom (GraphNode.RenderInBloom off), 1.0 = blooms.
    lit = vec4(emissive, ((instanceFlags & 64u) != 0u) ? 0.5 : 1.0);
    // Bake self-illumination into albedo so deferred / skipLighting shows a hard glow core.
    albedoRough = vec4(albedo + emissive, roughness);
    // Keep authored metallic for skeletal — -1 sentinel skipped IBL (hemi@1 vs IBL@envIntensity).
    normalMetallic = vec4(N * 0.5 + 0.5, metallic);
    float skipEnv = ((instanceFlags & 2u) != 0u) ? 1.0 : 0.0;
    // AO stays in 0..1. Moving meshes add 2 so the puddle pass can ignore them
    // without touching bridge pixels (those stay <= 1).
    float moving = ((instanceFlags & 4u) != 0u) ? 1.0 : 0.0;
    float mag = 1.0 + max(fluxErr, 0.0);
    velocityAO = vec4(vel, skipEnv > 0.5 ? -mag : mag, ao + moving * 2.0);
    return true;
}

vec4 EncodeSkipEnvCoverage(vec4 velocityAO, float coverage)
{
    if (abs(velocityAO.z) > 1.01)
        return velocityAO;
    float skip = velocityAO.z > 0.5 ? 1.0 : 0.0;
    velocityAO.z = (skip > 0.5 ? -1.0 : 1.0) * clamp(coverage, 0.0, 1.0);
    return velocityAO;
}

void main() {
    ivec2 visSize = imageSize(uVisBuffer);
    vec2 resolveRes = max(push.uScreenSize, vec2(1.0));
    // uVisSampleScale == 0: planar reduced-res wrote vis 1:1 into the top-left of the
    // full vis image. Scale 1+ maps a smaller resolve target onto a larger vis image.
    ivec2 screenCoord = push.uVisSampleScale == 0u
        ? clamp(ivec2(gl_FragCoord.xy), ivec2(0), visSize - ivec2(1))
        : clamp(
            ivec2((gl_FragCoord.xy + 0.5) * vec2(visSize) / resolveRes - 0.5),
            ivec2(0), visSize - ivec2(1));

    uint msaaSamples = push.uMsaaSamples;
    bool useMsaa = msaaSamples > 1u;
    // Constant bound — AMD hangs on non-uniform loop limits in fragment shaders.
    const int kMaxMsaa = 8;
    int sampleCount = useMsaa ? int(min(msaaSamples, uint(kMaxMsaa))) : 1;

    if ((push.uEnableTileSkip & 1u) != 0u) {
        const int kTileSize = 8;
        ivec2 tileBase = (screenCoord / kTileSize) * kTileSize;
        ivec2 visMax = visSize - ivec2(1);
        bool anyHit = false;
        for (int i = 0; i < 4 && !anyHit; ++i) {
            ivec2 corner = tileBase + ivec2((i & 1) * (kTileSize - 1), (i >> 1) * (kTileSize - 1));
            corner = clamp(corner, ivec2(0), visMax);
            if (useMsaa) {
                for (int s = 0; s < kMaxMsaa && !anyHit; ++s) {
                    if (s >= sampleCount) break;
                    if (texelFetch(uVisBufferMS, corner, s).x != 0u)
                        anyHit = true;
                }
            } else if (imageLoad(uVisBuffer, corner).x != 0u) {
                anyHit = true;
            }
        }
        if (!anyHit)
            discard;
    }

    if (!useMsaa) {
        uvec2 vis = imageLoad(uVisBuffer, screenCoord).xy;
        vec4 lit, albedoRough, normalMetallic, velocityAO;
        float linearDepth;
        if (!ShadeVis(vis, screenCoord, visSize, vec2(0.0), lit, albedoRough, normalMetallic, velocityAO, linearDepth))
            discard;
        outLitColor = lit;
        outAlbedoRough = albedoRough;
        outNormalMetallic = normalMetallic;
        outVelocityAO = EncodeSkipEnvCoverage(velocityAO, 1.0);
        outLinearDepth = linearDepth;
        return;
    }

    uvec2 uniqueVis[8];
    uint uniqueWeights[8];
    int uniqueSample[8];
    int uniqueCount = 0;

    for (int s = 0; s < kMaxMsaa; ++s) {
        if (s >= sampleCount) break;
        uvec2 vis = texelFetch(uVisBufferMS, screenCoord, s).xy;
        if (vis.x == 0u)
            continue;

        int found = -1;
        for (int u = 0; u < uniqueCount; ++u) {
            if (uniqueVis[u] == vis) {
                found = u;
                break;
            }
        }
        if (found >= 0) {
            uniqueWeights[found] += 1u;
        } else if (uniqueCount < 8) {
            uniqueVis[uniqueCount] = vis;
            uniqueWeights[uniqueCount] = 1u;
            uniqueSample[uniqueCount] = s;
            uniqueCount++;
        }
    }

    if (uniqueCount == 0)
        discard;

    vec4 lit, albedoRough, normalMetallic, velocityAO;
    float linearDepth;
    if (uniqueCount == 1) {
        if (!ShadeVis(uniqueVis[0], screenCoord, visSize, MsaaSampleOffset(uniqueSample[0], sampleCount), lit, albedoRough, normalMetallic, velocityAO, linearDepth))
            discard;
        outLitColor = lit;
        outAlbedoRough = albedoRough;
        outNormalMetallic = normalMetallic;
        outVelocityAO = EncodeSkipEnvCoverage(velocityAO, 1.0);
        outLinearDepth = linearDepth;
        return;
    }

    vec4 accLit = vec4(0.0);
    vec4 accAlbedoRough = vec4(0.0);
    vec4 accNormalMetallic = vec4(0.0);
    vec4 accVelocityAO = vec4(0.0);
    float accLinearDepth = 0.0;
    float totalHitWeight = 0.0;

    for (int u = 0; u < 8; ++u) {
        if (u >= uniqueCount) break;
        if (!ShadeVis(uniqueVis[u], screenCoord, visSize, MsaaSampleOffset(uniqueSample[u], sampleCount), lit, albedoRough, normalMetallic, velocityAO, linearDepth))
            continue;

        float w = float(uniqueWeights[u]);
        accLit += lit * w;
        accAlbedoRough += albedoRough * w;
        accNormalMetallic += normalMetallic * w;
        accVelocityAO += velocityAO * w;
        accLinearDepth += linearDepth * w;
        totalHitWeight += w;
    }

    if (totalHitWeight <= 0.0)
        discard;

    float invW = 1.0 / totalHitWeight;
    outLitColor = accLit * invW;
    outAlbedoRough = accAlbedoRough * invW;
    vec3 avgN = normalize(accNormalMetallic.xyz * invW * 2.0 - 1.0);
    outNormalMetallic = vec4(avgN * 0.5 + 0.5, accNormalMetallic.w * invW);
    outVelocityAO = EncodeSkipEnvCoverage(accVelocityAO * invW, 1.0);
    outLinearDepth = accLinearDepth * invW;
}

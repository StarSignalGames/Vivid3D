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

layout(location = 0) out vec4 outColor;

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
    vec4 albedoColor;
    vec3 emissiveColor;
    float metallic;
    float roughness;
    float ao;
    float heightScale;
    int albedoMapIdx;
    int normalMapIdx;
    int metallicMapIdx;
    int roughnessMapIdx;
    int aoMapIdx;
    int flags;
    int emissiveMapIdx;
    int heightMapIdx;
    int lightmapMapIdx;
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
    uint _padding;
} push;

layout(rg32ui, set = 2, binding = 0) uniform readonly uimage2D uVisBuffer;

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
    return uv0 * b0 + uv1 * b1 + uv2 * b2;
}

// [USER_GRAPH_FUNCTIONS]

void main() {
    const uint kOdoVisTag = 0x80000000u;

    ivec2 visSize = imageSize(uVisBuffer);
    vec2 resolveRes = max(push.uScreenSize, vec2(1.0));
    ivec2 screenCoord = clamp(
        ivec2((gl_FragCoord.xy + 0.5) * vec2(visSize) / resolveRes - 0.5),
        ivec2(0), visSize - ivec2(1));

    if ((push.uEnableTileSkip & 1u) != 0u) {
        const int kTileSize = 8;
        ivec2 tileBase = (screenCoord / kTileSize) * kTileSize;
        ivec2 visMax = ivec2(imageSize(uVisBuffer)) - ivec2(1);
        bool anyHit = false;
        for (int i = 0; i < 4 && !anyHit; ++i) {
            ivec2 corner = tileBase + ivec2((i & 1) * (kTileSize - 1), (i >> 1) * (kTileSize - 1));
            corner = clamp(corner, ivec2(0), visMax);
            if (imageLoad(uVisBuffer, corner).x != 0u)
                anyHit = true;
        }
        if (!anyHit)
            discard;
    }

    uvec2 vis = imageLoad(uVisBuffer, screenCoord).xy;
    if (vis.x == 0u) discard;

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
            discard;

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
        discard;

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
    vec2 pixelPos = gl_FragCoord.xy;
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
    vec3 modelTangent = v0.tangent * b0 + v1.tangent * b1 + v2.tangent * b2;
    if (dot(modelTangent, modelTangent) < 1e-8)
        modelTangent = v0.tangent;
    else
        modelTangent = normalize(modelTangent);

    mat3 normalMat = mat3(resData.uView) * mat3(normalMatrixMat);
    vec3 N = normalize(normalMat * modelNormal);
    vec3 T = normalize(normalMat * modelTangent);
    vec3 orientN = N;
    vec3 B = normalize(cross(N, T));
    mat3 vTBN = mat3(T, B, N);

    vec3 uvX = vec3(v0.uv.x, v1.uv.x, v2.uv.x);
    vec3 uvY = vec3(v0.uv.y, v1.uv.y, v2.uv.y);
    vec2 duv_dx = vec2(dot(uvX, bary.ddx), dot(uvY, bary.ddx));
    vec2 duv_dy = vec2(dot(uvX, bary.ddy), dot(uvY, bary.ddy));
    vec2 uvAcrossX = dFdx(uv);
    vec2 uvAcrossY = dFdy(uv);
    if (!GradOk(duv_dx)) duv_dx = uvAcrossX;
    if (!GradOk(duv_dy)) duv_dy = uvAcrossY;

    if ((push.uEnableTileSkip & 4u) != 0u) {
        outColor = vec4(0.82, 0.85, 0.88, 1.0);
        return;
    }

    if (isOdo && (push.uEnableTileSkip & 2u) != 0u) {
        outColor = vec4(0.10, 1.00, 0.18, 1.0);
        return;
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
    }

    float roughness = mat.roughness;
    if (mat.roughnessMapIdx >= 0) {
        roughness = textureGrad(uTextures[nonuniformEXT(mat.roughnessMapIdx)], uv, duv_dx, duv_dy).r;
    }
    if ((mat.flags & 1) != 0) roughness = 1.0 - roughness;
    roughness = SpecularAARoughness(N, roughness);

    float metallic = mat.metallic;
    if (mat.metallicMapIdx >= 0) {
        metallic = textureGrad(uTextures[nonuniformEXT(mat.metallicMapIdx)], uv, duv_dx, duv_dy).r;
    }
    metallic = clamp(metallic, 0.0, 1.0);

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

    float a = clamp(alpha, 0.0, 1.0);
    if (a <= 0.001)
        discard;

    // Straight alpha for SrcAlpha / OneMinusSrcAlpha blending.
    outColor = vec4(emissive, a);
}

#version 450
#extension GL_EXT_buffer_reference : require
#extension GL_EXT_buffer_reference2 : require
#extension GL_EXT_scalar_block_layout : require
#extension GL_EXT_nonuniform_qualifier : require
#extension GL_EXT_shader_explicit_arithmetic_types_int64 : require
#extension GL_EXT_shader_explicit_arithmetic_types_float16 : require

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
    int flags;          // 64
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

void main() {
    const uint kOdoVisTag = 0x80000000u;

    ivec2 visSize = imageSize(uVisBuffer);
    vec2 resolveRes = max(push.uScreenSize, vec2(1.0));
    // Map resolve pixel → full-res vis texel (matches deferred gbuf/depth ratio mapping).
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
    if (vis.x == 0) discard; 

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

    if ((mat.flags & 2) != 0) discard;

    vec2 uv;
    f16vec3 N;
    f16vec3 T;
    f16vec3 B;
    vec2 duv_dx;
    vec2 duv_dy;
    vec2 vel;
    float linearDepth;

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

    // Transform vertices to View Space dynamically
    mat4 modelView = resData.uView * modelMat;
    vec3 v0vs = (modelView * vec4(v0.pos, 1.0)).xyz;
    vec3 v1vs = (modelView * vec4(v1.pos, 1.0)).xyz;
    vec3 v2vs = (modelView * vec4(v2.pos, 1.0)).xyz;

    // View Ray reconstruction — use resolve render size (half or full), not vis buffer extent
    vec2 res = push.uScreenSize;
    vec2 pixelPos = gl_FragCoord.xy;
    float derivScale = max(max(res.x, res.y) / max(float(visSize.x), 1.0), 1.0);
    vec2 snc = (pixelPos / res) * 2.0 - 1.0;
    snc.y = -snc.y;
    
    vec4 target = resData.uInverseProjection * vec4(snc, 1.0, 1.0);
    vec3 viewRay = normalize(target.xyz / target.w);

    // Ray-Triangle Plane Intersection
    vec3 e1 = v1vs - v0vs;
    vec3 e2 = v2vs - v0vs;
    vec3 triN = cross(e1, e2);
    float area = length(triN);
    vec3 N_plane = triN / area;

    float denom = dot(viewRay, N_plane);
    if (abs(denom) < 1e-6) discard;

    float t = dot(v0vs, N_plane) / denom;
    vec3 P = viewRay * t;

    // 3D Barycentrics
    float b1 = dot(cross(v2vs - P, v0vs - P), N_plane) / area;
    float b2 = dot(cross(v0vs - P, v1vs - P), N_plane) / area;
    float b0 = 1.0 - b1 - b2;

    uv = v0.uv * b0 + v1.uv * b1 + v2.uv * b2;
    vec3 modelNormal = normalize(v0.normal * b0 + v1.normal * b1 + v2.normal * b2);
    vec3 modelTangent = normalize(v0.tangent * b0 + v1.tangent * b1 + v2.tangent * b2);
    
    // Transform normals to View Space
    mat3 normalMat = mat3(resData.uView) * mat3(normalMatrixMat);
    N = f16vec3(normalize(normalMat * modelNormal));
    T = f16vec3(normalize(normalMat * modelTangent));
    B = f16vec3(normalize(cross(vec3(N), vec3(T))));

    // --- Stable Analytic Derivatives for Mipmapping ---
    float d_plane = dot(v0vs, N_plane);
    vec2 uv_dx = GetUV(pixelPos + vec2(derivScale, 0.0), res, resData.uInverseProjection, v0vs, v1vs, v2vs, N_plane, area, v0.uv, v1.uv, v2.uv, d_plane);
    vec2 uv_dy = GetUV(pixelPos + vec2(0.0, derivScale), res, resData.uInverseProjection, v0vs, v1vs, v2vs, N_plane, area, v0.uv, v1.uv, v2.uv, d_plane);
    duv_dx = uv_dx - uv;
    duv_dy = uv_dy - uv;
    linearDepth = abs(P.z);

    // Velocity
    vec3 PprevWorld = (prevModelMat * vec4(v0.pos * b0 + v1.pos * b1 + v2.pos * b2, 1.0)).xyz;
    vec4 prevClip = resData.uPrevViewProj * vec4(PprevWorld, 1.0);
    vec4 currClip = resData.uProjection * vec4(P, 1.0);

    vel = vec2(0.0);
    if (prevClip.w > 0.0001 && currClip.w > 0.0001) {
        vel = (currClip.xy / currClip.w - prevClip.xy / prevClip.w) * 0.5;
        vel.y = -vel.y; // Match Vulkan compute UV space (Y points down)
    }

    if (isOdo && (push.uEnableTileSkip & 2u) != 0u) {
        vec3 wireColor = vec3(0.10, 1.00, 0.18);
        outLitColor = vec4(wireColor, 1.0);
        outAlbedoRough = vec4(wireColor, 1.0);
        outNormalMetallic = vec4(normalize(vec3(N)) * 0.5 + 0.5, 0.0);
        outVelocityAO = vec4(vel, 1.0, 1.0);
        outLinearDepth = linearDepth;
        return;
    }

    if (mat.normalMapIdx >= 0) {
        f16mat3 TBN = f16mat3(T, B, N);
        f16vec3 tangentNormal = f16vec3(textureGrad(uTextures[nonuniformEXT(mat.normalMapIdx)], uv, duv_dx, duv_dy).xyz) * 2.0hf - 1.0hf;
        if (length(tangentNormal) > 0.01hf) {
            N = normalize(TBN * tangentNormal);
        }
    }

    f16vec4 albedo = f16vec4(pow(mat.albedoColor.rgb, vec3(2.2)), float16_t(mat.albedoColor.a));
    if (mat.albedoMapIdx >= 0) {
        f16vec4 sampled = f16vec4(textureGrad(uTextures[nonuniformEXT(mat.albedoMapIdx)], uv, duv_dx, duv_dy));
        albedo.rgb *= pow(sampled.rgb, f16vec3(2.2hf));
        albedo.a *= sampled.a;

        ivec2 texSize = textureSize(uTextures[nonuniformEXT(mat.albedoMapIdx)], 0);
        vec2 dx = duv_dx * vec2(texSize);
        vec2 dy = duv_dy * vec2(texSize);
        float maxD = max(dot(dx, dx), dot(dy, dy));
        float lod = max(0.0, 0.5 * log2(maxD));
        albedo.a = clamp(albedo.a * float16_t(1.0 + lod * 0.75), 0.0hf, 1.0hf);
    }
    
    if ((instanceFlags & 1u) == 0u && albedo.a < 0.5hf) discard;
    
    // Separate metal/rough maps: REPLACE scalar with .r (original VK). Do NOT use max(RGB) —
    // that inflates metalness when G/B carry color noise and blows IBL on characters.
    float16_t roughness = float16_t(mat.roughness);
    if (mat.roughnessMapIdx >= 0) {
        roughness = float16_t(textureGrad(uTextures[nonuniformEXT(mat.roughnessMapIdx)], uv, duv_dx, duv_dy).r);
    }
    if ((mat.flags & 1) != 0) roughness = 1.0hf - roughness;
    roughness = clamp(roughness, 0.04hf, 1.0hf);

    float16_t metallic = float16_t(mat.metallic);
    if (mat.metallicMapIdx >= 0) {
        metallic = float16_t(textureGrad(uTextures[nonuniformEXT(mat.metallicMapIdx)], uv, duv_dx, duv_dy).r);
    }
    metallic = clamp(metallic, 0.0hf, 1.0hf);

    float16_t ao = float16_t(mat.ao);
    if (mat.aoMapIdx >= 0) {
        ao *= float16_t(textureGrad(uTextures[nonuniformEXT(mat.aoMapIdx)], uv, duv_dx, duv_dy).r);
    }

    // Dithering — interleaved gradient noise avoids the expensive sin() transcendental
    float16_t dither = float16_t(fract(52.9829189 * fract(dot(gl_FragCoord.xy, vec2(0.06711056, 0.00583715)))));
    albedo.rgb += (dither - 0.5hf) / 255.0hf;

    f16vec3 emissive = f16vec3(mat.emissiveColor);
    if (mat.emissiveMapIdx >= 0) {
        f16vec3 emissiveSample = pow(f16vec3(textureLod(uTextures[nonuniformEXT(mat.emissiveMapIdx)], uv, 0.0).rgb), f16vec3(2.2hf));
        if (length(vec3(abs(emissive))) <= 1e-4)
            emissive = emissiveSample;
        else
            emissive *= emissiveSample;
    }

    if ((mat.flags & 4) != 0) {
        vec2 lightmapUv = v0.lightmapUv * b0 + v1.lightmapUv * b1 + v2.lightmapUv * b2;
        vec2 lm_dx = GetUV(pixelPos + vec2(derivScale, 0.0), res, resData.uInverseProjection, v0vs, v1vs, v2vs, N_plane, area, v0.lightmapUv, v1.lightmapUv, v2.lightmapUv, d_plane);
        vec2 lm_dy = GetUV(pixelPos + vec2(0.0, derivScale), res, resData.uInverseProjection, v0vs, v1vs, v2vs, N_plane, area, v0.lightmapUv, v1.lightmapUv, v2.lightmapUv, d_plane);
        vec2 dlm_dx = lm_dx - lightmapUv;
        vec2 dlm_dy = lm_dy - lightmapUv;

        emissive = f16vec3(textureGrad(uTextures[nonuniformEXT(mat.lightmapMapIdx)], lightmapUv, dlm_dx, dlm_dy).rgb) * albedo.rgb;
        albedo.rgb = f16vec3(0.0hf);
        roughness = 1.0hf;
        metallic = -2.0hf;
    }

    outLitColor = vec4(vec3(emissive), 1.0);
    outAlbedoRough = vec4(vec3(albedo.rgb), float(roughness));
    // Keep authored metallic for skeletal — -1 sentinel skipped IBL (hemi@1 vs IBL@envIntensity).
    outNormalMetallic = vec4(vec3(N) * 0.5 + 0.5, float(metallic));
    float skipEnv = ((instanceFlags & 2u) != 0u) ? 1.0 : 0.0;
    outVelocityAO = vec4(vel, skipEnv, float(ao));
    outLinearDepth = linearDepth;
}

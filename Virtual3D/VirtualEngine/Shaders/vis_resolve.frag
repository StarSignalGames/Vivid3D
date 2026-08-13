#version 430 core
#extension GL_ARB_bindless_texture : require
#extension GL_ARB_gpu_shader_int64 : require

layout(location = 0) out vec4 outLitColor;
layout(location = 1) out vec4 outAlbedoRough;
layout(location = 2) out vec4 outNormalMetallic;
layout(location = 3) out vec4 outVelocityAO;

struct MeshData {
    uint vertexOffset;
    uint indexOffset;
    uint padding1, padding2;
};

struct InstanceData {
    mat4 model;
    mat4 prevModel;
    uint meshIndex;
    uint materialIndex;
    uint padding1, padding2;
};

struct MaterialData {
    vec4 albedoColor;
    uint albedoMapLow, albedoMapHigh;
    uint normalMapLow, normalMapHigh;
    uint metallicMapLow, metallicMapHigh;
    uint roughnessMapLow, roughnessMapHigh;
    float metallic;
    float roughness;
    float paddingA, paddingB;
    vec4 pad1, pad2, pad3, pad4;
};

layout(std430, binding = 0) buffer GlobalVertexBuffer { float rawVertices[]; };
layout(std430, binding = 1) buffer GlobalIndexBuffer { uint indices[]; };
layout(std430, binding = 2) buffer MeshDataBuffer { MeshData meshes[]; };
layout(std430, binding = 3) buffer InstanceDataBuffer { InstanceData instances[]; };
layout(std430, binding = 4) buffer MaterialDataBuffer { MaterialData materials[]; };

struct ResolvedVertex {
    vec3 pos;
    vec3 normal;
    vec2 uv;
};

ResolvedVertex LoadVertex(uint index) {
    uint base = index * 23; 
    ResolvedVertex v;
    v.pos = vec3(rawVertices[base + 0u], rawVertices[base + 1u], rawVertices[base + 2u]);
    v.normal = vec3(rawVertices[base + 3u], rawVertices[base + 4u], rawVertices[base + 5u]);
    v.uv = vec2(rawVertices[base + 6u], rawVertices[base + 7u]);
    return v;
}

uniform usampler2D uVisBuffer;
uniform vec2 uScreenSize;
uniform mat4 uView;
uniform mat4 uProjection;

void main() {
    uint vis = texelFetch(uVisBuffer, ivec2(gl_FragCoord.xy), 0).r;
    if (vis == 0u) {
        outLitColor = vec4(0.0, 0.0, 0.0, 0.0);
        discard;
    }

    uint instanceID = vis >> 20;
    uint primitiveID = (vis & 0xFFFFFu) - 1u;

    InstanceData instance = instances[instanceID];
    MeshData mesh = meshes[instance.meshIndex];
    MaterialData mat = materials[instance.materialIndex];

    uint i0 = indices[mesh.indexOffset + primitiveID * 3 + 0];
    uint i1 = indices[mesh.indexOffset + primitiveID * 3 + 1];
    uint i2 = indices[mesh.indexOffset + primitiveID * 3 + 2];

    ResolvedVertex v0 = LoadVertex(mesh.vertexOffset + i0);
    ResolvedVertex v1 = LoadVertex(mesh.vertexOffset + i1);
    ResolvedVertex v2 = LoadVertex(mesh.vertexOffset + i2);

    vec4 p0 = uProjection * uView * instance.model * vec4(v0.pos, 1.0);
    vec4 p1 = uProjection * uView * instance.model * vec4(v1.pos, 1.0);
    vec4 p2 = uProjection * uView * instance.model * vec4(v2.pos, 1.0);

    vec2 ndc0 = p0.xy / p0.w;
    vec2 ndc1 = p1.xy / p1.w;
    vec2 ndc2 = p2.xy / p2.w;
    vec2 pixelNDC = (gl_FragCoord.xy / uScreenSize) * 2.0 - 1.0;
    
    float det = (ndc1.y - ndc2.y) * (ndc0.x - ndc2.x) + (ndc2.x - ndc1.x) * (ndc0.y - ndc2.y);
    float l0 = ((ndc1.y - ndc2.y) * (pixelNDC.x - ndc2.x) + (ndc2.x - ndc1.x) * (pixelNDC.y - ndc2.y)) / det;
    float l1 = ((ndc2.y - ndc0.y) * (pixelNDC.x - ndc2.x) + (ndc0.x - ndc2.x) * (pixelNDC.y - ndc2.y)) / det;
    float l2 = 1.0 - l0 - l1;

    float wInv = 1.0 / (l0 / p0.w + l1 / p1.w + l2 / p2.w);
    vec2 uv = (v0.uv / p0.w * l0 + v1.uv / p1.w * l1 + v2.uv / p2.w * l2) * wInv;
    vec3 normalModel = (v0.normal / p0.w * l0 + v1.normal / p1.w * l1 + v2.normal / p2.w * l2) * wInv;
    
    mat3 normalMatrix = transpose(inverse(mat3(uView * instance.model)));
    vec3 N = normalize(normalMatrix * normalModel);

    if (mat.normalMapLow != 0 || mat.normalMapHigh != 0) {
        vec3 dp1 = v1.pos - v0.pos;
        vec3 dp2 = v2.pos - v0.pos;
        vec2 duv1 = v1.uv - v0.uv;
        vec2 duv2 = v2.uv - v0.uv;
        vec3 tangent = normalize(dp1 * duv2.y - dp2 * duv1.y);
        vec3 bitangent = normalize(dp2 * duv1.x - dp1 * duv2.x);
        mat3 TBN = mat3(normalize(normalMatrix * tangent), normalize(normalMatrix * bitangent), N);
        uvec2 nHandle = uvec2(mat.normalMapLow, mat.normalMapHigh);
        vec3 tangentNormal = texture(sampler2D(nHandle), uv).xyz * 2.0 - 1.0;
        N = normalize(TBN * tangentNormal);
    }

    vec4 albedo = mat.albedoColor;
    if (mat.albedoMapLow != 0 || mat.albedoMapHigh != 0) {
        uvec2 handle = uvec2(mat.albedoMapLow, mat.albedoMapHigh);
        albedo *= texture(sampler2D(handle), uv);
    }
    
    float roughness = mat.roughness;
    if (mat.roughnessMapLow != 0 || mat.roughnessMapHigh != 0) {
        roughness *= texture(sampler2D(uvec2(mat.roughnessMapLow, mat.roughnessMapHigh)), uv).r;
    }

    float metallic = mat.metallic;
    if (mat.metallicMapLow != 0 || mat.metallicMapHigh != 0) {
        metallic *= texture(sampler2D(uvec2(mat.metallicMapLow, mat.metallicMapHigh)), uv).r;
    }

    outAlbedoRough = vec4(albedo.rgb, roughness);
    outNormalMetallic = vec4(N, metallic);
    outVelocityAO = vec4(0.0, 0.0, 1.0, 1.0);

    float z0 = p0.z / p0.w;
    float z1 = p1.z / p1.w;
    float z2 = p2.z / p2.w;
    gl_FragDepth = clamp((l0 * z0 + l1 * z1 + l2 * z2) * 0.5 + 0.5, 0.0, 1.0);
}

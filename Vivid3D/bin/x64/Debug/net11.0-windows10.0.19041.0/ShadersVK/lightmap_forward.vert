#version 450

layout(location = 0) in vec3 aPos;
layout(location = 1) in vec3 aNormal;
layout(location = 2) in vec2 aUV;
layout(location = 3) in vec3 aTangent;
layout(location = 4) in vec4 aColor;
layout(location = 5) in ivec4 aBoneIndices;
layout(location = 6) in vec4 aBoneWeights;

layout(location = 0) out vec2 vAlbedoUv;
layout(location = 1) out vec2 vLightmapUv;
layout(location = 2) out vec4 vColor;
layout(location = 3) out flat int vAtlasIndex;
layout(location = 4) out vec3 vWorldPos;
layout(location = 5) out vec3 vWorldNormal;

layout(push_constant) uniform Constants {
    mat4 uModel;
    mat4 uView;
    mat4 uProj;
    vec4 uAlbedoColor;
    vec4 uMapIndices;   // x = albedoIdx, y = lightmap0, z = lightmap1, w = lightmap2
    vec4 uMapIndices2;  // x..w = lightmap3..6
    // x = lightmap7, y = atlasCountInBatch, z = atlasIndexBias, w = lightCount (0 = no RT shadows)
    vec4 uMapIndices3;
} push;

void main() {
    vAlbedoUv = aUV;
    // Lightmapper stores unwrap UVs in BoneWeights.xy, atlas page index in .z
    vLightmapUv = aBoneWeights.xy;
    vAtlasIndex = int(aBoneWeights.z + 0.5);
    vColor = aColor;

    vec4 worldPos = push.uModel * vec4(aPos, 1.0);
    vWorldPos = worldPos.xyz;

    vec3 normal = aNormal * 2.0 - 1.0;
    vWorldNormal = normalize(mat3(push.uModel) * normal);

    gl_Position = push.uProj * push.uView * worldPos;
}

#version 450
#extension GL_GOOGLE_include_directive : require
#extension GL_EXT_nonuniform_qualifier : require

#include "lightmap_rt_shadow.glsl"

layout(location = 0) in vec2 vAlbedoUv;
layout(location = 1) in vec2 vLightmapUv;
layout(location = 2) in vec4 vColor;
layout(location = 3) in flat int vAtlasIndex;
layout(location = 4) in vec3 vWorldPos;
layout(location = 5) in vec3 vWorldNormal;

layout(location = 0) out vec4 outColor;

layout(set = 0, binding = 0) uniform sampler2D uTextures[1024];

layout(push_constant) uniform Constants {
    mat4 uModel;
    mat4 uView;
    mat4 uProj;
    vec4 uAlbedoColor;
    vec4 uMapIndices;   // x = albedoIdx, y = lightmap0, z = lightmap1, w = lightmap2
    vec4 uMapIndices2;  // lightmap3..6
    // x = lightmap7, y = atlasCountInBatch (1..8), z = atlasIndexBias,
    // w = realtime shadow light count (0 disables RT shadow multiply)
    vec4 uMapIndices3;
} push;

int lightmapIndexForAtlas(int atlas) {
    if (atlas <= 0) return int(push.uMapIndices.y + 0.5);
    if (atlas == 1) return int(push.uMapIndices.z + 0.5);
    if (atlas == 2) return int(push.uMapIndices.w + 0.5);
    if (atlas == 3) return int(push.uMapIndices2.x + 0.5);
    if (atlas == 4) return int(push.uMapIndices2.y + 0.5);
    if (atlas == 5) return int(push.uMapIndices2.z + 0.5);
    if (atlas == 6) return int(push.uMapIndices2.w + 0.5);
    return int(push.uMapIndices3.x + 0.5);
}

void main() {
    int albedoIdx = int(push.uMapIndices.x + 0.5);
    int batchCount = max(1, int(push.uMapIndices3.y + 0.5));
    int atlasBias = int(push.uMapIndices3.z + 0.5);
    // Multi-draw batches: only shade triangles whose atlas page is in this batch.
    int atlas = vAtlasIndex - atlasBias;
    if (atlas < 0 || atlas >= batchCount)
        discard;

    int lightmapIdx = lightmapIndexForAtlas(atlas);

    vec4 albedoSample = vec4(1.0);
    if (albedoIdx >= 0)
        albedoSample = texture(uTextures[nonuniformEXT(albedoIdx)], vAlbedoUv);

    vec3 albedo = pow(max(albedoSample.rgb * vColor.rgb * push.uAlbedoColor.rgb, vec3(0.0)), vec3(2.2));

    vec3 lightmap = vec3(1.0);
    if (lightmapIdx >= 0)
        lightmap = texture(uTextures[nonuniformEXT(lightmapIdx)], vLightmapUv).rgb;

    // Baked irradiance * albedo. Dynamic casters apply PCSS soft shadows (contact-hardening);
    // lightmapped statics are excluded from RT maps so baked umbras stay in the LM.
    vec3 lit = albedo * lightmap;
    int lightCount = int(push.uMapIndices3.w + 0.5);
    if (lightCount > 0) {
        vec3 N = normalize(vWorldNormal);
        float sh = LmCombinedShadowVisibility(vWorldPos, N, push.uView, lightCount);
        lit *= sh;
    }

    outColor = vec4(lit, 1.0);
}

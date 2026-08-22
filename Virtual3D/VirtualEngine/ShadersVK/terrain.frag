#version 450
#extension GL_GOOGLE_include_directive : require
#include "specular_aa.glsl"

layout(location = 0) in vec2 vLayerUV;
layout(location = 1) in vec3 vViewNormal;
layout(location = 2) in vec3 vViewTangent;
layout(location = 3) in vec3 vViewBitangent;
layout(location = 4) in vec3 vViewPos;
layout(location = 5) in vec4 vCurrClip;
layout(location = 6) in vec4 vPrevClip;

layout(location = 0) out vec4 outLitColor;
layout(location = 1) out vec4 outAlbedoRough;
layout(location = 2) out vec4 outNormalMetallic;
layout(location = 3) out vec4 outVelocityAO;
layout(location = 4) out float outLinearDepth;

layout(set = 0, binding = 0) uniform sampler2D uAlbedoMaps[6];
layout(set = 0, binding = 1) uniform sampler2D uLayerMaps[6];
layout(set = 0, binding = 4) uniform sampler2D uNormalMaps[6];
layout(set = 0, binding = 5) uniform sampler2D uSpecularMaps[6];

layout(set = 0, binding = 2) uniform TerrainLayerParams {
    vec4 uTileScales0; // layers 0-3
    vec4 uTileScales1; // layers 4-5
    vec4 uActiveMask;  // x = layer0 active, ...
    vec4 uSurface;     // base roughness, ao, layer4 active, layer5 active
} params;

layout(set = 0, binding = 3) uniform TerrainFrame {
    mat4 uView;
    mat4 uPrevViewProj;
    vec4 uJitter; // xy = NDC jitter, zw = pass width/height
} frame;

float GetTileScale(int layer) {
    if (layer < 4) return params.uTileScales0[layer];
    return params.uTileScales1[layer - 4];
}

float GetLayerActive(int layer) {
    if (layer < 4) return params.uActiveMask[layer];
    if (layer == 4) return params.uSurface.z;
    return params.uSurface.w;
}

vec2 TileUV(vec2 layerUV, float tileScale) {
    float s = max(tileScale, 0.001);
    return (layerUV - 0.5) * s + 0.5;
}

vec3 PerturbNormal(mat3 tbn, vec3 tangentNormal) {
    if (length(tangentNormal) <= 0.01)
        return tbn[2];
    return normalize(tbn * tangentNormal);
}

void main() {
    mat3 vTBN = mat3(vViewTangent, vViewBitangent, vViewNormal);

    vec3 albedo = vec3(0.0);
    vec3 blendedNormal = vec3(0.0);
    float specularAccum = 0.0;
    float weightSum = 0.0;

    for (int i = 0; i < 6; ++i) {
        if (GetLayerActive(i) < 0.5)
            continue;

        float layerWeight = texture(uLayerMaps[i], vLayerUV).r;
        if (layerWeight <= 0.0001)
            continue;

        vec2 tileUV = TileUV(vLayerUV, GetTileScale(i));

        albedo += texture(uAlbedoMaps[i], tileUV).rgb * layerWeight;

        vec3 tsNormal = texture(uNormalMaps[i], tileUV).rgb * 2.0 - 1.0;
        blendedNormal += PerturbNormal(vTBN, tsNormal) * layerWeight;

        specularAccum += texture(uSpecularMaps[i], tileUV).r * layerWeight;
        weightSum += layerWeight;
    }

    vec3 N;
    float roughness;
    float ao = clamp(params.uSurface.y, 0.0, 1.0);
    float metallic = 0.0;

    if (weightSum > 0.0001) {
        albedo /= weightSum;
        N = normalize(blendedNormal);
        // spec map: 0 = fully rough, 1 = smooth.
        // Roughness = base * (1 - smoothness * 0.7) keeps a sensible range [0.27, 0.9]
        // with the default white specular (spec=1), avoiding the mirror-like 0.04 behaviour.
        float spec = specularAccum / weightSum;
        roughness = SpecularAARoughness(N, clamp(params.uSurface.x * (1.0 - spec * 0.7), 0.04, 1.0));
    } else {
        albedo = vec3(0.54, 0.58, 0.44);
        N = normalize(vViewNormal);
        roughness = SpecularAARoughness(N, clamp(params.uSurface.x, 0.04, 1.0));
    }

    // Match vis_resolve: fragment UV is the jitter-stable current position.
    vec2 res = frame.uJitter.zw;
    vec2 currUv = gl_FragCoord.xy / max(res, vec2(1.0));
    vec2 prevUv = (vPrevClip.xy / max(vPrevClip.w, 1e-5)) * vec2(0.5, -0.5) + 0.5;
    vec2 vel = currUv - prevUv;
    vel -= vec2(frame.uJitter.x * 0.5, -frame.uJitter.y * 0.5);

    float linearDepth = length(vViewPos);

    outLitColor = vec4(0.0, 0.0, 0.0, 1.0);
    outAlbedoRough = vec4(pow(albedo, vec3(2.2)), roughness);
    outNormalMetallic = vec4(N * 0.5 + 0.5, metallic);
    outVelocityAO = vec4(vel, 1.0, ao);
    outLinearDepth = linearDepth;
}

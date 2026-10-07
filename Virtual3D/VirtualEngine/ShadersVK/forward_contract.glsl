#ifndef VE_FORWARD_CONTRACT_GLSL
#define VE_FORWARD_CONTRACT_GLSL

#include "volumetric_common.glsl"
#include "directional_csm.glsl"
#include "point_shadow_sample.glsl"
#include "soft_shadow_pcss.glsl"

struct VEForwardData {
    mat4 uModel;
    mat4 uView;
    mat4 uProjection;
    vec4 uCameraNear;       // xyz camera world position, w near plane
    vec4 uFarTimeReceive;   // x far plane, y seconds, z receive-shadows, w light count
    vec4 uParams[4];
    mat4 uPrevView;
};

layout(std430, set = 0, binding = 0) readonly buffer VEForwardDataBuffer {
    VEForwardData veForwardItems[];
};
layout(push_constant) uniform VEForwardDraw {
    uint uDrawIndex;
} veForwardDraw;

#define veForward veForwardItems[veForwardDraw.uDrawIndex]
#define VE_FORWARD_MODEL veForward.uModel
#define VE_FORWARD_VIEW veForward.uView
#define VE_FORWARD_PROJECTION veForward.uProjection
#define VE_FORWARD_VIEW_PROJECTION (veForward.uProjection * veForward.uView)
#define VE_FORWARD_PREV_VIEW veForward.uPrevView
#define VE_FORWARD_CAMERA_POSITION veForward.uCameraNear.xyz
#define VE_FORWARD_NEAR veForward.uCameraNear.w
#define VE_FORWARD_FAR veForward.uFarTimeReceive.x
#define VE_FORWARD_TIME veForward.uFarTimeReceive.y
#define VE_FORWARD_RECEIVE_SHADOWS (veForward.uFarTimeReceive.z >= 0.5)
#define VE_FORWARD_LIGHT_COUNT int(veForward.uFarTimeReceive.w)

layout(std430, set = 1, binding = 0) readonly buffer VEForwardLights { RTLight veLights[]; };
layout(set = 2, binding = 0) uniform samplerCube veShadowCubes[16];
layout(set = 2, binding = 1) uniform sampler2D veShadowMaps2D[16];

float VEForwardTraditionalShadow(vec3 worldPos, vec3 normal, vec3 lightDirection, RTLight light)
{
    // Pad2 != 0 selects VSM or CSM metadata. Those modes require their page/cascade
    // buffers and deliberately do not sample the traditional descriptors as if compatible.
    if (!VE_FORWARD_RECEIVE_SHADOWS || light.Pad2 != 0
        || light.ShadowMapIdx < 0 || light.ShadowMapIdx >= 16)
        return 1.0;
    float ndl = clamp(dot(normal, lightDirection), 0.0, 1.0);
    if (light.Type == 0) {
        float invResolution = max(light.ShadowTexelSizeX, 1.0 / 8192.0);
        float range = max(light.Range, 0.01);
        float shadowFar = SoftShadowPointCubeFar(range);
        vec3 fromLight = worldPos - light.Position;
        float receiverDistance = length(fromLight);
        if (receiverDistance <= 1e-5 || receiverDistance >= shadowFar) return 1.0;
        vec3 dir = PointShadowFaceDir(fromLight / receiverDistance, invResolution);
        float biasWorld = PointShadowBias(fromLight, receiverDistance, invResolution);
        float referenceDepth = max(receiverDistance - biasWorld, 0.0) / shadowFar;
        vec3 helper = abs(dir.y) < 0.999 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0);
        vec3 tangent = normalize(cross(helper, dir));
        vec3 bitangent = cross(dir, tangent);
        const vec2 kernel[9] = vec2[9](
            vec2(0.0, 0.0),
            vec2(1.0, 0.0), vec2(0.7071, 0.7071),
            vec2(0.0, 1.0), vec2(-0.7071, 0.7071),
            vec2(-1.0, 0.0), vec2(-0.7071, -0.7071),
            vec2(0.0, -1.0), vec2(0.7071, -0.7071));
        float visible = 0.0;
        float angularRadius = 1.25 * invResolution;
        for (int i = 0; i < 9; ++i) {
            vec3 tapDir = normalize(dir
                + tangent * kernel[i].x * angularRadius
                + bitangent * kernel[i].y * angularRadius);
            visible += referenceDepth <= textureLod(veShadowCubes[light.ShadowMapIdx], tapDir, 0.0).r ? 1.0 : 0.0;
        }
        return visible / 9.0;
    }
    vec4 clip = light.ShadowProj * light.ShadowView * vec4(worldPos, 1.0);
    vec3 p = clip.xyz / max(clip.w, 0.00001);
    p.xy = p.xy * 0.5 + 0.5;
    if (any(lessThan(p, vec3(0.0))) || any(greaterThan(p, vec3(1.0)))) return 1.0;
    float bias = max(0.002 * (1.0 - ndl), 0.0005);
    vec2 texel = vec2(light.ShadowTexelSizeX, light.ShadowTexelSizeY);
    float blocked = 0.0;
    for (int y = -1; y <= 1; ++y)
        for (int x = -1; x <= 1; ++x)
            blocked += p.z - bias > texture(veShadowMaps2D[light.ShadowMapIdx], p.xy + vec2(x,y) * texel).r ? 1.0 : 0.0;
    return 1.0 - blocked / 9.0;
}

mat4 VEForwardCsmMatrix(DirectionalCsmEntry entry, int cascade)
{
    if (cascade == 0) return entry.cascadeViewProj0;
    if (cascade == 1) return entry.cascadeViewProj1;
    if (cascade == 2) return entry.cascadeViewProj2;
    return entry.cascadeViewProj3;
}

vec4 VEForwardCsmParams(DirectionalCsmEntry entry, int cascade)
{
    if (cascade == 0) return entry.cascadeParams0;
    if (cascade == 1) return entry.cascadeParams1;
    if (cascade == 2) return entry.cascadeParams2;
    return entry.cascadeParams3;
}

int VEForwardCsmCascade(float viewDepth, DirectionalCsmEntry entry)
{
    int count = clamp(int(entry.info.z + 0.5), 1, 4);
    if (count <= 1 || viewDepth <= entry.splits.x) return 0;
    if (count <= 2 || viewDepth <= entry.splits.y) return 1;
    if (count <= 3 || viewDepth <= entry.splits.z) return 2;
    return 3;
}

vec2 VEForwardCsmAtlasOffset(int cascade)
{
    return vec2(float(cascade % 2), float(cascade / 2)) * 0.5;
}

float VEForwardDirectionalCsmShadow(
    vec3 worldPos,
    vec3 normal,
    vec3 lightDirection,
    RTLight light)
{
    if (!VE_FORWARD_RECEIVE_SHADOWS
        || light.ShadowMapIdx < 0
        || light.ShadowMapIdx >= 16)
        return 1.0;

    DirectionalCsmEntry entry = directionalCsm[light.ShadowMapIdx];
    if (entry.info.w < 0.5)
        return 1.0;

    float cosTheta = clamp(dot(normal, lightDirection), 0.0, 1.0);
    float sinTheta = sqrt(max(1.0 - cosTheta * cosTheta, 0.0));
    float tanTheta = min(sinTheta / max(cosTheta, 0.001), 4.0);
    float viewDepth = -(VE_FORWARD_VIEW * vec4(worldPos, 1.0)).z;
    int cascade = VEForwardCsmCascade(viewDepth, entry);
    vec4 params = VEForwardCsmParams(entry, cascade);
    float worldTexel = max(params.x, 1e-4);
    float normalOffset = worldTexel * (1.25 + 1.25 * tanTheta);
    vec3 samplePos = worldPos + normal * normalOffset;
    vec4 lightSpace =
        VEForwardCsmMatrix(entry, cascade) * vec4(samplePos, 1.0);
    vec3 projected = lightSpace.xyz / max(lightSpace.w, 0.00001);
    projected.xy = projected.xy * 0.5 + 0.5;

    vec2 tileMin = VEForwardCsmAtlasOffset(cascade);
    vec2 tileMax = tileMin + entry.info.xy;
    vec2 atlasUv = projected.xy * entry.info.xy + tileMin;
    if (atlasUv.x < tileMin.x || atlasUv.x > tileMax.x
        || atlasUv.y < tileMin.y || atlasUv.y > tileMax.y
        || projected.z < 0.0 || projected.z > 1.0)
        return 1.0;

    vec2 cascadeTexel = vec2(light.ShadowTexelSizeX, light.ShadowTexelSizeY);
    float bias = max(
        worldTexel * (0.65 + 0.35 * tanTheta) * max(params.y, 1e-7),
        1e-6);
    vec2 halfTexel = cascadeTexel * 0.5;
    // Vogel PCF — denser than 3x3 so Ultra 4K tiles stay smooth instead of stair-stepped.
    float lightRadius = SoftShadowEffectiveLightRadius(light.SourceRadius, max(light.Range, 50.0));
    float searchScale = clamp(lightRadius / max(viewDepth, 0.5), 1.0, 5.0);
    float visible = 0.0;
    const int kTaps = 16;
    for (int i = 0; i < kTaps; ++i)
    {
        vec2 o = SoftShadowVogel(i, kTaps) * cascadeTexel * searchScale;
        vec2 sampleUv = clamp(
            atlasUv + o,
            tileMin + halfTexel,
            tileMax - halfTexel);
        float depth = texture(
            veShadowMaps2D[light.ShadowMapIdx],
            sampleUv).r;
        visible += projected.z - bias > depth ? 0.0 : 1.0;
    }
    return visible / float(kTaps);
}

float VEForwardShadowVisibility(vec3 worldPos, vec3 normal, vec3 lightDirection, RTLight light)
{
    if (!VE_FORWARD_RECEIVE_SHADOWS)
        return 1.0;
    if (light.Pad2 == 2)
        return VEForwardDirectionalCsmShadow(
            worldPos,
            normal,
            lightDirection,
            light);
    if (light.Pad2 != 0)
        return 1.0;
    return VEForwardTraditionalShadow(worldPos, normal, lightDirection, light);
}

#endif

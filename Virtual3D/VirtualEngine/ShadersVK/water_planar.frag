#version 450
#extension GL_EXT_nonuniform_qualifier : require
#extension GL_EXT_shader_explicit_arithmetic_types_int64 : require
#extension GL_EXT_scalar_block_layout : require
#extension GL_GOOGLE_include_directive : require

#include "volumetric_common.glsl"
#include "directional_csm.glsl"
#include "point_shadow_sample.glsl"

layout(location = 0) in vec3 vWorldPos;
layout(location = 1) in vec2 vUV;
layout(location = 2) in vec3 vNormal;
layout(location = 0) out vec4 outColor;

layout(push_constant) uniform Constants {
    mat4 model;
    mat4 view;
    mat4 proj;
    vec4 camWater;
    vec4 albedo;
    uint64_t vertexAddress;
    int albedoMapIdx;
    int lightIndex;
    int clipMode;
    int passMode;
} push;

layout(set = 0, binding = 0) uniform sampler2D uTextures[];
layout(std430, set = 1, binding = 0) readonly buffer LightBuffer { RTLight lights[]; };
layout(set = 2, binding = 0) uniform samplerCube uShadowCubes[16];
layout(set = 2, binding = 1) uniform sampler2D uShadowMaps2D[16];

float TraditionalShadow(vec3 worldPos, vec3 normal, vec3 lightDirection, RTLight light)
{
    if (light.Pad2 != 0 || light.ShadowMapIdx < 0 || light.ShadowMapIdx >= 16)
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
            visible += referenceDepth <= textureLod(uShadowCubes[light.ShadowMapIdx], tapDir, 0.0).r ? 1.0 : 0.0;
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
            blocked += p.z - bias > texture(uShadowMaps2D[light.ShadowMapIdx], p.xy + vec2(x, y) * texel).r ? 1.0 : 0.0;
    return 1.0 - blocked / 9.0;
}

mat4 CsmMatrix(DirectionalCsmEntry entry, int cascade)
{
    if (cascade == 0) return entry.cascadeViewProj0;
    if (cascade == 1) return entry.cascadeViewProj1;
    if (cascade == 2) return entry.cascadeViewProj2;
    return entry.cascadeViewProj3;
}

vec4 CsmParams(DirectionalCsmEntry entry, int cascade)
{
    if (cascade == 0) return entry.cascadeParams0;
    if (cascade == 1) return entry.cascadeParams1;
    if (cascade == 2) return entry.cascadeParams2;
    return entry.cascadeParams3;
}

int CsmCascade(float viewDepth, DirectionalCsmEntry entry)
{
    int count = clamp(int(entry.info.z + 0.5), 1, 4);
    if (count <= 1 || viewDepth <= entry.splits.x) return 0;
    if (count <= 2 || viewDepth <= entry.splits.y) return 1;
    if (count <= 3 || viewDepth <= entry.splits.z) return 2;
    return 3;
}

vec2 CsmAtlasOffset(int cascade)
{
    return vec2(float(cascade % 2), float(cascade / 2)) * 0.5;
}

float DirectionalCsmShadow(vec3 worldPos, vec3 normal, vec3 lightDirection, RTLight light)
{
    if (light.ShadowMapIdx < 0 || light.ShadowMapIdx >= 16)
        return 1.0;
    DirectionalCsmEntry entry = directionalCsm[light.ShadowMapIdx];
    if (entry.info.w < 0.5)
        return 1.0;

    float cosTheta = clamp(dot(normal, lightDirection), 0.0, 1.0);
    float sinTheta = sqrt(max(1.0 - cosTheta * cosTheta, 0.0));
    float tanTheta = min(sinTheta / max(cosTheta, 0.001), 4.0);
    float viewDepth = -(push.view * vec4(worldPos, 1.0)).z;
    int cascade = CsmCascade(viewDepth, entry);
    vec4 params = CsmParams(entry, cascade);
    float worldTexel = max(params.x, 1e-4);
    float normalOffset = worldTexel * (1.25 + 1.25 * tanTheta);
    vec3 samplePos = worldPos + normal * normalOffset;
    vec4 lightSpace = CsmMatrix(entry, cascade) * vec4(samplePos, 1.0);
    vec3 projected = lightSpace.xyz / max(lightSpace.w, 0.00001);
    projected.xy = projected.xy * 0.5 + 0.5;

    vec2 tileMin = CsmAtlasOffset(cascade);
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
    float blocked = 0.0;
    for (int y = -1; y <= 1; ++y)
    {
        for (int x = -1; x <= 1; ++x)
        {
            vec2 sampleUv = clamp(
                atlasUv + vec2(float(x), float(y)) * cascadeTexel,
                tileMin + halfTexel, tileMax - halfTexel);
            float depth = texture(uShadowMaps2D[light.ShadowMapIdx], sampleUv).r;
            blocked += projected.z - bias > depth ? 1.0 : 0.0;
        }
    }
    return 1.0 - blocked / 9.0;
}

float ShadowVisibility(vec3 worldPos, vec3 normal, vec3 lightDirection, RTLight light)
{
    if (light.ShadowMapIdx < 0)
        return 1.0;
    if (light.Pad2 == 2)
        return DirectionalCsmShadow(worldPos, normal, lightDirection, light);
    if (light.Pad2 != 0)
        return 1.0;
    return TraditionalShadow(worldPos, normal, lightDirection, light);
}

vec3 EvaluateLight(RTLight light, vec3 worldPos, vec3 N, vec3 albedo)
{
    vec3 L;
    float atten = 1.0;
    if (light.Type == 1) {
        // Directional: Direction is travel vector (sun → scene); L is surface → light.
        L = normalize(-light.Direction);
    } else {
        vec3 toLight = light.Position - worldPos;
        float dist = length(toLight);
        L = toLight / max(dist, 1e-4);
        float range = max(light.Range, 0.01);
        atten = clamp(1.0 - dist / range, 0.0, 1.0);
        atten *= atten;
        if (light.Type == 2)
            atten *= spotConeAttenuation(L, light.Direction, light.InnerAngle, light.OuterAngle);
    }

    float ndl = max(dot(N, L), 0.0);
    float shadow = ShadowVisibility(worldPos, N, L, light);
    return albedo * light.Color * light.Intensity * ndl * atten * shadow;
}

void main() {
    float waterY = push.camWater.w;
    float bias = 0.12;
    if (push.clipMode == 0) {
        if (vWorldPos.y < waterY - bias)
            discard;
    } else {
        if (vWorldPos.y > waterY + bias)
            discard;
    }

    vec3 rgb = max(push.albedo.rgb, vec3(0.0));
    float alpha = clamp(push.albedo.a, 0.0, 1.0);
    if (push.albedoMapIdx >= 0) {
        vec4 sampled = texture(uTextures[nonuniformEXT(push.albedoMapIdx)], vUV);
        rgb *= sampled.rgb;
        alpha *= sampled.a;
    }
    if (alpha < 0.02)
        discard;

    vec3 N = normalize(vNormal);
    if (length(N) < 1e-4)
        N = vec3(0.0, 1.0, 0.0);

    if (push.passMode == 0 || push.lightIndex < 0) {
        // Ambient / base pass — keep undersides dark like deferred overcast.
        float hemi = clamp(N.y * 0.5 + 0.5, 0.0, 1.0);
        float under = smoothstep(0.15, -0.4, N.y);
        vec3 ambient = vec3(0.045, 0.05, 0.055) * mix(0.35, 1.0, hemi);
        ambient *= mix(1.0, 0.04, under);
        outColor = vec4(rgb * ambient, 1.0);
        return;
    }

    RTLight light = lights[push.lightIndex];
    if (light.Intensity <= 1e-5) {
        outColor = vec4(0.0);
        return;
    }
    // Additive light pass must not increase the geometry coverage mask in alpha.
    outColor = vec4(EvaluateLight(light, vWorldPos, N, rgb), 0.0);
}

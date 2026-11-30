#version 450
#extension GL_EXT_nonuniform_qualifier : require
#extension GL_EXT_shader_explicit_arithmetic_types_int64 : require
#extension GL_EXT_scalar_block_layout : require
#extension GL_GOOGLE_include_directive : require

#include "volumetric_common.glsl"
#include "ngs_shadows.glsl"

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

// Next-gen shadow system (set 2, bindings 17-23): sun cascades + spot/point atlas.
float ShadowVisibility(vec3 worldPos, vec3 normal, vec3 lightDirection, RTLight light)
{
    return NgsShadow(light, worldPos, normal, lightDirection, gl_FragCoord.xy);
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

#version 450
#extension GL_EXT_nonuniform_qualifier : require
#extension GL_EXT_shader_explicit_arithmetic_types_int64 : require

layout(location = 0) in vec3 vWorldPos;
layout(location = 1) in vec2 vUV;

layout(location = 0) out vec4 outTransmittance;

layout(push_constant) uniform Constants {
    mat4 model;
    mat4 view;
    mat4 proj;
    vec3 lightPos;
    float farPlane;
    uint64_t vertexAddress;
    int albedoMapIdx;
    int lightType;
    vec4 albedoColor;
    int vsmTilePass;
    uint vsmVirtTileXY;
    uint vsmVirtualParams;
    int translucentCaster; // 0 = opaque (write 1,1,1), 1 = transparent tinted T
} push;

layout(set = 0, binding = 0) uniform sampler2D uTextures[];

void main() {
    vec3 rgb = max(push.albedoColor.rgb, vec3(0.0));
    float alpha = clamp(push.albedoColor.a, 0.0, 1.0);
    if (push.albedoMapIdx >= 0) {
        vec4 sampled = texture(uTextures[nonuniformEXT(push.albedoMapIdx)], vUV);
        rgb *= max(sampled.rgb, vec3(0.0));
        alpha *= sampled.a;
    }

    if (push.translucentCaster != 0) {
        // alpha = opacity. T=1 fully lit, T=0 fully blocked, mid = tinted by surface color.
        float a = clamp(alpha, 0.0, 1.0);
        if (a <= 0.001)
            discard;
        // Strong pull toward caster RGB; soft (quadratic) darkening so mid-alpha
        // glass keeps readable chroma instead of muddy gray *(1-a).
        vec3 tint = max(rgb, vec3(0.0));
        vec3 filtered = mix(vec3(1.0), tint, clamp(a * 1.2, 0.0, 1.0));
        vec3 T = filtered * (1.0 - a * a);
        outTransmittance = vec4(T, 1.0);
    } else {
        // Dual-map: opaque casters do not write the color cube (pass skips them).
        // Keep white so accidental draws leave transmittance clear.
        outTransmittance = vec4(1.0);
    }

    if (push.lightType == 0) {
        float distance = length(vWorldPos - push.lightPos);
        float normalized = distance / push.farPlane;
        gl_FragDepth = min(normalized, 1.0);
    } else {
        vec4 clip = push.proj * push.view * vec4(vWorldPos, 1.0);
        gl_FragDepth = clip.z / max(clip.w, 0.00001);
    }
}

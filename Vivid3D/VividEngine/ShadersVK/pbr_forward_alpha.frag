#version 450
#extension GL_EXT_nonuniform_qualifier : require

layout(location = 0) in vec2 vTexCoord;
layout(location = 1) in vec4 vColor;
layout(location = 2) in vec3 vWorldPos;
layout(location = 3) in mat3 vTBN;
layout(location = 6) in vec3 vNormal;

layout(location = 0) out vec4 outColor;

layout(set = 0, binding = 0) uniform sampler2D uTextures[1024];

layout(push_constant) uniform Constants {
    mat4 uModel;
    mat4 uView;
    mat4 uProj;
    vec4 uCamPosPad;
    vec4 uAlbedoColor;
    vec4 uEmissiveAndMap;
} push;

void main() {
    int albedoIdx = int(push.uEmissiveAndMap.w + 0.5);
    vec4 sampled = vec4(1.0);
    if (albedoIdx >= 0)
        sampled = texture(uTextures[nonuniformEXT(albedoIdx)], vTexCoord);

    vec3 albedo = pow(max(sampled.rgb, vec3(0.0)), vec3(2.2)) * pow(max(push.uAlbedoColor.rgb, vec3(0.0)), vec3(2.2));
    // uCamPosPad.w is Opacity. Albedo alpha of 1 with Opacity 1 is a solid tint.
    float alpha = clamp(sampled.a * push.uAlbedoColor.a * push.uCamPosPad.w, 0.0, 1.0);
    if (alpha <= 0.001)
        discard;

    // Same approximation as the material-editor Transparent Path:
    // blend albedo, and use emissive when an emissive factor is set.
    vec3 emissive = push.uEmissiveAndMap.xyz;
    vec3 rgb = mix(albedo, emissive, step(0.001, length(emissive)));
    outColor = vec4(rgb, alpha);
}

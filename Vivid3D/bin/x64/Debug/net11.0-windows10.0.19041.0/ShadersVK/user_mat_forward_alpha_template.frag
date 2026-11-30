#version 450
#extension GL_EXT_nonuniform_qualifier : require

layout(location = 0) in vec2 vTexCoord;
layout(location = 1) in vec4 vColor;
layout(location = 2) in vec3 vWorldPos;
layout(location = 3) in mat3 vTBN;
layout(location = 6) in vec3 vNormal;

layout(location = 0) out vec4 outColor;

layout(push_constant) uniform Constants {
    mat4 uModel;
    mat4 uView;
    mat4 uProj;
    vec4 uCamPosPad;
} push;

// [USER_GRAPH_UNIFORMS]

// [USER_GRAPH_FUNCTIONS]

void main() {
    vec3 albedo = vec3(1.0);
    float alpha = 1.0;
    vec3 emissive = vec3(0.0);
    float metallic = 0.0;
    float roughness = 0.5;
    float ao = 1.0;
    vec3 N = normalize(vNormal);
    vec3 uCamPos = push.uCamPosPad.xyz;

    // Texture graph nodes use textureGrad(..., duv_dx, duv_dy) (same as vis resolve).
    vec2 duv_dx = dFdx(vTexCoord);
    vec2 duv_dy = dFdy(vTexCoord);

    // [USER_GRAPH_CODE]

    float a = clamp(alpha, 0.0, 1.0);
    if (a <= 0.001)
        discard;

    // Unlit Simple sets metallic = -2 and writes emissive = color.
    // PBR transparent blends albedo (lit approximation can come later).
    // Straight alpha + SrcAlpha/OneMinusSrcAlpha (do NOT premultiply here —
    // premultiply + opaque write looks like solid black holes).
    vec3 rgb = (metallic <= -1.5) ? emissive : mix(albedo, emissive, step(0.001, length(emissive)));
    outColor = vec4(rgb, a);
}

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

layout(set = 0, binding = 0) uniform sampler2D u_tex_tex2_A8B1B67;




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

    
    // --- Graph Output Overrides (Simple) ---
    vec4 texColor_A8B1B67 = textureGrad(u_tex_tex2_A8B1B67, vTexCoord, duv_dx, duv_dy);
    texColor_A8B1B67.rgb = pow(texColor_A8B1B67.rgb, vec3(2.2));
    ivec2 texColor_A8B1B67_size = textureSize(u_tex_tex2_A8B1B67, 0);
    vec2 texColor_A8B1B67_dx = duv_dx * vec2(texColor_A8B1B67_size);
    vec2 texColor_A8B1B67_dy = duv_dy * vec2(texColor_A8B1B67_size);
    float texColor_A8B1B67_maxD = max(dot(texColor_A8B1B67_dx, texColor_A8B1B67_dx), dot(texColor_A8B1B67_dy, texColor_A8B1B67_dy));
    float texColor_A8B1B67_lod = max(0.0, 0.5 * log2(texColor_A8B1B67_maxD));
    texColor_A8B1B67.a = clamp(texColor_A8B1B67.a * (1.0 + texColor_A8B1B67_lod * 0.75), 0.0, 1.0);
    vec4 node_make4_56781915 = vec4(texColor_A8B1B67.r, texColor_A8B1B67.g, texColor_A8B1B67.b, texColor_A8B1B67.a);
    albedo = node_make4_56781915.rgb;
    alpha = node_make4_56781915.a;
    emissive = node_make4_56781915.rgb;
    metallic = -2.0;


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

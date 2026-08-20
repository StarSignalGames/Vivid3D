#version 450
#extension GL_EXT_nonuniform_qualifier : require
#extension GL_EXT_shader_explicit_arithmetic_types_int64 : require

// Matches shadow_bf.vert outputs. Graph code expects the forward-alpha interpolant names.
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
    int translucentCaster;
} push;

layout(set = 0, binding = 0) uniform sampler2D u_tex_tex2_A8B1B67;




void main() {
    vec2 vTexCoord = vUV;
    vec3 vNormal = vec3(0.0, 1.0, 0.0);
    mat3 vTBN = mat3(1.0);
    vec4 vColor = vec4(1.0);
    vec3 uCamPos = push.lightPos;

    vec3 albedo = vec3(1.0);
    float alpha = 1.0;
    vec3 emissive = vec3(0.0);
    float metallic = 0.0;
    float roughness = 0.5;
    float ao = 1.0;
    vec3 N = vNormal;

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

    vec3 rgb = (metallic <= -1.5) ? emissive : mix(albedo, emissive, step(0.001, length(emissive)));
    rgb = max(rgb, vec3(0.0));

    // alpha = opacity. T = 1 fully lit through, T = 0 fully blocked, mid = tinted.
    // Strong caster tint + soft quadratic darkening (linear *(1-a) crushed chroma).
    vec3 tint = max(rgb, vec3(0.0));
    vec3 filtered = mix(vec3(1.0), tint, clamp(a * 1.2, 0.0, 1.0));
    vec3 T = filtered * (1.0 - a * a);
    outTransmittance = vec4(T, 1.0);

    if (push.lightType == 0) {
        float distance = length(vWorldPos - push.lightPos);
        float normalized = distance / max(push.farPlane, 0.0001);
        gl_FragDepth = min(normalized, 1.0);
    } else {
        vec4 clip = push.proj * push.view * vec4(vWorldPos, 1.0);
        gl_FragDepth = clip.z / max(clip.w, 0.00001);
    }
}

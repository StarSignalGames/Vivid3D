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

layout(set = 0, binding = 0) uniform sampler2D u_tex_SmoothRockFloor_normal_859456A;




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

    
    // --- Graph Output Overrides ---
    vec4 node_v4_22993468 = vec4(0, 1, 1, 1);
    albedo = node_v4_22993468.rgb;
    alpha = node_v4_22993468.a;
    vec4 texColor_859456A = textureGrad(u_tex_SmoothRockFloor_normal_859456A, vTexCoord, duv_dx, duv_dy);
    texColor_859456A.rgb = pow(texColor_859456A.rgb, vec3(2.2));
    ivec2 texColor_859456A_size = textureSize(u_tex_SmoothRockFloor_normal_859456A, 0);
    vec2 texColor_859456A_dx = duv_dx * vec2(texColor_859456A_size);
    vec2 texColor_859456A_dy = duv_dy * vec2(texColor_859456A_size);
    float texColor_859456A_maxD = max(dot(texColor_859456A_dx, texColor_859456A_dx), dot(texColor_859456A_dy, texColor_859456A_dy));
    float texColor_859456A_lod = max(0.0, 0.5 * log2(texColor_859456A_maxD));
    texColor_859456A.a = clamp(texColor_859456A.a * (1.0 + texColor_859456A_lod * 0.75), 0.0, 1.0);
    vec3 node_make3_60690907 = vec3(texColor_859456A.r, texColor_859456A.g, texColor_859456A.a);
    N = normalize(vTBN * node_make3_60690907);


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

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

layout(set = 0, binding = 0) uniform sampler2D u_tex_tex1_566509B4;



float node_hash(vec2 p) {
    p = fract(p * vec2(123.34, 456.21));
    p += dot(p, p + 45.32);
    return fract(p.x * p.y);
}

vec3 node_voronoi(vec2 x) {
    vec2 n = floor(x);
    vec2 f = fract(x);
    vec2 mg, mr;
    float md = 8.0;
    for (int j=-1; j<=1; j++) {
        for (int i=-1; i<=1; i++) {
            vec2 g = vec2(float(i),float(j));
            vec2 o = vec2(node_hash(n + g));
            vec2 r = g + o - f;
            float d = dot(r,r);
            if (d < md) {
                md = d;
                mr = r;
                mg = g;
            }
        }
    }
    return vec3(sqrt(md), mr);
}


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
    vec4 texColor_566509B4 = textureGrad(u_tex_tex1_566509B4, vTexCoord, duv_dx, duv_dy);
    texColor_566509B4.rgb = pow(texColor_566509B4.rgb, vec3(2.2));
    ivec2 texColor_566509B4_size = textureSize(u_tex_tex1_566509B4, 0);
    vec2 texColor_566509B4_dx = duv_dx * vec2(texColor_566509B4_size);
    vec2 texColor_566509B4_dy = duv_dy * vec2(texColor_566509B4_size);
    float texColor_566509B4_maxD = max(dot(texColor_566509B4_dx, texColor_566509B4_dx), dot(texColor_566509B4_dy, texColor_566509B4_dy));
    float texColor_566509B4_lod = max(0.0, 0.5 * log2(texColor_566509B4_maxD));
    texColor_566509B4.a = clamp(texColor_566509B4.a * (1.0 + texColor_566509B4_lod * 0.75), 0.0, 1.0);
    vec3 node_vor_63378138_raw = node_voronoi(vTexCoord * 5.0);
    float node_vor_63378138_dist = node_vor_63378138_raw.x;
    vec2 node_vor_63378138_cells = node_vor_63378138_raw.yz;
    vec4 node_make4_40596041 = vec4(texColor_566509B4.r, texColor_566509B4.g, texColor_566509B4.b, node_vor_63378138_dist);
    albedo = node_make4_40596041.rgb;
    alpha = node_make4_40596041.a;
    emissive = node_make4_40596041.rgb;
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

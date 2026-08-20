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

layout(set = 0, binding = 0) uniform sampler2D u_tex_SmoothRockFloor_albedo_7D6111F9;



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
    vec4 texColor_7D6111F9 = textureGrad(u_tex_SmoothRockFloor_albedo_7D6111F9, vTexCoord, duv_dx, duv_dy);
    texColor_7D6111F9.rgb = pow(texColor_7D6111F9.rgb, vec3(2.2));
    ivec2 texColor_7D6111F9_size = textureSize(u_tex_SmoothRockFloor_albedo_7D6111F9, 0);
    vec2 texColor_7D6111F9_dx = duv_dx * vec2(texColor_7D6111F9_size);
    vec2 texColor_7D6111F9_dy = duv_dy * vec2(texColor_7D6111F9_size);
    float texColor_7D6111F9_maxD = max(dot(texColor_7D6111F9_dx, texColor_7D6111F9_dx), dot(texColor_7D6111F9_dy, texColor_7D6111F9_dy));
    float texColor_7D6111F9_lod = max(0.0, 0.5 * log2(texColor_7D6111F9_maxD));
    texColor_7D6111F9.a = clamp(texColor_7D6111F9.a * (1.0 + texColor_7D6111F9_lod * 0.75), 0.0, 1.0);
    vec3 node_vor_22993468_raw = node_voronoi(vTexCoord * 5.0);
    float node_vor_22993468_dist = node_vor_22993468_raw.x;
    vec2 node_vor_22993468_cells = node_vor_22993468_raw.yz;
    vec4 node_make4_30479632 = vec4(texColor_7D6111F9.r, texColor_7D6111F9.g, texColor_7D6111F9.b, node_vor_22993468_dist);
    albedo = node_make4_30479632.rgb;
    alpha = node_make4_30479632.a;
    emissive = node_make4_30479632.rgb;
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

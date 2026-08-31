#version 450
#define V3D_USER_GRAPH 1
#extension GL_EXT_nonuniform_qualifier : require

// Standalone compile of this template (engine shader sweep) needs dummy samplers.
// Injected user materials define V3D_USER_GRAPH and supply these in USER_GRAPH_UNIFORMS.
#ifndef V3D_USER_GRAPH
layout(set = 0, binding = 0) uniform sampler2D uRefractionScene;
layout(set = 0, binding = 1) uniform sampler2D uRefractionDepth;
#define 0.1200 0.04
#endif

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

layout(set = 0, binding = 0) uniform sampler2D uRefractionDepth;
layout(set = 0, binding = 1) uniform sampler2D uRefractionScene;
layout(set = 0, binding = 2) uniform sampler2D u_tex_SmoothRockFloor_normal_859456A;




// Negative viewport height: NDC +Y maps to framebuffer y = 0 (texture uv.y = 0).
vec2 ViewToScreenUV(vec3 viewPos) {
    vec4 clip = push.uProj * vec4(viewPos, 1.0);
    float w = clip.w;
    if (abs(w) < 1e-6)
        return vec2(-1.0);
    vec2 ndc = clip.xy / w;
    return vec2(ndc.x * 0.5 + 0.5, 0.5 - ndc.y * 0.5);
}

vec3 MarchRefraction(vec3 viewPos, vec3 viewN, vec2 screenUV) {
    float surfaceZ = abs(viewPos.z);
    vec3 I = normalize(viewPos);
    if (dot(viewN, I) > 0.0)
        viewN = -viewN;

    vec3 R = refract(I, viewN, 1.0 / 1.5);
    if (dot(R, R) < 1e-6)
        R = I;

    float maxTravel = max(0.05, float(0.1200) * 50.0);
    const int kSteps = 16;
    const int kRefine = 4;
    const float kThickness = 0.5;
    const float kFrontEps = 0.02;

    vec3 rayPos = viewPos + R * 0.02;
    vec3 rayStep = R * (maxTravel / float(kSteps));
    vec2 sampleUV = screenUV;
    vec2 lastBehindUV = screenUV;
    bool hit = false;

    for (int i = 0; i < kSteps; i++) {
        rayPos += rayStep;
        vec2 uv = ViewToScreenUV(rayPos);
        if (uv.x < 0.001 || uv.x > 0.999 || uv.y < 0.001 || uv.y > 0.999)
            break;

        float sceneZ = texture(uRefractionDepth, uv).r;
        float rayZ = abs(rayPos.z);

        // Object is closer than the glass — skip (foreground leak).
        if (sceneZ + kFrontEps < surfaceZ)
            continue;

        lastBehindUV = uv;
        float behind = rayZ - sceneZ;
        if (behind >= -kFrontEps && behind <= kThickness) {
            vec3 searchPos = rayPos;
            vec3 searchStep = rayStep;
            for (int b = 0; b < kRefine; b++) {
                searchStep *= 0.5;
                vec2 suv = ViewToScreenUV(searchPos);
                suv = clamp(suv, vec2(0.001), vec2(0.999));
                float sSceneZ = texture(uRefractionDepth, suv).r;
                float sRayZ = abs(searchPos.z);
                if (sSceneZ + kFrontEps < surfaceZ || (sRayZ - sSceneZ) > 0.0)
                    searchPos -= searchStep;
                else
                    searchPos += searchStep;
            }
            sampleUV = clamp(ViewToScreenUV(searchPos), vec2(0.001), vec2(0.999));
            hit = true;
            break;
        }
    }

    if (!hit)
        sampleUV = lastBehindUV;

    return texture(uRefractionScene, sampleUV).rgb;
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

    vec3 viewN = normalize(mat3(push.uView) * N);
    vec4 viewPosH = push.uView * vec4(vWorldPos, 1.0);
    vec3 viewPos = viewPosH.xyz;
    ivec2 sceneSize = textureSize(uRefractionScene, 0);
    vec2 screenUV = gl_FragCoord.xy / max(vec2(sceneSize), vec2(1.0));
    vec3 refracted = MarchRefraction(viewPos, viewN, screenUV);
    // Albedo (or Simple Color via emissive) tints the grab. No PBR lighting —
    // this pass has no light set, and shading an opaque BRDF into transmission
    // would hide the refraction. Emissive on PBR is added, not multiplied.
    vec3 tint = (metallic <= -1.5) ? emissive : albedo;
    vec3 glow = (metallic <= -1.5) ? vec3(0.0) : emissive;
    outColor = vec4(refracted * tint + glow, 1.0);
}

#version 450

layout(location = 0) in vec3 aPos;
layout(location = 1) in vec3 aNormal;
layout(location = 2) in vec2 aUV;
layout(location = 3) in vec3 aTangent;

layout(location = 0) out vec3 vWorldPos;
layout(location = 1) out vec3 vNormal;
layout(location = 2) out mat3 vTBN;
layout(location = 5) out vec4 vClip;
layout(location = 6) out vec4 vReflectClip;

layout(push_constant) uniform Constants {
    mat4 uModel;
    mat4 uViewProj;
    mat4 uReflectViewProj;
    vec4 uCamPosTime;      // xyz cam, w time
    vec4 uAlbedo;          // rgb + unused
    vec4 uParams;          // metallic, roughness, refraction, depthFade
    vec4 uAbsorptionEnv;   // xyz absorption, w hasEnv (0/1)
} push;

void main() {
    vec4 worldPos = push.uModel * vec4(aPos, 1.0);
    vWorldPos = worldPos.xyz;

    // Packed A2B10G10R10 arrives as unorm [0,1]
    vec3 normal = aNormal * 2.0 - 1.0;
    vec3 tangent = aTangent * 2.0 - 1.0;
    vec3 T = normalize(mat3(push.uModel) * tangent);
    vec3 N = normalize(mat3(push.uModel) * normal);
    vec3 B = cross(N, T);
    vTBN = mat3(T, B, N);
    vNormal = N;

    vClip = push.uViewProj * worldPos;
    vReflectClip = push.uReflectViewProj * worldPos;
    gl_Position = vClip;
}

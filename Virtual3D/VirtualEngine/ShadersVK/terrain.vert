#version 450

layout(location = 0) in vec3 aPos;
layout(location = 1) in uint aPackedNormal;
layout(location = 2) in vec2 aUV;
layout(location = 3) in uint aPackedTangent;

layout(location = 0) out vec2 vLayerUV;
layout(location = 1) out vec3 vViewNormal;
layout(location = 2) out vec3 vViewTangent;
layout(location = 3) out vec3 vViewBitangent;
layout(location = 4) out vec3 vViewPos;
layout(location = 5) out vec4 vCurrClip;
layout(location = 6) out vec4 vPrevClip;

layout(set = 0, binding = 3) uniform TerrainFrame {
    mat4 uView;
    mat4 uPrevViewProj;
    vec4 uJitter; // xy = projection jitter in NDC, zw = resolve width/height
} frame;

layout(push_constant) uniform TerrainPush {
    mat4 uModel;
    mat4 uNormalMatrix;
    mat4 uPrevModel;
    mat4 uViewProj;
} push;

vec3 DecodePackedVec(uint packed) {
    return vec3(
        float(packed & 1023u),
        float((packed >> 10u) & 1023u),
        float((packed >> 20u) & 1023u)
    ) / 1023.0 * 2.0 - 1.0;
}

void main() {
    vLayerUV = aUV;

    vec4 worldPos = push.uModel * vec4(aPos, 1.0);
    vec4 clip = push.uViewProj * worldPos;
    gl_Position = clip;
    vViewPos = (frame.uView * worldPos).xyz;
    // uViewProj carries this frame's TAA jitter, uPrevViewProj does not — strip it so the
    // motion vector describes scene motion only.
    vCurrClip = vec4(clip.xy - frame.uJitter.xy * clip.w, clip.zw);
    vPrevClip = frame.uPrevViewProj * (push.uPrevModel * vec4(aPos, 1.0));

    vec3 modelNormal = DecodePackedVec(aPackedNormal);
    vec3 modelTangent = DecodePackedVec(aPackedTangent);
    mat3 normalMat = mat3(frame.uView) * mat3(push.uNormalMatrix);
    vec3 N = normalize(normalMat * modelNormal);
    vec3 T = normalize(normalMat * modelTangent);
    vec3 B = normalize(cross(N, T));
    vViewNormal = N;
    vViewTangent = T;
    vViewBitangent = B;
}

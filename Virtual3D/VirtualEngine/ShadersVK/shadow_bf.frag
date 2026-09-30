#version 450
#extension GL_EXT_nonuniform_qualifier : require
#extension GL_EXT_shader_explicit_arithmetic_types_int64 : require

layout(location = 0) in vec3 vWorldPos;
layout(location = 1) in vec2 vUV;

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

layout(set = 0, binding = 0) uniform sampler2D uTextures[];

void main() {
    float pointSlope = 0.0;
    float pointNormalized = 0.0;
    float pointFar = 1.0;
    if (push.lightType == 0) {
        pointFar = max(push.farPlane, 0.001);
        float pointDist = length(vWorldPos - push.lightPos);
        pointNormalized = pointDist / pointFar;
        // World-space slope, before any discard. An edge-on floor texel covers
        // many centimeters of radial depth; a few millimeters of bias leaves
        // the far side of that texel shadowing itself.
        pointSlope = min(max(abs(dFdx(pointDist)), abs(dFdy(pointDist))), 0.2);
    }

    float alpha = push.albedoColor.a;
    if (push.albedoMapIdx >= 0) {
        alpha *= texture(uTextures[nonuniformEXT(push.albedoMapIdx)], vUV).a;
    }

    // Match visible coverage. Treating the full triangles of masked foliage,
    // fences, decals, etc. as opaque creates large shadows with no visible caster.
    if (alpha < 0.1)
        discard;

    if (push.lightType == 0) {

        // Validate coverage against the unmodified world position. This keeps a
        // triangle clipped at one cube face from writing radial depth into a
        // different face because of interpolation at the face/near boundary.
        vec4 clip = push.proj * push.view * vec4(vWorldPos, 1.0);
        if (clip.w <= 1e-4)
            discard;
        vec2 ndc = clip.xy / clip.w;
        if (abs(ndc.x) > 1.001 || abs(ndc.y) > 1.001)
            discard;

        // Push the stored surface a few millimeters farther so the receiver,
        // reconstructed from the camera depth buffer, does not occlude itself.
        gl_FragDepth = min((pointNormalized * pointFar + pointSlope + 0.01) / pointFar, 1.0);
    } else {
        vec4 clip = push.proj * push.view * vec4(vWorldPos, 1.0);
        float depth = clip.z / max(clip.w, 0.00001);
        float slope = max(abs(dFdx(depth)), abs(dFdy(depth)));
        gl_FragDepth = min(depth + slope + 2e-5, 1.0);
    }
}

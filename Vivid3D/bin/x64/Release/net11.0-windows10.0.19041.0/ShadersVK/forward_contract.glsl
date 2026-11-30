#ifndef VE_FORWARD_CONTRACT_GLSL
#define VE_FORWARD_CONTRACT_GLSL

#include "volumetric_common.glsl"
#include "ngs_shadows.glsl"

struct VEForwardData {
    mat4 uModel;
    mat4 uView;
    mat4 uProjection;
    vec4 uCameraNear;       // xyz camera world position, w near plane
    vec4 uFarTimeReceive;   // x far plane, y seconds, z receive-shadows, w light count
    vec4 uParams[4];
    mat4 uPrevView;
};

layout(std430, set = 0, binding = 0) readonly buffer VEForwardDataBuffer {
    VEForwardData veForwardItems[];
};
layout(push_constant) uniform VEForwardDraw {
    uint uDrawIndex;
} veForwardDraw;

#define veForward veForwardItems[veForwardDraw.uDrawIndex]
#define VE_FORWARD_MODEL veForward.uModel
#define VE_FORWARD_VIEW veForward.uView
#define VE_FORWARD_PROJECTION veForward.uProjection
#define VE_FORWARD_VIEW_PROJECTION (veForward.uProjection * veForward.uView)
#define VE_FORWARD_PREV_VIEW veForward.uPrevView
#define VE_FORWARD_CAMERA_POSITION veForward.uCameraNear.xyz
#define VE_FORWARD_NEAR veForward.uCameraNear.w
#define VE_FORWARD_FAR veForward.uFarTimeReceive.x
#define VE_FORWARD_TIME veForward.uFarTimeReceive.y
#define VE_FORWARD_RECEIVE_SHADOWS (veForward.uFarTimeReceive.z >= 0.5)
#define VE_FORWARD_LIGHT_COUNT int(veForward.uFarTimeReceive.w)

layout(std430, set = 1, binding = 0) readonly buffer VEForwardLights { RTLight veLights[]; };

// Shadows: next-gen shadow system (set 2, bindings 17-23). Same visibility as deferred lighting.
// The noise seed comes from the world position so this header also compiles in non-fragment stages.
vec2 VEForwardShadowNoiseSeed(vec3 worldPos)
{
    return worldPos.xz * 211.0 + worldPos.yy * 97.0;
}

float VEForwardShadowVisibility(vec3 worldPos, vec3 normal, vec3 lightDirection, RTLight light)
{
    if (!VE_FORWARD_RECEIVE_SHADOWS)
        return 1.0;
    return NgsShadow(light, worldPos, normal, lightDirection, VEForwardShadowNoiseSeed(worldPos));
}

// Kept for shaders written against the pre-NGS contract.
float VEForwardTraditionalShadow(vec3 worldPos, vec3 normal, vec3 lightDirection, RTLight light)
{
    return VEForwardShadowVisibility(worldPos, normal, lightDirection, light);
}

float VEForwardDirectionalCsmShadow(vec3 worldPos, vec3 normal, vec3 lightDirection, RTLight light)
{
    return VEForwardShadowVisibility(worldPos, normal, lightDirection, light);
}

#endif

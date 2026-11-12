#ifndef DIRECTIONAL_CSM_GLSL
#define DIRECTIONAL_CSM_GLSL

#include "csm_receiver_bias.glsl"

struct DirectionalCsmEntry {
    mat4 cascadeViewProj0;
    mat4 cascadeViewProj1;
    mat4 cascadeViewProj2;
    mat4 cascadeViewProj3;
    vec4 splits;
    vec4 info;
    vec4 cascadeParams0;
    vec4 cascadeParams1;
    vec4 cascadeParams2;
    vec4 cascadeParams3;
};

layout(std430, set = 2, binding = 7) readonly buffer DirectionalCsmBuffer { DirectionalCsmEntry directionalCsm[]; };

#endif

#ifndef DIRECTIONAL_CSM_GLSL
#define DIRECTIONAL_CSM_GLSL

struct DirectionalCsmEntry {
    mat4 cascadeViewProj0;
    mat4 cascadeViewProj1;
    mat4 cascadeViewProj2;
    mat4 cascadeViewProj3;
    vec4 splits;
    vec4 info;
};

layout(std430, set = 2, binding = 7) readonly buffer DirectionalCsmBuffer { DirectionalCsmEntry directionalCsm[]; };

#endif

#version 450
#extension GL_GOOGLE_include_directive : require

#include "forward_contract.glsl"

// RTVertex: loc0 pos, loc1 packedNormal (unused), loc2 uv, ...
layout(location = 0) in vec3 aPosition;
layout(location = 2) in vec2 aUV;

layout(location = 0) out vec2 vUV;

void main()
{
    vec4 world = VE_FORWARD_MODEL * vec4(aPosition, 1.0);
    vUV = aUV;
    gl_Position = VE_FORWARD_PROJECTION * VE_FORWARD_VIEW * world;
}

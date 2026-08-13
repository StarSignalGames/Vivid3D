#version 450
#extension GL_GOOGLE_include_directive : require

#include "forward_contract.glsl"

layout(location = 0) in vec3 aPosition;
// Camera-relative world position — keeps interpolation precise on a huge follow-plane.
layout(location = 0) out vec3 vWorldPosCamRel;

void main()
{
    vec4 worldPosition = VE_FORWARD_MODEL * vec4(aPosition, 1.0);
    vWorldPosCamRel = worldPosition.xyz - VE_FORWARD_CAMERA_POSITION;
    gl_Position = VE_FORWARD_PROJECTION * VE_FORWARD_VIEW * worldPosition;
}

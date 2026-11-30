#version 460

// Star field: one instanced draw. Each instance is one star (a camera-facing quad). Stars are vertex data, not nodes.
layout(location = 0) in vec3 aPos;     // world position
layout(location = 1) in float aSize;   // world size (diameter)
layout(location = 2) in vec4 aColor;   // tint (rgb) and brightness (a)
layout(location = 3) in uint aTex;     // bindless texture slot for this star's sprite

layout(push_constant) uniform StarPush
{
    mat4 uViewProj;   // same matrix convention as the particle billboards (view * vulkanProj)
    vec4 uCamRight;   // camera right axis (xyz)
    vec4 uCamUp;      // camera up axis (xyz)
} pc;

layout(location = 0) out vec4 vColor;
layout(location = 1) out vec2 vUV;
layout(location = 2) flat out uint vTex;
layout(location = 3) out float vFade;

// Distance dimming: full brightness up to DimStart, fading linearly to DimMin at DimStart + DimRange.
const float DimStart = 600.0;
const float DimRange = 3000.0;
const float DimMin = 0.12;

void main()
{
    // Triangle strip corners: 0..3
    vec2 corner = vec2(
        (gl_VertexIndex == 1 || gl_VertexIndex == 3) ? 1.0 : -1.0,
        (gl_VertexIndex >= 2) ? 1.0 : -1.0);
    vec3 world = aPos + (pc.uCamRight.xyz * corner.x + pc.uCamUp.xyz * corner.y) * (aSize * 0.5);
    gl_Position = pc.uViewProj * vec4(world, 1.0);

    // For a perspective projection, clip w is the distance in front of the camera.
    float dist = gl_Position.w;
    vFade = clamp(1.0 - (dist - DimStart) / DimRange, DimMin, 1.0);

    vColor = aColor;
    vUV = corner * 0.5 + 0.5;
    vTex = aTex;
}

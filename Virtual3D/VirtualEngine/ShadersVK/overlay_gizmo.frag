#version 450

// MSAA gizmo fragment. Occludes against 1× scene depth without an MSAA depth target.

layout(set = 0, binding = 0) uniform sampler2D uSceneDepth;

layout(location = 0) in vec4 vColor;
layout(location = 1) in float vLinearDepth;

layout(location = 0) out vec4 FragColor;

void main()
{
    float sceneZ = texelFetch(uSceneDepth, ivec2(gl_FragCoord.xy), 0).r;
    if (gl_FragCoord.z > sceneZ)
        discard;
    FragColor = vColor;
}

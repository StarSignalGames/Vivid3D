#version 450

// MSAA gizmo fragment. Always on top — no scene-depth occlusion
// (editor handles must remain visible through geometry).

layout(set = 0, binding = 0) uniform sampler2D uSceneDepth;

layout(location = 0) in vec4 vColor;
layout(location = 1) in float vLinearDepth;

layout(location = 0) out vec4 FragColor;

void main()
{
    // Keep uSceneDepth bound for layout compatibility with the overlay MSAA
    // descriptor set; depth is intentionally unused so gizmos never hide.
    FragColor = vColor;
}

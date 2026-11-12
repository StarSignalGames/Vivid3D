#version 450

// Mesh-edit selection overlay. No scene-depth discard and no descriptor set —
// drawn after the cyan wireframe so orange lines/faces stay visible on top
// (non-MSAA pipelines have empty set layouts; MSAA still binds a unused depth set).

layout(location = 0) in vec4 vColor;
layout(location = 1) in float vLinearDepth;

layout(location = 0) out vec4 FragColor;

void main()
{
    FragColor = vColor;
}

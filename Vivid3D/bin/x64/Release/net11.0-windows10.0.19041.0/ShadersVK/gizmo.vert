#version 450

layout(location = 0) in vec3 aPos;
layout(location = 4) in vec4 aColor;

layout(location = 0) out vec4 vColor;
layout(location = 1) out float vLinearDepth;

layout(push_constant) uniform Constants {
    mat4 uMVP;
} push;

void main() {
    vColor = aColor;
    gl_Position = push.uMVP * vec4(aPos, 1.0);
    vLinearDepth = 0.01; // Always draw gizmos in front of everything by setting a very small depth
}

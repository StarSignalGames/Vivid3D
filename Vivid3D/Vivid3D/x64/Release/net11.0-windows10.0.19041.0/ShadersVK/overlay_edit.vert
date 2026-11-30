#version 450

// Mesh-edit overlay: same inputs as grid.vert, with a slight depth pull so
// hardware lines / points sit on top of the shaded surface without CPU bias.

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
    // Tiny pull so coplanar overlay wins LessOrEqual without drawing through nearer geo.
    gl_Position.z -= 0.00025 * gl_Position.w;
    gl_PointSize = 5.0;
    vLinearDepth = gl_Position.w;
}

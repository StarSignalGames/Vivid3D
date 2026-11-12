#version 450

layout(location = 0) in vec4 vColor;
layout(location = 1) in float vLinearDepth;

layout(location = 0) out vec4 FragColor;
layout(location = 1) out float OutLinearDepth;

void main() {
    FragColor = vColor;
    OutLinearDepth = vLinearDepth;
}

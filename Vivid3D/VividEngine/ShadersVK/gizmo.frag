#version 450

layout(location = 0) in vec4 vColor;
layout(location = 1) in float vLinearDepth;

layout(location = 0) out vec4 FragColor;

void main() {
    // Display-referred axis colors (authored R/G/B). Drawn after ACES into the SDR
    // UNORM target — do not write into HDR or tonemap will wash them to pastel white.
    FragColor = vColor;
}

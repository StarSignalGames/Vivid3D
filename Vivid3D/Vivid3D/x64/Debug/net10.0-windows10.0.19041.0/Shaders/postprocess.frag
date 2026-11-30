#version 330 core
layout(location = 0) out vec4 FragColor;

in vec2 vTexCoord;
in vec4 vColor;

uniform sampler2D uColorMap;
// [USER_GRAPH_UNIFORMS]

// [USER_GRAPH_FUNCTIONS]

void main()
{
    // Default color is the scene color sampled at current UVs
    vec4 color = texture(uColorMap, vTexCoord) * vColor;

    // [USER_GRAPH_CODE]

    FragColor = color;
}

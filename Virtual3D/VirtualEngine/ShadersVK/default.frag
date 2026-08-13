#version 450
layout (location = 0) out vec4 FragColor;

layout (location = 0) in vec2 TexCoord;
layout (location = 1) in vec4 Color;

layout(binding = 0) uniform sampler2D texture0;

void main()
{
    FragColor = texture(texture0, TexCoord) * Color;
}

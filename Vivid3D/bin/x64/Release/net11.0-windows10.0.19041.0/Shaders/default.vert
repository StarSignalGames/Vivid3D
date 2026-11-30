#version 330 core
layout (location = 0) in vec4 aPosition;
layout (location = 1) in vec2 aTexCoord;
layout (location = 2) in vec4 aColor;

out vec2 TexCoord;
out vec4 Color;

uniform mat4 projection;

void main()
{
    TexCoord = aTexCoord;
    Color = aColor;
    gl_Position = projection * aPosition;
}

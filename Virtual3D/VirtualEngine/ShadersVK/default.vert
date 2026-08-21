#version 450
layout (location = 0) in vec4 aPosition;
layout (location = 1) in vec2 aTexCoord;
layout (location = 2) in vec4 aColor;

layout (location = 0) out vec2 TexCoord;
layout (location = 1) out vec4 Color;

layout(push_constant) uniform PushConstants {
    mat4 projection;
    float outputMode;
    float paperWhite;
    float uiBrightness;
    float contentHdr;
} push;

void main()
{
    TexCoord = aTexCoord;
    Color = aColor;
    gl_Position = push.projection * aPosition;
}

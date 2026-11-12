#version 450
layout (location = 0) in vec4 aPosition;
layout (location = 1) in vec2 aTexCoord;
layout (location = 2) in vec4 aColor;

layout (location = 0) out vec2 TexCoord;
layout (location = 1) out vec4 Color;

// Vertex only needs the projection matrix. HDR encode params live at 64..79
// and are declared by fragment shaders (default.frag / blur / rounded_rect).
// Keeping this block at 64 bytes matches Blur/RoundedRect VertexBit ranges.
layout(push_constant) uniform PushConstants {
    mat4 projection;
} push;

void main()
{
    TexCoord = aTexCoord;
    Color = aColor;
    gl_Position = push.projection * aPosition;
}

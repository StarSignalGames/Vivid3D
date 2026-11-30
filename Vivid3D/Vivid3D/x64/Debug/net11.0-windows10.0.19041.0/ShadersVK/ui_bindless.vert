#version 450
// Bindless 2D vertex: texture slot, rounded shape (size, radius) and rounded border (colour, width).
layout (location = 0) in vec4 aPosition;
layout (location = 1) in vec2 aTexCoord;
layout (location = 2) in vec4 aColor;
layout (location = 3) in uint aTexIndex;
layout (location = 4) in vec2 aShapeSize;
layout (location = 5) in float aShapeRadius;
layout (location = 6) in vec4 aBorderColor;
layout (location = 7) in float aBorderWidth;

layout (location = 0) out vec2 TexCoord;
layout (location = 1) out vec4 Color;
layout (location = 2) flat out uint TexIndex;
layout (location = 3) flat out vec2 ShapeSizeV;
layout (location = 4) flat out float ShapeRadiusV;
layout (location = 5) flat out vec4 BorderColorV;
layout (location = 6) flat out float BorderWidthV;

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
    TexIndex = aTexIndex;
    ShapeSizeV = aShapeSize;
    ShapeRadiusV = aShapeRadius;
    BorderColorV = aBorderColor;
    BorderWidthV = aBorderWidth;
    gl_Position = push.projection * aPosition;
}
#version 450
layout (location = 0) out vec4 FragColor;

layout (location = 0) in vec2 TexCoord;
layout (location = 1) in vec4 Color;

layout (binding = 0) uniform sampler2D texY;
layout (binding = 1) uniform sampler2D texU;
layout (binding = 2) uniform sampler2D texV;

void main()
{
    float y = texture(texY, TexCoord).r;
    float u = texture(texU, TexCoord).r - 0.5;
    float v = texture(texV, TexCoord).r - 0.5;

    // BT.709 Limited Range conversion (Y: 16-235, UV: 16-240)
    float y_adj = (y - (16.0 / 255.0)) * (255.0 / 219.0);
    float u_adj = u;
    float v_adj = v;

    float r = y_adj + 1.5748 * v_adj;
    float g = y_adj - 0.1873 * u_adj - 0.4681 * v_adj;
    float b = y_adj + 1.8556 * u_adj;

    FragColor = vec4(clamp(r, 0.0, 1.0), clamp(g, 0.0, 1.0), clamp(b, 0.0, 1.0), 1.0) * Color;
}

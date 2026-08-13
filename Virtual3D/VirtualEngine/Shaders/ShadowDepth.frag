#version 330 core
out vec4 FragColor;

in vec2 TexCoord;

uniform sampler2D uDepthMap;
uniform float uBaseZ;

void main()
{
    float localDepth = texture(uDepthMap, TexCoord).r;
    
    // Total physical Z at this pixel
    // Assuming Z is in range 0-512 for better visibility/debug
    // But we'll store it as 1:1 units.
    float totalZ = uBaseZ + (localDepth * 255.0);
    
    // Store in Red channel. We use a 32-bit float target usually, or 8-bit.
    // Normalized to 0-1 for the RT. 512.0 is the max height.
    FragColor = vec4(totalZ / 512.0, 0.0, 0.0, 1.0);
}

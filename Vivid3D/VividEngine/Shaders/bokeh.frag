#version 330 core
in vec2 TexCoord;
in vec4 Color;

out vec4 FragColor;

void main()
{
    // Distance from center of quad
    float d = length(TexCoord - vec2(0.5)) * 2.0;
    
    // Soft circle falloff
    float alpha = clamp(1.0 - d, 0.0, 1.0);
    alpha = pow(alpha, 4.0); // Sharpen curve for smoother edges
    
    if (alpha <= 0.01) discard;

    FragColor = Color * alpha;
}

#version 330 core
in vec2 TexCoord;
in vec4 Color;

out vec4 FragColor;

uniform sampler2D texture0;
uniform vec2 resolution; // Resolution of the captured texture portion
uniform float radius;    // Blur radius in pixels

void main()
{
    vec4 color = vec4(0.0);
    int texSizeX = int(resolution.x);
    int texSizeY = int(resolution.y);
    
    // Simple box blur / Gaussian approximation
    float totalWeight = 0.0;
    int iRadius = int(radius);
    
    // Reduce steps for performance or increase for quality
    int step = 1;
    if (iRadius > 5) step = 2;
    if (iRadius > 10) step = 3;

    vec2 texelSize = 1.0 / resolution;

    for (int x = -iRadius; x <= iRadius; x += step)
    {
        for (int y = -iRadius; y <= iRadius; y += step)
        {
            vec2 offset = vec2(float(x), float(y)) * texelSize;
            float dist = length(vec2(x,y));
            float weight = 1.0;
            if (iRadius > 0)
                weight = 1.0 - (dist / float(iRadius));
            
            if (weight > 0.0 || dist < 0.01)
            {
                color += texture(texture0, TexCoord + offset) * weight;
                totalWeight += weight;
            }
        }
    }

    if (totalWeight > 0.0) {
        color /= totalWeight;
    }
    FragColor = color * Color;
}

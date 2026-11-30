#version 330 core
in vec2 TexCoord;
in vec4 Color;

out vec4 FragColor;

uniform sampler2D texture0;
uniform vec2 resolution; // Resolution of the texture
uniform float radius;    // Blur radius in pixels
uniform float amount;    // Chromatic aberration amount (0.0 to 1.0)

void main()
{
    vec2 texelSize = 1.0 / resolution;
    float chromOffset = amount * 0.02; // Scaled offset

    // Chromatic sampling (R, G, B with offsets)
    vec4 result = vec4(0.0);
    float totalWeight = 0.0;
    
    int iRadius = int(radius);
    int step = 1;
    if (iRadius > 5) step = 2;
    if (iRadius > 10) step = 3;

    for (int x = -iRadius; x <= iRadius; x += step)
    {
        for (int y = -iRadius; y <= iRadius; y += step)
        {
            float dist = length(vec2(x,y));
            float weight = 1.0;
            if (iRadius > 0)
                weight = 1.0 - (dist / float(iRadius));
            
            if (weight > 0.0 || dist < 0.01)
            {
                vec2 offset = vec2(float(x), float(y)) * texelSize;
                
                // Sample R with positive offset, B with negative offset, G centered
                float r = texture(texture0, TexCoord + offset + vec2(chromOffset, 0.0)).r;
                float g = texture(texture0, TexCoord + offset).g;
                float b = texture(texture0, TexCoord + offset - vec2(chromOffset, 0.0)).b;
                float a = texture(texture0, TexCoord + offset).a;
                
                result += vec4(r, g, b, a) * weight;
                totalWeight += weight;
            }
        }
    }

    if (totalWeight > 0.0) {
        result /= totalWeight;
    }
    
    FragColor = result * Color;
}

#version 330 core
out vec2 FragColor;

in vec2 vTexCoord;

uniform sampler2D uVelocityMap;
uniform vec2 uTexelSize; // Half-res texel size

void main()
{
    vec2 maxVel = vec2(0.0);
    float maxMagSq = -1.0;
    
    // Smooth Dilation (5x5 neighborhood at half-res = 10x10 full res)
    // This finds the "maximum motion influence" for the local area
    for (int y = -2; y <= 2; y++)
    {
        for (int x = -2; x <= 2; x++)
        {
            vec2 vel = texture(uVelocityMap, vTexCoord + vec2(x, y) * uTexelSize).rg;
            
            // Sanitization
            if (any(isnan(vel)) || any(isinf(vel))) vel = vec2(0.0);

            float magSq = dot(vel, vel);
            if (magSq > maxMagSq)
            {
                maxMagSq = magSq;
                maxVel = vel;
            }
        }
    }
    
    FragColor = maxVel;
}

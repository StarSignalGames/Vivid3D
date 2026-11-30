#version 330 core
out vec2 FragColor;

in vec2 vTexCoord;

uniform sampler2D uVelocityMap;
uniform vec2 uSourceSize; // e.g. 1920, 1080

void main()
{
    // Each pixel in this buffer represents a 16x16 tile in the source
    ivec2 tileCoords = ivec2(gl_FragCoord.xy) * 16;
    
    vec2 maxVel = vec2(0.0);
    float maxMagSq = -1.0;
    
    for (int y = 0; y < 16; y++)
    {
        for (int x = 0; x < 16; x++)
        {
            vec2 vel = texelFetch(uVelocityMap, tileCoords + ivec2(x, y), 0).rg;
            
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

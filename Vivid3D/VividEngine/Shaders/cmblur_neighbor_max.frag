#version 330 core
out vec2 FragColor;

in vec2 vTexCoord;

uniform sampler2D uTileMaxMap;
uniform vec2 uTexelSize; // Texel size of the TileMax target

void main()
{
    vec2 maxVel = vec2(0.0);
    float maxMagSq = -1.0;
    
    ivec2 centerCoord = ivec2(gl_FragCoord.xy);
    
    // 5x5 search in the downsampled tile buffer
    for (int y = -2; y <= 2; y++)
    {
        for (int x = -2; x <= 2; x++)
        {
            ivec2 sampleCoord = centerCoord + ivec2(x, y);
            vec2 vel = texelFetch(uTileMaxMap, sampleCoord, 0).rg;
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

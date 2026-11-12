#version 330 core
layout(location = 0) out vec2 TileMax;

in vec2 vTexCoord;
uniform sampler2D uVelocityMap;
uniform ivec2 uSourceSize;

void main()
{
    // A 16x16 tile search for the maximum velocity
    vec2 maxVel = vec2(0.0);
    float maxMagSq = -1.0;

    ivec2 tileStart = ivec2(vTexCoord * uSourceSize);
    
    for (int y = 0; y < 16; y++)
    {
        for (int x = 0; x < 16; x++)
        {
            vec2 vel = texelFetch(uVelocityMap, tileStart + ivec2(x, y), 0).rg;
            float magSq = dot(vel, vel);
            if (magSq > maxMagSq)
            {
                maxMagSq = magSq;
                maxVel = vel;
            }
        }
    }

    TileMax = maxVel;
}

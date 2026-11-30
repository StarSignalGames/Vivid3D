#version 330 core
layout(location = 0) out vec2 NeighborMax;

in vec2 vTexCoord;
uniform sampler2D uTileMaxMap;

void main()
{
    vec2 maxVel = vec2(0.0);
    float maxMagSq = -1.0;

    ivec2 centerCoord = ivec2(gl_FragCoord.xy);
    ivec2 texSize = textureSize(uTileMaxMap, 0);

    for (int y = -1; y <= 1; y++)
    {
        for (int x = -1; x <= 1; x++)
        {
            ivec2 coord = centerCoord + ivec2(x, y);
            if (coord.x < 0 || coord.y < 0 || coord.x >= texSize.x || coord.y >= texSize.y) continue;

            vec2 vel = texelFetch(uTileMaxMap, coord, 0).rg;
            float magSq = dot(vel, vel);
            if (magSq > maxMagSq)
            {
                maxMagSq = magSq;
                maxVel = vel;
            }
        }
    }

    NeighborMax = maxVel;
}

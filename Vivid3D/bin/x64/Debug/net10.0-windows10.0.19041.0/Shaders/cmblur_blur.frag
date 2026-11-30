#version 330 core
out vec2 FragColor;

in vec2 vTexCoord;

uniform sampler2D uSourceMap;
uniform vec2 uDirection; // (1, 0) or (0, 1)
uniform vec2 uTexelSize;

void main()
{
    vec2 maxVel = texture(uSourceMap, vTexCoord).rg;
    float maxMagSq = dot(maxVel, maxVel);
    
    // 5-tap separable blur (weighted towards max)
    const float offset[3] = float[](0.0, 1.3846153846, 3.2307692308);
    const float weight[3] = float[](0.2270270270, 0.3162162162, 0.0702702703);
    
    vec2 result = maxVel * weight[0];
    
    for (int i = 1; i < 3; i++)
    {
        vec2 uvOffset = uDirection * offset[i] * uTexelSize;
        vec2 v1 = texture(uSourceMap, vTexCoord + uvOffset).rg;
        vec2 v2 = texture(uSourceMap, vTexCoord - uvOffset).rg;
        
        result += (v1 + v2) * weight[i];
    }
    
    FragColor = result;
}

#version 330 core
in vec2 TexCoord;
in vec4 Color;
out vec4 FragColor;

uniform sampler2D texture0;
uniform vec2 size;
uniform float radius;
uniform float thickness; // 0 for solid fill
uniform vec4 borderColor;
uniform float blurRadius;
uniform float glassBrightness; // New multiplier for blurred content

float roundedRectSDF(vec2 p, vec2 b, float r)
{
    vec2 q = abs(p) - b + r;
    return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
}

void main()
{
    // Center of the quad is (0.5, 0.5) in TexCoord space
    vec2 p = (TexCoord - 0.5) * size;
    vec2 b = size * 0.5;
    
    // We want the rectangle to be slightly smaller than the quad to allow for anti-aliasing at the edges
    float d = roundedRectSDF(p, b - 1.0, radius);
    
    float smoothing = 1.0; 
    float fillAlpha = smoothstep(smoothing, -smoothing, d);
    
    vec4 texColor = vec4(0.0);
    if (blurRadius > 0.01)
    {
        float totalWeight = 0.0;
        int iRadius = int(blurRadius);
        int step = (iRadius > 5) ? 2 : 1;
        vec2 texelSize = 1.0 / size;

        for (int x = -iRadius; x <= iRadius; x += step)
        {
            for (int y = -iRadius; y <= iRadius; y += step)
            {
                vec2 offset = vec2(float(x), float(y)) * texelSize;
                float dist = length(vec2(x, y));
                float weight = 1.0 - (dist / float(iRadius + 1));
                if (weight > 0.0)
                {
                    texColor += texture(texture0, TexCoord + offset) * weight;
                    totalWeight += weight;
                }
            }
        }
        if (totalWeight > 0.0) texColor /= totalWeight;
        texColor.rgb *= glassBrightness;
    }
    else
    {
        texColor = texture(texture0, TexCoord);
        if (blurRadius > 0.01) texColor.rgb *= glassBrightness; // Also boost if blur radius is set but loop skipped (shoudn't happen with 0.01 check)
    }

    vec4 baseColor = Color * texColor;
    
    if (thickness > 0.0)
    {
        // Border: d is distance to edge. 
        float borderDist = abs(d + thickness * 0.5) - thickness * 0.5;
        float borderAlpha = smoothstep(smoothing, -smoothing, borderDist);
        
        // Inner fill (if any)
        float innerFillAlpha = smoothstep(smoothing, -smoothing, d + thickness);
        
        vec4 resColor = mix(vec4(borderColor.rgb, 0.0), borderColor, borderAlpha);
        resColor = mix(resColor, baseColor, innerFillAlpha * baseColor.a);
        
        FragColor = resColor;
    }
    else
    {
        FragColor = vec4(baseColor.rgb, baseColor.a * fillAlpha);
    }
    
    if (FragColor.a < 0.001) discard;
}

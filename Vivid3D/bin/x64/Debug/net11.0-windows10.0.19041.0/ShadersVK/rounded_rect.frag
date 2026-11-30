#version 450
layout (location = 0) in vec2 TexCoord;
layout (location = 1) in vec4 Color;

layout (location = 0) out vec4 FragColor;

layout (binding = 0) uniform sampler2D texture0;

layout(push_constant) uniform PushConstants {
    layout(offset = 64) vec2 size;
    float radius;
    float thickness; // 0 for solid fill
    vec4 borderColor;
    float blurRadius;
    float glassBrightness; // New multiplier for blurred content
} push;

float roundedRectSDF(vec2 p, vec2 b, float r)
{
    vec2 q = abs(p) - b + r;
    return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
}

void main()
{
    // Center of the quad is (0.5, 0.5) in TexCoord space
    vec2 p = (TexCoord - 0.5) * push.size;
    vec2 b = push.size * 0.5;
    
    // We want the rectangle to be slightly smaller than the quad to allow for anti-aliasing at the edges
    float d = roundedRectSDF(p, b - 1.0, push.radius);
    
    float smoothing = 1.0; 
    float fillAlpha = smoothstep(smoothing, -smoothing, d);
    
    vec4 texColor = vec4(0.0);
    if (push.blurRadius > 0.01)
    {
        float totalWeight = 0.0;
        int iRadius = int(push.blurRadius);
        int step = (iRadius > 5) ? 2 : 1;
        vec2 texelSize = 1.0 / push.size;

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
        texColor.rgb *= push.glassBrightness;
    }
    else
    {
        texColor = texture(texture0, TexCoord);
        if (push.blurRadius > 0.01) texColor.rgb *= push.glassBrightness; // Also boost if blur radius is set but loop skipped (shoudn't happen with 0.01 check)
    }

    vec4 baseColor = Color * texColor;
    
    if (push.thickness > 0.0)
    {
        // Border: d is distance to edge. 
        float borderDist = abs(d + push.thickness * 0.5) - push.thickness * 0.5;
        float borderAlpha = smoothstep(smoothing, -smoothing, borderDist);
        
        // Inner fill (if any)
        float innerFillAlpha = smoothstep(smoothing, -smoothing, d + push.thickness);
        
        vec4 resColor = mix(vec4(push.borderColor.rgb, 0.0), push.borderColor, borderAlpha);
        resColor = mix(resColor, baseColor, innerFillAlpha * baseColor.a);
        
        FragColor = resColor;
    }
    else
    {
        FragColor = vec4(baseColor.rgb, baseColor.a * fillAlpha);
    }
    
    if (FragColor.a < 0.001) discard;
}

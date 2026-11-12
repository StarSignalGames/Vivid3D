#version 330 core
out vec4 FragColor;
in vec2 TexCoord;

uniform sampler2D texture0; // Scene
uniform sampler2D uLUT;     // 16x16x16 or 32x32x32 LUT
uniform float uStrength;

void main() {
    vec4 rawColor = texture(texture0, TexCoord);
    
    // Simplified LUT mapping (assuming 2D strip LUT 256x16 for 16x16x16)
    // For now, let's just do a simple color curve fallback or basic tint
    // until we have a proper LUT texture loader.
    
    // Basic LUT logic:
    float size = 16.0;
    vec3 color = clamp(rawColor.rgb, 0.0, 1.0);
    
    float blueCell = color.b * (size - 1.0);
    
    vec2 quad1;
    quad1.y = floor(floor(blueCell) / 4.0);
    quad1.x = floor(blueCell) - (quad1.y * 4.0);
    
    vec2 quad2;
    quad2.y = floor(ceil(blueCell) / 4.0);
    quad2.x = ceil(blueCell) - (quad2.y * 4.0);
    
    vec2 texPos1;
    texPos1.x = (quad1.x * 0.25) + 0.5/64.0 + ((0.25 - 1.0/64.0) * color.r);
    texPos1.y = (quad1.y * 0.25) + 0.5/64.0 + ((0.25 - 1.0/64.0) * color.g);
    
    vec2 texPos2;
    texPos2.x = (quad2.x * 0.25) + 0.5/64.0 + ((0.25 - 1.0/64.0) * color.r);
    texPos2.y = (quad2.y * 0.25) + 0.5/64.0 + ((0.25 - 1.0/64.0) * color.g);
    
    vec3 newColor1 = texture(uLUT, texPos1).rgb;
    vec3 newColor2 = texture(uLUT, texPos2).rgb;
    
    vec3 finalColor = mix(newColor1, newColor2, fract(blueCell));
    
    FragColor = vec4(mix(rawColor.rgb, finalColor, uStrength), rawColor.a);
}

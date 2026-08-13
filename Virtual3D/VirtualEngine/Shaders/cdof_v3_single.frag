#version 330 core

in vec2 vTexCoord;
out vec4 FragColor;

uniform sampler2D texture0;      // Scene
uniform sampler2D uDepthMap;     // G-Buffer Depth
uniform float uNear;
uniform float uFar;
uniform float uFocusPoint;
uniform float uFocusRange;
uniform float uFocusThickness;
uniform float uBlurAmount;

// 32-tap Poisson Disk Constants
const vec2 POISSON_DISK[32] = vec2[](
    vec2(0.06407013, 0.05409927), vec2(0.7366577, -0.185807), vec2(-0.08611908, -0.5490196), vec2(0.1184154, 0.5881232),
    vec2(-0.7067749, -0.08232956), vec2(-0.4574165, -0.5034218), vec2(0.4079453, 0.1373466), vec2(-0.4684532, 0.4439163),
    vec2(0.1804199, -0.2535515), vec2(-0.1656517, 0.1493507), vec2(0.6064301, 0.4293953), vec2(0.8930462, 0.3541151),
    vec2(-0.3592094, -0.1329262), vec2(0.3348122, -0.7302485), vec2(0.531238, -0.5447192), vec2(-0.0240366, -0.8964348),
    vec2(-0.5401154, -0.8033325), vec2(-0.908006, -0.3475147), vec2(-0.8407421, 0.3601837), vec2(-0.1601614, 0.9009953),
    vec2(0.3433617, 0.9012555), vec2(0.7604439, 0.6133091), vec2(0.06948509, -0.1118115), vec2(0.9248238, -0.0401825),
    vec2(-0.1499534, -0.3162067), vec2(-0.584988, 0.07185447), vec2(0.4578503, 0.4682003), vec2(-0.009472656, 0.3614212),
    vec2(-0.2537231, -0.6698189), vec2(0.2530518, 0.3562622), vec2(-0.7246704, 0.6974487), vec2(-0.3323364, 0.7095947)
);

// Interleaved Gradient Noise for jittering
float IGN(vec2 pixel) {
    vec3 magic = vec3(0.06711056, 0.00583715, 52.9829189);
    return fract(magic.z * fract(dot(pixel, magic.xy)));
}

mat2 RotationMatrix(float angle) {
    float s = sin(angle);
    float c = cos(angle);
    return mat2(c, -s, s, c);
}

float GetLinearDepth(vec2 uv) {
    float depth = texture(uDepthMap, uv).r;
    float z = depth * 2.0 - 1.0; 
    float n = max(uNear, 0.1);
    float f = max(uFar, 100.0);
    return (2.0 * n * f) / (f + n - z * (f - n));
}

float GetCoC(float depth) {
    float dist = abs(depth - uFocusPoint);
    return smoothstep(uFocusThickness, uFocusThickness + uFocusRange, dist);
}

void main() {
    float centerDepth = GetLinearDepth(vTexCoord);
    float coc = GetCoC(centerDepth);
    
    if (coc < 0.005) {
        FragColor = texture(texture0, vTexCoord);
        return;
    }

    vec2 texelSize = 1.0 / textureSize(texture0, 0);
    float spread = coc * uBlurAmount;
    
    // Per-pixel jitter
    float noise = IGN(gl_FragCoord.xy);
    mat2 rot = RotationMatrix(noise * 6.283185);

    vec3 accumulation = vec3(0.0);
    float totalWeight = 0.0;
    
    for (int i = 0; i < 32; i++) {
        // Jitter the Poisson Disk rotation
        vec2 offset = (rot * POISSON_DISK[i]) * spread * texelSize;
        vec3 sampleColor = texture(texture0, vTexCoord + offset).rgb;
        
        // Basic depth weight to prevent bleeding (optional but helps)
        // For now, simple weighted accumulation
        accumulation += sampleColor;
        totalWeight += 1.0;
    }
    
    FragColor = vec4(accumulation / totalWeight, 1.0);
}

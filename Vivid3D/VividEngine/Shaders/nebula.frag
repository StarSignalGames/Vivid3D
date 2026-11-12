#version 330 core
in vec2 TexCoord;
in vec4 Color;

out vec4 FragColor;

uniform float uTime;
uniform vec2 uResolution;
uniform vec2 uMouse; // Normalized 0..1

// Simple hash for noise
float hash(vec2 p) {
    p = fract(p * vec2(123.34, 456.21));
    p += dot(p, p + 45.32);
    return fract(p.x * p.y);
}

// 2D Noise
float noise(vec2 p) {
    vec2 i = floor(p);
    vec2 f = fract(p);
    f = f * f * (3.0 - 2.0 * f);
    float a = hash(i);
    float b = hash(i + vec2(1.0, 0.0));
    float c = hash(i + vec2(0.0, 1.0));
    float d = hash(i + vec2(1.0, 1.0));
    return mix(mix(a, b, f.x), mix(c, d, f.x), f.y);
}

// Fractional Brownian Motion
float fbm(vec2 p) {
    float v = 0.0;
    float a = 0.5;
    vec2 shift = vec2(100.0);
    mat2 rot = mat2(cos(0.5), sin(0.5), -sin(0.5), cos(0.5));
    for (int i = 0; i < 5; ++i) {
        v += a * noise(p);
        p = rot * p * 2.0 + shift;
        a *= 0.5;
    }
    return v;
}

void main()
{
    vec2 uv = TexCoord;
    vec2 mouse = uMouse;
    
    // Calculate aspect ratio
    float aspect = uResolution.x / uResolution.y;
    uv.x *= aspect;
    mouse.x *= aspect;
    
    // Liquid ripple distortion
    float ripple = sin(uv.y * 10.0 + uTime * 0.5) * 0.02;
    uv.x += ripple;
    
    // Slow movement
    vec2 p = uv * 3.0;
    float t = uTime * 0.05;
    
    float n1 = fbm(p + t);
    float n2 = fbm(p - t * 0.5 + n1);
    
    // Create colors
    vec3 color1 = vec3(0.08, 0.0, 0.15); // Deep Purple
    vec3 color2 = vec3(0.0, 0.08, 0.25); // Deep Blue
    vec3 color3 = vec3(0.35, 0.0, 0.25); // Magenta highlight
    
    vec3 finalColor = mix(color1, color2, n1);
    finalColor = mix(finalColor, color3, n2 * n1);
    
    // Add some "glow" centers
    float glow = pow(n2, 3.0) * 0.5;
    finalColor += vec3(0.1, 0.3, 0.5) * glow;
    
    // Mouse Interaction: Subtle glow near mouse
    float mouseDist = length(uv - mouse);
    float mouseGlow = exp(-mouseDist * 4.0) * 0.15;
    finalColor += vec3(0.4, 0.6, 1.0) * mouseGlow;
    
    FragColor = vec4(finalColor, 1.0) * Color;
}

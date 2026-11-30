#version 330 core
in vec2 vTexCoord;
in vec4 vColor;
out vec4 FragColor;

uniform sampler2D texture0;
uniform float uRadius;

void main() {
    vec2 res = textureSize(texture0, 0);
    vec2 uv = vTexCoord;
    vec2 d = (1.0 / res) * uRadius;

    // 8-tap tent filter for smooth upsampling
    // Samples are taken at specific offsets to maximize spread
    vec3 color = texture(texture0, uv + vec2(-d.x * 2.0, 0.0)).rgb;
    color += texture(texture0, uv + vec2(-d.x, d.y)).rgb * 2.0;
    color += texture(texture0, uv + vec2(0.0, d.y * 2.0)).rgb;
    color += texture(texture0, uv + vec2(d.x, d.y)).rgb * 2.0;
    color += texture(texture0, uv + vec2(d.x * 2.0, 0.0)).rgb;
    color += texture(texture0, uv + vec2(d.x, -d.y)).rgb * 2.0;
    color += texture(texture0, uv + vec2(0.0, -d.y * 2.0)).rgb;
    color += texture(texture0, uv + vec2(-d.x, -d.y)).rgb * 2.0;
    
    FragColor = vec4(color / 12.0, 1.0);
}

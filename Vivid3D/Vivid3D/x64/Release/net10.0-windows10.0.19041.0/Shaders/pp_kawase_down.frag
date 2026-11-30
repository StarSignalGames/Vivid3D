#version 330 core
in vec2 vTexCoord;
in vec4 vColor;
out vec4 FragColor;

uniform sampler2D texture0;

void main() {
    vec2 res = textureSize(texture0, 0);
    vec2 uv = vTexCoord;
    vec2 d = (1.0 / res) * 1.0; // 1-texel offset for downsampling

    // 4-tap box filter for efficient downsampling
    vec3 color = texture(texture0, uv).rgb * 4.0;
    color += texture(texture0, uv - d).rgb;
    color += texture(texture0, uv + d).rgb;
    color += texture(texture0, uv + vec2(d.x, -d.y)).rgb;
    color += texture(texture0, uv + vec2(-d.x, d.y)).rgb;
    
    FragColor = vec4(color / 8.0, 1.0);
}

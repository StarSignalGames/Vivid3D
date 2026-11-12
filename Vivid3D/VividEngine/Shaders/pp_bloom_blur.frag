#version 330 core
in vec2 vTexCoord;
in vec4 vColor;
out vec4 FragColor;
uniform sampler2D texture0;
uniform bool horizontal;
uniform float weight[5] = float[] (0.227027, 0.1945946, 0.1216216, 0.054054, 0.016216);
uniform float uBlurRadius;
void main() {             
    vec2 tex_offset = 1.0 / textureSize(texture0, 0) * uBlurRadius; // gets size of single texel
    vec3 result = texture(texture0, vTexCoord).rgb * weight[0]; // current fragment's contribution
    if(horizontal)
    {
        for(int i = 1; i < 5; ++i)
        {
            result += texture(texture0, vTexCoord + vec2(tex_offset.x * i, 0.0)).rgb * weight[i];
            result += texture(texture0, vTexCoord - vec2(tex_offset.x * i, 0.0)).rgb * weight[i];
        }
    }
    else
    {
        for(int i = 1; i < 5; ++i)
        {
            result += texture(texture0, vTexCoord + vec2(0.0, tex_offset.y * i)).rgb * weight[i];
            result += texture(texture0, vTexCoord - vec2(0.0, tex_offset.y * i)).rgb * weight[i];
        }
    }
    FragColor = vec4(result, 1.0);
}

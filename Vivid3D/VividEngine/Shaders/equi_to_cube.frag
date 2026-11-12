#version 330 core
out vec4 FragColor;
in vec3 vPos;

uniform sampler2D uEquirectangularMap;

const float PI = 3.14159265359;

void main()
{
    vec3 v = normalize(vPos);
    
    // Sample equirectangular
    float phi = atan(v.z, v.x);
    float theta = acos(v.y);
    vec2 uv = vec2((phi + PI) / (2.0 * PI), theta / PI);
    
    vec3 color = texture(uEquirectangularMap, uv).rgb;
    FragColor = vec4(color, 1.0);
}

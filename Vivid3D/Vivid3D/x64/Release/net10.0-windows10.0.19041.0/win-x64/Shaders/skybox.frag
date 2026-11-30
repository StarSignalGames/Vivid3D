#version 330 core
layout(location = 0) out vec4 FragColor;
layout(location = 3) out vec2 gVelocity;

in vec3 vPos;

uniform sampler2D uEquirectangularMap;
uniform samplerCube uEnvironmentMap;
uniform bool uIsCubeMap;
uniform float uEnvironmentIntensity;

const float PI = 3.14159265359;

void main()
{
    vec3 color;
    if (uIsCubeMap) {
        color = texture(uEnvironmentMap, normalize(vPos)).rgb * uEnvironmentIntensity;
    } else {
        vec3 v = normalize(vPos);
        float phi = atan(v.z, v.x);
        float theta = acos(v.y);
        vec2 uv = vec2((phi + PI) / (2.0 * PI), theta / PI);
        color = texture(uEquirectangularMap, uv).rgb * uEnvironmentIntensity;
    }
    
    // Tone mapping for skybox
    vec3 x = color * 0.6;
    float a = 2.51;
    float b = 0.03;
    float c = 2.43;
    float d = 0.59;
    float e = 0.14;
    color = clamp((x*(a*x+b))/(x*(c*x+d)+e), 0.0, 1.0);
    
    color = pow(color, vec3(1.0/2.2));
    FragColor = vec4(color, 1.0);
    gVelocity = vec2(0.0);
}

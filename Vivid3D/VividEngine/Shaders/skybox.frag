#version 330 core
layout(location = 0) out vec4 gAlbedoRough;
layout(location = 1) out vec4 gNormalMetallic;
layout(location = 2) out vec4 gVelocityAO;

in vec3 vPos;

uniform samplerCube uEnvironmentMap;
uniform float uEnvironmentIntensity;

void main()
{
    vec3 color = texture(uEnvironmentMap, normalize(vPos)).rgb * uEnvironmentIntensity;
    
    // Tone mapping
    vec3 x = color * 0.6;
    float a = 2.51;
    float b = 0.03;
    float c = 2.43;
    float d = 0.59;
    float e = 0.14;
    color = clamp((x*(a*x+b))/(x*(c*x+d)+e), 0.0, 1.0);
    color = pow(color, vec3(1.0/2.2));

    gAlbedoRough = vec4(color, 1.0);
    gNormalMetallic = vec4(0.0, 0.0, 0.0, 0.0);
    gVelocityAO = vec4(0.0, 0.0, 1.0, 1.0);
}

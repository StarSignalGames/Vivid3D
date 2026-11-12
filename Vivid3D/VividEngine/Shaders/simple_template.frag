#version 330 core
layout(location = 0) out vec4 FragColor;
layout(location = 1) out vec3 gNormal;
layout(location = 2) out vec3 gProps;
layout(location = 3) out vec2 gVelocity;
layout(location = 4) out vec3 gAlbedo;

in vec3 vWorldPos;
in vec3 vNormal;
in vec2 vTexCoord;
in vec4 vColor;
in mat3 vTBN;
in vec3 vTangentCamPos;
in vec3 vTangentPos;
in vec3 vTangentLightPos;
in vec4 vCurrentPos;
in vec4 vPrevPos;

// Camera
uniform vec3 uCamPos;

// Basic Material Props
uniform vec4  uAlbedoColor;
uniform float uMetallic;
uniform float uRoughness;
uniform float uAO;
uniform vec3  uEmissiveColor;

uniform vec4  uClipPlane;
uniform bool  uIsAdditivePass;
// [USER_GRAPH_UNIFORMS]

// [USER_GRAPH_FUNCTIONS]

void main()
{
    // Manual fragment-side clipping check (Safeguard)
    if (dot(vec4(vWorldPos, 1.0), uClipPlane) < -0.001) discard;

    // Default values
    vec3 albedo     = uAlbedoColor.rgb * vColor.rgb;
    float alpha     = uAlbedoColor.a * vColor.a;
    vec3 emissive   = uEmissiveColor;
    float metallic  = uMetallic;
    float roughness = uRoughness;
    float ao        = uAO;

    // [USER_GRAPH_CODE]

    float dither = fract(52.9829189 * fract(dot(gl_FragCoord.xy, vec2(0.06711056, 0.00583715))));

    // Final color for simple_template is just albedo (Base pass only)
    if (uIsAdditivePass) {
        FragColor = vec4(0.0, 0.0, 0.0, 0.0);
    } else {
        FragColor = vec4(albedo, alpha);
    }

    if (alpha < 0.1) discard;
    
    // G-Buffer outputs so full pass still works with PP
    gNormal = normalize(vNormal);
    gProps = vec3(roughness, metallic, ao);
    
    vec2 vel = vec2(0.0);
    if (vCurrentPos.w > 0.0001 && vPrevPos.w > 0.0001) {
        vec2 a = (vCurrentPos.xy / vCurrentPos.w);
        vec2 b = (vPrevPos.xy / vPrevPos.w);
        vel = (a - b) * 0.5; 
    }
    if (length(vel) < 0.001 || any(isnan(vel)) || any(isinf(vel))) vel = vec2(0.0);
    gVelocity = vel; 
    gAlbedo = albedo;
}

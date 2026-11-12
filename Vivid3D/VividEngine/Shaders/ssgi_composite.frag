#version 330 core
in vec2 vTexCoord;
out vec4 FragColor;

uniform sampler2D texture0;       // Scene Color (Unit 0)
uniform sampler2D uIndirectLight; // Denoised SSGI IRRADIANCE (Unit 1)
uniform sampler2D uAlbedoMap;     // Clean Albedo (Unit 2)
uniform float uIntensity = 1.0;

void main() {
    vec3 sceneColor = texture(texture0, vTexCoord).rgb;
    vec3 irradiance = texture(uIndirectLight, vTexCoord).rgb;
    vec3 albedo = texture(uAlbedoMap, vTexCoord).rgb;
    
    // Safety check for NaN
    if (any(isnan(sceneColor)) || any(isinf(sceneColor))) sceneColor = vec3(0.0);
    if (any(isnan(irradiance)) || any(isinf(irradiance))) irradiance = vec3(0.0);

    // Apply irradiance to the albedo for a clean, vibrant bounce
    vec3 indirect = irradiance * albedo * uIntensity;

    // Alpha must be 1.0 to prevent transparency leaks in post-process
    FragColor = vec4(sceneColor + indirect, 1.0);
}

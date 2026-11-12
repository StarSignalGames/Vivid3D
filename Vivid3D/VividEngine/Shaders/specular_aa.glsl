// Specular anti-aliasing: raise roughness from screen-space normal variance so thin
// highlights don't sparkle when the normal map (or geometric curvature) is undersampled.
// Call after the final shading normal is known, before writing the G-buffer.

#ifndef SPECULAR_AA_GLSL
#define SPECULAR_AA_GLSL

float SpecularAARoughness(vec3 N, float roughness)
{
    vec3 dNdx = dFdx(N);
    vec3 dNdy = dFdy(N);
    // Footprint variance of the unit normal across the pixel.
    float variance = 0.25 * (dot(dNdx, dNdx) + dot(dNdy, dNdy));
    // Soft clamp so extreme silhouettes don't turn everything into chalk.
    variance = min(variance * 2.0, 0.20);
    float aaRough = sqrt(max(roughness * roughness + variance, 1e-6));
    return clamp(aaRough, 0.04, 1.0);
}

#endif

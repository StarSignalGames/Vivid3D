// Per-light volumetric scatter source (no shadow). Include after LightBuffer is declared.
//
// Froxel shafts (Frostbite / Hillaire hybrid):
//   inject stores unshadowed scatter; temporal EMA + blur smooth the cone;
//   deferred composites with a pixel-XY inject×soft-shadow raymarch so umbras
//   are not quantized to the froxel grid (Unity VolumetricLighting / Nyquist note).

// Peak ≈1 when looking away from sun; rises with HG when looking into the beam.
const float VOLUMETRIC_DIRECTIONAL_SCALE = 0.45;
const float VOLUMETRIC_PHASE_G = 0.72;

// Unnormalized HG (g=0 → 1). Forward lobe when photon travel aligns with sample→camera.
float henyeyGreenstein(float cosTheta, float g)
{
    float g2 = g * g;
    float denom = max(1.0 + g2 - 2.0 * g * cosTheta, 1e-4);
    return (1.0 - g2) / (denom * sqrt(denom));
}

vec3 evalVolumetricScatter(vec3 worldPos, vec3 camPos, int lightCount, float volFar, int onlyLightIndex) {
    vec3 scatterSource = vec3(0.0);
    int iStart = onlyLightIndex >= 0 ? onlyLightIndex : 0;
    int iEnd = onlyLightIndex >= 0 ? onlyLightIndex + 1 : lightCount;
    vec3 toCam = camPos - worldPos;
    float toCamLen2 = dot(toCam, toCam);
    vec3 viewToCam = toCamLen2 > 1e-8 ? toCam * inversesqrt(toCamLen2) : vec3(0.0, 1.0, 0.0);

    for (int i = iStart; i < iEnd; i++) {
        RTLight light = lights[i];
        if (light.IsVolumetric == 0) continue;

        if (light.Type == 2) {
            vec3 lightVec = light.Position - worldPos;
            float dist = length(lightVec);
            if (dist >= light.Range) continue;

            vec3 L_world = lightVec / dist;
            float coneAtten = spotConeAttenuation(L_world, light.Direction, light.InnerAngle, light.OuterAngle);
            if (coneAtten <= 0.0) continue;

            float distAtten = spotDistanceAttenuation(dist, light.Range);
            if (distAtten <= 0.0) continue;

            // Spot beam: photon travel ≈ -L (from light toward sample continues toward cam when looking into beam)
            float phase = henyeyGreenstein(clamp(dot(-L_world, viewToCam), -1.0, 1.0), VOLUMETRIC_PHASE_G);
            scatterSource += light.Color * light.Intensity * distAtten * coneAtten
                * VOLUMETRIC_SCATTERING * phase;

        } else if (light.Type == 1) {
            // Directional sun shafts are epipolar (CSM × cookie) — skip froxel inject.
            continue;

        } else if (light.Type == 0) {
            vec3 lightVec = light.Position - worldPos;
            float dist = length(lightVec);
            if (dist >= volFar) continue;

            float attenuation = volumetricDistanceAttenuation(dist, volFar);
            if (attenuation <= 0.0) continue;

            vec3 L_world = lightVec / dist;
            float phase = henyeyGreenstein(clamp(dot(-L_world, viewToCam), -1.0, 1.0), VOLUMETRIC_PHASE_G * 0.5);
            scatterSource += light.Color * light.Intensity * attenuation * VOLUMETRIC_SCATTERING * phase;
        }
    }
    return scatterSource;
}

float volumetricScatterLuma(vec3 s) {
    return dot(s, vec3(0.2126, 0.7152, 0.0722));
}

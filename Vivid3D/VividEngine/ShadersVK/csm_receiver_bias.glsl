// Shared directional sun/CSM receiver bias.
// Scene-wide sun masks can produce large worldTexel values; uncapped normal offset
// then Peter-Pans light through thin walls and floor/wall seams. Cap in world units
// and prefer a light-direction push over a large normal push.

#ifndef CSM_RECEIVER_BIAS_GLSL
#define CSM_RECEIVER_BIAS_GLSL

// biasScale: 1.0 = default (ShadowBias 0.005). params.z packs the light's ShadowBias.
float CsmBiasScaleFromParams(float packedShadowBias)
{
    float user = packedShadowBias > 1e-6 ? packedShadowBias : 0.005;
    return clamp(user / 0.005, 0.15, 6.0);
}

void CsmComputeReceiverBias(
    vec3 N,
    vec3 L_towardLight,
    float worldTexel,
    float invDepthRange,
    float packedShadowBias,
    out vec3 sampleOffset,
    out float depthBiasNdc)
{
    float cosTheta = clamp(dot(N, L_towardLight), 0.0, 1.0);
    float sinTheta = sqrt(max(1.0 - cosTheta * cosTheta, 0.0));
    float tanTheta = min(sinTheta / max(cosTheta, 1e-3), 4.0);
    float scale = CsmBiasScaleFromParams(packedShadowBias);
    float texel = max(worldTexel, 1e-4);

    // Hard caps keep interior walls sealed even when the sun map covers hundreds of meters.
    const float maxNormalWorld = 0.010; // 1 cm
    const float maxLightWorld = 0.015;  // 1.5 cm
    const float maxDepthWorld = 0.012;  // 1.2 cm

    float normalWorld = min(texel * (0.30 + 0.25 * tanTheta) * scale, maxNormalWorld);
    float lightWorld = min(texel * (0.20 + 0.15 * tanTheta) * scale, maxLightWorld);
    sampleOffset = N * normalWorld + L_towardLight * lightWorld;

    float depthWorld = min(texel * (0.25 + 0.20 * tanTheta) * scale, maxDepthWorld);
    depthBiasNdc = max(depthWorld * max(invDepthRange, 1e-7), 1e-6);
}

#endif

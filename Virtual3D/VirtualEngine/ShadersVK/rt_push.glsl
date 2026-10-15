// Shared RT push constants. Must match Virtual3D.Draw.RTConstants (exactly 256 bytes).
// Do NOT put #version here — this file is #include'd.

layout(push_constant) uniform RTConstants {
    mat4 invView;
    mat4 invProj;
    vec4 camPos;
    int lightCount;
    // Packed flags (former padLights — block must stay ≤256 bytes):
    // bit0 = cubemap sky reflections, bit1 = RT anti-aliasing, bit2 = distance RT AA.
    int enableSkyboxReflections;
    uint64_t lightBufferAddress;
    uint64_t materialBufferAddress;
    uint64_t geometryBufferAddress;
    uint64_t boneBufferAddress;
    float roughnessScale;
    float roughnessBias;
    float metallicScale;
    float metallicBias;
    float reflectionSoftness;
    float envIntensity;
    float maxRayDistance;
    float shadowRayBias;
    int bounceCount;
    int enableReflections;
    int enableShadows; // bit0 = shadow rays, bit1 = other lights still add light
    int enableTemporal;
    float reflectionMetallicMin;
    float indirectScale;
    int enableDielectricReflections;
    int frameIndex;
    int enableBillboardReflections;
    int geometryCount;
} push;

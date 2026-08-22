// Shared RT push constants. Must match Virtual3D.Draw.RTConstants (256-byte range, used prefix).
// Do NOT put #version here — this file is #include'd.

layout(push_constant) uniform RTConstants {
    mat4 invView;
    mat4 invProj;
    vec4 camPos;
    int lightCount;
    int padLights; // matches C# _pad; uint64_t is 8-byte aligned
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
    int enableShadows;
    int enableTemporal;
    float reflectionMetallicMin;
    float indirectScale;
    int enableDielectricReflections;
    int frameIndex;
    int enableBillboardReflections;
    int _padBillboard;
} push;

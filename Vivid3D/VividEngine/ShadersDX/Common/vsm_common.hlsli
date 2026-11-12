// Ported from ShadersVK/vsm_common.glsl
// Virtual shadow map shared constants + structs. No resource bindings here (matches
// the GLSL source, which is pure struct/#define declarations with no `layout(binding=)`).

#ifndef VE_VSM_COMMON_HLSLI
#define VE_VSM_COMMON_HLSLI

#define VSM_LIGHT_POINT       0u
#define VSM_LIGHT_DIRECTIONAL 1u
#define VSM_LIGHT_SPOT        2u
#define VSM_FLAG_VALID   (1u << 24)
#define VSM_FLAG_DIRTY   (1u << 25)
#define VSM_FLAG_STATIC  (1u << 26)
#define VSM_FLAG_REQUEST (1u << 27)

// Texels of neighbor-geometry bleed rasterized into each virtual tile (reduces page seams).
#define VSM_TILE_GUARD_TEXELS 4.0

struct VsmGlobals
{
    uint physicalAtlasRes;
    uint physicalTilesXY;
    uint tileSize;
    uint maxLights;
    uint pageTableCapacity;
    uint demandBitsCapacity;
    uint frameIndex;
    uint pad0;
};

struct VsmPageEntry
{
    uint packed;
    uint lastFrame;
    uint meta;
    uint pad;
};

struct VsmLightDesc
{
    float4x4 shadowView;       // 0
    float4x4 shadowProj;       // 64
    float4   clipPlanes;       // 128
    uint2    virtualOrigin;    // 144
    uint     lightType;        // 152
    uint     pageTableBase;    // 156
    uint     pageCount;        // 160
    uint     virtualTilesXY;   // 164
    uint     pagesPerFace;     // 168
    float    depthBias;        // 172
    float    slopeBias;        // 176
    // HLSL would pack float3 at 180 (tight), but CPU/GLSL std430 align vec3 to 16 → 192.
    // Explicit pads keep StructuredBuffer offsets matching VsmLightDesc (C#, Size=224).
    float    _padLightPos0;    // 180
    float    _padLightPos1;    // 184
    float    _padLightPos2;    // 188
    float3   lightPos;         // 192
    float    range;            // 204
    uint     pointFaceBase;    // 208
    float    sourceRadius;     // 212
    // Array stride = 224 (roundUp(216, 16)).
    uint     _stridePad0;      // 216
    uint     _stridePad1;      // 220
};

struct VsmPointFace
{
    float4x4 view;
    float4x4 proj;
};

#endif // VE_VSM_COMMON_HLSLI

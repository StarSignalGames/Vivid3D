#ifndef VSM_COMMON_GLSL
#define VSM_COMMON_GLSL

#define VSM_LIGHT_POINT        0u
#define VSM_LIGHT_DIRECTIONAL  1u
#define VSM_LIGHT_SPOT         2u
#define VSM_FLAG_VALID   (1u << 24)
#define VSM_FLAG_DIRTY   (1u << 25)
#define VSM_FLAG_STATIC  (1u << 26)
#define VSM_FLAG_REQUEST (1u << 27)

// Texels of neighbor-geometry bleed rasterized into each virtual tile (reduces page seams).
#define VSM_TILE_GUARD_TEXELS 4.0

struct VsmGlobals {
    uint physicalAtlasRes;
    uint physicalTilesXY;
    uint tileSize;
    uint maxLights;
    uint pageTableCapacity;
    uint demandBitsCapacity;
    uint frameIndex;
    uint pad0;
};

struct VsmPageEntry {
    uint packed;
    uint lastFrame;
    uint meta;
    uint pad;
};

struct VsmLightDesc {
    mat4  shadowView;
    mat4  shadowProj;
    vec4  clipPlanes;
    uvec2 virtualOrigin;
    uint  lightType;
    uint  pageTableBase;
    uint  pageCount;
    uint  virtualTilesXY;
    uint  pagesPerFace;
    float depthBias;
    float slopeBias;
    vec3  lightPos;
    float range;
    uint  pointFaceBase;
    float sourceRadius;
    // std430 array stride pads each element to 224 bytes (roundUp(216, 16)).
    uint  _stridePad0;
    uint  _stridePad1;
};

struct VsmPointFace {
    mat4 view;
    mat4 proj;
};

#endif

// Cull extras (binding 8). std430 — includes prev-frame Hi-Z inputs.
struct BvhCullParams {
    mat4  prevViewProj;
    vec2  screenSize;
    float maxMip;
    float occlBias;
    float focalPx;
    float screenH;
    uint  flags;     // bit0 = subpixel, bit1 = HZB occlusion enable
    uint  bypassHzb; // 1 = skip Hi-Z (camera move / cold start)
};

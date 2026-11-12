#pragma once

#ifdef LFCACCELERATOR_EXPORTS
#define LFC_API extern "C" __declspec(dllexport)
#else
#define LFC_API extern "C" __declspec(dllimport)
#endif

#include <stdint.h>

LFC_API int __cdecl FSR_Init(
    void* vkInstance,
    void* vkDevice, 
    void* vkPhysicalDevice, 
    void* vkGetDeviceProcAddr, 
    int renderWidth,
    int renderHeight,
    int displayWidth,
    int displayHeight);

LFC_API void FSR_Destroy();

/// <summary>
/// AMD thin-feature / bright-edge temporal stability knobs (call after FSR_Init).
/// Reduces distant shimmer on high-contrast subpixel geometry (cables, poles).
/// </summary>
LFC_API void FSR_ConfigureThinFeatureStability();

LFC_API int FSR_Upscale(
    void* vkCommandBuffer,
    void* inputResource,
    void* velocityResource,
    void* depthResource,
    void* outputResource,
    void* reactiveResource, // unused — pass null (no reactive/transparency mask)
    int width,
    int height,
    float jitterX,
    float jitterY,
    float reset,
    float exposure,
    float deltaMS,
    float camNear,
    float camFar,
    float camFov);

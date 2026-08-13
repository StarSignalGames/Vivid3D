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
    int width, 
    int height);

LFC_API void FSR_Destroy();

LFC_API int FSR_Upscale(
    void* vkCommandBuffer,
    void* inputResource,
    void* velocityResource,
    void* depthResource,
    void* outputResource,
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

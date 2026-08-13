#include "pch.h"
#include "FSR3Bridge.h"

#ifdef FFX_API_ENTRY
#undef FFX_API_ENTRY
#endif
#define FFX_API_ENTRY __declspec(dllimport)

#include <ffx_api/ffx_api.h>
#include <ffx_api/ffx_upscale.h>
#include <ffx_api/vk/ffx_api_vk.h>
#include <vulkan/vulkan.h>
#include <windows.h>
#include <stdio.h>
#include <stdarg.h>

static ffxContext g_FsrContext = nullptr;
static uint32_t g_InitWidth = 0;
static uint32_t g_InitHeight = 0;

void LogNative(const char* fmt, ...) {
    char buffer[2048];
    va_list args;
    va_start(args, fmt);
    vsprintf_s(buffer, fmt, args);
    va_end(args);
    char finalBuf[2100];
    sprintf_s(finalBuf, "[LFCBridge] %s\n", buffer);
    OutputDebugStringA(finalBuf);
    printf("%s", finalBuf);
}

void FfxMsgCallback(uint32_t type, const wchar_t* msg) {
    char buffer[2048];
    sprintf_s(buffer, "%ls", msg);
    LogNative("SDK [%u]: %s", type, buffer);
}

FfxApiResource CreateFsrResource(void* vkResource, uint32_t width, uint32_t height, uint32_t format, uint32_t state, FfxApiResourceUsage usage) {
    FfxApiResource res = {};
    res.resource = vkResource;
    res.state = (FfxApiResourceState)state;
    res.description.type = FFX_API_RESOURCE_TYPE_TEXTURE2D;
    res.description.width = width;
    res.description.height = height;
    res.description.depth = 1;
    res.description.mipCount = 1;
    res.description.format = (FfxApiSurfaceFormat)format;
    res.description.flags = FFX_API_RESOURCE_FLAGS_NONE;
    res.description.usage = usage;
    return res;
}

LFC_API int FSR_Init(void* vkInstance, void* vkDevice, void* vkPhysicalDevice, void* vkGetDeviceProcAddr, int width, int height)
{
    LogNative("FSR_Init (Official ABI): %dx%d", width, height);
    g_InitWidth = width;
    g_InitHeight = height;

    HMODULE hVulkan = GetModuleHandleA("vulkan-1.dll");
    if (!hVulkan) hVulkan = LoadLibraryA("vulkan-1.dll");
    PFN_vkGetDeviceProcAddr nativeGDPA = (PFN_vkGetDeviceProcAddr)GetProcAddress(hVulkan, "vkGetDeviceProcAddr");

    ffxConfigureDescGlobalDebug1 debugConfig;
    memset(&debugConfig, 0, sizeof(debugConfig));
    //debugConfig.header.type = FFX_API_CONFIGURE_DESC_TYPE FFX_API_CONFIGURE_DESC_TYPE_GLOBALDEBUG1;
    debugConfig.fpMessage = FfxMsgCallback;
    debugConfig.debugLevel = FFX_API_CONFIGURE_GLOBALDEBUG_LEVEL_SILENCE;// FFX_API_CONFIGURE_GLOBALDEBUG_LEVEL_VERBOSE;
    ffxConfigure(nullptr, &debugConfig.header);


    LogNative("  Enum R8G8B8A8_UNORM: %d", FFX_API_SURFACE_FORMAT_R8G8B8A8_UNORM);
    LogNative("  Enum R16G16B16A16_FLOAT: %d", FFX_API_SURFACE_FORMAT_R16G16B16A16_FLOAT);
    LogNative("  Enum R32_FLOAT: %d", FFX_API_SURFACE_FORMAT_R32_FLOAT);

    ffxCreateBackendVKDesc backendDesc;
    memset(&backendDesc, 0, sizeof(backendDesc));
    backendDesc.header.type = FFX_API_CREATE_CONTEXT_DESC_TYPE_BACKEND_VK;
    backendDesc.vkDevice = (VkDevice)vkDevice;
    backendDesc.vkPhysicalDevice = (VkPhysicalDevice)vkPhysicalDevice;
    backendDesc.vkDeviceProcAddr = nativeGDPA;

    ffxCreateContextDescUpscale upscaleDesc;
    memset(&upscaleDesc, 0, sizeof(upscaleDesc));
    upscaleDesc.header.type = FFX_API_CREATE_CONTEXT_DESC_TYPE_UPSCALE;
    upscaleDesc.header.pNext = &backendDesc.header;
    upscaleDesc.flags = 0; // SDR Mode (8-bit luma history)
    upscaleDesc.maxRenderSize = { (uint32_t)width, (uint32_t)height };
    upscaleDesc.maxUpscaleSize = { (uint32_t)width, (uint32_t)height };
    upscaleDesc.fpMessage = FfxMsgCallback;

    ffxReturnCode_t ret = ffxCreateContext(&g_FsrContext, &upscaleDesc.header, nullptr);
    LogNative("Result: 0x%X", ret);
    return (int)ret;
}

LFC_API int FSR_Upscale(void* vkCmdList, void* vkColor, void* vkVelocity, void* vkDepth, void* vkOutput, 
                        int width, int height, float jitterX, float jitterY, float reset, float exposure, float deltaTime,
                        float camNear, float camFar, float camFov)
{
    if (!g_FsrContext) return -1;

    ffxDispatchDescUpscale dispatchDesc = {};
    dispatchDesc.header.type = FFX_API_DISPATCH_DESC_TYPE_UPSCALE;
    dispatchDesc.commandList = vkCmdList;

 

    dispatchDesc.color = CreateFsrResource(vkColor, width, height, FFX_API_SURFACE_FORMAT_R16G16B16A16_FLOAT, FFX_API_RESOURCE_STATE_COMPUTE_READ, FFX_API_RESOURCE_USAGE_READ_ONLY);
    dispatchDesc.motionVectors = CreateFsrResource(vkVelocity, width, height, FFX_API_SURFACE_FORMAT_R16G16B16A16_FLOAT, FFX_API_RESOURCE_STATE_COMPUTE_READ, FFX_API_RESOURCE_USAGE_READ_ONLY);
    dispatchDesc.depth = CreateFsrResource(vkDepth, width, height, FFX_API_SURFACE_FORMAT_R32_FLOAT, FFX_API_RESOURCE_STATE_COMPUTE_READ, FFX_API_RESOURCE_USAGE_READ_ONLY);
    dispatchDesc.output = CreateFsrResource(vkOutput, g_InitWidth, g_InitHeight, FFX_API_SURFACE_FORMAT_R8G8B8A8_UNORM, FFX_API_RESOURCE_STATE_UNORDERED_ACCESS, FFX_API_RESOURCE_USAGE_UAV);

    dispatchDesc.jitterOffset = { jitterX, jitterY };
    dispatchDesc.motionVectorScale = { (float)width, (float)height };
    dispatchDesc.reset = (bool)reset;
    dispatchDesc.enableSharpening = false;
    dispatchDesc.sharpness = 0.5f;
    dispatchDesc.frameTimeDelta = deltaTime;
    dispatchDesc.preExposure = (exposure <= 0.0f) ? 1.0f : exposure; // Clamp to 1.0 if invalid
    dispatchDesc.renderSize = { (uint32_t)width, (uint32_t)height };
    dispatchDesc.upscaleSize = { (uint32_t)g_InitWidth, (uint32_t)g_InitHeight };
    
    dispatchDesc.cameraNear = camNear;
    dispatchDesc.cameraFar = camFar;
    dispatchDesc.cameraFovAngleVertical = camFov;

    ffxReturnCode_t ret = ffxDispatch(&g_FsrContext, &dispatchDesc.header);
    return (int)ret;
}

LFC_API void FSR_Destroy()
{
    if (g_FsrContext) {
        ffxDestroyContext(&g_FsrContext, nullptr);
        g_FsrContext = nullptr;
    }
}
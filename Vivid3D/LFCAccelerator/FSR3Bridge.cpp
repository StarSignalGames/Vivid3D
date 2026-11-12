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
static uint32_t g_MaxRenderWidth = 0;
static uint32_t g_MaxRenderHeight = 0;
static uint32_t g_DisplayWidth = 0;
static uint32_t g_DisplayHeight = 0;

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

LFC_API int FSR_Init(void* vkInstance, void* vkDevice, void* vkPhysicalDevice, void* vkGetDeviceProcAddr,
                     int renderWidth, int renderHeight, int displayWidth, int displayHeight)
{
    if (renderWidth <= 0) renderWidth = displayWidth;
    if (renderHeight <= 0) renderHeight = displayHeight;
    if (displayWidth <= 0 || displayHeight <= 0)
        return -2;

    // Context must cover the largest render size we will dispatch (scale can change).
    if (renderWidth > displayWidth) renderWidth = displayWidth;
    if (renderHeight > displayHeight) renderHeight = displayHeight;

    // Recreate safely if Init is called again after a resize / upscaler toggle.
    if (g_FsrContext) {
        LogNative("FSR_Init: destroying previous context");
        ffxDestroyContext(&g_FsrContext, nullptr);
        g_FsrContext = nullptr;
    }

    LogNative("FSR_Init: render %dx%d -> display %dx%d", renderWidth, renderHeight, displayWidth, displayHeight);
    g_MaxRenderWidth = (uint32_t)displayWidth;   // allow up to native render if scale goes to 1
    g_MaxRenderHeight = (uint32_t)displayHeight;
    g_DisplayWidth = (uint32_t)displayWidth;
    g_DisplayHeight = (uint32_t)displayHeight;

    HMODULE hVulkan = GetModuleHandleA("vulkan-1.dll");
    if (!hVulkan) hVulkan = LoadLibraryA("vulkan-1.dll");
    if (!hVulkan) {
        LogNative("FSR_Init: vulkan-1.dll not found");
        return -3;
    }
    PFN_vkGetDeviceProcAddr nativeGDPA = (PFN_vkGetDeviceProcAddr)GetProcAddress(hVulkan, "vkGetDeviceProcAddr");
    if (!nativeGDPA) {
        LogNative("FSR_Init: vkGetDeviceProcAddr missing");
        return -4;
    }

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
    // Post-tonemap SDR (MainSdr R8G8B8A8). HDR→UNORM without display Post-B looked black
    // and wedged AMD; full Post-B split lands later.
    upscaleDesc.flags = FFX_UPSCALE_ENABLE_NON_LINEAR_COLORSPACE;
    upscaleDesc.maxRenderSize = { g_MaxRenderWidth, g_MaxRenderHeight };
    upscaleDesc.maxUpscaleSize = { g_DisplayWidth, g_DisplayHeight };
    upscaleDesc.fpMessage = FfxMsgCallback;

    ffxReturnCode_t ret = ffxCreateContext(&g_FsrContext, &upscaleDesc.header, nullptr);
    LogNative("FSR_Init result: 0x%X (context=%p)", ret, g_FsrContext);
    if (ret == FFX_API_RETURN_OK && g_FsrContext)
        FSR_ConfigureThinFeatureStability();
    return (int)ret;
}

LFC_API void FSR_ConfigureThinFeatureStability()
{
    if (!g_FsrContext)
        return;

    // Mild bright-pixel stability (0 can over-lock history and punch holes on thin edges).
    float velocityFactor = 0.15f;
    ffxConfigureDescUpscaleKeyValue kv = {};
    kv.header.type = FFX_API_CONFIGURE_DESC_TYPE_UPSCALE_KEYVALUE;
    kv.key = FFX_API_CONFIGURE_UPSCALE_KEY_FVELOCITYFACTOR;
    kv.ptr = &velocityFactor;
    ffxReturnCode_t ret = ffxConfigure(&g_FsrContext, &kv.header);
    LogNative("FSR configure VelocityFactor=%.3f → 0x%X", velocityFactor, ret);

    // Default disocclusion accumulation after MV sign fix (−0.333 is AMD 3.1.4 default).
    float minDisoccl = -0.333f;
    kv.key = FFX_API_CONFIGURE_UPSCALE_KEY_FMINDISOCCLUSIONACCUMULATION;
    kv.ptr = &minDisoccl;
    ret = ffxConfigure(&g_FsrContext, &kv.header);
    LogNative("FSR configure MinDisocclusionAccumulation=%.3f → 0x%X", minDisoccl, ret);

    float accumAdd = 0.333f;
    kv.key = FFX_API_CONFIGURE_UPSCALE_KEY_FACCUMULATIONADDEDPERFRAME;
    kv.ptr = &accumAdd;
    ret = ffxConfigure(&g_FsrContext, &kv.header);
    LogNative("FSR configure AccumulationAddedPerFrame=%.3f → 0x%X", accumAdd, ret);
}

LFC_API int FSR_Upscale(void* vkCmdList, void* vkColor, void* vkVelocity, void* vkDepth, void* vkOutput,
                        void* vkReactive,
                        int width, int height, float jitterX, float jitterY, float reset, float exposure, float deltaTime,
                        float camNear, float camFar, float camFov)
{
    if (!g_FsrContext) return -1;

    ffxDispatchDescUpscale dispatchDesc = {};
    dispatchDesc.header.type = FFX_API_DISPATCH_DESC_TYPE_UPSCALE;
    dispatchDesc.commandList = vkCmdList;

    // Engine images stay in VK_IMAGE_LAYOUT_GENERAL. FFX maps COMPUTE_READ → SHADER_READ_ONLY
    // which mismatched our layouts and wedged the AMD queue on first dispatch. GENERIC_READ /
    // UNORDERED_ACCESS both map to GENERAL and match Virtual3D's residency.
    // Depth must be device/nonlinear Z (D32); FFX maps VK_FORMAT_D32_SFLOAT → R32_FLOAT.
    dispatchDesc.color = CreateFsrResource(vkColor, width, height, FFX_API_SURFACE_FORMAT_R8G8B8A8_UNORM, FFX_API_RESOURCE_STATE_GENERIC_READ, FFX_API_RESOURCE_USAGE_READ_ONLY);
    dispatchDesc.motionVectors = CreateFsrResource(vkVelocity, width, height, FFX_API_SURFACE_FORMAT_R16G16B16A16_FLOAT, FFX_API_RESOURCE_STATE_GENERIC_READ, FFX_API_RESOURCE_USAGE_READ_ONLY);
    dispatchDesc.depth = CreateFsrResource(vkDepth, width, height, FFX_API_SURFACE_FORMAT_R32_FLOAT, FFX_API_RESOURCE_STATE_GENERIC_READ, FFX_API_RESOURCE_USAGE_READ_ONLY);
    dispatchDesc.output = CreateFsrResource(vkOutput, g_DisplayWidth, g_DisplayHeight, FFX_API_SURFACE_FORMAT_R8G8B8A8_UNORM, FFX_API_RESOURCE_STATE_UNORDERED_ACCESS, FFX_API_RESOURCE_USAGE_UAV);
    if (vkReactive)
        dispatchDesc.reactive = CreateFsrResource(vkReactive, width, height, FFX_API_SURFACE_FORMAT_R8_UNORM, FFX_API_RESOURCE_STATE_GENERIC_READ, FFX_API_RESOURCE_USAGE_READ_ONLY);

    dispatchDesc.jitterOffset = { jitterX, jitterY };
    dispatchDesc.motionVectorScale = { (float)width, (float)height };
    dispatchDesc.reset = (bool)reset;
    dispatchDesc.enableSharpening = false;
    dispatchDesc.sharpness = 0.5f;
    dispatchDesc.frameTimeDelta = (deltaTime > 0.0f) ? deltaTime : 16.0f;
    dispatchDesc.preExposure = (exposure <= 0.0f) ? 1.0f : exposure;
    dispatchDesc.renderSize = { (uint32_t)width, (uint32_t)height };
    dispatchDesc.upscaleSize = { g_DisplayWidth, g_DisplayHeight };
    
    dispatchDesc.cameraNear = camNear;
    dispatchDesc.cameraFar = camFar;
    dispatchDesc.cameraFovAngleVertical = camFov;
    // Zero (default) made FFX shaders divide-by-zero and wedged the AMD graphics queue on
    // first dispatch in Release; Debug often survived. Engine units ≈ meters.
    dispatchDesc.viewSpaceToMetersFactor = 1.0f;
    dispatchDesc.flags = FFX_UPSCALE_FLAG_NON_LINEAR_COLOR_SRGB;

    ffxReturnCode_t ret = ffxDispatch(&g_FsrContext, &dispatchDesc.header);
    if (ret != FFX_API_RETURN_OK)
        LogNative("FSR_Upscale dispatch failed: 0x%X", ret);
    return (int)ret;
}

LFC_API void FSR_Destroy()
{
    if (g_FsrContext) {
        ffxDestroyContext(&g_FsrContext, nullptr);
        g_FsrContext = nullptr;
    }
}
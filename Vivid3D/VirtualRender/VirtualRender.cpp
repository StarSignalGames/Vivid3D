#include "VirtualRender.h"

static VrDeviceDesc g_device = {};
static int g_bound = 0;
static uint32_t g_passMask = 0;
static uint32_t g_frameCount = 0;

VR_API uint32_t __cdecl vr_abi_version()
{
    return VR_ABI_VERSION;
}

VR_API int __cdecl vr_bind_device(const VrDeviceDesc* desc)
{
    if (desc == nullptr || desc->Device == 0 || desc->Instance == 0)
        return 0;

    g_device = *desc;
    g_bound = 1;
    VrClearDescriptorCache();
    VrLoadDeviceProcs(desc->Device);
    return 1;
}

uint64_t VrBoundDevice()
{
    return g_bound ? g_device.Device : 0;
}

VR_API void __cdecl vr_unbind_device()
{
    g_device = {};
    g_bound = 0;
    VrClearDescriptorCache();
}

VR_API int __cdecl vr_is_bound()
{
    return g_bound;
}

VR_API uint32_t __cdecl vr_get_pass_mask()
{
    return g_passMask;
}

VR_API void __cdecl vr_set_pass_mask(uint32_t mask)
{
    g_passMask = mask;
}

VR_API uint32_t __cdecl vr_frame_tick()
{
    if (!g_bound)
        return 0;
    g_frameCount += 1u;
    return g_frameCount;
}

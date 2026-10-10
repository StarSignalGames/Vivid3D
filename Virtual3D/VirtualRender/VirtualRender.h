#pragma once

// VirtualRender.dll
//
// End state: this DLL owns the Vulkan device, queues, and raster recording.
// C# keeps the swapchain, scene graph, scripts, editor UI, Draw2D, ray tracing,
// and the existing SPIR-V compiler.
//
// This DLL stores handles borrowed from C#. Vis-buffer, resolve, shadow indirect,
// and deferred shading record here. C# keeps each path and uses it when the
// recorder returns 0.

#include <stdint.h>

#ifdef VIRTUALRENDER_EXPORTS
#define VR_API extern "C" __declspec(dllexport)
#else
#define VR_API extern "C" __declspec(dllimport)
#endif

#define VR_ABI_VERSION 1u

// Raw Vulkan handles. Silk.NET stores these as ulong. No swapchain.
struct VrDeviceDesc
{
    uint64_t Instance;
    uint64_t PhysicalDevice;
    uint64_t Device;
    uint64_t GraphicsQueue;
    uint64_t ComputeQueue;
    uint32_t GraphicsQueueFamily;
    uint32_t ComputeQueueFamily;
};

VR_API uint32_t __cdecl vr_abi_version();

VR_API int __cdecl vr_bind_device(const VrDeviceDesc* desc);
VR_API void __cdecl vr_unbind_device();
VR_API int __cdecl vr_is_bound();

// Bit 0 is the vis-buffer draw. 0 means that pass stays in C#.
#define VR_PASS_VIS_BUFFER 1u
#define VR_PASS_RESOLVE 2u
#define VR_PASS_SHADOW 4u
#define VR_PASS_DEFERRED 8u
#define VR_PASS_CLUSTER 16u
#define VR_PASS_WATER 32u
#define VR_PASS_HIZ 64u

VR_API uint32_t __cdecl vr_get_pass_mask();
VR_API void __cdecl vr_set_pass_mask(uint32_t mask);

// Called once per C# frame. No GPU work.
VR_API uint32_t __cdecl vr_frame_tick();

void VrLoadDeviceProcs(uint64_t device);

// Records vkCmdBeginRendering, the culled and no-cull indirect draws, and
// vkCmdEndRendering. GPU cull and the post-pass barriers stay in C#.
// Returns 1 when the pass was recorded.
struct VrVisSubPass
{
    uint64_t Pipeline;
    uint64_t InstanceBuffer;
    uint64_t IndirectBuffer;
    uint32_t DrawCount;
    uint32_t CullMode;
};

struct VrVisBufferPass
{
    uint64_t Cmd;
    uint64_t PipelineLayout;
    uint64_t ResolveSet;
    uint64_t TextureSet;
    uint64_t IndexBuffer;
    uint64_t ColorView;
    uint64_t DepthView;
    uint32_t Width;
    uint32_t Height;
    uint32_t PushSize;
    uint32_t DynamicDepthCull;
    float Push[52];
    VrVisSubPass Culled;
    VrVisSubPass NoCull;
    uint32_t DrawStride;
    uint32_t Pad;
};

VR_API int __cdecl vr_record_vis_buffer(const VrVisBufferPass* pass);

// Standard fullscreen resolve (3-vertex draw, 5 color targets). Custom-material
// resolve draws stay in C#.
struct VrResolvePass
{
    uint64_t Cmd;
    uint64_t Pipeline;
    uint64_t PipelineLayout;
    uint64_t ResolveSet;
    uint64_t TextureSet;
    uint64_t VisSet;
    uint64_t ColorViews[5];
    uint32_t Width;
    uint32_t Height;
    uint32_t DynamicDepthCull;
    uint32_t PushSize;
    float Push[8];
    float LinearDepthClear;
    uint32_t Pad;
};

VR_API int __cdecl vr_record_resolve(const VrResolvePass* pass);

// One indirect draw of the packed shadow-caster list. The render pass, viewport,
// and scissor are already open in C#.
struct VrShadowIndirectPass
{
    uint64_t Cmd;
    uint64_t Pipeline;
    uint64_t PipelineLayout;
    uint64_t DescriptorSet;
    uint64_t IndexBuffer;
    uint64_t IndirectBuffer;
    uint32_t DrawCount;
    uint32_t DrawStride;
    uint32_t PushSize;
    uint32_t IndirectOffset;
    float Push[40];
};

VR_API int __cdecl vr_record_shadow_indirect(const VrShadowIndirectPass* pass);

// Fullscreen clustered lighting. One color target, three descriptor sets, 3-vertex draw.
struct VrDeferredPass
{
    uint64_t Cmd;
    uint64_t Pipeline;
    uint64_t PipelineLayout;
    uint64_t Sets[3];
    uint64_t ColorView;
    uint32_t Width;
    uint32_t Height;
    uint32_t Clear;
    uint32_t PushSize;
    float Push[64];
};

VR_API int __cdecl vr_record_deferred(const VrDeferredPass* pass);

// Cluster generate + counter reset + light cull. Barriers stay inside this recorder.
struct VrClusterComputePass
{
    uint64_t Cmd;
    uint64_t GenPipeline;
    uint64_t CullPipeline;
    uint64_t GenLayout;
    uint64_t CullLayout;
    uint64_t DescriptorSet;
    uint64_t CounterBuffer;
    uint32_t GridX;
    uint32_t GridY;
    uint32_t GridZ;
    uint32_t PushSize;
    float Push[64];
};

VR_API int __cdecl vr_record_cluster_compute(const VrClusterComputePass* pass);

// Water surface mesh draws into the main HDR color + depth (load).
struct VrWaterDraw
{
    uint64_t VertexBuffer;
    uint64_t IndexBuffer;
    uint32_t IndexCount;
    uint32_t FirstIndex;
    uint32_t Pad0;
    uint32_t Pad1;
    float Push[64];
};

struct VrWaterPass
{
    uint64_t Cmd;
    uint64_t Pipeline;
    uint64_t PipelineLayout;
    uint64_t DescriptorSet;
    uint64_t ColorView;
    uint64_t LinearDepthView;
    uint64_t DepthView;
    uint32_t Width;
    uint32_t Height;
    uint32_t DynamicDepthCull;
    uint32_t DrawCount;
    const VrWaterDraw* Draws;
};

VR_API int __cdecl vr_record_water(const VrWaterPass* pass);

// Linear-depth Hi-Z mip chain. Per-mip descriptor sets are filled in C#.
struct VrHiZPass
{
    uint64_t Cmd;
    uint64_t Pipeline;
    uint64_t PipelineLayout;
    uint64_t DepthImage;
    uint32_t Width;
    uint32_t Height;
    uint32_t MipLevels;
    uint32_t Pad;
    uint64_t DescriptorSets[16];
};

VR_API int __cdecl vr_record_hiz(const VrHiZPass* pass);

// One vkUpdateDescriptorSets. Array elements are written one at a time.
// Image types use Images[ResourceIndex]; buffer types use Buffers[ResourceIndex].
struct VrDescImage
{
    uint64_t View;
    uint64_t Sampler;
    uint32_t Layout;
    uint32_t Pad;
};

struct VrDescBuffer
{
    uint64_t Buffer;
    uint64_t Offset;
    uint64_t Range;
};

struct VrDescWrite
{
    uint64_t Set;
    uint32_t Binding;
    uint32_t ArrayElement;
    uint32_t Type;
    uint32_t Count;
    uint32_t ResourceIndex;
    uint32_t Pad;
};

struct VrDescBatch
{
    uint32_t WriteCount;
    uint32_t ImageCount;
    uint32_t BufferCount;
    uint32_t Pad;
    const VrDescWrite* Writes;
    const VrDescImage* Images;
    const VrDescBuffer* Buffers;
};

VR_API int __cdecl vr_write_descriptors(const VrDescBatch* batch);

void VrClearDescriptorCache();
uint64_t VrBoundDevice();

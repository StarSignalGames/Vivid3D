// D3D TextureCube.Sample is left-handed relative to our Vulkan/GL face bake
// (equi/irradiance/prefilter GetCubeDirection). Remap world dirs for IBL lookups
// only — skybox keeps raw dirs (already matches VK).
#ifndef VE_CUBE_HLSLI
#define VE_CUBE_HLSLI

float3 CubeSampleDir(float3 dir)
{
    return float3(dir.x, dir.y, -dir.z);
}

#endif

// Ported from ShadersVK/volumetric_common.glsl
// Shared volumetric froxel helpers + the clustered-lighting RTLight struct.
// Included by deferred_light_clustered.frag.hlsl (mirrors the GLSL include order:
// volumetric_common.glsl -> vsm_shadow.glsl -> directional_csm.glsl).

#ifndef VE_VOLUMETRIC_COMMON_HLSLI
#define VE_VOLUMETRIC_COMMON_HLSLI

static const int2 FROXEL_GRID_MIN = int2(320, 180);
static const int2 FROXEL_GRID_MAX = int2(960, 540);

static const float VOLUMETRIC_ABSORPTION = 0.0045;
static const float VOLUMETRIC_SCATTERING = 0.017;
static const float VOLUMETRIC_EXTINCTION = VOLUMETRIC_ABSORPTION + VOLUMETRIC_SCATTERING;
static const float PI = 3.14159265359;

int2 froxelGridXY(float2 resolution)
{
    // Must match VulkanRTManager.ComputeFroxelDimensions (÷2).
    return clamp(int2((int2(resolution) + 1) / 2), FROXEL_GRID_MIN, FROXEL_GRID_MAX);
}

float3 froxelViewToWorld(float4x4 invProj, float4x4 invView, float2 froxelUV, float linearZ)
{
    float2 ndc = float2(froxelUV.x * 2.0 - 1.0, 1.0 - froxelUV.y * 2.0);
    float4 viewRay = mul(invProj, float4(ndc.x, ndc.y, 0.5, 1.0));
    float3 rayDirView = normalize(viewRay.xyz / viewRay.w);
    float3 vViewPos = rayDirView * (linearZ / abs(rayDirView.z));
    return mul(invView, float4(vViewPos, 1.0)).xyz;
}

float froxelLinearDepthToSliceZ(float linearDepth, float volNear, float volFar)
{
    return log(max(linearDepth, volNear) / volNear) / log(volFar / volNear);
}

// Normalized Z in [0,1] for a Texture3D lookup from view linear depth.
float linearDepthToFroxelT(float linearDepth, float volNear, float volFar)
{
    return clamp(froxelLinearDepthToSliceZ(linearDepth, volNear, volFar), 0.0, 1.0);
}

// View-linear depth range for froxel slice index z.
void froxelSliceLinearDepths(int sliceZ, int froxelGridZ, float volNear, float volFar, out float zNear, out float zFar)
{
    float logNear = log(volNear);
    float logFar = log(volFar);
    float t0 = float(sliceZ) / float(froxelGridZ);
    float t1 = float(sliceZ + 1) / float(froxelGridZ);
    zNear = exp(logNear + t0 * (logFar - logNear));
    zFar = exp(logNear + t1 * (logFar - logNear));
}

// View-independent scatter falloff from the light - tied to froxel volume extent, not light.Range.
float volumetricDistanceAttenuation(float dist, float volFar)
{
    float x = clamp(dist / max(volFar, 0.01), 0.0, 1.0);
    float t = 1.0 - x * x;
    return t * t;
}

// Spot light range falloff - matches deferred_light_clustered.frag.hlsl (artist Range).
float spotDistanceAttenuation(float dist, float range)
{
    float x = clamp(dist / max(range, 0.01), 0.0, 1.0);
    float t = 1.0 - x * x;
    return t * t;
}

// L_world: unit vector from sample position toward the light.
float spotConeAttenuation(float3 L_world, float3 lightDirection, float innerAngleDeg, float outerAngleDeg)
{
    float cosOuter = cos(outerAngleDeg * (PI / 180.0));
    float cosInner = cos(innerAngleDeg * (PI / 180.0));
    float cosAngle = dot(-L_world, normalize(lightDirection));
    return clamp((cosAngle - cosOuter) / max(cosInner - cosOuter, 0.001), 0.0, 1.0);
}

// Must match RTLight struct in C# (layout sequential). Type: 0=Point, 1=Directional, 2=Spot
struct RTLight
{
    float4x4 ShadowView;
    float4x4 ShadowProj;
    float3   Position;
    float    Intensity;
    float3   Color;
    float    Range;
    float3   Direction;
    int      Type;
    float    InnerAngle;
    float    OuterAngle;
    int      ShadowMapIdx;
    int      IsVolumetric;
    int      HasSpecular;
    float    ShadowTexelSizeX; // 1.0 / shadow_map_width  (offset 196)
    float    ShadowTexelSizeY; // 1.0 / shadow_map_height (offset 200)
    int      Pad2;
    float    SourceRadius;
    float    _padRadius0;
    float    _padRadius1;
    float    _padRadius2;
};

#endif // VE_VOLUMETRIC_COMMON_HLSLI

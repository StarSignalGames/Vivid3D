// Fullscreen triangle. A projected cube still goes fully black when a vertex lands
// on the camera plane (clip w ≈ 0) and the clipper drops the face.
// Driven by SV_VertexID (no vertex buffer). z/w = 1 matches the depth clear.

cbuffer PushConstants : register(b0)
{
    column_major float4x4 uProjection;
    column_major float4x4 uView;
    float2 uResolution;
    int    uFroxelGridZ;
    int    uEnvironmentMode;
    float3 uEnvironmentColor;
    float  uEnvironmentColorPad;
    float3 uSunDir;
    float  uSunDiscIntensity;
    float3 uMoonDir;
    float  uMoonDiscIntensity;
    float3 uMoonTint;
    float  uMoonPhase;
    float  uNightFactor;
    float  uStarSeed;
    float  uNearPlane;
    float  uFarPlane;
};

struct VSOutput
{
    float4 position : SV_Position;
    noperspective float3 vRayDir : TEXCOORD0;
};

VSOutput main(uint vertexID : SV_VertexID)
{
    // 0: (-1,-1)  1: (3,-1)  2: (-1,3)
    float2 ndc = float2(float((vertexID << 1) & 2), float(vertexID & 2));
    ndc = ndc * 2.0 - 1.0;

    // uView columns are right, up, view-+Z (see SkyViewBasis). transpose(view)
    // points the ray into the ground once the camera pitches, and the sky goes black.
    float sx = uProjection[0][0];
    float sy = uProjection[1][1];
    float invX = abs(sx) > 1e-8 ? 1.0 / sx : 0.0;
    float invY = abs(sy) > 1e-8 ? 1.0 / sy : 0.0;
    float3 dirView = float3(ndc.x * invX, ndc.y * invY, -1.0);

    VSOutput o;
    o.vRayDir = mul((float3x3)uView, dirView);
    o.position = float4(ndc, 1.0, 1.0);
    return o;
}

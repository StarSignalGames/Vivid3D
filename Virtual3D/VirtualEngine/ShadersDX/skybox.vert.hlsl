// Ported from ShadersVK/skybox.vert
// Hardcoded 36-vertex cube, driven entirely by SV_VertexID (no vertex/index buffers).
// The source already flips clip-space Y and forces the far plane - both preserved as-is
// (see Common/PortingNotes.hlsli section 8: mirror existing source-side flips unchanged).

cbuffer PushConstants : register(b0)
{
    column_major float4x4 uProjection;
    column_major float4x4 uView;
};

struct VSOutput
{
    float4 position : SV_Position;
    float3 vRayDir : TEXCOORD0;
};

VSOutput main(uint vertexID : SV_VertexID)
{
    float3 cubeCoords[36] =
    {
        float3(-1.0,  1.0, -1.0), float3(-1.0, -1.0, -1.0), float3( 1.0, -1.0, -1.0),
        float3( 1.0, -1.0, -1.0), float3( 1.0,  1.0, -1.0), float3(-1.0,  1.0, -1.0),
        float3(-1.0, -1.0,  1.0), float3(-1.0, -1.0, -1.0), float3(-1.0,  1.0, -1.0),
        float3(-1.0,  1.0, -1.0), float3(-1.0,  1.0,  1.0), float3(-1.0, -1.0,  1.0),
        float3( 1.0, -1.0, -1.0), float3( 1.0, -1.0,  1.0), float3( 1.0,  1.0,  1.0),
        float3( 1.0,  1.0,  1.0), float3( 1.0,  1.0, -1.0), float3( 1.0, -1.0, -1.0),
        float3(-1.0, -1.0,  1.0), float3( 1.0, -1.0,  1.0), float3( 1.0,  1.0,  1.0),
        float3( 1.0,  1.0,  1.0), float3(-1.0,  1.0,  1.0), float3(-1.0, -1.0,  1.0),
        float3(-1.0,  1.0, -1.0), float3( 1.0,  1.0, -1.0), float3( 1.0,  1.0,  1.0),
        float3( 1.0,  1.0,  1.0), float3(-1.0,  1.0,  1.0), float3(-1.0,  1.0, -1.0),
        float3(-1.0, -1.0, -1.0), float3(-1.0, -1.0,  1.0), float3( 1.0, -1.0, -1.0),
        float3( 1.0, -1.0, -1.0), float3(-1.0, -1.0,  1.0), float3( 1.0, -1.0,  1.0)
    };

    VSOutput o;
    float3 pos = cubeCoords[vertexID];
    o.vRayDir = pos;

    // w=0 = direction at infinity (finite w=1 cube leaves holes at steep pitch).
    o.position = mul(uProjection, mul(uView, float4(pos, 0.0)));
    // Far plane (DepthClip disabled on skybox PSO). Exact z=w matches Vulkan.
    o.position.z = o.position.w;
    return o;
}

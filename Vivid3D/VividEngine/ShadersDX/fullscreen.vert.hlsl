// Ported from ShadersVK/fullscreen.vert
// Full-screen triangle (no vertex/index buffers - driven entirely by SV_VertexID).
//
// DX12 GBuffer/lighting use a positive viewport (D3D NDC Y+ is up — unlike Vulkan).
// Flip clip Y so UV(0,0) lands at the top of the D3D viewport (tonemap samples vTexCoord;
// lighting uses SV_Position against the same orientation as the GBuffer).

struct VSOutput
{
    float4 position : SV_Position;
    float2 vTexCoord : TEXCOORD0;
};

VSOutput main(uint vertexID : SV_VertexID)
{
    VSOutput o;
    o.vTexCoord = float2(float((vertexID << 1) & 2), float(vertexID & 2));
    float4 pos = float4(o.vTexCoord * 2.0 - 1.0, 0.0, 1.0);
    pos.y = -pos.y;
    o.position = pos;
    return o;
}

// Ported from ShadersVK/vis_buffer.vert
//
// Bindings:
//   t3 (space0) - InstanceDataBuffer (StructuredBuffer<InstanceData>, binding 3)
//   b0          - PushConstants
//
// World transform + vertex-heap index come from hardware instance attributes
// (CulledInstanceData). Relying on StructuredBuffer for those in the VS left every
// draw using garbage/identity transforms → all meshes piled in a center blob.
//
// aModel is uploaded as OpenTK row-major float4x4 (four TEXCOORD rows). GLSL takes
// those as columns; HLSL float4x4(r0..r3) builds rows — transpose() restores the
// same mathematical matrix as Vulkan (see Common/PortingNotes.hlsli §2).

#include "Common/Bindings.hlsli"

StructuredBuffer<InstanceData> instances : register(t3, space0);

cbuffer PushConstants : register(b0)
{
    column_major float4x4 uViewProj;
    column_major float4x4 uView;
    column_major float4x4 uPrevViewProj;
};

struct VSInput
{
    uint   vertexID           : SV_VertexID;
    float4 aModelRow0         : TEXCOORD1;
    float4 aModelRow1         : TEXCOORD2;
    float4 aModelRow2         : TEXCOORD3;
    float4 aModelRow3         : TEXCOORD4;
    uint   aInstanceID        : TEXCOORD5;
    uint   aVertexHeapIndex   : TEXCOORD6; // CulledInstanceData.Pad0
};

struct VSOutput
{
    float4 position   : SV_Position;
    nointerpolation uint vInstanceID : TEXCOORD0;
    float2 vUV                 : TEXCOORD1;
    float3 vViewNormal          : TEXCOORD2;
    float3 vViewTangent          : TEXCOORD3;
    float3 vViewPos                : TEXCOORD4;
    float4 vCurrClip                : TEXCOORD5;
    float4 vPrevClip                 : TEXCOORD6;
    float2 vLightmapUV                : TEXCOORD7;
};

float3 DecodePackedVec(uint packed)
{
    return float3(float(packed & 1023u), float((packed >> 10u) & 1023u), float((packed >> 20u) & 1023u)) / 1023.0 * 2.0 - 1.0;
}

VSOutput main(VSInput input)
{
    VSOutput o;
    o.vInstanceID = input.aInstanceID;

    uint instIdx = input.aInstanceID & 0xFFFFFu;
    InstanceData instance = instances[instIdx];

    // IA carries the bindless vertex-heap index (CulledInstanceData.Pad0).
    StructuredBuffer<VertexData> vBuf = LoadVertexBuffer((uint64_t)input.aVertexHeapIndex);
    float3 pos = vBuf[input.vertexID].pos;
    o.vUV = vBuf[input.vertexID].uv;
    o.vLightmapUV = vBuf[input.vertexID].boneWeights.xy;

    float4x4 model = transpose(float4x4(
        input.aModelRow0, input.aModelRow1, input.aModelRow2, input.aModelRow3));

    float4 worldPos = mul(model, float4(pos, 1.0));
    o.position = mul(uViewProj, worldPos);
    o.vViewPos = mul(uView, worldPos).xyz;
    o.vCurrClip = o.position;
    o.vPrevClip = mul(uPrevViewProj, mul(instance.prevModel, float4(pos, 1.0)));

    float3 modelNormal = DecodePackedVec(vBuf[input.vertexID].packedNormal);
    float3 modelTangent = DecodePackedVec(vBuf[input.vertexID].packedTangent);
    // Inverse-transpose of upper 3x3(model) for non-uniform scale; view * normalMat.
    float3x3 normalMat = mul((float3x3)uView, (float3x3)model);
    o.vViewNormal = normalize(mul(normalMat, modelNormal));
    o.vViewTangent = normalize(mul(normalMat, modelTangent));

    return o;
}

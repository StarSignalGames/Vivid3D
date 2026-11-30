// Draw2D shared HLSL conventions (DX12 / DXIL via DXC)
//
// Binding model (mirrors ShadersVK Draw2D):
//   b0  — push constants / root constants (same blob layout as Vulkan)
//   t0  — Texture2D (CombinedImageSampler binding 0)
//   s0  — SamplerState paired with t0
//
// Vertex attributes:
//   LOCATION 0 → float4 aPosition : POSITION
//   LOCATION 1 → float2 aTexCoord : TEXCOORD0
//   LOCATION 2 → float4 aColor    : COLOR0
//
// Matrix multiply: use mul(M, v) to match GLSL (M * v) with column-major
// matrices matching the C# float4x4 / System.Numerics layout.
//
// Frag shaders that share the VS projection push blob must pad 64 bytes
// (float4x4) so layout(offset=64) fields land at the same offsets as Vulkan.

#ifndef DRAW2D_HLSLI
#define DRAW2D_HLSLI

// Full Draw2D push layout: VS reads projection at offset 0;
// rounded_rect / blur_chromatic frag fields start at offset 64.
cbuffer Draw2DPushConstants_VS : register(b0)
{
    float4x4 Draw2D_Projection;
};

Texture2D Draw2D_Texture0 : register(t0);
SamplerState Draw2D_Sampler0 : register(s0);

#endif // DRAW2D_HLSLI

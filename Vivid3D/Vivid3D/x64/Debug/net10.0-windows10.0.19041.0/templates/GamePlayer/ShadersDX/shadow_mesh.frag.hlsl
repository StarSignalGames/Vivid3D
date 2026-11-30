// Depth-only shadow PS.
// Point lights (lightType==0): store radial distance / farPlane to match ShadowPoint sampling.
// Spot / directional: use interpolated hardware depth (same as the old empty PS).

cbuffer PushConstants : register(b0)
{
    column_major float4x4 uMVP      : packoffset(c0);
    column_major float4x4 uModel    : packoffset(c4);
    float3 lightPos                 : packoffset(c8);
    float  farPlane                 : packoffset(c8.w);
    int    lightType                : packoffset(c9.x);
    int    _pad0                    : packoffset(c9.y);
    int    _pad1                    : packoffset(c9.z);
    int    _pad2                    : packoffset(c9.w);
};

struct PSInput
{
    float4 Position : SV_Position;
    float3 WorldPos : TEXCOORD0;
};

float main(PSInput input) : SV_Depth
{
    if (lightType == 0)
    {
        float distance = length(input.WorldPos - lightPos);
        return min(distance / max(farPlane, 0.01), 1.0);
    }

    return input.Position.z;
}

// Ported from ShadersVK/bloom_blur.comp
// Fixed 5-tap separable blur - spread scales tap offset, not sample count.
// Bindings (space0):
//   t0 - uSrc (rgba16f storage image, read-only -> Texture2D<float4> SRV, binding 0)
//   u1 - uDst (rgba16f storage image, write-only -> RWTexture2D<float4>, binding 1)
//   b0 - PushConstants (push_constant Push)

Texture2D<float4> uSrc : register(t0, space0);
RWTexture2D<float4> uDst : register(u1, space0);

cbuffer PushConstants : register(b0)
{
    int2  uSize;
    int   uHorizontal;
    float uRadius;
};

static const float kWeights[3] = { 0.4026, 0.2442, 0.0545 };

[numthreads(8, 8, 1)]
void main(uint3 dispatchThreadID : SV_DispatchThreadID)
{
    int2 px = int2(dispatchThreadID.xy);
    if (px.x >= uSize.x || px.y >= uSize.y)
        return;

    float step = max(uRadius, 1.0);
    int2 axis = (uHorizontal != 0) ? int2(1, 0) : int2(0, 1);

    float3 sum = uSrc.Load(int3(px, 0)).rgb * kWeights[0];
    float wsum = kWeights[0];

    for (int i = 1; i <= 2; ++i)
    {
        float w = kWeights[i];
        int2 off = axis * int(round(step * float(i)));
        int2 p0 = clamp(px + off, int2(0, 0), uSize - int2(1, 1));
        int2 p1 = clamp(px - off, int2(0, 0), uSize - int2(1, 1));
        sum += uSrc.Load(int3(p0, 0)).rgb * w;
        sum += uSrc.Load(int3(p1, 0)).rgb * w;
        wsum += 2.0 * w;
    }

    uDst[px] = float4(sum / max(wsum, 1e-5), 1.0);
}

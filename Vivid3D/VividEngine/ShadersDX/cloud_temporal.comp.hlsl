// Ported from ShadersVK/cloud_temporal.comp
Texture2D uCurrent : register(t0);
SamplerState sCurrent : register(s0);
Texture2D uHistory : register(t1);
SamplerState sHistory : register(s1);
Texture2D uCurrentDepth : register(t2);
SamplerState sCurrentDepth : register(s2);
RWTexture2D<float4> oAccum : register(u3);

cbuffer PushConstants : register(b0)
{
    column_major float4x4 invView;
    column_major float4x4 invProj;
    column_major float4x4 prevViewProj;
    float3 camPos;          float historyWeight;
    float2 quarterResolution; int resetHistory; float pad0;
};

float4 neighborhoodClamp(float2 uv, float4 history)
{
    float3 minC = float3(1e10, 1e10, 1e10);
    float3 maxC = float3(-1e10, -1e10, -1e10);
    float minA = 1.0;
    float maxA = 0.0;
    float2 texel = 1.0 / quarterResolution;
    for (int y = -1; y <= 1; y++) {
        for (int x = -1; x <= 1; x++) {
            float4 c = uCurrent.SampleLevel(sCurrent, uv + float2(x, y) * texel, 0.0);
            minC = min(minC, c.rgb);
            maxC = max(maxC, c.rgb);
            minA = min(minA, c.a);
            maxA = max(maxA, c.a);
        }
    }
    history.rgb = clamp(history.rgb, minC, maxC);
    history.a = clamp(history.a, minA, maxA);
    return history;
}

[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    int2 coords = int2(id.xy);
    uint qw, qh;
    oAccum.GetDimensions(qw, qh);
    if (coords.x >= (int)qw || coords.y >= (int)qh) return;

    float2 uv = (float2(coords) + 0.5) / float2(qw, qh);
    float4 current = uCurrent.SampleLevel(sCurrent, uv, 0.0);
    float depth = uCurrentDepth.SampleLevel(sCurrentDepth, uv, 0.0).r;

    float alpha = historyWeight;
    if (resetHistory != 0)
        alpha = 0.0;

    float2 ndc = float2(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0);
    float4 viewRay = mul(invProj, float4(ndc, 1.0, 1.0));
    float3 rdView = normalize(viewRay.xyz / viewRay.w);
    float3 rd = normalize(mul(invView, float4(rdView, 0.0)).xyz);
    float3 worldPos = camPos + rd * max(depth, 0.0);

    float2 prevUv = uv;
    if (depth > 1e-3) {
        float4 prevClip = mul(prevViewProj, float4(worldPos, 1.0));
        if (prevClip.w > 1e-4) {
            float3 prevNdc = prevClip.xyz / prevClip.w;
            prevUv = float2(prevNdc.x * 0.5 + 0.5, 1.0 - (prevNdc.y * 0.5 + 0.5));
            if (any(prevUv < float2(0.0, 0.0)) || any(prevUv > float2(1.0, 1.0))
                || prevNdc.z < 0.0 || prevNdc.z > 1.0)
                alpha = 0.0;
            // Large reprojection offset -> trust current (kills screen-stuck ghosts)
            if (length(prevUv - uv) > 0.08)
                alpha *= 0.25;
        } else {
            alpha = 0.0;
        }
    } else {
        alpha = 0.0;
    }

    float4 history = uHistory.SampleLevel(sHistory, prevUv, 0.0);
    history = neighborhoodClamp(uv, history);
    float4 accum = lerp(current, history, alpha);
    oAccum[coords] = accum;
}

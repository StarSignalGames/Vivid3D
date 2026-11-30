// Ported from ShadersVK/cloud_raymarch.comp
#include "Common/atmosphere_common.hlsli"

Texture3D uDensity : register(t0);
SamplerState sDensity : register(s0);
Texture2D uBlueNoise : register(t1);
SamplerState sBlueNoise : register(s1);
Texture2D uLinearDepth : register(t2);
SamplerState sLinearDepth : register(s2);
Texture2D uTransmittance : register(t3);
SamplerState sTransmittance : register(s3);
Texture2D uMultiScatter : register(t4);
SamplerState sMultiScatter : register(s4);
RWTexture2D<float4> oCloud : register(u5);
RWTexture2D<float> oCloudDepth : register(u6);

cbuffer PushConstants : register(b0)
{
    column_major float4x4 invView;
    column_major float4x4 invProj;
    float3 camPos;      float nearPlane;
    float3 center;      float farPlane;
    float3 halfExtents; float absorption;
    float3 sunDir;      float scattering;
    float3 windOffset;  float phaseG;
    float2 resolution;  float densityScale; float maxSteps;
    float3 moonDir;     float nightFactor;
    float3 moonRadiance; float sunIntensity;
};

bool intersectAabb(float3 ro, float3 rd, float3 bmin, float3 bmax, out float t0, out float t1)
{
    float3 inv = 1.0 / rd;
    float3 t0s = (bmin - ro) * inv;
    float3 t1s = (bmax - ro) * inv;
    float3 tsmaller = min(t0s, t1s);
    float3 tbigger = max(t0s, t1s);
    t0 = max(max(tsmaller.x, tsmaller.y), tsmaller.z);
    t1 = min(min(tbigger.x, tbigger.y), tbigger.z);
    return t1 > max(t0, 0.0);
}

float hash13(float3 p)
{
    p = frac(p * 0.1031);
    p += dot(p, p.yzx + 33.33);
    return frac((p.x + p.y) * p.z);
}

float valueNoise(float3 p)
{
    float3 i = floor(p);
    float3 f = frac(p);
    f = f * f * (3.0 - 2.0 * f);
    float n000 = hash13(i + float3(0, 0, 0));
    float n100 = hash13(i + float3(1, 0, 0));
    float n010 = hash13(i + float3(0, 1, 0));
    float n110 = hash13(i + float3(1, 1, 0));
    float n001 = hash13(i + float3(0, 0, 1));
    float n101 = hash13(i + float3(1, 0, 1));
    float n011 = hash13(i + float3(0, 1, 1));
    float n111 = hash13(i + float3(1, 1, 1));
    float nx00 = lerp(n000, n100, f.x);
    float nx10 = lerp(n010, n110, f.x);
    float nx01 = lerp(n001, n101, f.x);
    float nx11 = lerp(n011, n111, f.x);
    float nxy0 = lerp(nx00, nx10, f.y);
    float nxy1 = lerp(nx01, nx11, f.y);
    return lerp(nxy0, nxy1, f.z);
}

// Cheap Worley for fluffy edge erosion
float worley(float3 p)
{
    float3 i = floor(p);
    float3 f = frac(p);
    float d = 1.0;
    for (int z = -1; z <= 1; z++) {
        for (int y = -1; y <= 1; y++) {
            for (int x = -1; x <= 1; x++) {
                float3 g = float3(x, y, z);
                float3 o = float3(
                    hash13(i + g + float3(0.1, 0.2, 0.3)),
                    hash13(i + g + float3(0.4, 0.5, 0.6)),
                    hash13(i + g + float3(0.7, 0.8, 0.9)));
                float3 r = g + o - f;
                d = min(d, dot(r, r));
            }
        }
    }
    return 1.0 - saturate(sqrt(d));
}

float remap(float v, float a, float b, float c, float d)
{
    return saturate((v - a) / max(b - a, 1e-4)) * (d - c) + c;
}

// Curl of a scalar potential -> divergence-free advection field
float3 curlNoise(float3 p)
{
    const float e = 0.55;
    float n1 = valueNoise(p + float3(0.0, e, 0.0));
    float n2 = valueNoise(p - float3(0.0, e, 0.0));
    float n3 = valueNoise(p + float3(0.0, 0.0, e));
    float n4 = valueNoise(p - float3(0.0, 0.0, e));
    float n5 = valueNoise(p + float3(e, 0.0, 0.0));
    float n6 = valueNoise(p - float3(e, 0.0, 0.0));
    float x = (n1 - n2) - (n3 - n4);
    float y = (n3 - n4) - (n5 - n6);
    float z = (n5 - n6) - (n1 - n2);
    return float3(x, y, z) / (2.0 * e);
}

float sampleDensityRaw(float3 worldPos)
{
    float3 local = (worldPos - center) / halfExtents;
    float3 uvw = local * 0.5 + 0.5;
    float3 windUv = float3(
        windOffset.x / max(halfExtents.x * 2.0, 1.0),
        windOffset.y / max(halfExtents.y * 2.0, 1.0),
        windOffset.z / max(halfExtents.z * 2.0, 1.0));

    // Curl advection - organic billowing instead of rigid wind scroll
    float3 curlP = worldPos * 0.0012 + windOffset * 0.00035;
    float3 curl = curlNoise(curlP) * 0.028;
    uvw = frac(uvw + windUv + curl + float3(1.0, 1.0, 1.0));

    float shape = uDensity.SampleLevel(sDensity, uvw, 0.0).r;

    // Detail erosion (Worley) - carve soft edges / break sheet look
    float height01 = saturate(local.y * 0.5 + 0.5);
    float erosion = worley(worldPos * 0.011 + windOffset * 0.0018);
    float erodeAmt = lerp(0.06, 0.32, height01) * (1.0 - saturate(shape * 1.35));
    shape = remap(shape, erosion * erodeAmt, 1.0, 0.0, 1.0);

    return max(shape * densityScale, 0.0);
}

float sampleDensity(float3 worldPos)
{
    return sampleDensityRaw(worldPos);
}

float henyeyGreenstein(float cosTheta, float g)
{
    float g2 = g * g;
    float denom = max(1.0 + g2 - 2.0 * g * cosTheta, 1e-4);
    return (1.0 - g2) / (4.0 * 3.14159265 * pow(denom, 1.5));
}

float dualLobePhase(float cosTheta, float g)
{
    return lerp(henyeyGreenstein(cosTheta, g), henyeyGreenstein(cosTheta, -g * 0.5), 0.3);
}

// Beer-Powder (HZD): beer handles thickness, powder brightens thin lit edges
float beerPowder(float opticalDepth)
{
    float beer = exp(-opticalDepth);
    float powder = 1.0 - exp(-opticalDepth * 2.0);
    return 2.0 * beer * powder;
}

float lightMarch(float3 p, float3 toSun)
{
    float thickness = max(min(halfExtents.y, 220.0), 40.0);
    float stepLen = clamp(thickness / 7.0, 10.0, 45.0);
    float optical = 0.0;
    for (int i = 0; i < 6; i++) {
        float t = (float(i) + 0.5) * stepLen;
        float d = sampleDensity(p + toSun * t);
        optical += d * (absorption * 0.6 + scattering * 0.25) * stepLen;
    }
    return max(beerPowder(optical), 0.10);
}

// View-ray AO: density between sample and camera darkens the scatter (HZD-style)
float viewRayAo(float3 p, float3 rd)
{
    float optical = 0.0;
    float stepLen = 14.0;
    for (int i = 1; i <= 4; i++) {
        float d = sampleDensity(p - rd * (float(i) * stepLen));
        optical += d * stepLen;
    }
    float sigma = absorption + scattering * 0.5;
    return lerp(0.55, 1.0, exp(-optical * sigma * 0.4));
}

float3 reconstructRay(float2 ndc)
{
    float4 viewRay = mul(invProj, float4(ndc, 1.0, 1.0));
    float3 rdView = normalize(viewRay.xyz / viewRay.w);
    return normalize(mul(invView, float4(rdView, 0.0)).xyz);
}

[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    int2 coords = int2(id.xy);
    uint sw, sh;
    oCloud.GetDimensions(sw, sh);
    int2 size = int2(sw, sh);
    if (coords.x >= size.x || coords.y >= size.y) return;

    float2 uv = (float2(coords) + 0.5) / float2(size);
    float2 ndc = float2(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0);

    float3 rd = reconstructRay(ndc);
    float3 ro = camPos;

    float sceneDepth = uLinearDepth.SampleLevel(sLinearDepth, uv, 0.0).r;
    if (sceneDepth <= nearPlane || isnan(sceneDepth) || isinf(sceneDepth))
        sceneDepth = farPlane;

    float3 bmin = center - halfExtents;
    float3 bmax = center + halfExtents;
    float tEnter, tExit;
    if (!intersectAabb(ro, rd, bmin, bmax, tEnter, tExit)) {
        oCloud[coords] = float4(0.0, 0.0, 0.0, 0.0);
        oCloudDepth[coords] = 0.0;
        return;
    }

    tEnter = max(tEnter, 0.0);
    tExit = min(tExit, sceneDepth);
    if (tExit <= tEnter + 1e-2) {
        oCloud[coords] = float4(0.0, 0.0, 0.0, 0.0);
        oCloudDepth[coords] = 0.0;
        return;
    }

    float bn = uBlueNoise.Load(int3(coords & 63, 0)).r;
    bn = frac(bn + windOffset.x * 0.002 + windOffset.z * 0.0017);

    int steps = max(int(maxSteps + 0.5), 8);
    float marchLen = tExit - tEnter;
    float stepSize = min(marchLen / float(steps), 40.0);
    int actualSteps = int(clamp(ceil(marchLen / stepSize), 8.0, float(steps)));
    stepSize = marchLen / float(actualSteps);
    float t = tEnter + bn * stepSize;

    float3 toSun = normalize(sunDir);
    float3 toMoon = normalize(moonDir);
    float cosSun = dot(rd, toSun);
    float cosMoon = dot(rd, toMoon);
    float phaseSun = dualLobePhase(cosSun, clamp(phaseG, 0.0, 0.9));
    float phaseMoon = dualLobePhase(cosMoon, clamp(phaseG * 0.85, 0.0, 0.9));
    float silverSun = pow(saturate(cosSun), 8.0) * 0.65;
    float silverMoon = pow(saturate(cosMoon), 6.0) * 0.35;

    float sigmaScale = absorption + scattering;
    float albedo = scattering / max(sigmaScale, 1e-4);

    float3 L = float3(0.0, 0.0, 0.0);
    float T = 1.0;
    float meanDepth = 0.0;
    float meanW = 0.0;

    float sunElev = clamp(toSun.y, 0.0, 1.0);
    float dayFactor = smoothstep(-0.05, 0.25, toSun.y);
    float nf = clamp(nightFactor, 0.0, 1.0);
    nf = max(nf, saturate(1.0 - dayFactor));
    nf = pow(nf, 1.65);

    for (int i = 0; i < 160; i++) {
        if (i >= actualSteps || t >= tExit || T < 0.015) break;
        float3 p = ro + rd * t;
        float dens = sampleDensity(p);
        if (dens > 5e-5) {
            float sigmaT = dens * sigmaScale;
            float ds = stepSize;

            float height = max(p.y, 1.0);
            float3 tSun = atmSampleTransmittanceLUT(uTransmittance, sTransmittance, height, clamp(toSun.y, -1.0, 1.0));
            float3 tMoon = atmSampleTransmittanceLUT(uTransmittance, sTransmittance, height, clamp(toMoon.y, -1.0, 1.0));
            float3 multi = atmSampleMultiScatterLUT(uMultiScatter, sMultiScatter, height, clamp(toSun.y, -1.0, 1.0));
            float lightSun = lightMarch(p, toSun);
            float lightMoon = lightMarch(p, toMoon);

            // Local powder: thin regions scatter brighter (HZD)
            float localTau = dens * ds * sigmaScale * 8.0;
            float powder = beerPowder(localTau);
            float ao = viewRayAo(p, rd);

            float3 sunLi = tSun * ATM_SOLAR_IRRADIANCE * sunIntensity * lightSun * dayFactor;
            float3 ambDay = multi * (0.4 + 0.9 * sunElev) + float3(0.35, 0.40, 0.48) * sunElev * 0.55;

            float3 moonLi = tMoon * moonRadiance * lightMoon * 0.85 * nf;
            float3 ambNight = moonRadiance * 0.12 * nf + float3(0.008, 0.01, 0.02) * nf;

            float3 Li = (sunLi * (1.0 + silverSun) + ambDay * dayFactor
                    + moonLi * (1.0 + silverMoon * 0.5) + ambNight) * powder * ao;

            float phase = lerp(phaseMoon, phaseSun, dayFactor);
            L += T * Li * (phase + silverSun * dayFactor + silverMoon * nf * 0.25)
               * albedo * dens * ds * lerp(1.15, 2.2, dayFactor);
            T *= exp(-sigmaT * ds);

            float w = dens * ds;
            meanDepth += t * w;
            meanW += w;
            t += stepSize;
        } else {
            t += stepSize * 1.85;
        }
    }

    float opacity = clamp(1.0 - T, 0.0, 1.0);
    if (meanW > 1e-4 && nf > 0.15)
        opacity = max(opacity, saturate(meanW * 0.12) * 0.12 * nf);

    float lum = dot(L, float3(0.299, 0.587, 0.114));
    if (opacity > 0.12 && lum < 0.025 * opacity && nf > 0.35)
        L += moonRadiance * (0.03 * opacity - lum) * nf;
    if (opacity > 0.15 && lum < 0.35 * opacity)
        L += float3(0.55, 0.60, 0.68) * (0.35 * opacity - lum) * dayFactor;

    float outDepth = meanW > 1e-5 ? (meanDepth / meanW) : (0.5 * (tEnter + tExit));
    oCloud[coords] = float4(max(L, float3(0.0, 0.0, 0.0)), opacity);
    oCloudDepth[coords] = outDepth;
}

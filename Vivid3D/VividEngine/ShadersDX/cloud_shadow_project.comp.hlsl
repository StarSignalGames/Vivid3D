// Ported from ShadersVK/cloud_shadow_project.comp
// Project cloud optical depth onto an XZ shadow map (looking toward the sun).
// Output: transmittance in R (1 = open sky / gap, ~0 = under cloud).
Texture3D uDensity : register(t0);
SamplerState sDensity : register(s0);
RWTexture2D<float> oShadow : register(u1);

cbuffer PushConstants : register(b0)
{
    float3 center;      float absorption;
    float3 halfExtents; float densityScale;
    float3 sunDir;       float scattering;
    float3 windOffset;   float pad0;
};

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
    float n000 = hash13(i);
    float n100 = hash13(i + float3(1, 0, 0));
    float n010 = hash13(i + float3(0, 1, 0));
    float n110 = hash13(i + float3(1, 1, 0));
    float n001 = hash13(i + float3(0, 0, 1));
    float n101 = hash13(i + float3(1, 0, 1));
    float n011 = hash13(i + float3(0, 1, 1));
    float n111 = hash13(i + float3(1, 1, 1));
    return lerp(
        lerp(lerp(n000, n100, f.x), lerp(n010, n110, f.x), f.y),
        lerp(lerp(n001, n101, f.x), lerp(n011, n111, f.x), f.y),
        f.z);
}

float3 curlNoise(float3 p)
{
    const float e = 0.55;
    float n1 = valueNoise(p + float3(0.0, e, 0.0));
    float n2 = valueNoise(p - float3(0.0, e, 0.0));
    float n3 = valueNoise(p + float3(0.0, 0.0, e));
    float n4 = valueNoise(p - float3(0.0, 0.0, e));
    float n5 = valueNoise(p + float3(e, 0.0, 0.0));
    float n6 = valueNoise(p - float3(e, 0.0, 0.0));
    return float3((n1 - n2) - (n3 - n4), (n3 - n4) - (n5 - n6), (n5 - n6) - (n1 - n2)) / (2.0 * e);
}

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

float sampleDensity(float3 worldPos)
{
    float3 local = (worldPos - center) / halfExtents;
    // Critical: no fract wrap outside the AABB - wrapping filled the whole cookie and killed gaps.
    if (any(local < float3(-1.001, -1.001, -1.001)) || any(local > float3(1.001, 1.001, 1.001)))
        return 0.0;

    float3 uvw = clamp(local * 0.5 + 0.5, float3(0.0, 0.0, 0.0), float3(1.0, 1.0, 1.0));
    float3 windUv = float3(
        windOffset.x / max(halfExtents.x * 2.0, 1.0),
        windOffset.y / max(halfExtents.y * 2.0, 1.0),
        windOffset.z / max(halfExtents.z * 2.0, 1.0));
    float3 curl = curlNoise(worldPos * 0.0012 + windOffset * 0.00035) * 0.028;
    uvw = frac(uvw + windUv + curl + float3(1.0, 1.0, 1.0));
    float shape = uDensity.SampleLevel(sDensity, uvw, 0.0).r;
    // Respect artist DensityScale so thin clouds stay optically thin
    float densScale = max(densityScale, 0.02);
    return max(shape * densScale, 0.0);
}

[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    int2 coords = int2(id.xy);
    uint sw, sh;
    oShadow.GetDimensions(sw, sh);
    if (coords.x >= (int)sw || coords.y >= (int)sh) return;

    float2 uv = (float2(coords) + 0.5) / float2(sw, sh);
    // Expand coverage so slanted sun shadows aren't clipped at the AABB edge
    float2 mapHe = halfExtents.xz * 1.85;
    float x = lerp(center.x - mapHe.x, center.x + mapHe.x, uv.x);
    float z = lerp(center.z - mapHe.y, center.z + mapHe.y, uv.y);

    // Start below the volume; march toward the sun through the cloud AABB.
    float3 toSun = normalize(sunDir);
    if (toSun.y < 0.02)
        toSun = normalize(float3(toSun.x, 0.15, toSun.z));

    float3 ro = float3(x, center.y - halfExtents.y - 80.0, z);
    float3 bmin = center - halfExtents;
    float3 bmax = center + halfExtents;

    float t0, t1;
    if (!intersectAabb(ro, toSun, bmin, bmax, t0, t1)) {
        oShadow[coords] = 1.0;
        return;
    }
    t0 = max(t0, 0.0);
    if (t1 <= t0) {
        oShadow[coords] = 1.0;
        return;
    }

    const int steps = 64;
    float stepLen = (t1 - t0) / float(steps);
    float optical = 0.0;
    // Beer-Lambert optical depth - keep density contrast; final occlusion remap is in integrate.
    float sigma = (absorption * 5.5 + scattering * 0.85) * 5.0;
    for (int i = 0; i < steps; i++) {
        float t = t0 + (float(i) + 0.5) * stepLen;
        float d = sampleDensity(ro + toSun * t);
        optical += d * sigma * stepLen;
    }

    float transmittance = exp(-optical);
    oShadow[coords] = saturate(transmittance);
}

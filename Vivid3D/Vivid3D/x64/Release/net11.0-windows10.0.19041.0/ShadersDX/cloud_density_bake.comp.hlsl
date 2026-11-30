// Ported from ShadersVK/cloud_density_bake.comp
// Procedural cloud density bake (HZD-inspired multi-scale noise).
// Output is shape density in [0,1]; optical scale applied in raymarch.

RWTexture3D<float> oDensity : register(u0);

cbuffer PushConstants : register(b0)
{
    float3 center;      float coverage;
    float3 halfExtents; float densityScale;
    uint seed;
    float pad0, pad1, pad2;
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

float fbm(float3 p)
{
    float a = 0.5;
    float s = 0.0;
    float w = 0.0;
    for (int i = 0; i < 5; i++) {
        s += a * valueNoise(p);
        w += a;
        p = p * 2.02 + 17.3;
        a *= 0.5;
    }
    return s / max(w, 1e-4);
}

float worleyF1(float3 p)
{
    float3 i = floor(p);
    float3 f = frac(p);
    float d = 1.0;
    for (int z = -1; z <= 1; z++)
    for (int y = -1; y <= 1; y++)
    for (int x = -1; x <= 1; x++) {
        float3 g = float3(x, y, z);
        float3 o = float3(
            hash13(i + g + float3(0.11, 0.22, 0.33)),
            hash13(i + g + float3(0.44, 0.55, 0.66)),
            hash13(i + g + float3(0.77, 0.88, 0.99)));
        float3 r = g + o - f;
        d = min(d, dot(r, r));
    }
    return sqrt(max(d, 0.0));
}

float remap(float x, float a, float b, float c, float d)
{
    return (((x - a) / max(b - a, 1e-4)) * (d - c)) + c;
}

[numthreads(8, 8, 4)]
void main(uint3 id : SV_DispatchThreadID)
{
    int3 coords = int3(id);
    uint w, h, d;
    oDensity.GetDimensions(w, h, d);
    int3 size = int3(w, h, d);
    if (any(coords >= size)) return;

    float3 uvw = (float3(coords) + 0.5) / float3(size);
    float seedOff = float(seed) * 0.019;

    // --- Weather / coverage map (XZ) ---
    float2 wUv = uvw.xz * float2(5.5, 5.5) + float2(seedOff, seedOff * 1.31);
    float w0 = 1.0 - saturate(worleyF1(float3(wUv, 0.2 + seedOff)));
    float w1 = 1.0 - saturate(worleyF1(float3(wUv * 1.7 + 2.3, 1.1)));
    float w2 = fbm(float3(wUv * 0.85, 4.0 + seedOff));
    float weather = saturate(w0 * 0.55 + w1 * 0.30 + w2 * 0.35);
    weather = pow(weather, 0.85);

    // Per-column cloud top height (0.35..0.95 of volume) - taller towers, not a flat slab
    float topH = lerp(0.42, 0.92, saturate(weather * 1.15 + fbm(float3(wUv * 0.4, 9.0)) * 0.25));
    float botH = lerp(0.02, 0.18, fbm(float3(wUv * 0.55, 2.2)));

    // --- 3D base shape with stronger vertical detail (billowy tops) ---
    float3 np = uvw * float3(5.5, 4.2, 5.5) + float3(seedOff, seedOff * 1.4, seedOff * 0.6);
    float perlin = fbm(np);
    float worleyDetail = worleyF1(np * 2.4 + 3.7);
    float shape = saturate(remap(perlin, worleyDetail * 0.4, 1.0, 0.0, 1.0));
    shape = saturate(shape * 0.55 + fbm(np * 0.5 + 8.1) * 0.5);
    // Extra vertical carve so edges aren't sheet-like
    float vertDetail = fbm(uvw * float3(3.0, 6.5, 3.0) + seedOff);
    shape *= lerp(0.75, 1.15, vertDetail);

    float h01 = uvw.y;
    // Soft base -> dense core -> fluffy top that reaches topH
    float heightSignal = smoothstep(botH, botH + 0.12, h01) * smoothstep(topH, topH - 0.22, h01);
    // Slight density increase mid-cloud
    heightSignal *= lerp(0.85, 1.1, smoothstep(botH, lerp(botH, topH, 0.45), h01));

    float cov = clamp(coverage, 0.05, 0.95);
    float localCov = saturate(weather * lerp(0.55, 1.15, cov));
    float dens = remap(shape, 1.0 - localCov, 1.0, 0.0, 1.0);
    dens = saturate(dens) * heightSignal;
    dens *= smoothstep(0.12, 0.38, weather);

    oDensity[coords] = saturate(dens);
}

// Shared Bruneton / Hillaire-style atmosphere helpers (Earth-like defaults).
#ifndef ATMOSPHERE_COMMON_HLSLI
#define ATMOSPHERE_COMMON_HLSLI

static const float PI_ATM = 3.14159265358979323846;

static const float ATM_BOTTOM_RADIUS = 6360e3;
static const float ATM_TOP_RADIUS = 6460e3;

static const float3 ATM_RAYLEIGH_SCATTERING = float3(5.802e-6, 13.558e-6, 33.1e-6);
static const float ATM_RAYLEIGH_SCALE_HEIGHT = 8e3;

static const float ATM_MIE_SCATTERING = 3.996e-6;
static const float ATM_MIE_EXTINCTION = 4.440e-6;
static const float ATM_MIE_SCALE_HEIGHT = 1.2e3;
static const float ATM_MIE_ANISO = 0.8;

static const float3 ATM_OZONE_ABSORPTION = float3(0.650e-6, 1.881e-6, 0.085e-6);
static const float ATM_OZONE_CENTER = 25e3;
static const float ATM_OZONE_WIDTH = 15e3;

static const float ATM_SUN_ANGULAR_RADIUS = 0.012;   // ~0.7° radius
static const float ATM_MOON_ANGULAR_RADIUS = 0.018;  // larger than sun for readability at night
static const float ATM_SUN_ANGULAR_RADIUS_REAL = 0.004675;
static const float3 ATM_SOLAR_IRRADIANCE = float3(1.474, 1.8504, 1.91198);

float atmSafeSqrt(float x) { return sqrt(max(x, 0.0)); }

float atmRayleighPhase(float cosTheta)
{
    return (3.0 / (16.0 * PI_ATM)) * (1.0 + cosTheta * cosTheta);
}

float atmMiePhase(float cosTheta, float g)
{
    float g2 = g * g;
    float num = (1.0 - g2);
    float den = pow(max(1.0 + g2 - 2.0 * g * cosTheta, 1e-4), 1.5);
    return (3.0 / (8.0 * PI_ATM)) * num * (1.0 + cosTheta * cosTheta) / ((2.0 + g2) * den);
}

float atmDistanceToSphere(float3 p, float3 d, float radius)
{
    float b = dot(p, d);
    float c = dot(p, p) - radius * radius;
    float disc = b * b - c;
    if (disc < 0.0) return -1.0;
    float s = atmSafeSqrt(disc);
    float t0 = -b - s;
    float t1 = -b + s;
    if (t0 > 0.0) return t0;
    if (t1 > 0.0) return t1;
    return -1.0;
}

void atmRayAtmosphereBounds(float3 worldPos, float3 viewDir, out float tMin, out float tMax)
{
    float tTop = atmDistanceToSphere(worldPos, viewDir, ATM_TOP_RADIUS);
    float tBottom = atmDistanceToSphere(worldPos, viewDir, ATM_BOTTOM_RADIUS);
    tMin = 0.0;
    tMax = -1.0;
    if (tTop < 0.0) return;
    if (length(worldPos) < ATM_BOTTOM_RADIUS + 1.0)
    {
        tMax = tTop;
        return;
    }
    if (tBottom > 0.0)
        tMax = tBottom;
    else
        tMax = tTop;
}

float3 atmDensity(float height)
{
    float h = max(height, 0.0);
    float rayleigh = exp(-h / ATM_RAYLEIGH_SCALE_HEIGHT);
    float mie = exp(-h / ATM_MIE_SCALE_HEIGHT);
    float ozone = max(0.0, 1.0 - abs(h - ATM_OZONE_CENTER) / ATM_OZONE_WIDTH);
    return float3(rayleigh, mie, ozone);
}

float3 atmExtinction(float3 density)
{
    return ATM_RAYLEIGH_SCATTERING * density.x
         + float3(ATM_MIE_EXTINCTION, ATM_MIE_EXTINCTION, ATM_MIE_EXTINCTION) * density.y
         + ATM_OZONE_ABSORPTION * density.z;
}

float3 atmScatteringRayleigh(float3 density)
{
    return ATM_RAYLEIGH_SCATTERING * density.x;
}

float3 atmScatteringMie(float3 density)
{
    return float3(ATM_MIE_SCATTERING, ATM_MIE_SCATTERING, ATM_MIE_SCATTERING) * density.y;
}

// UV encoding from Hillaire: x = sun zenith, y = height above ground.
float2 atmTransmittanceUv(float height, float sunCosZenith)
{
    float H = atmSafeSqrt(max(ATM_TOP_RADIUS * ATM_TOP_RADIUS - ATM_BOTTOM_RADIUS * ATM_BOTTOM_RADIUS, 0.0));
    float rho = atmSafeSqrt(max(height * height - ATM_BOTTOM_RADIUS * ATM_BOTTOM_RADIUS, 0.0));
    float uY = rho / H;

    float dMin = ATM_TOP_RADIUS - height;
    float dMax = rho + H;
    float d = atmDistanceToSphere(float3(0.0, height, 0.0),
        float3(0.0, sunCosZenith, atmSafeSqrt(max(1.0 - sunCosZenith * sunCosZenith, 0.0))),
        ATM_TOP_RADIUS);
    float uX = (d - dMin) / max(dMax - dMin, 1e-3);
    return clamp(float2(uX, uY), float2(0.0, 0.0), float2(1.0, 1.0));
}

float2 atmUvToHeightSun(float2 uv, out float height, out float sunCosZenith)
{
    float H = atmSafeSqrt(max(ATM_TOP_RADIUS * ATM_TOP_RADIUS - ATM_BOTTOM_RADIUS * ATM_BOTTOM_RADIUS, 0.0));
    float rho = H * uv.y;
    height = atmSafeSqrt(rho * rho + ATM_BOTTOM_RADIUS * ATM_BOTTOM_RADIUS);

    float dMin = ATM_TOP_RADIUS - height;
    float dMax = rho + H;
    float d = dMin + uv.x * max(dMax - dMin, 1e-3);
    float cosZenith = (ATM_TOP_RADIUS * ATM_TOP_RADIUS - height * height - d * d) / (2.0 * height * max(d, 1e-3));
    sunCosZenith = clamp(cosZenith, -1.0, 1.0);
    return uv;
}

float3 atmComputeOpticalDepth(float3 worldPos, float3 sunDir, int steps)
{
    float tMax = atmDistanceToSphere(worldPos, sunDir, ATM_TOP_RADIUS);
    if (tMax < 0.0) return float3(1e10, 1e10, 1e10);
    float dt = tMax / float(steps);
    float3 od = float3(0.0, 0.0, 0.0);
    for (int i = 0; i < steps; i++)
    {
        float t = (float(i) + 0.5) * dt;
        float3 p = worldPos + sunDir * t;
        float h = length(p) - ATM_BOTTOM_RADIUS;
        od += atmExtinction(atmDensity(h)) * dt;
    }
    return od;
}

float3 atmTransmittance(float3 worldPos, float3 sunDir, int steps)
{
    return exp(-atmComputeOpticalDepth(worldPos, sunDir, steps));
}

float3 atmSampleTransmittanceLUT(Texture2D lut, SamplerState lutSampler, float height, float sunCosZenith)
{
    float2 uv = atmTransmittanceUv(ATM_BOTTOM_RADIUS + height, sunCosZenith);
    return lut.SampleLevel(lutSampler, uv, 0.0).rgb;
}

float3 atmSampleMultiScatterLUT(Texture2D lut, SamplerState lutSampler, float height, float sunCosZenith)
{
    float u = sunCosZenith * 0.5 + 0.5;
    float v = clamp(height / (ATM_TOP_RADIUS - ATM_BOTTOM_RADIUS), 0.0, 1.0);
    return lut.SampleLevel(lutSampler, float2(u, v), 0.0).rgb;
}

// Single + multi scatter sky luminance along a view ray from planet surface / near-surface.
float3 atmSkyLuminance(Texture2D transmittanceLut, SamplerState transmittanceSampler,
    Texture2D multiScatterLut, SamplerState multiScatterSampler,
    float3 viewDir, float3 sunDir, int steps)
{
    float3 worldPos = float3(0.0, ATM_BOTTOM_RADIUS + 1.0, 0.0);
    float tMin, tMax;
    atmRayAtmosphereBounds(worldPos, viewDir, tMin, tMax);
    if (tMax <= 0.0) return float3(0.0, 0.0, 0.0);

    float cosTheta = dot(viewDir, sunDir);
    float phaseR = atmRayleighPhase(cosTheta);
    float phaseM = atmMiePhase(cosTheta, ATM_MIE_ANISO);

    float dt = tMax / float(steps);
    float3 luminance = float3(0.0, 0.0, 0.0);
    float3 throughput = float3(1.0, 1.0, 1.0);

    for (int i = 0; i < steps; i++)
    {
        float t = (float(i) + 0.5) * dt;
        float3 p = worldPos + viewDir * t;
        float h = length(p) - ATM_BOTTOM_RADIUS;
        float3 dens = atmDensity(h);
        float3 ext = atmExtinction(dens);
        float3 sampleT = exp(-ext * dt);

        float sunCos = clamp(dot(normalize(p), sunDir), -1.0, 1.0);
        float3 tSun = atmSampleTransmittanceLUT(transmittanceLut, transmittanceSampler, h, sunCos);
        float tPlanet = atmDistanceToSphere(p, sunDir, ATM_BOTTOM_RADIUS);
        if (tPlanet > 0.0) tSun = float3(0.0, 0.0, 0.0);

        float3 scatR = atmScatteringRayleigh(dens);
        float3 scatM = atmScatteringMie(dens);
        float3 inscattered = (scatR * phaseR + scatM * phaseM) * tSun * ATM_SOLAR_IRRADIANCE;

        float3 multi = atmSampleMultiScatterLUT(multiScatterLut, multiScatterSampler, h, sunCos);
        inscattered += multi * (scatR + scatM);

        float3 integ = (float3(1.0, 1.0, 1.0) - sampleT) / max(ext, float3(1e-6, 1e-6, 1e-6));
        luminance += throughput * inscattered * integ;
        throughput *= sampleT;
    }
    return luminance;
}

float3 atmSunDisc(float3 viewDir, float3 sunDir, float intensity)
{
    float cosV = clamp(dot(viewDir, sunDir), -1.0, 1.0);
    float ang = acos(cosV);
    float r = ATM_SUN_ANGULAR_RADIUS;
    float disc = 1.0 - smoothstep(r * 0.92, r * 1.08, ang);
    float limb = exp(-max(ang - r * 0.85, 0.0) / max(r * 0.55, 1e-4)) * 0.45;
    float contrib = max(disc, limb * (1.0 - disc));
    if (contrib <= 1e-4) return float3(0.0, 0.0, 0.0);
    return ATM_SOLAR_IRRADIANCE * max(intensity, 0.25) * contrib * 8.0;
}

float3 atmMoonDisc(float3 viewDir, float3 moonDir, float phase, float intensity, float3 tint)
{
    float cosV = clamp(dot(viewDir, moonDir), -1.0, 1.0);
    float ang = acos(cosV);
    float r = ATM_MOON_ANGULAR_RADIUS;
    float disc = 1.0 - smoothstep(r * 0.88, r * 1.1, ang);
    if (disc <= 1e-4) return float3(0.0, 0.0, 0.0);

    float3 tangent = normalize(cross(moonDir, float3(0.0, 1.0, 0.0)));
    if (length(tangent) < 1e-3) tangent = float3(1.0, 0.0, 0.0);
    float side = dot(normalize(viewDir - moonDir * cosV), tangent);
    float phaseShift = phase * 2.0 - 1.0;
    float lit = lerp(0.22, 1.0, smoothstep(-0.35, 0.45, side + phaseShift));
    float illum = 0.35 + 0.65 * (0.5 - 0.5 * cos(phase * 6.2831853));
    return tint * max(intensity, 0.55) * disc * lit * illum * 5.0;
}

/// Ground fill for downward rays (no geo). Dark earth with a soft horizon band.
float3 atmBelowHorizon(float3 viewDir, float3 skyHorizonColor, float nightFactor)
{
    float down = clamp(-viewDir.y, 0.0, 1.0);
    float3 groundDay = float3(0.04, 0.045, 0.035);
    float3 groundNight = float3(0.008, 0.01, 0.014);
    float3 ground = lerp(groundDay, groundNight, nightFactor);
    float horizon = 1.0 - smoothstep(0.0, 0.22, down);
    return lerp(ground, skyHorizonColor, horizon * 0.65);
}

float atmHash13(float3 p)
{
    p = frac(p * 0.1031);
    p += dot(p, p.yzx + 33.33);
    return frac((p.x + p.y) * p.z);
}

float3 atmStarLayer(float3 d, float scale, float threshold, float radius, float brightness, float seed)
{
    float3 cell = floor(d * scale);
    float h = atmHash13(cell + seed);
    if (h < threshold) return float3(0.0, 0.0, 0.0);
    float3 local = frac(d * scale) - 0.5;
    float2 jitter = float2(atmHash13(cell.yzx + seed), atmHash13(cell.zxy - seed)) - 0.5;
    local.xy -= jitter * 0.55;
    float dist = length(local);
    float spark = smoothstep(radius, 0.0, dist);
    float weight = (h - threshold) / max(1.0 - threshold, 1e-4);
    float twinkle = 0.65 + 0.35 * atmHash13(cell.zyx + seed * 1.7);
    float tint = atmHash13(cell.xzy + seed * 2.3);
    float3 color = lerp(float3(0.75, 0.82, 1.0), float3(1.0, 0.92, 0.78), tint);
    return color * (spark * weight * twinkle * brightness);
}

float3 atmProceduralStars(float3 viewDir, float nightFactor, float seed)
{
    if (nightFactor <= 0.001) return float3(0.0, 0.0, 0.0);
    float3 d = normalize(viewDir);
    float above = smoothstep(-0.02, 0.12, d.y);
    if (above <= 1e-3) return float3(0.0, 0.0, 0.0);

    float3 stars =
        atmStarLayer(d, 520.0, 0.955, 0.10, 0.55, seed) +
        atmStarLayer(d, 280.0, 0.978, 0.07, 1.15, seed + 17.0) +
        atmStarLayer(d, 140.0, 0.991, 0.05, 2.4, seed + 41.0);

    return stars * nightFactor * above * 1.35;
}

bool atmAnyBad(float3 v)
{
    return !isfinite(v.x) || !isfinite(v.y) || !isfinite(v.z);
}

#endif

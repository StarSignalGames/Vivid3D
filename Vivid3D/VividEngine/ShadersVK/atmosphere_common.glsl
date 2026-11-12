// Shared Bruneton / Hillaire-style atmosphere helpers (Earth-like defaults).
#ifndef ATMOSPHERE_COMMON_GLSL
#define ATMOSPHERE_COMMON_GLSL

const float PI_ATM = 3.14159265358979323846;

const float ATM_BOTTOM_RADIUS = 6360e3;
const float ATM_TOP_RADIUS    = 6460e3;

const vec3  ATM_RAYLEIGH_SCATTERING = vec3(5.802e-6, 13.558e-6, 33.1e-6);
const float ATM_RAYLEIGH_SCALE_HEIGHT = 8e3;

const float ATM_MIE_SCATTERING = 3.996e-6;
const float ATM_MIE_EXTINCTION = 4.440e-6;
const float ATM_MIE_SCALE_HEIGHT = 1.2e3;
const float ATM_MIE_ANISO = 0.8;

const vec3  ATM_OZONE_ABSORPTION = vec3(0.650e-6, 1.881e-6, 0.085e-6);
const float ATM_OZONE_CENTER = 25e3;
const float ATM_OZONE_WIDTH  = 15e3;

const float ATM_SUN_ANGULAR_RADIUS = 0.012;   // ~0.7° radius
const float ATM_MOON_ANGULAR_RADIUS = 0.018;  // larger than sun for readability at night
const float ATM_SUN_ANGULAR_RADIUS_REAL = 0.004675;
const vec3  ATM_SOLAR_IRRADIANCE = vec3(1.474, 1.8504, 1.91198);

float atmSafeSqrt(float x) { return sqrt(max(x, 0.0)); }

float atmRayleighPhase(float cosTheta) {
    return (3.0 / (16.0 * PI_ATM)) * (1.0 + cosTheta * cosTheta);
}

float atmMiePhase(float cosTheta, float g) {
    float g2 = g * g;
    float num = (1.0 - g2);
    float den = pow(max(1.0 + g2 - 2.0 * g * cosTheta, 1e-4), 1.5);
    return (3.0 / (8.0 * PI_ATM)) * num * (1.0 + cosTheta * cosTheta) / ((2.0 + g2) * den);
}

float atmDistanceToSphere(vec3 p, vec3 d, float radius) {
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

void atmRayAtmosphereBounds(vec3 worldPos, vec3 viewDir, out float tMin, out float tMax) {
    float tTop = atmDistanceToSphere(worldPos, viewDir, ATM_TOP_RADIUS);
    float tBottom = atmDistanceToSphere(worldPos, viewDir, ATM_BOTTOM_RADIUS);
    tMin = 0.0;
    tMax = -1.0;
    if (tTop < 0.0) return;
    if (length(worldPos) < ATM_BOTTOM_RADIUS + 1.0) {
        tMax = tTop;
        return;
    }
    if (tBottom > 0.0) {
        tMax = tBottom;
    } else {
        tMax = tTop;
    }
}

vec3 atmDensity(float height) {
    float h = max(height, 0.0);
    float rayleigh = exp(-h / ATM_RAYLEIGH_SCALE_HEIGHT);
    float mie = exp(-h / ATM_MIE_SCALE_HEIGHT);
    float ozone = max(0.0, 1.0 - abs(h - ATM_OZONE_CENTER) / ATM_OZONE_WIDTH);
    return vec3(rayleigh, mie, ozone);
}

vec3 atmExtinction(vec3 density) {
    return ATM_RAYLEIGH_SCATTERING * density.x
         + vec3(ATM_MIE_EXTINCTION) * density.y
         + ATM_OZONE_ABSORPTION * density.z;
}

vec3 atmScatteringRayleigh(vec3 density) {
    return ATM_RAYLEIGH_SCATTERING * density.x;
}

vec3 atmScatteringMie(vec3 density) {
    return vec3(ATM_MIE_SCATTERING) * density.y;
}

// UV encoding from Hillaire: x = sun zenith, y = height above ground.
vec2 atmTransmittanceUv(float height, float sunCosZenith) {
    float H = atmSafeSqrt(max(ATM_TOP_RADIUS * ATM_TOP_RADIUS - ATM_BOTTOM_RADIUS * ATM_BOTTOM_RADIUS, 0.0));
    float rho = atmSafeSqrt(max(height * height - ATM_BOTTOM_RADIUS * ATM_BOTTOM_RADIUS, 0.0));
    float uY = rho / H;

    float dMin = ATM_TOP_RADIUS - height;
    float dMax = rho + H;
    float d = atmDistanceToSphere(vec3(0.0, height, 0.0), vec3(0.0, sunCosZenith, atmSafeSqrt(max(1.0 - sunCosZenith * sunCosZenith, 0.0))), ATM_TOP_RADIUS);
    float uX = (d - dMin) / max(dMax - dMin, 1e-3);
    return clamp(vec2(uX, uY), vec2(0.0), vec2(1.0));
}

vec2 atmUvToHeightSun(vec2 uv, out float height, out float sunCosZenith) {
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

vec3 atmComputeOpticalDepth(vec3 worldPos, vec3 sunDir, int steps) {
    float tMax = atmDistanceToSphere(worldPos, sunDir, ATM_TOP_RADIUS);
    if (tMax < 0.0) return vec3(1e10);
    float dt = tMax / float(steps);
    vec3 od = vec3(0.0);
    for (int i = 0; i < steps; i++) {
        float t = (float(i) + 0.5) * dt;
        vec3 p = worldPos + sunDir * t;
        float h = length(p) - ATM_BOTTOM_RADIUS;
        od += atmExtinction(atmDensity(h)) * dt;
    }
    return od;
}

vec3 atmTransmittance(vec3 worldPos, vec3 sunDir, int steps) {
    return exp(-atmComputeOpticalDepth(worldPos, sunDir, steps));
}

vec3 atmSampleTransmittanceLUT(sampler2D lut, float height, float sunCosZenith) {
    vec2 uv = atmTransmittanceUv(ATM_BOTTOM_RADIUS + height, sunCosZenith);
    return textureLod(lut, uv, 0.0).rgb;
}

vec3 atmSampleMultiScatterLUT(sampler2D lut, float height, float sunCosZenith) {
    float u = sunCosZenith * 0.5 + 0.5;
    float v = clamp(height / (ATM_TOP_RADIUS - ATM_BOTTOM_RADIUS), 0.0, 1.0);
    return textureLod(lut, vec2(u, v), 0.0).rgb;
}

// Single + multi scatter sky luminance along a view ray from planet surface / near-surface.
vec3 atmSkyLuminance(sampler2D transmittanceLut, sampler2D multiScatterLut, vec3 viewDir, vec3 sunDir, int steps) {
    vec3 worldPos = vec3(0.0, ATM_BOTTOM_RADIUS + 1.0, 0.0);
    float tMin, tMax;
    atmRayAtmosphereBounds(worldPos, viewDir, tMin, tMax);
    if (tMax <= 0.0) return vec3(0.0);

    float cosTheta = dot(viewDir, sunDir);
    float phaseR = atmRayleighPhase(cosTheta);
    float phaseM = atmMiePhase(cosTheta, ATM_MIE_ANISO);

    float dt = tMax / float(steps);
    vec3 luminance = vec3(0.0);
    vec3 throughput = vec3(1.0);

    for (int i = 0; i < steps; i++) {
        float t = (float(i) + 0.5) * dt;
        vec3 p = worldPos + viewDir * t;
        float h = length(p) - ATM_BOTTOM_RADIUS;
        vec3 dens = atmDensity(h);
        vec3 ext = atmExtinction(dens);
        vec3 sampleT = exp(-ext * dt);

        float sunCos = clamp(dot(normalize(p), sunDir), -1.0, 1.0);
        vec3 tSun = atmSampleTransmittanceLUT(transmittanceLut, h, sunCos);
        // Shadowed by planet: if looking into ground from sample toward sun
        float tPlanet = atmDistanceToSphere(p, sunDir, ATM_BOTTOM_RADIUS);
        if (tPlanet > 0.0) tSun = vec3(0.0);

        vec3 scatR = atmScatteringRayleigh(dens);
        vec3 scatM = atmScatteringMie(dens);
        vec3 inscattered = (scatR * phaseR + scatM * phaseM) * tSun * ATM_SOLAR_IRRADIANCE;

        vec3 multi = atmSampleMultiScatterLUT(multiScatterLut, h, sunCos);
        inscattered += multi * (scatR + scatM);

        // Energy-conserving integration of extinction
        vec3 integ = (vec3(1.0) - sampleT) / max(ext, vec3(1e-6));
        luminance += throughput * inscattered * integ;
        throughput *= sampleT;
    }
    return luminance;
}

vec3 atmSunDisc(vec3 viewDir, vec3 sunDir, float intensity) {
    float cosV = clamp(dot(viewDir, sunDir), -1.0, 1.0);
    float ang = acos(cosV);
    float r = ATM_SUN_ANGULAR_RADIUS;
    // Tight disc + narrow limb falloff (no huge soft bloom)
    float disc = 1.0 - smoothstep(r * 0.92, r * 1.08, ang);
    float limb = exp(-max(ang - r * 0.85, 0.0) / max(r * 0.55, 1e-4)) * 0.45;
    float contrib = max(disc, limb * (1.0 - disc));
    if (contrib <= 1e-4) return vec3(0.0);
    return ATM_SOLAR_IRRADIANCE * max(intensity, 0.25) * contrib * 8.0;
}

vec3 atmMoonDisc(vec3 viewDir, vec3 moonDir, float phase, float intensity, vec3 tint) {
    float cosV = clamp(dot(viewDir, moonDir), -1.0, 1.0);
    float ang = acos(cosV);
    float r = ATM_MOON_ANGULAR_RADIUS;
    float disc = 1.0 - smoothstep(r * 0.88, r * 1.1, ang);
    if (disc <= 1e-4) return vec3(0.0);

    // Soft phase: keep a dim unlit side so the full disc reads as a sphere
    vec3 tangent = normalize(cross(moonDir, vec3(0.0, 1.0, 0.0)));
    if (length(tangent) < 1e-3) tangent = vec3(1.0, 0.0, 0.0);
    float side = dot(normalize(viewDir - moonDir * cosV), tangent);
    float phaseShift = phase * 2.0 - 1.0;
    float lit = mix(0.22, 1.0, smoothstep(-0.35, 0.45, side + phaseShift));
    float illum = 0.35 + 0.65 * (0.5 - 0.5 * cos(phase * 6.2831853));
    return tint * max(intensity, 0.55) * disc * lit * illum * 5.0;
}

/// Ground fill for downward rays (no geo). Dark earth with a soft horizon band.
vec3 atmBelowHorizon(vec3 viewDir, vec3 skyHorizonColor, float nightFactor) {
    float down = clamp(-viewDir.y, 0.0, 1.0);
    vec3 groundDay = vec3(0.04, 0.045, 0.035);
    vec3 groundNight = vec3(0.008, 0.01, 0.014);
    vec3 ground = mix(groundDay, groundNight, nightFactor);
    // Near horizon keep a bit of sky color so the seam isn't a hard cut
    float horizon = 1.0 - smoothstep(0.0, 0.22, down);
    return mix(ground, skyHorizonColor, horizon * 0.65);
}

float atmHash13(vec3 p) {
    p = fract(p * 0.1031);
    p += dot(p, p.yzx + 33.33);
    return fract((p.x + p.y) * p.z);
}

vec3 atmStarLayer(vec3 d, float scale, float threshold, float radius, float brightness, float seed) {
    vec3 cell = floor(d * scale);
    float h = atmHash13(cell + seed);
    if (h < threshold) return vec3(0.0);
    vec3 local = fract(d * scale) - 0.5;
    // Jitter star center inside the cell so the grid is less obvious
    vec2 jitter = vec2(atmHash13(cell.yzx + seed), atmHash13(cell.zxy - seed)) - 0.5;
    local.xy -= jitter * 0.55;
    float dist = length(local);
    float spark = smoothstep(radius, 0.0, dist);
    float weight = (h - threshold) / max(1.0 - threshold, 1e-4);
    float twinkle = 0.65 + 0.35 * atmHash13(cell.zyx + seed * 1.7);
    // Slight cool/warm variation
    float tint = atmHash13(cell.xzy + seed * 2.3);
    vec3 color = mix(vec3(0.75, 0.82, 1.0), vec3(1.0, 0.92, 0.78), tint);
    return color * (spark * weight * twinkle * brightness);
}

vec3 atmProceduralStars(vec3 viewDir, float nightFactor, float seed) {
    if (nightFactor <= 0.001) return vec3(0.0);
    vec3 d = normalize(viewDir);
    // Hide stars under the horizon band
    float above = smoothstep(-0.02, 0.12, d.y);
    if (above <= 1e-3) return vec3(0.0);

    // Dense faint field + medium + sparse bright (Milky-ish density without noise blobs)
    vec3 stars =
        atmStarLayer(d, 520.0, 0.955, 0.10, 0.55, seed) +
        atmStarLayer(d, 280.0, 0.978, 0.07, 1.15, seed + 17.0) +
        atmStarLayer(d, 140.0, 0.991, 0.05, 2.4, seed + 41.0);

    return stars * nightFactor * above * 1.35;
}

#endif

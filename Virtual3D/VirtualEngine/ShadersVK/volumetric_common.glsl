// Shared volumetric froxel helpers (included by inject / integrate / skybox-vol)

#include "rt_light.glsl"

const ivec2 FROXEL_GRID_MIN = ivec2(320, 180);
const ivec2 FROXEL_GRID_MAX = ivec2(960, 540);

const float VOLUMETRIC_ABSORPTION = 0.0018;
const float VOLUMETRIC_SCATTERING = 0.012;
const float VOLUMETRIC_EXTINCTION = VOLUMETRIC_ABSORPTION + VOLUMETRIC_SCATTERING;

ivec2 froxelGridXY(vec2 resolution) {
    // Must match VulkanRTManager.ComputeFroxelDimensions (÷2). Prefer imageSize when available.
    return clamp(ivec2((ivec2(resolution) + 1) / 2), FROXEL_GRID_MIN, FROXEL_GRID_MAX);
}

// Radical-inverse Halton (Frostbite / Flax froxel temporal jitter).
float volumetricHalton(uint i, uint base) {
    float f = 1.0;
    float r = 0.0;
    while (i > 0u) {
        f /= float(base);
        r += f * float(i % base);
        i /= base;
    }
    return r;
}

// Same Z jitter for all samples this frame (Hillaire SIGGRAPH 2015).
float volumetricFroxelZJitter(uint frameIndex) {
    return volumetricHalton((frameIndex % 16u) + 1u, 2u);
}

vec3 froxelViewToWorld(mat4 invProj, mat4 invView, vec2 froxelUV, float linearZ) {
    vec2 ndc = vec2(froxelUV.x * 2.0 - 1.0, 1.0 - froxelUV.y * 2.0);
    vec4 viewRay = invProj * vec4(ndc.x, ndc.y, 0.5, 1.0);
    vec3 rayDirView = normalize(viewRay.xyz / viewRay.w);
    vec3 vViewPos = rayDirView * (linearZ / abs(rayDirView.z));
    return (invView * vec4(vViewPos, 1.0)).xyz;
}

float froxelLinearDepthToSliceZ(float linearDepth, float volNear, float volFar) {
    return log(max(linearDepth, volNear) / volNear) / log(volFar / volNear);
}

// Normalized Z in [0,1] for sampler3D lookup from view linear depth.
float linearDepthToFroxelT(float linearDepth, float volNear, float volFar) {
    return clamp(froxelLinearDepthToSliceZ(linearDepth, volNear, volFar), 0.0, 1.0);
}

// View-linear depth range for froxel slice index z.
void froxelSliceLinearDepths(int sliceZ, int froxelGridZ, float volNear, float volFar, out float zNear, out float zFar) {
    float logNear = log(volNear);
    float logFar  = log(volFar);
    float t0 = float(sliceZ) / float(froxelGridZ);
    float t1 = float(sliceZ + 1) / float(froxelGridZ);
    zNear = exp(logNear + t0 * (logFar - logNear));
    zFar  = exp(logNear + t1 * (logFar - logNear));
}

// View-independent scatter falloff from the light — tied to froxel volume extent, not light.Range.
float volumetricDistanceAttenuation(float dist, float volFar) {
    float x = clamp(dist / max(volFar, 0.01), 0.0, 1.0);
    float t = 1.0 - x * x;
    return t * t;
}

// Spot light range falloff — matches deferred_light_clustered.frag (artist Range).
float spotDistanceAttenuation(float dist, float range) {
    float x = clamp(dist / max(range, 0.01), 0.0, 1.0);
    float t = 1.0 - x * x;
    return t * t;
}

// Same surface, or both sky. A large inverse-depth jump is a silhouette:
// that froxel was integrated against the other side and must not bleed.
bool froxelCellMatchesPixel(float pixelRaw, float cellRaw) {
    bool pixelSky = pixelRaw >= 0.999999;
    bool cellSky = cellRaw >= 0.999999;
    if (pixelSky || cellSky)
        return pixelSky == cellSky;
    float a = max(1.0 - pixelRaw, 1e-6);
    float b = max(1.0 - cellRaw, 1e-6);
    float ratio = a > b ? a / b : b / a;
    // Tight match — reject neighboring lit air cells bleeding onto head-on occluders.
    return ratio < 1.25;
}

float froxelLuma(vec4 s) {
    return dot(s.rgb, vec3(0.2126, 0.7152, 0.0722));
}

// Depth-aware 5×5 Gaussian upsample. Smooth cone gradients at full resolution;
// silhouette taps that fail the depth match are dropped (never borrow bright air
// into an occluder / umbra — that flashed full shafts when the camera turns).
vec4 sampleFroxelMatched(sampler3D froxel, sampler2D depthTex, vec2 fragUV, float sliceZ, float pixelRaw) {
    ivec3 grid3 = max(textureSize(froxel, 0), ivec3(1));
    ivec2 grid = grid3.xy;
    vec2 gridF = vec2(grid);
    vec2 tc = fragUV * gridF - 0.5;
    ivec2 base = ivec2(floor(tc));
    vec2 f = tc - vec2(base);
    // Nearest Z slice — linear Z filtering pulls lit post-occluder energy onto the surface.
    float zMax = float(max(grid3.z - 1, 1));
    float z = clamp(floor(sliceZ * zMax + 0.5) / zMax, 0.0, 1.0);

    ivec2 depthSize = textureSize(depthTex, 0);

    vec4 acc = vec4(0.0);
    float wsum = 0.0;
    vec4 darkFallback = vec4(0.0, 0.0, 0.0, 1.0);
    float darkLuma = 1e9;
    bool anyDark = false;

    // Separable-ish Gaussian weights for |offset| 0..2
    float gw[3] = float[3](0.375, 0.25, 0.0625);

    for (int j = -2; j <= 2; j++) {
        for (int i = -2; i <= 2; i++) {
            ivec2 c = base + ivec2(i, j);
            // Clamp (not wrap) — wrap smeared opposite-edge fog across the screen.
            c = clamp(c, ivec2(0), grid - ivec2(1));
            vec2 uv = (vec2(c) + vec2(0.5)) / gridF;

            float wx = gw[min(abs(i), 2)];
            float wy = gw[min(abs(j), 2)];
            // Sub-texel bilinear remnant so the kernel still tracks fragUV continuously.
            float fx = 1.0 - abs((float(i) + 0.5) - f.x);
            float fy = 1.0 - abs((float(j) + 0.5) - f.y);
            fx = clamp(fx, 0.0, 1.0);
            fy = clamp(fy, 0.0, 1.0);
            float w = wx * wy * max(fx * fy, 0.05);

            vec4 s = textureLod(froxel, vec3(uv, z), 0.0);
            float luma = froxelLuma(s);
            if (luma < darkLuma) {
                darkLuma = luma;
                darkFallback = s;
                anyDark = true;
            }

            ivec2 dp = ivec2(clamp(uv, vec2(0.0), vec2(0.999999)) * vec2(depthSize));
            dp = clamp(dp, ivec2(0), depthSize - ivec2(1));
            float cellRaw = texelFetch(depthTex, dp, 0).r;
            if (!froxelCellMatchesPixel(pixelRaw, cellRaw))
                continue;
            acc += s * w;
            wsum += w;
        }
    }
    if (wsum > 1e-4)
        return acc / wsum;

    // No depth-matched tap: prefer the darkest nearby froxel (keeps cube umbras)
    // instead of the previous bright bilinear fallback that flashed full shafts.
    return anyDark ? darkFallback : vec4(0.0, 0.0, 0.0, 1.0);
}


// Shared volumetric froxel helpers (included by inject / integrate / composite)

const ivec2 FROXEL_GRID_MIN = ivec2(320, 180);
const ivec2 FROXEL_GRID_MAX = ivec2(640, 360);

const float VOLUMETRIC_ABSORPTION = 0.0018;
const float VOLUMETRIC_SCATTERING = 0.012;
const float VOLUMETRIC_EXTINCTION = VOLUMETRIC_ABSORPTION + VOLUMETRIC_SCATTERING;
const float PI = 3.14159265359;

ivec2 froxelGridXY(vec2 resolution) {
    return clamp(ivec2(floor(resolution / 4.0 + 0.5)), FROXEL_GRID_MIN, FROXEL_GRID_MAX);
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
    return ratio < 1.8;
}

// Bilinear froxel sample that drops taps whose cell-center depth is a different
// surface. Interior pixels (all four taps match) stay the hardware bilinear.
// Silhouette pixels use only the matching cell, then a 5×5 search.
vec4 sampleFroxelMatched(sampler3D froxel, sampler2D depthTex, vec2 fragUV, float sliceZ, float pixelRaw) {
    ivec2 grid = max(textureSize(froxel, 0).xy, ivec2(1));
    vec2 gridF = vec2(grid);
    vec2 tc = fragUV * gridF - 0.5;
    ivec2 base = ivec2(floor(tc));
    vec2 f = tc - vec2(base);
    float z = clamp(sliceZ, 0.0, 1.0);

    vec4 acc = vec4(0.0);
    float wsum = 0.0;
    vec4 fallback = vec4(0.0);
    float bestW = -1.0;

    for (int j = 0; j < 2; j++) {
        for (int i = 0; i < 2; i++) {
            ivec2 c = base + ivec2(i, j);
            c = (c % grid + grid) % grid;
            vec2 uv = (vec2(c) + 0.5) / gridF;
            float w = (i == 0 ? (1.0 - f.x) : f.x) * (j == 0 ? (1.0 - f.y) : f.y);
            vec4 s = textureLod(froxel, vec3(uv, z), 0.0);
            if (w > bestW) {
                bestW = w;
                fallback = s;
            }
            ivec2 depthSize = textureSize(depthTex, 0);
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

    vec4 found = fallback;
    float bestD = 1e9;
    for (int j = -2; j <= 2; j++) {
        for (int i = -2; i <= 2; i++) {
            ivec2 c = ivec2(round(tc)) + ivec2(i, j);
            c = (c % grid + grid) % grid;
            vec2 uv = (vec2(c) + 0.5) / gridF;
            ivec2 depthSize = textureSize(depthTex, 0);
            ivec2 dp = ivec2(clamp(uv, vec2(0.0), vec2(0.999999)) * vec2(depthSize));
            dp = clamp(dp, ivec2(0), depthSize - ivec2(1));
            float cellRaw = texelFetch(depthTex, dp, 0).r;
            if (!froxelCellMatchesPixel(pixelRaw, cellRaw))
                continue;
            float d = float(i * i + j * j);
            if (d < bestD) {
                bestD = d;
                found = textureLod(froxel, vec3(uv, z), 0.0);
            }
        }
    }
    return found;
}

// L_world: unit vector from sample position toward the light.
// innerCos/outerCos are cos(cone angles) uploaded from CPU (not degrees).
float spotConeAttenuation(vec3 L_world, vec3 lightDirection, float innerCos, float outerCos) {
    float cosAngle = dot(-L_world, lightDirection);
    return clamp((cosAngle - outerCos) / max(innerCos - outerCos, 0.001), 0.0, 1.0);
}

// Must match RTLight struct in C# (layout sequential). Type: 0=Point, 1=Directional, 2=Spot
struct RTLight {
    mat4  ShadowView;
    mat4  ShadowProj;
    vec3  Position;
    float Intensity;
    vec3  Color;
    float Range;
    vec3  Direction;
    int   Type;
    float InnerAngle;   // cos(inner cone) — degrees converted on CPU upload
    float OuterAngle;   // cos(outer cone)
    int   ShadowMapIdx;
    int   IsVolumetric;
    int   HasSpecular;
    float ShadowTexelSizeX;  // 1.0 / shadow_map_width  (offset 196)
    float ShadowTexelSizeY;  // 1.0 / shadow_map_height (offset 200)
    int   Pad2;
    float SourceRadius;      // world units — PCSS / contact-hardening (offset 208)
    float _padRadius0;
    float _padRadius1;
    float _padRadius2;
};

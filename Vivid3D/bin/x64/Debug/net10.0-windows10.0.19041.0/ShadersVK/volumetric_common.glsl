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

// L_world: unit vector from sample position toward the light.
float spotConeAttenuation(vec3 L_world, vec3 lightDirection, float innerAngleDeg, float outerAngleDeg) {
    float cosOuter = cos(outerAngleDeg * (PI / 180.0));
    float cosInner = cos(innerAngleDeg * (PI / 180.0));
    float cosAngle = dot(-L_world, normalize(lightDirection));
    return clamp((cosAngle - cosOuter) / max(cosInner - cosOuter, 0.001), 0.0, 1.0);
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
    float InnerAngle;
    float OuterAngle;
    int   ShadowMapIdx;
    int   IsVolumetric;
    int   HasSpecular;
    float ShadowTexelSizeX;  // 1.0 / shadow_map_width  (offset 196)
    float ShadowTexelSizeY;  // 1.0 / shadow_map_height (offset 200)
    int   Pad2;
};

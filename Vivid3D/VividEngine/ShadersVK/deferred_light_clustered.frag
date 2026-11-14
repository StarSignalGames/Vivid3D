#version 450
#extension GL_GOOGLE_include_directive : require
#extension GL_EXT_nonuniform_qualifier : require
#include "rt_light.glsl"
#include "directional_csm.glsl"
#include "vsm_directional_eval.glsl" // Robust clipmap bias + PCF (layout v10)
#include "point_shadow_sample.glsl"
#include "soft_shadow_pcss.glsl"
layout(location = 0) out vec4 outColor;

float interleaved_gradient_noise(vec2 uv) {
    vec3 magic = vec3(0.06711056, 0.00583715, 52.9829189);
    return fract(magic.z * fract(dot(uv, magic.xy)));
}

struct ClusterLightList {
    uint count;
    uint offset;
};

layout(std430, set = 1, binding = 0) readonly buffer LightBuffer { RTLight lights[]; };
layout(std430, set = 1, binding = 2) readonly buffer LightIndexList { uint indices[]; };
layout(std430, set = 1, binding = 3) readonly buffer ClusterLightListBuffer { ClusterLightList item[]; };

layout(set = 0, binding = 0) uniform sampler2D uGAlbedoRough;
layout(set = 0, binding = 1) uniform sampler2D uGNormalMetallic;
layout(set = 0, binding = 2) uniform sampler2D uGVelocityAO;
layout(set = 0, binding = 3) uniform sampler2D uGDepth;
// Split-sum IBL (Sketchfab / Epic / Filament): diffuse irradiance + roughness-mipped specular + BRDF LUT
layout(set = 0, binding = 4) uniform samplerCube uIrradianceMap;
layout(set = 0, binding = 5) uniform samplerCube uPrefilterMap;
layout(set = 0, binding = 6) uniform sampler2D uBrdfLUT;
layout(set = 0, binding = 7) uniform sampler3D uFroxelVolume;
layout(set = 0, binding = 8) uniform sampler2D uGtao;
// Clear-sky SH L2 (PBR sky). When useSkySh >= 0.5, diffuse uses this instead of uIrradianceMap.
layout(std430, set = 0, binding = 9) readonly buffer SkyShBuffer {
    vec4 coeffs[9];
    float useSkySh;
    float padA;
    float padB;
    float padC;
} skySh;
// Flat ambient term from the scene's directional light (Ambient Color / 255, already 0 when Ambient Lighting is off).
layout(std430, set = 0, binding = 10) readonly buffer AmbientTermBuffer {
    vec4 ambientTerm;
};

layout(push_constant) uniform Constants {
    mat4 uInverseProjection;
    mat4 uView;
    mat4 uInverseView;
    vec3 uCamPos;
    float uNear;
    float uFar;
    // Offset 212: lighting pass stores EnvironmentIntensity (float);
    // cluster cull/volumetric still write LightCount (int) into the same slot.
    layout(offset = 212) float uEnvironmentIntensity;
    vec2 uResolution;
    vec2 uJitter;
    layout(offset = 232) float uVolNear;
    layout(offset = 236) float uVolFar;
    layout(offset = 240) ivec3 uGridSize;
    layout(offset = 252) int uFroxelGridZ;
} push;

// After push so ShadowVsm can read SoftShadowUmbraFloor from bit 24 of uFroxelGridZ.
#define HAS_CLUSTER_PUSH_UMBRA 1
#include "vsm_shadow.glsl"

float SoftUmbraFloorAmount() {
    return ((push.uFroxelGridZ >> 24) & 1) != 0 ? 0.12 : 0.0;
}
float ApplySoftUmbraFloor(float vis) {
    return mix(SoftUmbraFloorAmount(), 1.0, vis);
}

// Set 2, binding 0: Point light cubemap shadow maps
layout(set = 2, binding = 0) uniform samplerCube uShadowMaps[16];
layout(set = 2, binding = 11) uniform samplerCube uShadowMapsStatic[16];
// Set 2, binding 1: Spot / Directional 2D shadow maps
layout(set = 2, binding = 1) uniform sampler2D uShadowMaps2D[16];
// Set 2, binding 8–9: volumetric cloud→ground transmittance cookie
layout(set = 2, binding = 8) uniform sampler2D uCloudShadow;
layout(std140, set = 2, binding = 9) uniform CloudShadowParams {
    vec3 uCloudShadowCenter;
    float uCloudShadowStrength;
    vec3 uCloudShadowHalfExtents;
    float uCloudShadowDeferredStrength;
    vec3 uCloudShadowSunDir;
    float uCloudShadowPad1;
} cloudShadow;
// Set 2, binding 10: Point light RGB transmittance cubemaps (opaque=1,1,1; transparent=tinted T)
layout(set = 2, binding = 10) uniform samplerCube uShadowColorMaps[16];

#include "cloud_shadow_cookie.glsl"

#ifndef VOLUMETRIC_PIXEL_MARCH
#define VOLUMETRIC_PIXEL_MARCH 0
#endif

#if VOLUMETRIC_PIXEL_MARCH
#include "volumetric_common.glsl"
#include "volumetric_scatter.glsl"

// --- Pixel-rate volumetric soft shadows (set 2) --------------------------------
// Froxel inject is unshadowed; this march applies soft PCF at full fragment XY so
// umbras are not quantized to the froxel grid (Hillaire / Unity VolumetricLighting).
float volShadowPoint(vec3 worldPos, RTLight light) {
    if (light.ShadowMapIdx < 0 || light.ShadowMapIdx >= 16) return 1.0;
    float lightFar = max(light.Range, 0.11);
    vec3 toLight = normalize(light.Position - worldPos);
    const float biasWorld = 0.05;
    vec3 biasedPos = worldPos + toLight * biasWorld;
    vec3 fragToLight = biasedPos - light.Position;
    float currentDepth = length(fragToLight) / lightFar;
    vec3 cubeDir = normalize(fragToLight);
    float closestDepth = texture(uShadowMaps[light.ShadowMapIdx], cubeDir).r;
    if (light._padRadius0 > 0.5)
        closestDepth = min(closestDepth, texture(uShadowMapsStatic[light.ShadowMapIdx], cubeDir).r);
    // Undefined cube memory is 0 and would black the light. A real caster stores > 0.
    if (closestDepth <= 0.0)
        closestDepth = 1.0;
    float bias = max(biasWorld / lightFar, 0.0002);
    return (currentDepth - bias > closestDepth) ? 0.0 : 1.0;
}

float volShadow2D(vec3 worldPos, vec3 L_world, RTLight light, vec2 dither, float soft) {
    if (light.ShadowMapIdx < 0 || light.ShadowMapIdx >= 16) return 1.0;
    vec3 toLight = normalize(L_world);
    const float biasWorld = 0.035;
    vec3 biasedPos = worldPos + toLight * biasWorld;
    vec4 lightSpace = light.ShadowProj * light.ShadowView * vec4(biasedPos, 1.0);
    vec3 projCoords = lightSpace.xyz / max(lightSpace.w, 0.00001);
    projCoords.xy = projCoords.xy * 0.5 + 0.5;
    projCoords.z = clamp(projCoords.z, 0.0, 1.0);
    if (projCoords.x < 0.0 || projCoords.x > 1.0 || projCoords.y < 0.0 || projCoords.y > 1.0)
        return 1.0;
    const float spotNear = 0.1;
    float viewDepth = max(abs(lightSpace.w), spotNear);
    float bias = max(0.003 * spotNear / (viewDepth * viewDepth), 1e-6);
    vec2 texel = 1.0 / vec2(textureSize(uShadowMaps2D[light.ShadowMapIdx], 0));
    soft = clamp(soft, 0.0, 1.0);
    float penumbraZ = mix(1e-5, mix(0.0015, 0.012, soft), soft) * (1.0 + viewDepth * 0.015);
    float ang = dither.x * 6.2831853;
    float radius = mix(0.4, 3.0, soft) * (1.0 + soft * dither.y * 0.4);
    int taps = soft < 0.08 ? 1 : (soft < 0.35 ? 4 : 8);
    float shadow = 0.0;
    for (int i = 0; i < taps; i++) {
        float fi = float(i) + 0.5;
        float r = sqrt(fi / float(taps));
        float theta = fi * 2.39996323 + ang;
        vec2 rot = vec2(cos(theta), sin(theta)) * r;
        vec2 uv = projCoords.xy + rot * texel * radius;
        float closest = texture(uShadowMaps2D[light.ShadowMapIdx], uv).r;
        float z = projCoords.z - bias;
        shadow += 1.0 - smoothstep(closest, closest + penumbraZ, z);
    }
    return shadow / float(taps);
}

float volShadowAt(vec3 worldPos, RTLight light, vec2 dither, float soft) {
    if (light.Type == 2) {
        vec3 lightVec = light.Position - worldPos;
        float dist = length(lightVec);
        if (dist < 1e-4) return 1.0;
        return volShadow2D(worldPos, lightVec / dist, light, dither, soft);
    }
    if (light.Type == 0) return volShadowPoint(worldPos, light);
    if (light.Type == 1) return SampleCloudShadowCookie(worldPos);
    return 1.0;
}

float volShadowContrast(float occ, float contrast, float floorOcc) {
    occ = clamp(occ, 0.0, 1.0);
    float t = clamp((contrast - 0.5) / 1.35, 0.0, 1.0);
    float dark = mix(max(floorOcc, 0.38), floorOcc, t);
    float p = mix(1.0, 3.5, t);
    return mix(dark, 1.0, pow(occ, p));
}

// Ray vs sphere. t is distance along a unit ray.
bool volRaySphere(vec3 ro, vec3 rd, vec3 center, float radius, out float tEnter, out float tExit) {
    vec3 oc = ro - center;
    float b = dot(oc, rd);
    float c = dot(oc, oc) - radius * radius;
    float h = b * b - c;
    if (h < 0.0) return false;
    h = sqrt(h);
    tEnter = -b - h;
    tExit = -b + h;
    return tExit > 0.0;
}

// World-space march inside each light's range sphere (Kronnect / Cupisz).
// A camera-ray midpoint test is itself a sphere: it drew a round cutoff on the
// cube and rejected the whole shaft once the camera pulled the midpoint out of
// the light. Step size stays in metres so distance cannot skip the volume.
vec4 marchVolumetricPixelShadowed(vec3 surfaceWorld, int lightCount, float soft) {
    vec3 origin = push.uCamPos;
    vec3 toSurf = surfaceWorld - origin;
    float sceneDist = length(toSurf);
    if (sceneDist < 1e-3 || lightCount <= 0)
        return vec4(0.0, 0.0, 0.0, 1.0);
    vec3 rayDir = toSurf / sceneDist;
    // Keep the last sample in the air in front of the receiver.
    float tSurface = max(sceneDist - 0.05, push.uVolNear + 0.01);

    float t0 = tSurface;
    float t1 = 0.0;
    bool any = false;
    for (int i = 0; i < lightCount; i++) {
        RTLight light = lights[i];
        if (light.IsVolumetric == 0 || light.Type == 1) continue;
        float radius = light.Type == 2 ? max(light.Range, 0.25) : max(push.uVolFar, 0.25);
        float enter, exit;
        if (!volRaySphere(origin, rayDir, light.Position, radius, enter, exit))
            continue;
        enter = max(enter, push.uVolNear);
        exit = min(exit, tSurface);
        if (exit <= enter + 1e-3) continue;
        t0 = min(t0, enter);
        t1 = max(t1, exit);
        any = true;
    }
    if (!any || t1 <= t0 + 1e-3)
        return vec4(0.0, 0.0, 0.0, 1.0);

    soft = max(soft, 0.55);
    const float maxStep = 0.45;
    const int maxSteps = 48;
    float span = t1 - t0;
    int steps = int(clamp(ceil(span / maxStep), 8.0, float(maxSteps)));
    float ds = span / float(steps);
    float jitter = interleaved_gradient_noise(gl_FragCoord.xy);

    vec3 accumLight = vec3(0.0);
    float transmittance = 1.0;
    for (int i = 0; i < maxSteps; i++) {
        if (i >= steps) break;
        float t = t0 + (float(i) + jitter) * ds;
        if (t >= t1) break;
        vec3 worldPos = origin + rayDir * t;
        float bn = interleaved_gradient_noise(gl_FragCoord.xy + vec2(float(i) * 19.0, float(i) * 7.0));
        vec2 dither = vec2(bn, fract(bn * 7.13 + float(i) * 0.11));

        vec3 S = vec3(0.0);
        for (int li = 0; li < lightCount; li++) {
            RTLight light = lights[li];
            if (light.IsVolumetric == 0) continue;
            vec3 contrib = evalVolumetricScatter(worldPos, push.uCamPos, lightCount, push.uVolFar, li);
            if (dot(contrib, contrib) <= 0.0) continue;
            float sh = volShadowAt(worldPos, light, dither, soft);
            sh = volShadowContrast(sh, 1.85, 0.04);
            S += contrib * sh;
        }

        float sigmaT = VOLUMETRIC_EXTINCTION * ds;
        float sliceT = exp(-sigmaT);
        accumLight += S * (1.0 - sliceT) / max(VOLUMETRIC_EXTINCTION, 1e-4) * transmittance;
        transmittance *= sliceT;
        if (transmittance < 0.02) break;
    }
    return vec4(accumLight, transmittance);
}


#endif // VOLUMETRIC_PIXEL_MARCH
mat4 csmSelectMatrix(DirectionalCsmEntry entry, int cascade) {
    if (cascade == 0) return entry.cascadeViewProj0;
    if (cascade == 1) return entry.cascadeViewProj1;
    if (cascade == 2) return entry.cascadeViewProj2;
    return entry.cascadeViewProj3;
}

vec4 csmCascadeParams(DirectionalCsmEntry entry, int cascade) {
    if (cascade == 0) return entry.cascadeParams0;
    if (cascade == 1) return entry.cascadeParams1;
    if (cascade == 2) return entry.cascadeParams2;
    return entry.cascadeParams3;
}

int csmSelectCascade(float viewDepth, DirectionalCsmEntry entry) {
    int count = int(entry.info.z + 0.5);
    count = clamp(count, 1, 4);
    if (count <= 1 || viewDepth <= entry.splits.x) return 0;
    if (count <= 2 || viewDepth <= entry.splits.y) return 1;
    if (count <= 3 || viewDepth <= entry.splits.z) return 2;
    return 3;
}

vec2 csmAtlasOffset(int cascade) {
    return vec2(float(cascade % 2), float(cascade / 2)) * 0.5;
}

bool csmProjectToCascade(int ci, DirectionalCsmEntry entry, vec3 worldPos, out vec2 atlasUv, out float receiverZ) {
    mat4 lightSpaceMat = csmSelectMatrix(entry, ci);
    vec4 lightSpace = lightSpaceMat * vec4(worldPos, 1.0);
    vec3 projCoords = lightSpace.xyz / max(lightSpace.w, 0.00001);
    if (projCoords.z < 0.0 || projCoords.z > 1.0)
        return false;
    projCoords.xy = projCoords.xy * 0.5 + 0.5;
    projCoords.xy = projCoords.xy * entry.info.xy + csmAtlasOffset(ci);
    receiverZ = projCoords.z;

    vec2 tileMin = csmAtlasOffset(ci);
    vec2 tileMax = tileMin + entry.info.xy;
    if (projCoords.x < tileMin.x || projCoords.x > tileMax.x ||
        projCoords.y < tileMin.y || projCoords.y > tileMax.y)
        return false;
    atlasUv = projCoords.xy;
    return true;
}

// Project once per cascade, then PCF-offset UVs inside the tile (same 3×3 filter).
float csmSampleCascade(
    int cascade,
    DirectionalCsmEntry entry,
    RTLight light,
    vec3 samplePos,
    float depthBias,
    out bool cascadeValid)
{
    vec2 atlasUv;
    float receiverZ;
    cascadeValid = csmProjectToCascade(cascade, entry, samplePos, atlasUv, receiverZ);
    if (!cascadeValid)
        return 1.0;

    float centerDepth = texture(uShadowMaps2D[nonuniformEXT(light.ShadowMapIdx)], atlasUv).r;
    return ((receiverZ - depthBias) > centerDepth) ? 0.0 : 1.0;
}

// viewDepth is camera-space |z| of the fragment (hoisted by caller — avoid viewMat * worldPos).
float ShadowDirectionalCsm(vec3 fragWorldPos, vec3 N, vec3 L_world, RTLight light, float viewDepth) {
    if (light.ShadowMapIdx < 0 || light.ShadowMapIdx >= 16) return 1.0;

    DirectionalCsmEntry entry = directionalCsm[light.ShadowMapIdx];
    if (entry.info.w < 0.5) return 1.0;

    int cascade = csmSelectCascade(viewDepth, entry);
    vec4 params = csmCascadeParams(entry, cascade);

    float worldTexel = max(params.x, 1e-4);
    float invDepthRange = max(params.y, 1e-7);
    // params.z = light ShadowBias (world-unit scale; default 0.005 → scale 1).
    // Caps + light-dir offset seal thin walls when the sun mask is scene-wide.
    vec3 sampleOffset;
    float bias;
    CsmComputeReceiverBias(N, L_world, worldTexel, invDepthRange, params.z, sampleOffset, bias);
    vec3 samplePos = fragWorldPos + sampleOffset;

    bool valid;
    float result = csmSampleCascade(cascade, entry, light, samplePos, bias, valid);
    // One-tap test: do not sample the next cascade in the blend band.

    // Far-distance fade: past the shadow range there is no data — fade to lit
    // instead of popping at the last cascade edge.
    float shadowDist = max(entry.splits.w, 1.0);
    result = mix(result, 1.0, smoothstep(shadowDist * 0.9, shadowDist, viewDepth));

    return result;
}

// VSM bindings 2-4 declared in vsm_shadow.glsl

float DistributionGGX(vec3 N, vec3 H, float roughness) {
    float a = roughness * roughness;
    float a2 = a * a;
    float NdotH = max(dot(N, H), 0.0);
    float NdotH2 = NdotH * NdotH;
    float num = a2;
    float denom = (NdotH2 * (a2 - 1.0) + 1.0);
    denom = PI * denom * denom;
    return num / max(denom, 0.0000001);
}

float GeometrySchlickGGX(float NdotX, float k) {
    return NdotX / (NdotX * (1.0 - k) + k);
}

// k = ((roughness+1)^2)/8 — hoist once per pixel; NdotV term shared across lights.
float GeometrySmithNdotL(float geoV, float NdotL, float k) {
    return geoV * GeometrySchlickGGX(NdotL, k);
}

// Fresnel: (1-cosTheta)^5 expanded as c2*c2*c — avoids pow() transcendental
vec3 fresnelSchlick(float cosTheta, vec3 F0) {
    float c = clamp(1.0 - cosTheta, 0.0, 1.0);
    float c2 = c * c;
    return F0 + (1.0 - F0) * (c2 * c2 * c);
}

// Roughness-aware Fresnel for IBL (Epic / LearnOpenGL / Filament)
vec3 fresnelSchlickRoughness(float cosTheta, vec3 F0, float roughness) {
    float c = clamp(1.0 - cosTheta, 0.0, 1.0);
    float c2 = c * c;
    return F0 + (max(vec3(1.0 - roughness), F0) - F0) * (c2 * c2 * c);
}

// Ramamoorthi & Hanrahan irradiance from radiance SH L2 (PBR sky diffuse).
vec3 skyShIrradiance(vec3 n) {
    vec3 L00 = skySh.coeffs[0].rgb;
    vec3 L1_1 = skySh.coeffs[1].rgb;
    vec3 L10 = skySh.coeffs[2].rgb;
    vec3 L11 = skySh.coeffs[3].rgb;
    vec3 L2_2 = skySh.coeffs[4].rgb;
    vec3 L2_1 = skySh.coeffs[5].rgb;
    vec3 L20 = skySh.coeffs[6].rgb;
    vec3 L21 = skySh.coeffs[7].rgb;
    vec3 L22 = skySh.coeffs[8].rgb;

    const float c1 = 0.429043;
    const float c2 = 0.511664;
    const float c3 = 0.743125;
    const float c4 = 0.886227;
    const float c5 = 0.247708;

    float x = n.x, y = n.y, z = n.z;
    return c1 * L22 * (x * x - y * y)
         + c3 * L20 * z * z
         + c4 * L00
         - c5 * L20
         + 2.0 * c1 * (L2_2 * x * y + L21 * x * z + L2_1 * y * z)
         + 2.0 * c2 * (L11 * x + L1_1 * y + L10 * z);
}

vec3 ShadowPoint(vec3 fragWorldPos, vec3 N, vec3 L_world, RTLight light) {
    if (light.ShadowMapIdx < 0 || light.ShadowMapIdx >= 16) return vec3(1.0);

    float invResolution = max(light.ShadowTexelSizeX, 1.0 / 8192.0);
    float range = max(light.Range, 0.01);
    vec3 fromLight = fragWorldPos - light.Position;
    float receiverDistance = length(fromLight);
    if (receiverDistance <= 1e-5 || receiverDistance >= SoftShadowPointCubeFar(range))
        return vec3(1.0);
    int sm = light.ShadowMapIdx;
    // _padRadius0 > 0: static+mover split. _padRadius1 = soft tier. _padRadius2 = ShadowBias (m).
    bool useStatic = light._padRadius0 > 0.5;
    float softTier = clamp(light._padRadius1, 0.0, 3.0);
    float userBias = max(light._padRadius2, 0.0);
    float lightRadius = SoftShadowEffectiveLightRadius(light.SourceRadius, range);
    float opaqueVis = SoftShadowPointCubePcss(
        uShadowMaps[nonuniformEXT(sm)],
        fromLight, range, invResolution, lightRadius, softTier,
        uShadowMapsStatic[nonuniformEXT(sm)], useStatic, userBias, N);
    // Optional soft floor (Tools → Settings → Lighting → Soft Shadow Umbra Floor).
    opaqueVis = ApplySoftUmbraFloor(opaqueVis);
    if (opaqueVis <= 0.001)
        return vec3(0.0);
    // Split cubes keep the color map white. Sampling that 16-bit cube is a full extra fetch.
    if (useStatic)
        return vec3(opaqueVis);

    vec3 dir = PointShadowFaceDir(fromLight / max(receiverDistance, 1e-5), invResolution);
    vec3 T = texture(uShadowColorMaps[nonuniformEXT(sm)], dir).rgb;
    float lum = max(dot(T, vec3(0.2126, 0.7152, 0.0722)), 1e-4);
    vec3 chroma = T / lum;
    float lifted = pow(lum, 0.55);
    T = clamp(mix(vec3(lifted), chroma * max(lifted, 0.35), 0.9), 0.0, 1.5);
    return opaqueVis * T;
}

float Shadow2D(vec3 fragWorldPos, vec3 N, vec3 L_world, RTLight light) {
    if (light.ShadowMapIdx < 0 || light.ShadowMapIdx >= 16) return 1.0;

    // Match shadow_bf_2d.vert / VSM: proj * view (matrices uploaded separately).
    float cosTheta = clamp(dot(N, L_world), 0.0, 1.0);
    vec3 samplePos = fragWorldPos;
    if (light.Type == 2) {
        float lift = mix(0.012, 0.08, 1.0 - cosTheta);
        samplePos += N * lift;
    }
    vec4 lightSpace = light.ShadowProj * light.ShadowView * vec4(samplePos, 1.0);
    vec3 projCoords = lightSpace.xyz / max(lightSpace.w, 0.00001);
    projCoords.xy = projCoords.xy * 0.5 + 0.5;
    projCoords.z = clamp(projCoords.z, 0.0, 1.0);
    if (projCoords.x < 0.0 || projCoords.x > 1.0 || projCoords.y < 0.0 || projCoords.y > 1.0) return 1.0;

    float bias;
    float viewDepth = max(abs(lightSpace.w), 0.1);
    if (light.Type == 2) {
        const float spotNear = 0.1;
        float worldBias = max(0.04 * (1.0 - cosTheta), 0.003);
        bias = max(worldBias * spotNear / (viewDepth * viewDepth), 1e-7);
    } else {
        bias = max(0.002 * (1.0 - cosTheta), 0.0005);
    }
    vec2 texelSize = vec2(light.ShadowTexelSizeX, light.ShadowTexelSizeY);
    float lightRadius = SoftShadowEffectiveLightRadius(light.SourceRadius, max(light.Range, 1.0));
    float softTier = clamp(light._padRadius1, 0.0, 3.0);
    float vis = SoftShadowMap2DPcss(
        uShadowMaps2D[nonuniformEXT(light.ShadowMapIdx)],
        projCoords, bias, texelSize, lightRadius, viewDepth, softTier);
    return ApplySoftUmbraFloor(vis);
}

vec3 ShadowForLight(vec3 fragWorldPos, vec3 N, vec3 L_world, RTLight light, bool isPoint, float viewDepth, float fluxError) {
    if (light.ShadowMapIdx < 0) return vec3(1.0);
    if (light.Pad2 == 1) return vec3(ShadowVsm(fragWorldPos, N, L_world, light));
    // Pad2==3: directional clipmap VSM (active path). Pad2==2: legacy sun-mask CSM.
    // Pad2==3: directional clipmap. Pad2==2: legacy sun-mask CSM.
    if (light.Pad2 == 3)
        return vec3(EvaluateDirectionalVSM(uint(max(light.ShadowMapIdx, 0)), fragWorldPos, N, fluxError));
    if (light.Pad2 == 2) return vec3(ShadowDirectionalCsm(fragWorldPos, N, L_world, light, viewDepth));
    if (isPoint)
        return ShadowPoint(fragWorldPos, N, L_world, light);
    return vec3(Shadow2D(fragWorldPos, N, L_world, light));
}

/// Deferred surface cloud attenuation (separate strength from froxel shafts).
float SampleCloudShadow(vec3 worldPos) {
    return SampleCloudShadowCookieDeferred(worldPos);
}

// InnerAngle/OuterAngle are cos(inner/outer) uploaded from CPU (not degrees).
float SpotAttenuation(vec3 L_world, RTLight light) {
    float cosOuter = light.OuterAngle;
    float cosInner = light.InnerAngle;
    float cosAngle = dot(-L_world, light.Direction);
    return clamp((cosAngle - cosOuter) / max(cosInner - cosOuter, 0.001), 0.0, 1.0);
}

void main()
{
    vec2 shadingRes = max(push.uResolution, vec2(1.0));
    // Avoid per-fragment textureSize() calls for uniform values — derive from push constants instead.
    // When HalfResShading is off (the common path), depth and gbuf both equal shadingRes.
    ivec2 depthSize = ivec2(shadingRes);
    ivec2 gbufSize  = ivec2(shadingRes);
    // Hardware depth is always full-res; G-buffer may be half-res when HalfResResolve is on.
    ivec2 depthCoord = clamp(
        ivec2((gl_FragCoord.xy + 0.5) * vec2(depthSize) / shadingRes - 0.5),
        ivec2(0), depthSize - ivec2(1));
    ivec2 gbufCoord = clamp(
        ivec2((gl_FragCoord.xy + 0.5) * vec2(gbufSize) / shadingRes - 0.5),
        ivec2(0), gbufSize - ivec2(1));
    float fullResX = float(depthSize.x);
    float fullResY = float(depthSize.y);
    // Precompute cluster Z scale once — avoids a second log() per fragment
    float clusterZScale = float(push.uGridSize.z) / log(push.uFar / push.uNear);

    // 8×8 sky-tile early-out (resolve tile-skip / DOOM-style): if all four corners
    // are sky, skip PBR+shadows for the whole tile. Rare false-negatives if geo sits
    // only in the tile interior — same tradeoff as ResolveTileSkip.
    {
        const int kTile = 8;
        ivec2 tileBase = (depthCoord / kTile) * kTile;
        ivec2 dMax = depthSize - ivec2(1);
        bool anyGeo = false;
        for (int i = 0; i < 4 && !anyGeo; ++i) {
            ivec2 c = clamp(
                tileBase + ivec2((i & 1) * (kTile - 1), (i >> 1) * (kTile - 1)),
                ivec2(0), dMax);
            if (texelFetch(uGDepth, c, 0).r < 1.0)
                anyGeo = true;
        }
        if (!anyGeo) {
            outColor = vec4(0.0);
            return;
        }
    }

    float depth = texelFetch(uGDepth, depthCoord, 0).r;
    if (depth >= 1.0) {
        outColor = vec4(0.0);
        return;
    }

    vec2 snc = (vec2(depthCoord) + 0.5) / vec2(fullResX, fullResY) * 2.0 - 1.0;
    snc.y = -snc.y;

    vec4 albedoRough = texelFetch(uGAlbedoRough, gbufCoord, 0);
    vec3 albedo = albedoRough.rgb;
    float roughness = albedoRough.a;

    vec4 normMet = texelFetch(uGNormalMetallic, gbufCoord, 0);
    vec3 N_vs = normalize(normMet.xyz * 2.0 - 1.0);
    float metallic = normMet.a;

    bool isSkeletal  = metallic < 0.0 && metallic > -1.5;
    bool skipLighting = metallic < -1.5;
    if (isSkeletal || skipLighting) metallic = 0.0;

    vec4 velAO = texelFetch(uGVelocityAO, gbufCoord, 0);
    // EncodeSkipEnvCoverage stores sign(coverage): negative = skip IBL, positive = sample.
    // (A prior change used z > 0.5 assuming raw 0/1 packing — that skipped IBL on every
    // normal pixel after encode, leaving GamePlayer hemi-only while DX12 SceneView still
    // sampled baked probes.)
    bool skipEnv = velAO.z < 0.0;
    // z is sign * (1 + this pixel's Flux geometric error). Leaves and full meshes are 0.
    float fluxReceiverError = max(abs(velAO.z) - 1.0, 0.0);

    vec4 clip     = vec4(snc.x, snc.y, depth, 1.0);
    vec4 viewPos  = push.uInverseProjection * clip;
    vec3 vViewPos = viewPos.xyz / max(viewPos.w, 0.00001);
    float zLinear = -vViewPos.z;
    vec3 V_vs     = normalize(-vViewPos + vec3(0.00001));

    vec3 vWorldPos = (push.uInverseView * vec4(vViewPos, 1.0)).xyz;
    vec3 N = normalize((push.uInverseView * vec4(N_vs, 0.0)).xyz);
    vec3 V = normalize((push.uInverseView * vec4(V_vs, 0.0)).xyz);

    vec3 R = reflect(-V, N);

    uint clusterX = uint(clamp((float(depthCoord.x) - push.uJitter.x * fullResX * 0.5) * float(push.uGridSize.x) / fullResX, 0.0, float(push.uGridSize.x - 1)));
    uint clusterY = uint(clamp((float(depthCoord.y) - push.uJitter.y * fullResY * 0.5) * float(push.uGridSize.y) / fullResY, 0.0, float(push.uGridSize.y - 1)));
    float stableZ = max(push.uNear + 0.01, zLinear);
    uint clusterZ = uint(clamp(log(stableZ / push.uNear) * clusterZScale, 0.0, float(push.uGridSize.z - 1)));
    uint clusterIdx = clusterX + clusterY * uint(push.uGridSize.x) + clusterZ * uint(push.uGridSize.x * push.uGridSize.y);

    uint lightCount = min(item[clusterIdx].count, 16u);
    uint listOffset = item[clusterIdx].offset;

    vec3 F0 = mix(vec3(0.04), albedo, metallic);
    vec3 totalLo = vec3(0.0);

    // Per-pixel invariants for the light loop (same math, less ALU).
    float NdotV = max(dot(N_vs, V_vs), 0.0);
    float rPlus1 = roughness + 1.0;
    float geoK = (rPlus1 * rPlus1) / 8.0;
    float geoV = GeometrySchlickGGX(NdotV, geoK);
    float cloudShadow = SampleCloudShadow(vWorldPos);

    for (uint i = 0; i < lightCount; i++) {
        uint lightIdx = indices[listOffset + i];
        RTLight light = lights[lightIdx];

        vec3 radiance  = vec3(0.0);
        vec3 L;
        vec3 L_world;

        if (light.Type == 1) {
            // Direction is unit-length from CPU upload.
            L_world = -light.Direction;
            L = normalize((push.uView * vec4(L_world, 0.0)).xyz);
            // Skip shadow and PBR for backfacing geometry — NdotL will be 0 anyway
            if (dot(N_vs, L) <= 0.0) continue;
            vec3 shadow = ShadowForLight(vWorldPos, N, L_world, light, false, zLinear, fluxReceiverError);
            // Cloud cookies modulate direct sun only (same place as CSM)
            shadow *= cloudShadow;
            radiance = light.Color.rgb * light.Intensity * shadow;

        } else if (light.Type == 2) {
            vec3 toLightVs = (push.uView * vec4(light.Position, 1.0)).xyz - vViewPos;
            float dist = length(toLightVs);
            L = toLightVs / max(dist, 1e-6);

            // Rigid view: world length == view length.
            vec3 toLightW = light.Position - vWorldPos;
            L_world = toLightW / max(dist, 1e-6);

            float range = max(light.Range, 0.01);
            float x = clamp(dist / range, 0.0, 1.0);
            float distAtten = (1.0 - x * x);
            distAtten *= distAtten;
            if (distAtten <= 0.00001) continue;

            float coneAtten = SpotAttenuation(L_world, light);
            if (coneAtten <= 0.0) continue;

            if (dot(N_vs, L) <= 0.0) continue;
            vec3 shadow = ShadowForLight(vWorldPos, N, L_world, light, false, zLinear, fluxReceiverError);
            radiance = light.Color.rgb * light.Intensity * distAtten * coneAtten * shadow;

        } else {
            vec3 toLightVs = (push.uView * vec4(light.Position, 1.0)).xyz - vViewPos;
            float dist = length(toLightVs);
            L = toLightVs / max(dist, 1e-6);

            float range = max(light.Range, 0.01);
            float x = clamp(dist / range, 0.0, 1.0);
            float attenuation = (1.0 - x * x);
            attenuation *= attenuation;
            if (attenuation <= 0.00001) continue;

            if (dot(N_vs, L) <= 0.0) continue;
            // View matrix is rigid — world distance matches view distance.
            vec3 toLightW = light.Position - vWorldPos;
            L_world = toLightW / max(dist, 1e-6);
            vec3 shadow = ShadowForLight(vWorldPos, N, L_world, light, true, zLinear, fluxReceiverError);
            radiance = light.Color.rgb * light.Intensity * attenuation * shadow;
        }

        vec3 H = normalize(V_vs + L);

        float NDF = DistributionGGX(N_vs, H, roughness);
        float NdotL = max(dot(N_vs, L), 0.0);
        float G   = GeometrySmithNdotL(geoV, NdotL, geoK);
        vec3  F   = fresnelSchlick(max(dot(H, V_vs), 0.0), F0);

        vec3  numerator   = NDF * G * F;
        float denominator = 4.0 * NdotV * NdotL + 0.0001;
        vec3  specular    = (light.HasSpecular != 0) ? (numerator / denominator) : vec3(0.0);

        vec3 kS = F;
        vec3 kD = (vec3(1.0) - kS) * (1.0 - metallic);
        totalLo += (kD * albedo / PI + specular) * radiance * NdotL;
    }

    // Material AO preserves authored cavity detail. GTAO adds dynamic, screen-space
    // contact occlusion and is intentionally applied to ambient/IBL only.
    // Use push shading res — avoid per-pixel textureSize() (already known via gbufSize).
    float gtao = texture(uGtao, (vec2(gbufCoord) + 0.5) / vec2(gbufSize)).r;
    float ao = min(velAO.a, 1.0) * gtao;
    metallic = clamp(metallic, 0.0, 1.0);
    roughness = clamp(roughness, 0.04, 1.0);

    // Hemisphere + probe IBL both gated by uEnvironmentIntensity (0 when EnableIBL off).
    // Skybox samples the env cube on its own pass and stays bright without this fill.
    vec3 hemiSky = vec3(0.42, 0.52, 0.72);
    vec3 hemiGnd = vec3(0.10, 0.09, 0.08);
    float hemiT = clamp(N.y * 0.5 + 0.5, 0.0, 1.0);
    vec3 hemiLight = mix(hemiGnd, hemiSky, hemiT);
    vec3 hemiAmb = mix(albedo, F0, metallic) * hemiLight * ao;

    // Split-sum IBL (Epic Karis / Filament): irradiance + prefilter × DFG LUT
    const float kPrefilterMaxLod = 7.0;
    float envIntensity = abs(push.uEnvironmentIntensity);
    bool enableIblProbes = push.uEnvironmentIntensity > 0.0;
    vec3 ambient = hemiAmb * envIntensity;

    if (!skipLighting && !skipEnv && enableIblProbes && envIntensity > 1e-4) {
        // NdotV (world) equals the view-space NdotV computed above: the view matrix is rigid.
        vec3 F_ibl = fresnelSchlickRoughness(NdotV, F0, roughness);

        // Diffuse: SH L2 (PBR sky) or cosine irradiance cube (HDR probes). No Fresnel kD (Filament).
        vec3 irradiance = (skySh.useSkySh >= 0.5)
            ? max(skyShIrradiance(N), vec3(0.0))
            : texture(uIrradianceMap, N).rgb;
        vec3 diffuseIBL = (1.0 - metallic) * irradiance * albedo;

        // Specular: LD × (F0*scale + bias) + Turquin energy compensation on metals
        vec3 prefilteredColor = textureLod(uPrefilterMap, R, roughness * kPrefilterMaxLod).rgb;
        vec2 envBRDF = texture(uBrdfLUT, vec2(NdotV, roughness)).rg;
        vec3 specularIBL = prefilteredColor * (F_ibl * envBRDF.x + envBRDF.y);
        float ec = 1.0 + max(max(F0.x, F0.y), F0.z) * (1.0 / max(envBRDF.y, 1e-3) - 1.0);
        specularIBL *= clamp(ec, 1.0, 4.0);

        vec3 iblAmb = (diffuseIBL + specularIBL) * ao * envIntensity;
        if (dot(iblAmb, iblAmb) > 1e-8)
            ambient = max(iblAmb, hemiAmb * envIntensity * 0.25);
    }

    // Flat ambient term (directional light "Ambient Color"): diffuse fill scaled by albedo and AO.
    // Independent of the IBL/hemisphere gate above; the CPU writes 0 when Ambient Lighting is off.
    if (!skipLighting)
        ambient += ambientTerm.rgb * albedo * (1.0 - metallic) * ao;
    // ambientTerm.w = 1 means "ambient forced OFF" (directional light's Ambient Lighting off, or the scene's only
    // directional light is disabled). Read live from the buffer every frame, so it also wins over a push-constant
    // environment intensity baked into a cached command buffer. Zero-initialised = ambient on (legacy).
    const bool ambientForcedOff = ambientTerm.w > 0.5;
    if (ambientForcedOff)
        ambient = vec3(0.0);

    vec3 volumetricLight = vec3(0.0);
    float transmittance = 1.0;

#if VOLUMETRIC_PIXEL_MARCH
    // Pack: bits0-7 = froxel Z, 8-15 = lightCount, 16-23 = soft*255 (keep bit31 clear)
    int froxelGridZ = push.uFroxelGridZ & 0xFF;
    if (froxelGridZ > 0) {
        int volLightCount = (push.uFroxelGridZ >> 8) & 0xFF;
        float volSoft = float((push.uFroxelGridZ >> 16) & 0xFF) / 255.0;
        vec4 froxelSample = marchVolumetricPixelShadowed(vWorldPos, volLightCount, volSoft);
        volumetricLight = froxelSample.rgb;
        transmittance   = froxelSample.a;
    }
#endif

    vec3 finalColor = volumetricLight;
    if (skipLighting) {
        finalColor = albedo;
    } else {
        // Direct local lighting (diffuse + specular) must not be scaled by camera-path
        // volumetric transmittance — that incorrectly fades highlights with view depth
        // even when the light is farther away than the shaded surface.
        // Ambient/IBL is faded by T for aerial perspective; replace lost energy with
        // sky-colored inscatter so distant surfaces keep the HDR look (was white haze).
        vec3 skyInscatter = vec3(0.0);
        if (!ambientForcedOff && envIntensity > 1e-4 && transmittance < 0.999) {
            vec3 skyDir = normalize(-V);
            if (skySh.useSkySh >= 0.5)
                skyInscatter = max(skyShIrradiance(skyDir), vec3(0.0)) * envIntensity;
            else {
                vec3 probe = texture(uIrradianceMap, skyDir).rgb;
                if (dot(probe, probe) > 1e-8)
                    skyInscatter = probe * envIntensity;
                else {
                    float skyHemiT = clamp(skyDir.y * 0.5 + 0.5, 0.0, 1.0);
                    skyInscatter = mix(hemiGnd, hemiSky, skyHemiT) * envIntensity;
                }
            }
        }
        finalColor += totalLo
            + ambient * transmittance
            + skyInscatter * (1.0 - transmittance);
    }
    outColor = vec4(finalColor, 1.0);
}

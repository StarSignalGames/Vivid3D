// =====================================================================================
// NGS — Vivid3D next-gen shadow system: shared sampling library.
// One contract for all three light types (see C:\GameProjects\new_Shadow_system.txt).
//
//   RTLight.Pad2 == NGS_PAD2 -> RTLight.ShadowMapIdx is an NGS light record index.
//
//   Directional : cached cascades (static array + optional dynamic array), window containment
//                 selection, dithered blend band, fade at the shadow distance.
//   Spot        : one tile in the local static atlas (+ optional tile in the dynamic atlas).
//   Point       : six tiles (cube faces, guard-banded FOV), face picked by the major axis.
//
//   Visibility = static layer * dynamic layer. Every tap is a hardware 2x2 comparison (PCF).
//
// Include after rt_light.glsl. Define NGS_SET before including when the shadow layout is not set 2.
// =====================================================================================
#ifndef NGS_SHADOWS_GLSL
#define NGS_SHADOWS_GLSL

#ifndef NGS_SET
#define NGS_SET 2
#endif

#define NGS_PAD2 4
#define NGS_MAX_LIGHTS 64

#define NGS_TYPE_POINT 0
#define NGS_TYPE_DIRECTIONAL 1
#define NGS_TYPE_SPOT 2

#define NGS_FLAG_SMOOTH 1
#define NGS_FLAG_PCSS 2
#define NGS_FLAG_CONTACT 4

struct NgsTile {
    mat4 viewProj;   // world -> clip (Vulkan 0..1 depth)
    vec4 staticRect; // local: atlas uv offset.xy / scale.zw (z == 0 -> no static content). cascade: (0,0,1,1)
    vec4 dynRect;    // dynamic layer rect, z == 0 -> this tile has no dynamic casters this frame
    vec4 params;     // local  : x tan(half fov incl. guard), y near, z far, w tile size (px)
                     // cascade: x window world size, y depth range (m), z array layer, w resolution (px)
};

struct NgsLight {
    ivec4 info;      // x type, y first tile, z tile count, w flags
    vec4 shape;      // xyz position (local lights), w range
    vec4 filterP;    // x pcf radius (texels), y light size (local: radius m, sun: tan angular radius), z user bias (m), w pcf taps
    vec4 extra;      // directional: x blend band (uv), y shadow distance (m), z fade start (m), w unused
};

layout(set = NGS_SET, binding = 17) uniform sampler2DShadow ngsLocalStaticCmp;
layout(set = NGS_SET, binding = 18) uniform sampler2D ngsLocalStaticRaw;
layout(set = NGS_SET, binding = 19) uniform sampler2DShadow ngsLocalDynCmp;
layout(set = NGS_SET, binding = 20) uniform sampler2DArrayShadow ngsCascadeStaticCmp;
layout(set = NGS_SET, binding = 21) uniform sampler2DArray ngsCascadeStaticRaw;
layout(set = NGS_SET, binding = 22) uniform sampler2DArrayShadow ngsCascadeDynCmp;

layout(std430, set = NGS_SET, binding = 23) readonly buffer NgsData {
    vec4 ngsG0;          // x pcf taps (tier), y blocker taps, z contact steps, w frame index
    vec4 ngsG1;          // x 1/local static atlas, y 1/local dynamic atlas, z 1/cascade static res, w 1/cascade dynamic res
    vec4 ngsG2;          // xyz camera position, w contact shadow length (m)
    vec4 ngsG3;          // x light record count, y tier (0 Ultra..3 Low), z contact thickness (m), w unused
    mat4 ngsCamViewProj; // camera view-projection (no jitter) for screen-space contact shadows
    NgsLight ngsLights[NGS_MAX_LIGHTS];
    NgsTile ngsTiles[];
};

// ------------------------------------------------------------------------------------
// Noise / kernels
// ------------------------------------------------------------------------------------
float ngsIgn(vec2 p) {
    return fract(52.9829189 * fract(dot(p, vec2(0.06711056, 0.00583715))));
}

// Vogel (golden-angle) disk point i of n, rotated by phi. Radius in [0,1].
vec2 ngsVogel(int i, int n, float phi) {
    float r = sqrt((float(i) + 0.5) / float(n));
    float t = float(i) * 2.39996323 + phi;
    return vec2(cos(t), sin(t)) * r;
}

float ngsLinearizePersp(float z01, float n, float f) {
    return n * f / max(f - z01 * (f - n), 1e-6);
}

// ------------------------------------------------------------------------------------
// Layer taps (static * dynamic). uvLocal is in tile space [0,1].
// ------------------------------------------------------------------------------------
float ngsLocalTap(NgsTile t, vec2 uvLocal, vec2 clampLo, vec2 clampHi, float z) {
    vec2 uv = clamp(uvLocal, clampLo, clampHi);
    float v = 1.0;
    if (t.staticRect.z > 0.0)
        v = texture(ngsLocalStaticCmp, vec3(t.staticRect.xy + uv * t.staticRect.zw, z));
    if (t.dynRect.z > 0.0)
        v *= texture(ngsLocalDynCmp, vec3(t.dynRect.xy + uv * t.dynRect.zw, z));
    return v;
}

float ngsCascadeTap(NgsTile t, vec2 uv, vec2 clampLo, vec2 clampHi, float z) {
    uv = clamp(uv, clampLo, clampHi);
    float layer = t.params.z;
    float v = texture(ngsCascadeStaticCmp, vec4(uv, layer, z));
    if (t.dynRect.z > 0.0)
        v *= texture(ngsCascadeDynCmp, vec4(uv, layer, z));
    return v;
}

// ------------------------------------------------------------------------------------
// Local lights (spot / point)
// ------------------------------------------------------------------------------------
int ngsPointFace(vec3 d) {
    vec3 a = abs(d);
    if (a.x >= a.y && a.x >= a.z) return d.x >= 0.0 ? 0 : 1;
    if (a.y >= a.z) return d.y >= 0.0 ? 2 : 3;
    return d.z >= 0.0 ? 4 : 5;
}

int ngsLocalTileIndex(NgsLight L, vec3 P) {
    if (L.info.x == NGS_TYPE_POINT)
        return L.info.y + ngsPointFace(P - L.shape.xyz);
    return L.info.y;
}

// Full-quality local light visibility.
float ngsLocalShadow(NgsLight L, vec3 P, vec3 N, vec2 fragCoord, bool fast) {
    vec3 toLight = L.shape.xyz - P;
    float dist = length(toLight);
    if (dist <= 1e-4) return 1.0;
    vec3 Ldir = toLight / dist;

    int ti = ngsLocalTileIndex(L, P);
    NgsTile t = ngsTiles[ti];
    if (t.staticRect.z <= 0.0 && t.dynRect.z <= 0.0) return 1.0; // empty face / tile

    float tileSize = max(t.params.w, 1.0);
    float tanHalf = max(t.params.x, 1e-4);
    // World size of one shadow texel at the receiver distance (perspective).
    float texelWorld = 2.0 * dist * tanHalf / tileSize;

    // Normal offset (scaled by the texel footprint and the grazing angle) + light-ward push.
    float NdotL = clamp(dot(N, Ldir), 0.0, 1.0);
    float sinT = sqrt(max(1.0 - NdotL * NdotL, 0.0));
    vec3 offs = N * texelWorld * (0.6 + 1.4 * sinT) + Ldir * (texelWorld * 0.5 + L.filterP.z);
    if (fast) offs = Ldir * (texelWorld * 2.0 + L.filterP.z);
    vec4 clip = t.viewProj * vec4(P + offs, 1.0);
    if (clip.w <= 1e-5) return 1.0;
    vec3 ndc = clip.xyz / clip.w;
    vec2 uv = ndc.xy * 0.5 + 0.5;
    float z = ndc.z;
    if (z >= 1.0) return 1.0;
    if (any(lessThan(uv, vec2(0.0))) || any(greaterThan(uv, vec2(1.0)))) return 1.0;

    float halfTexel = 0.5 / tileSize;
    vec2 lo = vec2(halfTexel);
    vec2 hi = vec2(1.0 - halfTexel);

    if (fast || (L.info.w & NGS_FLAG_SMOOTH) == 0)
        return ngsLocalTap(t, uv, lo, hi, z);

    int taps = int(L.filterP.w + 0.5);
    float radiusUv = L.filterP.x / tileSize;

    // PCSS contact hardening: average blocker depth from the static raw layer.
    if ((L.info.w & NGS_FLAG_PCSS) != 0 && L.filterP.y > 0.0 && t.staticRect.z > 0.0) {
        int bTaps = int(ngsG0.y + 0.5);
        float searchUv = clamp(L.filterP.y / max(2.0 * dist * tanHalf, 1e-4), radiusUv, 24.0 / tileSize);
        float phiB = ngsIgn(fragCoord + 17.0) * 6.2831853;
        float sum = 0.0;
        float cnt = 0.0;
        for (int i = 0; i < bTaps; i++) {
            vec2 suv = clamp(uv + ngsVogel(i, bTaps, phiB) * searchUv, lo, hi);
            float d = textureLod(ngsLocalStaticRaw, t.staticRect.xy + suv * t.staticRect.zw, 0.0).r;
            if (d < z) { sum += d; cnt += 1.0; }
        }
        if (cnt > 0.0) {
            float dB = ngsLinearizePersp(sum / cnt, t.params.y, t.params.z);
            float dR = ngsLinearizePersp(z, t.params.y, t.params.z);
            float penWorld = max(dR - dB, 0.0) * L.filterP.y / max(dB, 1e-3);
            float penUv = penWorld / max(2.0 * dR * tanHalf, 1e-4);
            radiusUv = clamp(max(radiusUv, penUv), radiusUv, 32.0 / tileSize);
        }
    }

    float phi = ngsIgn(fragCoord) * 6.2831853;
    float vis = 0.0;
    for (int i = 0; i < taps; i++)
        vis += ngsLocalTap(t, uv + ngsVogel(i, taps, phi) * radiusUv, lo, hi, z);
    return vis / float(max(taps, 1));
}

// ------------------------------------------------------------------------------------
// Directional cascades
// ------------------------------------------------------------------------------------
float ngsCascadeEval(NgsLight L, NgsTile t, vec3 P, vec3 N, vec3 Ldir, vec2 fragCoord, bool fast) {
    float res = max(t.params.w, 1.0);
    float windowWorld = max(t.params.x, 1e-3);
    float texelWorld = windowWorld / res;
    float NdotL = clamp(dot(N, Ldir), 0.0, 1.0);
    float sinT = sqrt(max(1.0 - NdotL * NdotL, 0.0));
    vec3 offs = N * texelWorld * (0.8 + 1.6 * sinT) + Ldir * (texelWorld * 0.6 + L.filterP.z);
    if (fast) offs = Ldir * (texelWorld * 2.0 + L.filterP.z);
    vec4 clip = t.viewProj * vec4(P + offs, 1.0);
    vec3 ndc = clip.xyz / max(clip.w, 1e-6);
    vec2 uv = ndc.xy * 0.5 + 0.5;
    float z = clamp(ndc.z, 0.0, 1.0);

    float halfTexel = 0.5 / res;
    vec2 lo = vec2(halfTexel);
    vec2 hi = vec2(1.0 - halfTexel);
    if (fast || (L.info.w & NGS_FLAG_SMOOTH) == 0)
        return ngsCascadeTap(t, uv, lo, hi, z);

    int taps = int(L.filterP.w + 0.5);
    float radiusUv = L.filterP.x / res;

    if ((L.info.w & NGS_FLAG_PCSS) != 0 && L.filterP.y > 0.0) {
        int bTaps = int(ngsG0.y + 0.5);
        float depthRange = max(t.params.y, 1.0);
        // Search radius: what a blocker 8 m above the receiver would spread to.
        float searchUv = clamp(8.0 * L.filterP.y / windowWorld, radiusUv, 24.0 / res);
        float phiB = ngsIgn(fragCoord + 31.0) * 6.2831853;
        float sum = 0.0;
        float cnt = 0.0;
        for (int i = 0; i < bTaps; i++) {
            vec2 suv = clamp(uv + ngsVogel(i, bTaps, phiB) * searchUv, lo, hi);
            float d = textureLod(ngsCascadeStaticRaw, vec3(suv, t.params.z), 0.0).r;
            if (d < z) { sum += d; cnt += 1.0; }
        }
        if (cnt > 0.0) {
            float dzWorld = max(z - sum / cnt, 0.0) * depthRange;
            float penUv = dzWorld * L.filterP.y / windowWorld;
            radiusUv = clamp(max(radiusUv, penUv), radiusUv, 32.0 / res);
        }
    }

    float phi = ngsIgn(fragCoord) * 6.2831853;
    float vis = 0.0;
    for (int i = 0; i < taps; i++)
        vis += ngsCascadeTap(t, uv + ngsVogel(i, taps, phi) * radiusUv, lo, hi, z);
    return vis / float(max(taps, 1));
}

// Returns the uv of P in cascade tile t (no bias) — used for window containment.
vec2 ngsCascadeUv(NgsTile t, vec3 P) {
    vec4 clip = t.viewProj * vec4(P, 1.0);
    return (clip.xy / max(clip.w, 1e-6)) * 0.5 + 0.5;
}

float ngsDirectionalShadow(NgsLight L, vec3 P, vec3 N, vec3 Ldir, vec2 fragCoord, bool fast) {
    int count = L.info.z;
    if (count <= 0) return 1.0;
    float camDist = length(P - ngsG2.xyz);
    float shadowDist = L.extra.y;
    if (camDist >= shadowDist) return 1.0;

    int first = L.info.y;
    float band = L.extra.x;
    float noise = ngsIgn(fragCoord + 7.0);
    for (int c = 0; c < count; c++) {
        NgsTile t = ngsTiles[first + c];
        float res = max(t.params.w, 1.0);
        // Keep the base PCF kernel inside the window (wider PCSS taps clamp to the edge).
        float margin = (L.filterP.x + 4.0) / res;
        vec2 uv = ngsCascadeUv(t, P);
        float edge = min(min(uv.x, uv.y), min(1.0 - uv.x, 1.0 - uv.y));
        if (edge < margin) continue;
        int use = c;
        if (c + 1 < count && band > 0.0 && edge < margin + band) {
            float w = (edge - margin) / band;
            if (noise > w) use = c + 1;
        }
        float vis = ngsCascadeEval(L, ngsTiles[first + use], P, N, Ldir, fragCoord, fast);
        float fadeStart = L.extra.z;
        if (camDist > fadeStart)
            vis = mix(vis, 1.0, clamp((camDist - fadeStart) / max(shadowDist - fadeStart, 1e-3), 0.0, 1.0));
        return vis;
    }
    return 1.0;
}

// ------------------------------------------------------------------------------------
// Public API
// ------------------------------------------------------------------------------------
bool NgsIsLight(RTLight light) {
    return light.Pad2 == NGS_PAD2 && light.ShadowMapIdx >= 0 && light.ShadowMapIdx < NGS_MAX_LIGHTS;
}

// Full quality. P world position, N world normal, fragCoord for noise rotation.
float NgsShadowRecord(int rec, vec3 P, vec3 N, vec3 Ldir, vec2 fragCoord) {
    if (rec < 0 || rec >= NGS_MAX_LIGHTS) return 1.0;
    NgsLight L = ngsLights[rec];
    if (L.info.z <= 0) return 1.0;
    if (L.info.x == NGS_TYPE_DIRECTIONAL)
        return ngsDirectionalShadow(L, P, N, Ldir, fragCoord, false);
    return ngsLocalShadow(L, P, N, fragCoord, false);
}

// One hardware PCF tap, no normal needed (volumetrics, shafts).
float NgsShadowRecordFast(int rec, vec3 P, vec3 Ldir) {
    if (rec < 0 || rec >= NGS_MAX_LIGHTS) return 1.0;
    NgsLight L = ngsLights[rec];
    if (L.info.z <= 0) return 1.0;
    if (L.info.x == NGS_TYPE_DIRECTIONAL)
        return ngsDirectionalShadow(L, P, Ldir, Ldir, vec2(0.0), true);
    return ngsLocalShadow(L, P, Ldir, vec2(0.0), true);
}

// L_world: unit vector from P toward the light.
float NgsShadow(RTLight light, vec3 P, vec3 N, vec3 L_world, vec2 fragCoord) {
    if (!NgsIsLight(light)) return 1.0;
    return NgsShadowRecord(light.ShadowMapIdx, P, N, L_world, fragCoord);
}

float NgsShadowFast(RTLight light, vec3 P) {
    if (!NgsIsLight(light)) return 1.0;
    vec3 Ldir = light.Type == 1 ? -light.Direction : normalize(light.Position - P);
    return NgsShadowRecordFast(light.ShadowMapIdx, P, Ldir);
}

// Screen-space contact shadow (Bend-style short march). depthTex = hardware depth (0..1),
// near/far = camera planes. Returns 1 = lit. Cheap: steps from ngsG0.z, length ngsG2.w.
float NgsContactShadow(RTLight light, vec3 P, vec3 L_world, vec2 fragCoord, sampler2D depthTex, vec2 depthRes, float camNear, float camFar) {
    if (!NgsIsLight(light)) return 1.0;
    NgsLight L = ngsLights[light.ShadowMapIdx];
    if ((L.info.w & NGS_FLAG_CONTACT) == 0) return 1.0;
    int steps = int(ngsG0.z + 0.5);
    if (steps <= 0) return 1.0;
    float len = ngsG2.w;
    float thickness = ngsG3.z;
    float jitter = ngsIgn(fragCoord + 53.0);
    vec3 stepV = L_world * (len / float(steps));
    vec3 pos = P + L_world * 0.01 + stepV * jitter;
    for (int i = 0; i < steps; i++) {
        pos += stepV;
        vec4 clip = ngsCamViewProj * vec4(pos, 1.0);
        if (clip.w <= 1e-4) break;
        vec3 ndc = clip.xyz / clip.w;
        vec2 suv = vec2(ndc.x * 0.5 + 0.5, 0.5 - ndc.y * 0.5);
        if (any(lessThan(suv, vec2(0.0))) || any(greaterThan(suv, vec2(1.0)))) break;
        ivec2 px = clamp(ivec2(suv * depthRes), ivec2(0), ivec2(depthRes) - 1);
        float sceneZ = texelFetch(depthTex, px, 0).r;
        if (sceneZ >= 1.0) continue;
        float sceneLin = ngsLinearizePersp(sceneZ, camNear, camFar);
        float rayLin = clip.w;
        float diff = rayLin - sceneLin;
        if (diff > 0.02 && diff < thickness) {
            // Fade by march distance so the contact edge stays soft.
            return mix(0.0, 1.0, float(i) / float(steps));
        }
    }
    return 1.0;
}

#endif

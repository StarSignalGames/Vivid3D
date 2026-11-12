// Closest-hit helpers that read `push` from rt_push.glsl. Do NOT put #version here.
// Included after RTLight. Type 1 is directional (no range), type 2 is a spot.
// Inner/outer angles are already cosines.

float rtDirectLight(RTLight light, vec3 worldPos, out vec3 L, out float dist)
{
    if (light.type == 1) {
        vec3 dir = light.direction;
        if (dot(dir, dir) < 1e-8)
            dir = vec3(0.0, -1.0, 0.0);
        L = normalize(-dir);
        dist = 10000.0;
        return 1.0;
    }
    vec3 toL = light.position - worldPos;
    dist = length(toL);
    L = toL / max(dist, 1e-4);
    float range = max(light.range, 0.01);
    float x = dist / range;
    float atten = (x < 1.0) ? (1.0 - x * x) * (1.0 - x * x) : 0.0;
    if (light.type == 2) {
        float spot = dot(-L, normalize(light.direction));
        float denom = max(light.innerAngle - light.outerAngle, 0.001);
        atten *= clamp((spot - light.outerAngle) / denom, 0.0, 1.0);
    }
    return atten;
}

// World-space TBN for normal maps from triangle positions + UVs (cotangent frame).
// Vertex tangents are unreliable on spheres / mirrored UV islands.
mat3 rtBuildWorldTBN(vec3 worldNormal, vec3 p0, vec3 p1, vec3 p2, vec2 uv0, vec2 uv1, vec2 uv2)
{
    vec3 dp1 = p1 - p0;
    vec3 dp2 = p2 - p0;
    vec2 duv1 = uv1 - uv0;
    vec2 duv2 = uv2 - uv0;
    vec3 modelT = dp1 * duv2.y - dp2 * duv1.y;
    vec3 modelB = dp2 * duv1.x - dp1 * duv2.x;
    vec3 worldT;
    vec3 worldB;
    if (length(modelT) > 1e-6 && length(modelB) > 1e-6) {
        worldT = normalize(gl_ObjectToWorldEXT * vec4(modelT, 0.0));
        worldB = normalize(gl_ObjectToWorldEXT * vec4(modelB, 0.0));
    } else {
        worldT = normalize(gl_ObjectToWorldEXT * vec4(1.0, 0.0, 0.0, 0.0));
        worldB = normalize(cross(worldNormal, worldT));
    }
    return mat3(worldT, worldB, worldNormal);
}

// Interleaved gradient noise. Frame decorrelation only when temporal is accumulating;
// Raw Noisy (no history) keeps a stable per-pixel sample so the grain does not sparkle.
vec2 rtGlossyXi()
{
    vec2 pix = vec2(gl_LaunchIDEXT.xy);
    float frame = (push.enableTemporal != 0) ? float(push.frameIndex) : 0.0;
    const vec3 magic = vec3(0.06711056, 0.00583715, 52.9829189);
    float n0 = fract(magic.z * fract(dot(pix + frame * vec2(47.0, 17.0), magic.xy)));
    float n1 = fract(magic.z * fract(dot(pix + frame * vec2(19.0, 67.0) + 3.17, magic.yx)));
    return vec2(n0, n1);
}

vec3 rtSampleGGXHalf(vec3 N, float alpha, vec2 xi)
{
    float a2 = max(alpha * alpha, 1e-6);
    float phi = 6.28318530718 * xi.x;
    float cosTheta = sqrt((1.0 - xi.y) / (1.0 + (a2 - 1.0) * xi.y));
    float sinTheta = sqrt(max(0.0, 1.0 - cosTheta * cosTheta));
    vec3 H = vec3(cos(phi) * sinTheta, sin(phi) * sinTheta, cosTheta);
    vec3 t = normalize(abs(N.y) < 0.999 ? cross(N, vec3(0.0, 1.0, 0.0)) : cross(N, vec3(1.0, 0.0, 0.0)));
    vec3 b = cross(N, t);
    return normalize(t * H.x + b * H.y + N * H.z);
}

vec3 rtSoftReflectionDir(vec3 V, vec3 N, float roughness)
{
    vec3 R = reflect(-V, N);
    // Softness 0 is a perfect mirror (previous engine default). Above that, sample a GGX
    // lobe around the microsurface so temporal/spatial filters integrate a blur — not a smear.
    if (push.reflectionSoftness < 0.002)
        return R;
    float alpha = clamp(max(roughness, 0.04) * push.reflectionSoftness, 0.0, 1.0);
    vec3 H = rtSampleGGXHalf(N, alpha, rtGlossyXi());
    vec3 L = reflect(-V, H);
    if (dot(L, N) <= 1e-4)
        return R;
    return normalize(L);
}

void rtApplyMaterialOverrides(inout float metallic, inout float roughness)
{
    metallic = clamp(metallic * push.metallicScale + push.metallicBias, 0.0, 1.0);
    roughness = clamp(roughness * push.roughnessScale + push.roughnessBias, 0.0, 1.0);
}

float rtLightingRoughness(float roughness)
{
    return max(roughness, 0.04);
}

bool rtTexOk(int idx)
{
    return idx >= 0 && idx < 1024;
}

// Closest-hit has no screen-space derivatives — bare texture() samples mip 0 and
// aliases (grainy grass). Approximate a cone LOD from hit distance + texture size.
float rtTextureLod(sampler2D tex)
{
    float hitDist = max(gl_HitTEXT, 0.05);
    ivec2 sz = textureSize(tex, 0);
    float texDim = float(max(max(sz.x, sz.y), 1));
    float coneWidth = hitDist * 0.0035;
    return clamp(log2(max(coneWidth * texDim, 1.0)), 0.0, 12.0);
}

vec4 rtSample2D(sampler2D tex, vec2 uv)
{
    return textureLod(tex, uv, rtTextureLod(tex));
}

int rtLightLimit()
{
    return clamp(push.lightCount, 0, 16);
}

// enableShadows bit0 = shadow rays, bit1 = lights past the CPU pair still add light.
int rtShadeLightCount()
{
    int n = rtLightLimit();
    if ((push.enableShadows & 2) == 0)
        n = min(n, 2);
    return n;
}

bool rtShadowRaysOn()
{
    return (push.enableShadows & 1) != 0;
}

// 1 = occluded. Same flags as before: first hit, opaque, skip closest-hit.
// Lights 0 and 1 are the shadow pair chosen on the CPU (sun, then closest locals).
float rtOcclusion(vec3 worldPos, vec3 N, vec3 L, float dist)
{
    shadowPayload = 1.0;
    float bias = max(push.shadowRayBias, 0.0001);
    traceRayEXT(topLevelAS, gl_RayFlagsTerminateOnFirstHitEXT | gl_RayFlagsOpaqueEXT | gl_RayFlagsSkipClosestHitShaderEXT, 0x03, 0, 0, 1, worldPos + N * bias, 0.001, L, max(dist - bias, 0.001), 1);
    return (shadowPayload > 0.5) ? 1.0 : 0.0;
}

vec3 rtEnvironmentLighting(vec3 N, vec3 V, vec3 albedo, float metallic, float roughness, float ao, vec3 F0)
{
    // Intensity 0 still executed textureLod. A cube that IBL replaces mid-frame TDRs the GPU.
    if (push.envIntensity <= 0.0)
        return vec3(0.0);
    float lod = clamp(roughness * 6.0, 0.0, 8.0);
    vec3 R = reflect(-V, N);
    vec3 irradiance = textureLod(uEnvMap, N, 6.0).rgb;
    vec3 specEnv = textureLod(uEnvMap, R, lod).rgb;
    vec3 kS = fresnelSchlick(max(dot(N, V), 0.0), F0);
    vec3 kD = (vec3(1.0) - kS) * (1.0 - metallic);
    return (kD * albedo * irradiance + kS * specEnv) * ao * push.envIntensity;
}

void rtFinishPayload(vec3 litColor, vec3 N, vec3 albedo, float roughness, float metallic, float alpha, vec3 worldPos, vec3 V, vec3 F0, bool unlit)
{
    payloadIn.color = litColor * alpha;
    if (payloadIn.depth == 0) {
        vec3 camForward = normalize((push.invView * vec4(0, 0, -1, 0)).xyz);
        payloadIn.hitT = abs(dot(worldPos - push.camPos.xyz, camForward));
    }
    payloadIn.normal = N;
    payloadIn.albedo = albedo;
    payloadIn.roughness = roughness;

    if (alpha < 0.99) {
        payloadIn.nextOrigin = worldPos + gl_WorldRayDirectionEXT * max(push.shadowRayBias, 0.001);
        payloadIn.nextDir = gl_WorldRayDirectionEXT;
        payloadIn.attenuation = vec3(1.0 - alpha) * push.indirectScale;
        payloadIn.stop = 0;
    } else if (!unlit && push.enableReflections != 0 && payloadIn.depth < max(push.bounceCount, 1)
               && (metallic > push.reflectionMetallicMin
                   || (push.enableDielectricReflections != 0 && roughness < 0.75))) {
        payloadIn.nextOrigin = worldPos + N * max(push.shadowRayBias, 0.001);
        payloadIn.nextDir = rtSoftReflectionDir(V, N, roughness);
        vec3 F_refl = fresnelSchlick(max(dot(N, V), 0.0), F0);
        payloadIn.attenuation = max(F_refl, vec3(0.25)) * (1.0 - roughness) * push.indirectScale;
        payloadIn.stop = 0;
    } else {
        payloadIn.stop = 1;
    }
}

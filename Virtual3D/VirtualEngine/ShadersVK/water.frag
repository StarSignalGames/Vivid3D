#version 450

layout(location = 0) in vec3 vWorldPos;
layout(location = 1) in vec3 vNormal;
layout(location = 2) in mat3 vTBN;
layout(location = 5) in vec4 vClip;
layout(location = 6) in vec4 vReflectClip;

layout(location = 0) out vec4 FragColor;

// Binding 0 = lit HDR scene grab (refraction). Binding 1 = planar reflection frame.
layout(set = 0, binding = 0) uniform sampler2D uRefractionMap;
layout(set = 0, binding = 1) uniform sampler2D uReflectionMap;
layout(set = 0, binding = 2) uniform sampler2D uNormalMap;
layout(set = 0, binding = 3) uniform samplerCube uPrefilterMap;
layout(set = 0, binding = 4) uniform sampler2D uBrdfLut;
layout(set = 0, binding = 5) uniform sampler2D uSceneDepth; // linear eye-Z (abs view Z)

layout(push_constant) uniform Constants {
    mat4 uModel;
    mat4 uViewProj;
    mat4 uReflectViewProj;
    vec4 uCamPosTime;
    vec4 uAlbedo;
    vec4 uParams;
    vec4 uAbsorptionEnv;
} push;

vec3 fresnelSchlick(float cosTheta, vec3 F0)
{
    return F0 + (1.0 - F0) * pow(clamp(1.0 - cosTheta, 0.0, 1.0), 5.0);
}

vec3 blendRnm(vec3 n1, vec3 n2)
{
    n1.z += 1.0;
    n2.xy *= -1.0;
    return n1 * dot(n1, n2) / max(n1.z, 1e-4) - n2;
}

bool HasUsableNormalMap(vec3 nm)
{
    if (dot(nm, nm) < 0.05)
        return false;
    vec3 flatN = nm - vec3(0.5, 0.5, 1.0);
    return dot(flatN, flatN) > 0.002;
}

vec2 ClipToUv(vec4 clip)
{
    vec2 ndc = clip.xy / max(clip.w, 1e-5);
    return vec2(ndc.x * 0.5 + 0.5, 0.5 - ndc.y * 0.5);
}

float Luma(vec3 c)
{
    return dot(c, vec3(0.299, 0.587, 0.114));
}

void main()
{
    vec3 camPos = push.uCamPosTime.xyz;
    float time = push.uCamPosTime.w;
    float roughness = clamp(push.uParams.y, 0.04, 1.0);
    float refractStr = max(push.uParams.z, 0.04);
    float depthFade = max(push.uParams.w, 0.2);
    vec3 absorption = push.uAbsorptionEnv.xyz;
    bool hasEnv = push.uAbsorptionEnv.w > 0.5;
    vec3 waterTint = push.uAlbedo.rgb;

    vec3 V = normalize(camPos - vWorldPos);
    float dist = length(camPos - vWorldPos);

    float uvScale = max(push.uAlbedo.w, 0.02);
    vec2 uv1 = vWorldPos.xz * vec2(uvScale) + time * vec2(0.05, 0.04);
    vec2 uv2 = vWorldPos.xz * vec2(uvScale * 0.67) + time * vec2(-0.03, -0.02);
    vec3 nm1s = texture(uNormalMap, uv1).rgb;
    vec3 N;
    if (HasUsableNormalMap(nm1s))
    {
        vec3 nm1 = nm1s * 2.0 - 1.0;
        vec3 nm2 = texture(uNormalMap, uv2).rgb * 2.0 - 1.0;
        float distFactor = clamp(1.0 - (dist / 120.0), 0.25, 1.0);
        float normalStrength = 0.45 * distFactor;
        nm1.xy *= normalStrength;
        nm2.xy *= normalStrength;
        N = normalize(vTBN * blendRnm(nm1, nm2));
    }
    else
    {
        N = normalize(vNormal);
        if (length(N) < 0.01)
            N = vec3(0.0, 1.0, 0.0);
    }
    if (dot(N, V) < 0.0)
        N = -N;

    float NdotV = max(dot(N, V), 0.0);
    vec3 F0 = vec3(0.02);
    vec3 F = fresnelSchlick(NdotV, F0);

    vec2 screenUV = clamp(ClipToUv(vClip), vec2(0.002), vec2(0.998));

    // --- REFRACTION: lit HDR grab; depth-reject warps that hit foreground ---
    float warp = refractStr * 0.5;
    vec2 refractUV = clamp(screenUV + N.xz * warp, vec2(0.002), vec2(0.998));
    vec3 refrCenter = textureLod(uRefractionMap, screenUV, 0.0).rgb;
    vec3 refrWarped = textureLod(uRefractionMap, refractUV, 0.0).rgb;

    // Scene linear depth is abs(view-space Z). Camera distance is a close stand-in for
    // rejection (extra view matrix would blow the 256B push limit).
    float waterZ = dist;
    float dCenter = textureLod(uSceneDepth, screenUV, 0.0).r;
    float dWarp = textureLod(uSceneDepth, refractUV, 0.0).r;

    vec3 refractionColor = refrWarped;
    // Warp hit geometry in front of the water plane (pillar edge) — do not refract it in.
    if (dWarp < waterZ - 0.2)
        refractionColor = refrCenter;
    else if (dWarp + 0.15 < dCenter && dWarp < waterZ + 2.0)
        refractionColor = refrCenter;
    else if (Luma(refrWarped) + 0.05 < Luma(refrCenter) * 0.4)
        refractionColor = refrCenter;
    else if (Luma(refrWarped) > Luma(refrCenter) + 0.4 && dWarp < waterZ + 3.0)
        refractionColor = mix(refrCenter, refrWarped, 0.12);

    float absorbW = clamp(exp(-max(dist * 0.007, (1.0 - NdotV) * 0.35) * depthFade), 0.25, 1.0);
    vec3 deepColor = absorption;
    vec3 refractedFinal = mix(deepColor, refractionColor * mix(vec3(1.0), waterTint * 1.1, 0.25), absorbW);

    // --- REFLECTION: projective UVs from the mirrored camera that rendered the RT ---
    vec2 reflectCenter = clamp(ClipToUv(vReflectClip), vec2(0.002), vec2(0.998));
    vec2 reflectUV = clamp(reflectCenter + N.xz * (warp * 0.28), vec2(0.002), vec2(0.998));
    vec3 reflCenter = textureLod(uReflectionMap, reflectCenter, 0.0).rgb;
    vec3 reflWarped = textureLod(uReflectionMap, reflectUV, 0.0).rgb;
    vec3 planarReflection = reflWarped;
    if (Luma(reflWarped) > Luma(reflCenter) + 0.12 && Luma(reflCenter) < 0.4)
        planarReflection = reflCenter;

    vec3 ibl = deepColor * 0.45;
    if (hasEnv)
    {
        vec3 Renv = reflect(-V, N);
        ibl = textureLod(uPrefilterMap, Renv, roughness * 5.0).rgb;
        vec2 envBRDF = texture(uBrdfLut, vec2(NdotV, roughness)).rg;
        ibl *= (F * envBRDF.x + envBRDF.y);
        ibl = ibl / (ibl + vec3(1.0)) * 0.65;
    }

    float reflectionWeight = clamp(F.x * 2.1, 0.12, 0.92);
    vec3 reflectionFinal = mix(ibl, planarReflection, reflectionWeight);

    float fresnel = clamp(F.x * 1.5, 0.06, 0.68);
    fresnel *= mix(1.0, 0.4, smoothstep(100.0, 320.0, dist));

    vec3 finalColor = mix(refractedFinal, reflectionFinal, fresnel);
    finalColor = mix(finalColor, mix(deepColor * 0.85, ibl * 0.25, 0.2),
                     smoothstep(90.0, 360.0, dist) * 0.4);

    FragColor = vec4(finalColor, 1.0);
}

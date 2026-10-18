#version 450

layout(location = 0) in vec3 vWorldPos;
layout(location = 1) in vec3 vNormal;
layout(location = 2) in mat3 vTBN;
layout(location = 5) in vec4 vClip;
layout(location = 6) in vec4 vReflectClip;

layout(location = 0) out vec4 FragColor;
layout(location = 1) out float OutLinearDepth;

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
    float depthFade = max(push.uParams.w, 0.2);
    vec3 absorption = push.uAbsorptionEnv.xyz;
    // AbsorptionEnv.w: 0 = no IBL, 1 = planar+env, 2 = RT water+env.
    bool hasEnv = push.uAbsorptionEnv.w > 0.5;
    bool isRtWater = push.uAbsorptionEnv.w > 1.5;
    vec3 waterTint = push.uAlbedo.rgb;

    vec3 V = normalize(camPos - vWorldPos);
    float dist = length(camPos - vWorldPos);

    float uvScale = max(push.uAlbedo.w, 0.02);
    vec2 uv1 = vWorldPos.xz * vec2(uvScale) + time * vec2(0.05, 0.04);
    vec2 uv2 = vWorldPos.xz * vec2(uvScale * 0.67) + time * vec2(-0.03, -0.02);
    // LOD from distance only. Screen derivatives stretch the waves into streaks
    // as soon as the view gets a little lower over the water.
    float normalLod = clamp(log2(max(dist, 1.0) * uvScale) - 1.0, 0.0, 5.0);
    vec3 nm1s = textureLod(uNormalMap, uv1, normalLod).rgb;
    vec3 N;
    if (HasUsableNormalMap(nm1s))
    {
        vec3 nm1 = nm1s * 2.0 - 1.0;
        vec3 nm2 = textureLod(uNormalMap, uv2, normalLod).rgb * 2.0 - 1.0;
        float normalStrength = 0.45;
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

    // Standard projective water lookup: divide the unperturbed clip coordinate
    // by w once, then perturb that UV. Scale smoothly by eye depth so nearby
    // ripples are larger without a content- or pixel-dependent branch.
    vec2 screenUV = clamp(ClipToUv(vClip), vec2(0.002), vec2(0.998));
    float eyeDepth = max(abs(vClip.w), 1.0);
    float perspectiveScale = clamp(10.0 / eyeDepth, 0.18, 1.0);
    // RT already bends rays with normals — keep only a light UV ripple (or none at range)
    // so we do not double-warp and reintroduce sparkle.
    float rtRippleScale = isRtWater ? mix(0.35, 0.08, smoothstep(20.0, 100.0, dist)) : 1.0;
    vec2 waveOffset = N.xz * (0.018 * perspectiveScale * rtRippleScale);
    vec2 refractUV = clamp(screenUV + waveOffset, vec2(0.002), vec2(0.998));
    vec4 refractedSample = textureLod(uRefractionMap, refractUV, 0.0);

    float absorbW = clamp(exp(-max(dist * 0.007, (1.0 - NdotV) * 0.35) * depthFade), 0.25, 1.0);
    vec3 deepColor = absorption;
    // Direct refraction clears alpha to zero and writes one only where below-water
    // geometry was actually drawn. No main-scene depth reconstruction is involved.
    vec3 refractionColor = mix(deepColor, refractedSample.rgb, clamp(refractedSample.a, 0.0, 1.0));
    vec3 refractedFinal = mix(deepColor, refractionColor * mix(vec3(1.0), waterTint * 1.1, 0.25), absorbW);

    // A point on the mirror plane occupies the same screen pixel in the real and
    // reflected cameras. The same wave offset distorts the planar image.
    // RT: wider 3x3 + higher LOD to denoise 1-spp TraceRay sparkle and half-res upsample.
    vec2 reflectUV = clamp(screenUV + waveOffset, vec2(0.002), vec2(0.998));
    vec2 reflectTexel = 1.0 / vec2(textureSize(uReflectionMap, 0));
    // Half-res maps already make each texel larger in screen space; soft LOD hides stairs.
    float reflectLod = isRtWater ? 1.1 : 0.25;
    vec4 planarSample;
    if (isRtWater)
    {
        vec4 acc = vec4(0.0);
        float wSum = 0.0;
        for (int oy = -1; oy <= 1; oy++)
        {
            for (int ox = -1; ox <= 1; ox++)
            {
                float w = (ox == 0 && oy == 0) ? 2.0 : 1.0;
                acc += textureLod(uReflectionMap, reflectUV + reflectTexel * vec2(float(ox), float(oy)), reflectLod) * w;
                wSum += w;
            }
        }
        planarSample = acc / max(wSum, 1.0);
        // Soft-knee HDR after the spatial filter (1-spp TraceRay fireflies).
        float luma = max(Luma(planarSample.rgb), 1e-4);
        float soft = luma / (1.0 + max(luma - 3.5, 0.0) * 0.4);
        planarSample.rgb *= soft / luma;
    }
    else
    {
        planarSample =
            (textureLod(uReflectionMap, reflectUV + reflectTexel * vec2(-0.5, -0.5), reflectLod) +
             textureLod(uReflectionMap, reflectUV + reflectTexel * vec2( 0.5, -0.5), reflectLod) +
             textureLod(uReflectionMap, reflectUV + reflectTexel * vec2(-0.5,  0.5), reflectLod) +
             textureLod(uReflectionMap, reflectUV + reflectTexel * vec2( 0.5,  0.5), reflectLod)) * 0.25;
    }

    // Same environment reflection as the backup: the wave normal bends the sky,
    // which is the blue ripple. A flat tint is not.
    vec3 ibl = deepColor * 0.45;
    if (hasEnv)
    {
        vec3 Renv = reflect(-V, N);
        ibl = textureLod(uPrefilterMap, Renv, roughness * 5.0).rgb;
        vec2 envBRDF = texture(uBrdfLut, vec2(NdotV, roughness)).rg;
        ibl *= (F * envBRDF.x + envBRDF.y);
        ibl = ibl / (ibl + vec3(1.0)) * 0.65;
    }

    // Direct planar geometry carries an explicit coverage mask in alpha. Empty
    // pixels use the stable environment reflection; geometry uses the planar map.
    float planarCoverage = clamp(planarSample.a, 0.0, 1.0);
    float reflectionWeight = planarCoverage * clamp(0.82 + F.x * 0.14, 0.82, 0.96);
    vec3 reflectionFinal = mix(ibl, planarSample.rgb, reflectionWeight);

    float fresnel = clamp(F.x * 1.8, 0.42, 0.82);
    fresnel *= mix(1.0, 0.4, smoothstep(100.0, 320.0, dist));

    vec3 finalColor = mix(refractedFinal, reflectionFinal, fresnel);
    finalColor = mix(finalColor, mix(deepColor * 0.85, ibl * 0.25, 0.2),
                     smoothstep(90.0, 360.0, dist) * 0.4);

    FragColor = vec4(finalColor, 1.0);
    // Eye-space |Z| via clip.w (same as vis resolve / grid overlay). Hybrid compose
    // depth-tests Full RT against this so water is not wiped, and RT can still win
    // over sky (clear depth 10000).
    OutLinearDepth = max(abs(vClip.w), 0.01);
}

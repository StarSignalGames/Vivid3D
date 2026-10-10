#version 460
#extension GL_GOOGLE_include_directive : require
#extension GL_EXT_ray_tracing : require
#extension GL_EXT_shader_explicit_arithmetic_types_int64 : require

struct HitPayload {
    vec3 color;
    float hitT;
    vec3 normal;
    float roughness;
    vec3 albedo;
    vec3 attenuation;
    int depth;
    int stop;
    vec3 nextOrigin;
    vec3 nextDir;
    int lastParticleIdx;
};

layout(location = 0) rayPayloadInEXT HitPayload payload;

layout(set = 0, binding = 12) uniform samplerCube uEnvMap;

#include "rt_push.glsl"

void main()
{
    // Cubemap sky reflections (CubeMap environment) — independent of PBR/IBL EnvIntensity.
    // enableSkyboxReflections is a packed flag int; sky is bit0 only.
    if ((push.enableSkyboxReflections & 1) != 0)
        payload.color = textureLod(uEnvMap, gl_WorldRayDirectionEXT, 0.0).rgb;
    else if (push.envIntensity > 0.0)
        payload.color = textureLod(uEnvMap, gl_WorldRayDirectionEXT, 0.0).rgb * push.envIntensity;
    else
        payload.color = vec3(0.0);
    // rgba16f-safe miss sentinel (matches raster linear-depth clear / hybrid_compose).
    payload.hitT = 10000.0;
    payload.stop = 1;
}

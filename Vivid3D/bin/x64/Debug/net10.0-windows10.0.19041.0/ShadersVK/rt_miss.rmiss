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
    payload.color = textureLod(uEnvMap, gl_WorldRayDirectionEXT, 0.0).rgb * push.envIntensity;
    payload.hitT = 1e6;
    payload.stop = 1;
}

#version 460
#extension GL_EXT_ray_tracing : require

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
};

layout(location = 0) rayPayloadInEXT HitPayload payload;

layout(set = 0, binding = 12) uniform samplerCube uEnvMap;

void main()
{
    payload.color = textureLod(uEnvMap, gl_WorldRayDirectionEXT, 0.0).rgb;
    payload.hitT = 1e6;
    payload.stop = 1;
}

#version 460
#extension GL_EXT_ray_tracing : require

struct HitPayload {
    vec3 color;
    vec3 nextOrigin;
    vec3 nextDir;
    vec3 attenuation;
    int depth;
    int stop;
    float hitT;
    float rasterDistance;
    int useRaster;
    vec3 normal;
    vec3 albedo;
    float roughness;
};

layout(location = 0) rayPayloadInEXT HitPayload payload;

void main()
{
    payload.useRaster = 1;
    payload.color = vec3(0.0); // Black sky
    payload.stop = 1;
}

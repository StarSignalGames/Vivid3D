#version 460
#extension GL_GOOGLE_include_directive : require
#extension GL_EXT_ray_tracing : require
#extension GL_EXT_nonuniform_qualifier : require
#extension GL_EXT_scalar_block_layout : require
#extension GL_EXT_shader_explicit_arithmetic_types_int64 : require
#extension GL_EXT_buffer_reference : require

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

layout(location = 0) rayPayloadInEXT HitPayload payloadIn;
hitAttributeEXT vec2 attribs;

struct Vertex {
    float posX, posY, posZ;
    uint normal;
    float uvX, uvY;
    uint tangent;
    uint color;
    uint boneIndices[4];
    float boneWeights[4];
};

struct GeometryInfo {
    uint64_t vertexAddress;
    uint64_t indexAddress;
    int materialIdx;
    int boneOffset;
    int indexCount;
    int _pad0;
};

layout(buffer_reference, scalar) buffer Vertices { Vertex v[]; };
layout(buffer_reference, scalar) buffer GeometryBuffer { GeometryInfo geometries[]; };

layout(set = 1, binding = 0) uniform sampler2D textures[];

#include "rt_push.glsl"

vec3 getPos(Vertex v) { return vec3(v.posX, v.posY, v.posZ); }

vec4 unpackColorRgba(uint p)
{
    return vec4(
        float(p & 0xFFu) / 255.0,
        float((p >> 8u) & 0xFFu) / 255.0,
        float((p >> 16u) & 0xFFu) / 255.0,
        float((p >> 24u) & 0xFFu) / 255.0);
}

void basisFaceViewDir(vec3 viewDir, out vec3 right, out vec3 up)
{
    vec3 vd = normalize(viewDir);
    vec3 upRef = (abs(vd.y) > 0.99) ? vec3(1.0, 0.0, 0.0) : vec3(0.0, 1.0, 0.0);
    right = normalize(cross(upRef, vd));
    up = cross(vd, right);
}

float proxyExitT(vec3 rayOrigin, vec3 rayDir, vec3 center, float proxyHalf)
{
    vec3 invDir = 1.0 / rayDir;
    vec3 t0 = (center - vec3(proxyHalf) - rayOrigin) * invDir;
    vec3 t1 = (center + vec3(proxyHalf) - rayOrigin) * invDir;
    vec3 tmin = min(t0, t1);
    vec3 tmax = max(t0, t1);
    float tEnter = max(max(tmin.x, tmin.y), tmin.z);
    float tExit = min(min(tmax.x, tmax.y), tmax.z);
    if (tExit < tEnter)
        tExit = tEnter;
    return max(tExit, gl_HitTEXT) + 0.001;
}

float billboardPlaneT(vec3 rayOrigin, vec3 rayDir, vec3 center, vec3 viewDir)
{
    float denom = dot(rayDir, viewDir);
    if (abs(denom) < 1e-5)
        return gl_HitTEXT;
    float tPlane = dot(center - rayOrigin, viewDir) / denom;
    return (tPlane > 0.0) ? tPlane : gl_HitTEXT;
}

void continueRay(vec3 rayOrigin, vec3 rayDir, float tAdvance)
{
    payloadIn.nextOrigin = rayOrigin + rayDir * tAdvance;
    payloadIn.nextDir = rayDir;
    payloadIn.attenuation = vec3(1.0);
    payloadIn.stop = 0;
}

void main()
{
    GeometryBuffer gBuf = GeometryBuffer(push.geometryBufferAddress);
    GeometryInfo geo = gBuf.geometries[gl_InstanceCustomIndexEXT];
    Vertices vBuf = Vertices(geo.vertexAddress);

    uint particleIdx = gl_PrimitiveID / 12u;
    uint base = particleIdx * 8u;
    Vertex meta = vBuf.v[base + 0u];

    vec3 center = vec3(0.0);
    for (uint i = 0u; i < 8u; ++i)
        center += getPos(vBuf.v[base + i]);
    center *= 0.125;

    float size = max(meta.uvX, 1e-4);
    float proxyHalf = max(meta.uvY, size);

    vec3 rayOrigin = gl_WorldRayOriginEXT;
    vec3 rayDir = gl_WorldRayDirectionEXT;
    vec3 viewDir = normalize(-rayDir);

    int pIdx = int(particleIdx);
    bool rehitSameProxy = (payloadIn.lastParticleIdx == pIdx);

    if (rehitSameProxy)
    {
        payloadIn.color = vec3(0.0);
        payloadIn.lastParticleIdx = pIdx;
        continueRay(rayOrigin, rayDir, proxyExitT(rayOrigin, rayDir, center, proxyHalf));
        return;
    }

    vec3 right;
    vec3 up;
    basisFaceViewDir(viewDir, right, up);

    float tPlane = billboardPlaneT(rayOrigin, rayDir, center, viewDir);
    vec3 planeHit = rayOrigin + rayDir * tPlane;
    vec2 uv = vec2(dot(planeHit - center, right), dot(planeHit - center, up)) / size + 0.5;

    payloadIn.lastParticleIdx = pIdx;

    if (any(lessThan(uv, vec2(0.0))) || any(greaterThan(uv, vec2(1.0))))
    {
        payloadIn.color = vec3(0.0);
        continueRay(rayOrigin, rayDir, max(gl_HitTEXT + 0.002, tPlane + 0.002));
        return;
    }

    vec4 vColor = unpackColorRgba(meta.color);
    uint texIdx = meta.tangent;

    vec4 tex = vec4(1.0);
    if (texIdx < 1024u)
        tex = texture(textures[nonuniformEXT(texIdx)], uv);

    vec3 texRgb = tex.rgb;
    if (dot(texRgb, texRgb) < 1e-6)
        texRgb = vec3(1.0);

    vec3 rgb = vColor.rgb * texRgb;
    float alpha = vColor.a * tex.a;

    if (alpha < 1e-4)
    {
        payloadIn.color = vec3(0.0);
        continueRay(rayOrigin, rayDir, max(gl_HitTEXT + 0.002, tPlane + 0.002));
        return;
    }

    payloadIn.color = rgb * alpha;
    payloadIn.normal = viewDir;
    payloadIn.albedo = rgb;
    payloadIn.roughness = 1.0;
    continueRay(rayOrigin, rayDir, max(gl_HitTEXT + 0.002, tPlane + 0.002));
}

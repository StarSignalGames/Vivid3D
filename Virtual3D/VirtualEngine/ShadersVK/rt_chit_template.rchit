#version 460
#extension GL_GOOGLE_include_directive : require
// Custom closest-hit template for both PBR (Raytracer) and Simple (Raytracer) graphs.
// Scene RT push constants (rt_push.glsl) apply after [USER_GRAPH_CODE]:
// roughness/metallic scale+bias, soft reflections, shadows, env intensity, bounces.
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
layout(location = 1) rayPayloadEXT float shadowPayload;
hitAttributeEXT vec2 attribs;

// MUST MATCH RTVertex in C# exactly (64 bytes)
struct Vertex {
    float posX, posY, posZ;
    uint normal;
    float uvX, uvY;
    uint tangent;
    uint color;
    uint boneIndices[4];
    float boneWeights[4];
};

vec3 getPos(Vertex v) { return vec3(v.posX, v.posY, v.posZ); }
vec2 getUV(Vertex v) { return vec2(v.uvX, v.uvY); }

struct GeometryInfo {
    uint64_t vertexAddress;
    uint64_t indexAddress;
    int materialIdx;
    int boneOffset;
    int indexCount;
    int vertexCount;
};

struct MaterialData {
    vec4 albedoColor;
    vec3 emissiveColor;
    float metallic;
    float roughness;
    float ao;
    float heightScale;
    int albedoMapIdx;
    int normalMapIdx;
    int metallicMapIdx;
    int roughnessMapIdx;
    int aoMapIdx;
    int flags;
    int emissiveMapIdx;
    int heightMapIdx;
    int lightmapMapIdx;
};

layout(set = 0, binding = 0) uniform accelerationStructureEXT topLevelAS;
layout(set = 1, binding = 0) uniform sampler2D textures[];
layout(set = 0, binding = 12) uniform samplerCube uEnvMap;

// MUST match RTLight in C# exactly (224 bytes, scalar layout)
// Type: 0=Point, 1=Directional, 2=Spot
struct RTLight {
    mat4  shadowView;   // 64
    mat4  shadowProj;   // 64
    vec3  position;     // 12
    float intensity;    // 4
    vec3  color;        // 12
    float range;        // 4
    vec3  direction;    // 12
    int   type;         // 4
    float innerAngle;   // 4
    float outerAngle;   // 4
    int   shadowMapIdx; // 4
    int   isVolumetric; // 4
    int   hasSpecular;      // 192
    float shadowTexelX;     // 196
    float shadowTexelY;     // 200
    int   pad2;             // 204
    float sourceRadius;     // 208
    float padR1;
    float padR2;
    float padR3;
};

#include "rt_push.glsl"

layout(buffer_reference, scalar) buffer Vertices { Vertex v[]; };
layout(buffer_reference, scalar) buffer Indices { uint i[]; };
layout(buffer_reference, scalar) buffer MaterialBuffer { MaterialData materials[]; };
layout(buffer_reference, scalar) buffer GeometryBuffer { GeometryInfo geometries[]; };
layout(buffer_reference, scalar) buffer LightBuffer { RTLight lights[]; };

vec3 unpackNormal(uint p) {
    return vec3(float(p & 0x3FFu) / 1023.0 * 2.0 - 1.0, float((p >> 10u) & 0x3FFu) / 1023.0 * 2.0 - 1.0, float((p >> 20u) & 0x3FFu) / 1023.0 * 2.0 - 1.0);
}

vec3 unpackColor(uint p) {
    return vec3(float(p & 0xFFu) / 255.0, float((p >> 8u) & 0xFFu) / 255.0, float((p >> 16u) & 0xFFu) / 255.0);
}

const float PI = 3.14159265359;

vec3 fresnelSchlick(float cosTheta, vec3 F0) { return F0 + (1.0 - F0) * pow(clamp(1.0 - cosTheta, 0.0, 1.0), 5.0); }
float DistributionGGX(vec3 N, vec3 H, float roughness) { float a = roughness*roughness; float a2 = a*a; float NdotH = max(dot(N, H), 0.0); float NdotH2 = NdotH*NdotH; float num = a2; float denom = (NdotH2 * (a2 - 1.0) + 1.0); denom = PI * denom * denom; return num / denom; }
float GeometrySchlickGGX(float NdotV, float roughness) { float r = (roughness + 1.0); float k = (r*r) / 8.0; float num = NdotV; float denom = NdotV * (1.0 - k) + k; return num / denom; }
float GeometrySmith(vec3 N, vec3 V, vec3 L, float roughness) { float NdotV = max(dot(N, V), 0.0); float NdotL = max(dot(N, L), 0.0); float ggx2 = GeometrySchlickGGX(NdotV, roughness); float ggx1 = GeometrySchlickGGX(NdotL, roughness); return ggx1 * ggx2; }

#include "rt_chit_util.glsl"

// [USER_GRAPH_UNIFORMS]

// [USER_GRAPH_FUNCTIONS]

void main() {
    if (push.geometryCount <= 0 || gl_InstanceCustomIndexEXT >= uint(push.geometryCount))
    {
        payloadIn.stop = 1;
        payloadIn.hitT = 1e6;
        payloadIn.color = vec3(0.0);
        return;
    }

    GeometryBuffer gBuf = GeometryBuffer(push.geometryBufferAddress);
    GeometryInfo geo = gBuf.geometries[gl_InstanceCustomIndexEXT];
    if (geo.vertexAddress == 0ul || geo.indexAddress == 0ul || geo.materialIdx < 0)
    {
        payloadIn.stop = 1;
        payloadIn.hitT = 1e6;
        payloadIn.color = vec3(0.0);
        return;
    }

    uint vCount = uint(max(geo.vertexCount, 0));
    uint iCount = uint(max(geo.indexCount, 0));
    if (vCount == 0u || gl_PrimitiveID * 3u + 2u >= iCount)
    {
        payloadIn.stop = 1;
        payloadIn.hitT = 1e6;
        payloadIn.color = vec3(0.0);
        return;
    }

    Indices iBuf = Indices(geo.indexAddress);
    uvec3 ind = uvec3(iBuf.i[gl_PrimitiveID * 3 + 0], iBuf.i[gl_PrimitiveID * 3 + 1], iBuf.i[gl_PrimitiveID * 3 + 2]);
    if (ind.x >= vCount || ind.y >= vCount || ind.z >= vCount)
    {
        payloadIn.stop = 1;
        payloadIn.hitT = 1e6;
        payloadIn.color = vec3(0.0);
        return;
    }
    vec3 barycentricCoords = vec3(1.0f - attribs.x - attribs.y, attribs.x, attribs.y);
    Vertices vBuf = Vertices(geo.vertexAddress);
    Vertex v0 = vBuf.v[ind.x];
    Vertex v1 = vBuf.v[ind.y];
    Vertex v2 = vBuf.v[ind.z];
    vec3 worldPos = gl_WorldRayOriginEXT + gl_WorldRayDirectionEXT * gl_HitTEXT;
    vec3 normal = unpackNormal(v0.normal) * barycentricCoords.x + unpackNormal(v1.normal) * barycentricCoords.y + unpackNormal(v2.normal) * barycentricCoords.z;
    vec3 worldNormal = normalize(mat3(gl_ObjectToWorldEXT) * normal);
    vec2 uv = getUV(v0) * barycentricCoords.x + getUV(v1) * barycentricCoords.y + getUV(v2) * barycentricCoords.z;
    MaterialBuffer mBuf = MaterialBuffer(push.materialBufferAddress);
    MaterialData mat = mBuf.materials[geo.materialIdx];
    vec3 vColorVec3 = unpackColor(v0.color) * barycentricCoords.x + unpackColor(v1.color) * barycentricCoords.y + unpackColor(v2.color) * barycentricCoords.z;
    
    vec3 albedo;
    if (mat.albedoMapIdx >= 0) {
        albedo = pow(rtSample2D(textures[nonuniformEXT(mat.albedoMapIdx)], uv).rgb, vec3(2.2)) * pow(mat.albedoColor.rgb, vec3(2.2)) * vColorVec3;
    } else {
        albedo = pow(mat.albedoColor.rgb, vec3(2.2)) * vColorVec3;
    }
    float metallic  = (mat.metallicMapIdx >= 0)  ? rtSample2D(textures[nonuniformEXT(mat.metallicMapIdx)], uv).r  : mat.metallic;
    float roughness = (mat.roughnessMapIdx >= 0) ? rtSample2D(textures[nonuniformEXT(mat.roughnessMapIdx)], uv).r : mat.roughness;
    if ((mat.flags & 1) != 0) roughness = 1.0 - roughness;
    float ao        = (mat.aoMapIdx >= 0)        ? rtSample2D(textures[nonuniformEXT(mat.aoMapIdx)], uv).r        : mat.ao;
    vec3 N = worldNormal;
    if (mat.normalMapIdx >= 0) {
        mat3 TBN = rtBuildWorldTBN(worldNormal, getPos(v0), getPos(v1), getPos(v2), getUV(v0), getUV(v1), getUV(v2));
        vec3 mapNormal = rtSample2D(textures[nonuniformEXT(mat.normalMapIdx)], uv).xyz * 2.0 - 1.0;
        N = normalize(TBN * mapNormal);
    }
    vec3 V = -gl_WorldRayDirectionEXT;
    
    vec3 vWorldPos = worldPos;
    vec3 vNormal = worldNormal;
    vec2 vTexCoord = uv;
    vec4 vColor = vec4(vColorVec3, 1.0);
    vec3 uCamPos = push.camPos.xyz;
    float alpha = 1.0;
    
    vec3 emissive = mat.emissiveColor;
    if (mat.emissiveMapIdx >= 0) {
        emissive *= rtSample2D(textures[nonuniformEXT(mat.emissiveMapIdx)], uv).rgb;
    }

    // [USER_GRAPH_CODE]

    bool unlit = metallic < -1.0;
    if (unlit) {
        metallic = 0.0;
        roughness = clamp(roughness * push.roughnessScale + push.roughnessBias, 0.0, 1.0);
    } else {
        rtApplyMaterialOverrides(metallic, roughness);
    }
    float lightRough = rtLightingRoughness(roughness);
    vec3 F0 = mix(vec3(0.04), albedo, metallic);

    vec3 totalLo = vec3(0.0);
    if (unlit) {
        totalLo = albedo + emissive;
    } else {
    LightBuffer lBuf = LightBuffer(push.lightBufferAddress);

    for (int l = 0; l < push.lightCount; l++) {
        RTLight light = lBuf.lights[l];
        vec3 L;
        float dist;
        float attenuation = rtDirectLight(light, worldPos, L, dist);
        if (attenuation <= 0.0) continue;
        vec3 H = normalize(V + L);

        vec3 radiance = light.color * light.intensity * attenuation;
        float NDF = DistributionGGX(N, H, lightRough);
        float G = GeometrySmith(N, V, L, lightRough);
        vec3 F = fresnelSchlick(max(dot(H, V), 0.0), F0);
        
        vec3 numerator = NDF * G * F;
        float denominator = 4.0 * max(dot(N, V), 0.0) * max(dot(N, L), 0.0) + 1e-6;
        vec3 specBRDF = (light.hasSpecular != 0) ? (numerator / denominator) : vec3(0.0);
        
        vec3 kS = F;
        vec3 kD = (vec3(1.0) - kS) * (1.0 - metallic);
        vec3 diffuseBRDF = kD * albedo / PI;
        
        float NdotL = max(dot(N, L), 0.0);
        float shadow = 0.0;
        if (push.enableShadows != 0 && NdotL > 0.0) {
            shadowPayload = 1.0;
            float bias = max(push.shadowRayBias, 0.0001);
            traceRayEXT(topLevelAS, gl_RayFlagsTerminateOnFirstHitEXT | gl_RayFlagsOpaqueEXT | gl_RayFlagsSkipClosestHitShaderEXT, 0x03, 0, 0, 1, worldPos + N * bias, 0.001, L, max(dist - bias, 0.001), 1);
            shadow = (shadowPayload > 0.5) ? 1.0 : 0.0;
        }
        
        totalLo += (diffuseBRDF + specBRDF) * radiance * NdotL * (1.0 - shadow);
    }

    if ((mat.flags & 4) != 0) {
        vec2 lightmapUv = vec2(
            v0.boneWeights[0] * barycentricCoords.x + v1.boneWeights[0] * barycentricCoords.y + v2.boneWeights[0] * barycentricCoords.z,
            v0.boneWeights[1] * barycentricCoords.x + v1.boneWeights[1] * barycentricCoords.y + v2.boneWeights[1] * barycentricCoords.z
        );
        totalLo = rtSample2D(textures[nonuniformEXT(mat.lightmapMapIdx)], lightmapUv).rgb * albedo;
    } else {
        totalLo += emissive;

        vec3 ambient = rtEnvironmentLighting(N, V, albedo, metallic, roughness, ao, F0);
        totalLo += ambient;
    }
    }

    rtFinishPayload(totalLo, N, albedo, roughness, metallic, alpha, worldPos, V, F0, unlit);
}






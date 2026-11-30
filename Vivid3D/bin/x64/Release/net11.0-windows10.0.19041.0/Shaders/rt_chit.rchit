#version 460
#extension GL_EXT_shader_invocation_reorder : require
#extension GL_EXT_ray_tracing : require
#extension GL_EXT_nonuniform_qualifier : require
#extension GL_EXT_scalar_block_layout : require
#extension GL_EXT_shader_explicit_arithmetic_types_int64 : require
#extension GL_EXT_buffer_reference : require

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

layout(location = 0) rayPayloadInEXT HitPayload payloadIn;
layout(location = 1) rayPayloadEXT float shadowPayload;
hitAttributeEXT vec2 attribs;

// MUST MATCH RTVertex in C# exactly (64 bytes)
struct Vertex {
    vec3 pos;          // 12
    uint normal;       // 4
    vec2 uv;           // 8
    uint tangent;      // 4
    uint color;        // 4
    uvec4 boneIndices; // 16
    vec4 boneWeights;  // 16
};

struct GeometryInfo {
    uint64_t vertexAddress;
    uint64_t indexAddress;
    int materialIdx;
    int boneOffset;
    int indexCount;
    int _pad0;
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
    int _pad2;
};

layout(binding = 0) uniform accelerationStructureEXT topLevelAS;
layout(binding = 4) uniform sampler2D textures[];

struct RTLight {
    vec3 position;
    float intensity;
    vec3 color;
    float range;
};

layout(push_constant) uniform Constants
{
    mat4 invView;
    mat4 invProj;
    vec3 camPos;
    int lightCount;
    uint64_t lightBufferAddress;
    uint64_t materialBufferAddress;
    uint64_t geometryBufferAddress;
    uint64_t boneBufferAddress;
} push;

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

void main() {
    if (payloadIn.depth == 0 && gl_HitTEXT >= payloadIn.rasterDistance - 0.05) {
        payloadIn.useRaster = 1;
        payloadIn.stop = 1;
        payloadIn.hitT = gl_HitTEXT;
        return;
    }
    payloadIn.useRaster = 0;

    GeometryBuffer gBuf = GeometryBuffer(push.geometryBufferAddress);
    GeometryInfo geo = gBuf.geometries[gl_InstanceCustomIndexEXT];

    Indices iBuf = Indices(geo.indexAddress);
    uvec3 ind = uvec3(iBuf.i[gl_PrimitiveID * 3 + 0], iBuf.i[gl_PrimitiveID * 3 + 1], iBuf.i[gl_PrimitiveID * 3 + 2]);
    vec3 barycentricCoords = vec3(1.0f - attribs.x - attribs.y, attribs.x, attribs.y);
    Vertices vBuf = Vertices(geo.vertexAddress);
    Vertex v0 = vBuf.v[ind.x];
    Vertex v1 = vBuf.v[ind.y];
    Vertex v2 = vBuf.v[ind.z];
    vec3 worldPos = gl_WorldRayOriginEXT + gl_WorldRayDirectionEXT * gl_HitTEXT;
    vec3 normal = unpackNormal(v0.normal) * barycentricCoords.x + unpackNormal(v1.normal) * barycentricCoords.y + unpackNormal(v2.normal) * barycentricCoords.z;
    vec3 worldNormal = normalize(mat3(gl_ObjectToWorldEXT) * normal);
    vec2 uv = v0.uv * barycentricCoords.x + v1.uv * barycentricCoords.y + v2.uv * barycentricCoords.z;
    MaterialBuffer mBuf = MaterialBuffer(push.materialBufferAddress);
    MaterialData mat = mBuf.materials[geo.materialIdx];
    vec3 vColor = unpackColor(v0.color) * barycentricCoords.x + unpackColor(v1.color) * barycentricCoords.y + unpackColor(v2.color) * barycentricCoords.z;
    vec3 albedo;
    if (mat.albedoMapIdx >= 0) {
        albedo = pow(texture(textures[nonuniformEXT(mat.albedoMapIdx)], uv).rgb, vec3(2.2)) * mat.albedoColor.rgb * vColor;
    } else {
        albedo = mat.albedoColor.rgb * vColor;
    }
    float metallic  = (mat.metallicMapIdx >= 0)  ? texture(textures[nonuniformEXT(mat.metallicMapIdx)], uv).r  : mat.metallic;
    float roughness = (mat.roughnessMapIdx >= 0) ? texture(textures[nonuniformEXT(mat.roughnessMapIdx)], uv).r : mat.roughness;
    if ((mat.flags & 1) != 0) roughness = 1.0 - roughness;
    float ao        = (mat.aoMapIdx >= 0)        ? texture(textures[nonuniformEXT(mat.aoMapIdx)], uv).r        : mat.ao;
    vec3 N = worldNormal;
    if (mat.normalMapIdx >= 0) {
        vec3 tangent = unpackNormal(v0.tangent) * barycentricCoords.x + unpackNormal(v1.tangent) * barycentricCoords.y + unpackNormal(v2.tangent) * barycentricCoords.z;
        vec3 worldTangent = normalize(gl_ObjectToWorldEXT * vec4(normalize(tangent), 0.0));
        vec3 worldBitangent = cross(worldNormal, worldTangent);
        mat3 TBN = mat3(worldTangent, worldBitangent, worldNormal);
        vec3 mapNormal = texture(textures[nonuniformEXT(mat.normalMapIdx)], uv).xyz * 2.0 - 1.0;
        N = normalize(TBN * mapNormal);
    }
    vec3 V = -gl_WorldRayDirectionEXT;
    vec3 F0 = mix(vec3(0.04), albedo, metallic);

    vec3 totalLo = vec3(0.0);
    LightBuffer lBuf = LightBuffer(push.lightBufferAddress);

    for (int l = 0; l < push.lightCount; l++) {
        RTLight light = lBuf.lights[l];
        vec3 L = normalize(light.position - worldPos);
        vec3 H = normalize(V + L);
        float dist = length(light.position - worldPos);
        float x = dist / max(light.range, 0.01);
        float attenuation = (x < 1.0) ? (1.0 - x * x) * (1.0 - x * x) : 0.0;
        
        if (attenuation <= 0.0) continue;

        vec3 radiance = light.color * light.intensity * attenuation;
        float NDF = DistributionGGX(N, H, roughness);
        float G = GeometrySmith(N, V, L, roughness);
        vec3 F = fresnelSchlick(max(dot(H, V), 0.0), F0);
        
        vec3 numerator = NDF * G * F;
        float denominator = 4.0 * max(dot(N, V), 0.0) * max(dot(N, L), 0.0) + 1e-6;
        vec3 specBRDF = numerator / denominator;
        
        vec3 kS = F;
        vec3 kD = (vec3(1.0) - kS) * (1.0 - metallic);
        vec3 diffuseBRDF = kD * albedo / PI;
        
        float NdotL = max(dot(N, L), 0.0);
        float shadow = 1.0; 
        if (NdotL > 0.0) {
            shadowPayload = 1.0; 
            traceRayEXT(topLevelAS, gl_RayFlagsTerminateOnFirstHitEXT | gl_RayFlagsOpaqueEXT | gl_RayFlagsSkipClosestHitShaderEXT, 0xFF, 0, 0, 1, worldPos + N * 0.01, 0.001, L, dist - 0.01, 1);
            shadow = (shadowPayload > 0.5) ? 1.0 : 0.0;
        }
        
        totalLo += (diffuseBRDF + specBRDF) * radiance * NdotL * (1.0 - shadow);
    }

    payloadIn.color = totalLo;
    
    // Calculate Planar Depth (View-Space Z)
    vec3 camForward = normalize((push.invView * vec4(0, 0, -1, 0)).xyz);
    payloadIn.hitT = dot(gl_WorldRayDirectionEXT * gl_HitTEXT, camForward);
    
    payloadIn.normal = N;
    payloadIn.albedo = albedo.rgb;
    payloadIn.roughness = roughness;
    if (payloadIn.depth < 2 && metallic > 0.01) {
        vec3 R = reflect(-V, N);
        payloadIn.nextOrigin = worldPos + N * 0.01;
        payloadIn.nextDir = R;
        vec3 F_refl = fresnelSchlick(max(dot(N, V), 0.0), F0);
        payloadIn.attenuation = F_refl * (1.0 - roughness);
        payloadIn.stop = 0;
    } else {
        payloadIn.stop = 1;
    }
}

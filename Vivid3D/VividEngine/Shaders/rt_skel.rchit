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

struct Vertex {
    vec3 pos;
    uint normal;
    vec2 uv;
    uint tangent;
    uint color;
    uvec4 boneIndices;
    vec4 boneWeights;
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
    float specularPower;   // Was metallic
    float gloss;           // Was roughness
    float ao;
    float heightScale;
    int albedoMapIdx;
    int normalMapIdx;
    int specularMapIdx;    // Was metallicMapIdx
    int glossMapIdx;       // Was roughnessMapIdx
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
    
    // Standard Shading (Non-PBR)
    // Just Diffuse (Albedo) + Specular (Glossiness) + Normal
    float glossVal = (mat.glossMapIdx >= 0) ? texture(textures[nonuniformEXT(mat.glossMapIdx)], uv).r : mat.gloss;
    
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
    vec3 totalLo = vec3(0.0);
    LightBuffer lBuf = LightBuffer(push.lightBufferAddress);

    for (int l = 0; l < push.lightCount; l++) {
        RTLight light = lBuf.lights[l];
        vec3 L = normalize(light.position - worldPos);
        float dist = length(light.position - worldPos);
        float x = dist / max(light.range, 0.01);
        float attenuation = (x < 1.0) ? (1.0 - x * x) * (1.0 - x * x) : 0.0;
        
        if (attenuation <= 0.0) continue;

        float NdotL = max(dot(N, L), 0.0);
        float shadow = 1.0; 
        if (NdotL > 0.0) {
            shadowPayload = 1.0; 
            traceRayEXT(topLevelAS, gl_RayFlagsTerminateOnFirstHitEXT | gl_RayFlagsOpaqueEXT | gl_RayFlagsSkipClosestHitShaderEXT, 0xFF, 0, 0, 1, worldPos + N * 0.01, 0.001, L, dist - 0.01, 1);
            shadow = (shadowPayload > 0.5) ? 1.0 : 0.0;
        }
        
        vec3 radiance = light.color * light.intensity * attenuation;

        // Simple Blinn-Phong Specular
        vec3 H = normalize(V + L);
        float shininess = 16.0 + 128.0 * glossVal;
        float specAmount = pow(max(dot(N, H), 0.0), shininess);
        vec3 specular = radiance * specAmount * glossVal;
        
        vec3 diffuse = albedo * radiance * NdotL * (1.0 - shadow);
        totalLo += diffuse + specular;
    }
    
    payloadIn.color = totalLo;

    // Calculate Planar Depth (View-Space Z)
    vec3 camForward = normalize((push.invView * vec4(0, 0, -1, 0)).xyz);
    payloadIn.hitT = dot(gl_WorldRayDirectionEXT * gl_HitTEXT, camForward);
    payloadIn.normal = N;
    payloadIn.albedo = albedo.rgb;
    payloadIn.roughness = 1.0; // Skeletal mesh usually rough for now, or fetch from mat
    payloadIn.stop = 1;
}

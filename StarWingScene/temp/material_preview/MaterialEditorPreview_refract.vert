#version 450

layout(location = 0) in vec3 aPos;
layout(location = 1) in vec3 aNormal;
layout(location = 2) in vec2 aUV;
layout(location = 3) in vec3 aTangent;
layout(location = 4) in vec4 aColor;
layout(location = 5) in ivec4 aBoneIndices;
layout(location = 6) in vec4 aBoneWeights;

layout(location = 0) out vec2 vTexCoord;
layout(location = 1) out vec4 vColor;
layout(location = 2) out vec3 vWorldPos;
layout(location = 3) out mat3 vTBN;
layout(location = 6) out vec3 vNormal;

layout(push_constant) uniform Constants {
    mat4 uModel;
    mat4 uView;
    mat4 uProj;
    vec4 uCamPosPad; // xyz = camera world pos
} push;

void main() {
    vTexCoord = aUV;
    vColor = aColor;
    vec4 worldPos = push.uModel * vec4(aPos, 1.0);
    vWorldPos = worldPos.xyz;

    // Packed octahedral-style normals arrive as [0,1] in the RT vertex format.
    vec3 normal = aNormal * 2.0 - 1.0;
    vec3 tangent = aTangent * 2.0 - 1.0;

    vec3 T = normalize(mat3(push.uModel) * tangent);
    vec3 N = normalize(mat3(push.uModel) * normal);
    vec3 B = cross(N, T);
    vTBN = mat3(T, B, N);
    vNormal = N;

    gl_Position = push.uProj * push.uView * worldPos;
}

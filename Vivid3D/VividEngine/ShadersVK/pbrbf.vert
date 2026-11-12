#version 450

layout(location = 0) in vec3 aPos;
layout(location = 1) in vec3 aNormal;
layout(location = 2) in vec2 aUV;
layout(location = 3) in vec3 aTangent;
layout(location = 4) in vec4 aColor;
layout(location = 5) in ivec4 aBoneIndices;
layout(location = 6) in vec4 aBoneWeights;

layout(location = 0) out vec2 vTexCoords;
layout(location = 1) out vec4 vColor;
layout(location = 2) out vec3 vWorldPos;
layout(location = 3) out mat3 vTBN;

layout(push_constant) uniform Constants {
    int lightCount;
    vec3 camPos;
    mat4 model;
    mat4 view;
    mat4 proj;
} push;

void main() {
    vTexCoords = aUV;
    vColor = aColor;
    vec4 worldPos = push.model * vec4(aPos, 1.0);
    vWorldPos = worldPos.xyz;

    vec3 normal = aNormal * 2.0 - 1.0;
    vec3 tangent = aTangent * 2.0 - 1.0;

    vec3 T = normalize(vec3(push.model * vec4(tangent, 0.0)));
    vec3 N = normalize(vec3(push.model * vec4(normal, 0.0)));
    vec3 B = cross(N, T);
    vTBN = mat3(T, B, N);

    gl_Position = push.proj * push.view * worldPos;
}

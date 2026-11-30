#version 330 core
layout (location = 0) in vec3 aPosition;
layout (location = 1) in vec3 aNormal;
layout (location = 2) in vec2 aTexCoord;
layout (location = 3) in vec3 aTangent;
layout (location = 4) in vec4 aColor;
layout (location = 5) in ivec4 aBoneIndices;
layout (location = 6) in vec4 aBoneWeights;
layout (location = 7) in mat4 aInstanceModel;
layout (location = 11) in mat4 aInstancePrevModel;

out vec3 vWorldPos;
out vec3 vNormal;
out vec2 vTexCoord;
out vec4 vColor;
out mat3 vTBN;
out vec3 vTangentCamPos;
out vec3 vTangentPos;
out vec3 vTangentLightPos;
out vec4 vCurrentPos;
out vec4 vPrevPos;

uniform mat4 uModel;
uniform mat4 uView;
uniform mat4 uProjection;
uniform mat4 uPrevModel;
uniform mat4 uPrevView;
uniform mat4 uPrevProjection;
uniform vec3 uCamPos;
uniform bool uIsInstanced;

uniform mat4 uBoneMatrices[100];
uniform bool uIsSkeletal;
uniform vec4 uClipPlane;

const int MAX_BONES = 100;

struct Light {
    vec3  Position;
    vec3  Color;
    float Intensity;
    float Range;
    int   Type;
};
uniform Light uLight;
    
void main()
{
    vec4 localPos = vec4(aPosition, 1.0);
    vec3 localNorm = aNormal;
    vec3 localTang = aTangent;

    if (uIsSkeletal)
    {
        vec4 totalPos = vec4(0.0);
        vec3 totalNorm = vec3(0.0);
        vec3 totalTang = vec3(0.0);

        for(int i = 0 ; i < 4 ; i++)
        {
            if(aBoneIndices[i] == -1) continue;
            if(aBoneIndices[i] >= MAX_BONES) break;

            vec4 bPos = uBoneMatrices[aBoneIndices[i]] * localPos;
            totalPos += bPos * aBoneWeights[i];

            vec3 bNorm = mat3(uBoneMatrices[aBoneIndices[i]]) * localNorm;
            totalNorm += bNorm * aBoneWeights[i];

            vec3 bTang = mat3(uBoneMatrices[aBoneIndices[i]]) * localTang;
            totalTang += bTang * aBoneWeights[i];
        }
        localPos = totalPos;
        localNorm = totalNorm;
        localTang = totalTang;
    }

    mat4 modelMat = uIsInstanced ? aInstanceModel : uModel;
    mat4 prevModelMat = uIsInstanced ? aInstancePrevModel : uPrevModel;

    vec4 worldPos = modelMat * localPos;
    vWorldPos = worldPos.xyz;
    vTexCoord = aTexCoord;
    vColor = aColor;

    mat3 normalMatrix = mat3(transpose(inverse(modelMat)));
    vec3 T = normalize(normalMatrix * localTang);
    vec3 N = normalize(normalMatrix * localNorm);
    T = normalize(T - dot(T, N) * N);
    vec3 B = cross(N, T);
    mat3 TBN = mat3(T, B, N);
    vTBN = TBN;

    mat3 invTBN = transpose(TBN);
    vTangentCamPos = invTBN * uCamPos;
    vTangentPos = invTBN * worldPos.xyz;
    vTangentLightPos = invTBN * uLight.Position; // Current light for self-shadowing
    
    vNormal = N;

    vCurrentPos = uProjection * uView * worldPos;
    vPrevPos = uPrevProjection * uPrevView * prevModelMat * localPos;
    
    // Explicit world-space clipping
    gl_ClipDistance[0] = dot(worldPos, uClipPlane);
    
    gl_Position = vCurrentPos;
}

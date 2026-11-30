#version 330 core
layout (location = 0) in vec3 aPosition;
layout (location = 1) in vec3 aNormal;
layout (location = 2) in vec2 aTexCoord;
layout (location = 3) in vec3 aTangent;
layout (location = 4) in vec4 aColor;
layout (location = 7) in mat4 aInstanceModel;
layout (location = 11) in mat4 aInstancePrevModel;

out vec3 vWorldPos;
out vec3 vNormal;
out vec2 vTexCoord;
out vec4 vColor;
out mat3 vTBN;

uniform mat4 uModel;
uniform mat4 uView;
uniform mat4 uProjection;
uniform vec4 uClipPlane;
uniform bool uIsInstanced;

void main()
{
    mat4 modelMat = uIsInstanced ? aInstanceModel : uModel;
    mat3 normalMatrix = mat3(transpose(inverse(modelMat)));
    
    vec3 T = normalize(normalMatrix * aTangent);
    vec3 N = normalize(normalMatrix * aNormal);
    // Re-orthogonalize T with respect to N
    T = normalize(T - dot(T, N) * N);
    vec3 B = cross(N, T);
    vTBN = mat3(T, B, N);

    vNormal = N;
    vTexCoord = aTexCoord;
    vColor = aColor;
    vWorldPos = vec3(modelMat * vec4(aPosition, 1.0));
    
    // Explicit world-space clipping 
    gl_ClipDistance[0] = dot(vec4(vWorldPos, 1.0), uClipPlane);
    
    gl_Position = uProjection * uView * modelMat * vec4(aPosition, 1.0);
}

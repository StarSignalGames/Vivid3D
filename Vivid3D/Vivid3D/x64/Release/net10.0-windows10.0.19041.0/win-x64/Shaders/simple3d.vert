#version 330 core
layout (location = 0) in vec3 aPosition;
layout (location = 1) in vec3 aNormal;
layout (location = 2) in vec2 aTexCoord;
layout (location = 3) in vec3 aTangent;
layout (location = 4) in vec4 aColor;

out vec3 vWorldPos;
out vec3 vNormal;
out vec2 vTexCoord;
out vec4 vColor;
out mat3 vTBN;

uniform mat4 uModel;
uniform mat4 uView;
uniform mat4 uProjection;
uniform vec4 uClipPlane;

void main()
{
    mat3 normalMatrix = mat3(transpose(inverse(uModel)));
    
    vec3 T = normalize(normalMatrix * aTangent);
    vec3 N = normalize(normalMatrix * aNormal);
    // Re-orthogonalize T with respect to N
    T = normalize(T - dot(T, N) * N);
    vec3 B = cross(N, T);
    vTBN = mat3(T, B, N);

    vNormal = N;
    vTexCoord = aTexCoord;
    vColor = aColor;
    vWorldPos = vec3(uModel * vec4(aPosition, 1.0));
    
    // Explicit world-space clipping 
    gl_ClipDistance[0] = dot(vec4(vWorldPos, 1.0), uClipPlane);
    
    gl_Position = uProjection * uView * uModel * vec4(aPosition, 1.0);
}

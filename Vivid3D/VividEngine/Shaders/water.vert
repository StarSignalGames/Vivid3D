#version 330 core
layout (location = 0) in vec3 aPosition;
layout (location = 1) in vec3 aNormal;
layout (location = 2) in vec2 aTexCoord;
layout (location = 3) in vec3 aTangent;

out vec3 vWorldPos;
out vec3 vNormal;
out vec2 vTexCoord;
out mat3 vTBN;
out vec4 vCurrentPos;
out vec4 vPrevPos;

uniform mat4 uModel;
uniform mat4 uView;
uniform mat4 uProjection;
uniform mat4 uPrevModel;
uniform vec4 uClipPlane;

out vec4 vScreenPos;

void main()
{
    vec4 worldPos = uModel * vec4(aPosition, 1.0);
    vWorldPos = worldPos.xyz;
    vNormal = normalize(mat3(transpose(inverse(uModel))) * aNormal);
    vTexCoord = aTexCoord;

    // Standard TBN for normal mapping on a flat plane
    vec3 T = normalize(mat3(uModel) * aTangent);
    vec3 N = vNormal;
    vec3 B = cross(N, T);
    vTBN = mat3(T, B, N);

    vCurrentPos = uProjection * uView * worldPos;
    vPrevPos = uProjection * uView * uPrevModel * vec4(aPosition, 1.0);
    vScreenPos = vCurrentPos;
    gl_ClipDistance[0] = dot(worldPos, uClipPlane);
    gl_Position = vCurrentPos;
}

#version 330 core
layout (location = 0) in vec3 aPosition;
layout (location = 5) in ivec4 aBoneIndices;
layout (location = 6) in vec4 aBoneWeights;

uniform mat4 uModel;
uniform mat4 uView;
uniform mat4 uProjection;

uniform mat4 uBoneMatrices[100];
uniform bool uIsSkeletal;
uniform vec4 uClipPlane;

const int MAX_BONES = 100;

out vec4 vWorldPos;

void main()
{
    vec4 localPos = vec4(aPosition, 1.0);
    
    if (uIsSkeletal)
    {
        vec4 totalPos = vec4(0.0);
        for(int i = 0 ; i < 4 ; i++)
        {
            if(aBoneIndices[i] == -1) continue;
            if(aBoneIndices[i] >= MAX_BONES) break;
            vec4 bPos = uBoneMatrices[aBoneIndices[i]] * localPos;
            totalPos += bPos * aBoneWeights[i];
        }
        localPos = totalPos;
    }

    vWorldPos = uModel * localPos;
    
    // Explicit world-space clipping
    gl_ClipDistance[0] = dot(vWorldPos, uClipPlane);
    
    gl_Position = uProjection * uView * vWorldPos;
}

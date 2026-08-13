#version 330 core
layout (location = 0) in vec3 aPosition;
layout (location = 5) in ivec4 aBoneIndices;
layout (location = 6) in vec4 aBoneWeights;
layout (location = 7) in mat4 aInstanceModel;

uniform mat4 uModel;
uniform bool uIsInstanced;
uniform mat4 uBoneMatrices[100];
uniform bool uIsSkeletal;

const int MAX_BONES = 100;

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

    mat4 modelMat = uIsInstanced ? aInstanceModel : uModel;

    // Output world position to be picked up by the Geometry Shader
    gl_Position = modelMat * localPos;
}

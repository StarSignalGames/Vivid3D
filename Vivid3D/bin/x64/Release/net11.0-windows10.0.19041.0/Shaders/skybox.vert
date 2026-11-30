#version 330 core
layout (location = 0) in vec3 aPos;

out vec3 vPos;

uniform mat4 uView;
uniform mat4 uProjection;

void main()
{
    vPos = aPos;
    // Remove translation from view matrix so skybox stays centered on camera
    mat4 view = mat4(mat3(uView)); 
    vec4 pos = uProjection * view * vec4(aPos, 1.0);
    // Force depth to 1.0 so skybox is always behind everything
    gl_Position = pos.xyww;
}

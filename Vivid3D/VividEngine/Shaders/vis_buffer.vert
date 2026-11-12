#version 450 core
layout(location = 0) in vec3 aPos;
layout(location = 7) in mat4 aInstanceModel;

uniform mat4 uView;
uniform mat4 uProjection;

flat out uint vInstanceID;

void main() {
    vInstanceID = uint(gl_InstanceID);
    gl_Position = uProjection * uView * aInstanceModel * vec4(aPos, 1.0);
}

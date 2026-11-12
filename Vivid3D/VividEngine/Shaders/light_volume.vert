#version 330 core

// Sphere mesh vertex - only position needed for light volume
layout(location = 0) in vec3 aPosition;

uniform mat4 uModel;       // Scale(range) * Translate(lightPos)
uniform mat4 uView;
uniform mat4 uProjection;

void main()
{
    gl_Position = uProjection * uView * uModel * vec4(aPosition, 1.0);
}

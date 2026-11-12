#version 330 core
layout (location = 0) in vec3 aPosition;
layout (location = 1) in vec2 aTexCoord;

out vec2 vTexCoord;

void main() {
    // Identity-Anchored Position derivation
    // Forces the quad to fill the target perfectly regardles of projection matrices.
    gl_Position = vec4(aTexCoord.x * 2.0 - 1.0, aTexCoord.y * 2.0 - 1.0, 0.0, 1.0);
    vTexCoord = aTexCoord;
}

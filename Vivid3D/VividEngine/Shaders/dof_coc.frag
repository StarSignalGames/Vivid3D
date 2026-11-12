#version 330 core
out vec2 FragColor; 
in vec2 vTexCoord;

uniform sampler2D uDepthMap;
uniform float uFocusPoint;
uniform float uFocusRange;
uniform float uNear;
uniform float uFar;

void main() {
    // DIAGNOSTIC: Force solid Far CoC (Red) 
    // If you see a red screen in CoCOnly mode, the pipeline is working.
    FragColor = vec2(1.0, 0.0);
}

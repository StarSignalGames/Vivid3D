#version 330 core

in vec2 vTexCoord;
out vec4 FragColor;

uniform sampler2D texture0;
uniform sampler2D uDepthMap;
uniform float uNear;
uniform float uFar;
uniform float uFocusPoint;
uniform float uFocusRange;
uniform float uFocusThickness;

void main() {
    float depth = texture(uDepthMap, vTexCoord).r;
    
    // Linearize depth
    float z = depth * 2.0 - 1.0; 
    float dist = (2.0 * uNear * uFar) / (uFar + uNear - z * (uFar - uNear));
    
    // Calculate Circle of Confusion (CoC) with a "Sharp Zone" (Thickness)
    // and a smooth transition (smoothstep) for a more cinematic feel.
    // farCoc: goes from 0 to 1 as dist moves from (Point+Thickness) to (Point+Thickness+Range)
    float farCoc = smoothstep(uFocusPoint + uFocusThickness, uFocusPoint + uFocusThickness + uFocusRange, dist);
    
    // nearCoc: goes from 0 to 1 as dist moves from (Point-Thickness) to (Point-Thickness-Range)
    float nearCoc = smoothstep(uFocusPoint - uFocusThickness, uFocusPoint - uFocusThickness - uFocusRange, dist);

    // V3b: CoC Visualization (Red = Far, Green = Near, Black = In Focus)
    FragColor = vec4(farCoc, nearCoc, 0.0, 1.0);
}

#version 330 core
in vec2 vTexCoord;
out float outDepth;

uniform sampler2D uInputDepth;
uniform vec2 uInputSize;

void main() {
    float d1 = texture(uInputDepth, vTexCoord + vec2(0.0, 0.0) / uInputSize).r;
    float d2 = texture(uInputDepth, vTexCoord + vec2(1.0, 0.0) / uInputSize).r;
    float d3 = texture(uInputDepth, vTexCoord + vec2(0.0, 1.0) / uInputSize).r;
    float d4 = texture(uInputDepth, vTexCoord + vec2(1.0, 1.0) / uInputSize).r;
    
    // We want the MIN depth (closest) to accurately skip empty space
    outDepth = min(min(d1, d2), min(d3, d4));
}

#version 450

// Copy 1× scene depth into an MSAA depth attachment (same value in every sample).

layout(location = 0) in vec2 vTexCoord;

layout(set = 0, binding = 0) uniform sampler2D uDepth;

void main()
{
    ivec2 coord = ivec2(gl_FragCoord.xy);
    gl_FragDepth = texelFetch(uDepth, coord, 0).r;
}

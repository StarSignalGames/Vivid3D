#version 450

// Sample a 1× overlay resolve target and output for SrcAlpha blending onto the destination.

layout(location = 0) in vec2 vTexCoord;
layout(location = 0) out vec4 outColor;

layout(set = 0, binding = 0) uniform sampler2D uSrc;

void main()
{
    outColor = texelFetch(uSrc, ivec2(gl_FragCoord.xy), 0);
}

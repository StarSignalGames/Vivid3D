#version 460
#extension GL_EXT_nonuniform_qualifier : require

layout(location = 0) in vec4 vColor;
layout(location = 1) in vec2 vUV;
layout(location = 2) flat in uint vTex;
layout(location = 3) in float vFade;

layout(location = 0) out vec4 oColor;

// Bindless sprite array: every star sprite lives here, picked per star by vTex.
layout(set = 0, binding = 0) uniform sampler2D uTextures[1024];

void main()
{
    vec4 tex = texture(uTextures[nonuniformEXT(vTex)], vUV);
    vec4 c = vColor * tex;
    c.rgb *= vFade;   // farther stars are darker
    if (c.a < 0.004 && max(c.r, max(c.g, c.b)) < 0.004)
        discard;
    oColor = c;       // blended additively by the pipeline
}

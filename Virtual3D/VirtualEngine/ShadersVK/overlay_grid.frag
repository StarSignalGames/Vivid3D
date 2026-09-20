#version 450

// Color-only grid fragment for overlay MSAA (skips GBuffer linear-depth write).
// Depth-test against 1× scene depth in-shader — no MSAA depth replicate (AMD hang).

layout(set = 0, binding = 0) uniform sampler2D uSceneDepth;

layout(location = 0) in vec4 vColor;
layout(location = 1) in float vLinearDepth;

layout(location = 0) out vec4 FragColor;

void main()
{
    float sceneZ = texelFetch(uSceneDepth, ivec2(gl_FragCoord.xy), 0).r;
    // LessOrEqual vs scene: keep overlay on its own surface, occlude by nearer geo.
    if (gl_FragCoord.z > sceneZ)
        discard;
    FragColor = vColor;
}

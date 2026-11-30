#version 450

// Min-reduce MSAA depth into the 1× depth attachment (gl_FragDepth).
// Replaces dynamic-rendering ResolveMode MinBit, which hung AMD GPUs
// (same class of bug as Overlay MSAA inline resolve).

layout(set = 0, binding = 0) uniform sampler2DMS uDepthMS;

layout(push_constant) uniform Constants {
    uint uMsaaSamples;
} push;

void main()
{
    const int kMaxMsaa = 8;
    int sampleCount = int(min(push.uMsaaSamples, uint(kMaxMsaa)));
    ivec2 p = ivec2(gl_FragCoord.xy);

    float d = 1.0;
    for (int s = 0; s < kMaxMsaa; ++s)
    {
        if (s >= sampleCount)
            break;
        d = min(d, texelFetch(uDepthMS, p, s).r);
    }
    gl_FragDepth = d;
}

#version 450
layout(location = 0) out uint outVis;
layout(push_constant) uniform Push {
    uint InstanceOffset;
    uint MeshIndex;
} push;

void main() {
    // TEST: Constant output to check gl_PrimitiveID impact
    outVis = 12345;
}

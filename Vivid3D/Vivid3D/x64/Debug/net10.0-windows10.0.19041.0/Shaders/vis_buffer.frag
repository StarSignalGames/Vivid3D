#version 450 core
layout(location = 0) out uvec4 outVisibility;

uniform uint uInstanceOffset;
flat in uint vInstanceID;

void main() {
    // Pack global instance ID and primitive ID. Add 1 to primitive ID to ensure 0 is reserved for background.
    uint globalInstanceID = uInstanceOffset + vInstanceID;
    outVisibility = uvec4((globalInstanceID << 20) | ((uint(gl_PrimitiveID) + 1u) & 0xFFFFFu), 0, 0, 0);
}

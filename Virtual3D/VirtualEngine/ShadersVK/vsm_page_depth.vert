#version 450
#extension GL_EXT_buffer_reference : require
#extension GL_EXT_buffer_reference2 : require
#extension GL_EXT_scalar_block_layout : require
#extension GL_EXT_shader_explicit_arithmetic_types_int64 : require
#extension GL_ARB_shader_draw_parameters : require

layout(buffer_reference, scalar) readonly buffer VertexBuffer {
    vec3 pos;
    uint packedNormal;
    vec2 uv;
    uint packedTangent;
    uint packedColor;
    ivec4 boneIndices;
    vec4 boneWeights;
};

struct VSMInstance {
    vec4 boundsMin;
    vec4 boundsMax;
    mat4 model;
    uint64_t vertexAddress;
    uint indexCount;
    uint firstIndex;
    uint pad0, pad1, pad2, pad3;
};

struct VSMPage {
    uint physical;
    uint state;
    int worldX;
    int worldY;
};

struct VSMRequest {
    int worldX;
    int worldY;
    float centerR;
    float centerU;
    float halfExtent;
    float pageWorld;
    uint level;
    uint pad;
};

struct VSMDrawRef {
    uint pageIndex;
    uint instanceSlot;
};

layout(std430, set = 0, binding = 0) readonly buffer Instances { VSMInstance instances[]; };
layout(std430, set = 0, binding = 1) readonly buffer Refs { VSMDrawRef refs[]; };
layout(std430, set = 0, binding = 2) readonly buffer Pages { VSMPage pages[]; };
layout(std430, set = 0, binding = 3) readonly buffer Requests { VSMRequest requests[]; };

layout(location = 0) out vec2 vPageUv;

layout(push_constant) uniform Push {
    vec4 orientation;
    vec4 right;
    vec4 up;
    vec4 depthInfo;
    uint pass;
} pc;

void main() {
    if (pc.pass == 0u) {
        uint pageIndex = gl_InstanceIndex;
        VSMPage page = pages[pageIndex];
        vec2 corners[6] = vec2[](
            vec2(0.0, 0.0), vec2(1.0, 0.0), vec2(1.0, 1.0),
            vec2(0.0, 0.0), vec2(1.0, 1.0), vec2(0.0, 1.0));
        vec2 uv = corners[gl_VertexIndex];
        uint phys = page.physical;
        vec2 tile = vec2(float(phys % 32u), float(phys / 32u));
        vec2 atlasUv = (tile + uv) / 32.0;
        vPageUv = vec2(0.5);
        gl_Position = vec4(atlasUv * 2.0 - 1.0, 1.0, 1.0);
        return;
    }

    // One instanced draw per caster. gl_InstanceIndex is the page-id slot
    // (firstInstance + instance), not the page itself.
    VSMDrawRef r = refs[gl_DrawIDARB];
    uint pageIndex = refs[gl_InstanceIndex].pageIndex;
    VSMInstance inst = instances[r.instanceSlot];
    VSMPage page = pages[pageIndex];
    VSMRequest req = requests[pageIndex];
    VertexBuffer verts = VertexBuffer(inst.vertexAddress);
    vec3 world = (inst.model * vec4(verts[gl_VertexIndex].pos, 1.0)).xyz;

    float lx = dot(world, pc.right.xyz) - req.centerR;
    float ly = dot(world, pc.up.xyz) - req.centerU;
    float lz = dot(world, pc.orientation.xyz);
    float u = lx / max(req.halfExtent, 0.001) * 0.5 + 0.5;
    float v = ly / max(req.halfExtent, 0.001) * 0.5 + 0.5;
    vPageUv = vec2(u, v);
    float nz = (lz - pc.depthInfo.x) / max(pc.depthInfo.y, 0.001);

    uint phys = page.physical;
    vec2 tile = vec2(float(phys % 32u), float(phys / 32u));
    vec2 atlasUv = (tile + vec2(u, v)) / 32.0;
    vec2 ndc = atlasUv * 2.0 - 1.0;
    gl_Position = vec4(ndc, nz, 1.0);
}

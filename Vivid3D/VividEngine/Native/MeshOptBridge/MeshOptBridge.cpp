#define MESHOPT_BRIDGE_EXPORTS
#include "MeshOptBridge.h"

#include "../third_party/meshoptimizer/src/meshoptimizer.h"

extern "C" {

unsigned int lf_meshopt_simplify(
    unsigned int* destination,
    const unsigned int* indices,
    unsigned int index_count,
    const float* vertex_positions,
    unsigned int vertex_count,
    unsigned int vertex_positions_stride_bytes,
    unsigned int target_index_count,
    float target_error,
    unsigned int options,
    float* result_error)
{
    const size_t outCount = meshopt_simplify(
        destination,
        indices,
        index_count,
        vertex_positions,
        vertex_count,
        vertex_positions_stride_bytes,
        target_index_count,
        target_error,
        options,
        result_error);

    return static_cast<unsigned int>(outCount);
}

void lf_meshopt_optimizeVertexCache(
    unsigned int* destination,
    const unsigned int* indices,
    unsigned int index_count,
    unsigned int vertex_count)
{
    meshopt_optimizeVertexCache(destination, indices, index_count, vertex_count);
}

unsigned int lf_meshopt_optimizeVertexFetchRemap(
    unsigned int* destination,
    const unsigned int* indices,
    unsigned int index_count,
    unsigned int vertex_count)
{
    return static_cast<unsigned int>(meshopt_optimizeVertexFetchRemap(
        destination,
        indices,
        index_count,
        vertex_count));
}

void lf_meshopt_remapIndexBuffer(
    unsigned int* destination,
    const unsigned int* indices,
    unsigned int index_count,
    const unsigned int* remap)
{
    meshopt_remapIndexBuffer(destination, indices, index_count, remap);
}

void lf_meshopt_remapVertexBuffer(
    void* destination,
    const void* vertices,
    unsigned int vertex_count,
    unsigned int vertex_size_bytes,
    const unsigned int* remap)
{
    meshopt_remapVertexBuffer(destination, vertices, vertex_count, vertex_size_bytes, remap);
}

float lf_meshopt_simplifyScale(
    const float* vertex_positions,
    unsigned int vertex_count,
    unsigned int vertex_positions_stride_bytes)
{
    return meshopt_simplifyScale(vertex_positions, vertex_count, vertex_positions_stride_bytes);
}

}

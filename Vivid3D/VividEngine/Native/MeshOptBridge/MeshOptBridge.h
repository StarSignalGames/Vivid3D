#pragma once

#ifdef _WIN32
    #ifdef MESHOPT_BRIDGE_EXPORTS
        #define MESHOPT_BRIDGE_API __declspec(dllexport)
    #else
        #define MESHOPT_BRIDGE_API __declspec(dllimport)
    #endif
#else
    #define MESHOPT_BRIDGE_API
#endif

#ifdef __cplusplus
extern "C" {
#endif

// Simplifies indexed triangle mesh; returns output index count (multiple of 3).
// destination must have room for at least index_count indices.
MESHOPT_BRIDGE_API unsigned int lf_meshopt_simplify(
    unsigned int* destination,
    const unsigned int* indices,
    unsigned int index_count,
    const float* vertex_positions,
    unsigned int vertex_count,
    unsigned int vertex_positions_stride_bytes,
    unsigned int target_index_count,
    float target_error,
    unsigned int options,
    float* result_error);

MESHOPT_BRIDGE_API void lf_meshopt_optimizeVertexCache(
    unsigned int* destination,
    const unsigned int* indices,
    unsigned int index_count,
    unsigned int vertex_count);

MESHOPT_BRIDGE_API unsigned int lf_meshopt_optimizeVertexFetchRemap(
    unsigned int* destination,
    const unsigned int* indices,
    unsigned int index_count,
    unsigned int vertex_count);

MESHOPT_BRIDGE_API void lf_meshopt_remapIndexBuffer(
    unsigned int* destination,
    const unsigned int* indices,
    unsigned int index_count,
    const unsigned int* remap);

MESHOPT_BRIDGE_API void lf_meshopt_remapVertexBuffer(
    void* destination,
    const void* vertices,
    unsigned int vertex_count,
    unsigned int vertex_size_bytes,
    const unsigned int* remap);

MESHOPT_BRIDGE_API float lf_meshopt_simplifyScale(
    const float* vertex_positions,
    unsigned int vertex_count,
    unsigned int vertex_positions_stride_bytes);

#ifdef __cplusplus
}
#endif

#pragma once

#ifdef LFCACCELERATOR_EXPORTS
#define LFC_API extern "C" __declspec(dllexport)
#else
#define LFC_API extern "C" __declspec(dllimport)
#endif

#include <stdint.h>

struct LF_MeshOpt_Meshlet
{
    uint32_t vertex_offset;
    uint32_t triangle_offset;
    uint32_t vertex_count;
    uint32_t triangle_count;
};

struct LF_MeshOpt_Bounds
{
    float center[3];
    float radius;
    float cone_apex[3];
    float cone_axis[3];
    float cone_cutoff;
    int8_t cone_axis_s8[3];
    int8_t cone_cutoff_s8;
};

LFC_API uint32_t __cdecl LF_MeshOpt_SimplifyWithAttributes(
    uint32_t* destination,
    const uint32_t* indices,
    uint32_t index_count,
    const float* vertex_positions,
    uint32_t vertex_count,
    uint32_t vertex_positions_stride_bytes,
    const float* vertex_attributes,
    uint32_t vertex_attributes_stride_bytes,
    const float* attribute_weights,
    uint32_t attribute_count,
    uint32_t target_index_count,
    float target_error,
    uint32_t options,
    float* result_error);

LFC_API uint32_t __cdecl LF_MeshOpt_SimplifyWithAttributesLocked(
    uint32_t* destination,
    const uint32_t* indices,
    uint32_t index_count,
    const float* vertex_positions,
    uint32_t vertex_count,
    uint32_t vertex_positions_stride_bytes,
    const float* vertex_attributes,
    uint32_t vertex_attributes_stride_bytes,
    const float* attribute_weights,
    uint32_t attribute_count,
    const uint8_t* vertex_lock,
    uint32_t target_index_count,
    float target_error,
    uint32_t options,
    float* result_error);

LFC_API uint32_t __cdecl LF_MeshOpt_SimplifyWithUpdate(
    uint32_t* indices,
    uint32_t index_count,
    float* vertex_positions,
    uint32_t vertex_count,
    uint32_t vertex_positions_stride_bytes,
    float* vertex_attributes,
    uint32_t vertex_attributes_stride_bytes,
    const float* attribute_weights,
    uint32_t attribute_count,
    const uint8_t* vertex_lock,
    uint32_t target_index_count,
    float target_error,
    uint32_t options,
    float* result_error);

LFC_API void __cdecl LF_MeshOpt_OptimizeVertexCache(
    uint32_t* destination,
    const uint32_t* indices,
    uint32_t index_count,
    uint32_t vertex_count);

LFC_API uint32_t __cdecl LF_MeshOpt_OptimizeVertexFetchRemap(
    uint32_t* destination,
    const uint32_t* indices,
    uint32_t index_count,
    uint32_t vertex_count);

LFC_API void __cdecl LF_MeshOpt_RemapIndexBuffer(
    uint32_t* destination,
    const uint32_t* indices,
    uint32_t index_count,
    const uint32_t* remap);

LFC_API void __cdecl LF_MeshOpt_RemapVertexBuffer(
    void* destination,
    const void* vertices,
    uint32_t vertex_count,
    uint32_t vertex_size_bytes,
    const uint32_t* remap);

LFC_API float __cdecl LF_MeshOpt_SimplifyScale(
    const float* vertex_positions,
    uint32_t vertex_count,
    uint32_t vertex_positions_stride_bytes);

LFC_API uint32_t __cdecl LF_MeshOpt_Simplify(
    uint32_t* destination,
    const uint32_t* indices,
    uint32_t index_count,
    const float* vertex_positions,
    uint32_t vertex_count,
    uint32_t vertex_positions_stride_bytes,
    uint32_t target_index_count,
    float target_error,
    uint32_t options,
    float* result_error);

LFC_API uint32_t __cdecl LF_MeshOpt_SimplifySloppy(
    uint32_t* destination,
    const uint32_t* indices,
    uint32_t index_count,
    const float* vertex_positions,
    uint32_t vertex_count,
    uint32_t vertex_positions_stride_bytes,
    uint32_t target_index_count,
    float target_error,
    float* result_error);

LFC_API uint32_t __cdecl LF_MeshOpt_SimplifySloppyLocked(
    uint32_t* destination,
    const uint32_t* indices,
    uint32_t index_count,
    const float* vertex_positions,
    uint32_t vertex_count,
    uint32_t vertex_positions_stride_bytes,
    const uint8_t* vertex_lock,
    uint32_t target_index_count,
    float target_error,
    float* result_error);

LFC_API void __cdecl LF_MeshOpt_GeneratePositionRemap(
    uint32_t* destination,
    const float* vertex_positions,
    uint32_t vertex_count,
    uint32_t vertex_positions_stride_bytes);

LFC_API uint32_t __cdecl LF_MeshOpt_BuildMeshletsBound(
    uint32_t index_count,
    uint32_t max_vertices,
    uint32_t max_triangles);

LFC_API uint32_t __cdecl LF_MeshOpt_BuildMeshletsFlex(
    LF_MeshOpt_Meshlet* meshlets,
    uint32_t* meshlet_vertices,
    uint8_t* meshlet_triangles,
    const uint32_t* indices,
    uint32_t index_count,
    const float* vertex_positions,
    uint32_t vertex_count,
    uint32_t vertex_positions_stride_bytes,
    uint32_t max_vertices,
    uint32_t min_triangles,
    uint32_t max_triangles,
    float cone_weight,
    float split_factor);

LFC_API uint32_t __cdecl LF_MeshOpt_BuildMeshletsSpatial(
    LF_MeshOpt_Meshlet* meshlets,
    uint32_t* meshlet_vertices,
    uint8_t* meshlet_triangles,
    const uint32_t* indices,
    uint32_t index_count,
    const float* vertex_positions,
    uint32_t vertex_count,
    uint32_t vertex_positions_stride_bytes,
    uint32_t max_vertices,
    uint32_t min_triangles,
    uint32_t max_triangles,
    float fill_weight);

LFC_API LF_MeshOpt_Bounds __cdecl LF_MeshOpt_ComputeClusterBounds(
    const uint32_t* indices,
    uint32_t index_count,
    const float* vertex_positions,
    uint32_t vertex_count,
    uint32_t vertex_positions_stride_bytes);

LFC_API uint32_t __cdecl LF_MeshOpt_ExtractMeshletIndices(
    uint32_t* vertices,
    uint8_t* triangles,
    const uint32_t* indices,
    uint32_t index_count);

LFC_API uint32_t __cdecl LF_MeshOpt_PartitionClusters(
    uint32_t* destination,
    const uint32_t* cluster_indices,
    uint32_t total_index_count,
    const uint32_t* cluster_index_counts,
    uint32_t cluster_count,
    const float* vertex_positions,
    uint32_t vertex_count,
    uint32_t vertex_positions_stride_bytes,
    uint32_t target_partition_size);

LFC_API void __cdecl LF_MeshOpt_OptimizeMeshlet(
    uint32_t* meshlet_vertices,
    uint8_t* meshlet_triangles,
    uint32_t triangle_count,
    uint32_t vertex_count);

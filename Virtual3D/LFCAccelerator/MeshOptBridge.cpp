#include "pch.h"
#include "MeshOptBridge.h"

#include "../VirtualEngine/Native/third_party/meshoptimizer/src/meshoptimizer.h"

LFC_API uint32_t LF_MeshOpt_SimplifyWithAttributes(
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
    float* result_error)
{
    const size_t outCount = meshopt_simplifyWithAttributes(
        destination,
        indices,
        index_count,
        vertex_positions,
        vertex_count,
        vertex_positions_stride_bytes,
        vertex_attributes,
        vertex_attributes_stride_bytes,
        attribute_weights,
        attribute_count,
        nullptr,
        target_index_count,
        target_error,
        options,
        result_error);

    return static_cast<uint32_t>(outCount);
}

LFC_API uint32_t LF_MeshOpt_SimplifyWithAttributesLocked(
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
    float* result_error)
{
    const size_t outCount = meshopt_simplifyWithAttributes(
        destination,
        indices,
        index_count,
        vertex_positions,
        vertex_count,
        vertex_positions_stride_bytes,
        vertex_attributes,
        vertex_attributes_stride_bytes,
        attribute_weights,
        attribute_count,
        vertex_lock,
        target_index_count,
        target_error,
        options,
        result_error);

    return static_cast<uint32_t>(outCount);
}

LFC_API uint32_t LF_MeshOpt_SimplifyWithUpdate(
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
    float* result_error)
{
    const size_t outCount = meshopt_simplifyWithUpdate(
        indices,
        index_count,
        vertex_positions,
        vertex_count,
        vertex_positions_stride_bytes,
        vertex_attributes,
        vertex_attributes_stride_bytes,
        attribute_weights,
        attribute_count,
        vertex_lock,
        target_index_count,
        target_error,
        options,
        result_error);

    return static_cast<uint32_t>(outCount);
}

LFC_API void LF_MeshOpt_OptimizeVertexCache(
    uint32_t* destination,
    const uint32_t* indices,
    uint32_t index_count,
    uint32_t vertex_count)
{
    meshopt_optimizeVertexCache(destination, indices, index_count, vertex_count);
}

LFC_API uint32_t LF_MeshOpt_OptimizeVertexFetchRemap(
    uint32_t* destination,
    const uint32_t* indices,
    uint32_t index_count,
    uint32_t vertex_count)
{
    return static_cast<uint32_t>(meshopt_optimizeVertexFetchRemap(
        destination,
        indices,
        index_count,
        vertex_count));
}

LFC_API void LF_MeshOpt_RemapIndexBuffer(
    uint32_t* destination,
    const uint32_t* indices,
    uint32_t index_count,
    const uint32_t* remap)
{
    meshopt_remapIndexBuffer(destination, indices, index_count, remap);
}

LFC_API void LF_MeshOpt_RemapVertexBuffer(
    void* destination,
    const void* vertices,
    uint32_t vertex_count,
    uint32_t vertex_size_bytes,
    const uint32_t* remap)
{
    meshopt_remapVertexBuffer(destination, vertices, vertex_count, vertex_size_bytes, remap);
}

LFC_API float LF_MeshOpt_SimplifyScale(
    const float* vertex_positions,
    uint32_t vertex_count,
    uint32_t vertex_positions_stride_bytes)
{
    return meshopt_simplifyScale(vertex_positions, vertex_count, vertex_positions_stride_bytes);
}

LFC_API uint32_t LF_MeshOpt_Simplify(
    uint32_t* destination,
    const uint32_t* indices,
    uint32_t index_count,
    const float* vertex_positions,
    uint32_t vertex_count,
    uint32_t vertex_positions_stride_bytes,
    uint32_t target_index_count,
    float target_error,
    uint32_t options,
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

    return static_cast<uint32_t>(outCount);
}

LFC_API uint32_t LF_MeshOpt_SimplifySloppy(
    uint32_t* destination,
    const uint32_t* indices,
    uint32_t index_count,
    const float* vertex_positions,
    uint32_t vertex_count,
    uint32_t vertex_positions_stride_bytes,
    uint32_t target_index_count,
    float target_error,
    float* result_error)
{
    const size_t outCount = meshopt_simplifySloppy(
        destination,
        indices,
        index_count,
        vertex_positions,
        vertex_count,
        vertex_positions_stride_bytes,
        target_index_count,
        target_error,
        result_error);

    return static_cast<uint32_t>(outCount);
}

LFC_API uint32_t LF_MeshOpt_SimplifySloppyLocked(
    uint32_t* destination,
    const uint32_t* indices,
    uint32_t index_count,
    const float* vertex_positions,
    uint32_t vertex_count,
    uint32_t vertex_positions_stride_bytes,
    const uint8_t* vertex_lock,
    uint32_t target_index_count,
    float target_error,
    float* result_error)
{
    const size_t outCount = meshopt_simplifySloppy(
        destination,
        indices,
        index_count,
        vertex_positions,
        vertex_count,
        vertex_positions_stride_bytes,
        vertex_lock,
        target_index_count,
        target_error,
        result_error);

    return static_cast<uint32_t>(outCount);
}

LFC_API void LF_MeshOpt_GeneratePositionRemap(
    uint32_t* destination,
    const float* vertex_positions,
    uint32_t vertex_count,
    uint32_t vertex_positions_stride_bytes)
{
    meshopt_generatePositionRemap(destination, vertex_positions, vertex_count, vertex_positions_stride_bytes);
}

LFC_API uint32_t LF_MeshOpt_BuildMeshletsBound(
    uint32_t index_count,
    uint32_t max_vertices,
    uint32_t max_triangles)
{
    return static_cast<uint32_t>(meshopt_buildMeshletsBound(index_count, max_vertices, max_triangles));
}

LFC_API uint32_t LF_MeshOpt_BuildMeshletsFlex(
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
    float split_factor)
{
    return static_cast<uint32_t>(meshopt_buildMeshletsFlex(
        reinterpret_cast<meshopt_Meshlet*>(meshlets),
        meshlet_vertices,
        meshlet_triangles,
        indices,
        index_count,
        vertex_positions,
        vertex_count,
        vertex_positions_stride_bytes,
        max_vertices,
        min_triangles,
        max_triangles,
        cone_weight,
        split_factor));
}

LFC_API uint32_t LF_MeshOpt_BuildMeshletsSpatial(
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
    float fill_weight)
{
    return static_cast<uint32_t>(meshopt_buildMeshletsSpatial(
        reinterpret_cast<meshopt_Meshlet*>(meshlets),
        meshlet_vertices,
        meshlet_triangles,
        indices,
        index_count,
        vertex_positions,
        vertex_count,
        vertex_positions_stride_bytes,
        max_vertices,
        min_triangles,
        max_triangles,
        fill_weight));
}

LFC_API LF_MeshOpt_Bounds LF_MeshOpt_ComputeClusterBounds(
    const uint32_t* indices,
    uint32_t index_count,
    const float* vertex_positions,
    uint32_t vertex_count,
    uint32_t vertex_positions_stride_bytes)
{
    const meshopt_Bounds bounds = meshopt_computeClusterBounds(
        indices,
        index_count,
        vertex_positions,
        vertex_count,
        vertex_positions_stride_bytes);

    LF_MeshOpt_Bounds result = {};
    memcpy(result.center, bounds.center, sizeof(result.center));
    result.radius = bounds.radius;
    memcpy(result.cone_apex, bounds.cone_apex, sizeof(result.cone_apex));
    memcpy(result.cone_axis, bounds.cone_axis, sizeof(result.cone_axis));
    result.cone_cutoff = bounds.cone_cutoff;
    memcpy(result.cone_axis_s8, bounds.cone_axis_s8, sizeof(result.cone_axis_s8));
    result.cone_cutoff_s8 = bounds.cone_cutoff_s8;
    return result;
}

LFC_API uint32_t LF_MeshOpt_ExtractMeshletIndices(
    uint32_t* vertices,
    uint8_t* triangles,
    const uint32_t* indices,
    uint32_t index_count)
{
    return static_cast<uint32_t>(meshopt_extractMeshletIndices(vertices, triangles, indices, index_count));
}

LFC_API uint32_t LF_MeshOpt_PartitionClusters(
    uint32_t* destination,
    const uint32_t* cluster_indices,
    uint32_t total_index_count,
    const uint32_t* cluster_index_counts,
    uint32_t cluster_count,
    const float* vertex_positions,
    uint32_t vertex_count,
    uint32_t vertex_positions_stride_bytes,
    uint32_t target_partition_size)
{
    return static_cast<uint32_t>(meshopt_partitionClusters(
        destination,
        cluster_indices,
        total_index_count,
        cluster_index_counts,
        cluster_count,
        vertex_positions,
        vertex_count,
        vertex_positions_stride_bytes,
        target_partition_size));
}

LFC_API void LF_MeshOpt_OptimizeMeshlet(
    uint32_t* meshlet_vertices,
    uint8_t* meshlet_triangles,
    uint32_t triangle_count,
    uint32_t vertex_count)
{
    meshopt_optimizeMeshlet(meshlet_vertices, meshlet_triangles, triangle_count, vertex_count);
}

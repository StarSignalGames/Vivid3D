cmake_minimum_required(VERSION 3.16)
project(MeshOptNative LANGUAGES CXX)

set(MESHOPT_DIR "${CMAKE_CURRENT_SOURCE_DIR}/../third_party/meshoptimizer")

add_library(meshoptimizer STATIC
    "${MESHOPT_DIR}/src/allocator.cpp"
    "${MESHOPT_DIR}/src/clusterizer.cpp"
    "${MESHOPT_DIR}/src/indexcodec.cpp"
    "${MESHOPT_DIR}/src/indexgenerator.cpp"
    "${MESHOPT_DIR}/src/overdrawoptimizer.cpp"
    "${MESHOPT_DIR}/src/partition.cpp"
    "${MESHOPT_DIR}/src/quantization.cpp"
    "${MESHOPT_DIR}/src/rasterizer.cpp"
    "${MESHOPT_DIR}/src/remesher.cpp"
    "${MESHOPT_DIR}/src/simplifier.cpp"
    "${MESHOPT_DIR}/src/tangentspace.cpp"
    "${MESHOPT_DIR}/src/spatialorder.cpp"
    "${MESHOPT_DIR}/src/stripifier.cpp"
    "${MESHOPT_DIR}/src/vcacheoptimizer.cpp"
    "${MESHOPT_DIR}/src/vertexcodec.cpp"
    "${MESHOPT_DIR}/src/vertexfilter.cpp"
    "${MESHOPT_DIR}/src/vfetchoptimizer.cpp"
)

target_include_directories(meshoptimizer PUBLIC "${MESHOPT_DIR}/src")
target_compile_features(meshoptimizer PUBLIC cxx_std_11)

add_library(MeshOptNative SHARED MeshOptBridge.cpp)
target_compile_definitions(MeshOptNative PRIVATE MESHOPT_BRIDGE_EXPORTS)
target_link_libraries(MeshOptNative PRIVATE meshoptimizer)
target_include_directories(MeshOptNative PRIVATE "${MESHOPT_DIR}/src")

if(MSVC)
    target_compile_options(meshoptimizer PRIVATE /O2 /W3)
    target_compile_options(MeshOptNative PRIVATE /O2 /W3)
endif()

set_target_properties(MeshOptNative PROPERTIES
    RUNTIME_OUTPUT_DIRECTORY "${CMAKE_BINARY_DIR}/bin"
    RUNTIME_OUTPUT_DIRECTORY_RELEASE "${CMAKE_BINARY_DIR}/bin"
)

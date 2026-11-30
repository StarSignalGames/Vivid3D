// PortingNotes.hlsli
//
// Comments-only reference for the GLSL (ShadersVK) -> HLSL (ShadersDX) port of the
// CORE deferred raster pipeline (visibility buffer / vis-resolve / clustered deferred
// lighting / shadows / post). No declarations here are compiled into any shader;
// this file documents the conventions applied consistently across every .hlsl file
// in this directory so the mapping back to the Vulkan source is unambiguous.
//
// ---------------------------------------------------------------------------
// 1. Descriptor binding model (Vulkan set/binding -> DX12 space/register)
// ---------------------------------------------------------------------------
//   Vulkan `layout(set = S, binding = B)` maps to DX12 `space S`, register number B.
//     - `space0` is the default HLSL space and its qualifier is omitted for brevity
//       (i.e. `register(tB)` == `register(tB, space0)`).
//     - Non-zero sets always carry an explicit `, spaceS` suffix.
//
//   Resource-type -> HLSL register letter:
//     - `uniform sampler2D/sampler3D/samplerCube X` (combined image sampler)
//         -> `Texture2D/3D/Cube X : register(tB, spaceS);`
//            `SamplerState X_s      : register(sB, spaceS);` (same binding number B
//             reserves both the tB slot and the sB slot - this mirrors how a single
//             Vulkan binding backs both the image view and the sampler).
//            Sample with `X.Sample(X_s, uv)` / `X.SampleLevel(X_s, uv, lod)` / etc.
//     - `readonly buffer` (SSBO, std430) -> `StructuredBuffer<T> : register(tB, spaceS);`
//     - `buffer` (read-write SSBO)        -> `RWStructuredBuffer<T> : register(uB, spaceS);`
//     - `uniform image2D` (storage image, read-write or write-only)
//                                         -> `RWTexture2D<T> : register(uB, spaceS);`
//     - `readonly uniform image2D` (load-only storage image, e.g. the vis-buffer)
//                                         -> `Texture2D<T> : register(tB, spaceS);` and
//            sampled with `.Load(int3(xy, 0))`. This is more idiomatic DX12 (SRV instead
//            of forcing a UAV for a resource the shader never writes) while preserving
//            identical `imageLoad` semantics.
//     - `uniform Block { ... } name;` (a real UBO, not a push_constant)
//                                         -> `cbuffer Block : register(bB, spaceS) { ... }`
//     - `layout(push_constant) uniform Constants { ... } push;`
//                                         -> `cbuffer PushConstants : register(b0) { ... }`
//            Push constants have no Vulkan set/binding, so they always land on b0/space0.
//            All fields keep their original declaration order so the byte layout matches
//            the Vulkan push constant block exactly (see section 3).
//
//   Bindless / unbounded arrays (`uniform sampler2D uTextures[1024]` or `[]`):
//     -> `Texture2D uTextures[1024] : register(t0, spaceS);` (or `[]` for unbounded)
//        `SamplerState uTextures_s  : register(s0, spaceS);` (one static sampler shared
//         by every element, matching how the engine always samples bindless textures with
//         the same wrap/filter state). Dynamic indices must be wrapped with
//         `NonUniformResourceIndex(idx)` (replaces GLSL `nonuniformEXT(idx)`).
//
// ---------------------------------------------------------------------------
// 2. Matrix convention: mul(M, v) == GLSL (M * v)
// ---------------------------------------------------------------------------
//   HLSL's default constant-buffer matrix packing is column-major, which stores a
//   float4x4 exactly like GLSL's mat4 (each 16-byte register holds one column). Given
//   identical raw bytes uploaded from the C#/native side, `M[row][col]` means the same
//   thing in both languages, and the `mul(M, v)` intrinsic performs the standard
//   row-times-column product - so `mul(M, v)` in HLSL reproduces GLSL's `M * v` with
//   NO transpose and NO `row_major` qualifier required. Matrix*matrix chains translate
//   the same way: GLSL `A * B` -> HLSL `mul(A, B)`.
//
//   The one GLSL idiom that needs care is building a 3x3 basis directly from three
//   basis vectors, `mat3(T, B, N) * v` (T/B/N as *columns*). HLSL's `float3x3(T, B, N)`
//   constructor instead takes T/B/N as *rows*, so the faithful translation is:
//       float3x3 TBN = float3x3(T, B, N);   // T,B,N as rows
//       result = mul(v, TBN);               // row-vector * matrix, NOT mul(TBN, v)
//   `mul(v, M)` (row-vector on the left) picks out `v.x*row0 + v.y*row1 + v.z*row2`,
//   which is exactly `T*v.x + B*v.y + N*v.z` == GLSL's `mat3(T,B,N) * v`.
//
//   Truncating a 4x4 to a 3x3 (`mat3(M4)` in GLSL) is a plain `(float3x3)M4` cast in
//   HLSL - both keep the upper-left 3x3 submatrix untouched.
//
// ---------------------------------------------------------------------------
// 3. Push constants / uniform blocks with explicit byte offsets
// ---------------------------------------------------------------------------
//   Where the GLSL source pins a field with `layout(offset = N)`, the HLSL cbuffer
//   uses `: packoffset(cR.C)` (R = N/16, C = x/y/z/w for N%16 in {0,4,8,12}) so the
//   byte offset is guaranteed even if a compiler's default packing would differ.
//   Everywhere else, fields are declared in the exact same order as the GLSL block and
//   rely on HLSL's default "don't cross a 16-byte register boundary" packing rule,
//   which - like GLSL std430/push_constant packing - packs trailing scalars into the
//   leftover components of a preceding vec2/vec3 register. Field order is never
//   reordered relative to the source.
//
// ---------------------------------------------------------------------------
// 4. GPU builtins
// ---------------------------------------------------------------------------
//   gl_VertexIndex          -> SV_VertexID (uint)
//   gl_InstanceIndex         -> SV_InstanceID (uint)
//   gl_Position               -> SV_Position (VS output)
//   gl_FragCoord.xy          -> input.svPosition.xy (PS input float4 : SV_Position).
//                                Both GLSL gl_FragCoord and D3D SV_Position use a
//                                pixel-center-at-.5 convention, so no offset correction
//                                is needed when porting `gl_FragCoord.xy` directly.
//   gl_FragDepth               -> SV_Depth (float PS output)
//   gl_PrimitiveID            -> SV_PrimitiveID (uint PS input)
//   gl_WorkGroupID / gl_GlobalInvocationID / gl_LocalInvocationID
//                              -> SV_GroupID / SV_DispatchThreadID / SV_GroupThreadID
//   layout(local_size_x=X,y=Y,z=Z) in;  -> [numthreads(X, Y, Z)]
//
// ---------------------------------------------------------------------------
// 5. Sampling / memory intrinsics
// ---------------------------------------------------------------------------
//   texture(s, uv)                  -> s.Sample(s_sampler, uv)
//   textureLod(s, uv, lod)           -> s.SampleLevel(s_sampler, uv, lod)
//   textureGrad(s, uv, dx, dy)       -> s.SampleGrad(s_sampler, uv, dx, dy)
//   texelFetch(s, coord, lod)        -> s.Load(int3(coord, lod)) / int4 for Texture3D-like
//   textureSize(s, lod)              -> s.GetDimensions(lod, w, h, levels) (or w,h for lod0)
//   imageLoad(img, coord)            -> img.Load(coord) (SRV) or img[coord] (UAV)
//   imageStore(img, coord, val)      -> img[coord] = val;
//   imageSize(img)                   -> img.GetDimensions(w, h) [+d for 3D]
//   dFdx/dFdy                        -> ddx/ddy
//   atomicAdd(x, y)                  -> InterlockedAdd(x, y, outOriginalValue)
//   mix(a,b,t) / clamp / fract        -> lerp(a,b,t) / clamp / frac
//   inversesqrt                       -> rsqrt
//
// ---------------------------------------------------------------------------
// 6. GPU virtual addresses (GL_EXT_buffer_reference) -> bindless heap indices
// ---------------------------------------------------------------------------
//   The Vulkan vertex-pulling path declares a `buffer_reference` "VertexBuffer" type and
//   stores a raw 64-bit GPU virtual address per instance (`instance.vertexAddress`) that
//   is dereferenced directly in the shader (`VertexBuffer(addr)[index]`). DX12 has no
//   equivalent raw-pointer buffer type in portable HLSL, so this port replaces the GPU VA
//   with an SM6.6 **bindless descriptor heap index**: the low 32 bits of the same 64-bit
//   field now hold an index into the global resource descriptor heap for a
//   `StructuredBuffer<VertexData>` describing that mesh's vertex stream. The field keeps
//   its original name, type (uint64_t), and position in every struct/push-constant block
//   so the CPU-side upload size and layout are byte-identical to the Vulkan build; only
//   the *meaning* of the bits changes (heap index instead of virtual address). See
//   `Common/Bindings.hlsli` for the `VertexData` struct and the `LoadVertexBuffer()`
//   helper that performs `ResourceDescriptorHeap[NonUniformResourceIndex(heapIndex)]`.
//   Shaders using this helper require DXC target `lib_6_6`/`*_6_6` with dynamic resources
//   enabled (`-enable-16bit-types` not required; dynamic resource binding is a SM6.6
//   feature independent of 16-bit types).
//
// ---------------------------------------------------------------------------
// 7. 16-bit float types (GL_EXT_shader_explicit_arithmetic_types_float16)
// ---------------------------------------------------------------------------
//   `float16_t` / `f16vec3` / `f16mat3` are widened to plain `float` / `float3` / `float3x3`
//   in this port. HLSL's `min16float` family is not guaranteed bit-exact across vendors
//   the same way GLSL's explicit float16 extension is, and the values here (tangent-space
//   normals, albedo, roughness/metallic/ao) do not depend on wrap-around or precision
//   truncation behavior - only on saving bandwidth, which DXIL's compiler-driven register
//   allocation handles adequately at `float` precision. Anywhere the source relies on an
//   explicit `hf` literal suffix or float16 clamp range, the HLSL port uses the equivalent
//   plain-float literal/clamp instead.
//
// ---------------------------------------------------------------------------
// 8. Y axis / clip space
// ---------------------------------------------------------------------------
//   Vulkan NDC is +Y up in view space projected the usual way, but this engine's Vulkan
//   backend already flips clip-space Y at the end of several vertex shaders (skybox.vert)
//   to compensate for its own viewport convention; D3D12 clip space is +Y down natively
//   with no such per-shader flip normally needed. Each ported vertex shader below documents
//   whether/why a Y flip is applied so the DX12 output matches the Vulkan visual result
//   exactly (mirroring the source's own flip decisions rather than introducing new ones).
//   `fullscreen.vert.hlsl` is the one shader that must introduce a NEW flip (per the task
//   spec) because it derives NDC purely from SV_VertexID with no source-side flip to mirror.
//
// ---------------------------------------------------------------------------
// 9. Entry points
// ---------------------------------------------------------------------------
//   Every shader stage uses `main` as its entry point (matches ShadersVK GLSL and the
//   existing Draw2D DX12 ports), so DXC compilation always uses `-E main`.

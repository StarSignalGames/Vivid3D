# ShadersDX — DirectX 12 (DXIL) sources

HLSL ports of VirtualEngine shaders from `ShadersVK/`, compiled to DXIL with **DXC** (`dxc.exe`).

Naming mirrors Vulkan sources with an `.hlsl` suffix (`default.vert` → `default.vert.hlsl`). Entry point for all stages: **`main`**.

Shared conventions: `Common/PortingNotes.hlsli`, `Common/Bindings.hlsli`, `Common/Draw2D.hlsli`.

## Included set (UI + deferred + SSR/GTAO)

### Draw2D / UI
| File | Role |
|------|------|
| `default.vert.hlsl` / `default.frag.hlsl` | Textured quads |
| `rounded_rect.frag.hlsl` | Rounded rect + optional glass blur |
| `blur_chromatic.frag.hlsl` | Blur + chromatic aberration |

### Deferred core
| File | Role |
|------|------|
| `fullscreen.vert.hlsl` | Fullscreen triangle (**Y-flipped** for D3D clip space) |
| `vis_buffer.vert.hlsl` / `vis_buffer.frag.hlsl` | Visibility buffer pass |
| `vis_resolve.frag.hlsl` | Vis → G-buffer resolve |
| `deferred_light_clustered.frag.hlsl` | Clustered deferred lighting (+ GTAO sample) |
| `instance_cull.comp.hlsl` | GPU instance cull |
| `hiz_downsample.comp.hlsl` | Hi-Z pyramid |
| `cluster_generate.comp.hlsl` / `cluster_cull.comp.hlsl` | Light clusters |
| `shadow_bf.vert.hlsl` / `shadow_bf.frag.hlsl` / `shadow_bf_2d.vert.hlsl` | Shadow maps |
| `skybox.*` / `grid.*` / `gizmo.*` | Sky / editor helpers |
| `tonemap.frag.hlsl` | Tone map |
| `pbrbf.vert.hlsl` / `pbrbf.frag.hlsl` | PBR forward path |
| `bloom_prefilter.frag.hlsl` / `bloom_blur.comp.hlsl` / `bloom_composite.frag.hlsl` | Emissive bloom |
| `lighting_upsample.frag.hlsl` / `gbuffer_upsample.frag.hlsl` | Half-res upsample |

### SSR / GTAO
| File | Role |
|------|------|
| `gtao.comp.hlsl` | Ground-truth ambient occlusion |
| `cinematic_ssr.comp.hlsl` | Primary SSR (`CinematicSSR`) |
| `ssr.comp.hlsl` / `ssr_depth_pyramid.comp.hlsl` / `ssr_blur.comp.hlsl` / `ssr_composite.comp.hlsl` | Classic SSR chain |

### Includes
`Common/directional_csm.hlsli`, `vsm_*.hlsli`, `volumetric_common.hlsli`

**Not ported yet:** particles, RT (`rt_*`), ODO mesh shaders, terrain, VRS, DoF, volumetrics inject/blur (helpers only via include), skinning, hybrid compose/denoise.

## Binding model

| Vulkan | DX12 |
|--------|------|
| `push_constant` | `cbuffer PushConstants : register(b0)` — same byte layout |
| `set=S, binding=B` sampler | `Texture2D … : register(tB, spaceS)` + `SamplerState … : register(sB, spaceS)` |
| storage image binding B | `RWTexture2D … : register(uB)` (or space as noted in file header) |
| SSBO | `StructuredBuffer` / `RWStructuredBuffer` |

Draw2D push blob: offset 0 = `float4x4 projection` (VS); offset 64+ = frag fields (`_padProjection` in frag shaders keeps alignment).

Matrix multiply: `mul(M, v)` ≈ GLSL `M * v` when matrices match the C# column layout (`column_major` used where packoffsets matter).

## Y-flip

- **Draw2D:** orthographic projection from C# — no shader Y-flip.
- **Fullscreen post:** `fullscreen.vert.hlsl` flips `pos.y` for D3D12 clip space.
- **SSR/GTAO reconstruct:** keep the same NDC Y flips as the Vulkan sources (authored against OpenGL-style view depth).

## Compile (DXC)

```bat
dxc -T vs_6_0 -E main -I . -Fo default.vert.dxil default.vert.hlsl
dxc -T ps_6_0 -E main -I . -Fo default.frag.dxil default.frag.hlsl
dxc -T ps_6_0 -E main -I . -Fo deferred_light_clustered.frag.dxil deferred_light_clustered.frag.hlsl
dxc -T cs_6_0 -E main -I . -Fo gtao.comp.dxil gtao.comp.hlsl
dxc -T cs_6_0 -E main -I . -Fo cinematic_ssr.comp.dxil cinematic_ssr.comp.hlsl
```

Profiles: `vs_6_0` / `ps_6_0` / `cs_6_0` for most shaders. Use **`*_6_6`** for bindless vertex-pulling (`vis_buffer.*`, `vis_resolve.frag`, `shadow_bf*.vert`, `instance_cull.comp`) — they call `ResourceDescriptorHeap` via `LoadVertexBuffer`.

### DX12 space remaps (vs Vulkan set 2)

Unbounded HLSL arrays cannot share a register space with other SRVs. In `deferred_light_clustered.frag.hlsl`:

| Vulkan | DX12 |
|--------|------|
| set 2, binding 0 — cube shadows `[16]` | `space3`, `t0` unbounded |
| set 2, binding 1 — 2D shadows `[16]` | `space4`, `t0` unbounded |
| set 2, bindings 2–7 — VSM + CSM | `space2`, same binding numbers |

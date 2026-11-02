using System;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;
using OpenTK.Mathematics;

namespace Virtual3D.Draw
{
    /// <summary>64-byte RT / raster vertex — must match shadersVK rt_chit Vertex layout.</summary>
    [StructLayout(LayoutKind.Sequential, Size = 64, Pack = 4)]
    public struct RTVertex
    {
        public Vector3 Pos;
        public uint Normal;
        public Vector2 UV;
        public uint Tangent;
        public uint Color;
        public Vector4i BoneIndices;
        public Vector4 BoneWeights;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RTAabb
    {
        public float MinX, MinY, MinZ;
        public float MaxX, MaxY, MaxZ;
    }

    public static class MaterialFlags
    {
        public const int InvertRoughness = 1;
        public const int CustomGraph = 2;
        public const int HasLightmap = 4;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RTMaterialData
    {
        public Vector4 AlbedoColor;   // 0-15
        public Vector3 EmissiveColor; // 16-27
        public float Metallic;        // 28-31
        public float Roughness;       // 32-35
        public float AO;              // 36-39
        public float HeightScale;     // 40-43
        public int AlbedoMapIdx;      // 44-47
        public int NormalMapIdx;      // 48-51
        public int MetallicMapIdx;    // 52-55
        public int RoughnessMapIdx;   // 56-59
        public int AOMapIdx;          // 60-63
        public int Flags;             // 64-67
        public int EmissiveMapIdx;    // 68-71
        public int HeightMapIdx;      // 72-75
        public int LightmapMapIdx;    // 76-79 (Total 80)
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MeshData
    {
        public uint VertexOffset;
        public uint IndexOffset;
        public uint Padding1, Padding2;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct InstanceData
    {
        public Matrix4 Model;
        public Matrix4 NormalMatrix;
        public Matrix4 PrevModel;
        public uint MeshIndex;
        public uint MaterialIndex;
        public ulong VertexAddress;
        public ulong PrevVertexAddress;
        public ulong Flags; // Bit 0: skeletal source. Kept as 64-bit to match shader std430 layout.
    }
 
    public struct InstanceVertexData
    {
        public Matrix4 ModelView;
        public Matrix4 PrevModel;
        public uint InstanceID;   
        public uint Pad0, Pad1, Pad2;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct CulledInstanceData
    {
        public Matrix4 ModelView;
        public uint InstanceID;
        public uint Pad0, Pad1, Pad2; 
    }

    // Mirrors VkDrawIndexedIndirectCommand exactly — do NOT reorder fields
    [StructLayout(LayoutKind.Sequential)]
    public struct DrawIndexedIndirectCommand
    {
        public uint IndexCount;
        public uint InstanceCount;
        public uint FirstIndex;
        public int  VertexOffset;
        public uint FirstInstance;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MeshTaskDispatchCommand
    {
        public uint GroupCountX;
        public uint GroupCountY;
        public uint GroupCountZ;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MeshGroupBounds
    {
        /// <summary>Local-space AABB min (xyz). Matches mesh.LocalAABB — same source as GPU BVH.</summary>
        public Vector4 AabbMin;
        /// <summary>Local-space AABB max (xyz).</summary>
        public Vector4 AabbMax;
        public uint    GroupIndex;   // matches draw command index
        /// <summary>Reserved (meshlet path unused for frustum; kept for SSBO layout stability).</summary>
        public uint MeshletCount;
        /// <summary>Reserved meshlet sphere start index.</summary>
        public uint MeshletOffset;
        public uint Pad;
    }

    /// <summary>
    /// Runtime ODO group metadata used for frontier cut selection.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct OdoGroupData
    {
        public float Error;
        public uint Depth;
        public uint ClusterStart;
        public uint ClusterCount;
    }

    /// <summary>
    /// Runtime ODO cluster metadata uploaded once per registered ODO mesh asset.
    /// FirstIndex and VertexStart point into ODO-owned compact index/vertex buffers.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct OdoClusterData
    {
        public uint FirstIndex;
        public uint IndexCount;
        public uint VertexStart;
        public uint VertexCount;
        public int GroupIndex;
        public int RefinedGroupIndex;
        public float Padding0;
        public float Padding1;

        public Vector4 LocalSphere;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct OdoClusterVertexData
    {
        public uint SourceVertexIndex;
        public Vector3 Position;
        public Vector3 MorphTargetPosition;
        public uint PackedNormal;
        public Vector2 UV;
        public uint PackedTangent;
        public uint PackedColor;
        public Vector2 LightmapUV;
    }

    /// <summary>
    /// ODO selection candidate.
    /// Both CPU and compute selection operate from root-group candidates; CPU traversal
    /// maintains per-instance dedupe separately.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct OdoInstanceRef
    {
        public Matrix4 Model;
        public Matrix4 NormalMatrix;
        public Matrix4 PrevModel;

        public uint MaterialIndex;
        public int GroupIndex;
        public uint InstanceKey;
        /// <summary>Bit0 skeletal, bit1 skip environment mapping.</summary>
        public uint Flags;
    }

    /// <summary>
    /// Per-draw payload written by the ODO selection compute pass and then consumed by
    /// ODO vis-buffer rasterization and the ODO branch in resolve.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct OdoVisibleClusterInstance
    {
        public Matrix4 Model;
        public uint TaggedInstanceId;
        public float MorphFactor;
        public uint MaterialIndex;
        public uint ClusterIndex;

        public Matrix4 NormalMatrix;
        public Matrix4 PrevModel;
        /// <summary>Bit0 skeletal, bit1 skip environment mapping.</summary>
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ResolveMaterialData
    {
        public Vector4 AlbedoColor;
        public int AlbedoMapIdx;
        public int NormalMapIdx;
        public int MetallicMapIdx;
        public int RoughnessMapIdx;
        public float Metallic;
        public float Roughness;
        public float PaddingA, PaddingB;
        public Vector4 Pad1, Pad2, Pad3, Pad4;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RTGeometryInfo
    {
        public ulong VertexAddress;   // 0-7
        public ulong IndexAddress;    // 8-15
        public int MaterialIdx;       // 16-19
        public int BoneOffset;        // 20-23
        public int IndexCount;        // 24-27
        public int VertexCount;       // 28-31
    }

    /// <summary>One BLAS plus the index range it was built from. Extra chunks share the mesh vertex buffer.</summary>
    public sealed class MeshBlasChunk
    {
        public AccelerationStructureKHR Blas;
        public VulkanBuffer? IndexBuffer;
        public uint IndexCount;
        /// <summary>Local-space bounds of this chunk (for TLAS frustum / distance cull).</summary>
        public Virtual3D.Core.BoundingBox LocalAABB;
    }

    public class VulkanMeshResource : IDisposable
    {
        public VulkanBuffer VertexBuffer;
        public VulkanBuffer IndexBuffer;
        public VulkanBuffer? AabbBuffer;
        public uint IndexCount;
        public AccelerationStructureKHR BLAS;
        /// <summary>Set once. Null means one BLAS over the full index buffer.</summary>
        public bool ChunksPlanned;
        /// <summary>Sparse-mesh parts. Length is at least 2 when splitting won.</summary>
        public MeshBlasChunk[]? Chunks;
        /// <summary>Chunk whose BLAS build is quarantined. -1 when none.</summary>
        public int InFlightChunk = -1;

        public void Dispose()
        {
            VertexBuffer.Dispose();
            IndexBuffer.Dispose();
            AabbBuffer?.Dispose();
        }
    }

    public class VulkanSkeletalInstance : IDisposable
    {
        public VulkanBuffer[] SkinnedVertexBuffers = new VulkanBuffer[2];
        /// <summary>Host-visible copy of the latest GPU-skinned vertices (64-byte RTVertex stride).</summary>
        public VulkanBuffer? PickReadbackBuffer;
        public AccelerationStructureKHR BLAS;
        public VulkanBuffer ScratchBuffer;
        public int CurrentBufferIndex = 0;
        /// <summary>
        /// Frame index on which the raster graphics CB recorded GPU skinning into
        /// <see cref="CurrentBuffer"/>. RT must not ping-pong again that frame — vis and
        /// rain height already captured this address, and rewriting the skinning
        /// descriptor set would make the recorded raster dispatch write the other slot.
        /// </summary>
        public int LastRasterSkinFrame = -1;
        /// <summary>
        /// When <see cref="GameRenderer.DebugBindPoseNoSkinning"/> is on, skin once into
        /// <see cref="CurrentBuffer"/> then skip further dispatches until invalidated.
        /// </summary>
        public bool FrozenBindPoseSkinValid;

        public VulkanBuffer CurrentBuffer => SkinnedVertexBuffers[CurrentBufferIndex];
        public VulkanBuffer PrevBuffer => SkinnedVertexBuffers[(CurrentBufferIndex + 1) % 2];

        public void Dispose()
        {
            foreach (var b in SkinnedVertexBuffers) b?.Dispose();
            PickReadbackBuffer?.Dispose();
            ScratchBuffer.Dispose();
        }
    }

    public class VulkanTextureResource : IDisposable
    {
        public Image Image;
        public DeviceMemory Memory;
        public ImageView ImageView;
        public uint Width;
        public uint Height;
        public uint MipLevels = 1;
        public ImageLayout PreferredLayout = ImageLayout.ShaderReadOnlyOptimal;

        /// <summary>
        /// Destroy owned GPU image/view/memory. Pass dummy handles to skip placeholders.
        /// <see cref="Dispose"/> alone cannot free Vulkan objects without a device.
        /// </summary>
        public unsafe void Destroy(
            Silk.NET.Vulkan.Vk vk,
            Device device,
            ImageView dummyView,
            ImageView dummy2DView,
            Image dummyImage,
            Image dummy2DImage,
            DeviceMemory dummyMemory,
            DeviceMemory dummy2DMemory)
        {
            if (ImageView.Handle != 0
                && ImageView.Handle != dummyView.Handle
                && ImageView.Handle != dummy2DView.Handle)
            {
                vk.DestroyImageView(device, ImageView, null);
            }
            if (Image.Handle != 0
                && Image.Handle != dummyImage.Handle
                && Image.Handle != dummy2DImage.Handle)
            {
                vk.DestroyImage(device, Image, null);
            }
            if (Memory.Handle != 0
                && Memory.Handle != dummyMemory.Handle
                && Memory.Handle != dummy2DMemory.Handle)
            {
                vk.FreeMemory(device, Memory, null);
            }
            ImageView = default;
            Image = default;
            Memory = default;
            Width = 0;
            Height = 0;
            MipLevels = 1;
        }

        public void Dispose()
        {
            // Vulkan destroy requires device + dummy skip list — use Destroy(...).
        }
    }

    public class VulkanShadowCubemap : IDisposable
    {
        public Image Image;
        public DeviceMemory Memory;
        public ImageView CubeView;
        public ImageView[] FaceViews = new ImageView[6];
        /// <summary>RGB transmittance cube (opaque writes 1,1,1; transparent writes tinted T).</summary>
        public Image ColorImage;
        public DeviceMemory ColorMemory;
        public ImageView ColorCubeView;
        public ImageView[] ColorFaceViews = new ImageView[6];
        public uint Size;

        /// <summary>Clears handles after the owner called DestroyShadowCubemap.</summary>
        public void Dispose()
        {
            CubeView = default;
            ColorCubeView = default;
            Image = default;
            ColorImage = default;
            Memory = default;
            ColorMemory = default;
            Size = 0;
            for (int i = 0; i < FaceViews.Length; i++)
                FaceViews[i] = default;
            for (int i = 0; i < ColorFaceViews.Length; i++)
                ColorFaceViews[i] = default;
        }
    }

    public class VulkanShadow2DMap : IDisposable
    {
        public Image Image;
        public DeviceMemory Memory;
        public ImageView DepthView;
        public uint Size;

        /// <summary>Clears handles after the owner called DestroyShadow2DMap.</summary>
        public void Dispose()
        {
            Image = default;
            Memory = default;
            DepthView = default;
            Size = 0;
        }
    }
}

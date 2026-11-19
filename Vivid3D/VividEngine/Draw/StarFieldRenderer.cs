using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Silk.NET.Vulkan;
using Vivid3D.Draw.Particles;
using Vivid3D.Vulkan;

namespace Vivid3D.Draw
{
    /// <summary>One star: position, size, tint/brightness and its bindless sprite slot. 36 bytes, read per instance.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct StarVertex
    {
        public Vector3 Position;
        public float Size;
        public Vector4 Color;
        public uint Texture;
    }

    /// <summary>
    /// Draws every star in ONE instanced call. Stars are vertex data (one record each); each becomes a camera-facing
    /// quad sampling its sprite from the engine's bindless texture array. Blended additively, in the same dynamic
    /// rendering pass setup as the particle billboards (colour R16G16B16A16Sfloat, depth D32Sfloat read-only).
    /// Usage: SetStars(...) when the field changes, then Record(...) every frame inside an active rendering pass.
    /// </summary>
    public sealed unsafe class StarFieldRenderer : IDisposable
    {
        private const int PushBytes = 96;   // mat4 viewProj + vec4 camRight + vec4 camUp
        private const int StrideBytes = 36;

        private readonly Vk _vk;
        private readonly Device _device;
        private readonly PhysicalDevice _physicalDevice;

        private Pipeline _pipeline;
        private PipelineLayout _layout;
        private DescriptorSetLayout _texLayout;

        private VulkanBuffer? _vertices;
        private readonly List<VulkanBuffer> _retired = new();
        private int _count;

        /// <summary>The renderer the engine draws from (set when the raster manager is created). Scripts fill it.</summary>
        public static StarFieldRenderer? Current { get; set; }

        public StarFieldRenderer(VulkanRTContext context)
        {
            _vk = context.Vk;
            _device = context.Device;
            _physicalDevice = context.PhysicalDevice;
        }

        public bool HasStars => _count > 0;
        public int StarCount => _count;

        // ---- Star field around the camera: square cells, generated here, streamed in and out ----

        private sealed class StarKind
        {
            public Tex2D Texture = null!;
            public Vector4 Tint;
            public float Size;
            public float Weight;
            /// <summary>Bindless slot of Texture, resolved once and cached (-1 until resolved).</summary>
            public int Slot = -1;
        }

        private readonly List<StarKind> _kinds = new();
        private readonly Dictionary<long, StarVertex[]> _cellStars = new();
        private int _lastCx = int.MinValue;
        private int _lastCz = int.MinValue;
        private int _lastRadius = -1;
        private bool _loggedUnresolved;
        private (float, float, float, float, float) _lastShape;
        private bool _cellsDirty = true;

        /// <summary>Side length of one cell, world units.</summary>
        public float CellSize { get; set; } = 120f;
        /// <summary>Lowest and highest world Y of the star slab (stars sit below the play plane).</summary>
        public float MinY { get; set; } = -1230f;
        public float MaxY { get; set; } = -200f;
        /// <summary>Stars per cell per unit weight, scaled by cell area. 1 = the default density.</summary>
        public float Density { get; set; } = 1f;
        /// <summary>When above 0, every cell holds this many stars (spread by kind weight) instead of the area-based
        /// Density. Use with a large CellSize so one cell covers the view and holds thousands of stars.</summary>
        public float StarsPerCell { get; set; } = 0f;
        /// <summary>Per-star size variety: each star's size is scaled by a random factor in 1 +/- this.</summary>
        public float SizeVariance { get; set; } = 0.5f;
        /// <summary>Cells within this many cells of the camera are loaded.</summary>
        public int LoadRadius { get; set; } = 4;
        /// <summary>Cells beyond this many cells are dropped (larger than LoadRadius so edge cells don't churn).</summary>
        public int UnloadRadius { get; set; } = 6;

        public int KindCount => _kinds.Count;
        public int LoadedCellCount => _cellStars.Count;

        /// <summary>Add a star kind (sprite, colour, size, relative weight). Call before the first UpdateCells.</summary>
        public void AddKind(Tex2D texture, float r, float g, float b, float size, float weight)
        {
            if (texture == null || size <= 0f || weight <= 0f)
                return;
            _kinds.Add(new StarKind { Texture = texture, Tint = new Vector4(r, g, b, 1f), Size = size, Weight = weight });
            _cellStars.Clear();
            _cellsDirty = true;
        }

        public void ClearKinds()
        {
            _kinds.Clear();
            _cellStars.Clear();
            _cellsDirty = true;
        }

        /// <summary>
        /// Call every frame with the camera's world X/Z. Works only when the camera crosses a cell edge (or the kinds
        /// changed): loads the new cells around it, drops the far ones, and rebuilds the single star buffer.
        /// </summary>
        public void UpdateCells(float camX, float camY, float camZ)
        {
            if (_kinds.Count == 0 || CellSize <= 0.5f)
                return;

            // Resolve each sprite's bindless slot once. Looking it up per star registered the texture again and again,
            // which filled the shared texture array and overwrote other textures (the particles and the ship).
            // Any change to the field's shape (depth range, density, cell size, size variance) rebuilds the cells.
            var shape = (CellSize, MinY, MaxY, Density + StarsPerCell * 1000f, SizeVariance);
            if (shape != _lastShape)
            {
                _lastShape = shape;
                _cellStars.Clear();
                _cellsDirty = true;
            }

            bool unresolved = false;
            foreach (var k in _kinds)
            {
                if (k.Slot < 0)
                {
                    k.Slot = ParticleTextureGpu.ResolveIndex?.Invoke(k.Texture) ?? -1;
                    if (k.Slot >= 0)
                    {
                        // Cells built before this slot existed used a fallback: rebuild them.
                        _cellStars.Clear();
                        _cellsDirty = true;
                    }
                }
                if (k.Slot < 0)
                    unresolved = true;
            }
            // Wait until every sprite has a bindless slot (resolver not bound yet, or RT disposing) rather than
            // building and caching a field with wrong textures.
            if (unresolved)
            {
                if (!_loggedUnresolved)
                {
                    _loggedUnresolved = true;
                    Console.WriteLine($"[StarField] waiting for bindless slots (resolver {(ParticleTextureGpu.ResolveIndex == null ? "NOT bound" : "bound")})");
                }
                return;
            }

            // The view widens with height: the deepest star plane is (camY - MinY) away, and a 2.3:1 view at 60 degrees
            // reaches about 1.4 times that sideways. Cells are loaded out to that reach, plus a margin.
            float reach = MathF.Max(1f, camY - MinY) * 1.4f;
            int radius = (int)MathF.Ceiling(reach / CellSize);
            radius = Math.Clamp(radius, Math.Max(1, LoadRadius), 64);
            int unload = radius + (UnloadRadius - LoadRadius);

            int cx = (int)MathF.Floor(camX / CellSize);
            int cz = (int)MathF.Floor(camZ / CellSize);
            if (!_cellsDirty && cx == _lastCx && cz == _lastCz && radius == _lastRadius)
                return;
            _cellsDirty = false;
            _lastCx = cx;
            _lastCz = cz;
            _lastRadius = radius;

            var drop = new List<long>();
            foreach (var key in _cellStars.Keys)
            {
                int x = (int)(key >> 32);
                int z = (int)(key & 0xFFFFFFFFL);
                if (Math.Abs(x - cx) > unload || Math.Abs(z - cz) > unload)
                    drop.Add(key);
            }
            foreach (long key in drop)
                _cellStars.Remove(key);

            for (int dz = -radius; dz <= radius; dz++)
            {
                for (int dx = -radius; dx <= radius; dx++)
                {
                    int x = cx + dx;
                    int z = cz + dz;
                    long key = CellKey(x, z);
                    if (!_cellStars.ContainsKey(key))
                        _cellStars[key] = GenerateCell(x, z);
                }
            }

            _staging.Clear();
            foreach (var stars in _cellStars.Values)
                _staging.AddRange(stars);
            SetStars(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_staging));
        }

        /// <summary>Stars of one cell. Positions come from a hash of the cell, so the same cell is always the same.</summary>
        private StarVertex[] GenerateCell(int cx, int cz)
        {
            float total = 0f;
            foreach (var k in _kinds)
                total += k.Weight;

            // Stars per unit of ground. Lower than the first version because the whole view is now covered.
            float expected = StarsPerCell > 0f ? StarsPerCell : total * Density * CellSize * CellSize * 0.0009f;
            int count = (int)MathF.Floor(expected);
            if (Rand(cx, cz, 0, 1) < expected - count)
                count++;

            var stars = new StarVertex[Math.Max(0, count)];
            for (int i = 0; i < stars.Length; i++)
            {
                float u = Rand(cx, cz, i, 2);
                float v = Rand(cx, cz, i, 3);
                float w = Rand(cx, cz, i, 4);
                float pick = Rand(cx, cz, i, 5) * total;
                float q = Rand(cx, cz, i, 6);

                StarKind kind = _kinds[_kinds.Count - 1];
                float acc = 0f;
                foreach (var k in _kinds)
                {
                    acc += k.Weight;
                    if (pick < acc)
                    {
                        kind = k;
                        break;
                    }
                }

                int slot = kind.Slot;
                float size = kind.Size * MathF.Max(0.05f, 1f + SizeVariance * (2f * q - 1f));
                stars[i] = new StarVertex
                {
                    Position = new Vector3((cx + u) * CellSize, MinY + (MaxY - MinY) * v, (cz + w) * CellSize),
                    Size = size,
                    Color = kind.Tint,
                    Texture = (uint)Math.Max(0, slot),
                };
            }
            return stars;
        }

        private static float Rand(int x, int z, int i, int salt)
        {
            unchecked
            {
                uint h = (uint)x * 374761393u + (uint)z * 668265263u + (uint)i * 2246822519u + (uint)salt * 3266489917u;
                h = (h ^ (h >> 13)) * 1274126177u;
                h ^= h >> 16;
                return (h & 0xFFFFFFu) / 16777215f;
            }
        }

        private static long CellKey(int x, int z) => ((long)x << 32) | (uint)z;

        // Script-friendly staging: BeginStars, AddStar (any number of times), CommitStars.
        private readonly List<StarVertex> _staging = new();

        public void BeginStars() => _staging.Clear();

        /// <summary>
        /// Draw no stars at all until the next <see cref="CommitStars"/>. The field is only ever replaced by a script, so
        /// when the scene that fed it goes away (a scene change) its last upload would otherwise stay on screen.
        /// </summary>
        public void ClearStars()
        {
            _staging.Clear();
            _count = 0;
            // The scene that fed the field is gone: so are the sprites it registered (their textures belong to it) and the
            // cells built from them. The next background starts from scratch (kinds, then cells), instead of finding the old
            // cells "already loaded" and drawing nothing until the camera crosses a cell edge.
            _kinds.Clear();
            _cellStars.Clear();
            _cellsDirty = true;
        }

        public void AddStar(float x, float y, float z, float size, float r, float g, float b, float a, int texture)
        {
            _staging.Add(new StarVertex
            {
                Position = new Vector3(x, y, z),
                Size = size,
                Color = new Vector4(r, g, b, a),
                Texture = (uint)Math.Max(0, texture),
            });
        }

        public void CommitStars()
        {
            SetStars(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_staging));
        }

        /// <summary>Replace the whole field. Grows the buffer when needed; old buffers are freed a few uploads later,
        /// so a frame still reading them is never freed under it.</summary>
        public void SetStars(ReadOnlySpan<StarVertex> stars)
        {
            _count = stars.Length;
            if (_count == 0)
                return;

            ulong bytes = (ulong)(_count * StrideBytes);
            if (_vertices == null || _vertices.Size < bytes)
            {
                if (_vertices != null)
                {
                    _retired.Add(_vertices);
                    if (_retired.Count > 3)
                    {
                        _retired[0].Dispose();
                        _retired.RemoveAt(0);
                    }
                }
                ulong capacity = Math.Max(bytes, 4096UL * StrideBytes);
                _vertices = new VulkanBuffer(_vk, _device, _physicalDevice, capacity,
                    BufferUsageFlags.VertexBufferBit,
                    MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit,
                    "stars.Vertices");
            }

            fixed (StarVertex* src = stars)
            {
                _vertices.CopyFrom(src, bytes);
            }
        }

        /// <summary>
        /// Draw the field. Call inside an active dynamic rendering pass with the same colour and depth formats.
        /// viewProj uses the particle billboards' convention (view * vulkanProj).
        /// </summary>
        public void Record(CommandBuffer cmd, Extent2D extent, Matrix4 viewProj, Vector3 camRight, Vector3 camUp,
            DescriptorSetLayout textureLayout, DescriptorSet textureSet)
        {
            if (_count == 0 || _vertices == null)
                return;
            EnsurePipeline(textureLayout);

            // Same flipped viewport the particle billboards use (Vulkan Y-up clip space), so the two agree on screen.
            var viewport = new Viewport
            {
                X = 0f,
                Y = extent.Height,
                Width = extent.Width,
                Height = -(float)extent.Height,
                MinDepth = 0f,
                MaxDepth = 1f,
            };
            var scissor = new Rect2D { Offset = new Offset2D(0, 0), Extent = extent };
            _vk.CmdSetViewport(cmd, 0, 1, &viewport);
            _vk.CmdSetScissor(cmd, 0, 1, &scissor);

            _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _pipeline);
            DescriptorSet set = textureSet;
            _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _layout, 0, 1, &set, 0, null);

            // Copy the matrix in its memory order (OpenTK rows, one after another), exactly as the particle system
            // uploads its view-projection. Indexing [row, col] here would transpose it and flip vertical motion.
            float* push = stackalloc float[PushBytes / sizeof(float)];
            Matrix4 vp = viewProj;
            float* mem = (float*)&vp;
            for (int i = 0; i < 16; i++)
                push[i] = mem[i];
            push[16] = camRight.X; push[17] = camRight.Y; push[18] = camRight.Z; push[19] = 0f;
            push[20] = camUp.X; push[21] = camUp.Y; push[22] = camUp.Z; push[23] = 0f;
            _vk.CmdPushConstants(cmd, _layout, ShaderStageFlags.VertexBit, 0, PushBytes, push);

            Silk.NET.Vulkan.Buffer vb = _vertices.Buffer;
            ulong offset = 0;
            _vk.CmdBindVertexBuffers(cmd, 0, 1, &vb, &offset);
            _vk.CmdDraw(cmd, 4, (uint)_count, 0, 0);
        }

        private void EnsurePipeline(DescriptorSetLayout textureLayout)
        {
            if (_pipeline.Handle != 0 && _texLayout.Handle == textureLayout.Handle)
                return;
            DestroyPipeline();
            _texLayout = textureLayout;

            var setLayouts = stackalloc DescriptorSetLayout[1];
            setLayouts[0] = textureLayout;
            var push = new PushConstantRange
            {
                StageFlags = ShaderStageFlags.VertexBit,
                Offset = 0,
                Size = PushBytes,
            };
            var layoutInfo = new PipelineLayoutCreateInfo
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = 1,
                PSetLayouts = setLayouts,
                PushConstantRangeCount = 1,
                PPushConstantRanges = &push,
            };
            _vk.CreatePipelineLayout(_device, &layoutInfo, null, out _layout);

            var vertModule = CreateModule(VulkanShaderCompiler.LoadShaderBytes("star_field.vert.spv"));
            var fragModule = CreateModule(VulkanShaderCompiler.LoadShaderBytes("star_field.frag.spv"));
            try
            {
                fixed (byte* entry = "main\0"u8)
                {
                    var stages = stackalloc PipelineShaderStageCreateInfo[2];
                    stages[0] = new PipelineShaderStageCreateInfo
                    {
                        SType = StructureType.PipelineShaderStageCreateInfo,
                        Stage = ShaderStageFlags.VertexBit,
                        Module = vertModule,
                        PName = entry,
                    };
                    stages[1] = new PipelineShaderStageCreateInfo
                    {
                        SType = StructureType.PipelineShaderStageCreateInfo,
                        Stage = ShaderStageFlags.FragmentBit,
                        Module = fragModule,
                        PName = entry,
                    };

                    // One instanced binding: a star record per instance.
                    var binding = new VertexInputBindingDescription
                    {
                        Binding = 0,
                        Stride = StrideBytes,
                        InputRate = VertexInputRate.Instance,
                    };
                    var attrs = stackalloc VertexInputAttributeDescription[4];
                    attrs[0] = new VertexInputAttributeDescription { Location = 0, Binding = 0, Format = Format.R32G32B32Sfloat, Offset = 0 };
                    attrs[1] = new VertexInputAttributeDescription { Location = 1, Binding = 0, Format = Format.R32Sfloat, Offset = 12 };
                    attrs[2] = new VertexInputAttributeDescription { Location = 2, Binding = 0, Format = Format.R32G32B32A32Sfloat, Offset = 16 };
                    attrs[3] = new VertexInputAttributeDescription { Location = 3, Binding = 0, Format = Format.R32Uint, Offset = 32 };
                    var vertexInput = new PipelineVertexInputStateCreateInfo
                    {
                        SType = StructureType.PipelineVertexInputStateCreateInfo,
                        VertexBindingDescriptionCount = 1,
                        PVertexBindingDescriptions = &binding,
                        VertexAttributeDescriptionCount = 4,
                        PVertexAttributeDescriptions = attrs,
                    };

                    var inputAssembly = new PipelineInputAssemblyStateCreateInfo
                    {
                        SType = StructureType.PipelineInputAssemblyStateCreateInfo,
                        Topology = PrimitiveTopology.TriangleStrip,
                    };
                    var viewportState = new PipelineViewportStateCreateInfo
                    {
                        SType = StructureType.PipelineViewportStateCreateInfo,
                        ViewportCount = 1,
                        ScissorCount = 1,
                    };
                    var rasterizer = new PipelineRasterizationStateCreateInfo
                    {
                        SType = StructureType.PipelineRasterizationStateCreateInfo,
                        PolygonMode = PolygonMode.Fill,
                        CullMode = CullModeFlags.None,
                        FrontFace = FrontFace.CounterClockwise,
                        LineWidth = 1f,
                    };
                    var multisample = new PipelineMultisampleStateCreateInfo
                    {
                        SType = StructureType.PipelineMultisampleStateCreateInfo,
                        RasterizationSamples = SampleCountFlags.Count1Bit,
                    };
                    // Additive, like the particle billboards: src alpha, one.
                    var blend = new PipelineColorBlendAttachmentState
                    {
                        ColorWriteMask = ColorComponentFlags.RBit | ColorComponentFlags.GBit |
                                         ColorComponentFlags.BBit | ColorComponentFlags.ABit,
                        BlendEnable = true,
                        SrcColorBlendFactor = BlendFactor.SrcAlpha,
                        DstColorBlendFactor = BlendFactor.One,
                        ColorBlendOp = BlendOp.Add,
                        SrcAlphaBlendFactor = BlendFactor.One,
                        DstAlphaBlendFactor = BlendFactor.One,
                        AlphaBlendOp = BlendOp.Add,
                    };
                    var colorBlend = new PipelineColorBlendStateCreateInfo
                    {
                        SType = StructureType.PipelineColorBlendStateCreateInfo,
                        AttachmentCount = 1,
                        PAttachments = &blend,
                    };
                    var depthStencil = new PipelineDepthStencilStateCreateInfo
                    {
                        SType = StructureType.PipelineDepthStencilStateCreateInfo,
                        // Read-only depth TEST (never write): the pass binds the scene depth read-only. With the test
                        // off, every star drew over planets and craft no matter where it was in the world. Same
                        // compare as the particle billboards use in this pass setup.
                        DepthTestEnable = true,
                        DepthWriteEnable = false,
                        DepthCompareOp = CompareOp.LessOrEqual,
                    };
                    var dynStates = stackalloc DynamicState[2];
                    dynStates[0] = DynamicState.Viewport;
                    dynStates[1] = DynamicState.Scissor;
                    var dynamic = new PipelineDynamicStateCreateInfo
                    {
                        SType = StructureType.PipelineDynamicStateCreateInfo,
                        DynamicStateCount = 2,
                        PDynamicStates = dynStates,
                    };

                    var colorFormat = Format.R16G16B16A16Sfloat;
                    var rendering = new PipelineRenderingCreateInfo
                    {
                        SType = StructureType.PipelineRenderingCreateInfo,
                        ColorAttachmentCount = 1,
                        PColorAttachmentFormats = &colorFormat,
                        DepthAttachmentFormat = Format.D32Sfloat,
                    };

                    var info = new GraphicsPipelineCreateInfo
                    {
                        SType = StructureType.GraphicsPipelineCreateInfo,
                        PNext = &rendering,
                        StageCount = 2,
                        PStages = stages,
                        PVertexInputState = &vertexInput,
                        PInputAssemblyState = &inputAssembly,
                        PViewportState = &viewportState,
                        PRasterizationState = &rasterizer,
                        PMultisampleState = &multisample,
                        PDepthStencilState = &depthStencil,
                        PColorBlendState = &colorBlend,
                        PDynamicState = &dynamic,
                        Layout = _layout,
                        RenderPass = default,
                        Subpass = 0,
                    };
                    var result = _vk.CreateGraphicsPipelines(_device, default, 1, &info, null, out _pipeline);
                    if (result != Result.Success)
                        throw new InvalidOperationException($"StarFieldRenderer: CreateGraphicsPipelines failed ({result})");
                }
            }
            finally
            {
                _vk.DestroyShaderModule(_device, vertModule, null);
                _vk.DestroyShaderModule(_device, fragModule, null);
            }
        }

        private ShaderModule CreateModule(byte[] code)
        {
            fixed (byte* p = code)
            {
                var info = new ShaderModuleCreateInfo
                {
                    SType = StructureType.ShaderModuleCreateInfo,
                    CodeSize = (nuint)code.Length,
                    PCode = (uint*)p,
                };
                _vk.CreateShaderModule(_device, &info, null, out var module);
                return module;
            }
        }

        private void DestroyPipeline()
        {
            if (_pipeline.Handle != 0)
            {
                _vk.DestroyPipeline(_device, _pipeline, null);
                _pipeline = default;
            }
            if (_layout.Handle != 0)
            {
                _vk.DestroyPipelineLayout(_device, _layout, null);
                _layout = default;
            }
        }

        public void Dispose()
        {
            DestroyPipeline();
            _vertices?.Dispose();
            _vertices = null;
            foreach (var b in _retired)
                b.Dispose();
            _retired.Clear();
        }
    }
}

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Silk.NET.Core.Native;
using Silk.NET.Direct3D12;
using DxFormat = Silk.NET.DXGI.Format;
using D3DTopology = Silk.NET.Core.Native.D3DPrimitiveTopology;

namespace Virtual3D.Graphics.DX12
{
    /// <summary>Root-signature layout info needed by CommandBufferDX12.BindDescriptorSet.</summary>
    internal readonly struct SetRootMapping
    {
        public readonly int CbvSrvUavRootIndex;
        public readonly int SamplerRootIndex;
        public SetRootMapping(int cbvSrvUavRootIndex, int samplerRootIndex)
        {
            CbvSrvUavRootIndex = cbvSrvUavRootIndex;
            SamplerRootIndex = samplerRootIndex;
        }
    }

    /// <summary>
    /// Direct3D 12 pipeline state: an ID3D12RootSignature paired with an ID3D12PipelineState
    /// (graphics or compute). 2D pipelines (Create2DPipeline) use a fixed root signature with
    /// root constants at b0, an SRV table at t0, and a static linear-clamp sampler at s0.
    /// </summary>
    public unsafe sealed class PipelineStateDX12 : PipelineState
    {
        private const uint PushConstantDwords = 32; // 128 bytes: 64 for VS projection + 64 for fragment extras.

        internal ComPtr<ID3D12RootSignature> RootSignature;
        internal ComPtr<ID3D12PipelineState> Pso;
        private readonly PipelineBindPoint _bindPoint;
        private readonly PipelineKind2D _kind;
        private bool _disposed;

        internal D3DTopology Topology { get; private set; } = D3DTopology.D3DPrimitiveTopologyTrianglelist;
        internal int PushConstantsRootIndex { get; private set; } = -1;
        /// <summary>When true, push data is bound as a root CBV at b0 (avoids the 64-DWORD root-signature budget).</summary>
        internal bool PushConstantsAreRootCbv { get; private set; }
        internal int TextureTableRootIndex { get; private set; } = -1;
        internal uint[] VertexStrides { get; private set; } = Array.Empty<uint>();
        private SetRootMapping[] _setMappings = Array.Empty<SetRootMapping>();

        public override nint NativeHandle => (nint)Pso.Handle;
        public override nint NativeLayoutHandle => (nint)RootSignature.Handle;
        public override PipelineBindPoint BindPoint => _bindPoint;
        public override PipelineKind2D Kind => _kind;

        internal SetRootMapping GetSetMapping(uint setIndex) =>
            setIndex < (uint)_setMappings.Length ? _setMappings[setIndex] : default;

        private PipelineStateDX12(PipelineBindPoint bindPoint, PipelineKind2D kind)
        {
            _bindPoint = bindPoint;
            _kind = kind;
        }

        /// <summary>Draw2D convenience pipeline: fixed root signature (b0 constants, t0 SRV table, static s0 sampler).</summary>
        internal PipelineStateDX12(GraphicsAPIDX12 api, PipelineKind2D kind)
            : this(PipelineBindPoint.Graphics, kind)
        {
            (string vsFile, string psFile) = kind switch
            {
                PipelineKind2D.Blur => ("default.vert.hlsl", "blur_chromatic.frag.hlsl"),
                PipelineKind2D.RoundedRect => ("default.vert.hlsl", "rounded_rect.frag.hlsl"),
                PipelineKind2D.Glitch => ("default.vert.hlsl", "glitch.frag.hlsl"),
                _ => ("default.vert.hlsl", "default.frag.hlsl")
            };

            byte[] vsBytes = DX12ShaderCompiler.LoadOrCompile(vsFile, DX12ShaderCompiler.ShaderKind.Vertex);
            byte[] psBytes = DX12ShaderCompiler.LoadOrCompile(psFile, DX12ShaderCompiler.ShaderKind.Fragment);

            RootSignature = Build2DRootSignature(api);
            PushConstantsRootIndex = 0;
            TextureTableRootIndex = 1;
            VertexStrides = new uint[] { (uint)Vertex2D.Stride };
            _setMappings = Array.Empty<SetRootMapping>();
            Topology = D3DTopology.D3DPrimitiveTopologyTrianglelist;

            Pso = BuildVertex2DGraphicsPso(api, RootSignature, vsBytes, psBytes, BlendState.Alpha,
                DxFormat.FormatR8G8B8A8Unorm, false, DxFormat.FormatUnknown,
                Virtual3D.Graphics.CullMode.None, PrimitiveTopologyType.PrimitiveTopologyTypeTriangle);
        }

        private static ComPtr<ID3D12RootSignature> Build2DRootSignature(GraphicsAPIDX12 api)
        {
            var rootParams = stackalloc RootParameter[2];
            rootParams[0] = new RootParameter
            {
                ParameterType = RootParameterType.RootParameterType32BitConstants,
                ShaderVisibility = ShaderVisibility.ShaderVisibilityAll
            };
            rootParams[0].Anonymous.Constants = new RootConstants
            {
                ShaderRegister = 0,
                RegisterSpace = 0,
                Num32BitValues = PushConstantDwords
            };

            var srvRange = stackalloc DescriptorRange[1];
            srvRange[0] = new DescriptorRange
            {
                RangeType = DescriptorRangeType.DescriptorRangeTypeSrv,
                NumDescriptors = 1,
                BaseShaderRegister = 0,
                RegisterSpace = 0,
                OffsetInDescriptorsFromTableStart = 0
            };
            rootParams[1] = new RootParameter
            {
                ParameterType = RootParameterType.RootParameterTypeDescriptorTable,
                ShaderVisibility = ShaderVisibility.ShaderVisibilityPixel
            };
            rootParams[1].Anonymous.DescriptorTable = new RootDescriptorTable
            {
                NumDescriptorRanges = 1,
                PDescriptorRanges = srvRange
            };

            var staticSamplers = stackalloc StaticSamplerDesc[1];
            staticSamplers[0] = new StaticSamplerDesc
            {
                Filter = Filter.FilterMinMagMipLinear,
                AddressU = TextureAddressMode.TextureAddressModeClamp,
                AddressV = TextureAddressMode.TextureAddressModeClamp,
                AddressW = TextureAddressMode.TextureAddressModeClamp,
                MipLODBias = 0f,
                MaxAnisotropy = 1,
                ComparisonFunc = ComparisonFunc.ComparisonFuncNever,
                BorderColor = StaticBorderColor.StaticBorderColorTransparentBlack,
                MinLOD = 0f,
                MaxLOD = float.MaxValue,
                ShaderRegister = 0,
                RegisterSpace = 0,
                ShaderVisibility = ShaderVisibility.ShaderVisibilityPixel
            };

            var rootSigDesc = new RootSignatureDesc
            {
                NumParameters = 2,
                PParameters = rootParams,
                NumStaticSamplers = 1,
                PStaticSamplers = staticSamplers,
                Flags = RootSignatureFlags.RootSignatureFlagAllowInputAssemblerInputLayout
            };

            return SerializeAndCreateRootSignature(api, &rootSigDesc);
        }

        private static ComPtr<ID3D12RootSignature> SerializeAndCreateRootSignature(GraphicsAPIDX12 api, RootSignatureDesc* desc)
        {
            ComPtr<ID3D10Blob> blob = default;
            ComPtr<ID3D10Blob> error = default;
            int hr = api.D3D12Api.SerializeRootSignature(desc, D3DRootSignatureVersion.Version1, ref blob, ref error);
            if (hr < 0)
            {
                string message = error.Handle != null
                    ? SilkMarshal.PtrToString((nint)error.Handle->GetBufferPointer(), NativeStringEncoding.LPStr) ?? "unknown root signature error"
                    : "unknown root signature error";
                error.Dispose();
                throw new InvalidOperationException($"D3D12 root signature serialization failed: {message} (hr=0x{hr:X8})");
            }
            error.Dispose();

            ComPtr<ID3D12RootSignature> rootSig = default;
            hr = api.Device.CreateRootSignature(0, blob.Handle->GetBufferPointer(), blob.Handle->GetBufferSize(), out rootSig);
            blob.Dispose();
            SilkMarshal.ThrowHResult(hr);
            return rootSig;
        }

        private static ComPtr<ID3D12PipelineState> BuildVertex2DGraphicsPso(
            GraphicsAPIDX12 api,
            ComPtr<ID3D12RootSignature> rootSig,
            byte[] vsBytes,
            byte[] psBytes,
            BlendState blend,
            DxFormat colorFormat,
            bool hasDepth,
            DxFormat depthFormat,
            Virtual3D.Graphics.CullMode cull,
            PrimitiveTopologyType topologyType)
        {
            nint posName = SilkMarshal.StringToPtr("POSITION", NativeStringEncoding.LPStr);
            nint texName = SilkMarshal.StringToPtr("TEXCOORD", NativeStringEncoding.LPStr);
            nint colName = SilkMarshal.StringToPtr("COLOR", NativeStringEncoding.LPStr);
            try
            {
                var elements = stackalloc InputElementDesc[3];
                elements[0] = new InputElementDesc
                {
                    SemanticName = (byte*)posName,
                    SemanticIndex = 0,
                    Format = DxFormat.FormatR32G32B32A32Float,
                    InputSlot = 0,
                    AlignedByteOffset = 0,
                    InputSlotClass = InputClassification.InputClassificationPerVertexData,
                    InstanceDataStepRate = 0
                };
                elements[1] = new InputElementDesc
                {
                    SemanticName = (byte*)texName,
                    SemanticIndex = 0,
                    Format = DxFormat.FormatR32G32Float,
                    InputSlot = 0,
                    AlignedByteOffset = 16,
                    InputSlotClass = InputClassification.InputClassificationPerVertexData,
                    InstanceDataStepRate = 0
                };
                elements[2] = new InputElementDesc
                {
                    SemanticName = (byte*)colName,
                    SemanticIndex = 0,
                    Format = DxFormat.FormatR32G32B32A32Float,
                    InputSlot = 0,
                    AlignedByteOffset = 24,
                    InputSlotClass = InputClassification.InputClassificationPerVertexData,
                    InstanceDataStepRate = 0
                };

                fixed (byte* vsPtr = vsBytes)
                fixed (byte* psPtr = psBytes)
                {
                    var psoDesc = new GraphicsPipelineStateDesc
                    {
                        PRootSignature = rootSig.Handle,
                        VS = new ShaderBytecode { PShaderBytecode = vsPtr, BytecodeLength = (nuint)vsBytes.Length },
                        PS = new ShaderBytecode { PShaderBytecode = psPtr, BytecodeLength = (nuint)psBytes.Length },
                        SampleMask = uint.MaxValue,
                        InputLayout = new InputLayoutDesc { PInputElementDescs = elements, NumElements = 3 },
                        IBStripCutValue = IndexBufferStripCutValue.IndexBufferStripCutValueDisabled,
                        PrimitiveTopologyType = topologyType,
                        NumRenderTargets = 1,
                        DSVFormat = hasDepth ? depthFormat : DxFormat.FormatUnknown,
                        SampleDesc = new Silk.NET.DXGI.SampleDesc(1, 0),
                        NodeMask = 0,
                        Flags = PipelineStateFlags.PipelineStateFlagNone
                    };
                    psoDesc.RTVFormats[0] = colorFormat;

                    psoDesc.BlendState = BuildBlendDesc(blend);
                    psoDesc.RasterizerState = BuildRasterizerDesc(cull);
                    psoDesc.DepthStencilState = BuildDepthStencilDesc(hasDepth, hasDepth, Virtual3D.Graphics.CompareOp.LessOrEqual);

                    ComPtr<ID3D12PipelineState> pso = default;
                    int hr = api.Device.CreateGraphicsPipelineState(&psoDesc, out pso);
                    SilkMarshal.ThrowHResult(hr);
                    return pso;
                }
            }
            finally
            {
                SilkMarshal.Free(posName);
                SilkMarshal.Free(texName);
                SilkMarshal.Free(colName);
            }
        }

        private static Silk.NET.Direct3D12.BlendDesc BuildBlendDesc(BlendState blend)
        {
            var desc = new Silk.NET.Direct3D12.BlendDesc
            {
                AlphaToCoverageEnable = false,
                IndependentBlendEnable = false
            };

            byte writeMask = 0;
            if (blend.WriteR) writeMask |= 1;
            if (blend.WriteG) writeMask |= 2;
            if (blend.WriteB) writeMask |= 4;
            if (blend.WriteA) writeMask |= 8;
            if (writeMask == 0 && !blend.WriteR && !blend.WriteG && !blend.WriteB && !blend.WriteA)
                writeMask = 0x0F;

            var rt = new RenderTargetBlendDesc
            {
                BlendEnable = blend.Enable,
                LogicOpEnable = false,
                SrcBlend = DX12Conversions.ToDx(blend.SrcColor),
                DestBlend = DX12Conversions.ToDx(blend.DstColor),
                BlendOp = DX12Conversions.ToDx(blend.ColorOp),
                SrcBlendAlpha = DX12Conversions.ToDx(blend.SrcAlpha),
                DestBlendAlpha = DX12Conversions.ToDx(blend.DstAlpha),
                BlendOpAlpha = DX12Conversions.ToDx(blend.AlphaOp),
                LogicOp = LogicOp.LogicOpNoop,
                RenderTargetWriteMask = writeMask
            };
            for (int i = 0; i < 8; i++)
                desc.RenderTarget[i] = rt;
            return desc;
        }

        private static RasterizerDesc BuildRasterizerDesc(Virtual3D.Graphics.CullMode cull) => new RasterizerDesc
        {
            FillMode = FillMode.FillModeSolid,
            CullMode = DX12Conversions.ToDx(cull),
            FrontCounterClockwise = false,
            DepthBias = 0,
            DepthBiasClamp = 0f,
            SlopeScaledDepthBias = 0f,
            DepthClipEnable = true,
            MultisampleEnable = false,
            AntialiasedLineEnable = false,
            ForcedSampleCount = 0,
            ConservativeRaster = ConservativeRasterizationMode.ConservativeRasterizationModeOff
        };

        private static DepthStencilDesc BuildDepthStencilDesc(bool depthTest, bool depthWrite, Virtual3D.Graphics.CompareOp compare)
        {
            var noOp = new DepthStencilopDesc
            {
                StencilFailOp = StencilOp.StencilOpKeep,
                StencilDepthFailOp = StencilOp.StencilOpKeep,
                StencilPassOp = StencilOp.StencilOpKeep,
                StencilFunc = ComparisonFunc.ComparisonFuncAlways
            };
            return new DepthStencilDesc
            {
                DepthEnable = depthTest,
                DepthWriteMask = depthWrite ? DepthWriteMask.DepthWriteMaskAll : DepthWriteMask.DepthWriteMaskZero,
                DepthFunc = DX12Conversions.ToDx(compare),
                StencilEnable = false,
                StencilReadMask = 0xFF,
                StencilWriteMask = 0xFF,
                FrontFace = noOp,
                BackFace = noOp
            };
        }

        /// <summary>General 3D graphics pipeline built from descriptor-set layouts + push-constant ranges.</summary>
        internal static PipelineStateDX12 CreateGraphics(GraphicsAPIDX12 api, in GraphicsPipelineDesc desc)
        {
            var pipeline = new PipelineStateDX12(PipelineBindPoint.Graphics, PipelineKind2D.Default);

            var (rootSig, pushIndex, textureIndex, mappings, pushIsRootCbv) = BuildGeneralRootSignature(
                api, desc.SetLayouts, desc.PushConstants, ShaderStage.AllGraphics,
                desc.BindlessHeapIndexing, desc.BindlessWrapAnisoSamplers);
            pipeline.RootSignature = rootSig;
            pipeline.PushConstantsRootIndex = pushIndex;
            pipeline.PushConstantsAreRootCbv = pushIsRootCbv;
            pipeline.TextureTableRootIndex = textureIndex;
            pipeline._setMappings = mappings;
            pipeline.Topology = DX12Conversions.ToDx(desc.Topology);

            var bindings = desc.VertexLayout.Attributes ?? Array.Empty<VertexAttributeDesc>();
            var bindingDescs = desc.VertexLayout.Bindings ?? Array.Empty<VertexBindingDesc>();
            uint maxBinding = 0;
            foreach (var b in bindingDescs)
                maxBinding = Math.Max(maxBinding, b.Binding);
            uint slotCount = Math.Max(1u, maxBinding + 1);
            uint[] strides = new uint[slotCount];
            bool[] perInstance = new bool[slotCount];
            foreach (var b in bindingDescs)
            {
                strides[b.Binding] = b.Stride;
                perInstance[b.Binding] = b.PerInstance;
            }
            pipeline.VertexStrides = strides;

            byte[] vsBytes = desc.VS is ShaderModuleDX12 vsMod ? ReadShaderBytes(vsMod) : Array.Empty<byte>();
            byte[] psBytes = desc.FS is ShaderModuleDX12 psMod ? ReadShaderBytes(psMod) : Array.Empty<byte>();

            int nameCount = bindings.Length;
            nint[] names = new nint[nameCount];
            for (int i = 0; i < nameCount; i++)
            {
                string sem = !string.IsNullOrEmpty(bindings[i].SemanticName)
                    ? bindings[i].SemanticName!
                    : "ATTR" + bindings[i].Location;
                names[i] = SilkMarshal.StringToPtr(sem, NativeStringEncoding.LPStr);
            }

            try
            {
                var elements = stackalloc InputElementDesc[Math.Max(1, nameCount)];
                for (int i = 0; i < nameCount; i++)
                {
                    uint slot = bindings[i].Binding;
                    bool instanceRate = slot < perInstance.Length && perInstance[slot];
                    elements[i] = new InputElementDesc
                    {
                        SemanticName = (byte*)names[i],
                        SemanticIndex = bindings[i].SemanticIndex,
                        Format = DX12Conversions.ToDx(bindings[i].Format),
                        InputSlot = slot,
                        AlignedByteOffset = bindings[i].Offset,
                        InputSlotClass = instanceRate
                            ? InputClassification.InputClassificationPerInstanceData
                            : InputClassification.InputClassificationPerVertexData,
                        InstanceDataStepRate = instanceRate ? 1u : 0u
                    };
                }

                fixed (byte* vsPtr = vsBytes.Length > 0 ? vsBytes : new byte[1])
                fixed (byte* psPtr = psBytes.Length > 0 ? psBytes : new byte[1])
                {
                    var colorFormats = desc.ColorFormats ?? Array.Empty<GPUFormat>();
                    var psoDesc = new GraphicsPipelineStateDesc
                    {
                        PRootSignature = pipeline.RootSignature.Handle,
                        VS = new ShaderBytecode { PShaderBytecode = vsBytes.Length > 0 ? vsPtr : null, BytecodeLength = (nuint)vsBytes.Length },
                        PS = new ShaderBytecode { PShaderBytecode = psBytes.Length > 0 ? psPtr : null, BytecodeLength = (nuint)psBytes.Length },
                        SampleMask = uint.MaxValue,
                        InputLayout = new InputLayoutDesc { PInputElementDescs = nameCount > 0 ? elements : null, NumElements = (uint)nameCount },
                        IBStripCutValue = IndexBufferStripCutValue.IndexBufferStripCutValueDisabled,
                        PrimitiveTopologyType = DX12Conversions.ToDxTopologyType(desc.Topology),
                        NumRenderTargets = (uint)colorFormats.Length,
                        DSVFormat = desc.HasDepth ? DX12Conversions.ToDx(desc.DepthFormat) : DxFormat.FormatUnknown,
                        SampleDesc = new Silk.NET.DXGI.SampleDesc(1, 0),
                        NodeMask = 0,
                        Flags = PipelineStateFlags.PipelineStateFlagNone
                    };
                    for (int i = 0; i < colorFormats.Length && i < 8; i++)
                        psoDesc.RTVFormats[i] = DX12Conversions.ToDx(colorFormats[i]);

                    var blendDesc = new Silk.NET.Direct3D12.BlendDesc { AlphaToCoverageEnable = false, IndependentBlendEnable = desc.ColorBlends != null };
                    for (int i = 0; i < 8; i++)
                    {
                        var b = desc.ColorBlends != null && i < desc.ColorBlends.Length ? desc.ColorBlends[i] : desc.Blend;
                        byte mask = 0;
                        if (b.WriteR) mask |= 1;
                        if (b.WriteG) mask |= 2;
                        if (b.WriteB) mask |= 4;
                        if (b.WriteA) mask |= 8;
                        blendDesc.RenderTarget[i] = new RenderTargetBlendDesc
                        {
                            BlendEnable = b.Enable,
                            LogicOpEnable = false,
                            SrcBlend = DX12Conversions.ToDx(b.SrcColor),
                            DestBlend = DX12Conversions.ToDx(b.DstColor),
                            BlendOp = DX12Conversions.ToDx(b.ColorOp),
                            SrcBlendAlpha = DX12Conversions.ToDx(b.SrcAlpha),
                            DestBlendAlpha = DX12Conversions.ToDx(b.DstAlpha),
                            BlendOpAlpha = DX12Conversions.ToDx(b.AlphaOp),
                            LogicOp = LogicOp.LogicOpNoop,
                            RenderTargetWriteMask = mask
                        };
                    }
                    psoDesc.BlendState = blendDesc;

                    psoDesc.RasterizerState = new RasterizerDesc
                    {
                        FillMode = DX12Conversions.ToDx(desc.PolygonMode),
                        CullMode = DX12Conversions.ToDx(desc.Cull),
                        FrontCounterClockwise = desc.FrontFace == Virtual3D.Graphics.FrontFace.CounterClockwise,
                        DepthBias = (int)desc.DepthBiasConstant,
                        DepthBiasClamp = desc.DepthBiasClamp,
                        SlopeScaledDepthBias = desc.DepthBiasSlope,
                        DepthClipEnable = !desc.DisableDepthClip,
                        MultisampleEnable = false,
                        AntialiasedLineEnable = false,
                        ForcedSampleCount = 0,
                        ConservativeRaster = ConservativeRasterizationMode.ConservativeRasterizationModeOff
                    };

                    psoDesc.DepthStencilState = BuildDepthStencilDesc(desc.DepthTest, desc.DepthWrite, desc.DepthCompare);

                    ComPtr<ID3D12PipelineState> pso = default;
                    int hr = api.Device.CreateGraphicsPipelineState(&psoDesc, out pso);
                    SilkMarshal.ThrowHResult(hr);
                    pipeline.Pso = pso;
                }
            }
            finally
            {
                foreach (var n in names)
                    SilkMarshal.Free(n);
            }

            return pipeline;
        }

        internal static PipelineStateDX12 CreateCompute(GraphicsAPIDX12 api, in ComputePipelineDesc desc)
        {
            var pipeline = new PipelineStateDX12(PipelineBindPoint.Compute, PipelineKind2D.Default);

            var (rootSig, pushIndex, textureIndex, mappings, pushIsRootCbv) = BuildGeneralRootSignature(
                api, desc.SetLayouts, desc.PushConstants, ShaderStage.Compute, bindlessHeapIndexing: false);
            pipeline.RootSignature = rootSig;
            pipeline.PushConstantsRootIndex = pushIndex;
            pipeline.PushConstantsAreRootCbv = pushIsRootCbv;
            pipeline.TextureTableRootIndex = textureIndex;
            pipeline._setMappings = mappings;

            byte[] csBytes = desc.CS is ShaderModuleDX12 csMod ? ReadShaderBytes(csMod) : Array.Empty<byte>();

            fixed (byte* csPtr = csBytes.Length > 0 ? csBytes : new byte[1])
            {
                var psoDesc = new ComputePipelineStateDesc
                {
                    PRootSignature = rootSig.Handle,
                    CS = new ShaderBytecode { PShaderBytecode = csBytes.Length > 0 ? csPtr : null, BytecodeLength = (nuint)csBytes.Length },
                    NodeMask = 0,
                    Flags = PipelineStateFlags.PipelineStateFlagNone
                };

                ComPtr<ID3D12PipelineState> pso = default;
                int hr = api.Device.CreateComputePipelineState(&psoDesc, out pso);
                SilkMarshal.ThrowHResult(hr);
                pipeline.Pso = pso;
            }

            return pipeline;
        }

        private static unsafe byte[] ReadShaderBytes(ShaderModuleDX12 module)
        {
            var span = new ReadOnlySpan<byte>(module.DataPtr, module.Length);
            return span.ToArray();
        }

        /// <summary>
        /// Builds a root signature from descriptor-set layouts + push-constant ranges for the
        /// general (3D / compute) pipeline path. Root constants occupy index 0 when present and
        /// they fit the 64-DWORD budget; otherwise push data is a root CBV at b0 (cost 2).
        /// Each set layout contributes up to two descriptor-table root params (CBV/SRV/UAV, Sampler).
        /// </summary>
        private static (ComPtr<ID3D12RootSignature> rootSig, int pushIndex, int textureIndex, SetRootMapping[] mappings, bool pushIsRootCbv) BuildGeneralRootSignature(
            GraphicsAPIDX12 api, DescriptorSetLayout[]? setLayouts, PushConstantRangeDesc[]? pushConstants, ShaderStage defaultVisibility, bool bindlessHeapIndexing = false, bool bindlessWrapAnisoSamplers = false)
        {
            var layouts = setLayouts ?? Array.Empty<DescriptorSetLayout>();
            var pushRanges = pushConstants ?? Array.Empty<PushConstantRangeDesc>();

            uint pushDwords = 0;
            foreach (var r in pushRanges)
                pushDwords = Math.Max(pushDwords, (r.Offset + r.Size + 3) / 4);
            if (pushRanges.Length == 0)
                pushDwords = 0;

            var rangesPerSet = new List<DescriptorRange>[layouts.Length];
            var samplerRangesPerSet = new List<DescriptorRange>[layouts.Length];
            int tableCost = 0;

            for (int s = 0; s < layouts.Length; s++)
            {
                var layoutDx = (DescriptorSetLayoutDX12)layouts[s];
                var cbvSrvUav = new List<DescriptorRange>();
                var samplers = new List<DescriptorRange>();
                foreach (var b in layoutDx.Bindings)
                {
                    uint count = Math.Max(1u, b.Count);
                    if (b.Type == DescriptorType.Sampler)
                    {
                        samplers.Add(new DescriptorRange
                        {
                            RangeType = DescriptorRangeType.DescriptorRangeTypeSampler,
                            NumDescriptors = count,
                            BaseShaderRegister = b.Binding,
                            RegisterSpace = (uint)s,
                            OffsetInDescriptorsFromTableStart = layoutDx.SamplerOffsets[b.Binding]
                        });
                    }
                    else
                    {
                        var rangeType = b.Type switch
                        {
                            DescriptorType.UniformBuffer => DescriptorRangeType.DescriptorRangeTypeCbv,
                            DescriptorType.StorageImage => DescriptorRangeType.DescriptorRangeTypeUav,
                            DescriptorType.StorageBuffer => b.Writable
                                ? DescriptorRangeType.DescriptorRangeTypeUav
                                : DescriptorRangeType.DescriptorRangeTypeSrv,
                            _ => DescriptorRangeType.DescriptorRangeTypeSrv
                        };
                        cbvSrvUav.Add(new DescriptorRange
                        {
                            RangeType = rangeType,
                            NumDescriptors = count,
                            BaseShaderRegister = b.Binding,
                            RegisterSpace = (uint)s,
                            OffsetInDescriptorsFromTableStart = layoutDx.CbvSrvUavOffsets[b.Binding]
                        });
                    }
                }
                rangesPerSet[s] = cbvSrvUav;
                samplerRangesPerSet[s] = samplers;
                if (cbvSrvUav.Count > 0) tableCost++;
                if (samplers.Count > 0) tableCost++;
            }

            // Root constants cost 1 DWORD each; a root CBV costs 2. Total root signature ≤ 64.
            // Always use a root CBV for pushes > 128 bytes (ClusterPush is 256). Otherwise a
            // layout with tableCost==0 would declare 64 root-constant DWORDs and still be legal,
            // but any future trim / partial Set*Root32BitConstants call would drop InverseView
            // (bytes 128–255) and leave IBL with a world/view hybrid that warps on translate.
            bool pushIsRootCbv = pushDwords > 0 && (pushDwords > 32u || pushDwords + (uint)tableCost > 64u);
            int paramCount = (pushDwords > 0 ? 1 : 0) + tableCost;

            var mappings = new SetRootMapping[layouts.Length];
            var rootParams = stackalloc RootParameter[Math.Max(1, paramCount)];
            // DescriptorRange arrays must outlive the fixed-per-array scope below (they're referenced
            // by pointer from rootParams until serialization completes), so they're allocated on the
            // unmanaged heap here and freed together in the finally block.
            var unmanagedRangeBuffers = new List<nint>();
            int paramIdx = 0;
            int pushIndex = -1;

            try
            {
                if (pushDwords > 0)
                {
                    if (pushIsRootCbv)
                    {
                        rootParams[paramIdx] = new RootParameter
                        {
                            ParameterType = RootParameterType.RootParameterTypeCbv,
                            ShaderVisibility = ShaderVisibility.ShaderVisibilityAll
                        };
                        rootParams[paramIdx].Anonymous.Descriptor = new RootDescriptor
                        {
                            ShaderRegister = 0,
                            RegisterSpace = 0
                        };
                    }
                    else
                    {
                        rootParams[paramIdx] = new RootParameter
                        {
                            ParameterType = RootParameterType.RootParameterType32BitConstants,
                            ShaderVisibility = ShaderVisibility.ShaderVisibilityAll
                        };
                        rootParams[paramIdx].Anonymous.Constants = new RootConstants
                        {
                            ShaderRegister = 0,
                            RegisterSpace = 0,
                            Num32BitValues = pushDwords
                        };
                    }
                    pushIndex = paramIdx;
                    paramIdx++;
                }

                for (int s = 0; s < layouts.Length; s++)
                {
                    int cbvSrvUavIdx = -1;
                    int samplerIdx = -1;

                    if (rangesPerSet[s].Count > 0)
                    {
                        DescriptorRange* pRanges = AllocRanges(rangesPerSet[s], unmanagedRangeBuffers);
                        rootParams[paramIdx] = new RootParameter
                        {
                            ParameterType = RootParameterType.RootParameterTypeDescriptorTable,
                            ShaderVisibility = ShaderVisibility.ShaderVisibilityAll
                        };
                        rootParams[paramIdx].Anonymous.DescriptorTable = new RootDescriptorTable { NumDescriptorRanges = (uint)rangesPerSet[s].Count, PDescriptorRanges = pRanges };
                        cbvSrvUavIdx = paramIdx;
                        paramIdx++;
                    }

                    if (samplerRangesPerSet[s].Count > 0)
                    {
                        DescriptorRange* pRanges = AllocRanges(samplerRangesPerSet[s], unmanagedRangeBuffers);
                        rootParams[paramIdx] = new RootParameter
                        {
                            ParameterType = RootParameterType.RootParameterTypeDescriptorTable,
                            ShaderVisibility = ShaderVisibility.ShaderVisibilityAll
                        };
                        rootParams[paramIdx].Anonymous.DescriptorTable = new RootDescriptorTable { NumDescriptorRanges = (uint)samplerRangesPerSet[s].Count, PDescriptorRanges = pRanges };
                        samplerIdx = paramIdx;
                        paramIdx++;
                    }

                    mappings[s] = new SetRootMapping(cbvSrvUavIdx, samplerIdx);
                }

                // Bindless material resolve: Wrap + 16× aniso (matches VulkanRTManager._sampler).
                // Bindless lighting: Clamp + linear — Vulkan clamps the BRDF LUT via BloomSampler;
                // Wrap on the LUT at NdotV≈1 (look-down) smears integration edges into a dark disc.
                bool materialAniso = bindlessHeapIndexing && bindlessWrapAnisoSamplers;
                var addrMode = materialAniso
                    ? TextureAddressMode.TextureAddressModeWrap
                    : TextureAddressMode.TextureAddressModeClamp;
                var filter = materialAniso
                    ? Filter.FilterAnisotropic
                    : Filter.FilterMinMagMipLinear;
                uint maxAniso = materialAniso ? 16u : 1u;
                float maxLod = bindlessHeapIndexing ? 16f : float.MaxValue;
                // Cover lighting IBL ladder bindings t9–t16 as well as t0–t8.
                const uint spaces = 5;
                const uint regsPerSpace = 17;
                uint staticSamplerCount = spaces * regsPerSpace;
                var staticSamplers = stackalloc StaticSamplerDesc[(int)staticSamplerCount];
                int si = 0;
                for (uint space = 0; space < spaces; space++)
                {
                    for (uint reg = 0; reg < regsPerSpace; reg++)
                    {
                        staticSamplers[si++] = new StaticSamplerDesc
                        {
                            Filter = filter,
                            AddressU = addrMode,
                            AddressV = addrMode,
                            AddressW = addrMode,
                            MipLODBias = 0,
                            MaxAnisotropy = maxAniso,
                            ComparisonFunc = ComparisonFunc.ComparisonFuncAlways,
                            BorderColor = StaticBorderColor.StaticBorderColorTransparentBlack,
                            MinLOD = 0,
                            MaxLOD = maxLod,
                            ShaderRegister = reg,
                            RegisterSpace = space,
                            ShaderVisibility = ShaderVisibility.ShaderVisibilityAll
                        };
                    }
                }

                var rootSigDesc = new RootSignatureDesc
                {
                    NumParameters = (uint)paramCount,
                    PParameters = paramCount > 0 ? rootParams : null,
                    NumStaticSamplers = staticSamplerCount,
                    PStaticSamplers = staticSamplers,
                    // 0x400 = CBV_SRV_UAV_HEAP_DIRECTLY_INDEXED (SM6.6 ResourceDescriptorHeap)
                    Flags = RootSignatureFlags.RootSignatureFlagAllowInputAssemblerInputLayout
                        | (bindlessHeapIndexing ? (RootSignatureFlags)0x400 : 0)
                };

                var rootSig = SerializeAndCreateRootSignature(api, &rootSigDesc);
                return (rootSig, pushIndex, -1, mappings, pushIsRootCbv);
            }
            finally
            {
                foreach (nint ptr in unmanagedRangeBuffers)
                    NativeMemory.Free((void*)ptr);
            }
        }

        private static unsafe DescriptorRange* AllocRanges(List<DescriptorRange> ranges, List<nint> tracked)
        {
            nuint bytes = (nuint)(ranges.Count * sizeof(DescriptorRange));
            void* buffer = NativeMemory.Alloc(bytes);
            var span = new Span<DescriptorRange>(buffer, ranges.Count);
            for (int i = 0; i < ranges.Count; i++)
                span[i] = ranges[i];
            tracked.Add((nint)buffer);
            return (DescriptorRange*)buffer;
        }

        public override void Dispose()
        {
            if (_disposed)
                return;
            Pso.Dispose();
            RootSignature.Dispose();
            _disposed = true;
            GC.SuppressFinalize(this);
        }
    }
}

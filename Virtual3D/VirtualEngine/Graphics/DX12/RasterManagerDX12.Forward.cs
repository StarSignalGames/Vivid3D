using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Virtual3D.Draw;
using Virtual3D.ECS;
using Virtual3D.World;

namespace Virtual3D.Graphics.DX12
{
    public unsafe sealed partial class RasterManagerDX12
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct ForwardPush
        {
            public Matrix4 Model;
            public Matrix4 View;
            public Matrix4 Projection;
            public Vector4 CameraNear;
            public Vector4 FarTimeReceive;
            public Vector4 Parameter0;
            public Vector4 Parameter1;
            public Vector4 Parameter2;
            public Vector4 Parameter3;
            public Matrix4 PrevView;
        }

        private readonly record struct ForwardPipelineKey(
            string ShaderStem,
            ForwardDepthMode DepthMode,
            ForwardBlendMode BlendMode,
            bool DoubleSided);

        private readonly Dictionary<ForwardPipelineKey, PipelineState> _forwardPipelines = new();
        private DescriptorSetLayout? _forwardEmptyLayout;
        private int _forwardLightCount;
        private bool _loggedUnsupportedForwardShadowMode;
        private Matrix4 _forwardPrevView = Matrix4.Identity;
        private static readonly long ForwardStartTimestamp = Stopwatch.GetTimestamp();

        private static bool IsForwardRenderable(in ERenderable renderable) =>
            !renderable.IsSkeletal
            && renderable.Mesh != null
            && renderable.Mesh.IndexCount > 0
            && renderable.Material is MaterialForward
            && (renderable.RenderKind == RenderKind.Rasterizer
                || renderable.RenderKind == RenderKind.RasterizerRT);

        private PipelineState GetForwardPipeline(MaterialForward material)
        {
            var key = new ForwardPipelineKey(
                material.ShaderStem,
                material.DepthMode,
                material.BlendMode,
                material.DoubleSided);
            if (_forwardPipelines.TryGetValue(key, out var pipeline))
                return pipeline;

            _forwardEmptyLayout ??= _api.CreateDescriptorSetLayout(Array.Empty<DescriptorBinding>());
            byte[] vs = DX12ShaderCompiler.LoadOrCompileProjectShader(
                material.ShaderStem + ".vert.hlsl",
                DX12ShaderCompiler.ShaderKind.Vertex);
            byte[] ps = DX12ShaderCompiler.LoadOrCompileProjectShader(
                material.ShaderStem + ".frag.hlsl",
                DX12ShaderCompiler.ShaderKind.Fragment);

            pipeline = _api.CreateGraphicsPipeline(new GraphicsPipelineDesc
            {
                VS = _api.CreateShaderModule(vs),
                FS = _api.CreateShaderModule(ps),
                SetLayouts = new[]
                {
                    _forwardEmptyLayout,
                    _lightingClusterLayout!,
                    _lightingShadowLayout!,
                    _lightingCubeLayout!,
                    _lightingShadow2dLayout!
                },
                ColorFormats = new[] { GPUFormat.R16G16B16A16Sfloat },
                DepthFormat = GPUFormat.D32Sfloat,
                HasDepth = true,
                DepthTest = material.DepthMode != ForwardDepthMode.Disabled,
                DepthWrite = material.DepthMode == ForwardDepthMode.TestAndWrite,
                DepthCompare = CompareOp.LessOrEqual,
                Cull = material.DoubleSided ? CullMode.None : CullMode.Back,
                Topology = PrimitiveTopology.TriangleList,
                Blend = material.BlendMode switch
                {
                    ForwardBlendMode.Alpha => BlendState.Alpha,
                    ForwardBlendMode.Additive => BlendState.Additive,
                    _ => BlendState.Opaque
                },
                VertexLayout = MeshVertexLayout(),
                PushConstants = new[]
                {
                    new PushConstantRangeDesc
                    {
                        Stages = ShaderStage.Vertex | ShaderStage.Fragment,
                        Offset = 0,
                        Size = (uint)sizeof(ForwardPush)
                    }
                }
            });
            _forwardPipelines.Add(key, pipeline);
            return pipeline;
        }

        private void RecordForwardPass(
            CommandBuffer cmd,
            ECSRegistry registry,
            in Matrix4 view,
            in Matrix4 vulkanProj,
            Vector3 camPos,
            float near,
            float far)
        {
            bool hasForward = false;
            for (int i = 0; i < registry.EntityCount; i++)
            {
                if (registry.EntityActive[i]
                    && (registry.ComponentMask[i] & (ECSRegistry.MaskRenderable | ECSRegistry.MaskTransform))
                        == (ECSRegistry.MaskRenderable | ECSRegistry.MaskTransform)
                    && IsForwardRenderable(in registry.Renderables[i]))
                {
                    hasForward = true;
                    break;
                }
            }
            if (!hasForward)
                return;

            if (_lightingClusterSet == null
                || _lightingShadowSet == null
                || _lightingCubeSet == null
                || _lightingShadow2dSet == null)
                return;

            if (!_loggedUnsupportedForwardShadowMode
                && Dx12VsmEnabled)
            {
                _loggedUnsupportedForwardShadowMode = true;
                Console.WriteLine(
                    "[RasterManagerDX12] MaterialForward: VSM visibility is unsupported; " +
                    "VSM lights return visibility 1. Traditional and directional CSM shadows remain available.");
            }

            var gb = _ctx.Deferred;
            cmd.TransitionTexture(gb.Color, ResourceState.ShaderRead, ResourceState.ColorAttachment);
            cmd.TransitionTexture(gb.Depth, ResourceState.ShaderRead, ResourceState.DepthAttachment);
            cmd.BeginRendering(new RenderPassDesc
            {
                Colors = new[]
                {
                    new RenderAttachment
                    {
                        View = gb.ColorView,
                        State = ResourceState.ColorAttachment,
                        Load = LoadOp.Load,
                        Store = StoreOp.Store
                    }
                },
                Depth = new RenderAttachment
                {
                    View = gb.DepthView,
                    State = ResourceState.DepthAttachment,
                    Load = LoadOp.Load,
                    Store = StoreOp.Store
                },
                Width = gb.Width,
                Height = gb.Height,
                LayerCount = 1
            });
            cmd.SetViewport(Viewport.FromSize(gb.Width, gb.Height));
            cmd.SetScissor(ScissorRect.FromSize((int)gb.Width, (int)gb.Height));

            float time = (float)((Stopwatch.GetTimestamp() - ForwardStartTimestamp) / (double)Stopwatch.Frequency);
            for (int i = 0; i < registry.EntityCount; i++)
            {
                if (!registry.EntityActive[i]
                    || (registry.ComponentMask[i] & (ECSRegistry.MaskRenderable | ECSRegistry.MaskTransform))
                        != (ECSRegistry.MaskRenderable | ECSRegistry.MaskTransform))
                    continue;

                ref var renderable = ref registry.Renderables[i];
                if (!IsForwardRenderable(in renderable))
                    continue;

                var material = (MaterialForward)renderable.Material!;
                var pipeline = GetForwardPipeline(material);
                cmd.BindPipeline(pipeline);
                cmd.BindDescriptorSet(PipelineBindPoint.Graphics, pipeline, 1, _lightingClusterSet);
                cmd.BindDescriptorSet(PipelineBindPoint.Graphics, pipeline, 2, _lightingShadowSet);
                cmd.BindDescriptorSet(PipelineBindPoint.Graphics, pipeline, 3, _lightingCubeSet);
                cmd.BindDescriptorSet(PipelineBindPoint.Graphics, pipeline, 4, _lightingShadow2dSet);

                var push = new ForwardPush
                {
                    Model = registry.Transforms[i].WorldMatrix,
                    View = view,
                    Projection = vulkanProj,
                    CameraNear = new Vector4(camPos, near),
                    FarTimeReceive = new Vector4(far, time, material.ReceiveShadows ? 1f : 0f, _forwardLightCount),
                    Parameter0 = material.Parameter0,
                    Parameter1 = material.Parameter1,
                    Parameter2 = material.Parameter2,
                    Parameter3 = material.Parameter3,
                    PrevView = _forwardPrevView
                };
                cmd.PushConstants(
                    pipeline,
                    ShaderStage.Vertex | ShaderStage.Fragment,
                    0,
                    (uint)sizeof(ForwardPush),
                    &push);

                var gpu = GetOrCreateMeshGpu(renderable.Mesh!);
                cmd.BindVertexBuffer(gpu.Vbo);
                cmd.BindIndexBuffer(gpu.Ibo, 0, IndexType.UInt32);
                cmd.DrawIndexed((uint)gpu.IndexCount);
                LastActiveTriangleCount += gpu.IndexCount / 3;
            }
            cmd.EndRendering();
            cmd.TransitionTexture(gb.Color, ResourceState.ColorAttachment, ResourceState.ShaderRead);
            cmd.TransitionTexture(gb.Depth, ResourceState.DepthAttachment, ResourceState.ShaderRead);
            _forwardPrevView = view;
        }

        private void DisposeForwardResources()
        {
            foreach (var pipeline in _forwardPipelines.Values)
                pipeline.Dispose();
            _forwardPipelines.Clear();
            _forwardEmptyLayout?.Dispose();
            _forwardEmptyLayout = null;
        }
    }
}

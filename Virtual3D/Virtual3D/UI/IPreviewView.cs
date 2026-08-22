using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.World;
using Font = Virtual3D.Draw.Font;

namespace VirtualEditor.UI
{
    /// <summary>
    /// Material-focused 3D preview (custom resolve shaders, post-process materials, thumbnail export).
    /// </summary>
    public class IPreviewView : I3DPreview
    {
        private Material? _currentMaterial;
        private Tex2D? _testPostProcessTex;

        public IPreviewView()
        {
            LoadTestPostProcessTexture();
        }

        /// <summary>
        /// Four directional lights — one from each side — with cinematic color washes so
        /// materials read clearly without shadows / IBL (MinimalToolPreview stays cheap).
        /// </summary>
        protected override void CreatePreviewLights()
        {
            _previewLights = new GraphNode[4];

            var lights = new (string name, Vector3 color, float intensity, Vector3 shineDir)[]
            {
                ("PreviewLight_Right", new Vector3(1.00f, 0.50f, 0.32f), 3.2f, -Vector3.UnitX),
                ("PreviewLight_Left",  new Vector3(0.32f, 0.58f, 1.00f), 2.8f,  Vector3.UnitX),
                ("PreviewLight_Front", new Vector3(0.90f, 0.93f, 1.00f), 3.0f, -Vector3.UnitZ),
                ("PreviewLight_Back",  new Vector3(0.70f, 0.38f, 0.92f), 2.4f,  Vector3.UnitZ),
            };

            for (int i = 0; i < lights.Length; i++)
            {
                var (name, color, intensity, shineDir) = lights[i];
                var lightNode = new GraphNode { Name = name };
                lightNode.AddComponent(new GameLight3D
                {
                    Type = Light3DType.Directional,
                    Color = color,
                    Intensity = intensity,
                    CastShadows = false,
                    EnableVolumetric = false
                });

                // Slight downward tilt wraps the subject instead of grazing across the equator.
                Vector3 dir = shineDir + new Vector3(0f, -0.35f, 0f);
                dir.Normalize();
                Vector3 up = Vector3.UnitY;
                if (Math.Abs(Vector3.Dot(dir, up)) > 0.99f)
                    up = Vector3.UnitZ;
                lightNode.LocalRotation = Matrix4.LookAt(Vector3.Zero, dir, up).Inverted().ClearTranslation();

                Graph.AddRoot(lightNode);
                _previewLights[i] = lightNode;
            }
        }

        // Directional lights are infinite — orientation is fixed at creation.
        protected override void LayoutPreviewLights(Vector3 center, float modelRadius) { }

        public override void SetTargetNode(GraphNode node, bool fitCamera = true)
        {
            base.SetTargetNode(node, fitCamera);
            if (_currentMaterial != null)
                ApplyMaterial(_currentMaterial);
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            base.OnUpdate(args);
            if (_currentMaterial is UserMaterial userMat)
                userMat.Time += (float)args.Time;
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            if (_currentMaterial != null && _currentMaterial.IsPostProcess && _currentMaterial is UserMaterial userMat)
            {
                renderer.Flush();

                Tex2D? sourceTex = (_testPostProcessTex != null && !_testPostProcessTex.IsLoading)
                    ? _testPostProcessTex
                    : Tex2D.WhiteTexture;

                userMat.PostProcessSource = sourceTex;
                var shader = userMat.Shader;
                if (shader != null)
                {
                    Vector2 absPos = GetAbsolutePosition();
                    int ry = renderer.ScreenHeight - (int)(absPos.Y + Size.Y);
                    GL.Viewport((int)absPos.X, ry, (int)Size.X, (int)Size.Y);

                    shader.Use();
                    userMat.Apply(Matrix4.Identity, Matrix4.Identity, Matrix4.Identity, Matrix4.Identity);
                    shader.SetMatrix4("projection", Matrix4.Identity);
                    renderer.DrawQuad();
                    GL.Viewport(0, 0, renderer.ScreenWidth, renderer.ScreenHeight);
                }

                return;
            }

            base.OnRender(renderer, font);
        }

        public void ApplyMaterial(Material mat)
        {
            _currentMaterial = mat;

            bool isRtMaterial = mat is UserMaterial um
                && !string.IsNullOrEmpty(um.VulkanChitSpvPath);
            // Editor compile emits a raster resolve sibling for RT graphs — use that instead
            // of the isolated tool-preview RT pipeline (shared-device CreateRayTracingPipelines crash).
            bool useRasterRtPreview = isRtMaterial
                && mat is UserMaterial rtUm
                && !string.IsNullOrEmpty(rtUm.VulkanResolveSpvPath);

            SyncRaytracePassMode(false);

            if (TargetNode == null)
                return;

            // Finish any in-flight preview frame before swapping custom resolve pipelines.
            if (GameRenderer is Virtual3D.Draw.GameRenderer gr && gr.IsRenderTaskInFlight)
                gr.Wait();

            if (useRasterRtPreview)
            {
                RecursiveApplyMaterial(TargetNode, mat, isRtMaterial: false);
                TargetNode.RenderKind = RenderKind.Rasterizer;
                if (mat is UserMaterial userMat && GameRenderer?.RasterManager is Virtual3D.Draw.VulkanRasterManager raster)
                {
                    raster.SetCustomResolveShader(userMat.VulkanResolveSpvPath, userMat);
                    raster.EnsureCustomResolvePipelineReady(userMat);
                }
            }
            else if (isRtMaterial)
            {
                // RT graph not yet compiled with editor preview resolve — re-hit Compile.
                RecursiveApplyMaterial(TargetNode, mat, isRtMaterial: false);
                TargetNode.RenderKind = RenderKind.Rasterizer;
            }
            else
            {
                RecursiveApplyMaterial(TargetNode, mat, isRtMaterial: false);
                TargetNode.RenderKind = RenderKind.Rasterizer;
                if (mat is UserMaterial userMat && GameRenderer?.RasterManager is Virtual3D.Draw.VulkanRasterManager raster)
                {
                    raster.SetCustomResolveShader(userMat.VulkanResolveSpvPath, userMat);
                    raster.EnsureCustomResolvePipelineReady(userMat);
                }
            }

            InvalidateRenderCache();
            Bake();
        }

        /// <summary>
        /// RT materials require the hybrid ray-tracing path; raster-only tool previews skip it.
        /// </summary>
        private void SyncRaytracePassMode(bool enableRaytrace)
        {
            EnableRaytracePass = enableRaytrace;
            if (GameRenderer is not Virtual3D.Draw.GameRenderer gr)
                return;
            if (gr.SkipRaytracePass == enableRaytrace)
            {
                gr.SkipRaytracePass = !enableRaytrace;
                InvalidateRenderCache();
            }
        }

        public void SavePreviewImage(string path)
        {
            var rt = RenderTarget;
            if (rt == null || GameRenderer == null)
            {
                Console.WriteLine("[IPreviewView] Cannot save preview image: RenderTarget or renderer is null.");
                return;
            }

            Tex2D? colorTex = rt.ColorOutputTex;
            if (colorTex?.VulkanTexture == null)
            {
                Console.WriteLine("[IPreviewView] Cannot save preview image: ColorOutputTex is null.");
                return;
            }

            SaveColorTextureToPng(colorTex, path);
        }

        private void LoadTestPostProcessTexture()
        {
            string projPath = ProjectInfo.CurrentProjectPath;
            var pathList = new List<string>
            {
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "editor", "testpass.png"),
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "editor", "testpass.png"),
                "editor/testpass.png",
                "testpass.png"
            };

            if (!string.IsNullOrEmpty(projPath))
            {
                pathList.Insert(0, Path.Combine(projPath, "editor", "testpass.png"));
                pathList.Insert(1, Path.Combine(projPath, "testpass.png"));
            }

            foreach (string path in pathList)
            {
                if (!File.Exists(path))
                    continue;

                _testPostProcessTex = new Tex2D(path);
                return;
            }
        }

        private static void RecursiveApplyMaterial(GraphNode node, Material mat, bool isRtMaterial)
        {
            foreach (var comp in node.Components)
            {
                if (comp is StaticMeshComponent smc)
                {
                    smc.Material = mat;
                    // RT materials must also populate RaytracedMaterial so the RT pipeline
                    // detects the custom chit shader and so BakeToECS routes it correctly.
                    smc.RaytracedMaterial = isRtMaterial ? mat : null;
                }
                else if (comp is SkeletalMeshComponent skmc)
                {
                    skmc.Material = mat;
                    skmc.RaytracedMaterial = isRtMaterial ? mat : null;
                }
            }

            foreach (var child in node.Children.OfType<GraphNode>())
                RecursiveApplyMaterial(child, mat, isRtMaterial);
        }

        private unsafe void SaveColorTextureToPng(Tex2D colorTex, string path)
        {
            try
            {
                var tex = colorTex.VulkanTexture!;
                var ctx = Virtual3D.Vulkan.VulkanEngine.Context;
                if (ctx == null)
                    return;

                ctx.Vk.DeviceWaitIdle(ctx.Device);

                int bytesPerPixel = 4;
                if (tex.Format == Silk.NET.Vulkan.Format.R16G16B16A16Sfloat)
                    bytesPerPixel = 8;
                else if (tex.Format == Silk.NET.Vulkan.Format.R32G32B32A32Sfloat)
                    bytesPerPixel = 16;

                ulong imageSize = (ulong)(tex.Width * tex.Height * bytesPerPixel);
                var rt = RenderTarget!;

                using (var staging = new VulkanBuffer(
                    ctx.Vk,
                    ctx.Device,
                    ctx.PhysicalDevice,
                    imageSize,
                    Silk.NET.Vulkan.BufferUsageFlags.TransferDstBit,
                    Silk.NET.Vulkan.MemoryPropertyFlags.HostVisibleBit | Silk.NET.Vulkan.MemoryPropertyFlags.HostCoherentBit))
                {
                    rt.ExecuteOneTimeCommands(cmd =>
                    {
                        var region = new Silk.NET.Vulkan.BufferImageCopy
                        {
                            BufferOffset = 0,
                            BufferRowLength = 0,
                            BufferImageHeight = 0,
                            ImageSubresource = new Silk.NET.Vulkan.ImageSubresourceLayers(
                                Silk.NET.Vulkan.ImageAspectFlags.ColorBit, 0, 0, 1),
                            ImageExtent = new Silk.NET.Vulkan.Extent3D(tex.Width, tex.Height, 1)
                        };
                        ctx.Vk.CmdCopyImageToBuffer(cmd, tex.Handle, tex.PreferredLayout, staging.Buffer, 1, &region);
                    });

                    byte[] convertedBytes = new byte[tex.Width * tex.Height * 4];
                    if (tex.Format == Silk.NET.Vulkan.Format.R16G16B16A16Sfloat)
                    {
                        ushort* src = (ushort*)staging.MappedData;
                        fixed (byte* dstStart = convertedBytes)
                        {
                            byte* dst = dstStart;
                            int pixelCount = (int)(tex.Width * tex.Height);
                            for (int i = 0; i < pixelCount; i++)
                            {
                                float r = (float)BitConverter.Int16BitsToHalf((short)src[i * 4 + 0]);
                                float g = (float)BitConverter.Int16BitsToHalf((short)src[i * 4 + 1]);
                                float b = (float)BitConverter.Int16BitsToHalf((short)src[i * 4 + 2]);
                                float a = (float)BitConverter.Int16BitsToHalf((short)src[i * 4 + 3]);

                                dst[0] = (byte)Math.Clamp(r * 255f, 0, 255);
                                dst[1] = (byte)Math.Clamp(g * 255f, 0, 255);
                                dst[2] = (byte)Math.Clamp(b * 255f, 0, 255);
                                dst[3] = (byte)Math.Clamp(a * 255f, 0, 255);
                                dst += 4;
                            }
                        }
                    }
                    else if (tex.Format == Silk.NET.Vulkan.Format.R32G32B32A32Sfloat)
                    {
                        float* src = (float*)staging.MappedData;
                        fixed (byte* dstStart = convertedBytes)
                        {
                            byte* dst = dstStart;
                            int pixelCount = (int)(tex.Width * tex.Height);
                            for (int i = 0; i < pixelCount; i++)
                            {
                                dst[0] = (byte)Math.Clamp(src[i * 4 + 0] * 255f, 0, 255);
                                dst[1] = (byte)Math.Clamp(src[i * 4 + 1] * 255f, 0, 255);
                                dst[2] = (byte)Math.Clamp(src[i * 4 + 2] * 255f, 0, 255);
                                dst[3] = (byte)Math.Clamp(src[i * 4 + 3] * 255f, 0, 255);
                                dst += 4;
                            }
                        }
                    }
                    else
                    {
                        System.Runtime.InteropServices.Marshal.Copy((IntPtr)staging.MappedData, convertedBytes, 0, convertedBytes.Length);
                    }

                    using (var mat = OpenCvSharp.Mat.FromPixelData((int)tex.Height, (int)tex.Width, OpenCvSharp.MatType.CV_8UC4, convertedBytes))
                    using (var bgraMat = new OpenCvSharp.Mat())
                    using (var thumbMat = new OpenCvSharp.Mat())
                    {
                        OpenCvSharp.Cv2.CvtColor(mat, bgraMat, OpenCvSharp.ColorConversionCodes.RGBA2BGRA);
                        OpenCvSharp.Cv2.Resize(bgraMat, thumbMat, new OpenCvSharp.Size(128, 128), 0, 0, OpenCvSharp.InterpolationFlags.Area);
                        OpenCvSharp.Cv2.ImEncode(".png", thumbMat, out byte[] pngBytes);
                        File.WriteAllBytes(path, pngBytes);
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[IPreviewView] Error saving preview image: {ex.Message}");
            }
        }
    }
}

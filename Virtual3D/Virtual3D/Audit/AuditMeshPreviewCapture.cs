using System;
using System.Collections.Generic;
using System.IO;
using OpenCvSharp;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.Vulkan;
using Virtual3D.World;
using Virtual3D.Video;

namespace VirtualEditor.Audit
{
    /// <summary>
    /// Offscreen mesh thumbnails for Project Audit: frames with <see cref="EditorMeshFraming"/>
    /// (same FOV-fit as Scene View) and renders via an isolated tool-preview RT (not shown in UI).
    /// </summary>
    public sealed class AuditMeshPreviewCapture : IDisposable
    {
        private const int PreviewWidth = 512;
        private const int PreviewHeight = 512;
        private const float PreviewFov = 60f;
        private const float PreviewNear = 0.1f;
        private const float PreviewFar = 5000f;
        /// <summary>Matches a typical Scene View 3/4 approach angle.</summary>
        private const float OrbitYawDegrees = -35f;
        private const float OrbitPitchDegrees = 28f;

        private readonly string _tempDir;
        private readonly Dictionary<string, string> _cache = new(StringComparer.OrdinalIgnoreCase);
        private readonly GameGraph _graph = new();
        private readonly GraphNode _cameraNode;
        private readonly CameraComponent _camera;
        private readonly GraphNode[] _lights;
        private GraphNode? _targetRoot;
        private VulkanRTManager? _rt;
        private GameRenderer? _renderer;
        private int _captureIndex;
        private bool _disposed;
        private Func<GraphNode, NodeComponent, string?>? _previousHook;
        private Func<GraphNode, NodeComponent, string?>? _sessionHook;
        private Action<Action>? _runOnMain;
        private readonly int _gpuThreadId;

        private AuditMeshPreviewCapture(Action<Action>? runOnMain, int gpuThreadId)
        {
            _runOnMain = runOnMain;
            _gpuThreadId = gpuThreadId;
            _tempDir = Path.Combine(Path.GetTempPath(), "Virtual3DProjectAudit", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);

            _cameraNode = new GraphNode { Name = "AuditPreviewCamera" };
            _camera = _cameraNode.AddComponent<CameraComponent>();
            _camera.FieldOfView = PreviewFov;
            _camera.NearPlane = PreviewNear;
            _camera.FarPlane = PreviewFar;
            _camera.AspectRatio = PreviewWidth / (float)PreviewHeight;
            _graph.AddRoot(_cameraNode);

            _lights = CreateLights(_graph);
        }

        /// <summary>
        /// Registers the mesh-preview hook on <see cref="ProjectAuditWriter"/> for the duration of the session.
        /// GPU capture always runs on the UI thread via <paramref name="runOnMain"/>.
        /// Call from the UI thread so <paramref name="gpuThreadId"/> defaults correctly, or pass it explicitly.
        /// </summary>
        public static AuditMeshPreviewCapture BeginSession(Action<Action>? runOnMain = null, int? gpuThreadId = null)
        {
            var session = new AuditMeshPreviewCapture(runOnMain, gpuThreadId ?? Environment.CurrentManagedThreadId);
            session._previousHook = ProjectAuditWriter.CaptureMeshPreviewImage;
            session._sessionHook = session.Capture;
            ProjectAuditWriter.CaptureMeshPreviewImage = session._sessionHook;
            return session;
        }

        public string? Capture(GraphNode owner, NodeComponent meshComponent)
        {
            if (_disposed || owner == null || meshComponent == null)
                return null;

            Mesh? mesh = meshComponent switch
            {
                StaticMeshComponent sm => sm.Mesh,
                SkeletalMeshComponent sk => sk.Mesh,
                _ => null
            };
            if (mesh == null)
                return null;

            string cacheKey = BuildCacheKey(meshComponent, mesh);
            if (_cache.TryGetValue(cacheKey, out string? cached) && File.Exists(cached))
                return cached;

            if (_runOnMain != null && Environment.CurrentManagedThreadId != _gpuThreadId)
            {
                string? result = null;
                Exception? error = null;
                _runOnMain(() =>
                {
                    try { result = CaptureOnGpuThread(owner, meshComponent, cacheKey); }
                    catch (Exception ex) { error = ex; }
                });
                if (error != null)
                    Console.WriteLine($"[AuditMeshPreviewCapture] {error.GetType().Name}: {error.Message}");
                return result;
            }

            return CaptureOnGpuThread(owner, meshComponent, cacheKey);
        }

        private string? CaptureOnGpuThread(GraphNode owner, NodeComponent meshComponent, string cacheKey)
        {
            if (_cache.TryGetValue(cacheKey, out string? cached) && File.Exists(cached))
                return cached;

            try
            {
                EnsureRenderer();
                if (_rt == null || _renderer == null || VulkanEngine.Context == null)
                    return null;

                ClearTarget();
                GraphNode previewNode = BuildPreviewNode(owner, meshComponent);
                _targetRoot = previewNode;
                _graph.AddRoot(previewNode);
                _graph.StructureDirty = true;
                _graph.IsDirty = true;
                _graph.BeginSimulationFrame();
                _graph.UpdateAnimationMatrices();

                if (!EditorMeshFraming.TryComputeIsolatedFramePose(
                        previewNode,
                        PreviewFov,
                        _camera.AspectRatio,
                        PreviewNear,
                        OrbitYawDegrees,
                        OrbitPitchDegrees,
                        out Vector3 camPos,
                        out Vector3 lookTarget))
                {
                    ClearTarget();
                    return null;
                }

                LayoutLights(lookTarget, (camPos - lookTarget).Length);
                ApplyCameraPose(camPos, lookTarget);

                _graph.BeginSimulationFrame();
                _graph.UpdateAnimationMatrices();

                var prevRenderer = GameRenderer.Current;
                var prevRt = VulkanRTManager.Current;
                try
                {
                    _renderer.WithRenderContext(_rt, () =>
                    {
                        _renderer.Bake(_graph, _rt);
                        if (_renderer.World != null)
                            _rt.WaitForTexturesECS(_renderer.World);
                    });

                    _renderer.Wait();
                    _renderer.RenderIsolated(_rt, _camera, _graph);
                    _renderer.Wait();

                    _rt.CopySdrToUiStable();
                    Tex2D? sdr = _rt.UiStableSdrTex ?? _rt.SdrOutputTex ?? _rt.RasterColorOutputTex ?? _rt.ColorOutputTex;
                    if (sdr == null)
                        return null;

                    if (!CineExportFrameCapture.TryCaptureComposite(sdr, PreviewWidth, PreviewHeight, out byte[] bgra, out int w, out int h)
                        || bgra.Length == 0 || w <= 0 || h <= 0)
                        return null;

                    string path = Path.Combine(_tempDir, $"mesh_{_captureIndex++:D5}.png");
                    SavePng(path, bgra, w, h);
                    _cache[cacheKey] = path;
                    return path;
                }
                finally
                {
                    GameRenderer.Current = prevRenderer;
                    VulkanRTManager.Current = prevRt;
                    ClearTarget();
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[AuditMeshPreviewCapture] {ex.GetType().Name}: {ex.Message}");
                ClearTarget();
                return null;
            }
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;

            if (ReferenceEquals(ProjectAuditWriter.CaptureMeshPreviewImage, _sessionHook))
                ProjectAuditWriter.CaptureMeshPreviewImage = _previousHook;

            void CleanupGpu()
            {
                ClearTarget();
                ReleaseGpu();
            }

            try
            {
                if (_runOnMain != null && Environment.CurrentManagedThreadId != _gpuThreadId)
                    _runOnMain(CleanupGpu);
                else
                    CleanupGpu();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[AuditMeshPreviewCapture] Dispose GPU: {ex.Message}");
            }

            try
            {
                if (Directory.Exists(_tempDir))
                    Directory.Delete(_tempDir, recursive: true);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[AuditMeshPreviewCapture] Temp cleanup: {ex.Message}");
            }
        }

        private void EnsureRenderer()
        {
            if (_rt != null && _renderer != null)
                return;

            var ctx = VulkanEngine.Context;
            if (ctx == null)
                throw new InvalidOperationException("Vulkan is not initialized.");

            var prevRenderer = GameRenderer.Current;
            var prevRt = VulkanRTManager.Current;
            var prevRaster = VulkanRasterManager.FindForRt(prevRt) ?? prevRenderer?.RasterManager;

            _rt = new VulkanRTManager(ctx, PreviewWidth, PreviewHeight, ownsContext: false, toolPreview: true);
            _renderer = new GameRenderer
            {
                SkipRaytracePass = true,
                MinimalToolPreview = true,
                EnableParticles = false,
                Upscaling = GameRenderer.UpScalingType.None
            };

            GameRenderer.Current = prevRenderer;
            VulkanRTManager.Current = prevRt;
            if (prevRaster != null)
                VulkanRasterManager.PromoteInstance(prevRaster);
        }

        private void ReleaseGpu()
        {
            try { _renderer?.Wait(); } catch { /* ignore */ }
            try { _renderer?.Dispose(); } catch { /* ignore */ }
            _renderer = null;
            try { _rt?.Dispose(); } catch { /* ignore */ }
            _rt = null;
        }

        private void ClearTarget()
        {
            if (_targetRoot == null)
                return;
            try { _graph.RemoveRoot(_targetRoot); } catch { /* ignore */ }
            _targetRoot = null;
            _graph.StructureDirty = true;
        }

        private void ApplyCameraPose(Vector3 cameraPosition, Vector3 lookTarget)
        {
            _cameraNode.LocalPosition = cameraPosition;
            var view = Matrix4.LookAt(cameraPosition, lookTarget, Vector3.UnitY);
            _cameraNode.LocalRotation = Matrix4.Invert(view).ClearTranslation();
            _camera.FieldOfView = PreviewFov;
            _camera.NearPlane = PreviewNear;
            _camera.FarPlane = PreviewFar;
            _camera.AspectRatio = PreviewWidth / (float)PreviewHeight;
            _cameraNode.UpdateWorldTransform(Matrix4.Identity);
        }

        private void LayoutLights(Vector3 center, float distance)
        {
            float lightDistance = Math.Max(5f, distance * 0.85f);
            float lightHeight = center.Y + Math.Max(1f, distance * 0.35f);
            if (_lights.Length > 0)
            {
                _lights[0].LocalPosition = new Vector3(
                    center.X + lightDistance * 0.55f,
                    lightHeight,
                    center.Z + lightDistance * 0.55f);
                var lc = _lights[0].GetComponent<GameLight3D>();
                if (lc != null)
                    lc.Range = lightDistance * 3f;
            }
        }

        private static GraphNode[] CreateLights(GameGraph graph)
        {
            var lightNode = new GraphNode { Name = "AuditPreviewLight" };
            lightNode.AddComponent(new GameLight3D
            {
                Type = Light3DType.Point,
                Color = new Vector3(1f, 0.96f, 0.9f),
                Intensity = 10f,
                Range = 40f,
                CastShadows = false,
                EnableVolumetric = false
            });
            graph.AddRoot(lightNode);
            return new[] { lightNode };
        }

        private static GraphNode BuildPreviewNode(GraphNode owner, NodeComponent meshComponent)
        {
            var preview = new GraphNode { Name = owner.Name ?? "AuditMesh" };
            // Normalize oversized import roots the same way I3DPreview does.
            if (string.Equals(owner.Name, "ImportedRoot", StringComparison.Ordinal) && owner.LocalScale.X > 50f)
                preview.LocalScale = new Vector3(0.01f);

            if (meshComponent is StaticMeshComponent sm)
            {
                preview.AddComponent(new StaticMeshComponent
                {
                    Mesh = sm.Mesh,
                    Material = sm.Material,
                    RaytracedMaterial = sm.RaytracedMaterial,
                    ModelPath = sm.ModelPath,
                    MeshIndex = sm.MeshIndex,
                    IsEnabled = true
                });
            }
            else if (meshComponent is SkeletalMeshComponent sk)
            {
                preview.AddComponent(new SkeletalMeshComponent
                {
                    Mesh = sk.Mesh,
                    Material = sk.Material,
                    RaytracedMaterial = sk.RaytracedMaterial,
                    ModelPath = sk.ModelPath,
                    MeshIndex = sk.MeshIndex,
                    Skeleton = sk.Skeleton,
                    BoneMatrices = sk.BoneMatrices,
                    IsEnabled = true
                });
            }

            return preview;
        }

        private static string BuildCacheKey(NodeComponent comp, Mesh mesh)
        {
            string kind = comp.GetType().Name;
            string path = comp switch
            {
                StaticMeshComponent sm => sm.ModelPath ?? "",
                SkeletalMeshComponent sk => sk.ModelPath ?? "",
                _ => ""
            };
            int index = comp switch
            {
                StaticMeshComponent sm => sm.MeshIndex,
                SkeletalMeshComponent sk => sk.MeshIndex,
                _ => 0
            };
            // Mesh instance identity covers path-less procedural meshes.
            return $"{kind}|{path}|{index}|{mesh.GetHashCode()}";
        }

        private static void SavePng(string path, byte[] bgra, int width, int height)
        {
            using var mat = Mat.FromPixelData(height, width, MatType.CV_8UC4, bgra);
            Cv2.ImEncode(".png", mat, out byte[] png);
            File.WriteAllBytes(path, png);
        }
    }
}

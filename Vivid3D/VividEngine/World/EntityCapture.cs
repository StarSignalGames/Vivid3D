using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Vivid3D.Core;
using Vivid3D.Draw;
using Vivid3D.Video;
using Vivid3D.Vulkan;
using Vivid3D.World;

namespace Vivid3D.World
{
    /// <summary>
    /// Renders a 3D entity (a GameNode and every mesh under it) to a texture: one isolated offscreen frame, lit and
    /// framed to fit the whole entity, with the entity turned by <c>rotationDegrees</c> first.
    ///
    /// Script use (safe from any thread, e.g. a script's OnUpdate):
    ///   <c>mut req = EntityCapture.Request(this, vec3(0.0, 180.0, 0.0))</c>, then each frame check
    ///   <c>req.IsDone</c>; when done, <c>req.Texture</c> is the image (null = failed, see <c>req.Error</c>).
    ///   The capture is a GPU pass, so it is queued and run on the main thread, and held until the scene is rendering.
    ///   <see cref="Capture"/> is the direct form: it does the pass right now and must be called from the main thread
    ///   with the scene already rendering.
    ///   rotationDegrees.X = pitch (about X), .Y = yaw (about Y, the model's up), .Z = roll (about Z).
    ///   Turned by yaw first, then pitch, then roll.
    ///
    /// The result is a <see cref="Tex2D"/> the caller keeps (it is not shared; Dispose it when no longer wanted).
    ///
    /// The capture rig (a tool-preview render target, renderer, camera, three lights) is built on the first capture and reused.
    /// The lights are cinematic (key, fill, rim) and never cast shadows: they are created with shadows off.
    /// Only the mesh parts are copied into the rig, so the entity itself is untouched and keeps rendering in the scene.
    /// </summary>
    public static class EntityCapture
    {
        public const int DefaultSize = 384;

        private const float Fov = 40f;          // a narrower lens than the editor: the subject reads without stretching
        private const float NearPlane = 0.1f;
        private const float FarPlane = 50000f;

        // Camera direction from the entity's centre: a 3/4 view from above and to the side.
        private static readonly Vector3 ViewDir = Vector3.Normalize(new Vector3(0.62f, 0.5f, 0.6f));

        private static VulkanRTManager? _rt;
        private static GameRenderer? _renderer;
        private static GameGraph? _graph;
        private static GraphNode? _cameraNode;
        private static CameraComponent? _camera;
        private static GraphNode[] _lights = Array.Empty<GraphNode>();   // key, fill, rim
        private static GraphNode? _target;      // the copied parts for the current capture (replaced each call)
        private static int _size;
        private static int _rigThreadId = -1;   // thread that built _rt (ProcessPending* must match)

        /// <summary>Why the last <see cref="Capture"/> returned null ("" after a success).</summary>
        public static string LastError { get; private set; } = "";

        // ------------------------------------------------------------------ queued requests (any thread)

        /// <summary>A queued capture. Poll <see cref="IsDone"/>; then <see cref="Texture"/> (null = failed, see <see cref="Error"/>).</summary>
        public sealed class CaptureRequest
        {
            internal GraphNode Entity = null!;
            internal Vector3 Rotation;
            internal int Size;
            internal string Exclude = "";
            internal string FrameExclude = "";
            internal int Tries;
            private volatile bool _done;
            // Properties, not fields: the RL script engine reads properties only.
            public bool IsDone { get => _done; internal set => _done = value; }
            public Tex2D? Texture { get; internal set; }
            public string Error { get; internal set; } = "";
        }

        /// <summary>
        /// Nudge the main thread to run the queue. Call each frame while a request is not done (the UI drains its post
        /// queue until empty, so the pump cannot keep itself alive).
        /// </summary>
        public static void Kick()
        {
            lock (_gate)
            {
                if (_pending.Count > 0)
                    PostPump();
            }
        }

        /// <summary>Scene frames that must have rendered before a queued capture runs (the scene is up, meshes uploaded).</summary>
        private const long ReadyFrames = 5;
        private const int MaxTries = 600;       // pump ticks (about 10 s of frames) a request waits for readiness

        private static readonly object _gate = new object();
        private static readonly List<CaptureRequest> _pending = new List<CaptureRequest>();
        private static bool _pumpPosted;

        /// <summary>
        /// Queue a capture of <paramref name="entity"/>. Safe from any thread. It runs on the main thread once the scene is
        /// rendering; asking again for the same entity while one is pending returns the pending request. Keep calling it
        /// each frame until <see cref="CaptureRequest.IsDone"/>: each call nudges the main thread to run the queue.
        /// </summary>
        public static CaptureRequest Request(GraphNode entity, Vector3 rotationDegrees, int size = DefaultSize, string excludeNames = "", string frameExcludeNames = "")
        {
            lock (_gate)
            {
                foreach (CaptureRequest p in _pending)
                    if (ReferenceEquals(p.Entity, entity))
                    {
                        PostPump();
                        return p;
                    }
                var req = new CaptureRequest { Entity = entity, Rotation = rotationDegrees, Size = size, Exclude = excludeNames ?? "", FrameExclude = frameExcludeNames ?? "" };
                if (entity == null)
                {
                    req.Error = "entity is null";
                    req.IsDone = true;
                    return req;
                }
                _pending.Add(req);
                PostPump();
                return req;
            }
        }

        /// <summary>
        /// True when the scene is up and rendering. FrameCount only advances after real scene frames, so load-time
        /// OnSceneLoaded / workers stay out until the viewport has actually drawn.
        /// </summary>
        public static bool IsReady =>
            VulkanEngine.Context != null
            && GameRenderer.Current != null
            && VulkanRTManager.Current != null
            && GameRenderer.FrameCount >= ReadyFrames;

        // Prefer the scene RT's main-thread queue (same thread as ProcessPending*), else play/editor UI Post.
        private static void PostPump()
        {
            if (_pumpPosted)
                return;
            var sceneRt = VulkanRTManager.Current;
            if (sceneRt != null)
            {
                _pumpPosted = true;
                sceneRt.EnqueueMainThreadAction(Pump);
                return;
            }
            var ui = GameManager.PlayOrCurrentUI;
            if (ui == null)
                return;                         // no UI yet: the next Request() call posts it
            _pumpPosted = true;
            ui.Post(Pump);
        }

        // Runs on the engine main thread, once per post. It must NOT re-post itself: UI drains its post queue until empty,
        // so that would spin forever. One capture per pump; the caller re-Kicks next frame for the rest.
        private static void Pump()
        {
            CaptureRequest? work = null;
            lock (_gate)
            {
                _pumpPosted = false;
                if (_pending.Count > 0 && IsReady)
                {
                    work = _pending[0];
                    _pending.RemoveAt(0);
                }
                else
                {
                    for (int i = _pending.Count - 1; i >= 0; i--)
                        if (++_pending[i].Tries > MaxTries)
                        {
                            _pending[i].Error = "scene never became ready";
                            _pending[i].IsDone = true;
                            _pending.RemoveAt(i);
                        }
                }
            }

            if (work == null)
                return;

            if (!IsReady)
            {
                lock (_gate) { _pending.Insert(0, work); }
                return;
            }

            try
            {
                work.Texture = Capture(work.Entity, work.Rotation, work.Size, work.Exclude, work.FrameExclude);
                work.Error = work.Texture == null ? LastError : "";
            }
            catch (Exception ex)
            {
                work.Texture = null;
                work.Error = ex.GetType().Name + ": " + ex.Message;
                Console.WriteLine("[EntityCapture] pump capture of '" + work.Entity.Name + "' failed: " + work.Error);
            }
            work.IsDone = true;
        }

        private struct Part
        {
            public NodeComponent Component;
            public Mesh Mesh;
            public Matrix4 Relative;            // part world -> entity space
            public bool NoFrame;                // drawn, but not counted when the camera is framed
        }

        /// <summary>
        /// Capture <paramref name="entity"/> (its meshes, and every child's) as a square texture of <paramref name="size"/>
        /// pixels, turned by <paramref name="rotationDegrees"/>. Null when it cannot be captured.
        /// </summary>
        public static Tex2D? Capture(GraphNode entity, Vector3 rotationDegrees, int size = DefaultSize, string excludeNames = "", string frameExcludeNames = "")
        {
            LastError = "";
            if (entity == null)
            {
                LastError = "entity is null";
                return null;
            }

            try
            {
                if (!IsReady)
                {
                    LastError = "scene not rendering yet";
                    return null;
                }

                // Do NOT call GameRenderer.Current.Wait() here: Wait() runs ProcessPendingMeshInvalidations on the
                // scene RT, and PlayUI/script pumps are not always that RT's creating thread.
                // The frame being recorded on the render worker must be finished first, though: the capture shares
                // material / descriptor state with it, and updating that while the frame has it bound is what the
                // validation layer reports (a command buffer made invalid by a descriptor set updated under it).
                // Frames are started from the main thread, which is busy capturing, so none starts meanwhile.
                GameRenderer.Current?.WaitForInFlightFrame();

                int px = Math.Clamp(size, 64, 1024);
                if (!EnsureRig(px))
                {
                    LastError = "Vulkan context not ready";
                    return null;
                }

                // Collect every mesh under the entity, expressed in the entity's own space.
                Matrix4 entityWorld = entity.WorldMatrix;
                if (!TryInvert(entityWorld, out Matrix4 entityInverse))
                    return null;
                var parts = new List<Part>();
                Collect(entity, entityInverse, parts, ParseNames(excludeNames), ParseNames(frameExcludeNames), false);
                if (parts.Count == 0)
                {
                    LastError = "no meshes loaded under the entity yet";
                    return null;
                }

                // The turn the caller asked for: yaw first, then pitch, then roll (row-vector order).
                Matrix4 turn = Matrix4.CreateRotationY(Radians(rotationDegrees.Y))
                             * Matrix4.CreateRotationX(Radians(rotationDegrees.X))
                             * Matrix4.CreateRotationZ(Radians(rotationDegrees.Z));

                // Frame the turned entity: a sphere around its bounds, seen from ViewDir.
                if (!Bounds(parts, turn, out Vector3 centre, out float radius))
                    return null;
                float distance = Math.Max(radius, 0.05f) / MathF.Sin(Radians(Fov * 0.5f)) * 1.08f;

                ClearTarget();
                var target = new GraphNode { Name = "EntityCapture.Target" };
                foreach (Part p in parts)
                {
                    var part = CopyPart(p);
                    target.AddChild(part, false);
                }
                target.LocalRotation = turn;
                _target = target;
                _graph!.AddRoot(target);
                _graph.StructureDirty = true;
                _graph.IsDirty = true;

                Vector3 camPos = centre + ViewDir * distance;
                LayoutLight(centre, distance);
                ApplyCamera(camPos, centre);

                _graph.BeginSimulationFrame();
                _graph.UpdateAnimationMatrices();

                // The same camera, for the matte (alpha) that is cut from the frame afterwards.
                Matrix4 viewProj = Matrix4.LookAt(camPos, centre, Vector3.UnitY)
                                 * Matrix4.CreatePerspectiveFieldOfView(Radians(Fov), 1f, NearPlane, FarPlane);

                Tex2D? result = Render(px, parts, turn, viewProj);
                if (result == null && LastError == "")
                    LastError = "render/readback returned nothing";
                return result;
            }
            catch (Exception ex)
            {
                LastError = ex.GetType().Name + ": " + ex.Message;
                Console.WriteLine("[EntityCapture] capture of '" + entity.Name + "' failed: " + ex.GetType().Name + ": " + ex.Message);
                return null;
            }
            finally
            {
                ClearTarget();
            }
        }

        // ------------------------------------------------------------------ rig

        /// <summary>Build the render target, renderer, camera and lights the first time (or when size/thread changes).</summary>
        private static bool EnsureRig(int px)
        {
            int tid = Environment.CurrentManagedThreadId;
            if (_rt != null && _renderer != null && _graph != null && _size == px && _rigThreadId == tid)
                return true;

            var ctx = VulkanEngine.Context;
            if (ctx == null)
                return false;

            ReleaseRig();

            var prevRenderer = GameRenderer.Current;
            var prevRt = VulkanRTManager.Current;
            var prevRaster = VulkanRasterManager.FindForRt(prevRt) ?? prevRenderer?.RasterManager;

            _rt = new VulkanRTManager(ctx, px, px, ownsContext: false, toolPreview: true);
            _rigThreadId = tid;
            _renderer = new GameRenderer
            {
                SkipRaytracePass = true,
                MinimalToolPreview = true,
                EnableParticles = false,
                Upscaling = GameRenderer.UpScalingType.None
            };

            // The renderer's constructor leaves its own globals behind; put the game's renderer back.
            GameRenderer.Current = prevRenderer;
            VulkanRTManager.Current = prevRt;
            if (prevRaster != null)
                VulkanRasterManager.PromoteInstance(prevRaster);

            _graph = new GameGraph();
            _cameraNode = new GraphNode { Name = "EntityCapture.Camera" };
            _camera = _cameraNode.AddComponent<CameraComponent>();
            _camera.FieldOfView = Fov;
            _camera.NearPlane = NearPlane;
            _camera.FarPlane = FarPlane;
            _camera.AspectRatio = 1f;
            _graph.AddRoot(_cameraNode);
            _lights = CreateLights(_graph);

            _size = px;
            return true;
        }

        private static void ReleaseRig()
        {
            // Never Wait() the capture renderer against the scene Current — that ProcessPending hits the wrong RT.
            try
            {
                if (_renderer != null && _rt != null)
                {
                    var prev = VulkanRTManager.Current;
                    try
                    {
                        VulkanRTManager.Current = _rt;
                        _renderer.Wait(TimeSpan.FromSeconds(2));
                    }
                    finally { VulkanRTManager.Current = prev; }
                }
            }
            catch { /* ignore */ }
            try { _renderer?.Dispose(); } catch { /* ignore */ }
            try { _rt?.Dispose(); } catch { /* ignore */ }
            _renderer = null;
            _rt = null;
            _size = 0;
            _rigThreadId = -1;
            _lights = Array.Empty<GraphNode>();
            _graph = null;
            _cameraNode = null;
            _camera = null;
        }

        /// <summary>
        /// Three cinematic point lights: a warm key, a dim cool fill and a bright rim from behind. CastShadows is
        /// false in the initializer, so no shadow map is ever requested for them (nothing created then removed).
        /// </summary>
        private static GraphNode[] CreateLights(GameGraph graph)
        {
            GraphNode Make(string name, Vector3 color, float intensity)
            {
                var node = new GraphNode { Name = name };
                node.AddComponent(new GameLight3D
                {
                    Type = Light3DType.Point,
                    Color = color,
                    Intensity = intensity,
                    Range = 40f,
                    SourceRadius = 0f,
                    CastShadows = false,
                    EnableVolumetric = false
                });
                graph.AddRoot(node);
                return node;
            }
            return new[]
            {
                Make("EntityCapture.Key", new Vector3(1.0f, 0.93f, 0.82f), 12f),    // warm, front-right, high
                Make("EntityCapture.Fill", new Vector3(0.55f, 0.72f, 1.0f), 4f),    // cool, front-left, low
                Make("EntityCapture.Rim", new Vector3(0.75f, 0.88f, 1.0f), 14f)     // from behind: edge light
            };
        }

        // ------------------------------------------------------------------ scene building

        /// <summary>Gather every enabled mesh under <paramref name="node"/>, with its transform relative to the entity.</summary>
        private static HashSet<string> ParseNames(string? names)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(names))
                return set;
            foreach (string n in names.Split(','))
                if (n.Trim().Length > 0)
                    set.Add(n.Trim());
            return set;
        }

        private static void Collect(GraphNode node, Matrix4 entityInverse, List<Part> into, HashSet<string> exclude,
            HashSet<string> noFrame, bool inNoFrame)
        {
            if (!GraphNode.IsEffectivelyVisible(node))
                return;
            if (exclude.Count > 0 && node.Name != null && exclude.Contains(node.Name))
                return;                         // an excluded node and everything under it
            // A node (and everything under it) can be drawn without counting toward the camera framing.
            if (noFrame.Count > 0 && node.Name != null && noFrame.Contains(node.Name))
                inNoFrame = true;
            foreach (NodeComponent c in node.Components)
            {
                if (!c.IsEnabled)
                    continue;
                Mesh? m = c is StaticMeshComponent sm ? sm.Mesh : c is SkeletalMeshComponent sk ? sk.Mesh : null;
                if (m != null && m.Vertices != null && m.Indices != null)
                    into.Add(new Part { Component = c, Mesh = m, Relative = node.WorldMatrix * entityInverse, NoFrame = inNoFrame });
            }
            foreach (GraphNode child in node.GraphChildren)
                Collect(child, entityInverse, into, exclude, noFrame, inNoFrame);
        }

        /// <summary>A copy of one part under the capture target, placed by its entity-relative transform.</summary>
        private static GraphNode CopyPart(Part p)
        {
            var node = new GraphNode { Name = "EntityCapturePart" };
            node.LocalScale = p.Relative.ExtractScale();
            node.LocalRotation = Matrix4.CreateFromQuaternion(p.Relative.ExtractRotation());
            node.LocalPosition = p.Relative.ExtractTranslation();

            if (p.Component is StaticMeshComponent sm)
            {
                node.AddComponent(new StaticMeshComponent
                {
                    Mesh = sm.Mesh,
                    Material = sm.Material,
                    RaytracedMaterial = sm.RaytracedMaterial,
                    ModelPath = sm.ModelPath,
                    MeshIndex = sm.MeshIndex,
                    IsEnabled = true
                });
            }
            else if (p.Component is SkeletalMeshComponent sk)
            {
                node.AddComponent(new SkeletalMeshComponent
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
            return node;
        }

        /// <summary>Bounding sphere of every vertex after the turn (centre and radius, in capture space).</summary>
        private static bool Bounds(List<Part> parts, Matrix4 turn, out Vector3 centre, out float radius)
        {
            Vector3 min = new Vector3(float.MaxValue), max = new Vector3(float.MinValue);
            bool any = false;
            // Parts marked NoFrame are left out of the bounds (unless nothing else is left to frame).
            bool framed = false;
            foreach (Part fp in parts) if (!fp.NoFrame) { framed = true; break; }
            foreach (Part p in parts)
            {
                if (framed && p.NoFrame)
                    continue;
                Matrix4 m = p.Relative * turn;
                Vertex[] verts = p.Mesh.Vertices;
                for (int i = 0; i < verts.Length; i++)
                {
                    Vector3 v = Vector3.TransformPosition(verts[i].Position, m);
                    min = Vector3.ComponentMin(min, v);
                    max = Vector3.ComponentMax(max, v);
                    any = true;
                }
            }
            if (!any)
            {
                centre = Vector3.Zero;
                radius = 0f;
                return false;
            }
            centre = (min + max) * 0.5f;
            radius = (max - min).Length * 0.5f;
            return true;
        }

        private static void LayoutLight(Vector3 centre, float distance)
        {
            if (_lights.Length < 3)
                return;
            Vector3 toCam = ViewDir;
            Vector3 right = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, toCam));
            Vector3 up = Vector3.UnitY;
            float d = Math.Max(distance, 1f);
            Vector3[] offsets =
            {
                toCam * 0.6f + right * 0.8f + up * 0.7f,      // key
                toCam * 0.7f - right * 0.9f + up * 0.2f,      // fill
                -toCam * 0.9f - right * 0.3f + up * 0.8f      // rim
            };
            for (int i = 0; i < 3; i++)
            {
                _lights[i].LocalPosition = centre + offsets[i] * d;
                var lc = _lights[i].GetComponent<GameLight3D>();
                if (lc != null)
                    lc.Range = d * 4f;
            }
        }

        private static void ApplyCamera(Vector3 position, Vector3 lookAt)
        {
            if (_cameraNode == null || _camera == null)
                return;
            _cameraNode.LocalPosition = position;
            Matrix4 view = Matrix4.LookAt(position, lookAt, Vector3.UnitY);
            _cameraNode.LocalRotation = Matrix4.Invert(view).ClearTranslation();
            _camera.FieldOfView = Fov;
            _camera.NearPlane = NearPlane;
            _camera.FarPlane = FarPlane;
            _camera.AspectRatio = 1f;
            _cameraNode.UpdateWorldTransform(Matrix4.Identity);
        }

        private static void ClearTarget()
        {
            if (_target == null || _graph == null)
                return;
            try { _graph.RemoveRoot(_target); } catch { /* ignore */ }
            _target = null;
            _graph.StructureDirty = true;
        }

        // ------------------------------------------------------------------ GPU pass + readback

        /// <summary>Render the rig's graph and read the frame back as an RGBA texture.</summary>
        private static Tex2D? Render(int px, List<Part> parts, Matrix4 turn, Matrix4 viewProj)
        {
            if (_rt == null || _renderer == null || _graph == null || _camera == null)
                return null;

            var prevRenderer = GameRenderer.Current;
            var prevRt = VulkanRTManager.Current;
            // CineExportInProgress forces GameRenderer to run the GPU path on this thread (no Task.Run preview worker).
            bool prevCine = GameManager.CineExportInProgress;
            try
            {
                GameManager.CineExportInProgress = true;
                VulkanRTManager.Current = _rt;
                GameRenderer.Current = _renderer;

                _renderer.Bake(_graph, _rt);
                if (_renderer.World != null)
                    _rt.WaitForTexturesECS(_renderer.World);
                _rt.ProcessPendingTextureImports();
                _rt.ProcessPendingMeshInvalidations();

                if (!_renderer.RenderIsolated(_rt, _camera, _graph))
                {
                    LastError = "RenderIsolated declined (task still in flight)";
                    return null;
                }

                // Sync path: no worker. Keep Current on the capture RT so any Wait ProcessPending hits us, not the scene.
                _renderer.Wait(TimeSpan.FromSeconds(2));

                _rt.CopySdrToUiStable();
                Tex2D? sdr = _rt.UiStableSdrTex ?? _rt.SdrOutputTex ?? _rt.RasterColorOutputTex ?? _rt.ColorOutputTex;
                if (sdr == null)
                    return null;

                if (!CineExportFrameCapture.TryCaptureComposite(sdr, px, px, out byte[] bgra, out int w, out int h)
                    || bgra.Length == 0 || w <= 0 || h <= 0)
                    return null;

                byte[] rgba = BgraToRgba(bgra);
                ApplyMatte(rgba, w, h, parts, turn, viewProj);
                return new Tex2D(w, h, rgba);
            }
            finally
            {
                GameManager.CineExportInProgress = prevCine;
                GameRenderer.Current = prevRenderer;
                VulkanRTManager.Current = prevRt;
            }
        }

        // ------------------------------------------------------------------ matte (transparent background)

        /// <summary>
        /// The renderer's frame has no alpha channel (its background is opaque black), so the alpha is cut from the
        /// geometry instead: the same meshes are projected through the same camera into a coverage mask, and every
        /// pixel the meshes do not cover becomes fully transparent (RGB 0, alpha 0). The edge is softened with a 3x3
        /// average so it is not jagged. The projection's vertical direction is checked against the rendered pixels
        /// (the mask is kept either way up, whichever agrees with where the frame is actually lit).
        /// </summary>
        private static void ApplyMatte(byte[] rgba, int w, int h, List<Part> parts, Matrix4 turn, Matrix4 viewProj)
        {
            bool[] up = Coverage(parts, turn, viewProj, w, h, flipY: false);
            bool[] down = Coverage(parts, turn, viewProj, w, h, flipY: true);
            bool[] mask = Agreement(up, rgba, w, h) >= Agreement(down, rgba, w, h) ? up : down;

            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int sum = 0, n = 0;
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int xx = x + dx, yy = y + dy;
                            if (xx < 0 || yy < 0 || xx >= w || yy >= h)
                                continue;
                            n++;
                            if (mask[yy * w + xx])
                                sum++;
                        }
                    int i = (y * w + x) * 4;
                    int alpha = n == 0 ? 0 : (int)MathF.Round(255f * sum / n);
                    if (alpha == 0)
                    {
                        rgba[i] = rgba[i + 1] = rgba[i + 2] = 0;
                        rgba[i + 3] = 0;
                    }
                    else
                    {
                        rgba[i + 3] = (byte)alpha;
                    }
                }
            }
        }

        // How well a mask matches the frame: lit pixels inside it minus lit pixels outside it.
        private static int Agreement(bool[] mask, byte[] rgba, int w, int h)
        {
            int score = 0;
            for (int p = 0; p < w * h; p++)
            {
                int i = p * 4;
                bool lit = rgba[i] + rgba[i + 1] + rgba[i + 2] > 36;
                if (!lit)
                    continue;
                score += mask[p] ? 1 : -1;
            }
            return score;
        }

        /// <summary>Rasterise every triangle of every part, projected to the w x h image, into a coverage mask.</summary>
        private static bool[] Coverage(List<Part> parts, Matrix4 turn, Matrix4 viewProj, int w, int h, bool flipY)
        {
            var mask = new bool[w * h];
            foreach (Part part in parts)
            {
                Matrix4 m = part.Relative * turn * viewProj;
                Vertex[] verts = part.Mesh.Vertices;
                uint[]? idx = part.Mesh.Indices;
                if (idx == null)
                    continue;

                var sx = new float[verts.Length];
                var sy = new float[verts.Length];
                var ok = new bool[verts.Length];
                for (int i = 0; i < verts.Length; i++)
                {
                    Vector4 c = Vector4.TransformRow(new Vector4(verts[i].Position, 1f), m);
                    if (c.W <= 1e-6f)
                        continue;
                    float nx = c.X / c.W, ny = c.Y / c.W;
                    sx[i] = (nx * 0.5f + 0.5f) * w;
                    float v = flipY ? (ny * 0.5f + 0.5f) : (0.5f - ny * 0.5f);
                    sy[i] = v * h;
                    ok[i] = true;
                }

                for (int k = 0; k + 2 < idx.Length; k += 3)
                {
                    uint ia = idx[k], ib = idx[k + 1], ic = idx[k + 2];
                    if (ia >= verts.Length || ib >= verts.Length || ic >= verts.Length)
                        continue;
                    if (!ok[ia] || !ok[ib] || !ok[ic])
                        continue;
                    FillTri(mask, w, h, sx[ia], sy[ia], sx[ib], sy[ib], sx[ic], sy[ic]);
                }
            }
            return mask;
        }

        // Mark every pixel centre inside the triangle; the corners and centre are always marked so slivers are not lost.
        private static void FillTri(bool[] mask, int w, int h, float ax, float ay, float bx, float by, float cx, float cy)
        {
            void Mark(float x, float y)
            {
                int xi = (int)MathF.Floor(x), yi = (int)MathF.Floor(y);
                if (xi >= 0 && yi >= 0 && xi < w && yi < h)
                    mask[yi * w + xi] = true;
            }
            Mark(ax, ay); Mark(bx, by); Mark(cx, cy); Mark((ax + bx + cx) / 3f, (ay + by + cy) / 3f);

            float area = (bx - ax) * (cy - ay) - (by - ay) * (cx - ax);
            if (MathF.Abs(area) < 1e-9f)
                return;
            float sign = area > 0f ? 1f : -1f;
            int x0 = Math.Max(0, (int)MathF.Floor(MathF.Min(ax, MathF.Min(bx, cx))));
            int x1 = Math.Min(w - 1, (int)MathF.Ceiling(MathF.Max(ax, MathF.Max(bx, cx))));
            int y0 = Math.Max(0, (int)MathF.Floor(MathF.Min(ay, MathF.Min(by, cy))));
            int y1 = Math.Min(h - 1, (int)MathF.Ceiling(MathF.Max(ay, MathF.Max(by, cy))));
            for (int y = y0; y <= y1; y++)
            {
                float py = y + 0.5f;
                for (int x = x0; x <= x1; x++)
                {
                    float px = x + 0.5f;
                    float w0 = ((bx - ax) * (py - ay) - (by - ay) * (px - ax)) * sign;
                    float w1 = ((cx - bx) * (py - by) - (cy - by) * (px - bx)) * sign;
                    float w2 = ((ax - cx) * (py - cy) - (ay - cy) * (px - cx)) * sign;
                    if (w0 >= 0f && w1 >= 0f && w2 >= 0f)
                        mask[y * w + x] = true;
                }
            }
        }

        private static byte[] BgraToRgba(byte[] bgra)
        {
            var rgba = new byte[bgra.Length];
            for (int i = 0; i + 3 < bgra.Length; i += 4)
            {
                rgba[i + 0] = bgra[i + 2];
                rgba[i + 1] = bgra[i + 1];
                rgba[i + 2] = bgra[i + 0];
                rgba[i + 3] = bgra[i + 3];
            }
            return rgba;
        }

        // ------------------------------------------------------------------ helpers

        private static float Radians(float degrees) => degrees * MathF.PI / 180f;

        private static bool TryInvert(Matrix4 m, out Matrix4 inverse)
        {
            inverse = Matrix4.Identity;
            if (MathF.Abs(m.Determinant) < 1e-12f)
                return false;
            inverse = Matrix4.Invert(m);
            return true;
        }
    }
}

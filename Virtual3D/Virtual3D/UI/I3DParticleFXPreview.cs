using System;
using System.Collections.Generic;
using System.IO;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.Draw.Particles;
using Virtual3D.Input;
using Virtual3D.UI;
using Virtual3D.World;
using VirtualEditor.Gizmos;
using Font = Virtual3D.Draw.Font;
using VirtualEditor.Localization;

namespace VirtualEditor.UI
{
    /// <summary>Dockable 3D preview for the S3D Particle FX editor — floor plane with orbit camera.</summary>
    public class I3DParticleFXPreview : IWindow
    {
        private const float FxIconDisplaySize = 48f;

        private readonly I3DPreview _preview;
        private bool _isDropTarget;
        private bool _dropReleaseHandled;

        public I3DPreview Preview => _preview;
        public Func<ParticleTemplate, Vector3, bool>? OnDropTemplateAt;

        /// <summary>
        /// World positions of placed FX instances (one icon each — single-emitter or composite).
        /// </summary>
        public Func<IEnumerable<Vector3>>? GetEffectWorldPositions;

        public I3DParticleFXPreview()
        {
            Title = Loc.T("Preview");
            ShowTitleBar = true;
            IsDraggable = false;
            IsResizable = false;
            GlassTitleBar = false;
            GlassContent = false;
            BackgroundColor = new Vector4(0.08f, 0.08f, 0.10f, 1.0f);
            EnableScrollbar = false;

            _preview = new I3DPreview();
            _preview.EnableParticles = true;
            _preview.LockDisplayRate = true;
            _preview.ClearTargetForFloorStage();

            // FX spawn at world origin; put the floor under that so particles sit just above the plane.
            ConfigurePreviewFloor();

            _preview.CameraTarget = Vector3.Zero;
            _preview.FOV = 50f;
            _preview.Near = 0.1f;
            _preview.Far = 200f;
            // The floor is a single-sided plane at y = -1; orbiting below it shows an empty scene.
            _preview.MinOrbitPitch = 3f;

            AddChild(_preview);
        }

        /// <summary>
        /// Dark tiled floor using <c>editor/previewtex.png</c> next to the exe (same folder as icons).
        /// </summary>
        private void ConfigurePreviewFloor()
        {
            var floor = _preview.FloorNode;
            if (floor == null) return;

            floor.LocalPosition = new Vector3(0f, -1f, 0f);
            floor.LocalScale = Vector3.One;

            var smc = floor.GetComponent<StaticMeshComponent>();
            if (smc == null) return;

            // Thin cube UVs are 0–1 per face; rebuild as a plane with tiled UVs so the albedo repeats.
            const float size = 10f;
            const float tiles = 10f;
            float h = size * 0.5f;
            var verts = new Vertex[]
            {
                new Vertex(new Vector3(-h, 0f,  h), Vector3.UnitY, new Vector2(0f, 0f), Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3( h, 0f,  h), Vector3.UnitY, new Vector2(tiles, 0f), Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3( h, 0f, -h), Vector3.UnitY, new Vector2(tiles, tiles), Vector3.UnitX, Vector4.One),
                new Vertex(new Vector3(-h, 0f, -h), Vector3.UnitY, new Vector2(0f, tiles), Vector3.UnitX, Vector4.One),
            };
            uint[] indices = { 0, 1, 2, 0, 2, 3 };
            smc.Mesh = new Mesh(verts, indices);

            var pbr = smc.Material as MaterialPBR ?? new MaterialPBR();
            smc.Material = pbr;
            pbr.Metallic = 0f;
            pbr.Roughness = 0.92f;

            const string rel = "editor/previewtex.png";
            string abs = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "editor", "previewtex.png");
            if (File.Exists(abs) || File.Exists(ResourceManager.GetPath(rel)))
            {
                pbr.AlbedoMap = ResourceManager.LoadTexture(rel);
                pbr.AlbedoColor = new Vector4(0.85f, 0.85f, 0.85f, 1f);
            }
            else
            {
                pbr.AlbedoMap = null;
                pbr.AlbedoColor = new Vector4(0.14f, 0.14f, 0.16f, 1f);
            }

            // Mesh swap must force ECS + GPU mesh rebuild; otherwise the preview can bake the
            // original cube bounds/mesh and cull or draw nothing until a lucky orbit frame.
            _preview.Graph.StructureDirty = true;
            _preview.Graph.IsDirty = true;
            _preview.InvalidateRenderCache();
        }

        public override void OnDragEnter(object data)
        {
            base.OnDragEnter(data);
            if (data is DragContent drag && drag.Extension == ".p3dtemplate")
                _isDropTarget = true;
        }

        public override void OnDragLeave(object data)
        {
            base.OnDragLeave(data);
            _isDropTarget = false;
        }

        public override void OnDrop(object data)
        {
            base.OnDrop(data);
            _isDropTarget = false;

            if (data is not DragContent drag || drag.Extension != ".p3dtemplate")
                return;

            string templateId = drag.FilePath ?? "";
            if (string.IsNullOrWhiteSpace(templateId))
                return;

            var lib = ParticleTemplateLibrary.LoadOrCreateDefault(saveIfMissing: true);
            var t = lib.FindById(templateId);
            if (t == null)
                return;

            // Do NOT gate drop-spawn on floor raycasts.
            // The FX editor intentionally spawns dropped templates at a fixed preview point
            // (handled by the state) and we want the behavior to be identical whether the
            // cursor is over the floor mesh or empty background. If the raycast fails for
            // any reason (e.g. edge cases in mouse coords), it would incorrectly appear as
            // "drop doesn't work" for some areas.
            OnDropTemplateAt?.Invoke(t, Vector3.Zero);
        }

        private bool TryGetFloorHit(out Vector3 hit)
        {
            hit = Vector3.Zero;
            if (_preview.Camera == null)
                return false;

            Vector2 viewportSize = _preview.Size;
            float mx = _preview.LocalMouseHit.X;
            float my = _preview.LocalMouseHit.Y;

            if (viewportSize.X <= 2 || viewportSize.Y <= 2)
                return false;

            float ndcX = (2f * mx) / viewportSize.X - 1f;
            float ndcY = -(2f * my) / viewportSize.Y + 1f;

            Matrix4 view = _preview.Camera.GetViewMatrix();
            Matrix4 proj = _preview.Camera.GetProjectionMatrix();
            Matrix4 invVP = Matrix4.Invert(view * proj);

            Vector4 nearW = new Vector4(ndcX, ndcY, -1f, 1f) * invVP;
            Vector4 farW = new Vector4(ndcX, ndcY, 1f, 1f) * invVP;

            Vector3 rayOrigin = nearW.Xyz / nearW.W;
            Vector3 rayEnd = farW.Xyz / farW.W;
            Vector3 rayDir = (rayEnd - rayOrigin).Normalized();

            const float floorY = -1.0f;
            if (MathF.Abs(rayDir.Y) < 1e-5f)
                return false;

            float t = (floorY - rayOrigin.Y) / rayDir.Y;
            if (t <= 0f)
                return false;

            hit = rayOrigin + rayDir * t;
            return true;
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);

            float offset = GetContentOffset();
            _preview.Size = new Vector2(Size.X - 2, Size.Y - offset - 1);
            _preview.Position = Vector2.Zero;

            // Deterministic drop handling:
            // Some child controls can consume input / hold mouse locks (orbit camera, etc),
            // which makes the base UIControl drop-release path timing dependent.
            // Intercept the drag-release here (similar to IGUIViewport) so template drops
            // always fire regardless of what's under the cursor inside the preview.
            if (GameUI.DragData is DragContent drag &&
                drag.Extension == ".p3dtemplate")
            {
                bool released = GameInput.IsButtonReleased((int)MouseButton.Left);
                if (!released)
                {
                    _dropReleaseHandled = false;
                }
                else if (!_dropReleaseHandled)
                {
                    Vector2 mouse = OwnerUI != null ? OwnerUI.LocalMousePosition : GameInput.MousePosition;
                    Vector2 abs = GetAbsolutePosition();
                    bool inside =
                        mouse.X >= abs.X && mouse.X <= abs.X + Size.X &&
                        mouse.Y >= abs.Y && mouse.Y <= abs.Y + Size.Y;

                    if (inside)
                    {
                        OnDrop(drag);
                        GameUI.EndDrag();
                        _dropReleaseHandled = true;
                    }
                }
            }
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            base.OnRender(renderer, font);
            DrawFxEmitterIcons(renderer);
            if (_isDropTarget)
                renderer.DrawRectOutline(Vector2.Zero, Size, new Vector4(0.35f, 0.72f, 1.0f, 0.9f), 2.0f);
        }

        /// <summary>
        /// Same FX icon for every placed effect: projects <see cref="ParticleEffectInstance.Position"/>
        /// into the preview (one marker whether the FX has 1 emitter or many composite layers).
        /// </summary>
        private void DrawFxEmitterIcons(Draw2D renderer)
        {
            var positions = GetEffectWorldPositions?.Invoke();
            if (positions == null || _preview.Camera == null)
                return;

            Vector2 viewportSize = _preview.Size;
            if (viewportSize.X <= 2f || viewportSize.Y <= 2f)
                return;

            // Preview lives in the window content area (below title / menus).
            Vector2 previewOrigin = new Vector2(1f, GetContentOffset()) + _preview.Position;
            Vector2 iconHalf = new Vector2(FxIconDisplaySize * 0.5f);
            Vector4 tint = Vector4.One;

            foreach (var worldPos in positions)
            {
                Vector2 screenPos = GizmoPicker.ProjectToScreen(worldPos, _preview.Camera, viewportSize);
                if (screenPos == Vector2.Zero)
                    continue;

                // Keep icon inside the blitted preview roughly (still allow slight overflow at edges).
                if (screenPos.X < -FxIconDisplaySize || screenPos.Y < -FxIconDisplaySize ||
                    screenPos.X > viewportSize.X + FxIconDisplaySize ||
                    screenPos.Y > viewportSize.Y + FxIconDisplaySize)
                    continue;

                Vector2 iconPos = previewOrigin + screenPos - iconHalf;
                renderer.DrawRect(
                    iconPos,
                    new Vector2(FxIconDisplaySize, FxIconDisplaySize),
                    tint,
                    ProceduralIcons.PFX32,
                    Vector2.Zero,
                    Vector2.One);
            }
        }
    }
}

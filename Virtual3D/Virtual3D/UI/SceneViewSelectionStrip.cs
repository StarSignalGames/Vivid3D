using System;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.Input;
using Virtual3D.UI;
using Virtual3D.World;
using VirtualEditor.Localization;
using Font = Virtual3D.Draw.Font;
using Keys = OpenTK.Windowing.GraphicsLibraryFramework.Keys;

namespace VirtualEditor.UI
{
    /// <summary>
    /// Screen-space action strip above the selected node.
    /// Hidden by default; revealed when the cursor is near the selection / strip
    /// (not Shift — that is reserved for multi-select). Hold ` to force-show.
    /// Suppressed while looking, panning, orbiting, or dragging a gizmo.
    /// </summary>
    public sealed class SceneViewSelectionStrip
    {
        private enum ActionKind
        {
            Focus,
            Isolate,
            Visible,
            Static,
            Shadows,
            Duplicate,
            Delete
        }

        private static readonly ActionKind[] Actions =
        {
            ActionKind.Focus,
            ActionKind.Isolate,
            ActionKind.Visible,
            ActionKind.Static,
            ActionKind.Shadows,
            ActionKind.Duplicate,
            ActionKind.Delete
        };

        private const float ButtonSize = 30f;
        private const float ButtonGap = 4f;
        private const float Pad = 5f;
        private const float RevealRadius = 72f;
        private const float KeepRadius = 110f;
        private const float AnchorLiftPx = 56f;
        private const float TipScale = 0.82f;
        private const float TipGapBelowStrip = 12f;

        private bool _revealed;
        private bool _layoutValid;
        private bool _isolateArmed;
        private Vector2 _stripPos;
        private Vector2 _stripSize;
        private int _hoverIndex = -1;
        private GraphNode? _target;

        public bool IsInteractable => _revealed && _layoutValid && _hoverIndex >= 0;

        public void Reset()
        {
            _revealed = false;
            _layoutValid = false;
            _hoverIndex = -1;
            _target = null;
        }

        /// <summary>True if the click was consumed by a strip button.</summary>
        public bool TryClick(SceneView sceneView)
        {
            if (!_revealed || !_layoutValid || _hoverIndex < 0 || _target == null)
                return false;
            if (_hoverIndex >= Actions.Length)
                return false;

            Invoke(Actions[_hoverIndex], _target, sceneView);
            return true;
        }

        public void Draw(
            Draw2D renderer,
            Font? font,
            SceneView _,
            CameraComponent camera,
            Vector2 viewportSize,
            float titleHeight,
            Vector2 viewportMouse,
            bool suppress)
        {
            _layoutValid = false;
            _hoverIndex = -1;
            _target = null;

            if (suppress
                || ProjectInfo.CurrentRunMode == RunMode.Playing
                || EditorGlobals.CurrentEditorMode is EditorMode.Terrain or EditorMode.MeshEdit
                    or EditorMode.DecalPainter or EditorMode.SceneDraw)
            {
                _revealed = false;
                return;
            }

            GraphNode? node = EditorGlobals.SelectedNode;
            if (node == null
                || !EditorNodeCommands.CanDeleteNode(node)
                || string.Equals(node.Name, "Editor Camera", StringComparison.Ordinal))
            {
                _revealed = false;
                return;
            }

            Vector2 anchor = ProjectToScreen(node.WorldPosition, camera, viewportSize);
            if (anchor == Vector2.Zero)
            {
                _revealed = false;
                return;
            }

            _target = node;

            int count = Actions.Length;
            float innerW = count * ButtonSize + (count - 1) * ButtonGap;
            _stripSize = new Vector2(innerW + Pad * 2f, ButtonSize + Pad * 2f);
            _stripPos = new Vector2(
                anchor.X - _stripSize.X * 0.5f,
                anchor.Y - AnchorLiftPx - _stripSize.Y);

            _stripPos.X = Math.Clamp(_stripPos.X, 4f, Math.Max(4f, viewportSize.X - _stripSize.X - 4f));
            _stripPos.Y = Math.Clamp(_stripPos.Y, 4f, Math.Max(4f, viewportSize.Y - _stripSize.Y - 4f));

            float revealR = _revealed ? KeepRadius : RevealRadius;
            bool nearAnchor = DistanceSq(viewportMouse, anchor) <= revealR * revealR;
            bool nearStrip = PointInExpandedRect(viewportMouse, _stripPos, _stripSize, 12f);
            bool forceShow = GameInput.IsKeyDown(Keys.GraveAccent);

            _revealed = nearAnchor || nearStrip || forceShow;
            if (!_revealed)
                return;

            _layoutValid = true;

            Vector2 drawOrigin = _stripPos + new Vector2(0f, titleHeight);
            const float plateR = 7f;
            // Grouped plate — quiet gray bevel matching S3D toolbar clusters
            renderer.DrawRoundedRect(drawOrigin + new Vector2(0f, 1.5f), _stripSize,
                new Vector4(0f, 0f, 0f, 0.35f), plateR, BlendMode.Alpha);
            renderer.DrawRoundedRectGradientVertical(drawOrigin, _stripSize,
                new Vector4(0.16f, 0.17f, 0.20f, 0.96f),
                new Vector4(0.09f, 0.10f, 0.12f, 0.96f),
                plateR, BlendMode.Alpha);
            renderer.DrawRoundedRectOutline(drawOrigin, _stripSize,
                new Vector4(0.38f, 0.42f, 0.50f, 0.9f), plateR, 1f);

            float x = _stripPos.X + Pad;
            float y = _stripPos.Y + Pad;
            for (int i = 0; i < count; i++)
            {
                var kind = Actions[i];
                Vector2 btnPos = new Vector2(x, y);
                Vector2 btnDraw = btnPos + new Vector2(0f, titleHeight);
                bool hover = PointInRect(viewportMouse, btnPos, new Vector2(ButtonSize, ButtonSize));
                if (hover)
                    _hoverIndex = i;

                bool active = IsActive(kind, node);
                Vector4 top = hover
                    ? new Vector4(0.34f, 0.48f, 0.78f, 0.98f)
                    : active
                        ? new Vector4(0.26f, 0.36f, 0.52f, 0.96f)
                        : new Vector4(0.20f, 0.21f, 0.25f, 0.96f);
                Vector4 bot = hover
                    ? new Vector4(0.22f, 0.34f, 0.60f, 0.98f)
                    : active
                        ? new Vector4(0.16f, 0.24f, 0.38f, 0.96f)
                        : new Vector4(0.12f, 0.13f, 0.16f, 0.96f);
                const float btnR = 5f;
                renderer.DrawRoundedRectGradientVertical(btnDraw, new Vector2(ButtonSize, ButtonSize), top, bot, btnR, BlendMode.Alpha);
                renderer.DrawRoundedRectOutline(btnDraw, new Vector2(ButtonSize, ButtonSize),
                    hover ? new Vector4(0.45f, 0.62f, 0.95f, 0.9f) : new Vector4(0.32f, 0.35f, 0.42f, 0.85f),
                    btnR, 0.9f);
                if (!hover && !active)
                {
                    renderer.DrawLine(btnDraw + new Vector2(btnR, 1f),
                        btnDraw + new Vector2(ButtonSize - btnR, 1f),
                        new Vector4(1f, 1f, 1f, 0.07f), 1f);
                }

                // Soft group break before Duplicate / Delete
                if (kind is ActionKind.Duplicate)
                {
                    float sx = btnDraw.X - ButtonGap * 0.5f;
                    renderer.DrawRect(new Vector2(sx - 0.5f, btnDraw.Y + 4f),
                        new Vector2(1f, ButtonSize - 8f), new Vector4(0f, 0f, 0f, 0.35f), null);
                    renderer.DrawRect(new Vector2(sx + 0.5f, btnDraw.Y + 4f),
                        new Vector2(1f, ButtonSize - 8f), new Vector4(1f, 1f, 1f, 0.06f), null);
                }

                Tex2D? icon = IconFor(kind);
                if (icon != null)
                {
                    const float inset = 3f;
                    renderer.DrawRect(
                        btnDraw + new Vector2(inset, inset),
                        new Vector2(ButtonSize - inset * 2f, ButtonSize - inset * 2f),
                        TintFor(kind, node, hover),
                        icon);
                }

                x += ButtonSize + ButtonGap;
            }

            if (font != null && _hoverIndex >= 0 && _hoverIndex < count)
            {
                string tip = LabelFor(Actions[_hoverIndex], node);
                Vector2 m = font.MeasureString(tip, TipScale);
                // Under the hovered button (not strip-centered — that made "Focus" read as the cube).
                float btnCenterX = _stripPos.X + Pad + _hoverIndex * (ButtonSize + ButtonGap) + ButtonSize * 0.5f;
                const float padX = 10f;
                const float padY = 5f;
                float lineH = font.Height * TipScale;
                Vector2 chipSize = new Vector2(m.X + padX * 2f, lineH + padY * 2f);
                float chipX = Math.Clamp(btnCenterX - chipSize.X * 0.5f, 6f, Math.Max(6f, viewportSize.X - chipSize.X - 6f));
                Vector2 chipPos = new Vector2(chipX, drawOrigin.Y + _stripSize.Y + TipGapBelowStrip);
                renderer.DrawRect(chipPos, chipSize, new Vector4(0.06f, 0.07f, 0.09f, 0.94f), null);
                renderer.DrawRectOutline(chipPos, chipSize, new Vector4(0.45f, 0.50f, 0.60f, 0.9f), 1f);
                // DrawString Y is the baseline.
                Vector2 textPos = new Vector2(
                    chipPos.X + (chipSize.X - m.X) * 0.5f,
                    chipPos.Y + (chipSize.Y - lineH) * 0.5f + font.Ascent * TipScale);
                font.DrawString(renderer, tip, textPos, TipScale, new Vector4(0.96f, 0.97f, 1f, 1f));
            }
        }

        private void Invoke(ActionKind kind, GraphNode node, SceneView sceneView)
        {
            switch (kind)
            {
                case ActionKind.Focus:
                    sceneView.FrameOnNode(node);
                    break;
                case ActionKind.Isolate:
                    if (_isolateArmed)
                    {
                        EditorNodeCommands.RestoreHiddenFromHideOthers();
                        _isolateArmed = false;
                    }
                    else
                    {
                        EditorNodeCommands.HideUnselected(node);
                        _isolateArmed = true;
                    }
                    break;
                case ActionKind.Visible:
                    EditorNodeCommands.ToggleNodeVisible(node);
                    break;
                case ActionKind.Static:
                    EditorNodeCommands.SetNodeStatic(node, !node.IsStatic);
                    break;
                case ActionKind.Shadows:
                    EditorNodeCommands.SetNodeCastShadows(node, !node.CastShadows);
                    break;
                case ActionKind.Duplicate:
                    EditorGlobals.SelectedNode = node;
                    EditorNodeCommands.DuplicateSelectedNode();
                    break;
                case ActionKind.Delete:
                    EditorNodeCommands.DeleteNode(node);
                    break;
            }
        }

        private bool IsActive(ActionKind kind, GraphNode node) => kind switch
        {
            ActionKind.Isolate => _isolateArmed,
            ActionKind.Visible => node.IsVisible,
            ActionKind.Static => node.IsStatic,
            ActionKind.Shadows => node.CastShadows,
            _ => false
        };

        private static Tex2D? IconFor(ActionKind kind) => kind switch
        {
            ActionKind.Focus => ProceduralIcons.SelFocus32,
            ActionKind.Isolate => ProceduralIcons.SelIsolate32,
            ActionKind.Visible => ProceduralIcons.SelVisible32,
            ActionKind.Static => ProceduralIcons.SelStatic32,
            ActionKind.Shadows => ProceduralIcons.SelShadows32,
            ActionKind.Duplicate => ProceduralIcons.SelDuplicate32,
            ActionKind.Delete => ProceduralIcons.SelDelete32,
            _ => null
        };

        private static Vector4 TintFor(ActionKind kind, GraphNode node, bool hover)
        {
            if (kind == ActionKind.Visible && !node.IsVisible)
                return new Vector4(0.45f, 0.45f, 0.48f, 0.65f);
            return Vector4.One;
        }

        private string LabelFor(ActionKind kind, GraphNode node) => kind switch
        {
            ActionKind.Focus => Loc.T("Focus"),
            ActionKind.Isolate => _isolateArmed ? Loc.T("Restore hidden") : Loc.T("Isolate"),
            ActionKind.Visible => node.IsVisible ? Loc.T("Hide") : Loc.T("Show"),
            ActionKind.Static => node.IsStatic ? Loc.T("Static: On") : Loc.T("Static: Off"),
            ActionKind.Shadows => node.CastShadows ? Loc.T("Shadows: On") : Loc.T("Shadows: Off"),
            ActionKind.Duplicate => Loc.T("Duplicate"),
            ActionKind.Delete => Loc.T("Delete"),
            _ => ""
        };

        private static Vector2 ProjectToScreen(Vector3 worldPos, CameraComponent camera, Vector2 viewportSize)
        {
            Matrix4 view = camera.GetViewMatrix();
            Matrix4 proj = camera.GetProjectionMatrix();
            Vector4 clip = new Vector4(worldPos, 1.0f) * view * proj;
            if (clip.W <= 0f) return Vector2.Zero;
            Vector3 ndc = clip.Xyz / clip.W;
            return new Vector2(
                (ndc.X + 1.0f) * 0.5f * viewportSize.X,
                (1.0f - ndc.Y) * 0.5f * viewportSize.Y);
        }

        private static float DistanceSq(Vector2 a, Vector2 b)
        {
            float dx = a.X - b.X;
            float dy = a.Y - b.Y;
            return dx * dx + dy * dy;
        }

        private static bool PointInRect(Vector2 p, Vector2 pos, Vector2 size)
            => p.X >= pos.X && p.Y >= pos.Y && p.X <= pos.X + size.X && p.Y <= pos.Y + size.Y;

        private static bool PointInExpandedRect(Vector2 p, Vector2 pos, Vector2 size, float expand)
            => PointInRect(p, pos - new Vector2(expand, expand), size + new Vector2(expand * 2f, expand * 2f));
    }
}

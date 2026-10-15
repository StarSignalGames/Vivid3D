using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.Input;
using Virtual3D.UI;
using Virtual3D.World;
using VirtualEditor.Gizmos;
using VirtualEditor.Localization;
using Font = Virtual3D.Draw.Font;

namespace VirtualEditor.UI
{
    /// <summary>
    /// Top-left Scene View tool strip (Unity overlay / Unreal viewport toolbar style): transform
    /// gizmo modes and step snaps. Mirrors the header toolbar; both drive the same globals.
    /// Drawn in viewport space after the 3D blit, like <see cref="SceneViewRenderDropdown"/>.
    /// </summary>
    public sealed class SceneViewToolOverlay
    {
        private const float ButtonSize = 28f;
        private const float Pad = 10f;
        private const float Inset = 3f;
        private const float DividerGap = 7f;

        private sealed class Tool
        {
            public required Func<Tex2D> Icon;
            public required string Tooltip;
            public required Func<bool> IsActive;
            public required Action OnClick;
            public bool DividerBefore;
            public Vector2 Pos;
            public float HoverT;
        }

        private readonly SceneView _view;
        private readonly List<Tool> _tools = new();
        private Vector2 _panelPos;
        private Vector2 _panelSize;
        private bool _layoutValid;
        private int _hovered = -1;
        private int _pressedIndex = -1;
        private bool _gripPress;
        private bool _dragMoved;
        private Vector2 _dragGrab;
        private Vector2 _pressMouse;
        private bool _horizontal;
        private double _lastTime;
        private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
        private const float Grip = 14f;

        public SceneViewToolOverlay(SceneView view)
        {
            _view = view ?? throw new ArgumentNullException(nameof(view));
            AddMode(() => ProceduralIcons.Omni32, "Omni Gizmo (Move, Rotate, Scale)", ObjectEditMode.Omni);
            AddMode(() => ProceduralIcons.Translate32, "Translate Gizmo", ObjectEditMode.Translate);
            AddMode(() => ProceduralIcons.Rotate32, "Rotate Gizmo", ObjectEditMode.Rotate);
            AddMode(() => ProceduralIcons.Scale32, "Scale Gizmo", ObjectEditMode.Scale);
            AddMode(() => ProceduralIcons.Align32, "Align Gizmo (snap bounds to surface)", ObjectEditMode.Align);
            _tools.Add(new Tool
            {
                Icon = () => ProceduralIcons.TranslateStep32,
                Tooltip = "Translate step snap",
                IsActive = () => GizmoGlobals.TranslateStepMode,
                OnClick = () => GizmoGlobals.TranslateStepMode = !GizmoGlobals.TranslateStepMode,
                DividerBefore = true
            });
            _tools.Add(new Tool
            {
                Icon = () => ProceduralIcons.RotateStep32,
                Tooltip = "Rotate step snap",
                IsActive = () => GizmoGlobals.RotateStepMode,
                OnClick = () => GizmoGlobals.RotateStepMode = !GizmoGlobals.RotateStepMode
            });
        }

        private void AddMode(Func<Tex2D> icon, string tooltip, ObjectEditMode mode)
        {
            _tools.Add(new Tool
            {
                Icon = icon,
                Tooltip = tooltip,
                IsActive = () => EditorGlobals.EditMode == mode,
                OnClick = () => EditorGlobals.EditMode = mode
            });
        }

        private bool ShouldShow =>
            ProjectInfo.CurrentRunMode != RunMode.Playing
            && ProjectInfo.Mode == EngineMode.Editor
            && EditorGlobals.CurrentEditorMode == EditorMode.Scene;

        private bool Collapsed => EditorGlobals.SceneToolCollapsed;
        private int Edge => Math.Clamp(EditorGlobals.SceneToolEdge, 0, 3);

        private void Layout(float titleHeight)
        {
            _layoutValid = false;
            if (!ShouldShow)
                return;

            _horizontal = Edge >= 2;
            bool collapsed = Collapsed;
            if (collapsed)
            {
                _panelSize = new Vector2(ButtonSize + Inset * 2f, ButtonSize + Inset * 2f);
            }
            else if (_horizontal)
            {
                float x = Inset + Grip;
                for (int i = 0; i < _tools.Count; i++)
                {
                    if (_tools[i].DividerBefore)
                        x += DividerGap;
                    _tools[i].Pos = new Vector2(x, Inset);
                    x += ButtonSize + (i < _tools.Count - 1 ? 2f : 0f);
                }
                _panelSize = new Vector2(x + Inset, ButtonSize + Inset * 2f);
            }
            else
            {
                float y = Inset + Grip;
                for (int i = 0; i < _tools.Count; i++)
                {
                    if (_tools[i].DividerBefore)
                        y += DividerGap;
                    _tools[i].Pos = new Vector2(Inset, y);
                    y += ButtonSize + (i < _tools.Count - 1 ? 2f : 0f);
                }
                _panelSize = new Vector2(ButtonSize + Inset * 2f, y + Inset);
            }

            if (_gripPress)
            {
                Vector2 mouse = _view.LocalMouseHit;
                if (Vector2.Distance(mouse, _pressMouse) > 5f)
                    _dragMoved = true;
                _panelPos = mouse - _dragGrab;
            }
            else
            {
                float maxX = Math.Max(Pad, _view.Size.X - _panelSize.X - Pad);
                float maxY = Math.Max(titleHeight + Pad, _view.Size.Y - _panelSize.Y - Pad);
                _panelPos = Edge switch
                {
                    1 => new Vector2(maxX, titleHeight + Pad),
                    2 => new Vector2(Pad, titleHeight + Pad),
                    3 => new Vector2(Pad, maxY),
                    _ => new Vector2(Pad, titleHeight + Pad)
                };
            }

            _panelPos.X = Math.Clamp(_panelPos.X, 2f, Math.Max(2f, _view.Size.X - _panelSize.X - 2f));
            _panelPos.Y = Math.Clamp(_panelPos.Y, titleHeight, Math.Max(titleHeight, _view.Size.Y - _panelSize.Y - 2f));
            _layoutValid = _panelPos.Y + _panelSize.Y <= _view.Size.Y + 1f;
        }

        private void SnapEdge()
        {
            Vector2 c = _panelPos + _panelSize * 0.5f;
            float dl = c.X;
            float dr = _view.Size.X - c.X;
            float dt = c.Y;
            float db = _view.Size.Y - c.Y;
            float best = dl;
            int edge = 0;
            if (dr < best) { best = dr; edge = 1; }
            if (dt < best) { best = dt; edge = 2; }
            if (db < best) edge = 3;
            EditorGlobals.SceneToolEdge = edge;
            EditorGlobals.SaveEditorConfig();
        }

        private float GetTitleHeight() =>
            _view.ShowTitleBar && !_view.IsTabbed && !_view.IsDockedGuest ? _view.TitleBarHeight : 0f;

        private int HitIndex(Vector2 local)
        {
            if (!_layoutValid)
                return -1;
            for (int i = 0; i < _tools.Count; i++)
            {
                Vector2 p = _panelPos + _tools[i].Pos;
                if (local.X >= p.X && local.X <= p.X + ButtonSize && local.Y >= p.Y && local.Y <= p.Y + ButtonSize)
                    return i;
            }
            return -1;
        }

        public bool HitTest(Vector2 local)
        {
            if (!_layoutValid)
                return false;
            return local.X >= _panelPos.X && local.X <= _panelPos.X + _panelSize.X
                && local.Y >= _panelPos.Y && local.Y <= _panelPos.Y + _panelSize.Y;
        }

        public void Draw(Draw2D renderer, Font? font, float titleHeight)
        {
            Layout(titleHeight);
            if (!_layoutValid)
                return;

            double now = _clock.Elapsed.TotalSeconds;
            float dt = _lastTime > 0 ? (float)Math.Clamp(now - _lastTime, 0.0, 0.1) : 0f;
            _lastTime = now;

            _hovered = HitIndex(_view.LocalMouseHit);
            if (_pressedIndex >= 0 && !GameInput.IsButtonDown((int)MouseButton.Left))
                _pressedIndex = -1;

            var theme = GameUI.GetActiveTheme(_view.OwnerUI) ?? GameUI.CurrentTheme;
            bool light = theme.IsLight;
            Vector4 panel = theme.MenuBgColor;
            panel.W = 0.92f;

            renderer.Flush();
            renderer.DrawRoundedRect(_panelPos + new Vector2(0f, 3f), _panelSize, new Vector4(0f, 0f, 0f, light ? 0.10f : 0.30f), 9f);
            renderer.DrawRoundedRect(_panelPos, _panelSize, panel, 8f);
            renderer.DrawRoundedRectOutline(_panelPos, _panelSize, theme.MenuBorderColor, 8f, 1f);
            DrawGrip(renderer, theme.MenuSeparatorColor);

            if (Collapsed && !_gripPress)
            {
                float ip = 6f;
                renderer.DrawRect(_panelPos + new Vector2(ip), new Vector2(ButtonSize + Inset * 2f - ip * 2f), Vector4.One, _tools[0].Icon(), BlendMode.Alpha);
                return;
            }

            Vector4 accent = theme.ButtonSelectedBorderColor;
            Vector4 hoverFill = theme.MenuHoverBgColor;
            for (int i = 0; i < _tools.Count; i++)
            {
                Tool t = _tools[i];
                t.HoverT = UIAnim.Approach(t.HoverT, i == _hovered ? 1f : 0f, dt, UIAnim.Fast);
                Vector2 p = _panelPos + t.Pos;
                Vector2 s = new(ButtonSize, ButtonSize);

                if (t.DividerBefore)
                {
                    if (_horizontal)
                        renderer.DrawRect(new Vector2(p.X - DividerGap * 0.5f, p.Y + 5f), new Vector2(1f, ButtonSize - 10f), theme.MenuSeparatorColor, null);
                    else
                    {
                        float dy = p.Y - DividerGap * 0.5f - 2f;
                        renderer.DrawRect(new Vector2(p.X + 5f, dy), new Vector2(ButtonSize - 10f, 1f), theme.MenuSeparatorColor, null);
                    }
                }

                bool active = t.IsActive();
                if (active)
                    renderer.DrawRoundedRect(p, s, new Vector4(accent.X, accent.Y, accent.Z, light ? 0.18f : 0.32f), 6f);
                if (t.HoverT > 0.002f)
                    renderer.DrawRoundedRect(p, s, new Vector4(hoverFill.X, hoverFill.Y, hoverFill.Z, hoverFill.W * t.HoverT * (active ? 0.5f : 1f)), 6f);
                if (i == _pressedIndex && i == _hovered)
                    renderer.DrawRoundedRectOutline(p, s, accent, 6f, 1f);

                float ip = 4f;
                renderer.DrawRect(p + new Vector2(ip), s - new Vector2(ip * 2f), Vector4.One, t.Icon(), BlendMode.Alpha);
            }

            if (_hovered >= 0 && font != null)
                DrawTooltip(renderer, font, theme, _tools[_hovered]);
        }

        private void DrawTooltip(Draw2D renderer, Font font, UITheme theme, Tool t)
        {
            const float scale = 0.7f;
            string tip = Loc.T(t.Tooltip);
            Vector2 m = font.MeasureString(tip, scale);
            float lineH = MathF.Max(m.Y, font.Height * scale);
            Vector2 size = new(m.X + 16f, lineH + 10f);
            Vector2 p = _panelPos + t.Pos;
            Vector2 pos = new(_panelPos.X + _panelSize.X + 6f, p.Y + (ButtonSize - size.Y) * 0.5f);
            renderer.DrawRoundedRect(pos, size, theme.TooltipBgColor, 5f);
            renderer.DrawRoundedRectOutline(pos, size, theme.TooltipBorderColor, 5f, 1f);
            font.DrawString(renderer, tip,
                new Vector2(pos.X + 8f, pos.Y + (size.Y - lineH) * 0.5f + font.Ascent * scale), scale, theme.TooltipTextColor);
        }

        private void DrawGrip(Draw2D renderer, Vector4 color)
        {
            Vector2 c = _horizontal
                ? _panelPos + new Vector2(Grip * 0.5f + 1f, _panelSize.Y * 0.5f)
                : _panelPos + new Vector2(_panelSize.X * 0.5f, Grip * 0.5f + 1f);
            for (int i = -1; i <= 1; i++)
            {
                Vector2 p = _horizontal ? c + new Vector2(0f, i * 3f) : c + new Vector2(i * 3f, 0f);
                renderer.DrawRoundedRect(p - new Vector2(1.2f), new Vector2(2.4f, 2.4f), color, 1.2f);
            }
        }

        private bool GripHit(Vector2 local)
        {
            if (!HitTest(local))
                return false;
            if (Collapsed)
                return true;
            Vector2 p = local - _panelPos;
            return _horizontal ? p.X <= Grip + 2f : p.Y <= Grip + 2f;
        }

        /// <summary>Left press inside the strip. Returns true when consumed (no viewport pick / gizmo).</summary>
        public bool TryPress()
        {
            if (!_layoutValid)
                Layout(GetTitleHeight());
            Vector2 local = _view.LocalMouseHit;
            if (!HitTest(local))
                return false;
            if (GripHit(local))
            {
                _gripPress = true;
                _dragMoved = false;
                _pressMouse = local;
                _dragGrab = local - _panelPos;
                _pressedIndex = -1;
                return true;
            }
            _pressedIndex = HitIndex(local);
            return true;
        }

        /// <summary>Left release: fire the tool if the press started on it.</summary>
        public bool TryRelease()
        {
            if (_gripPress)
            {
                _gripPress = false;
                if (_dragMoved)
                    SnapEdge();
                else
                {
                    EditorGlobals.SceneToolCollapsed = !EditorGlobals.SceneToolCollapsed;
                    EditorGlobals.SaveEditorConfig();
                }
                return true;
            }
            if (_pressedIndex < 0)
                return false;
            int pressed = _pressedIndex;
            _pressedIndex = -1;
            if (HitIndex(_view.LocalMouseHit) == pressed)
                _tools[pressed].OnClick();
            return true;
        }
    }
}

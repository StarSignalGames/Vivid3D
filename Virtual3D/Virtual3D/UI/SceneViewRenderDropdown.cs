using System;
using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.Input;
using Virtual3D.UI;
using Virtual3D.World;
using VirtualEditor.Localization;
using VirtualEditor.Navigation;
using Font = Virtual3D.Draw.Font;

namespace VirtualEditor.UI
{
    /// <summary>
    /// Top-right Scene View overlay: shading, billboard icons, and helper toggles.
    /// Drawn in viewport space after the 3D blit (same pattern as light/camera icons).
    /// </summary>
    public sealed class SceneViewRenderDropdown
    {
        private const float ButtonSize = 30f;
        private const float Pad = 10f;

        private readonly SceneView _view;
        private IVerticalMenu? _menu;
        private bool _hovered;
        private bool _pressed;
        private bool _pressArmed;
        private Vector2 _btnPos;
        private Vector2 _btnSize = new(ButtonSize, ButtonSize);
        private bool _layoutValid;

        public SceneViewRenderDropdown(SceneView view)
        {
            _view = view ?? throw new ArgumentNullException(nameof(view));
        }

        public void Dispose()
        {
            CloseMenu();
            _menu = null;
        }

        public bool IsVisible =>
            ProjectInfo.CurrentRunMode != RunMode.Playing
            && ProjectInfo.Mode == EngineMode.Editor
            && _layoutValid;

        /// <summary>Layout button in Scene View local space (origin = window top-left).</summary>
        public void Layout(float titleHeight)
        {
            _layoutValid = false;
            if (ProjectInfo.CurrentRunMode == RunMode.Playing
                || ProjectInfo.Mode != EngineMode.Editor)
            {
                CloseMenu();
                return;
            }

            float x = MathF.Max(Pad, _view.Size.X - Pad - ButtonSize);
            float y = titleHeight + Pad;
            _btnPos = new Vector2(x, y);
            _btnSize = new Vector2(ButtonSize, ButtonSize);
            _layoutValid = true;
        }

        public void Draw(Draw2D renderer, Font? font, float titleHeight)
        {
            Layout(titleHeight);
            if (!_layoutValid)
                return;

            // Backup if OnMouseUp was skipped (focus/lock quirks): open after LMB release.
            if (_pressArmed && !GameInput.IsButtonDown((int)MouseButton.Left))
                TryRelease();

            UpdateHover();

            var theme = GameUI.GetActiveTheme(_view.OwnerUI) ?? GameUI.CurrentTheme;
            float radius = MathF.Max(4f, theme.ButtonCornerRadius);
            bool open = _menu != null && _menu.IsVisible;

            Vector4 top = theme.IconButtonBgTopColor;
            Vector4 bottom = theme.IconButtonBgBottomColor;
            Vector4 border = theme.IconButtonBorderColor;
            if (_hovered || open || _pressArmed)
            {
                top = theme.IconButtonHoverBgTopColor;
                bottom = theme.IconButtonHoverBgBottomColor;
                border = theme.IconButtonHoverBorderColor;
            }
            if ((_pressed || _pressArmed) && _hovered)
            {
                top *= new Vector4(0.85f, 0.85f, 0.85f, 1f);
                bottom *= new Vector4(0.85f, 0.85f, 0.85f, 1f);
            }

            renderer.Flush();
            renderer.DrawRoundedRect(_btnPos + new Vector2(0f, 1f), _btnSize, new Vector4(0f, 0f, 0f, 0.4f), radius);
            renderer.DrawRoundedRectGradientVertical(_btnPos, _btnSize, top, bottom, radius);
            renderer.DrawRoundedRectOutline(_btnPos, _btnSize, border, radius, 1f);

            var icon = ProceduralIcons.Eye;
            float iconPad = 6f;
            var iconPos = _btnPos + new Vector2(iconPad);
            var iconSize = _btnSize - new Vector2(iconPad * 2f);
            Vector4 iconTint = theme.IconButtonIconColor;
            if (iconTint.W < 0.01f)
                iconTint = Vector4.One;
            renderer.DrawRect(iconPos, iconSize, iconTint, icon, BlendMode.Alpha);

            if (_hovered && font != null && !open)
            {
                const float tipScale = 0.7f;
                const float padX = 8f;
                const float padY = 5f;
                string tip = Loc.T("Render");
                Vector2 m = font.MeasureString(tip, tipScale);
                float lineH = MathF.Max(m.Y, font.Height * tipScale);
                Vector2 chipSize = new(m.X + padX * 2f, lineH + padY * 2f);
                Vector2 chipPos = new(
                    _btnPos.X + (_btnSize.X - chipSize.X) * 0.5f,
                    _btnPos.Y + _btnSize.Y + 4f);
                renderer.DrawRect(chipPos, chipSize, new Vector4(0.08f, 0.08f, 0.1f, 0.85f), null);
                // DrawString Y is the baseline.
                Vector2 textPos = new(
                    chipPos.X + (chipSize.X - m.X) * 0.5f,
                    chipPos.Y + (chipSize.Y - lineH) * 0.5f + font.Ascent * tipScale);
                font.DrawString(renderer, tip, textPos, tipScale, Vector4.One);
            }
        }

        /// <summary>
        /// Arm on left press. Menu opens on <see cref="TryRelease"/> so
        /// <see cref="GameUI.ProcessActiveContextMenu"/> does not treat the same press as an outside click.
        /// </summary>
        public bool TryPress()
        {
            EnsureLayout();
            if (!_layoutValid)
                return false;
            UpdateHover();
            if (!_hovered)
                return false;

            if (_menu != null && _menu.IsVisible)
            {
                CloseMenu();
                _pressArmed = false;
                return true;
            }

            _pressArmed = true;
            return true;
        }

        /// <summary>Open the menu after left release if the press was armed on this button.</summary>
        public bool TryRelease()
        {
            if (!_pressArmed)
                return false;

            _pressArmed = false;
            EnsureLayout();
            UpdateHover();
            if (!_layoutValid || !_hovered)
                return true; // consume release; cancelled by drag-off

            if (_menu != null && _menu.IsVisible)
                return true;

            OpenMenu();
            return true;
        }

        public bool HitTest(Vector2 localMouse)
        {
            if (!_layoutValid)
                return false;
            return localMouse.X >= _btnPos.X && localMouse.X <= _btnPos.X + _btnSize.X
                && localMouse.Y >= _btnPos.Y && localMouse.Y <= _btnPos.Y + _btnSize.Y;
        }

        private void EnsureLayout()
        {
            if (!_layoutValid)
                Layout(GetTitleHeight());
        }

        private float GetTitleHeight()
        {
            if (_view.ShowTitleBar && !_view.IsTabbed && !_view.IsDockedGuest)
                return _view.TitleBarHeight;
            return 0f;
        }

        private void UpdateHover()
        {
            _hovered = false;
            _pressed = false;
            if (!_layoutValid)
                return;

            Vector2 local = _view.LocalMouseHit;
            _hovered = HitTest(local);
            _pressed = _hovered && GameInput.IsButtonDown((int)MouseButton.Left);
        }

        private void OpenMenu()
        {
            var ui = _view.OwnerUI;
            if (ui == null)
                return;

            // Close() removes + disposes children; always rebuild a fresh menu instance.
            if (_menu != null)
            {
                if (_menu.IsVisible)
                    CloseMenu();
                _menu = null;
            }

            _menu = new IVerticalMenu { OnOpening = RebuildMenu };
            RebuildMenu();

            // Overlay so it paints above docked Scene View chrome (Roots can sit under the dock).
            if (!ui.Overlays.Contains(_menu) && !ui.Roots.Contains(_menu))
                ui.AddOverlay(_menu);

            Vector2 viewAbs = _view.GetAbsolutePosition();
            Vector2 btnAbs = viewAbs + _btnPos;
            float menuWidth = MathF.Max(180f, _menu.Size.X);
            _menu.Open(new Vector2(btnAbs.X + ButtonSize - menuWidth, btnAbs.Y + ButtonSize + 2f));

            // Right-align to the eye button.
            Vector2 menuAbs = _menu.GetAbsolutePosition();
            float dx = (btnAbs.X + ButtonSize) - (menuAbs.X + _menu.Size.X);
            _menu.Position = new Vector2(_menu.Position.X + dx, _menu.Position.Y);
            _menu.Focus();
        }

        private void CloseMenu()
        {
            _pressArmed = false;
            if (_menu == null)
                return;
            if (GameUI.ActiveContextMenu == _menu)
                GameUI.ActiveContextMenu = null;
            _menu.Close();
            _menu = null;
        }

        private void RebuildMenu()
        {
            if (_menu == null)
                return;

            _menu.ClearItems();

            _menu.AddItem(new IMenuItem { Text = Loc.T("Shading"), IsEnabled = false });
            AddShadingItem(Loc.T("Wireframe"), ViewportRenderMode.Wireframe);
            AddShadingItem(Loc.T("Shaded"), ViewportRenderMode.Shaded);
            AddShadingItem(Loc.T("Textured + Lit"), ViewportRenderMode.TexturedLit);
            AddShadingItem(Loc.T("Normal check"), ViewportRenderMode.NormalCheck);

            _menu.AddSeparator();

            _menu.AddItem(new IMenuItem { Text = Loc.T("Icons"), IsEnabled = false });
            AddToggle(Loc.T("Cameras"), EditorGlobals.ShowViewportCameraIcons, v =>
            {
                EditorGlobals.ShowViewportCameraIcons = v;
                EditorGlobals.SaveEditorConfig();
                RequestViewportRefresh();
            });
            AddToggle(Loc.T("Lights"), EditorGlobals.ShowViewportLightIcons, v =>
            {
                EditorGlobals.ShowViewportLightIcons = v;
                EditorGlobals.SaveEditorConfig();
                RequestViewportRefresh();
            });
            AddToggle(Loc.T("Sounds"), EditorGlobals.ShowViewportSoundIcons, v =>
            {
                EditorGlobals.ShowViewportSoundIcons = v;
                EditorGlobals.SaveEditorConfig();
                RequestViewportRefresh();
            });
            AddToggle(Loc.T("Empty Nodes"), EditorGlobals.ShowViewportEmptyNodeIcons, v =>
            {
                EditorGlobals.ShowViewportEmptyNodeIcons = v;
                EditorGlobals.SaveEditorConfig();
                RequestViewportRefresh();
            });
            AddToggle(Loc.T("Particle FX"), EditorGlobals.ShowViewportParticleFxIcons, v =>
            {
                EditorGlobals.ShowViewportParticleFxIcons = v;
                EditorGlobals.SaveEditorConfig();
                RequestViewportRefresh();
            });

            _menu.AddSeparator();

            _menu.AddItem(new IMenuItem { Text = Loc.T("Helpers"), IsEnabled = false });
            AddToggle(Loc.T("Floor Grid"), EditorGlobals.ShowViewportGrid, v =>
            {
                EditorGlobals.ShowViewportGrid = v;
                EditorGlobals.SaveEditorConfig();
                RequestViewportRefresh();
            });
            AddToggle(Loc.T("FPS / VRAM"), EditorGlobals.ShowViewportFpsOverlay, v =>
            {
                EditorGlobals.ShowViewportFpsOverlay = v;
                EditorGlobals.SaveEditorConfig();
                RequestViewportRefresh();
            });
            AddToggle(
                Loc.T("Nav Mesh"),
                NavigationEditor.PreviewNav && NavigationEditor.ShowNavMeshOverlay,
                v =>
                {
                    if (v)
                    {
                        NavigationEditor.SetPreviewNav(EditorGlobals.CurrentGraph, true);
                        NavigationEditor.ShowNavMeshOverlay = true;
                    }
                    else
                        NavigationEditor.ShowNavMeshOverlay = false;
                    RequestViewportRefresh();
                });
            AddToggle(Loc.T("Nav Path"), NavigationEditor.ShowNavPath, v =>
            {
                NavigationEditor.ShowNavPath = v;
                RequestViewportRefresh();
            });
            AddToggle(Loc.T("Influence Volumes"), NavigationEditor.ShowInfluences, v =>
            {
                NavigationEditor.ShowInfluences = v;
                RequestViewportRefresh();
            });

            _menu.AddSeparator();
            _menu.AddItem(new IMenuItem
            {
                Text = Loc.T("Render Settings…"),
                Icon = ProceduralIcons.Settings,
                OnClick = () =>
                {
                    CloseMenu();
                    if (GameManager.StateHost?.GetCurrentState() is VirtualEditor.States.S3DEditor editor)
                        editor.OpenRenderSettingsPublic();
                }
            });
        }

        private void AddShadingItem(string label, ViewportRenderMode mode)
        {
            _menu!.AddItem(new IMenuItem
            {
                Text = label,
                IsCheckable = true,
                IsChecked = EditorGlobals.ViewportRenderMode == mode,
                OnToggle = _ =>
                {
                    EditorGlobals.SetViewportRenderMode(mode);
                    RequestViewportRefresh();
                    RebuildMenu();
                }
            });
        }

        private void AddToggle(string label, bool isChecked, Action<bool> onToggle)
        {
            _menu!.AddItem(new IMenuItem
            {
                Text = label,
                IsCheckable = true,
                IsChecked = isChecked,
                OnToggle = v =>
                {
                    onToggle(v);
                    RebuildMenu();
                }
            });
        }

        private static void RequestViewportRefresh()
        {
            GlobalWindows.SceneView?.RequestViewportRefresh();
        }
    }
}

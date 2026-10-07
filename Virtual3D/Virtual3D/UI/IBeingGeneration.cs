using System;
using System.Collections.Generic;
using System.IO;
using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.Input;
using Virtual3D.UI;
using VirtualEditor.Localization;
using Font = Virtual3D.Draw.Font;
using Keys = OpenTK.Windowing.GraphicsLibraryFramework.Keys;

namespace VirtualEditor.UI
{
    /// <summary>One being template discovered under the Being app's Beings/ folder.</summary>
    public readonly struct BeingTypeInfo
    {
        public string Name { get; }
        public string FolderPath { get; }

        public BeingTypeInfo(string name, string folderPath)
        {
            Name = name;
            FolderPath = folderPath;
        }
    }

    /// <summary>One .chunk file inside a body-type folder.</summary>
    public readonly struct BeingChunkInfo
    {
        public string Name { get; }
        public string Part { get; }
        public string Side { get; }
        public string FilePath { get; }

        public BeingChunkInfo(string name, string part, string side, string filePath)
        {
            Name = name;
            Part = part;
            Side = side;
            FilePath = filePath;
        }
    }

    /// <summary>Resolves and scans Beings/ next to the editor (local to the Being app).</summary>
    public static class BeingCatalog
    {
        public const string RootFolderName = "Beings";
        public const string DefaultTypeName = "Male Human";

        public static string GetBeingsRootPath()
        {
            string root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, RootFolderName);
            EnsureSeeded(root);
            return root;
        }

        /// <summary>Immediate subfolders of Beings/ — each is a selectable being type.</summary>
        public static IReadOnlyList<BeingTypeInfo> ScanTypes()
        {
            string root = GetBeingsRootPath();
            var list = new List<BeingTypeInfo>();
            try
            {
                foreach (string dir in Directory.GetDirectories(root))
                {
                    string name = Path.GetFileName(dir);
                    if (string.IsNullOrWhiteSpace(name))
                        continue;
                    list.Add(new BeingTypeInfo(name, dir));
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[BeingCatalog] Scan failed: {ex.Message}");
            }

            list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            return list;
        }

        /// <summary>*.chunk files in a body-type folder whose part matches (Torso, Arms, …).</summary>
        public static IReadOnlyList<BeingChunkInfo> ScanChunks(string bodyFolder, string part)
        {
            var list = new List<BeingChunkInfo>();
            if (string.IsNullOrWhiteSpace(bodyFolder) || !Directory.Exists(bodyFolder))
                return list;

            try
            {
                foreach (string file in Directory.GetFiles(bodyFolder, "*.chunk"))
                {
                    try
                    {
                        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
                        var root = doc.RootElement;
                        string chunkPart = ReadString(root, "part");
                        if (!string.Equals(chunkPart, part, StringComparison.OrdinalIgnoreCase))
                            continue;
                        string name = ReadString(root, "name");
                        if (string.IsNullOrWhiteSpace(name))
                            name = Path.GetFileNameWithoutExtension(file);
                        list.Add(new BeingChunkInfo(name, chunkPart, ReadString(root, "side"), file));
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[BeingCatalog] Skip {file}: {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[BeingCatalog] Chunk scan failed: {ex.Message}");
            }

            list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            return list;
        }

        private static string ReadString(System.Text.Json.JsonElement root, string name)
        {
            if (!root.TryGetProperty(name, out var value) || value.ValueKind != System.Text.Json.JsonValueKind.String)
                return "";
            return value.GetString() ?? "";
        }

        private static void EnsureSeeded(string root)
        {
            try
            {
                Directory.CreateDirectory(root);
                Directory.CreateDirectory(Path.Combine(root, DefaultTypeName));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[BeingCatalog] Seed failed: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Being generation panel — starts with +New Being only; type choice happens in a dialog.
    /// </summary>
    public sealed class IBeingGeneration : IWindow
    {
        private readonly BeingActionButton _newBeingBtn;

        public Action<BeingTypeInfo, BeingChunkInfo>? OnCreateBeing { get; set; }

        public IBeingGeneration()
        {
            Title = Loc.T("Generation");
            ShowTitleBar = true;
            IsDraggable = false;
            IsResizable = false;
            GlassTitleBar = false;
            GlassContent = false;
            EnableScrollbar = false;

            _newBeingBtn = new BeingActionButton
            {
                Text = Loc.T("New Being"),
                Tooltip = Loc.T("Create a new procedural being"),
                Style = BeingButtonStyle.Primary,
                ShowPlus = true,
                Enabled = true
            };
            _newBeingBtn.OnClick = OpenNewBeingDialog;
            AddChild(_newBeingBtn);
        }

        private void OpenNewBeingDialog()
        {
            var ui = OwnerUI;
            if (ui == null) return;
            IBeingNewDialog.Show(ui, (body, torso) => OnCreateBeing?.Invoke(body, torso));
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);

            // Children live under ContentRoot (already below the title bar).
            float pad = 14f;
            float y = pad;
            float contentW = Math.Max(80f, Size.X - pad * 2f);
            float btnW = Math.Min(contentW, Math.Max(120f, _newBeingBtn.GetPreferredWidth()));
            _newBeingBtn.Position = new Vector2(pad, y);
            _newBeingBtn.Size = new Vector2(btnW, 28f);
        }
    }

    /// <summary>Modal dialog: pick a body type, then a torso chunk from that folder.</summary>
    public sealed class IBeingNewDialog : IWindow
    {
        private readonly Action<BeingTypeInfo, BeingChunkInfo> _onCreate;
        private readonly TextLabel _label;
        private readonly TextLabel _torsoLabel;
        private readonly TextLabel? _emptyLabel;
        private readonly TextLabel _torsoEmpty;
        private readonly BeingTypeOption[] _typeOptions;
        private readonly List<BeingTypeOption> _torsoOptions = new();
        private readonly BeingActionButton _createBtn;
        private readonly BeingActionButton _cancelBtn;
        private BeingTypeInfo? _selected;
        private BeingChunkInfo? _selectedTorso;
        private bool _closing;

        private IBeingNewDialog(Action<BeingTypeInfo, BeingChunkInfo> onCreate, IReadOnlyList<BeingTypeInfo> types)
        {
            _onCreate = onCreate;

            Title = Loc.T("New Being");
            ShowTitleBar = true;
            ShowCloseButton = true;
            IsDraggable = true;
            IsResizable = false;
            NoDockingAllowed = true;
            GlassTitleBar = false;
            GlassContent = false;
            EnableScrollbar = false;
            DisableScrollbar = true;

            _label = new TextLabel
            {
                Text = Loc.T("Being type"),
                TextScale = 0.78f,
                Size = new Vector2(280, 20),
                LabelTextStyle = LabelTextStyle.Hint,
                CanBeEdited = false
            };
            AddChild(_label);

            if (types.Count == 0)
            {
                _emptyLabel = new TextLabel
                {
                    Text = Loc.T("No being types found in Beings/"),
                    TextScale = 0.74f,
                    Size = new Vector2(280, 20),
                    LabelTextStyle = LabelTextStyle.Hint,
                    CanBeEdited = false
                };
                AddChild(_emptyLabel);
                _typeOptions = Array.Empty<BeingTypeOption>();
            }
            else
            {
                _emptyLabel = null;
                _typeOptions = new BeingTypeOption[types.Count];
                for (int i = 0; i < types.Count; i++)
                {
                    var type = types[i];
                    var option = new BeingTypeOption(type);
                    option.OnClick = () => SelectType(type);
                    _typeOptions[i] = option;
                    AddChild(option);
                }
            }

            _torsoLabel = new TextLabel
            {
                Text = Loc.T("Torso"),
                TextScale = 0.78f,
                Size = new Vector2(280, 20),
                LabelTextStyle = LabelTextStyle.Hint,
                CanBeEdited = false,
                IsVisible = false
            };
            AddChild(_torsoLabel);

            _torsoEmpty = new TextLabel
            {
                Text = Loc.T("No torso chunks in this type"),
                TextScale = 0.74f,
                Size = new Vector2(280, 20),
                LabelTextStyle = LabelTextStyle.Hint,
                CanBeEdited = false,
                IsVisible = false
            };
            AddChild(_torsoEmpty);

            _createBtn = new BeingActionButton
            {
                Text = Loc.T("Create"),
                Tooltip = Loc.T("Create and preview the selected torso"),
                Style = BeingButtonStyle.Primary,
                ShowPlus = false,
                Enabled = false
            };
            _createBtn.OnClick = Accept;
            AddChild(_createBtn);

            _cancelBtn = new BeingActionButton
            {
                Text = Loc.T("Cancel"),
                Tooltip = Loc.T("Cancel"),
                Style = BeingButtonStyle.Neutral,
                ShowPlus = false,
                Enabled = true
            };
            _cancelBtn.OnClick = CloseDialog;
            AddChild(_cancelBtn);

            OnClose = CloseDialog;
            ResizeToContent();
        }

        public static void Show(GameUI ui, Action<BeingTypeInfo, BeingChunkInfo> onCreate)
        {
            var types = BeingCatalog.ScanTypes();
            var dialog = new IBeingNewDialog(onCreate, types);
            var host = GameManager.StateHost;
            if (host != null && host.ClientSize.X > 0 && host.ClientSize.Y > 0)
            {
                dialog.Position = new Vector2(
                    MathF.Max(20f, (host.ClientSize.X - dialog.Size.X) * 0.5f),
                    MathF.Max(20f, (host.ClientSize.Y - dialog.Size.Y) * 0.5f));
            }
            else
            {
                dialog.Position = new Vector2(400, 220);
            }

            GameUI.FocusedControl = null;
            ui.AddOverlay(dialog);
        }

        private void ResizeToContent()
        {
            const float pad = 16f;
            const float labelH = 20f;
            const float optionH = 34f;
            const float gap = 6f;
            const float btnH = 28f;
            int bodyRows = Math.Max(1, _typeOptions.Length);
            float body =
                pad
                + labelH + 8f
                + bodyRows * (optionH + gap);
            if (_torsoLabel.IsVisible)
            {
                int torsoRows = Math.Max(1, _torsoOptions.Count);
                body += 8f + labelH + 8f + torsoRows * (optionH + gap);
            }
            body += 12f + btnH + pad;
            Size = new Vector2(380f, TitleBarHeight + body);
        }

        private void SelectType(BeingTypeInfo type)
        {
            _selected = type;
            _selectedTorso = null;
            foreach (var opt in _typeOptions)
                opt.IsSelected = string.Equals(opt.Type.Name, type.Name, StringComparison.Ordinal);

            foreach (var old in _torsoOptions)
                RemoveChild(old);
            _torsoOptions.Clear();

            var torsos = BeingCatalog.ScanChunks(type.FolderPath, "Torso");
            _torsoLabel.IsVisible = true;
            _torsoEmpty.IsVisible = torsos.Count == 0;
            foreach (var chunk in torsos)
            {
                var captured = chunk;
                var row = new BeingTypeOption(new BeingTypeInfo(chunk.Name, chunk.FilePath));
                row.OnClick = () => SelectTorso(captured);
                _torsoOptions.Add(row);
                AddChild(row);
            }

            _createBtn.Enabled = false;
            ResizeToContent();
        }

        private void SelectTorso(BeingChunkInfo chunk)
        {
            _selectedTorso = chunk;
            foreach (var row in _torsoOptions)
                row.IsSelected = string.Equals(row.Type.Name, chunk.Name, StringComparison.Ordinal);
            _createBtn.Enabled = true;
            // Type + torso are enough. Preview that torso only — do not fill other parts.
            Accept();
        }

        private void Accept()
        {
            if (_closing || _selected == null || _selectedTorso == null)
                return;
            var body = _selected.Value;
            var torso = _selectedTorso.Value;
            CloseDialog();
            _onCreate(body, torso);
        }

        private void CloseDialog()
        {
            if (_closing) return;
            _closing = true;
            OnClose = null;
            if (OwnerUI != null)
                OwnerUI.RemoveOverlay(this);
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);

            float pad = 16f;
            float y = pad;
            float contentW = Math.Max(80f, Size.X - pad * 2f - 2f);
            float contentH = Math.Max(80f, Size.Y - TitleBarHeight);

            _label.Position = new Vector2(pad, y);
            _label.Size = new Vector2(contentW, 20f);
            y += 28f;

            float gap = 6f;
            float optionH = 34f;
            if (_typeOptions.Length == 0 && _emptyLabel != null)
            {
                _emptyLabel.Position = new Vector2(pad, y);
                _emptyLabel.Size = new Vector2(contentW, 20f);
                y += 26f;
            }
            else
            {
                foreach (var opt in _typeOptions)
                {
                    opt.Position = new Vector2(pad, y);
                    opt.Size = new Vector2(contentW, optionH);
                    y += optionH + gap;
                }
            }

            if (_torsoLabel.IsVisible)
            {
                y += 6f;
                _torsoLabel.Position = new Vector2(pad, y);
                _torsoLabel.Size = new Vector2(contentW, 20f);
                y += 28f;
                if (_torsoEmpty.IsVisible)
                {
                    _torsoEmpty.Position = new Vector2(pad, y);
                    _torsoEmpty.Size = new Vector2(contentW, 20f);
                }
                else
                {
                    foreach (var row in _torsoOptions)
                    {
                        row.Position = new Vector2(pad, y);
                        row.Size = new Vector2(contentW, optionH);
                        y += optionH + gap;
                    }
                }
            }

            float btnH = 28f;
            float by = contentH - pad - btnH;
            _createBtn.Size = new Vector2(Math.Max(96f, _createBtn.GetPreferredWidth()), btnH);
            _cancelBtn.Size = new Vector2(Math.Max(88f, _cancelBtn.GetPreferredWidth()), btnH);
            _createBtn.Position = new Vector2(Size.X - pad - _createBtn.Size.X - 2f, by);
            _cancelBtn.Position = new Vector2(_createBtn.Position.X - 8f - _cancelBtn.Size.X, by);

            if (GameInput.IsKeyPressed(Keys.Escape))
                CloseDialog();
            else if ((GameInput.IsKeyPressed(Keys.Enter) || GameInput.IsKeyPressed(Keys.KeyPadEnter))
                     && _selected != null && _selectedTorso != null)
                Accept();
        }
    }

    internal enum BeingButtonStyle
    {
        Primary,
        Neutral
    }

    /// <summary>Selectable being-type row — theme-aware; Quest-style Clickable (CanBeEdited=false).</summary>
    internal sealed class BeingTypeOption : UIControl
    {
        public BeingTypeInfo Type { get; }
        public bool IsSelected { get; set; }

        private bool _pressed;

        public BeingTypeOption(BeingTypeInfo type)
        {
            Type = type;
            Text = type.Name;
            CanBeEdited = false;
            Size = new Vector2(200, 34);
        }

        public override void OnMouseDown(MouseButton button)
        {
            base.OnMouseDown(button);
            if (button == MouseButton.Left && _isHovered)
                _pressed = true;
        }

        public override void OnMouseUp(MouseButton button)
        {
            if (button == MouseButton.Left)
            {
                if (_pressed && _isHovered)
                    OnClick?.Invoke();
                _pressed = false;
                _isPressed = false;
            }
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var theme = GameUI.CurrentTheme;
            float radius = theme?.CornerRadius ?? 6f;
            Vector4 accent = theme?.HubAccentColor ?? new Vector4(0.35f, 0.55f, 0.95f, 1f);
            Vector4 text = theme?.TextColor ?? Vector4.One;
            Vector4 panel = theme?.PanelContentBgColor ?? new Vector4(0.14f, 0.14f, 0.17f, 1f);
            Vector4 borderIdle = theme?.InputBorderColor ?? new Vector4(0.35f, 0.37f, 0.42f, 0.7f);

            Vector4 bg = IsSelected
                ? BeingUi.Mix(panel, accent, 0.22f)
                : (_isHovered ? BeingUi.Lift(panel, 0.08f) : panel);
            Vector4 border = IsSelected
                ? accent
                : (_isHovered ? BeingUi.Lift(borderIdle, 0.15f) : borderIdle);

            renderer.DrawRoundedRect(Vector2.Zero, Size, bg, radius, BlendMode.Solid);
            renderer.DrawRoundedRectOutline(Vector2.Zero, Size, border, radius, 1.25f);

            float cy = Size.Y * 0.5f;
            float rx = 14f;
            renderer.DrawCircleOutline(new Vector2(rx, cy), 7f, border, 1.25f, 20);
            if (IsSelected)
                renderer.DrawCircle(new Vector2(rx, cy), 3.5f, accent, 16);

            Font? drawFont = theme?.Font ?? font ?? GameUI.CurrentFont;
            if (drawFont == null) return;

            BeingUi.Draw(renderer, drawFont, Type.Name, 28f, cy, 0.78f, text);
        }
    }

    /// <summary>
    /// Quest-editor QButton clone: Primary (+ label) / Neutral, HubAccent + theme button palette.
    /// </summary>
    internal sealed class BeingActionButton : UIControl
    {
        private const float TextSize = 0.74f;
        private bool _pressed;

        public bool Enabled { get; set; } = true;
        public bool ShowPlus { get; set; }
        public BeingButtonStyle Style { get; set; } = BeingButtonStyle.Primary;

        public BeingActionButton()
        {
            CanBeEdited = false;
            Size = new Vector2(120, 28);
        }

        public float GetPreferredWidth()
        {
            var font = BeingUi.ResolveFont(null);
            float textW = font != null ? BeingUi.Width(font, Text ?? "", TextSize) : (Text?.Length ?? 0) * 7f;
            float glyph = ShowPlus ? 20f : 0f;
            return MathF.Ceiling(12f + glyph + textW + 12f);
        }

        public override void OnMouseDown(MouseButton button)
        {
            base.OnMouseDown(button);
            if (button == MouseButton.Left && _isHovered && Enabled)
                _pressed = true;
        }

        public override void OnMouseUp(MouseButton button)
        {
            // Do not call base — base also fires OnClick; keep a single Enabled-gated invoke.
            if (button == MouseButton.Left)
            {
                if (_pressed && _isHovered && Enabled)
                    OnClick?.Invoke();
                _pressed = false;
                _isPressed = false;
            }
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var theme = GameUI.CurrentTheme;
            float radius = theme?.ButtonCornerRadius ?? 6f;
            bool hot = _isHovered && Enabled;
            bool down = hot && _pressed;

            Vector4 top, bottom, border, fg;
            if (Style == BeingButtonStyle.Primary)
            {
                var a = theme?.HubAccentColor ?? new Vector4(0.35f, 0.55f, 0.95f, 1f);
                top = hot ? BeingUi.Lift(a, 0.10f) : a;
                bottom = BeingUi.Shade(top, 0.78f);
                border = BeingUi.Lift(a, 0.25f);
                fg = Vector4.One;
            }
            else
            {
                top = hot
                    ? (theme?.ButtonHoverTopColor ?? new Vector4(0.22f, 0.24f, 0.28f, 1f))
                    : (theme?.ButtonNormalTopColor ?? new Vector4(0.16f, 0.17f, 0.19f, 1f));
                bottom = hot
                    ? (theme?.ButtonHoverBottomColor ?? new Vector4(0.18f, 0.19f, 0.22f, 1f))
                    : (theme?.ButtonNormalBottomColor ?? new Vector4(0.12f, 0.13f, 0.15f, 1f));
                border = BeingUi.Alpha(
                    hot
                        ? (theme?.ButtonHoverBorderColor ?? new Vector4(0.40f, 0.42f, 0.48f, 1f))
                        : (theme?.ButtonNormalBorderColor ?? new Vector4(0.28f, 0.30f, 0.34f, 1f)),
                    0.55f);
                fg = theme?.ButtonTextColor ?? theme?.TextColor ?? Vector4.One;
            }

            if (down)
            {
                top = BeingUi.Shade(top, 0.88f);
                bottom = BeingUi.Shade(bottom, 0.88f);
            }

            float alpha = Enabled ? 1f : 0.4f;
            renderer.DrawRoundedRectGradientVertical(
                Vector2.Zero, Size,
                BeingUi.Alpha(top, alpha), BeingUi.Alpha(bottom, alpha),
                radius, BlendMode.Solid);
            if (border.W > 0f)
                renderer.DrawRoundedRectOutline(Vector2.Zero, Size, BeingUi.Alpha(border, alpha), radius, 1f);

            fg = BeingUi.Alpha(fg, alpha);
            float cy = Size.Y * 0.5f;
            var drawFont = BeingUi.ResolveFont(font);

            if (string.IsNullOrEmpty(Text) || drawFont == null)
            {
                if (ShowPlus)
                    BeingUi.DrawPlus(renderer, new Vector2(Size.X * 0.5f, cy), 14f, fg);
                return;
            }

            float textW = BeingUi.Width(drawFont, Text, TextSize);
            float total = textW + (ShowPlus ? 20f : 0f);
            float x = (Size.X - total) * 0.5f;
            if (ShowPlus)
            {
                BeingUi.DrawPlus(renderer, new Vector2(x + 7f, cy), 14f, fg);
                x += 20f;
            }
            BeingUi.Draw(renderer, drawFont, Text, x, cy, TextSize, fg);
        }
    }

    /// <summary>Shared helpers matching NegPlus QuestEditor Ui / Glyphs.Plus.</summary>
    internal static class BeingUi
    {
        public static Font? ResolveFont(Font? fallback) =>
            GameUI.CurrentTheme?.Font ?? fallback ?? GameUI.CurrentFont;

        public static Vector4 Alpha(Vector4 c, float a) => new(c.X, c.Y, c.Z, c.W * a);
        public static Vector4 Shade(Vector4 c, float k) => new(c.X * k, c.Y * k, c.Z * k, c.W);
        public static Vector4 Lift(Vector4 c, float k) =>
            new(c.X + (1f - c.X) * k, c.Y + (1f - c.Y) * k, c.Z + (1f - c.Z) * k, c.W);

        public static Vector4 Mix(Vector4 a, Vector4 b, float t) =>
            new(
                a.X + (b.X - a.X) * t,
                a.Y + (b.Y - a.Y) * t,
                a.Z + (b.Z - a.Z) * t,
                a.W + (b.W - a.W) * t);

        public static float Width(Font f, string? s, float scale) =>
            string.IsNullOrEmpty(s) ? 0f : f.MeasureString(s, scale).X;

        public static void Draw(Draw2D r, Font f, string? s, float x, float cy, float scale, Vector4 color)
        {
            if (string.IsNullOrEmpty(s)) return;
            float baseline = cy - f.Height * scale * 0.5f + f.Ascent * scale;
            f.DrawString(r, s, new Vector2(x, baseline), scale, color);
        }

        public static void DrawPlus(Draw2D r, Vector2 c, float s, Vector4 col)
        {
            float t = MathF.Max(1.25f, s * 0.09f) * 1.2f;
            r.DrawLine(c + new Vector2(-0.36f * s, 0f), c + new Vector2(0.36f * s, 0f), col, t);
            r.DrawLine(c + new Vector2(0f, -0.36f * s), c + new Vector2(0f, 0.36f * s), col, t);
        }
    }
}

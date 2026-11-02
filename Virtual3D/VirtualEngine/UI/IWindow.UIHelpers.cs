using System;
using OpenTK.Mathematics;
using Virtual3D.Draw;

namespace Virtual3D.UI
{
    public partial class IWindow
    {
        protected internal enum ToolbarButtonStyle
        {
            Neutral,
            Primary,
            Danger
        }

        public sealed class SplitLayout
        {
            public required IVBox Root { get; init; }
            public required IHBox Body { get; init; }
            public required IInsetPanel Sidebar { get; init; }
            public required IVBox SidebarContent { get; init; }
            public required IInsetPanel Main { get; init; }
            public required IInsetPanel Status { get; init; }
            public required ILabel StatusLabel { get; init; }
            public float SidebarWidth { get; init; }
            public float StatusHeight { get; init; }
            public float Pad { get; init; }
            public float Gap { get; init; }
            public float MainInset { get; set; } = 2f;
        }

        public readonly struct SliderRow
        {
            public SliderRow(ISlider slider, ILabel valueLabel)
            {
                Slider = slider;
                ValueLabel = valueLabel;
            }

            public ISlider Slider { get; }
            public ILabel ValueLabel { get; }
        }

        protected internal void ApplyStandardChrome(Vector2 size, string title, Vector4? background = null)
        {
            Title = title;
            Size = size;
            ShowTitleBar = true;
            ShowCloseButton = true;
            IsDraggable = true;
            IsResizable = true;
            GlassTitleBar = true;
            GlassContent = true;
            ShowShadow = true;
            DisableScrollbar = true;
            BackgroundColor = background ?? new Vector4(0.10f, 0.10f, 0.12f, 1.0f);
        }

        protected Vector2 GetContentAreaSize()
        {
            float offset = GetContentOffset();
            return new Vector2(Math.Max(0, Size.X), Math.Max(0, Size.Y - offset));
        }

        protected void ResizeToolbarToContent()
        {
            if (ToolBar != null)
                ToolBar.Size = new Vector2(Size.X, ToolBar.Size.Y);
        }

        protected internal IToolBar CreateToolbar(float height = 36f, float interval = 6f)
        {
            return new IToolBar
            {
                Size = new Vector2(Size.X, height),
                Interval = interval
            };
        }

        protected IButton AddToolbarIconButton(IToolBar toolbar, string tooltip, Tex2D? icon, bool selected = false)
        {
            var button = new IButton
            {
                Icon = icon,
                IconOnly = true,
                Size = new Vector2(32, 28),
                TintIcon = false,
                Tooltip = tooltip,
                IsSelected = selected,
                SelectionColor = new Vector4(0.22f, 0.48f, 0.82f, 1f),
                Color = new Vector4(0.18f, 0.18f, 0.22f, 1f),
                HoverColor = new Vector4(0.26f, 0.26f, 0.32f, 1f)
            };
            toolbar.AddTool(button);
            return button;
        }

        protected internal IButton AddToolbarButton(IToolBar toolbar, string text, ToolbarButtonStyle style, Action? onClick = null)
        {
            var (color, hoverColor) = style switch
            {
                ToolbarButtonStyle.Primary => (
                    new Vector4(0.16f, 0.42f, 0.28f, 1f),
                    new Vector4(0.22f, 0.54f, 0.34f, 1f)),
                ToolbarButtonStyle.Danger => (
                    new Vector4(0.28f, 0.18f, 0.18f, 1f),
                    new Vector4(0.40f, 0.24f, 0.24f, 1f)),
                _ => (
                    new Vector4(0.22f, 0.22f, 0.26f, 1f),
                    new Vector4(0.30f, 0.30f, 0.36f, 1f))
            };

            var button = new IButton
            {
                Text = text,
                Size = new Vector2(84, 28),
                TextScale = 0.8f,
                Color = color,
                HoverColor = hoverColor,
                OnClick = onClick
            };
            toolbar.AddTool(button);
            return button;
        }

        protected internal IVBox CreateVBox(Vector2 size, float pad = 0f, float interval = 0f, float sidebarPadding = 0f)
        {
            float inset = sidebarPadding > 0f ? sidebarPadding : pad;
            return new IVBox
            {
                Size = size,
                Padding = new Vector4(inset, inset, inset, inset),
                Interval = interval,
                AutoSizeChildren = false
            };
        }

        protected internal IHBox CreateHBox(Vector2 size, float interval = 0f)
        {
            return new IHBox
            {
                Size = size,
                Interval = interval,
                AutoSizeChildren = false
            };
        }

        protected internal IInsetPanel CreateInset(Vector2 size)
        {
            return new IInsetPanel { Size = size };
        }

        protected internal UIControl CreateGap(float height)
        {
            return new UIControl { Size = new Vector2(1, height), CanBeEdited = false };
        }

        protected internal ILabel CreateSectionHeader(string text, float width = 220f)
        {
            return new ILabel(text)
            {
                Size = new Vector2(width, 14),
                TextScale = 0.68f,
                Muted = true,
                VerticalCenter = false,
                TextOffset = new Vector2(0, 6)
            };
        }

        protected internal ILabel CreateLabel(string text, float width, float textScale = 0.78f, bool muted = false)
        {
            var theme = GameUI.CurrentTheme;
            return new ILabel(text)
            {
                Size = new Vector2(width, 24),
                TextScale = textScale,
                // ILabel honors TextColor literally (Vector4.One is white, not "use theme") —
                // so light themes need an explicit slate color up front.
                TextColor = muted
                    ? (theme.HintTextColor.W > 0.01f ? theme.HintTextColor : theme.TextColor)
                    : theme.TextColor,
                Muted = muted
            };
        }

        /// <summary>Keep a status / helper label readable when the editor theme changes.</summary>
        protected void ApplyThemeToLabel(ILabel? label, bool muted = true)
        {
            if (label == null)
                return;
            var theme = GameUI.CurrentTheme;
            label.TextColor = muted
                ? (theme.HintTextColor.W > 0.01f ? theme.HintTextColor : theme.TextColor)
                : theme.TextColor;
            label.Muted = muted;
        }

        protected ILabel CreatePercentLabel(float value, float width = 36f)
        {
            return CreateLabel($"{MathF.Round(value * 100f)}%", width, 0.74f, muted: true);
        }

        protected SliderRow AddSliderRow(
            IVBox parent,
            string label,
            float initial,
            Action<float>? onChanged = null,
            float labelWidth = 108f,
            float rowWidth = 240f)
        {
            var row = CreateHBox(new Vector2(rowWidth, 28), interval: 8f);
            row.VerticalAlignment = VAlignment.Center;

            var slider = new ISlider
            {
                Size = new Vector2(88, 24),
                Value = initial
            };

            var valueLabel = CreatePercentLabel(initial);
            slider.OnValueChanged = value =>
            {
                valueLabel.Text = $"{MathF.Round(value * 100f)}%";
                onChanged?.Invoke(value);
            };

            row.AddChild(CreateLabel(label, labelWidth));
            row.AddChild(slider);
            row.AddChild(valueLabel);
            parent.AddChild(row);
            return new SliderRow(slider, valueLabel);
        }

        protected internal ICheckbox AddCheckboxRow(IVBox parent, string label, Action<bool>? onChanged = null, float rowWidth = 240f)
        {
            var row = CreateHBox(new Vector2(rowWidth, 24), interval: 8f);
            row.VerticalAlignment = VAlignment.Center;

            var checkbox = new ICheckbox { Size = new Vector2(24, 24) };
            checkbox.OnValueChanged = onChanged;

            row.AddChild(checkbox);
            row.AddChild(CreateLabel(label, 200));
            parent.AddChild(row);
            return checkbox;
        }

        protected internal SplitLayout CreateSplitLayout(
            float sidebarWidth = 272f,
            float statusHeight = 30f,
            float pad = 12f,
            float gap = 8f,
            float sidebarPadding = 12f,
            float sidebarInterval = 10f,
            Vector2? initialBodySize = null)
        {
            Vector2 bodySize = initialBodySize ?? new Vector2(696, 380);
            var root = CreateVBox(Vector2.Zero, pad, gap);
            var body = CreateHBox(bodySize, gap);
            var sidebar = CreateInset(new Vector2(sidebarWidth, bodySize.Y));
            var sidebarContent = CreateVBox(new Vector2(sidebarWidth, bodySize.Y), sidebarPadding, sidebarInterval, sidebarPadding);
            var main = CreateInset(new Vector2(bodySize.X - sidebarWidth - gap, bodySize.Y));
            var status = CreateInset(new Vector2(bodySize.X, statusHeight));
            var statusLabel = CreateLabel("Ready", bodySize.X - 24, 0.72f, muted: true);
            statusLabel.Position = new Vector2(12, 0);
            statusLabel.Size = new Vector2(bodySize.X - 24, statusHeight);

            sidebar.AddChild(sidebarContent);
            body.AddChild(sidebar);
            body.AddChild(main);
            root.AddChild(body);
            status.AddChild(statusLabel);
            root.AddChild(status);

            return new SplitLayout
            {
                Root = root,
                Body = body,
                Sidebar = sidebar,
                SidebarContent = sidebarContent,
                Main = main,
                Status = status,
                StatusLabel = statusLabel,
                SidebarWidth = sidebarWidth,
                StatusHeight = statusHeight,
                Pad = pad,
                Gap = gap
            };
        }

        protected internal void MountSplitLayout(SplitLayout layout, UIControl mainContent, float mainInset = 2f)
        {
            layout.MainInset = mainInset;
            mainContent.Position = new Vector2(1, 1);
            layout.Main.AddChild(mainContent);
            AddChild(layout.Root);
            layout.Root.OnUpdateAction = _ => LayoutSplit(layout, mainContent);
        }

        protected internal void LayoutSplit(SplitLayout layout, UIControl mainContent)
        {
            Vector2 area = GetContentAreaSize();
            layout.Root.Position = Vector2.Zero;
            layout.Root.Size = area;
            ResizeToolbarToContent();

            float bodyHeight = Math.Max(120, area.Y - layout.Pad * 2 - layout.StatusHeight - layout.Gap);
            layout.Body.Size = new Vector2(area.X - layout.Pad * 2, bodyHeight);

            float mainWidth = Math.Max(180, layout.Body.Size.X - layout.SidebarWidth - layout.Gap);
            layout.Sidebar.Size = new Vector2(layout.SidebarWidth, bodyHeight);
            layout.SidebarContent.Size = new Vector2(layout.SidebarWidth, bodyHeight);
            layout.Main.Size = new Vector2(mainWidth, bodyHeight);
            mainContent.Size = new Vector2(
                Math.Max(0, mainWidth - layout.MainInset),
                Math.Max(0, bodyHeight - layout.MainInset));
            layout.Status.Size = new Vector2(area.X - layout.Pad * 2, layout.StatusHeight);
            layout.StatusLabel.Size = new Vector2(area.X - layout.Pad * 2 - 24, layout.StatusHeight);
        }

        protected void SetStatusText(ILabel? label, string text)
        {
            if (label != null)
                label.Text = text;
        }

        protected void SetToolbarSelection(IButton selected, params IButton[] allTools)
        {
            foreach (var tool in allTools)
                tool.IsSelected = tool == selected;
        }
    }
}

using System;
using OpenTK.Mathematics;

namespace Vivid3D.UI
{
    /// <summary>
    /// Shared editor chrome for Modern Light / Modern Dark. FlatChrome stays on for
    /// layout density, but surfaces use a quiet top→bottom gray bevel (Adobe/Unity style)
    /// so toolbar chips and groups read with depth without skeuomorphism.
    /// </summary>
    public abstract class ThemeModern : UITheme
    {
        protected readonly struct Palette
        {
            public Vector4 Gap { get; init; }        // behind docks, header strip
            public Vector4 Panel { get; init; }      // dock body
            public Vector4 Surface { get; init; }    // buttons, headers, tabs strip
            public Vector4 Hover { get; init; }
            public Vector4 Pressed { get; init; }
            public Vector4 Input { get; init; }
            public Vector4 Border { get; init; }     // hairline
            public Vector4 BorderStrong { get; init; }
            public Vector4 Text { get; init; }
            public Vector4 TextMuted { get; init; }
            public Vector4 TextDim { get; init; }
            public Vector4 Accent { get; init; }
            public Vector4 OnAccent { get; init; }
            public Vector4 Shadow { get; init; }
        }

        protected ThemeModern(string name, bool isLight, Palette p)
        {
            Name = name;
            IsLight = isLight;
            FlatChrome = true;

            Vector4 accentSoft = WithAlpha(p.Accent, 0.18f);
            Vector4 accentFill = WithAlpha(p.Accent, isLight ? 0.14f : 0.24f);
            Vector4 quietSelect = isLight
                ? new Vector4(0f, 0f, 0f, 0.06f)
                : new Vector4(1f, 1f, 1f, 0.06f);

            TextColor = p.Text;
            TreeViewTextColor = p.Text;
            TreeBright = new Vector4(0f, 0f, 0f, 0f);
            TreeDark = new Vector4(0f, 0f, 0f, 0f);
            BackgroundColor = p.Panel;
            CornerRadius = 8f;

            // Quiet bevel: top a touch lighter than bottom (same hue family)
            Vector4 surfaceHi = LerpGray(p.Surface, isLight ? 1f : 1f, isLight ? 0.03f : 0.045f);
            Vector4 surfaceLo = LerpGray(p.Surface, isLight ? 0f : 0f, isLight ? 0.035f : 0.05f);
            Vector4 hoverHi = LerpGray(p.Hover, isLight ? 1f : 1f, isLight ? 0.025f : 0.04f);
            Vector4 hoverLo = LerpGray(p.Hover, isLight ? 0f : 0f, isLight ? 0.03f : 0.045f);
            Vector4 pressHi = LerpGray(p.Pressed, 1f, 0.02f);
            Vector4 pressLo = LerpGray(p.Pressed, 0f, 0.03f);

            ButtonNormalTopColor = surfaceHi; ButtonNormalBottomColor = surfaceLo;
            ButtonNormalBorderColor = p.Border;
            ButtonNormalHighlightOpacity = isLight ? 0.10f : 0.07f;
            ButtonHoverTopColor = hoverHi; ButtonHoverBottomColor = hoverLo;
            ButtonHoverBorderColor = p.BorderStrong;
            ButtonHoverHighlightOpacity = isLight ? 0.12f : 0.08f;
            ButtonPressedTopColor = pressLo; ButtonPressedBottomColor = pressHi; // inverted = pushed-in
            ButtonPressedBorderColor = p.Accent;
            ButtonPressedHighlightOpacity = 0f;
            ButtonSelectedBorderColor = p.Accent;
            ButtonCornerRadius = 6f;
            ButtonTextColor = p.Text;
            ButtonIconColor = isLight ? new Vector4(0.30f, 0.33f, 0.38f, 1f) : p.Text;
            SelectedTextColor = p.Text;

            IconButtonBgTopColor = surfaceHi; IconButtonBgBottomColor = surfaceLo;
            IconButtonBorderColor = p.Border;
            IconButtonHoverBgTopColor = hoverHi; IconButtonHoverBgBottomColor = hoverLo;
            IconButtonHoverBorderColor = p.Accent;
            IconButtonIconColor = ButtonIconColor;

            DragPreviewBgTopColor = WithAlpha(p.Panel, 0.97f); DragPreviewBgBottomColor = WithAlpha(p.Panel, 0.97f);
            DragPreviewBorderColor = p.Accent;
            DragPreviewIconPlateColor = WithAlpha(p.Surface, 0.9f);
            DragPreviewTextColor = p.Text;

            WindowBgColorTop = p.Panel; WindowBgColorBottom = p.Panel;
            WindowTitleBarColorTop = p.Panel; WindowTitleBarColorBottom = p.Panel;
            WindowBorderColor = p.Border;
            WindowTitleTextColor = p.Text;

            // Unified pane header: strip = surface; active tab = panel (merges with content).
            TabActiveTopColor = p.Panel; TabActiveBottomColor = p.Panel;
            TabInactiveTopColor = p.Surface; TabInactiveBottomColor = p.Surface;
            TabActiveHeaderLineColor = p.Accent;
            TabActiveTextColor = p.Text;
            TabInactiveTextColor = p.TextMuted;

            TabGroupBgColor = p.Gap;
            TabBarBgColorTop = p.Surface; TabBarBgColorBottom = p.Surface;
            TabBarSeparatorColor = p.Border;

            SplitterColor = p.Gap;
            SplitterHoverColor = p.Accent;

            // Title + menu + toolbar strip follows Modern Dark / Light wholesale (no forced silver).
            ShellChromeTop = surfaceHi;
            ShellChromeBottom = surfaceLo;
            ShellChromeText = p.Text;
            ShellChromeMuted = p.TextMuted;
            ShellChromeBorder = p.Border;
            ShellChromeHover = p.Hover;
            ShellChromePressed = p.Pressed;
            ShellToolItemColor = ButtonIconColor;
            ShellMenuBgColor = WithAlpha(p.Panel, 0.98f);
            ShellMenuBorderColor = p.Border;
            ShellMenuHoverBgColor = p.Hover;
            ShellMenuSeparatorColor = p.Border;
            ShellMenuTextColor = p.Text;
            ShellMenuMutedTextColor = p.TextMuted;

            // Toolbar fill matches shell so the strip is seamless when chrome is on
            ToolBarBgColorTop = ShellChromeTop;
            ToolBarBgColorBottom = ShellChromeBottom;
            ToolBarBorderColor = ShellChromeBorder;

            // Cluster plates sit a step above the shell surface
            ControlGroupBgColorTop = WithAlpha(hoverHi, 0.96f);
            ControlGroupBgColorBottom = WithAlpha(p.Hover, 0.97f);
            ControlGroupBorderColor = p.BorderStrong;
            ControlGroupTopHighlightOpacity = isLight ? 0.14f : 0.08f;

            MenuBgColor = p.Panel;
            MenuBorderColor = p.Border;
            MenuHoverBgColor = p.Hover;
            MenuSeparatorColor = p.Border;

            PanelSeparatorColor = p.Border;
            PanelSeparatorShadowColor = new Vector4(0f, 0f, 0f, 0f);

            SearchBarBgColor = p.Input;
            SearchBarFocusedBgColor = p.Input;
            SearchBarBorderColor = p.Border;
            SearchBarSelectionColor = accentFill;
            SearchBarCursorColor = p.Accent;
            SearchBarTextColor = p.Text;
            SearchBarPlaceholderColor = p.TextDim;

            PropHeaderNormalColor = p.Surface;
            PropHeaderHoverColor = p.Hover;
            PropHeaderTextColor = p.Text;
            // Cool desaturated two-step ramp (Unity-style subtle layering):
            // mid name column, brighter value column so the editable side reads first.
            PropRowLabelBgColor = isLight
                ? new Vector4(0.82f, 0.85f, 0.91f, 1f)
                : new Vector4(0.28f, 0.30f, 0.36f, 1f);
            PropRowValueBgColor = isLight
                ? new Vector4(0.94f, 0.95f, 0.98f, 1f)
                : new Vector4(0.42f, 0.45f, 0.52f, 1f);
            PropListHeaderTextColor = p.TextMuted;

            ToggleOffBgTopColor = p.Input; ToggleOffBgBottomColor = p.Input;
            ToggleOffBorderColor = p.BorderStrong;
            ToggleOnBgTopColor = p.Accent; ToggleOnBgBottomColor = p.Accent;
            ToggleOnBorderColor = p.Accent;
            ToggleThumbColor = new Vector4(1f, 1f, 1f, 1f);
            ToggleThumbShadowColor = new Vector4(0f, 0f, 0f, 0.20f);
            ToggleHoverGlowColor = accentSoft;

            SliderTrackBgTopColor = p.Input; SliderTrackBgBottomColor = p.Input;
            SliderTrackBorderColor = p.Border;
            SliderFillTopColor = p.Accent; SliderFillBottomColor = p.Accent;
            SliderHandleTopColor = new Vector4(1f, 1f, 1f, 1f); SliderHandleBottomColor = new Vector4(1f, 1f, 1f, 1f);
            SliderHandleBorderColor = p.BorderStrong;
            SliderHandleHoverTopColor = new Vector4(1f, 1f, 1f, 1f); SliderHandleHoverBottomColor = new Vector4(1f, 1f, 1f, 1f);
            SliderHandleActiveBorderColor = p.Accent;

            ScrollbarTrackTopColor = new Vector4(0f, 0f, 0f, 0f); ScrollbarTrackBottomColor = new Vector4(0f, 0f, 0f, 0f);
            ScrollbarTrackBorderColor = new Vector4(0f, 0f, 0f, 0f);
            ScrollbarThumbTopColor = WithAlpha(p.TextDim, 0.45f); ScrollbarThumbBottomColor = WithAlpha(p.TextDim, 0.45f);
            ScrollbarThumbHoverTopColor = WithAlpha(p.TextMuted, 0.70f); ScrollbarThumbHoverBottomColor = WithAlpha(p.TextMuted, 0.70f);
            ScrollbarThumbActiveTopColor = p.Accent; ScrollbarThumbActiveBottomColor = p.Accent;
            ScrollbarThumbBorderColor = new Vector4(0f, 0f, 0f, 0f);
            ScrollbarThumbActiveBorderColor = new Vector4(0f, 0f, 0f, 0f);
            ScrollbarThumbShadowColor = new Vector4(0f, 0f, 0f, 0f);

            CheckboxBgTopColor = p.Input; CheckboxBgBottomColor = p.Input;
            CheckboxBorderColor = p.BorderStrong;
            CheckboxHoverBorderColor = p.Accent;
            CheckboxCheckedTopColor = p.Accent; CheckboxCheckedBottomColor = p.Accent;
            CheckboxCheckColor = p.OnAccent;

            PanelContentBgColor = p.Panel;
            CategorySidebarIdleBgColor = p.Gap;
            CategorySidebarHoverBgColor = p.Hover;
            CategorySidebarSelectedBgColor = accentFill;
            CategorySidebarTextColor = p.TextMuted;
            CategorySidebarSelectedTextColor = p.Text;
            CategorySidebarSeparatorColor = p.Border;

            HintTextColor = p.TextMuted;

            TooltipBgColor = WithAlpha(p.Panel, 0.98f);
            TooltipBorderColor = p.Border;
            TooltipTextColor = p.Text;
            TooltipNameBgColor = p.Surface;
            TooltipNameBorderColor = p.Border;

            DropZoneBgColor = p.Input;
            DropZoneHoverBgColor = accentFill;
            DropZoneBorderColor = p.BorderStrong;
            DropZoneHoverBorderColor = p.Accent;
            DropZoneTextColor = p.Text;
            DropZoneMutedTextColor = p.TextMuted;

            TimelineBgColor = p.Panel;
            TimelineSidebarBgColor = p.Gap;
            TimelineTrackTopColor = p.Surface; TimelineTrackBottomColor = p.Surface;
            TimelineTrackSeparatorColor = p.Border;
            TimelineRulerTextColor = p.TextMuted;
            TimelineMarqueeFillColor = accentSoft;
            TimelineMarqueeBorderColor = p.Accent;
            TimelineKeyframeFillColor = new Vector4(1.0f, 0.78f, 0.28f, 1f);
            TimelineKeyframeOutlineColor = WithAlpha(p.Gap, 0.95f);
            TimelinePlayheadColor = p.Accent;
            TimelinePlayheadOutlineColor = WithAlpha(p.Gap, 0.95f);
            TimelineSidebarRowTopColor = p.Panel; TimelineSidebarRowBottomColor = p.Panel;
            TimelineSidebarRowHoverTopColor = p.Hover; TimelineSidebarRowHoverBottomColor = p.Hover;
            TimelineSidebarRowSelectedOverlay = accentFill;
            TimelineSidebarTextColor = p.Text;
            TimelineSidebarSeparatorColor = p.Border;
            TimelineSidebarHighlightColor = new Vector4(0f, 0f, 0f, 0f);

            ContentItemHoverBgTop = p.Hover; ContentItemHoverBgBottom = p.Hover;
            ContentItemHoverOutline = new Vector4(0f, 0f, 0f, 0f);
            ContentItemSelectedBgTop = quietSelect; ContentItemSelectedBgBottom = quietSelect;
            ContentItemSelectedOutline = p.Accent;

            InputBgColor = p.Input;
            InputFocusedBgColor = p.Input;
            InputBorderColor = p.Border;
            InputSelectionColor = accentFill;
            InputCursorColor = p.Accent;

            EnumBgColorTop = p.Surface; EnumBgColorBottom = p.Surface;
            EnumBorderColor = p.Border;
            EnumBorderHoverColor = p.Accent;

            DropdownBgColorTop = p.Panel; DropdownBgColorBottom = p.Panel;
            DropdownBorderColor = p.Border;
            DropdownHoverColor = p.Hover;
            DropdownSelectionBarColor = p.Accent;

            HubBgTopColor = p.Gap; HubBgBottomColor = p.Gap;
            HubOverlayColor = new Vector4(0f, 0f, 0f, 0f);
            HubSeparatorColor = p.Border;
            HubFooterBgColor = p.Panel;
            HubSidebarDividerColor = p.Border;
            HubAccentColor = p.Accent;
            HubTitleTextColor = p.Text;
            HubSubtitleTextColor = p.TextMuted;
            HubProjectPathTextColor = p.TextMuted;
            HubMutedTextColor = p.TextDim;
            HubSidebarSelectedBgColor = accentFill;
            HubSidebarHoverBgColor = p.Hover;
            HubSidebarIdleBgColor = new Vector4(0f, 0f, 0f, 0f);
            HubSidebarSelectedTextColor = p.Text;
            HubSidebarTextColor = p.TextMuted;
            HubSectionHeaderTextColor = p.TextDim;
            HubCardTopColor = p.Panel; HubCardBottomColor = p.Panel;
            HubCardHoverTopColor = p.Hover; HubCardHoverBottomColor = p.Hover;
            HubCardBorderColor = p.Border;
            HubCardTitleTextColor = p.Text;
            HubCardDescTextColor = p.TextMuted;

            SetReaderDocumentPalette(p.Panel, p.Text, p.Accent);
        }

        /// <summary>0xRRGGBB → opaque Vector4.</summary>
        protected static Vector4 Hex(int rgb) => new Vector4(
            ((rgb >> 16) & 0xFF) / 255f,
            ((rgb >> 8) & 0xFF) / 255f,
            (rgb & 0xFF) / 255f,
            1f);

        private static Vector4 WithAlpha(Vector4 c, float a) => new Vector4(c.X, c.Y, c.Z, a);

        /// <summary>Nudge toward white (towardWhite=1) or black (0) by <paramref name="amount"/>.</summary>
        private static Vector4 LerpGray(Vector4 c, float towardWhite, float amount)
        {
            float t = Math.Clamp(amount, 0f, 1f);
            float target = towardWhite >= 0.5f ? 1f : 0f;
            return new Vector4(
                c.X + (target - c.X) * t,
                c.Y + (target - c.Y) * t,
                c.Z + (target - c.Z) * t,
                c.W);
        }
    }

    public class ThemeModernDark : ThemeModern
    {
        public ThemeModernDark() : base("Modern Dark", false, new Palette
        {
            Gap = new Vector4(0.071f, 0.075f, 0.086f, 1f),
            Panel = new Vector4(0.114f, 0.118f, 0.133f, 1f),
            Surface = new Vector4(0.157f, 0.161f, 0.180f, 1f),
            Hover = new Vector4(0.200f, 0.206f, 0.228f, 1f),
            Pressed = new Vector4(0.090f, 0.094f, 0.106f, 1f),
            Input = new Vector4(0.082f, 0.086f, 0.098f, 1f),
            Border = new Vector4(0.196f, 0.204f, 0.227f, 1f),
            BorderStrong = new Vector4(0.282f, 0.290f, 0.318f, 1f),
            Text = new Vector4(0.890f, 0.898f, 0.914f, 1f),
            TextMuted = new Vector4(0.600f, 0.616f, 0.651f, 1f),
            TextDim = new Vector4(0.435f, 0.451f, 0.486f, 1f),
            Accent = new Vector4(0.298f, 0.553f, 0.941f, 1f),
            OnAccent = new Vector4(1f, 1f, 1f, 1f),
            Shadow = new Vector4(0f, 0f, 0f, 0.45f),
        })
        { }
    }

    public class ThemeModernLight : ThemeModern
    {
        public ThemeModernLight() : base("Modern Light", true, new Palette
        {
            Gap = new Vector4(0.898f, 0.910f, 0.929f, 1f),
            Panel = new Vector4(1.000f, 1.000f, 1.000f, 1f),
            Surface = new Vector4(0.953f, 0.957f, 0.965f, 1f),
            Hover = new Vector4(0.918f, 0.925f, 0.941f, 1f),
            Pressed = new Vector4(0.867f, 0.878f, 0.898f, 1f),
            Input = new Vector4(0.965f, 0.969f, 0.976f, 1f),
            Border = new Vector4(0.855f, 0.867f, 0.890f, 1f),
            BorderStrong = new Vector4(0.749f, 0.765f, 0.796f, 1f),
            Text = new Vector4(0.110f, 0.118f, 0.133f, 1f),
            TextMuted = new Vector4(0.400f, 0.424f, 0.467f, 1f),
            TextDim = new Vector4(0.561f, 0.580f, 0.620f, 1f),
            Accent = new Vector4(0.161f, 0.443f, 0.871f, 1f),
            OnAccent = new Vector4(1f, 1f, 1f, 1f),
            Shadow = new Vector4(0.06f, 0.09f, 0.16f, 0.12f),
        })
        { }
    }

    /// <summary>
    /// Navy/slate dark theme based on the Tokyo Night palette (tokyonight.org/palette):
    /// #16161e / #1a1b26 / #24283b surfaces, #c0caf5 text, #7aa2f7 blue accent.
    /// </summary>
    public class ThemeModernBlueDark : ThemeModern
    {
        public ThemeModernBlueDark() : base("Modern Blue Dark", false, new Palette
        {
            Gap = Hex(0x16161E),
            Panel = Hex(0x1A1B26),
            Surface = Hex(0x24283B),
            Hover = Hex(0x2F3450),
            Pressed = Hex(0x13141C),
            Input = Hex(0x15161F),
            Border = Hex(0x292E42),
            BorderStrong = Hex(0x3B4261),
            Text = Hex(0xC0CAF5),
            TextMuted = Hex(0x8B93BA),
            TextDim = Hex(0x565F89),
            Accent = Hex(0x7AA2F7),
            OnAccent = Hex(0x16161E),
            Shadow = new Vector4(0f, 0f, 0.05f, 0.50f),
        })
        { }
    }

    /// <summary>
    /// Cool blue-tinted light theme: Fluent blue (#0078D4) accent on white panels with
    /// blue-gray neutrals and a navy text color.
    /// </summary>
    public class ThemeModernBlueLight : ThemeModern
    {
        public ThemeModernBlueLight() : base("Modern Blue Light", true, new Palette
        {
            Gap = Hex(0xD9E5F3),
            Panel = Hex(0xFFFFFF),
            Surface = Hex(0xEDF3FA),
            Hover = Hex(0xDFEAF7),
            Pressed = Hex(0xC9DBEF),
            Input = Hex(0xF4F8FC),
            Border = Hex(0xCCDAEA),
            BorderStrong = Hex(0xA3B9D4),
            Text = Hex(0x1B2A41),
            TextMuted = Hex(0x50637D),
            TextDim = Hex(0x7A8CA5),
            Accent = Hex(0x0078D4),
            OnAccent = Hex(0xFFFFFF),
            Shadow = new Vector4(0.04f, 0.12f, 0.25f, 0.14f),
        })
        { }
    }
}

using OpenTK.Mathematics;
using Virtual3D.Draw;

namespace Virtual3D.UI
{
    public class UITheme
    {
        public string Name { get; set; } = "Base";

        /// <summary>Light surfaces with dark text (icons, tree band tints, etc. adapt).</summary>
        public bool IsLight { get; set; }

        /// <summary>Flat chrome: no gloss lines or drop shadows under buttons and controls.</summary>
        public bool FlatChrome { get; set; }

        // General Colors (Defaults to Neutral Dark)
        public Vector4 TextColor { get; set; } = Vector4.One;
        public Vector4 TreeViewTextColor { get; set; } = Vector4.One;
        public Vector4 TreeBright { get; set; } = new Vector4(1.0f, 1.0f, 1.0f, 0.03f);
        public Vector4 TreeDark { get; set; } = new Vector4(0.0f, 0.0f, 0.0f, 0.04f);
        public Vector4 BackgroundColor { get; set; } = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);
        public float CornerRadius { get; set; } = 4.0f;
        public Font? Font { get; set; }

        // IButton Colors
        public Vector4 ButtonNormalTopColor { get; set; } = new Vector4(0.16f, 0.16f, 0.17f, 1.0f);
        public Vector4 ButtonNormalBottomColor { get; set; } = new Vector4(0.26f, 0.26f, 0.28f, 1.0f);
        public Vector4 ButtonNormalBorderColor { get; set; } = new Vector4(0.55f, 0.55f, 0.57f, 1.0f);
        public float ButtonNormalHighlightOpacity { get; set; } = 0.08f;

        public Vector4 ButtonHoverTopColor { get; set; } = new Vector4(0.20f, 0.20f, 0.21f, 1.0f);
        public Vector4 ButtonHoverBottomColor { get; set; } = new Vector4(0.31f, 0.31f, 0.33f, 1.0f);
        public Vector4 ButtonHoverBorderColor { get; set; } = new Vector4(0.75f, 0.75f, 0.78f, 1.0f);
        public float ButtonHoverHighlightOpacity { get; set; } = 0.15f;

        public Vector4 ButtonPressedTopColor { get; set; } = new Vector4(0.13f, 0.14f, 0.14f, 1.0f);
        public Vector4 ButtonPressedBottomColor { get; set; } = new Vector4(0.20f, 0.20f, 0.21f, 1.0f);
        public Vector4 ButtonPressedBorderColor { get; set; } = new Vector4(0.3f, 0.6f, 1.0f, 1.0f);
        public float ButtonPressedHighlightOpacity { get; set; } = 0.0f;

        public Vector4 ButtonSelectedBorderColor { get; set; } = new Vector4(0.2f, 0.4f, 0.8f, 1.0f);
        public float ButtonCornerRadius { get; set; } = 4.0f;
        public Vector4 ButtonTextColor { get; set; } = Vector4.One;
        public Vector4 ButtonIconColor { get; set; } = Vector4.One;
        public Vector4 SelectedTextColor { get; set; } = Vector4.One;

        /// <summary>
        /// Tint for white silhouette glyphs (folder chips, back-folder, etc.).
        /// Light themes often set <see cref="ButtonIconColor"/> near black for stroked
        /// icons; filled shapes at that luminance read as ink blots, so we lift them.
        /// </summary>
        public Vector4 GetGlyphIconTint()
        {
            Vector4 c = ButtonIconColor.W > 0.001f ? ButtonIconColor : TextColor;
            float lum = 0.2126f * c.X + 0.7152f * c.Y + 0.0722f * c.Z;
            if (lum < 0.38f)
            {
                var soft = new Vector4(0.42f, 0.44f, 0.48f, c.W);
                float t = Math.Clamp(0.55f + (0.38f - lum) * 0.9f, 0f, 1f);
                return Vector4.Lerp(c, soft, t);
            }
            return c;
        }

        // Icon / tool buttons (folder & file browser nav: back, refresh, etc.).
        // These keep a clearly visible surface + bright icon across every theme,
        // since full-colour icons (folder/refresh) get washed out by ButtonIconColor.
        public Vector4 IconButtonBgTopColor { get; set; } = new Vector4(0.20f, 0.22f, 0.26f, 1.0f);
        public Vector4 IconButtonBgBottomColor { get; set; } = new Vector4(0.13f, 0.14f, 0.17f, 1.0f);
        public Vector4 IconButtonBorderColor { get; set; } = new Vector4(0.32f, 0.36f, 0.44f, 1.0f);
        public Vector4 IconButtonHoverBgTopColor { get; set; } = new Vector4(0.26f, 0.34f, 0.50f, 1.0f);
        public Vector4 IconButtonHoverBgBottomColor { get; set; } = new Vector4(0.18f, 0.24f, 0.38f, 1.0f);
        public Vector4 IconButtonHoverBorderColor { get; set; } = new Vector4(0.35f, 0.55f, 0.95f, 1.0f);
        public Vector4 IconButtonIconColor { get; set; } = Vector4.One;

        // Drag preview (the floating ghost shown while dragging content/nodes).
        public Vector4 DragPreviewBgTopColor { get; set; } = new Vector4(0.16f, 0.17f, 0.20f, 0.96f);
        public Vector4 DragPreviewBgBottomColor { get; set; } = new Vector4(0.11f, 0.12f, 0.14f, 0.96f);
        public Vector4 DragPreviewBorderColor { get; set; } = new Vector4(0.45f, 0.55f, 0.85f, 0.9f);
        public Vector4 DragPreviewIconPlateColor { get; set; } = new Vector4(0.05f, 0.06f, 0.08f, 0.55f);
        public Vector4 DragPreviewTextColor { get; set; } = new Vector4(0.96f, 0.97f, 0.99f, 1.0f);

        // IWindow Colors
        public Vector4 WindowBgColorTop { get; set; } = new Vector4(0.18f, 0.18f, 0.19f, 0.95f);
        public Vector4 WindowBgColorBottom { get; set; } = new Vector4(0.12f, 0.12f, 0.13f, 0.95f);
        public Vector4 WindowTitleBarColorTop { get; set; } = new Vector4(0.18f, 0.18f, 0.20f, 1.0f);
        public Vector4 WindowTitleBarColorBottom { get; set; } = new Vector4(0.11f, 0.11f, 0.13f, 1.0f);
        public Vector4 WindowBorderColor { get; set; } = new Vector4(0.5f, 0.5f, 0.5f, 1.0f);
        public Vector4 WindowTitleTextColor { get; set; } = Vector4.One;

        // Tab Colors
        public Vector4 TabActiveTopColor { get; set; } = new Vector4(0.24f, 0.24f, 0.27f, 1.0f);
        public Vector4 TabActiveBottomColor { get; set; } = new Vector4(0.16f, 0.16f, 0.19f, 1.0f);
        public Vector4 TabInactiveTopColor { get; set; } = new Vector4(0.14f, 0.14f, 0.16f, 1.0f);
        public Vector4 TabInactiveBottomColor { get; set; } = new Vector4(0.08f, 0.08f, 0.10f, 1.0f);
        public Vector4 TabActiveHeaderLineColor { get; set; } = new Vector4(0.35f, 0.55f, 0.95f, 1.0f);
        public Vector4 TabActiveTextColor { get; set; } = Vector4.One;
        public Vector4 TabInactiveTextColor { get; set; } = new Vector4(0.7f, 0.7f, 0.7f, 1.0f);

        // Tab Group and Bar Colors
        public Vector4 TabGroupBgColor { get; set; } = new Vector4(0.071f, 0.075f, 0.086f, 1.0f);
        // Unified header surface (ThemeModern: Surface); residual must not read as a void.
        public Vector4 TabBarBgColorTop { get; set; } = new Vector4(0.157f, 0.161f, 0.180f, 1.0f);
        public Vector4 TabBarBgColorBottom { get; set; } = new Vector4(0.157f, 0.161f, 0.180f, 1.0f);
        public Vector4 TabBarSeparatorColor { get; set; } = new Vector4(0.196f, 0.204f, 0.227f, 1.0f);

        // Splitter Colors
        public Vector4 SplitterColor { get; set; } = new Vector4(0.3f, 0.3f, 0.3f, 1.0f);
        public Vector4 SplitterHoverColor { get; set; } = new Vector4(0.5f, 0.7f, 1.0f, 1.0f);

        // ToolBar Colors
        public Vector4 ToolBarBgColorTop { get; set; } = new Vector4(0.12f, 0.12f, 0.12f, 1.0f);
        public Vector4 ToolBarBgColorBottom { get; set; } = new Vector4(0.12f, 0.12f, 0.12f, 1.0f);
        public Vector4 ToolBarBorderColor { get; set; } = new Vector4(0.24f, 0.24f, 0.26f, 1.0f);

        // Editor shell chrome (custom title + menu + top toolbar). ThemeModern sets Dark/Light.
        public Vector4 ShellChromeTop { get; set; } = new Vector4(0.18f, 0.185f, 0.205f, 1f);
        public Vector4 ShellChromeBottom { get; set; } = new Vector4(0.13f, 0.135f, 0.155f, 1f);
        public Vector4 ShellChromeText { get; set; } = new Vector4(0.89f, 0.90f, 0.91f, 1f);
        public Vector4 ShellChromeMuted { get; set; } = new Vector4(0.60f, 0.62f, 0.65f, 1f);
        public Vector4 ShellChromeBorder { get; set; } = new Vector4(0.20f, 0.20f, 0.23f, 1f);
        public Vector4 ShellChromeHover { get; set; } = new Vector4(0.20f, 0.206f, 0.228f, 1f);
        public Vector4 ShellChromePressed { get; set; } = new Vector4(0.09f, 0.094f, 0.106f, 1f);
        /// <summary>Label/icon ink for controls on the shell toolbar strip.</summary>
        public Vector4 ShellToolItemColor { get; set; } = new Vector4(0.89f, 0.90f, 0.91f, 1f);
        /// <summary>Dropdown popup when the editor uses custom shell chrome.</summary>
        public Vector4 ShellMenuBgColor { get; set; } = new Vector4(0.114f, 0.118f, 0.133f, 0.98f);
        public Vector4 ShellMenuBorderColor { get; set; } = new Vector4(0.196f, 0.204f, 0.227f, 1f);
        public Vector4 ShellMenuHoverBgColor { get; set; } = new Vector4(0.200f, 0.206f, 0.228f, 1f);
        public Vector4 ShellMenuSeparatorColor { get; set; } = new Vector4(0.196f, 0.204f, 0.227f, 1f);
        public Vector4 ShellMenuTextColor { get; set; } = new Vector4(0.89f, 0.90f, 0.91f, 1f);
        public Vector4 ShellMenuMutedTextColor { get; set; } = new Vector4(0.60f, 0.62f, 0.65f, 1f);

        // ControlGroup plate (must contrast clearly against ToolBarBg*; top→bottom gradient)
        public Vector4 ControlGroupBgColorTop { get; set; } = new Vector4(0.16f, 0.16f, 0.18f, 1.0f);
        public Vector4 ControlGroupBgColorBottom { get; set; } = new Vector4(0.06f, 0.06f, 0.07f, 1.0f);
        public Vector4 ControlGroupBorderColor { get; set; } = new Vector4(0.34f, 0.34f, 0.38f, 1.0f);
        public float ControlGroupTopHighlightOpacity { get; set; } = 0.10f;

        // Menu Colors
        public Vector4 MenuBgColor { get; set; } = new Vector4(0.12f, 0.12f, 0.12f, 1.0f);
        public Vector4 MenuBorderColor { get; set; } = new Vector4(0.24f, 0.24f, 0.26f, 1.0f);
        public Vector4 MenuHoverBgColor { get; set; } = new Vector4(0.22f, 0.22f, 0.24f, 1.0f);
        public Vector4 MenuSeparatorColor { get; set; } = new Vector4(0.24f, 0.24f, 0.26f, 1.0f);

        // Panel section separators (folder browser sidebars, etc.)
        public Vector4 PanelSeparatorColor { get; set; } = new Vector4(0.45f, 0.48f, 0.54f, 0.88f);
        public Vector4 PanelSeparatorShadowColor { get; set; } = new Vector4(0.0f, 0.0f, 0.0f, 0.42f);

        // SearchBar Colors
        public Vector4 SearchBarBgColor { get; set; } = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);
        public Vector4 SearchBarFocusedBgColor { get; set; } = new Vector4(0.18f, 0.22f, 0.26f, 1.0f);
        public Vector4 SearchBarBorderColor { get; set; } = new Vector4(0.3f, 0.3f, 0.32f, 1.0f);
        public Vector4 SearchBarSelectionColor { get; set; } = new Vector4(0.1f, 0.4f, 0.7f, 0.6f);
        public Vector4 SearchBarCursorColor { get; set; } = Vector4.One;
        public Vector4 SearchBarTextColor { get; set; } = Vector4.One;
        public Vector4 SearchBarPlaceholderColor { get; set; } = new Vector4(0.5f, 0.5f, 0.5f, 1.0f);

        // Properties Editor Colors
        public Vector4 PropHeaderNormalColor { get; set; } = new Vector4(0.15f, 0.15f, 0.16f, 1.0f);
        public Vector4 PropHeaderHoverColor { get; set; } = new Vector4(0.20f, 0.20f, 0.22f, 1.0f);
        public Vector4 PropHeaderTextColor { get; set; } = new Vector4(0.85f, 0.85f, 0.85f, 1.0f);
        public Vector4 PropRowLabelBgColor { get; set; } = new Vector4(0.26f, 0.28f, 0.33f, 1.0f);
        public Vector4 PropRowValueBgColor { get; set; } = new Vector4(0.40f, 0.42f, 0.48f, 1.0f);
        public Vector4 PropListHeaderTextColor { get; set; } = new Vector4(0.7f, 0.8f, 1.0f, 1.0f);

        // Toggle Switch Colors
        public Vector4 ToggleOffBgTopColor { get; set; } = new Vector4(0.14f, 0.14f, 0.16f, 1.0f);
        public Vector4 ToggleOffBgBottomColor { get; set; } = new Vector4(0.08f, 0.08f, 0.10f, 1.0f);
        public Vector4 ToggleOffBorderColor { get; set; } = new Vector4(0.28f, 0.28f, 0.32f, 1.0f);
        public Vector4 ToggleOnBgTopColor { get; set; } = new Vector4(0.22f, 0.42f, 0.78f, 1.0f);
        public Vector4 ToggleOnBgBottomColor { get; set; } = new Vector4(0.14f, 0.30f, 0.62f, 1.0f);
        public Vector4 ToggleOnBorderColor { get; set; } = new Vector4(0.35f, 0.55f, 0.95f, 1.0f);
        public Vector4 ToggleThumbColor { get; set; } = new Vector4(0.96f, 0.97f, 0.99f, 1.0f);
        public Vector4 ToggleThumbShadowColor { get; set; } = new Vector4(0.0f, 0.0f, 0.0f, 0.35f);
        public Vector4 ToggleHoverGlowColor { get; set; } = new Vector4(0.35f, 0.55f, 0.95f, 0.18f);

        // Slider Colors
        public Vector4 SliderTrackBgTopColor { get; set; } = new Vector4(0.10f, 0.10f, 0.12f, 1.0f);
        public Vector4 SliderTrackBgBottomColor { get; set; } = new Vector4(0.06f, 0.06f, 0.08f, 1.0f);
        public Vector4 SliderTrackBorderColor { get; set; } = new Vector4(0.22f, 0.22f, 0.26f, 1.0f);
        public Vector4 SliderFillTopColor { get; set; } = new Vector4(0.30f, 0.50f, 0.88f, 1.0f);
        public Vector4 SliderFillBottomColor { get; set; } = new Vector4(0.18f, 0.34f, 0.72f, 1.0f);
        public Vector4 SliderHandleTopColor { get; set; } = new Vector4(0.92f, 0.94f, 0.98f, 1.0f);
        public Vector4 SliderHandleBottomColor { get; set; } = new Vector4(0.72f, 0.76f, 0.84f, 1.0f);
        public Vector4 SliderHandleBorderColor { get; set; } = new Vector4(0.45f, 0.50f, 0.58f, 1.0f);
        public Vector4 SliderHandleHoverTopColor { get; set; } = new Vector4(0.98f, 0.99f, 1.0f, 1.0f);
        public Vector4 SliderHandleHoverBottomColor { get; set; } = new Vector4(0.82f, 0.86f, 0.94f, 1.0f);
        public Vector4 SliderHandleActiveBorderColor { get; set; } = new Vector4(0.35f, 0.55f, 0.95f, 1.0f);

        // Scrollbar Colors
        public Vector4 ScrollbarTrackTopColor { get; set; } = new Vector4(0.10f, 0.10f, 0.12f, 1.0f);
        public Vector4 ScrollbarTrackBottomColor { get; set; } = new Vector4(0.06f, 0.06f, 0.08f, 1.0f);
        public Vector4 ScrollbarTrackBorderColor { get; set; } = new Vector4(0.22f, 0.22f, 0.26f, 1.0f);
        public Vector4 ScrollbarThumbTopColor { get; set; } = new Vector4(0.42f, 0.44f, 0.48f, 0.72f);
        public Vector4 ScrollbarThumbBottomColor { get; set; } = new Vector4(0.28f, 0.30f, 0.34f, 0.72f);
        public Vector4 ScrollbarThumbHoverTopColor { get; set; } = new Vector4(0.58f, 0.62f, 0.68f, 0.92f);
        public Vector4 ScrollbarThumbHoverBottomColor { get; set; } = new Vector4(0.40f, 0.44f, 0.50f, 0.92f);
        public Vector4 ScrollbarThumbActiveTopColor { get; set; } = new Vector4(0.72f, 0.78f, 0.86f, 1.0f);
        public Vector4 ScrollbarThumbActiveBottomColor { get; set; } = new Vector4(0.48f, 0.54f, 0.64f, 1.0f);
        public Vector4 ScrollbarThumbBorderColor { get; set; } = new Vector4(0.55f, 0.58f, 0.64f, 0.55f);
        public Vector4 ScrollbarThumbActiveBorderColor { get; set; } = new Vector4(0.35f, 0.55f, 0.95f, 1.0f);
        public Vector4 ScrollbarThumbShadowColor { get; set; } = new Vector4(0.0f, 0.0f, 0.0f, 0.28f);

        // Checkbox Colors
        public Vector4 CheckboxBgTopColor { get; set; } = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);
        public Vector4 CheckboxBgBottomColor { get; set; } = new Vector4(0.08f, 0.08f, 0.10f, 1.0f);
        public Vector4 CheckboxBorderColor { get; set; } = new Vector4(0.30f, 0.30f, 0.34f, 1.0f);
        public Vector4 CheckboxHoverBorderColor { get; set; } = new Vector4(0.35f, 0.55f, 0.95f, 1.0f);
        public Vector4 CheckboxCheckedTopColor { get; set; } = new Vector4(0.24f, 0.44f, 0.82f, 1.0f);
        public Vector4 CheckboxCheckedBottomColor { get; set; } = new Vector4(0.16f, 0.30f, 0.66f, 1.0f);
        public Vector4 CheckboxCheckColor { get; set; } = new Vector4(0.98f, 0.99f, 1.0f, 1.0f);

        // Settings split panels (render settings, global settings content area)
        public Vector4 PanelContentBgColor { get; set; } = new Vector4(0.14f, 0.14f, 0.17f, 1.0f);

        // Category sidebar (left nav in settings dialogs)
        public Vector4 CategorySidebarIdleBgColor { get; set; } = new Vector4(0.12f, 0.12f, 0.15f, 1.0f);
        public Vector4 CategorySidebarHoverBgColor { get; set; } = new Vector4(0.20f, 0.20f, 0.25f, 1.0f);
        public Vector4 CategorySidebarSelectedBgColor { get; set; } = new Vector4(0.25f, 0.45f, 0.75f, 1.0f);
        public Vector4 CategorySidebarTextColor { get; set; } = Vector4.One;
        public Vector4 CategorySidebarSelectedTextColor { get; set; } = Vector4.One;
        public Vector4 CategorySidebarSeparatorColor { get; set; } = new Vector4(0.08f, 0.08f, 0.08f, 1.0f);

        // Secondary copy (hints, descriptions)
        public Vector4 HintTextColor { get; set; } = new Vector4(0.6f, 0.65f, 0.7f, 1.0f);

        // Content browser / editor tooltips (keep bg nearly opaque — glass BackgroundColor is too see-through)
        public Vector4 TooltipBgColor { get; set; } = new Vector4(0.10f, 0.11f, 0.14f, 0.98f);
        public Vector4 TooltipBorderColor { get; set; } = new Vector4(0.35f, 0.55f, 0.85f, 0.9f);
        public Vector4 TooltipTextColor { get; set; } = new Vector4(0.85f, 0.90f, 1.0f, 1.0f);
        public Vector4 TooltipNameBgColor { get; set; } = new Vector4(0.12f, 0.12f, 0.15f, 1.0f);
        public Vector4 TooltipNameBorderColor { get; set; } = new Vector4(0.5f, 0.5f, 0.5f, 1.0f);

        // Asset drop zones (HDR slot, etc.)
        public Vector4 DropZoneBgColor { get; set; } = new Vector4(0.16f, 0.17f, 0.20f, 0.95f);
        public Vector4 DropZoneHoverBgColor { get; set; } = new Vector4(0.22f, 0.40f, 0.55f, 0.95f);
        public Vector4 DropZoneBorderColor { get; set; } = new Vector4(0.45f, 0.48f, 0.55f, 1.0f);
        public Vector4 DropZoneHoverBorderColor { get; set; } = new Vector4(0.55f, 0.85f, 1.0f, 1.0f);
        public Vector4 DropZoneTextColor { get; set; } = Vector4.One;
        public Vector4 DropZoneMutedTextColor { get; set; } = new Vector4(0.65f, 0.68f, 0.75f, 1.0f);

        // Cinematic timeline
        public Vector4 TimelineBgColor { get; set; } = new Vector4(0.12f, 0.12f, 0.16f, 1.0f);
        public Vector4 TimelineSidebarBgColor { get; set; } = new Vector4(0.10f, 0.10f, 0.12f, 1.0f);
        public Vector4 TimelineTrackTopColor { get; set; } = new Vector4(0.18f, 0.18f, 0.22f, 1.0f);
        public Vector4 TimelineTrackBottomColor { get; set; } = new Vector4(0.14f, 0.14f, 0.18f, 1.0f);
        public Vector4 TimelineTrackSeparatorColor { get; set; } = new Vector4(1.0f, 1.0f, 1.0f, 0.10f);
        public Vector4 TimelineRulerTextColor { get; set; } = new Vector4(0.70f, 0.70f, 0.70f, 1.0f);
        public Vector4 TimelineMarqueeFillColor { get; set; } = new Vector4(0.35f, 0.55f, 0.95f, 0.22f);
        public Vector4 TimelineMarqueeBorderColor { get; set; } = new Vector4(0.45f, 0.70f, 1.0f, 0.95f);
        public Vector4 TimelineKeyframeFillColor { get; set; } = new Vector4(1.0f, 0.85f, 0.3f, 1.0f);
        public Vector4 TimelineKeyframeOutlineColor { get; set; } = new Vector4(0.05f, 0.05f, 0.07f, 0.95f);
        public Vector4 TimelinePlayheadColor { get; set; } = new Vector4(0.35f, 0.55f, 0.95f, 1.0f);
        public Vector4 TimelinePlayheadOutlineColor { get; set; } = new Vector4(0.05f, 0.05f, 0.07f, 0.95f);
        public Vector4 TimelineSidebarRowTopColor { get; set; } = new Vector4(0.20f, 0.20f, 0.23f, 1.0f);
        public Vector4 TimelineSidebarRowBottomColor { get; set; } = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);
        public Vector4 TimelineSidebarRowHoverTopColor { get; set; } = new Vector4(0.26f, 0.26f, 0.30f, 1.0f);
        public Vector4 TimelineSidebarRowHoverBottomColor { get; set; } = new Vector4(0.16f, 0.16f, 0.19f, 1.0f);
        public Vector4 TimelineSidebarRowSelectedOverlay { get; set; } = new Vector4(0.30f, 0.45f, 0.70f, 0.35f);
        public Vector4 TimelineSidebarTextColor { get; set; } = Vector4.One;
        public Vector4 TimelineSidebarSeparatorColor { get; set; } = new Vector4(0f, 0f, 0f, 0.35f);
        public Vector4 TimelineSidebarHighlightColor { get; set; } = new Vector4(1f, 1f, 1f, 0.06f);

        // Content Browser Colors
        public Vector4 ContentItemHoverBgTop { get; set; } = new Vector4(1.0f, 1.0f, 1.0f, 0.12f);
        public Vector4 ContentItemHoverBgBottom { get; set; } = new Vector4(1.0f, 1.0f, 1.0f, 0.02f);
        public Vector4 ContentItemHoverOutline { get; set; } = new Vector4(1.0f, 1.0f, 1.0f, 0.25f);
        public Vector4 ContentItemSelectedBgTop { get; set; } = new Vector4(0.35f, 0.50f, 0.75f, 0.6f);
        public Vector4 ContentItemSelectedBgBottom { get; set; } = new Vector4(0.20f, 0.30f, 0.50f, 0.4f);
        public Vector4 ContentItemSelectedOutline { get; set; } = new Vector4(0.40f, 0.65f, 1.00f, 0.7f);

        // General Input Colors (TextInput, NumberInput)
        public Vector4 InputBgColor { get; set; } = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);
        public Vector4 InputFocusedBgColor { get; set; } = new Vector4(0.18f, 0.22f, 0.26f, 1.0f);
        public Vector4 InputBorderColor { get; set; } = new Vector4(0.3f, 0.3f, 0.32f, 1.0f);
        public Vector4 InputSelectionColor { get; set; } = new Vector4(0.1f, 0.4f, 0.7f, 0.6f);
        public Vector4 InputCursorColor { get; set; } = Vector4.One;

        // EnumSelector Colors
        public Vector4 EnumBgColorTop { get; set; } = new Vector4(0.18f, 0.18f, 0.20f, 1.0f);
        public Vector4 EnumBgColorBottom { get; set; } = new Vector4(0.08f, 0.08f, 0.10f, 1.0f);
        public Vector4 EnumBorderColor { get; set; } = new Vector4(0.25f, 0.25f, 0.28f, 1.0f);
        public Vector4 EnumBorderHoverColor { get; set; } = new Vector4(0.35f, 0.55f, 0.95f, 1.0f);

        // Dropdown Colors
        public Vector4 DropdownBgColorTop { get; set; } = new Vector4(0.18f, 0.18f, 0.18f, 1.0f);
        public Vector4 DropdownBgColorBottom { get; set; } = new Vector4(0.10f, 0.10f, 0.10f, 1.0f);
        public Vector4 DropdownBorderColor { get; set; } = new Vector4(0.35f, 0.55f, 0.95f, 1.0f);
        public Vector4 DropdownHoverColor { get; set; } = new Vector4(0.35f, 0.55f, 0.95f, 0.4f);
        public Vector4 DropdownSelectionBarColor { get; set; } = new Vector4(0.35f, 0.55f, 0.95f, 1.0f);

        // Editor Hub (workspace launcher / home screen) Colors
        public Vector4 HubBgTopColor { get; set; } = new Vector4(0.07f, 0.08f, 0.11f, 1.0f);
        public Vector4 HubBgBottomColor { get; set; } = new Vector4(0.05f, 0.06f, 0.08f, 1.0f);
        public Vector4 HubOverlayColor { get; set; } = new Vector4(0.02f, 0.03f, 0.06f, 0.35f);
        public Vector4 HubSeparatorColor { get; set; } = new Vector4(0.22f, 0.24f, 0.28f, 0.55f);
        public Vector4 HubFooterBgColor { get; set; } = new Vector4(0.06f, 0.07f, 0.09f, 0.92f);
        public Vector4 HubSidebarDividerColor { get; set; } = new Vector4(0.18f, 0.20f, 0.24f, 0.5f);
        public Vector4 HubAccentColor { get; set; } = new Vector4(0.35f, 0.55f, 0.95f, 1.0f);
        public Vector4 HubTitleTextColor { get; set; } = new Vector4(0.95f, 0.96f, 0.98f, 1.0f);
        public Vector4 HubSubtitleTextColor { get; set; } = new Vector4(0.62f, 0.66f, 0.72f, 1.0f);
        public Vector4 HubProjectPathTextColor { get; set; } = new Vector4(0.65f, 0.68f, 0.74f, 1.0f);
        public Vector4 HubMutedTextColor { get; set; } = new Vector4(0.55f, 0.58f, 0.64f, 1.0f);

        public Vector4 HubSidebarSelectedBgColor { get; set; } = new Vector4(0.16f, 0.20f, 0.28f, 0.95f);
        public Vector4 HubSidebarHoverBgColor { get; set; } = new Vector4(0.12f, 0.14f, 0.18f, 0.85f);
        public Vector4 HubSidebarIdleBgColor { get; set; } = new Vector4(0.08f, 0.09f, 0.11f, 0.4f);
        public Vector4 HubSidebarSelectedTextColor { get; set; } = new Vector4(0.95f, 0.96f, 0.98f, 1.0f);
        public Vector4 HubSidebarTextColor { get; set; } = new Vector4(0.72f, 0.75f, 0.80f, 0.95f);

        public Vector4 HubSectionHeaderTextColor { get; set; } = new Vector4(0.52f, 0.56f, 0.62f, 0.95f);

        public Vector4 HubCardTopColor { get; set; } = new Vector4(0.14f, 0.15f, 0.18f, 0.98f);
        public Vector4 HubCardBottomColor { get; set; } = new Vector4(0.10f, 0.11f, 0.13f, 0.98f);
        public Vector4 HubCardHoverTopColor { get; set; } = new Vector4(0.18f, 0.20f, 0.26f, 0.98f);
        public Vector4 HubCardHoverBottomColor { get; set; } = new Vector4(0.13f, 0.15f, 0.19f, 0.98f);
        public Vector4 HubCardBorderColor { get; set; } = new Vector4(0.28f, 0.30f, 0.34f, 0.9f);
        public Vector4 HubCardTitleTextColor { get; set; } = Vector4.One;
        public Vector4 HubCardDescTextColor { get; set; } = new Vector4(0.72f, 0.75f, 0.80f, 0.95f);

        // VirtualReader document surface only. Editor chrome above is unchanged.
        public Vector4 DocPageBgColor { get; set; } = new Vector4(0.14f, 0.14f, 0.16f, 1.0f);
        public Vector4 DocIndexBgColor { get; set; } = new Vector4(0.10f, 0.10f, 0.12f, 1.0f);
        public Vector4 DocIndexHeaderBgColor { get; set; } = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);
        public Vector4 DocIndexHoverBgColor { get; set; } = new Vector4(1.0f, 1.0f, 1.0f, 0.06f);
        public Vector4 DocIndexSelectedBgColor { get; set; } = new Vector4(0.22f, 0.28f, 0.40f, 1.0f);
        public Vector4 DocIndexAccentColor { get; set; } = new Vector4(0.40f, 0.70f, 1.0f, 1.0f);
        public Vector4 DocTextColor { get; set; } = Vector4.One;
        public Vector4 DocMutedTextColor { get; set; } = new Vector4(0.70f, 0.70f, 0.75f, 1.0f);
        public Vector4 DocLinkColor { get; set; } = new Vector4(0.40f, 0.70f, 1.0f, 1.0f);
        public Vector4 DocCodeTextColor { get; set; } = new Vector4(0.78f, 0.86f, 0.52f, 1.0f);
        public Vector4 DocCodeBgColor { get; set; } = new Vector4(0.08f, 0.08f, 0.10f, 1.0f);
        public Vector4 DocQuoteBgColor { get; set; } = new Vector4(0.18f, 0.18f, 0.22f, 1.0f);
        public Vector4 DocQuoteBarColor { get; set; } = new Vector4(0.40f, 0.70f, 1.0f, 1.0f);
        public Vector4 DocQuoteTextColor { get; set; } = new Vector4(0.85f, 0.85f, 0.90f, 1.0f);
        public Vector4 DocCalloutInfoBgColor { get; set; } = new Vector4(0.14f, 0.22f, 0.32f, 1.0f);
        public Vector4 DocCalloutWarningBgColor { get; set; } = new Vector4(0.35f, 0.18f, 0.12f, 1.0f);
        public Vector4 DocCalloutSuccessBgColor { get; set; } = new Vector4(0.12f, 0.28f, 0.16f, 1.0f);
        public Vector4 DocCalloutTextColor { get; set; } = Vector4.One;
        public Vector4 DocTableHeaderBgColor { get; set; } = new Vector4(0.22f, 0.28f, 0.42f, 1.0f);
        public Vector4 DocTableAltRowBgColor { get; set; } = new Vector4(1.0f, 1.0f, 1.0f, 0.04f);
        public Vector4 DocTableTextColor { get; set; } = Vector4.One;
        public Vector4 DocTableBorderColor { get; set; } = new Vector4(0.32f, 0.32f, 0.36f, 1.0f);
        public Vector4 DocListBulletColor { get; set; } = new Vector4(0.70f, 0.70f, 0.75f, 1.0f);
        public Vector4 DocRuleColor { get; set; } = new Vector4(0.32f, 0.32f, 0.36f, 1.0f);
        public Vector4 DocBorderColor { get; set; } = new Vector4(0.32f, 0.32f, 0.36f, 1.0f);
        public Vector4 DocImagePlaceholderBgColor { get; set; } = new Vector4(0.10f, 0.10f, 0.12f, 1.0f);

        /// <summary>
        /// Fills VirtualReader document colors from a page background, body text, and accent.
        /// Does not modify editor chrome properties.
        /// </summary>
        public void SetReaderDocumentPalette(Vector4 pageBg, Vector4 text, Vector4 accent)
        {
            pageBg = Opaque(pageBg);
            text = Opaque(text);
            accent = Opaque(accent);
            bool light = Luma(pageBg) >= 0.55f;

            Vector4 muted = Mix(text, pageBg, 0.40f);
            Vector4 link = light ? Mix(accent, text, 0.28f) : accent;
            Vector4 codeBg = light ? Darken(pageBg, 0.07f) : Lighten(pageBg, 0.07f);
            Vector4 codeText = light
                ? new Vector4(0.10f, 0.42f, 0.28f, 1f)
                : Mix(text, new Vector4(0.55f, 0.90f, 0.40f, 1f), 0.40f);
            Vector4 quoteBg = codeBg;
            Vector4 infoBg = light
                ? Mix(pageBg, new Vector4(0.20f, 0.45f, 0.80f, 1f), 0.16f)
                : new Vector4(0.14f, 0.22f, 0.32f, 1f);
            Vector4 warnBg = light
                ? Mix(pageBg, new Vector4(0.85f, 0.40f, 0.10f, 1f), 0.16f)
                : new Vector4(0.35f, 0.18f, 0.12f, 1f);
            Vector4 okBg = light
                ? Mix(pageBg, new Vector4(0.12f, 0.55f, 0.28f, 1f), 0.16f)
                : new Vector4(0.12f, 0.28f, 0.16f, 1f);
            Vector4 indexBg = light ? Darken(pageBg, 0.05f) : Darken(pageBg, 0.035f);
            Vector4 headerBg = light ? Darken(indexBg, 0.04f) : Lighten(indexBg, 0.05f);
            Vector4 hover = light ? Darken(indexBg, 0.08f) : Lighten(indexBg, 0.10f);
            Vector4 selected = Mix(indexBg, link, light ? 0.22f : 0.32f);
            Vector4 border = light ? Darken(pageBg, 0.22f) : Lighten(pageBg, 0.20f);
            Vector4 tableHeader = light ? Darken(pageBg, 0.10f) : Lighten(pageBg, 0.10f);
            Vector4 tableAlt = light ? Darken(pageBg, 0.035f) : Lighten(pageBg, 0.045f);

            DocPageBgColor = pageBg;
            DocIndexBgColor = indexBg;
            DocIndexHeaderBgColor = headerBg;
            DocIndexHoverBgColor = hover;
            DocIndexSelectedBgColor = selected;
            DocIndexAccentColor = link;
            DocTextColor = text;
            DocMutedTextColor = muted;
            DocLinkColor = link;
            DocCodeTextColor = codeText;
            DocCodeBgColor = codeBg;
            DocQuoteBgColor = quoteBg;
            DocQuoteBarColor = link;
            DocQuoteTextColor = muted;
            DocCalloutInfoBgColor = infoBg;
            DocCalloutWarningBgColor = warnBg;
            DocCalloutSuccessBgColor = okBg;
            DocCalloutTextColor = text;
            DocTableHeaderBgColor = tableHeader;
            DocTableAltRowBgColor = tableAlt;
            DocTableTextColor = text;
            DocTableBorderColor = border;
            DocListBulletColor = muted;
            DocRuleColor = border;
            DocBorderColor = border;
            DocImagePlaceholderBgColor = codeBg;
        }

        private static float Luma(Vector4 c) => 0.2126f * c.X + 0.7152f * c.Y + 0.0722f * c.Z;

        private static Vector4 Opaque(Vector4 c) => new Vector4(c.X, c.Y, c.Z, 1f);

        private static Vector4 Mix(Vector4 a, Vector4 b, float t)
        {
            t = Math.Clamp(t, 0f, 1f);
            return new Vector4(
                a.X + (b.X - a.X) * t,
                a.Y + (b.Y - a.Y) * t,
                a.Z + (b.Z - a.Z) * t,
                1f);
        }

        private static Vector4 Darken(Vector4 c, float amount) => Mix(c, new Vector4(0f, 0f, 0f, 1f), amount);

        private static Vector4 Lighten(Vector4 c, float amount) => Mix(c, Vector4.One, amount);

        // Legacy Fields
        public Vector4 ButtonColor { get; set; } = new Vector4(0.5f, 0.5f, 0.5f, 1.0f);
        public Vector4 ButtonHoverColor { get; set; } = new Vector4(0.7f, 0.7f, 0.7f, 1.0f);
        public Tex2D? ButtonMid { get; set; }
        public Tex2D? ButtonMidHover { get; set; }
    }
}

using OpenTK.Mathematics;
using Virtual3D.Draw;

namespace Virtual3D.UI
{
    public class UITheme
    {
        public string Name { get; set; } = "Base";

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
        public Vector4 TabGroupBgColor { get; set; } = new Vector4(0.12f, 0.12f, 0.15f, 1.0f);
        public Vector4 TabBarBgColorTop { get; set; } = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);
        public Vector4 TabBarBgColorBottom { get; set; } = new Vector4(0.06f, 0.06f, 0.08f, 1.0f);
        public Vector4 TabBarSeparatorColor { get; set; } = new Vector4(0.2f, 0.2f, 0.25f, 1.0f);

        // Splitter Colors
        public Vector4 SplitterColor { get; set; } = new Vector4(0.3f, 0.3f, 0.3f, 1.0f);
        public Vector4 SplitterHoverColor { get; set; } = new Vector4(0.5f, 0.7f, 1.0f, 1.0f);

        // ToolBar Colors
        public Vector4 ToolBarBgColorTop { get; set; } = new Vector4(0.12f, 0.12f, 0.12f, 1.0f);
        public Vector4 ToolBarBgColorBottom { get; set; } = new Vector4(0.12f, 0.12f, 0.12f, 1.0f);
        public Vector4 ToolBarBorderColor { get; set; } = new Vector4(0.24f, 0.24f, 0.26f, 1.0f);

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
        public Vector4 PropRowLabelBgColor { get; set; } = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);
        public Vector4 PropRowValueBgColor { get; set; } = new Vector4(0.18f, 0.18f, 0.20f, 1.0f);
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

        // Content browser / editor tooltips
        public Vector4 TooltipBgColor { get; set; } = new Vector4(0.10f, 0.11f, 0.14f, 0.96f);
        public Vector4 TooltipBorderColor { get; set; } = new Vector4(0.35f, 0.55f, 0.85f, 0.7f);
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

        // Legacy Fields
        public Vector4 ButtonColor { get; set; } = new Vector4(0.5f, 0.5f, 0.5f, 1.0f);
        public Vector4 ButtonHoverColor { get; set; } = new Vector4(0.7f, 0.7f, 0.7f, 1.0f);
        public Tex2D? ButtonMid { get; set; }
        public Tex2D? ButtonMidHover { get; set; }
    }
}

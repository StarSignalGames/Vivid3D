using OpenTK.Mathematics;

namespace Virtual3D.UI
{
    public class ThemeLight : UITheme
    {
        public ThemeLight()
        {
            Name = "Light";
            TextColor = new Vector4(0.12f, 0.12f, 0.14f, 1.0f); // Sleek slate grey/black text
            TreeViewTextColor = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);
            BackgroundColor = new Vector4(0.96f, 0.96f, 0.96f, 0.35f);
            TreeBright = new Vector4(0.98f, 0.98f, 0.98f, 1.0f);
            TreeDark = new Vector4(0.92f, 0.92f, 0.94f, 1.0f);
            CornerRadius = 8.0f;

            // IButton Light Colors
            ButtonNormalTopColor = new Vector4(0.92f, 0.92f, 0.94f, 1.0f);
            ButtonNormalBottomColor = new Vector4(0.86f, 0.86f, 0.88f, 1.0f);
            ButtonNormalBorderColor = new Vector4(0.70f, 0.70f, 0.72f, 1.0f);
            ButtonNormalHighlightOpacity = 0.05f;

            ButtonHoverTopColor = new Vector4(0.96f, 0.96f, 0.98f, 1.0f);
            ButtonHoverBottomColor = new Vector4(0.90f, 0.90f, 0.92f, 1.0f);
            ButtonHoverBorderColor = new Vector4(0.60f, 0.60f, 0.62f, 1.0f);
            ButtonHoverHighlightOpacity = 0.10f;

            ButtonPressedTopColor = new Vector4(0.80f, 0.80f, 0.82f, 1.0f);
            ButtonPressedBottomColor = new Vector4(0.76f, 0.76f, 0.78f, 1.0f);
            ButtonPressedBorderColor = new Vector4(0.35f, 0.55f, 0.95f, 1.0f);
            ButtonPressedHighlightOpacity = 0.0f;

            ButtonSelectedBorderColor = new Vector4(0.2f, 0.4f, 0.8f, 1.0f);
            ButtonCornerRadius = 5.0f;
            ButtonTextColor = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);
            // Mid slate for filled glyphs (0.12 reads as black on white silhouettes).
            ButtonIconColor = new Vector4(0.40f, 0.42f, 0.46f, 1.0f);
            SelectedTextColor = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);

            // Icon / nav button Light Colors (slate surface + white icon for visibility)
            IconButtonBgTopColor = new Vector4(0.52f, 0.58f, 0.66f, 1.0f);
            IconButtonBgBottomColor = new Vector4(0.40f, 0.46f, 0.54f, 1.0f);
            IconButtonBorderColor = new Vector4(0.34f, 0.40f, 0.48f, 1.0f);
            IconButtonHoverBgTopColor = new Vector4(0.40f, 0.55f, 0.85f, 1.0f);
            IconButtonHoverBgBottomColor = new Vector4(0.30f, 0.45f, 0.78f, 1.0f);
            IconButtonHoverBorderColor = new Vector4(0.35f, 0.55f, 0.95f, 1.0f);
            IconButtonIconColor = Vector4.One;

            // Drag preview Light Colors (light panel, dark text, dark tile to frame icons)
            DragPreviewBgTopColor = new Vector4(0.95f, 0.95f, 0.97f, 0.97f);
            DragPreviewBgBottomColor = new Vector4(0.88f, 0.88f, 0.90f, 0.97f);
            DragPreviewBorderColor = new Vector4(0.35f, 0.55f, 0.95f, 0.9f);
            DragPreviewIconPlateColor = new Vector4(0.22f, 0.24f, 0.30f, 0.30f);
            DragPreviewTextColor = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);

            // IWindow Light Colors
            WindowBgColorTop = new Vector4(0.95f, 0.95f, 0.96f, 0.98f);
            WindowBgColorBottom = new Vector4(0.90f, 0.90f, 0.92f, 0.98f);
            WindowTitleBarColorTop = new Vector4(0.92f, 0.92f, 0.94f, 1.0f);
            WindowTitleBarColorBottom = new Vector4(0.85f, 0.85f, 0.87f, 1.0f);
            WindowBorderColor = new Vector4(0.75f, 0.75f, 0.78f, 1.0f);
            WindowTitleTextColor = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);

            // Tab Light Colors
            TabActiveTopColor = new Vector4(0.95f, 0.95f, 0.96f, 1.0f);
            TabActiveBottomColor = new Vector4(0.90f, 0.90f, 0.92f, 1.0f);
            TabInactiveTopColor = new Vector4(0.86f, 0.86f, 0.88f, 0.8f);
            TabInactiveBottomColor = new Vector4(0.80f, 0.80f, 0.82f, 0.8f);
            TabActiveHeaderLineColor = new Vector4(0.35f, 0.55f, 0.95f, 1.0f);
            TabActiveTextColor = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);
            TabInactiveTextColor = new Vector4(0.45f, 0.45f, 0.47f, 1.0f);

            // Tab Group and Bar Light Colors
            TabGroupBgColor = new Vector4(0.88f, 0.88f, 0.90f, 1.0f);
            TabBarBgColorTop = new Vector4(0.88f, 0.88f, 0.90f, 1.0f);
            TabBarBgColorBottom = new Vector4(0.84f, 0.84f, 0.86f, 1.0f);
            TabBarSeparatorColor = new Vector4(0.75f, 0.75f, 0.78f, 1.0f);

            // Splitter Light Colors
            SplitterColor = new Vector4(0.75f, 0.75f, 0.78f, 1.0f);
            SplitterHoverColor = new Vector4(0.35f, 0.55f, 0.95f, 1.0f);

            // ToolBar Light Colors
            ToolBarBgColorTop = new Vector4(0.92f, 0.92f, 0.94f, 1.0f);
            ToolBarBgColorBottom = new Vector4(0.88f, 0.88f, 0.90f, 1.0f);
            ToolBarBorderColor = new Vector4(0.78f, 0.78f, 0.80f, 1.0f);
            // Derived from ButtonNormal — inset grey plate over light toolbar
            ControlGroupBgColorTop = new Vector4(0.86f, 0.86f, 0.89f, 1.0f);
            ControlGroupBgColorBottom = new Vector4(0.68f, 0.68f, 0.72f, 1.0f);
            ControlGroupBorderColor = new Vector4(0.50f, 0.50f, 0.54f, 1.0f);
            ControlGroupTopHighlightOpacity = 0.45f;

            // Menu Light Colors
            MenuBgColor = new Vector4(0.95f, 0.95f, 0.97f, 1.0f);
            MenuBorderColor = new Vector4(0.78f, 0.78f, 0.80f, 1.0f);
            MenuHoverBgColor = new Vector4(0.85f, 0.85f, 0.87f, 1.0f);
            MenuSeparatorColor = new Vector4(0.85f, 0.85f, 0.87f, 1.0f);
            PanelSeparatorColor = new Vector4(0.52f, 0.54f, 0.58f, 0.88f);
            PanelSeparatorShadowColor = new Vector4(0.0f, 0.0f, 0.0f, 0.14f);

            // SearchBar Light Colors
            SearchBarBgColor = new Vector4(0.96f, 0.96f, 0.98f, 1.0f);
            SearchBarFocusedBgColor = new Vector4(1.0f, 1.0f, 1.0f, 1.0f);
            SearchBarBorderColor = new Vector4(0.70f, 0.70f, 0.72f, 1.0f);
            SearchBarSelectionColor = new Vector4(0.2f, 0.55f, 0.85f, 0.2f);
            SearchBarCursorColor = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);
            SearchBarTextColor = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);
            SearchBarPlaceholderColor = new Vector4(0.55f, 0.55f, 0.57f, 1.0f);

            // Properties Editor Light Colors
            PropHeaderNormalColor = new Vector4(0.85f, 0.85f, 0.87f, 1.0f);
            PropHeaderHoverColor = new Vector4(0.80f, 0.80f, 0.82f, 1.0f);
            PropHeaderTextColor = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);
            PropRowLabelBgColor = new Vector4(0.92f, 0.92f, 0.94f, 1.0f);
            PropRowValueBgColor = new Vector4(0.96f, 0.96f, 0.98f, 1.0f);
            PropListHeaderTextColor = new Vector4(0.20f, 0.40f, 0.80f, 1.0f);

            // Content Browser Light Colors
            ContentItemHoverBgTop = new Vector4(0.0f, 0.0f, 0.0f, 0.05f);
            ContentItemHoverBgBottom = new Vector4(0.0f, 0.0f, 0.0f, 0.02f);
            ContentItemHoverOutline = new Vector4(0.0f, 0.0f, 0.0f, 0.15f);
            ContentItemSelectedBgTop = new Vector4(0.35f, 0.55f, 0.85f, 0.3f);
            ContentItemSelectedBgBottom = new Vector4(0.20f, 0.40f, 0.70f, 0.2f);
            ContentItemSelectedOutline = new Vector4(0.35f, 0.55f, 0.85f, 0.6f);

            // General Input Light Colors
            InputBgColor = new Vector4(0.96f, 0.96f, 0.98f, 1.0f);
            InputFocusedBgColor = new Vector4(1.0f, 1.0f, 1.0f, 1.0f);
            InputBorderColor = new Vector4(0.70f, 0.70f, 0.72f, 1.0f);
            InputSelectionColor = new Vector4(0.2f, 0.55f, 0.85f, 0.2f);
            InputCursorColor = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);

            // EnumSelector Light Colors
            EnumBgColorTop = new Vector4(0.94f, 0.94f, 0.96f, 1.0f);
            EnumBgColorBottom = new Vector4(0.88f, 0.88f, 0.90f, 1.0f);
            EnumBorderColor = new Vector4(0.70f, 0.70f, 0.72f, 1.0f);
            EnumBorderHoverColor = new Vector4(0.35f, 0.55f, 0.95f, 1.0f);

            // Dropdown Light Colors
            DropdownBgColorTop = new Vector4(0.96f, 0.96f, 0.98f, 1.0f);
            DropdownBgColorBottom = new Vector4(0.90f, 0.90f, 0.92f, 1.0f);
            DropdownBorderColor = new Vector4(0.70f, 0.70f, 0.72f, 1.0f);
            DropdownHoverColor = new Vector4(0.35f, 0.55f, 0.95f, 0.15f);
            DropdownSelectionBarColor = new Vector4(0.35f, 0.55f, 0.95f, 1.0f);

            ScrollbarTrackTopColor = new Vector4(0.90f, 0.90f, 0.92f, 1.0f);
            ScrollbarTrackBottomColor = new Vector4(0.84f, 0.84f, 0.86f, 1.0f);
            ScrollbarTrackBorderColor = new Vector4(0.72f, 0.74f, 0.78f, 1.0f);
            ScrollbarThumbTopColor = new Vector4(0.78f, 0.80f, 0.84f, 0.70f);
            ScrollbarThumbBottomColor = new Vector4(0.62f, 0.64f, 0.68f, 0.70f);
            ScrollbarThumbHoverTopColor = new Vector4(0.88f, 0.90f, 0.94f, 0.92f);
            ScrollbarThumbHoverBottomColor = new Vector4(0.70f, 0.72f, 0.78f, 0.92f);
            ScrollbarThumbActiveTopColor = new Vector4(0.94f, 0.96f, 1.0f, 1.0f);
            ScrollbarThumbActiveBottomColor = new Vector4(0.72f, 0.78f, 0.88f, 1.0f);
            ScrollbarThumbBorderColor = new Vector4(0.58f, 0.60f, 0.66f, 0.55f);
            ScrollbarThumbActiveBorderColor = new Vector4(0.35f, 0.55f, 0.95f, 1.0f);
            ScrollbarThumbShadowColor = new Vector4(0.0f, 0.0f, 0.0f, 0.12f);

            // Editor Hub Light Colors
            HubBgTopColor = new Vector4(0.94f, 0.94f, 0.96f, 1.0f);
            HubBgBottomColor = new Vector4(0.88f, 0.88f, 0.90f, 1.0f);
            HubOverlayColor = new Vector4(0.0f, 0.0f, 0.0f, 0.03f);
            HubSeparatorColor = new Vector4(0.70f, 0.70f, 0.74f, 0.6f);
            HubFooterBgColor = new Vector4(0.90f, 0.90f, 0.92f, 0.95f);
            HubSidebarDividerColor = new Vector4(0.72f, 0.74f, 0.78f, 0.6f);
            HubAccentColor = new Vector4(0.35f, 0.55f, 0.95f, 1.0f);
            HubTitleTextColor = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);
            HubSubtitleTextColor = new Vector4(0.40f, 0.42f, 0.46f, 1.0f);
            HubProjectPathTextColor = new Vector4(0.40f, 0.42f, 0.46f, 1.0f);
            HubMutedTextColor = new Vector4(0.45f, 0.47f, 0.51f, 1.0f);
            HubSidebarSelectedBgColor = new Vector4(0.80f, 0.86f, 0.96f, 0.95f);
            HubSidebarHoverBgColor = new Vector4(0.88f, 0.88f, 0.92f, 0.85f);
            HubSidebarIdleBgColor = new Vector4(0.92f, 0.92f, 0.94f, 0.4f);
            HubSidebarSelectedTextColor = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);
            HubSidebarTextColor = new Vector4(0.35f, 0.37f, 0.41f, 0.95f);
            HubSectionHeaderTextColor = new Vector4(0.45f, 0.47f, 0.52f, 0.95f);
            HubCardTopColor = new Vector4(0.96f, 0.96f, 0.98f, 0.98f);
            HubCardBottomColor = new Vector4(0.90f, 0.90f, 0.92f, 0.98f);
            HubCardHoverTopColor = new Vector4(1.0f, 1.0f, 1.0f, 0.98f);
            HubCardHoverBottomColor = new Vector4(0.93f, 0.93f, 0.96f, 0.98f);
            HubCardBorderColor = new Vector4(0.72f, 0.72f, 0.76f, 0.9f);
            HubCardTitleTextColor = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);
            HubCardDescTextColor = new Vector4(0.40f, 0.42f, 0.46f, 0.95f);

            PanelContentBgColor = PropRowValueBgColor;
            CategorySidebarIdleBgColor = HubSidebarIdleBgColor;
            CategorySidebarHoverBgColor = HubSidebarHoverBgColor;
            CategorySidebarSelectedBgColor = HubSidebarSelectedBgColor;
            CategorySidebarTextColor = HubSidebarTextColor;
            CategorySidebarSelectedTextColor = HubSidebarSelectedTextColor;
            CategorySidebarSeparatorColor = new Vector4(0.52f, 0.54f, 0.58f, 0.55f);
            HintTextColor = HubMutedTextColor;
            TooltipBgColor = new Vector4(0.99f, 0.99f, 1.0f, 0.98f);
            TooltipBorderColor = TabActiveHeaderLineColor;
            TooltipTextColor = TextColor;
            TooltipNameBgColor = DropdownBgColorTop;
            TooltipNameBorderColor = EnumBorderColor;
            DropZoneBgColor = InputBgColor;
            DropZoneHoverBgColor = new Vector4(0.92f, 0.94f, 0.98f, 0.98f);
            DropZoneBorderColor = InputBorderColor;
            DropZoneHoverBorderColor = TabActiveHeaderLineColor;
            DropZoneTextColor = TextColor;
            DropZoneMutedTextColor = HubMutedTextColor;
            TimelineBgColor = WindowBgColorBottom;
            TimelineSidebarBgColor = TabInactiveBottomColor;
            TimelineTrackTopColor = new Vector4(0.90f, 0.90f, 0.92f, 1f);
            TimelineTrackBottomColor = new Vector4(0.84f, 0.84f, 0.86f, 1f);
            TimelineTrackSeparatorColor = new Vector4(0.35f, 0.55f, 0.95f, 0.12f);
            TimelineRulerTextColor = TextColor;
            TimelineMarqueeFillColor = new Vector4(0.20f, 0.45f, 0.90f, 0.28f);
            TimelineMarqueeBorderColor = new Vector4(0.15f, 0.40f, 0.85f, 1.0f);
            TimelineKeyframeFillColor = new Vector4(0.95f, 0.72f, 0.12f, 1f);
            TimelineKeyframeOutlineColor = new Vector4(0.12f, 0.12f, 0.14f, 0.95f);
            TimelinePlayheadColor = TabActiveHeaderLineColor;
            TimelinePlayheadOutlineColor = new Vector4(0.12f, 0.12f, 0.14f, 0.95f);
            TimelineSidebarRowTopColor = new Vector4(0.92f, 0.92f, 0.94f, 1f);
            TimelineSidebarRowBottomColor = new Vector4(0.84f, 0.84f, 0.86f, 1f);
            TimelineSidebarRowHoverTopColor = new Vector4(0.88f, 0.90f, 0.96f, 1f);
            TimelineSidebarRowHoverBottomColor = new Vector4(0.80f, 0.84f, 0.92f, 1f);
            TimelineSidebarRowSelectedOverlay = new Vector4(0.35f, 0.55f, 0.95f, 0.22f);
            TimelineSidebarTextColor = TextColor;
            TimelineSidebarSeparatorColor = new Vector4(0.55f, 0.55f, 0.58f, 0.55f);
            TimelineSidebarHighlightColor = new Vector4(1f, 1f, 1f, 0.45f);

            // Legacy values
            ButtonColor = new Vector4(0.92f, 0.92f, 0.94f, 1.0f);
            ButtonHoverColor = new Vector4(0.96f, 0.96f, 0.98f, 1.0f);

            SetReaderDocumentPalette(
                new Vector4(WindowBgColorTop.X, WindowBgColorTop.Y, WindowBgColorTop.Z, 1f),
                TextColor,
                TabActiveHeaderLineColor);
        }
    }
}

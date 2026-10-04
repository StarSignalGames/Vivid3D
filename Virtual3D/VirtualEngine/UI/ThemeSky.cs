using OpenTK.Mathematics;

namespace Virtual3D.UI
{
    public class ThemeSky : UITheme
    {
        public ThemeSky()
        {
            Name = "Sky";
            TextColor = new Vector4(0.05f, 0.15f, 0.25f, 1.0f); // Deep slate blue text
            TreeViewTextColor = new Vector4(0.05f, 0.15f, 0.25f, 1.0f);
            BackgroundColor = new Vector4(0.85f, 0.93f, 0.98f, 0.95f); // Very light sky blue
            TreeBright = new Vector4(0.9f, 0.95f, 0.98f, 1.0f);
            TreeDark = new Vector4(0.82f, 0.9f, 0.96f, 1.0f);
            CornerRadius = 6.0f;

            // IButton Sky Colors
            ButtonNormalTopColor = new Vector4(0.65f, 0.82f, 0.95f, 1.0f); // Soft sky blue
            ButtonNormalBottomColor = new Vector4(0.45f, 0.68f, 0.85f, 1.0f); // Medium blue
            ButtonNormalBorderColor = new Vector4(0.55f, 0.76f, 0.9f, 1.0f);
            ButtonNormalHighlightOpacity = 0.15f;

            ButtonHoverTopColor = new Vector4(0.75f, 0.88f, 1.0f, 1.0f); // Bright sky highlight
            ButtonHoverBottomColor = new Vector4(0.55f, 0.78f, 0.95f, 1.0f);
            ButtonHoverBorderColor = new Vector4(0.65f, 0.86f, 1.0f, 1.0f);
            ButtonHoverHighlightOpacity = 0.25f;

            ButtonPressedTopColor = new Vector4(0.35f, 0.55f, 0.75f, 1.0f); // Pressed darker blue
            ButtonPressedBottomColor = new Vector4(0.25f, 0.45f, 0.65f, 1.0f);
            ButtonPressedBorderColor = new Vector4(0.45f, 0.65f, 0.85f, 1.0f);
            ButtonPressedHighlightOpacity = 0.0f;

            ButtonSelectedBorderColor = new Vector4(0.2f, 0.55f, 0.85f, 1.0f);
            ButtonCornerRadius = 4.0f;
            ButtonTextColor = new Vector4(0.05f, 0.15f, 0.25f, 1.0f); // Deep slate blue button text
            ButtonIconColor = new Vector4(0.28f, 0.40f, 0.52f, 1.0f);
            SelectedTextColor = new Vector4(1.0f, 1.0f, 1.0f, 1.0f); // White text when hovered/selected over darker highlights

            // Icon / nav button Sky Colors (deeper sky surface + white icon for visibility)
            IconButtonBgTopColor = new Vector4(0.40f, 0.62f, 0.82f, 1.0f);
            IconButtonBgBottomColor = new Vector4(0.26f, 0.50f, 0.72f, 1.0f);
            IconButtonBorderColor = new Vector4(0.30f, 0.52f, 0.74f, 1.0f);
            IconButtonHoverBgTopColor = new Vector4(0.30f, 0.60f, 0.88f, 1.0f);
            IconButtonHoverBgBottomColor = new Vector4(0.18f, 0.48f, 0.78f, 1.0f);
            IconButtonHoverBorderColor = new Vector4(0.2f, 0.55f, 0.85f, 1.0f);
            IconButtonIconColor = Vector4.One;

            // Drag preview Sky Colors (pale sky panel, deep slate text)
            DragPreviewBgTopColor = new Vector4(0.88f, 0.94f, 0.98f, 0.97f);
            DragPreviewBgBottomColor = new Vector4(0.74f, 0.85f, 0.94f, 0.97f);
            DragPreviewBorderColor = new Vector4(0.2f, 0.55f, 0.85f, 0.9f);
            DragPreviewIconPlateColor = new Vector4(0.10f, 0.25f, 0.40f, 0.30f);
            DragPreviewTextColor = new Vector4(0.05f, 0.15f, 0.25f, 1.0f);

            // IWindow Sky Colors
            WindowBgColorTop = new Vector4(0.88f, 0.94f, 0.98f, 0.98f);
            WindowBgColorBottom = new Vector4(0.75f, 0.85f, 0.94f, 0.98f);
            WindowTitleBarColorTop = new Vector4(0.6f, 0.78f, 0.92f, 1.0f);
            WindowTitleBarColorBottom = new Vector4(0.45f, 0.65f, 0.82f, 1.0f);
            WindowBorderColor = new Vector4(0.5f, 0.7f, 0.88f, 1.0f);
            WindowTitleTextColor = new Vector4(0.05f, 0.15f, 0.25f, 1.0f);

            // Tab Sky Colors
            TabActiveTopColor = new Vector4(0.68f, 0.82f, 0.95f, 1.0f);
            TabActiveBottomColor = new Vector4(0.5f, 0.7f, 0.88f, 1.0f);
            TabInactiveTopColor = new Vector4(0.85f, 0.9f, 0.95f, 0.8f);
            TabInactiveBottomColor = new Vector4(0.78f, 0.84f, 0.9f, 0.8f);
            TabActiveHeaderLineColor = new Vector4(0.2f, 0.55f, 0.85f, 1.0f);
            TabActiveTextColor = new Vector4(0.05f, 0.15f, 0.25f, 1.0f);
            TabInactiveTextColor = new Vector4(0.35f, 0.45f, 0.55f, 1.0f);

            // Tab Group and Bar Sky Colors
            TabGroupBgColor = new Vector4(0.78f, 0.84f, 0.9f, 1.0f);
            TabBarBgColorTop = new Vector4(0.85f, 0.9f, 0.95f, 1.0f);
            TabBarBgColorBottom = new Vector4(0.75f, 0.82f, 0.88f, 1.0f);
            TabBarSeparatorColor = new Vector4(0.6f, 0.75f, 0.88f, 1.0f);

            // Splitter Sky Colors
            SplitterColor = new Vector4(0.55f, 0.7f, 0.85f, 1.0f);
            SplitterHoverColor = new Vector4(0.2f, 0.55f, 0.85f, 1.0f);

            // ToolBar Sky Colors
            ToolBarBgColorTop = new Vector4(0.85f, 0.92f, 0.97f, 1.0f);
            ToolBarBgColorBottom = new Vector4(0.75f, 0.84f, 0.92f, 1.0f);
            ToolBarBorderColor = new Vector4(0.6f, 0.72f, 0.84f, 1.0f);
            // Derived from ButtonNormal sky blues
            ControlGroupBgColorTop = new Vector4(0.68f, 0.84f, 0.96f, 1.0f);
            ControlGroupBgColorBottom = new Vector4(0.38f, 0.58f, 0.78f, 1.0f);
            ControlGroupBorderColor = new Vector4(0.30f, 0.50f, 0.70f, 1.0f);
            ControlGroupTopHighlightOpacity = 0.40f;

            // Menu Sky Colors
            MenuBgColor = new Vector4(0.88f, 0.94f, 0.98f, 1.0f);
            MenuBorderColor = new Vector4(0.6f, 0.72f, 0.84f, 1.0f);
            MenuHoverBgColor = new Vector4(0.5f, 0.72f, 0.92f, 1.0f);
            MenuSeparatorColor = new Vector4(0.75f, 0.84f, 0.92f, 1.0f);
            PanelSeparatorColor = new Vector4(0.42f, 0.58f, 0.76f, 0.88f);
            PanelSeparatorShadowColor = new Vector4(0.0f, 0.0f, 0.0f, 0.12f);

            // SearchBar Sky Colors
            SearchBarBgColor = new Vector4(0.92f, 0.96f, 0.98f, 1.0f);
            SearchBarFocusedBgColor = new Vector4(1.0f, 1.0f, 1.0f, 1.0f);
            SearchBarBorderColor = new Vector4(0.5f, 0.7f, 0.88f, 1.0f);
            SearchBarSelectionColor = new Vector4(0.2f, 0.55f, 0.85f, 0.3f);
            SearchBarCursorColor = new Vector4(0.05f, 0.15f, 0.25f, 1.0f);
            SearchBarTextColor = new Vector4(0.05f, 0.15f, 0.25f, 1.0f);
            SearchBarPlaceholderColor = new Vector4(0.4f, 0.5f, 0.6f, 1.0f);

            // Properties Editor Sky Colors
            PropHeaderNormalColor = new Vector4(0.55f, 0.75f, 0.92f, 1.0f);
            PropHeaderHoverColor = new Vector4(0.65f, 0.82f, 0.97f, 1.0f);
            PropHeaderTextColor = new Vector4(0.05f, 0.15f, 0.25f, 1.0f);
            PropRowLabelBgColor = new Vector4(0.85f, 0.92f, 0.97f, 1.0f);
            PropRowValueBgColor = new Vector4(0.9f, 0.95f, 0.98f, 1.0f);
            PropListHeaderTextColor = new Vector4(0.1f, 0.3f, 0.5f, 1.0f);

            // Content Browser Sky Colors
            ContentItemHoverBgTop = new Vector4(0.2f, 0.55f, 0.85f, 0.15f);
            ContentItemHoverBgBottom = new Vector4(0.2f, 0.55f, 0.85f, 0.05f);
            ContentItemHoverOutline = new Vector4(0.2f, 0.55f, 0.85f, 0.35f);
            ContentItemSelectedBgTop = new Vector4(0.2f, 0.55f, 0.85f, 0.45f);
            ContentItemSelectedBgBottom = new Vector4(0.1f, 0.4f, 0.7f, 0.3f);
            ContentItemSelectedOutline = new Vector4(0.2f, 0.55f, 0.85f, 0.8f);

            // General Input Sky Colors
            InputBgColor = new Vector4(0.9f, 0.95f, 0.98f, 1.0f);
            InputFocusedBgColor = new Vector4(1.0f, 1.0f, 1.0f, 1.0f);
            InputBorderColor = new Vector4(0.6f, 0.75f, 0.88f, 1.0f);
            InputSelectionColor = new Vector4(0.2f, 0.55f, 0.85f, 0.3f);
            InputCursorColor = new Vector4(0.05f, 0.15f, 0.25f, 1.0f);

            // EnumSelector Sky Colors
            EnumBgColorTop = new Vector4(0.85f, 0.92f, 0.97f, 1.0f);
            EnumBgColorBottom = new Vector4(0.75f, 0.84f, 0.92f, 1.0f);
            EnumBorderColor = new Vector4(0.6f, 0.75f, 0.88f, 1.0f);
            EnumBorderHoverColor = new Vector4(0.2f, 0.55f, 0.85f, 1.0f);

            // Dropdown Sky Colors
            DropdownBgColorTop = new Vector4(0.92f, 0.96f, 0.98f, 1.0f);
            DropdownBgColorBottom = new Vector4(0.85f, 0.92f, 0.97f, 1.0f);
            DropdownBorderColor = new Vector4(0.6f, 0.75f, 0.88f, 1.0f);
            DropdownHoverColor = new Vector4(0.2f, 0.55f, 0.85f, 0.25f);
            DropdownSelectionBarColor = new Vector4(0.2f, 0.55f, 0.85f, 1.0f);

            // Editor Hub Sky Colors
            HubBgTopColor = new Vector4(0.82f, 0.91f, 0.97f, 1.0f);
            HubBgBottomColor = new Vector4(0.70f, 0.83f, 0.93f, 1.0f);
            HubOverlayColor = new Vector4(0.10f, 0.30f, 0.50f, 0.05f);
            HubSeparatorColor = new Vector4(0.50f, 0.70f, 0.88f, 0.6f);
            HubFooterBgColor = new Vector4(0.80f, 0.89f, 0.96f, 0.95f);
            HubSidebarDividerColor = new Vector4(0.55f, 0.72f, 0.88f, 0.6f);
            HubAccentColor = new Vector4(0.20f, 0.55f, 0.85f, 1.0f);
            HubTitleTextColor = new Vector4(0.05f, 0.15f, 0.25f, 1.0f);
            HubSubtitleTextColor = new Vector4(0.30f, 0.42f, 0.54f, 1.0f);
            HubProjectPathTextColor = new Vector4(0.30f, 0.42f, 0.54f, 1.0f);
            HubMutedTextColor = new Vector4(0.35f, 0.47f, 0.58f, 1.0f);
            HubSidebarSelectedBgColor = new Vector4(0.60f, 0.80f, 0.95f, 0.95f);
            HubSidebarHoverBgColor = new Vector4(0.78f, 0.88f, 0.96f, 0.85f);
            HubSidebarIdleBgColor = new Vector4(0.85f, 0.92f, 0.97f, 0.4f);
            HubSidebarSelectedTextColor = new Vector4(0.05f, 0.15f, 0.25f, 1.0f);
            HubSidebarTextColor = new Vector4(0.25f, 0.38f, 0.50f, 0.95f);
            HubSectionHeaderTextColor = new Vector4(0.30f, 0.45f, 0.60f, 0.95f);
            HubCardTopColor = new Vector4(0.92f, 0.96f, 0.99f, 0.98f);
            HubCardBottomColor = new Vector4(0.82f, 0.90f, 0.96f, 0.98f);
            HubCardHoverTopColor = new Vector4(0.98f, 1.0f, 1.0f, 0.98f);
            HubCardHoverBottomColor = new Vector4(0.86f, 0.93f, 0.98f, 0.98f);
            HubCardBorderColor = new Vector4(0.55f, 0.72f, 0.88f, 0.9f);
            HubCardTitleTextColor = new Vector4(0.05f, 0.15f, 0.25f, 1.0f);
            HubCardDescTextColor = new Vector4(0.30f, 0.42f, 0.54f, 0.95f);

            PanelContentBgColor = PropRowValueBgColor;
            CategorySidebarIdleBgColor = HubSidebarIdleBgColor;
            CategorySidebarHoverBgColor = HubSidebarHoverBgColor;
            CategorySidebarSelectedBgColor = HubSidebarSelectedBgColor;
            CategorySidebarTextColor = HubSidebarTextColor;
            CategorySidebarSelectedTextColor = HubSidebarSelectedTextColor;
            CategorySidebarSeparatorColor = new Vector4(0.42f, 0.58f, 0.76f, 0.55f);
            HintTextColor = HubMutedTextColor;
            TooltipBgColor = new Vector4(0.96f, 0.98f, 1.0f, 0.98f);
            TooltipBorderColor = TabActiveHeaderLineColor;
            TooltipTextColor = TextColor;
            TooltipNameBgColor = DropdownBgColorTop;
            TooltipNameBorderColor = EnumBorderColor;
            DropZoneBgColor = InputBgColor;
            DropZoneHoverBgColor = new Vector4(0.75f, 0.88f, 0.98f, 0.98f);
            DropZoneBorderColor = InputBorderColor;
            DropZoneHoverBorderColor = TabActiveHeaderLineColor;
            DropZoneTextColor = TextColor;
            DropZoneMutedTextColor = HubMutedTextColor;
            TimelineBgColor = WindowBgColorBottom;
            TimelineSidebarBgColor = TabInactiveBottomColor;
            TimelineTrackTopColor = new Vector4(0.78f, 0.86f, 0.94f, 1f);
            TimelineTrackBottomColor = new Vector4(0.72f, 0.82f, 0.92f, 1f);
            TimelineTrackSeparatorColor = new Vector4(0.2f, 0.55f, 0.85f, 0.15f);
            TimelineRulerTextColor = TextColor;
            TimelineMarqueeFillColor = new Vector4(0.15f, 0.45f, 0.80f, 0.30f);
            TimelineMarqueeBorderColor = new Vector4(0.10f, 0.40f, 0.75f, 1.0f);
            TimelineKeyframeFillColor = new Vector4(0.95f, 0.72f, 0.12f, 1f);
            TimelineKeyframeOutlineColor = new Vector4(0.05f, 0.15f, 0.25f, 0.95f);
            TimelinePlayheadColor = TabActiveHeaderLineColor;
            TimelinePlayheadOutlineColor = new Vector4(0.05f, 0.15f, 0.25f, 0.95f);
            TimelineSidebarRowTopColor = new Vector4(0.78f, 0.88f, 0.96f, 1f);
            TimelineSidebarRowBottomColor = new Vector4(0.68f, 0.80f, 0.90f, 1f);
            TimelineSidebarRowHoverTopColor = new Vector4(0.70f, 0.84f, 0.95f, 1f);
            TimelineSidebarRowHoverBottomColor = new Vector4(0.58f, 0.74f, 0.88f, 1f);
            TimelineSidebarRowSelectedOverlay = new Vector4(0.20f, 0.55f, 0.85f, 0.28f);
            TimelineSidebarTextColor = TextColor;
            TimelineSidebarSeparatorColor = new Vector4(0.35f, 0.50f, 0.65f, 0.45f);
            TimelineSidebarHighlightColor = new Vector4(1f, 1f, 1f, 0.40f);

            // Legacy values
            ButtonColor = new Vector4(0.65f, 0.82f, 0.95f, 1.0f);
            ButtonHoverColor = new Vector4(0.75f, 0.88f, 1.0f, 1.0f);

            SetReaderDocumentPalette(
                new Vector4(WindowBgColorTop.X, WindowBgColorTop.Y, WindowBgColorTop.Z, 1f),
                TextColor,
                TabActiveHeaderLineColor);
        }
    }
}

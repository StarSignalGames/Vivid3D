using OpenTK.Mathematics;

namespace Virtual3D.UI
{
    public class ThemeArcade : UITheme
    {
        public ThemeArcade()
        {
            Name = "Arcade";
            TextColor = new Vector4(1.0f, 0.85f, 0.2f, 1.0f); // Retro arcade yellow
            TreeViewTextColor = new Vector4(1.0f, 0.85f, 0.2f, 1.0f);
            BackgroundColor = new Vector4(0.2f, 0.08f, 0.03f, 0.95f); // Deep arcade rust background
            TreeBright = new Vector4(0.28f, 0.12f, 0.06f, 1.0f);
            TreeDark = new Vector4(0.16f, 0.06f, 0.02f, 1.0f);
            CornerRadius = 4.0f; // Sharper arcade corners

            // IButton arcade colors (Vibrant orange / neon yellow highlights)
            ButtonNormalTopColor = new Vector4(0.85f, 0.35f, 0.05f, 1.0f); // Bright orange
            ButtonNormalBottomColor = new Vector4(0.55f, 0.15f, 0.0f, 1.0f); // Darker red-orange
            ButtonNormalBorderColor = new Vector4(0.95f, 0.55f, 0.1f, 1.0f); // Yellow-orange border
            ButtonNormalHighlightOpacity = 0.25f;

            ButtonHoverTopColor = new Vector4(0.95f, 0.45f, 0.1f, 1.0f); // Lighter neon orange
            ButtonHoverBottomColor = new Vector4(0.65f, 0.25f, 0.0f, 1.0f);
            ButtonHoverBorderColor = new Vector4(1.0f, 0.75f, 0.2f, 1.0f); // Neon highlight border
            ButtonHoverHighlightOpacity = 0.35f;

            ButtonPressedTopColor = new Vector4(0.45f, 0.15f, 0.0f, 1.0f); // Dark pressed orange
            ButtonPressedBottomColor = new Vector4(0.3f, 0.08f, 0.0f, 1.0f);
            ButtonPressedBorderColor = new Vector4(1.0f, 0.85f, 0.1f, 1.0f); // Vibrant glow border
            ButtonPressedHighlightOpacity = 0.0f;

            ButtonSelectedBorderColor = new Vector4(1.0f, 0.85f, 0.0f, 1.0f);
            ButtonCornerRadius = 3.0f;
            ButtonTextColor = new Vector4(1.0f, 0.95f, 0.8f, 1.0f); // Soft cream white text
            ButtonIconColor = new Vector4(1.0f, 0.85f, 0.2f, 1.0f);
            SelectedTextColor = new Vector4(0.12f, 0.04f, 0.02f, 1.0f); // Dark arcade rust text for high contrast on highlight

            // Icon / nav button arcade colors (orange surface + white icon for visibility)
            IconButtonBgTopColor = new Vector4(0.52f, 0.22f, 0.05f, 1.0f);
            IconButtonBgBottomColor = new Vector4(0.34f, 0.13f, 0.02f, 1.0f);
            IconButtonBorderColor = new Vector4(0.85f, 0.45f, 0.10f, 1.0f);
            IconButtonHoverBgTopColor = new Vector4(0.72f, 0.33f, 0.06f, 1.0f);
            IconButtonHoverBgBottomColor = new Vector4(0.46f, 0.18f, 0.02f, 1.0f);
            IconButtonHoverBorderColor = new Vector4(1.0f, 0.55f, 0.0f, 1.0f);
            IconButtonIconColor = Vector4.One;

            // Drag preview arcade colors (rust panel, neon-orange border, cream-yellow text)
            DragPreviewBgTopColor = new Vector4(0.28f, 0.12f, 0.05f, 0.97f);
            DragPreviewBgBottomColor = new Vector4(0.16f, 0.06f, 0.02f, 0.97f);
            DragPreviewBorderColor = new Vector4(1.0f, 0.55f, 0.0f, 0.9f);
            DragPreviewIconPlateColor = new Vector4(0.08f, 0.03f, 0.01f, 0.55f);
            DragPreviewTextColor = new Vector4(1.0f, 0.90f, 0.45f, 1.0f);

            // IWindow arcade colors
            WindowBgColorTop = new Vector4(0.3f, 0.12f, 0.04f, 0.98f);
            WindowBgColorBottom = new Vector4(0.15f, 0.05f, 0.01f, 0.98f);
            WindowTitleBarColorTop = new Vector4(0.45f, 0.18f, 0.03f, 1.0f);
            WindowTitleBarColorBottom = new Vector4(0.25f, 0.08f, 0.0f, 1.0f);
            WindowBorderColor = new Vector4(0.85f, 0.35f, 0.05f, 1.0f);
            WindowTitleTextColor = new Vector4(1.0f, 0.85f, 0.2f, 1.0f); // Arcade title yellow

            // Tab arcade colors
            TabActiveTopColor = new Vector4(0.55f, 0.22f, 0.05f, 1.0f);
            TabActiveBottomColor = new Vector4(0.35f, 0.12f, 0.02f, 1.0f);
            TabInactiveTopColor = new Vector4(0.2f, 0.08f, 0.03f, 0.8f);
            TabInactiveBottomColor = new Vector4(0.12f, 0.04f, 0.02f, 0.8f);
            TabActiveHeaderLineColor = new Vector4(1.0f, 0.55f, 0.0f, 1.0f); // Neon orange active header line
            TabActiveTextColor = new Vector4(1.0f, 0.85f, 0.2f, 1.0f);
            TabInactiveTextColor = new Vector4(0.7f, 0.45f, 0.3f, 1.0f);

            // Tab Group and Bar arcade colors
            TabGroupBgColor = new Vector4(0.18f, 0.08f, 0.03f, 1.0f);
            TabBarBgColorTop = new Vector4(0.3f, 0.12f, 0.04f, 1.0f);
            TabBarBgColorBottom = new Vector4(0.15f, 0.05f, 0.02f, 1.0f);
            TabBarSeparatorColor = new Vector4(0.55f, 0.22f, 0.05f, 1.0f);

            // Splitter arcade colors
            SplitterColor = new Vector4(0.55f, 0.22f, 0.05f, 1.0f);
            SplitterHoverColor = new Vector4(1.0f, 0.85f, 0.2f, 1.0f);

            // ToolBar arcade colors
            ToolBarBgColorTop = new Vector4(0.35f, 0.15f, 0.05f, 1.0f);
            ToolBarBgColorBottom = new Vector4(0.2f, 0.07f, 0.02f, 1.0f);
            ToolBarBorderColor = new Vector4(0.55f, 0.22f, 0.05f, 1.0f);
            // Derived from ButtonNormal arcade orange/rust
            ControlGroupBgColorTop = new Vector4(0.48f, 0.18f, 0.04f, 1.0f);
            ControlGroupBgColorBottom = new Vector4(0.14f, 0.04f, 0.01f, 1.0f);
            ControlGroupBorderColor = new Vector4(1.0f, 0.55f, 0.0f, 0.75f);
            ControlGroupTopHighlightOpacity = 0.18f;

            // Menu arcade colors
            MenuBgColor = new Vector4(0.35f, 0.15f, 0.05f, 1.0f);
            MenuBorderColor = new Vector4(0.55f, 0.22f, 0.05f, 1.0f);
            MenuHoverBgColor = new Vector4(0.85f, 0.35f, 0.05f, 1.0f);
            MenuSeparatorColor = new Vector4(0.55f, 0.22f, 0.05f, 1.0f);
            PanelSeparatorColor = new Vector4(0.95f, 0.55f, 0.12f, 0.90f);
            PanelSeparatorShadowColor = new Vector4(0.0f, 0.0f, 0.0f, 0.55f);

            // SearchBar arcade colors
            SearchBarBgColor = new Vector4(0.25f, 0.1f, 0.03f, 1.0f);
            SearchBarFocusedBgColor = new Vector4(0.4f, 0.16f, 0.05f, 1.0f);
            SearchBarBorderColor = new Vector4(0.85f, 0.35f, 0.05f, 1.0f);
            SearchBarSelectionColor = new Vector4(1.0f, 0.55f, 0.0f, 0.4f);
            SearchBarCursorColor = new Vector4(1.0f, 0.85f, 0.2f, 1.0f);
            SearchBarTextColor = new Vector4(1.0f, 0.95f, 0.8f, 1.0f);
            SearchBarPlaceholderColor = new Vector4(0.7f, 0.45f, 0.3f, 1.0f);

            // Properties Editor arcade colors
            PropHeaderNormalColor = new Vector4(0.85f, 0.35f, 0.05f, 1.0f);
            PropHeaderHoverColor = new Vector4(0.95f, 0.45f, 0.10f, 1.0f);
            PropHeaderTextColor = new Vector4(1.0f, 0.95f, 0.85f, 1.0f);
            PropRowLabelBgColor = new Vector4(0.42f, 0.18f, 0.05f, 1.0f);
            PropRowValueBgColor = new Vector4(0.58f, 0.28f, 0.10f, 1.0f);
            PropListHeaderTextColor = new Vector4(1.0f, 0.7f, 0.2f, 1.0f);

            // Content Browser arcade colors
            ContentItemHoverBgTop = new Vector4(1.0f, 0.55f, 0.0f, 0.25f);
            ContentItemHoverBgBottom = new Vector4(0.85f, 0.35f, 0.05f, 0.05f);
            ContentItemHoverOutline = new Vector4(1.0f, 0.65f, 0.1f, 0.5f);
            ContentItemSelectedBgTop = new Vector4(1.0f, 0.45f, 0.0f, 0.6f);
            ContentItemSelectedBgBottom = new Vector4(0.1f, 0.4f, 0.9f, 0.4f);
            ContentItemSelectedOutline = new Vector4(1.0f, 0.65f, 0.4f, 0.8f);

            // General Input arcade colors
            InputBgColor = new Vector4(0.30f, 0.12f, 0.04f, 1.0f);
            InputFocusedBgColor = new Vector4(0.45f, 0.18f, 0.06f, 1.0f);
            InputBorderColor = new Vector4(0.55f, 0.22f, 0.05f, 1.0f);
            InputSelectionColor = new Vector4(1.0f, 0.55f, 0.0f, 0.4f);
            InputCursorColor = new Vector4(1.0f, 0.85f, 0.2f, 1.0f);

            // EnumSelector arcade colors
            EnumBgColorTop = new Vector4(0.35f, 0.15f, 0.05f, 1.0f);
            EnumBgColorBottom = new Vector4(0.2f, 0.07f, 0.02f, 1.0f);
            EnumBorderColor = new Vector4(0.55f, 0.22f, 0.05f, 1.0f);
            EnumBorderHoverColor = new Vector4(1.0f, 0.55f, 0.0f, 1.0f);

            // Dropdown arcade colors
            DropdownBgColorTop = new Vector4(0.35f, 0.15f, 0.05f, 1.0f);
            DropdownBgColorBottom = new Vector4(0.2f, 0.07f, 0.02f, 1.0f);
            DropdownBorderColor = new Vector4(0.55f, 0.22f, 0.05f, 1.0f);
            DropdownHoverColor = new Vector4(1.0f, 0.55f, 0.0f, 0.3f);
            DropdownSelectionBarColor = new Vector4(1.0f, 0.85f, 0.2f, 1.0f);

            // Editor Hub Arcade Colors
            HubBgTopColor = new Vector4(0.22f, 0.09f, 0.04f, 1.0f);
            HubBgBottomColor = new Vector4(0.14f, 0.05f, 0.02f, 1.0f);
            HubOverlayColor = new Vector4(0.10f, 0.02f, 0.0f, 0.35f);
            HubSeparatorColor = new Vector4(0.55f, 0.25f, 0.07f, 0.55f);
            HubFooterBgColor = new Vector4(0.16f, 0.06f, 0.02f, 0.92f);
            HubSidebarDividerColor = new Vector4(0.45f, 0.20f, 0.06f, 0.5f);
            HubAccentColor = new Vector4(1.0f, 0.55f, 0.0f, 1.0f);
            HubTitleTextColor = new Vector4(1.0f, 0.85f, 0.2f, 1.0f);
            HubSubtitleTextColor = new Vector4(0.85f, 0.55f, 0.25f, 1.0f);
            HubProjectPathTextColor = new Vector4(0.85f, 0.55f, 0.25f, 1.0f);
            HubMutedTextColor = new Vector4(0.75f, 0.50f, 0.30f, 1.0f);
            HubSidebarSelectedBgColor = new Vector4(0.45f, 0.18f, 0.04f, 0.95f);
            HubSidebarHoverBgColor = new Vector4(0.30f, 0.12f, 0.04f, 0.85f);
            HubSidebarIdleBgColor = new Vector4(0.18f, 0.07f, 0.03f, 0.4f);
            HubSidebarSelectedTextColor = new Vector4(1.0f, 0.85f, 0.2f, 1.0f);
            HubSidebarTextColor = new Vector4(0.80f, 0.55f, 0.35f, 0.95f);
            HubSectionHeaderTextColor = new Vector4(0.85f, 0.55f, 0.20f, 0.95f);
            HubCardTopColor = new Vector4(0.30f, 0.12f, 0.04f, 0.98f);
            HubCardBottomColor = new Vector4(0.18f, 0.06f, 0.02f, 0.98f);
            HubCardHoverTopColor = new Vector4(0.42f, 0.18f, 0.05f, 0.98f);
            HubCardHoverBottomColor = new Vector4(0.25f, 0.09f, 0.03f, 0.98f);
            HubCardBorderColor = new Vector4(0.65f, 0.30f, 0.08f, 0.9f);
            HubCardTitleTextColor = new Vector4(1.0f, 0.85f, 0.2f, 1.0f);
            HubCardDescTextColor = new Vector4(0.85f, 0.58f, 0.35f, 0.95f);

            PanelContentBgColor = PropRowValueBgColor;
            CategorySidebarIdleBgColor = HubSidebarIdleBgColor;
            CategorySidebarHoverBgColor = HubSidebarHoverBgColor;
            CategorySidebarSelectedBgColor = HubSidebarSelectedBgColor;
            CategorySidebarTextColor = HubSidebarTextColor;
            CategorySidebarSelectedTextColor = HubSidebarSelectedTextColor;
            CategorySidebarSeparatorColor = new Vector4(0.45f, 0.20f, 0.06f, 0.65f);
            HintTextColor = HubMutedTextColor;
            TooltipBgColor = new Vector4(0.22f, 0.10f, 0.04f, 0.98f);
            TooltipBorderColor = ButtonSelectedBorderColor;
            TooltipTextColor = ButtonTextColor;
            TooltipNameBgColor = new Vector4(0.18f, 0.07f, 0.03f, 1f);
            TooltipNameBorderColor = ButtonNormalBorderColor;
            DropZoneBgColor = InputBgColor;
            DropZoneHoverBgColor = new Vector4(0.55f, 0.22f, 0.06f, 0.95f);
            DropZoneBorderColor = InputBorderColor;
            DropZoneHoverBorderColor = ButtonSelectedBorderColor;
            DropZoneTextColor = ButtonTextColor;
            DropZoneMutedTextColor = HubMutedTextColor;
            TimelineBgColor = WindowBgColorBottom;
            TimelineSidebarBgColor = new Vector4(0.14f, 0.06f, 0.02f, 1f);
            TimelineTrackTopColor = new Vector4(0.28f, 0.12f, 0.06f, 1f);
            TimelineTrackBottomColor = new Vector4(0.20f, 0.08f, 0.03f, 1f);
            TimelineTrackSeparatorColor = new Vector4(1f, 0.85f, 0.2f, 0.12f);
            TimelineRulerTextColor = new Vector4(0.85f, 0.58f, 0.35f, 1f);
            TimelineMarqueeFillColor = new Vector4(1.0f, 0.75f, 0.15f, 0.28f);
            TimelineMarqueeBorderColor = new Vector4(1.0f, 0.85f, 0.20f, 1.0f);
            TimelineKeyframeFillColor = new Vector4(1.0f, 0.85f, 0.2f, 1f);
            TimelineKeyframeOutlineColor = new Vector4(0.08f, 0.03f, 0.01f, 0.95f);
            TimelinePlayheadColor = ButtonSelectedBorderColor;
            TimelinePlayheadOutlineColor = new Vector4(0.08f, 0.03f, 0.01f, 0.95f);
            TimelineSidebarRowTopColor = new Vector4(0.28f, 0.12f, 0.05f, 1f);
            TimelineSidebarRowBottomColor = new Vector4(0.18f, 0.07f, 0.02f, 1f);
            TimelineSidebarRowHoverTopColor = new Vector4(0.40f, 0.18f, 0.06f, 1f);
            TimelineSidebarRowHoverBottomColor = new Vector4(0.26f, 0.10f, 0.03f, 1f);
            TimelineSidebarRowSelectedOverlay = new Vector4(1.0f, 0.55f, 0.0f, 0.28f);
            TimelineSidebarTextColor = TextColor;
            TimelineSidebarSeparatorColor = new Vector4(0f, 0f, 0f, 0.45f);
            TimelineSidebarHighlightColor = new Vector4(1f, 0.85f, 0.2f, 0.08f);

            // Legacy values to preserve compatibility with existing checks
            ButtonColor = new Vector4(0.85f, 0.35f, 0.05f, 1.0f);
            ButtonHoverColor = new Vector4(0.95f, 0.45f, 0.1f, 1.0f);

            SetReaderDocumentPalette(
                new Vector4(WindowBgColorTop.X, WindowBgColorTop.Y, WindowBgColorTop.Z, 1f),
                TextColor,
                TabActiveHeaderLineColor);
        }
    }
}

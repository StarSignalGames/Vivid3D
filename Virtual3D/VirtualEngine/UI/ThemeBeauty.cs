using OpenTK.Mathematics;

namespace Virtual3D.UI
{
    public class ThemeBeauty : UITheme
    {
        public ThemeBeauty()
        {
            Name = "Beauty";
            // Obsidian Aurora / Cyber-Glass palette: Midnight obsidian with neon violet-magenta accents
            TextColor = new Vector4(0.92f, 0.90f, 0.95f, 1.0f); // Sleek silver-white
            TreeViewTextColor = new Vector4(0.82f, 0.80f, 0.88f, 1.0f); // Soft purple-silver
            BackgroundColor = new Vector4(0.06f, 0.05f, 0.09f, 0.35f);
            TreeBright = new Vector4(0.09f, 0.08f, 0.14f, 1.0f);
            TreeDark = new Vector4(0.05f, 0.04f, 0.08f, 1.0f);
            CornerRadius = 8.0f;

            // IButton Aurora Colors
            ButtonNormalTopColor = new Vector4(0.16f, 0.12f, 0.28f, 1.0f); // Deep indigo-violet
            ButtonNormalBottomColor = new Vector4(0.10f, 0.07f, 0.18f, 1.0f);
            ButtonNormalBorderColor = new Vector4(0.35f, 0.22f, 0.65f, 1.0f); // Glowing violet border
            ButtonNormalHighlightOpacity = 0.15f;

            ButtonHoverTopColor = new Vector4(0.22f, 0.16f, 0.42f, 1.0f); // Lighter neon violet
            ButtonHoverBottomColor = new Vector4(0.14f, 0.09f, 0.26f, 1.0f);
            ButtonHoverBorderColor = new Vector4(0.55f, 0.35f, 0.95f, 1.0f); // Vibrant purple highlight
            ButtonHoverHighlightOpacity = 0.25f;

            ButtonPressedTopColor = new Vector4(0.08f, 0.05f, 0.14f, 1.0f);
            ButtonPressedBottomColor = new Vector4(0.05f, 0.03f, 0.10f, 1.0f);
            ButtonPressedBorderColor = new Vector4(0.85f, 0.35f, 0.85f, 1.0f); // Pink-magenta accent
            ButtonPressedHighlightOpacity = 0.0f;

            ButtonSelectedBorderColor = new Vector4(0.85f, 0.35f, 0.85f, 1.0f);
            ButtonCornerRadius = 5.0f;
            ButtonTextColor = new Vector4(0.92f, 0.90f, 0.95f, 1.0f);
            ButtonIconColor = new Vector4(0.92f, 0.90f, 0.95f, 1.0f);
            SelectedTextColor = new Vector4(0.95f, 0.92f, 0.98f, 1.0f);

            // Icon / nav button Aurora Colors (violet surface + white icon for visibility)
            IconButtonBgTopColor = new Vector4(0.22f, 0.15f, 0.36f, 1.0f);
            IconButtonBgBottomColor = new Vector4(0.13f, 0.09f, 0.24f, 1.0f);
            IconButtonBorderColor = new Vector4(0.42f, 0.27f, 0.64f, 1.0f);
            IconButtonHoverBgTopColor = new Vector4(0.34f, 0.20f, 0.54f, 1.0f);
            IconButtonHoverBgBottomColor = new Vector4(0.20f, 0.11f, 0.34f, 1.0f);
            IconButtonHoverBorderColor = new Vector4(0.85f, 0.35f, 0.85f, 1.0f);
            IconButtonIconColor = Vector4.One;

            // Drag preview Aurora Colors (obsidian-violet panel, silver-white text)
            DragPreviewBgTopColor = new Vector4(0.14f, 0.11f, 0.22f, 0.96f);
            DragPreviewBgBottomColor = new Vector4(0.08f, 0.06f, 0.14f, 0.96f);
            DragPreviewBorderColor = new Vector4(0.55f, 0.35f, 0.95f, 0.9f);
            DragPreviewIconPlateColor = new Vector4(0.03f, 0.02f, 0.06f, 0.55f);
            DragPreviewTextColor = new Vector4(0.95f, 0.92f, 0.98f, 1.0f);

            // IWindow Aurora Colors
            WindowBgColorTop = new Vector4(0.09f, 0.08f, 0.14f, 0.95f);
            WindowBgColorBottom = new Vector4(0.05f, 0.04f, 0.08f, 0.98f);
            WindowTitleBarColorTop = new Vector4(0.12f, 0.10f, 0.18f, 1.0f);
            WindowTitleBarColorBottom = new Vector4(0.08f, 0.07f, 0.12f, 1.0f);
            WindowBorderColor = new Vector4(0.25f, 0.15f, 0.45f, 0.6f); // Soft glowing purple border
            WindowTitleTextColor = new Vector4(0.95f, 0.92f, 0.98f, 1.0f);

            // Tab Aurora Colors
            TabActiveTopColor = new Vector4(0.16f, 0.12f, 0.28f, 1.0f);
            TabActiveBottomColor = new Vector4(0.09f, 0.08f, 0.14f, 1.0f);
            TabInactiveTopColor = new Vector4(0.08f, 0.07f, 0.12f, 0.8f);
            TabInactiveBottomColor = new Vector4(0.05f, 0.04f, 0.08f, 0.8f);
            TabActiveHeaderLineColor = new Vector4(0.85f, 0.35f, 0.85f, 1.0f); // Aurora Magenta line
            TabActiveTextColor = new Vector4(0.95f, 0.92f, 0.98f, 1.0f);
            TabInactiveTextColor = new Vector4(0.55f, 0.52f, 0.62f, 1.0f);

            // Tab Group and Bar Colors
            TabGroupBgColor = new Vector4(0.06f, 0.05f, 0.09f, 1.0f);
            TabBarBgColorTop = new Vector4(0.08f, 0.07f, 0.12f, 1.0f);
            TabBarBgColorBottom = new Vector4(0.04f, 0.03f, 0.07f, 1.0f);
            TabBarSeparatorColor = new Vector4(0.18f, 0.12f, 0.32f, 1.0f);

            // Splitter Aurora Colors
            SplitterColor = new Vector4(0.18f, 0.12f, 0.32f, 1.0f);
            SplitterHoverColor = new Vector4(0.85f, 0.35f, 0.85f, 1.0f);

            // ToolBar Aurora Colors
            ToolBarBgColorTop = new Vector4(0.10f, 0.08f, 0.16f, 1.0f);
            ToolBarBgColorBottom = new Vector4(0.06f, 0.05f, 0.10f, 1.0f);
            ToolBarBorderColor = new Vector4(0.18f, 0.12f, 0.32f, 1.0f);
            // Derived from ButtonNormal aurora indigo/violet
            ControlGroupBgColorTop = new Vector4(0.18f, 0.13f, 0.30f, 1.0f);
            ControlGroupBgColorBottom = new Vector4(0.05f, 0.03f, 0.10f, 1.0f);
            ControlGroupBorderColor = new Vector4(0.55f, 0.35f, 0.95f, 0.65f);
            ControlGroupTopHighlightOpacity = 0.14f;

            // Menu Aurora Colors
            MenuBgColor = new Vector4(0.08f, 0.07f, 0.12f, 1.0f);
            MenuBorderColor = new Vector4(0.22f, 0.14f, 0.38f, 1.0f);
            MenuHoverBgColor = new Vector4(0.18f, 0.12f, 0.32f, 1.0f);
            MenuSeparatorColor = new Vector4(0.16f, 0.11f, 0.26f, 1.0f);
            PanelSeparatorColor = new Vector4(0.62f, 0.38f, 0.78f, 0.88f);
            PanelSeparatorShadowColor = new Vector4(0.0f, 0.0f, 0.0f, 0.48f);

            // SearchBar Aurora Colors
            SearchBarBgColor = new Vector4(0.08f, 0.07f, 0.12f, 1.0f);
            SearchBarFocusedBgColor = new Vector4(0.12f, 0.10f, 0.18f, 1.0f);
            SearchBarBorderColor = new Vector4(0.22f, 0.14f, 0.38f, 1.0f);
            SearchBarSelectionColor = new Vector4(0.85f, 0.35f, 0.85f, 0.3f);
            SearchBarCursorColor = new Vector4(0.85f, 0.35f, 0.85f, 1.0f);
            SearchBarTextColor = new Vector4(0.95f, 0.92f, 0.98f, 1.0f);
            SearchBarPlaceholderColor = new Vector4(0.5f, 0.45f, 0.58f, 1.0f);

            // Properties Editor Aurora Colors
            PropHeaderNormalColor = new Vector4(0.14f, 0.11f, 0.22f, 1.0f);
            PropHeaderHoverColor = new Vector4(0.18f, 0.14f, 0.30f, 1.0f);
            PropHeaderTextColor = new Vector4(0.90f, 0.85f, 0.95f, 1.0f);
            PropRowLabelBgColor = new Vector4(0.22f, 0.16f, 0.32f, 1.0f);
            PropRowValueBgColor = new Vector4(0.34f, 0.26f, 0.46f, 1.0f);
            PropListHeaderTextColor = new Vector4(0.85f, 0.35f, 0.85f, 1.0f);

            // Content Browser Aurora Colors
            ContentItemHoverBgTop = new Vector4(0.85f, 0.35f, 0.85f, 0.12f);
            ContentItemHoverBgBottom = new Vector4(0.85f, 0.35f, 0.85f, 0.02f);
            ContentItemHoverOutline = new Vector4(0.85f, 0.35f, 0.85f, 0.3f);
            ContentItemSelectedBgTop = new Vector4(0.85f, 0.35f, 0.85f, 0.45f);
            ContentItemSelectedBgBottom = new Vector4(0.55f, 0.15f, 0.55f, 0.3f);
            ContentItemSelectedOutline = new Vector4(0.95f, 0.45f, 0.95f, 0.8f);

            // General Input Colors
            InputBgColor = new Vector4(0.08f, 0.07f, 0.12f, 1.0f);
            InputFocusedBgColor = new Vector4(0.12f, 0.10f, 0.18f, 1.0f);
            InputBorderColor = new Vector4(0.22f, 0.14f, 0.38f, 1.0f);
            InputSelectionColor = new Vector4(0.85f, 0.35f, 0.85f, 0.3f);
            InputCursorColor = new Vector4(0.85f, 0.35f, 0.85f, 1.0f);

            // EnumSelector Aurora Colors
            EnumBgColorTop = new Vector4(0.14f, 0.11f, 0.22f, 1.0f);
            EnumBgColorBottom = new Vector4(0.08f, 0.07f, 0.12f, 1.0f);
            EnumBorderColor = new Vector4(0.22f, 0.14f, 0.38f, 1.0f);
            EnumBorderHoverColor = new Vector4(0.85f, 0.35f, 0.85f, 1.0f);

            // Dropdown Aurora Colors
            DropdownBgColorTop = new Vector4(0.11f, 0.09f, 0.17f, 1.0f);
            DropdownBgColorBottom = new Vector4(0.06f, 0.05f, 0.10f, 1.0f);
            DropdownBorderColor = new Vector4(0.22f, 0.14f, 0.38f, 1.0f);
            DropdownHoverColor = new Vector4(0.85f, 0.35f, 0.85f, 0.25f);
            DropdownSelectionBarColor = new Vector4(0.85f, 0.35f, 0.85f, 1.0f);

            // Editor Hub Aurora Colors
            HubBgTopColor = new Vector4(0.08f, 0.07f, 0.13f, 1.0f);
            HubBgBottomColor = new Vector4(0.05f, 0.04f, 0.08f, 1.0f);
            HubOverlayColor = new Vector4(0.10f, 0.02f, 0.14f, 0.35f);
            HubSeparatorColor = new Vector4(0.35f, 0.22f, 0.55f, 0.5f);
            HubFooterBgColor = new Vector4(0.06f, 0.05f, 0.10f, 0.92f);
            HubSidebarDividerColor = new Vector4(0.25f, 0.15f, 0.40f, 0.5f);
            HubAccentColor = new Vector4(0.85f, 0.35f, 0.85f, 1.0f);
            HubTitleTextColor = new Vector4(0.95f, 0.92f, 0.98f, 1.0f);
            HubSubtitleTextColor = new Vector4(0.62f, 0.58f, 0.72f, 1.0f);
            HubProjectPathTextColor = new Vector4(0.62f, 0.58f, 0.72f, 1.0f);
            HubMutedTextColor = new Vector4(0.55f, 0.50f, 0.64f, 1.0f);
            HubSidebarSelectedBgColor = new Vector4(0.22f, 0.14f, 0.36f, 0.95f);
            HubSidebarHoverBgColor = new Vector4(0.16f, 0.11f, 0.26f, 0.85f);
            HubSidebarIdleBgColor = new Vector4(0.09f, 0.07f, 0.14f, 0.4f);
            HubSidebarSelectedTextColor = new Vector4(0.97f, 0.92f, 0.99f, 1.0f);
            HubSidebarTextColor = new Vector4(0.72f, 0.68f, 0.82f, 0.95f);
            HubSectionHeaderTextColor = new Vector4(0.60f, 0.50f, 0.70f, 0.95f);
            HubCardTopColor = new Vector4(0.13f, 0.10f, 0.20f, 0.98f);
            HubCardBottomColor = new Vector4(0.08f, 0.06f, 0.13f, 0.98f);
            HubCardHoverTopColor = new Vector4(0.20f, 0.14f, 0.32f, 0.98f);
            HubCardHoverBottomColor = new Vector4(0.12f, 0.09f, 0.20f, 0.98f);
            HubCardBorderColor = new Vector4(0.35f, 0.22f, 0.55f, 0.9f);
            HubCardTitleTextColor = new Vector4(0.95f, 0.92f, 0.98f, 1.0f);
            HubCardDescTextColor = new Vector4(0.72f, 0.68f, 0.82f, 0.95f);

            PanelContentBgColor = PropRowValueBgColor;
            CategorySidebarIdleBgColor = HubSidebarIdleBgColor;
            CategorySidebarHoverBgColor = HubSidebarHoverBgColor;
            CategorySidebarSelectedBgColor = HubSidebarSelectedBgColor;
            CategorySidebarTextColor = HubSidebarTextColor;
            CategorySidebarSelectedTextColor = HubSidebarSelectedTextColor;
            CategorySidebarSeparatorColor = new Vector4(0.35f, 0.22f, 0.55f, 0.55f);
            HintTextColor = HubMutedTextColor;
            TooltipBgColor = new Vector4(0.12f, 0.09f, 0.18f, 0.98f);
            TooltipBorderColor = ButtonSelectedBorderColor;
            TooltipTextColor = TextColor;
            TooltipNameBgColor = new Vector4(0.09f, 0.07f, 0.14f, 1f);
            TooltipNameBorderColor = EnumBorderColor;
            DropZoneBgColor = InputBgColor;
            DropZoneHoverBgColor = new Vector4(0.24f, 0.16f, 0.38f, 0.95f);
            DropZoneBorderColor = InputBorderColor;
            DropZoneHoverBorderColor = ButtonSelectedBorderColor;
            DropZoneTextColor = TextColor;
            DropZoneMutedTextColor = HubMutedTextColor;
            TimelineBgColor = WindowBgColorBottom;
            TimelineSidebarBgColor = new Vector4(0.07f, 0.05f, 0.11f, 1f);
            TimelineTrackTopColor = new Vector4(0.16f, 0.12f, 0.24f, 1f);
            TimelineTrackBottomColor = new Vector4(0.10f, 0.07f, 0.16f, 1f);
            TimelineTrackSeparatorColor = new Vector4(0.85f, 0.35f, 0.85f, 0.12f);
            TimelineRulerTextColor = new Vector4(0.72f, 0.68f, 0.82f, 1f);
            TimelineMarqueeFillColor = new Vector4(0.75f, 0.35f, 0.90f, 0.28f);
            TimelineMarqueeBorderColor = new Vector4(0.90f, 0.45f, 0.95f, 1.0f);
            TimelineKeyframeFillColor = new Vector4(1.0f, 0.85f, 0.35f, 1f);
            TimelineKeyframeOutlineColor = new Vector4(0.04f, 0.03f, 0.08f, 0.95f);
            TimelinePlayheadColor = ButtonSelectedBorderColor;
            TimelinePlayheadOutlineColor = new Vector4(0.04f, 0.03f, 0.08f, 0.95f);
            TimelineSidebarRowTopColor = new Vector4(0.16f, 0.12f, 0.24f, 1f);
            TimelineSidebarRowBottomColor = new Vector4(0.09f, 0.07f, 0.14f, 1f);
            TimelineSidebarRowHoverTopColor = new Vector4(0.22f, 0.16f, 0.34f, 1f);
            TimelineSidebarRowHoverBottomColor = new Vector4(0.13f, 0.09f, 0.20f, 1f);
            TimelineSidebarRowSelectedOverlay = new Vector4(0.85f, 0.35f, 0.85f, 0.28f);
            TimelineSidebarTextColor = TextColor;
            TimelineSidebarSeparatorColor = new Vector4(0f, 0f, 0f, 0.40f);
            TimelineSidebarHighlightColor = new Vector4(1f, 1f, 1f, 0.05f);

            // Legacy values
            ButtonColor = new Vector4(0.16f, 0.12f, 0.28f, 1.0f);
            ButtonHoverColor = new Vector4(0.22f, 0.16f, 0.42f, 1.0f);

            SetReaderDocumentPalette(
                new Vector4(WindowBgColorTop.X, WindowBgColorTop.Y, WindowBgColorTop.Z, 1f),
                TextColor,
                TabActiveHeaderLineColor);
        }
    }
}

using OpenTK.Mathematics;

namespace Virtual3D.UI
{
    public class ThemeStation : UITheme
    {
        public ThemeStation()
        {
            Name = "Station";
            // PlayStation Console Sci-Fi Palette: Matte deep navy black with glowing neon cobalt blue accents
            TextColor = new Vector4(0.89f, 0.91f, 0.94f, 1.0f); // Ice white
            TreeViewTextColor = new Vector4(0.80f, 0.84f, 0.90f, 1.0f); // Soft cool silver
            BackgroundColor = new Vector4(0.06f, 0.08f, 0.12f, 0.35f); // Deep matte navy background
            TreeBright = new Vector4(0.09f, 0.12f, 0.18f, 1.0f);
            TreeDark = new Vector4(0.05f, 0.07f, 0.11f, 1.0f);
            CornerRadius = 6.0f;

            // IButton Console Colors
            ButtonNormalTopColor = new Vector4(0.12f, 0.15f, 0.22f, 1.0f);
            ButtonNormalBottomColor = new Vector4(0.07f, 0.09f, 0.14f, 1.0f);
            ButtonNormalBorderColor = new Vector4(0.20f, 0.28f, 0.40f, 1.0f); // Slate blue border
            ButtonNormalHighlightOpacity = 0.10f;

            ButtonHoverTopColor = new Vector4(0.16f, 0.22f, 0.32f, 1.0f);
            ButtonHoverBottomColor = new Vector4(0.10f, 0.14f, 0.22f, 1.0f);
            ButtonHoverBorderColor = new Vector4(0.0f, 0.44f, 1.0f, 1.0f); // Neon cobalt blue hover glow
            ButtonHoverHighlightOpacity = 0.25f;

            ButtonPressedTopColor = new Vector4(0.04f, 0.06f, 0.10f, 1.0f);
            ButtonPressedBottomColor = new Vector4(0.02f, 0.03f, 0.06f, 1.0f);
            ButtonPressedBorderColor = new Vector4(0.0f, 0.44f, 1.0f, 1.0f);
            ButtonPressedHighlightOpacity = 0.0f;

            ButtonSelectedBorderColor = new Vector4(0.0f, 0.44f, 1.0f, 1.0f);
            ButtonCornerRadius = 4.0f;
            ButtonTextColor = new Vector4(0.89f, 0.91f, 0.94f, 1.0f);
            ButtonIconColor = new Vector4(0.89f, 0.91f, 0.94f, 1.0f);
            SelectedTextColor = new Vector4(0.95f, 0.97f, 1.0f, 1.0f);

            // Icon / nav button Console Colors (cobalt surface + white icon for visibility)
            IconButtonBgTopColor = new Vector4(0.12f, 0.19f, 0.32f, 1.0f);
            IconButtonBgBottomColor = new Vector4(0.07f, 0.11f, 0.19f, 1.0f);
            IconButtonBorderColor = new Vector4(0.0f, 0.44f, 1.0f, 0.7f);
            IconButtonHoverBgTopColor = new Vector4(0.10f, 0.26f, 0.46f, 1.0f);
            IconButtonHoverBgBottomColor = new Vector4(0.06f, 0.15f, 0.30f, 1.0f);
            IconButtonHoverBorderColor = new Vector4(0.0f, 0.44f, 1.0f, 1.0f);
            IconButtonIconColor = Vector4.One;

            // Drag preview Console Colors (deep navy panel, cobalt border, ice-white text)
            DragPreviewBgTopColor = new Vector4(0.10f, 0.13f, 0.20f, 0.97f);
            DragPreviewBgBottomColor = new Vector4(0.05f, 0.07f, 0.11f, 0.97f);
            DragPreviewBorderColor = new Vector4(0.0f, 0.44f, 1.0f, 0.85f);
            DragPreviewIconPlateColor = new Vector4(0.02f, 0.03f, 0.06f, 0.55f);
            DragPreviewTextColor = new Vector4(0.92f, 0.95f, 1.0f, 1.0f);

            // IWindow Console Colors
            WindowBgColorTop = new Vector4(0.08f, 0.10f, 0.15f, 0.98f);
            WindowBgColorBottom = new Vector4(0.04f, 0.05f, 0.08f, 0.98f);
            WindowTitleBarColorTop = new Vector4(0.12f, 0.15f, 0.22f, 1.0f);
            WindowTitleBarColorBottom = new Vector4(0.07f, 0.09f, 0.14f, 1.0f);
            WindowBorderColor = new Vector4(0.0f, 0.44f, 1.0f, 0.5f); // Glowing cobalt border
            WindowTitleTextColor = new Vector4(0.95f, 0.97f, 1.0f, 1.0f);

            // Tab Console Colors
            TabActiveTopColor = new Vector4(0.12f, 0.15f, 0.22f, 1.0f);
            TabActiveBottomColor = new Vector4(0.08f, 0.10f, 0.15f, 1.0f);
            TabInactiveTopColor = new Vector4(0.06f, 0.08f, 0.12f, 0.8f);
            TabInactiveBottomColor = new Vector4(0.04f, 0.05f, 0.08f, 0.8f);
            TabActiveHeaderLineColor = new Vector4(0.0f, 0.44f, 1.0f, 1.0f); // Cobalt blue stripe
            TabActiveTextColor = new Vector4(0.95f, 0.97f, 1.0f, 1.0f);
            TabInactiveTextColor = new Vector4(0.50f, 0.55f, 0.65f, 1.0f);

            // Tab Group and Bar Colors
            TabGroupBgColor = new Vector4(0.04f, 0.05f, 0.08f, 1.0f);
            TabBarBgColorTop = new Vector4(0.07f, 0.09f, 0.14f, 1.0f);
            TabBarBgColorBottom = new Vector4(0.03f, 0.04f, 0.07f, 1.0f);
            TabBarSeparatorColor = new Vector4(0.12f, 0.16f, 0.26f, 1.0f);

            // Splitter Colors
            SplitterColor = new Vector4(0.12f, 0.16f, 0.26f, 1.0f);
            SplitterHoverColor = new Vector4(0.0f, 0.44f, 1.0f, 1.0f);

            // ToolBar Colors
            ToolBarBgColorTop = new Vector4(0.08f, 0.10f, 0.15f, 1.0f);
            ToolBarBgColorBottom = new Vector4(0.04f, 0.05f, 0.08f, 1.0f);
            ToolBarBorderColor = new Vector4(0.12f, 0.16f, 0.26f, 1.0f);
            // Derived from ButtonNormal console navy
            ControlGroupBgColorTop = new Vector4(0.14f, 0.18f, 0.28f, 1.0f);
            ControlGroupBgColorBottom = new Vector4(0.04f, 0.05f, 0.09f, 1.0f);
            ControlGroupBorderColor = new Vector4(0.0f, 0.44f, 1.0f, 0.65f);
            ControlGroupTopHighlightOpacity = 0.14f;

            // Menu Colors
            MenuBgColor = new Vector4(0.06f, 0.08f, 0.12f, 1.0f);
            MenuBorderColor = new Vector4(0.12f, 0.16f, 0.26f, 1.0f);
            MenuHoverBgColor = new Vector4(0.12f, 0.16f, 0.26f, 1.0f);
            MenuSeparatorColor = new Vector4(0.08f, 0.10f, 0.16f, 1.0f);
            PanelSeparatorColor = new Vector4(0.28f, 0.52f, 0.92f, 0.90f);
            PanelSeparatorShadowColor = new Vector4(0.0f, 0.0f, 0.0f, 0.50f);

            // SearchBar Colors
            SearchBarBgColor = new Vector4(0.04f, 0.05f, 0.08f, 1.0f);
            SearchBarFocusedBgColor = new Vector4(0.08f, 0.10f, 0.15f, 1.0f);
            SearchBarBorderColor = new Vector4(0.12f, 0.16f, 0.26f, 1.0f);
            SearchBarSelectionColor = new Vector4(0.0f, 0.44f, 1.0f, 0.3f);
            SearchBarCursorColor = new Vector4(0.0f, 0.44f, 1.0f, 1.0f);
            SearchBarTextColor = new Vector4(0.95f, 0.97f, 1.0f, 1.0f);
            SearchBarPlaceholderColor = new Vector4(0.45f, 0.50f, 0.60f, 1.0f);

            // Properties Editor Colors
            PropHeaderNormalColor = new Vector4(0.10f, 0.13f, 0.20f, 1.0f);
            PropHeaderHoverColor = new Vector4(0.14f, 0.18f, 0.26f, 1.0f);
            PropHeaderTextColor = new Vector4(0.85f, 0.88f, 0.92f, 1.0f);
            PropRowLabelBgColor = new Vector4(0.07f, 0.09f, 0.14f, 1.0f);
            PropRowValueBgColor = new Vector4(0.10f, 0.12f, 0.18f, 1.0f);
            PropListHeaderTextColor = new Vector4(0.0f, 0.44f, 1.0f, 1.0f);

            // Content Browser Colors
            ContentItemHoverBgTop = new Vector4(0.0f, 0.44f, 1.0f, 0.12f);
            ContentItemHoverBgBottom = new Vector4(0.0f, 0.44f, 1.0f, 0.02f);
            ContentItemHoverOutline = new Vector4(0.0f, 0.44f, 1.0f, 0.3f);
            ContentItemSelectedBgTop = new Vector4(0.0f, 0.44f, 1.0f, 0.45f);
            ContentItemSelectedBgBottom = new Vector4(0.0f, 0.25f, 0.70f, 0.3f);
            ContentItemSelectedOutline = new Vector4(0.0f, 0.55f, 1.00f, 0.8f);

            // General Input Colors
            InputBgColor = new Vector4(0.04f, 0.05f, 0.08f, 1.0f);
            InputFocusedBgColor = new Vector4(0.08f, 0.10f, 0.15f, 1.0f);
            InputBorderColor = new Vector4(0.12f, 0.16f, 0.26f, 1.0f);
            InputSelectionColor = new Vector4(0.0f, 0.44f, 1.0f, 0.3f);
            InputCursorColor = new Vector4(0.0f, 0.44f, 1.0f, 1.0f);

            // EnumSelector Colors
            EnumBgColorTop = new Vector4(0.10f, 0.13f, 0.20f, 1.0f);
            EnumBgColorBottom = new Vector4(0.06f, 0.08f, 0.12f, 1.0f);
            EnumBorderColor = new Vector4(0.12f, 0.16f, 0.26f, 1.0f);
            EnumBorderHoverColor = new Vector4(0.0f, 0.44f, 1.0f, 1.0f);

            // Dropdown Colors
            DropdownBgColorTop = new Vector4(0.08f, 0.10f, 0.15f, 1.0f);
            DropdownBgColorBottom = new Vector4(0.04f, 0.05f, 0.08f, 1.0f);
            DropdownBorderColor = new Vector4(0.12f, 0.16f, 0.26f, 1.0f);
            DropdownHoverColor = new Vector4(0.0f, 0.44f, 1.0f, 0.25f);
            DropdownSelectionBarColor = new Vector4(0.0f, 0.44f, 1.0f, 1.0f);

            // Editor Hub Console Colors
            HubBgTopColor = new Vector4(0.07f, 0.09f, 0.14f, 1.0f);
            HubBgBottomColor = new Vector4(0.04f, 0.05f, 0.09f, 1.0f);
            HubOverlayColor = new Vector4(0.0f, 0.02f, 0.06f, 0.35f);
            HubSeparatorColor = new Vector4(0.0f, 0.44f, 1.0f, 0.35f);
            HubFooterBgColor = new Vector4(0.05f, 0.07f, 0.11f, 0.92f);
            HubSidebarDividerColor = new Vector4(0.12f, 0.20f, 0.34f, 0.5f);
            HubAccentColor = new Vector4(0.0f, 0.44f, 1.0f, 1.0f);
            HubTitleTextColor = new Vector4(0.95f, 0.97f, 1.0f, 1.0f);
            HubSubtitleTextColor = new Vector4(0.60f, 0.66f, 0.76f, 1.0f);
            HubProjectPathTextColor = new Vector4(0.60f, 0.66f, 0.76f, 1.0f);
            HubMutedTextColor = new Vector4(0.50f, 0.56f, 0.66f, 1.0f);
            HubSidebarSelectedBgColor = new Vector4(0.10f, 0.18f, 0.32f, 0.95f);
            HubSidebarHoverBgColor = new Vector4(0.10f, 0.14f, 0.22f, 0.85f);
            HubSidebarIdleBgColor = new Vector4(0.06f, 0.08f, 0.13f, 0.4f);
            HubSidebarSelectedTextColor = new Vector4(0.95f, 0.97f, 1.0f, 1.0f);
            HubSidebarTextColor = new Vector4(0.70f, 0.76f, 0.86f, 0.95f);
            HubSectionHeaderTextColor = new Vector4(0.45f, 0.55f, 0.70f, 0.95f);
            HubCardTopColor = new Vector4(0.10f, 0.13f, 0.20f, 0.98f);
            HubCardBottomColor = new Vector4(0.06f, 0.08f, 0.13f, 0.98f);
            HubCardHoverTopColor = new Vector4(0.13f, 0.18f, 0.30f, 0.98f);
            HubCardHoverBottomColor = new Vector4(0.08f, 0.11f, 0.18f, 0.98f);
            HubCardBorderColor = new Vector4(0.16f, 0.28f, 0.45f, 0.9f);
            HubCardTitleTextColor = new Vector4(0.95f, 0.97f, 1.0f, 1.0f);
            HubCardDescTextColor = new Vector4(0.70f, 0.76f, 0.86f, 0.95f);

            PanelContentBgColor = PropRowValueBgColor;
            CategorySidebarIdleBgColor = HubSidebarIdleBgColor;
            CategorySidebarHoverBgColor = HubSidebarHoverBgColor;
            CategorySidebarSelectedBgColor = HubSidebarSelectedBgColor;
            CategorySidebarTextColor = HubSidebarTextColor;
            CategorySidebarSelectedTextColor = HubSidebarSelectedTextColor;
            CategorySidebarSeparatorColor = new Vector4(0.16f, 0.28f, 0.45f, 0.55f);
            HintTextColor = HubMutedTextColor;
            TooltipBgColor = new Vector4(0.08f, 0.10f, 0.16f, 0.98f);
            TooltipBorderColor = ButtonSelectedBorderColor;
            TooltipTextColor = TextColor;
            TooltipNameBgColor = new Vector4(0.06f, 0.08f, 0.13f, 1f);
            TooltipNameBorderColor = EnumBorderColor;
            DropZoneBgColor = InputBgColor;
            DropZoneHoverBgColor = new Vector4(0.10f, 0.26f, 0.46f, 0.95f);
            DropZoneBorderColor = InputBorderColor;
            DropZoneHoverBorderColor = ButtonSelectedBorderColor;
            DropZoneTextColor = TextColor;
            DropZoneMutedTextColor = HubMutedTextColor;
            TimelineBgColor = WindowBgColorBottom;
            TimelineSidebarBgColor = new Vector4(0.05f, 0.07f, 0.11f, 1f);
            TimelineTrackTopColor = new Vector4(0.12f, 0.16f, 0.24f, 1f);
            TimelineTrackBottomColor = new Vector4(0.08f, 0.11f, 0.18f, 1f);
            TimelineTrackSeparatorColor = new Vector4(0.0f, 0.44f, 1.0f, 0.12f);
            TimelineRulerTextColor = new Vector4(0.70f, 0.76f, 0.86f, 1f);
            TimelineMarqueeFillColor = new Vector4(0.0f, 0.50f, 1.0f, 0.26f);
            TimelineMarqueeBorderColor = new Vector4(0.35f, 0.75f, 1.0f, 1.0f);
            TimelineKeyframeFillColor = new Vector4(1.0f, 0.85f, 0.3f, 1f);
            TimelineKeyframeOutlineColor = new Vector4(0.03f, 0.04f, 0.08f, 0.95f);
            TimelinePlayheadColor = ButtonSelectedBorderColor;
            TimelinePlayheadOutlineColor = new Vector4(0.03f, 0.04f, 0.08f, 0.95f);
            TimelineSidebarRowTopColor = new Vector4(0.12f, 0.16f, 0.24f, 1f);
            TimelineSidebarRowBottomColor = new Vector4(0.07f, 0.10f, 0.16f, 1f);
            TimelineSidebarRowHoverTopColor = new Vector4(0.16f, 0.22f, 0.34f, 1f);
            TimelineSidebarRowHoverBottomColor = new Vector4(0.10f, 0.14f, 0.22f, 1f);
            TimelineSidebarRowSelectedOverlay = new Vector4(0.0f, 0.44f, 1.0f, 0.28f);
            TimelineSidebarTextColor = TextColor;
            TimelineSidebarSeparatorColor = new Vector4(0f, 0f, 0f, 0.40f);
            TimelineSidebarHighlightColor = new Vector4(1f, 1f, 1f, 0.05f);

            // Legacy values
            ButtonColor = new Vector4(0.12f, 0.15f, 0.22f, 1.0f);
            ButtonHoverColor = new Vector4(0.16f, 0.22f, 0.32f, 1.0f);

            SetReaderDocumentPalette(
                new Vector4(WindowBgColorTop.X, WindowBgColorTop.Y, WindowBgColorTop.Z, 1f),
                TextColor,
                TabActiveHeaderLineColor);
        }
    }
}

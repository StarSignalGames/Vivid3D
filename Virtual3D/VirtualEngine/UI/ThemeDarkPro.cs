using OpenTK.Mathematics;

namespace Virtual3D.UI
{
    public class ThemeDarkPro : UITheme
    {
        public ThemeDarkPro()
        {
            Name = "DarkPro";

            // Studio-grade dark: Unreal / Maya / Nuke territory.
            // Charcoal — not pure black, not mid-grey. Slight top→bottom lift only.
            var chromeTop    = new Vector4(0.11f, 0.11f, 0.12f, 1.0f);
            var chromeBot    = new Vector4(0.08f, 0.08f, 0.09f, 1.0f);
            var panelTop     = new Vector4(0.15f, 0.15f, 0.16f, 1.0f);
            var panelBot     = new Vector4(0.12f, 0.12f, 0.13f, 1.0f);
            var surfaceTop   = new Vector4(0.20f, 0.20f, 0.21f, 1.0f);
            var surfaceBot   = new Vector4(0.16f, 0.16f, 0.17f, 1.0f);
            var hoverTop     = new Vector4(0.24f, 0.24f, 0.26f, 1.0f);
            var hoverBot     = new Vector4(0.19f, 0.19f, 0.21f, 1.0f);
            var inputTop     = new Vector4(0.10f, 0.10f, 0.11f, 1.0f);
            var inputBot     = new Vector4(0.08f, 0.08f, 0.09f, 1.0f);
            var border       = new Vector4(0.28f, 0.28f, 0.30f, 1.0f);
            var borderSoft   = new Vector4(0.22f, 0.22f, 0.24f, 1.0f);
            var accent       = new Vector4(0.32f, 0.52f, 0.78f, 1.0f); // restrained studio blue
            var accentDim    = new Vector4(0.32f, 0.52f, 0.78f, 0.30f);
            var textPrimary  = new Vector4(0.86f, 0.86f, 0.87f, 1.0f);
            var textMuted    = new Vector4(0.58f, 0.58f, 0.60f, 1.0f);
            var textDim      = new Vector4(0.45f, 0.45f, 0.47f, 1.0f);

            TextColor = textPrimary;
            TreeViewTextColor = textPrimary;
            BackgroundColor = new Vector4(0.12f, 0.12f, 0.13f, 0.40f);
            TreeBright = new Vector4(1.0f, 1.0f, 1.0f, 0.025f);
            TreeDark = new Vector4(0.0f, 0.0f, 0.0f, 0.14f);
            CornerRadius = 4.0f;

            // Buttons — quiet bevel, no gloss flash
            ButtonNormalTopColor = surfaceTop;
            ButtonNormalBottomColor = surfaceBot;
            ButtonNormalBorderColor = border;
            ButtonNormalHighlightOpacity = 0.04f;

            ButtonHoverTopColor = hoverTop;
            ButtonHoverBottomColor = hoverBot;
            ButtonHoverBorderColor = new Vector4(0.38f, 0.38f, 0.42f, 1.0f);
            ButtonHoverHighlightOpacity = 0.06f;

            ButtonPressedTopColor = chromeBot;
            ButtonPressedBottomColor = chromeTop;
            ButtonPressedBorderColor = accent;
            ButtonPressedHighlightOpacity = 0.0f;

            ButtonSelectedBorderColor = accent;
            ButtonCornerRadius = 3.0f;
            ButtonTextColor = textPrimary;
            ButtonIconColor = textPrimary;
            SelectedTextColor = Vector4.One;

            // Icon / tool buttons
            IconButtonBgTopColor = surfaceTop;
            IconButtonBgBottomColor = surfaceBot;
            IconButtonBorderColor = borderSoft;
            IconButtonHoverBgTopColor = new Vector4(0.22f, 0.28f, 0.36f, 1.0f);
            IconButtonHoverBgBottomColor = new Vector4(0.16f, 0.21f, 0.28f, 1.0f);
            IconButtonHoverBorderColor = accent;
            IconButtonIconColor = textPrimary;

            // Drag preview
            DragPreviewBgTopColor = new Vector4(0.18f, 0.18f, 0.20f, 0.96f);
            DragPreviewBgBottomColor = new Vector4(0.13f, 0.13f, 0.15f, 0.96f);
            DragPreviewBorderColor = new Vector4(0.40f, 0.56f, 0.80f, 0.85f);
            DragPreviewIconPlateColor = new Vector4(0.04f, 0.04f, 0.05f, 0.50f);
            DragPreviewTextColor = textPrimary;

            // Windows
            WindowBgColorTop = new Vector4(0.15f, 0.15f, 0.16f, 0.97f);
            WindowBgColorBottom = new Vector4(0.11f, 0.11f, 0.12f, 0.97f);
            WindowTitleBarColorTop = chromeTop;
            WindowTitleBarColorBottom = chromeBot;
            WindowBorderColor = borderSoft;
            WindowTitleTextColor = textPrimary;

            // Tabs
            TabActiveTopColor = panelTop;
            TabActiveBottomColor = panelBot;
            TabInactiveTopColor = chromeTop;
            TabInactiveBottomColor = chromeBot;
            TabActiveHeaderLineColor = accent;
            TabActiveTextColor = textPrimary;
            TabInactiveTextColor = textMuted;

            TabGroupBgColor = chromeBot;
            TabBarBgColorTop = chromeTop;
            TabBarBgColorBottom = chromeBot;
            TabBarSeparatorColor = borderSoft;

            // Splitters
            SplitterColor = borderSoft;
            SplitterHoverColor = accent;

            // ToolBar / ControlGroup
            ToolBarBgColorTop = chromeTop;
            ToolBarBgColorBottom = chromeBot;
            ToolBarBorderColor = borderSoft;
            ControlGroupBgColorTop = surfaceTop;
            ControlGroupBgColorBottom = surfaceBot;
            ControlGroupBorderColor = border;
            ControlGroupTopHighlightOpacity = 0.05f;

            // Menus
            MenuBgColor = panelBot;
            MenuBorderColor = border;
            MenuHoverBgColor = hoverTop;
            MenuSeparatorColor = borderSoft;
            PanelSeparatorColor = new Vector4(0.34f, 0.34f, 0.38f, 0.75f);
            PanelSeparatorShadowColor = new Vector4(0.0f, 0.0f, 0.0f, 0.40f);

            // SearchBar
            SearchBarBgColor = inputTop;
            SearchBarFocusedBgColor = new Vector4(0.14f, 0.16f, 0.19f, 1.0f);
            SearchBarBorderColor = borderSoft;
            SearchBarSelectionColor = accentDim;
            SearchBarCursorColor = textPrimary;
            SearchBarTextColor = textPrimary;
            SearchBarPlaceholderColor = textDim;

            // Properties Editor
            PropHeaderNormalColor = chromeBot;
            PropHeaderHoverColor = surfaceTop;
            PropHeaderTextColor = new Vector4(0.78f, 0.78f, 0.80f, 1.0f);
            PropRowLabelBgColor = panelBot;
            PropRowValueBgColor = panelTop;
            PropListHeaderTextColor = new Vector4(0.62f, 0.72f, 0.88f, 1.0f);

            // Toggle
            ToggleOffBgTopColor = inputTop;
            ToggleOffBgBottomColor = inputBot;
            ToggleOffBorderColor = borderSoft;
            ToggleOnBgTopColor = new Vector4(0.36f, 0.56f, 0.82f, 1.0f);
            ToggleOnBgBottomColor = new Vector4(0.26f, 0.44f, 0.68f, 1.0f);
            ToggleOnBorderColor = accent;
            ToggleThumbColor = new Vector4(0.94f, 0.94f, 0.95f, 1.0f);
            ToggleThumbShadowColor = new Vector4(0.0f, 0.0f, 0.0f, 0.35f);
            ToggleHoverGlowColor = accentDim;

            // Slider
            SliderTrackBgTopColor = inputTop;
            SliderTrackBgBottomColor = inputBot;
            SliderTrackBorderColor = borderSoft;
            SliderFillTopColor = new Vector4(0.36f, 0.56f, 0.82f, 1.0f);
            SliderFillBottomColor = new Vector4(0.26f, 0.44f, 0.68f, 1.0f);
            SliderHandleTopColor = new Vector4(0.88f, 0.88f, 0.90f, 1.0f);
            SliderHandleBottomColor = new Vector4(0.72f, 0.72f, 0.76f, 1.0f);
            SliderHandleBorderColor = new Vector4(0.42f, 0.42f, 0.46f, 1.0f);
            SliderHandleHoverTopColor = new Vector4(0.94f, 0.94f, 0.96f, 1.0f);
            SliderHandleHoverBottomColor = new Vector4(0.80f, 0.80f, 0.84f, 1.0f);
            SliderHandleActiveBorderColor = accent;

            // Scrollbar
            ScrollbarTrackTopColor = chromeBot;
            ScrollbarTrackBottomColor = new Vector4(0.06f, 0.06f, 0.07f, 1.0f);
            ScrollbarTrackBorderColor = borderSoft;
            ScrollbarThumbTopColor = new Vector4(0.34f, 0.34f, 0.36f, 0.70f);
            ScrollbarThumbBottomColor = new Vector4(0.26f, 0.26f, 0.28f, 0.70f);
            ScrollbarThumbHoverTopColor = new Vector4(0.44f, 0.44f, 0.48f, 0.88f);
            ScrollbarThumbHoverBottomColor = new Vector4(0.34f, 0.34f, 0.38f, 0.88f);
            ScrollbarThumbActiveTopColor = new Vector4(0.52f, 0.54f, 0.58f, 1.0f);
            ScrollbarThumbActiveBottomColor = new Vector4(0.40f, 0.42f, 0.46f, 1.0f);
            ScrollbarThumbBorderColor = new Vector4(0.40f, 0.40f, 0.44f, 0.40f);
            ScrollbarThumbActiveBorderColor = accent;
            ScrollbarThumbShadowColor = new Vector4(0.0f, 0.0f, 0.0f, 0.28f);

            // Checkbox
            CheckboxBgTopColor = inputTop;
            CheckboxBgBottomColor = inputBot;
            CheckboxBorderColor = borderSoft;
            CheckboxHoverBorderColor = accent;
            CheckboxCheckedTopColor = new Vector4(0.36f, 0.56f, 0.82f, 1.0f);
            CheckboxCheckedBottomColor = new Vector4(0.26f, 0.44f, 0.68f, 1.0f);
            CheckboxCheckColor = new Vector4(0.96f, 0.97f, 0.98f, 1.0f);

            // Content Browser
            ContentItemHoverBgTop = new Vector4(1.0f, 1.0f, 1.0f, 0.06f);
            ContentItemHoverBgBottom = new Vector4(1.0f, 1.0f, 1.0f, 0.02f);
            ContentItemHoverOutline = new Vector4(1.0f, 1.0f, 1.0f, 0.14f);
            ContentItemSelectedBgTop = new Vector4(0.28f, 0.42f, 0.62f, 0.45f);
            ContentItemSelectedBgBottom = new Vector4(0.18f, 0.30f, 0.46f, 0.35f);
            ContentItemSelectedOutline = new Vector4(0.40f, 0.58f, 0.82f, 0.65f);

            // Inputs
            InputBgColor = inputTop;
            InputFocusedBgColor = new Vector4(0.14f, 0.16f, 0.19f, 1.0f);
            InputBorderColor = borderSoft;
            InputSelectionColor = accentDim;
            InputCursorColor = textPrimary;

            // EnumSelector
            EnumBgColorTop = surfaceTop;
            EnumBgColorBottom = surfaceBot;
            EnumBorderColor = borderSoft;
            EnumBorderHoverColor = accent;

            // Dropdown
            DropdownBgColorTop = panelTop;
            DropdownBgColorBottom = panelBot;
            DropdownBorderColor = accent;
            DropdownHoverColor = accentDim;
            DropdownSelectionBarColor = accent;

            // Editor Hub
            HubBgTopColor = chromeTop;
            HubBgBottomColor = chromeBot;
            HubOverlayColor = new Vector4(0.02f, 0.02f, 0.03f, 0.35f);
            HubSeparatorColor = new Vector4(0.24f, 0.24f, 0.26f, 0.55f);
            HubFooterBgColor = new Vector4(0.07f, 0.07f, 0.08f, 0.94f);
            HubSidebarDividerColor = new Vector4(0.18f, 0.18f, 0.20f, 0.5f);
            HubAccentColor = accent;
            HubTitleTextColor = textPrimary;
            HubSubtitleTextColor = textMuted;
            HubProjectPathTextColor = textDim;
            HubMutedTextColor = textDim;

            HubSidebarSelectedBgColor = new Vector4(0.18f, 0.24f, 0.32f, 0.95f);
            HubSidebarHoverBgColor = new Vector4(0.14f, 0.14f, 0.16f, 0.85f);
            HubSidebarIdleBgColor = new Vector4(0.09f, 0.09f, 0.10f, 0.4f);
            HubSidebarSelectedTextColor = textPrimary;
            HubSidebarTextColor = textMuted;

            HubSectionHeaderTextColor = textDim;

            HubCardTopColor = panelTop;
            HubCardBottomColor = panelBot;
            HubCardHoverTopColor = surfaceTop;
            HubCardHoverBottomColor = surfaceBot;
            HubCardBorderColor = new Vector4(0.26f, 0.26f, 0.28f, 0.9f);
            HubCardTitleTextColor = textPrimary;
            HubCardDescTextColor = textMuted;

            PanelContentBgColor = PropRowValueBgColor;
            CategorySidebarIdleBgColor = HubSidebarIdleBgColor;
            CategorySidebarHoverBgColor = HubSidebarHoverBgColor;
            CategorySidebarSelectedBgColor = HubSidebarSelectedBgColor;
            CategorySidebarTextColor = HubSidebarTextColor;
            CategorySidebarSelectedTextColor = HubSidebarSelectedTextColor;
            CategorySidebarSeparatorColor = new Vector4(0.24f, 0.24f, 0.26f, 0.55f);
            HintTextColor = textMuted;
            TooltipBgColor = panelBot;
            TooltipBorderColor = accent;
            TooltipTextColor = textPrimary;
            TooltipNameBgColor = chromeBot;
            TooltipNameBorderColor = borderSoft;
            DropZoneBgColor = inputTop;
            DropZoneHoverBgColor = new Vector4(0.18f, 0.24f, 0.32f, 0.95f);
            DropZoneBorderColor = borderSoft;
            DropZoneHoverBorderColor = accent;
            DropZoneTextColor = textPrimary;
            DropZoneMutedTextColor = textMuted;
            TimelineBgColor = panelBot;
            TimelineSidebarBgColor = chromeBot;
            TimelineTrackTopColor = surfaceTop;
            TimelineTrackBottomColor = surfaceBot;
            TimelineTrackSeparatorColor = new Vector4(1f, 1f, 1f, 0.08f);
            TimelineRulerTextColor = textMuted;
            TimelineMarqueeFillColor = new Vector4(0.32f, 0.52f, 0.78f, 0.24f);
            TimelineMarqueeBorderColor = new Vector4(0.50f, 0.72f, 0.95f, 0.95f);
            TimelineKeyframeFillColor = new Vector4(1.0f, 0.85f, 0.3f, 1f);
            TimelineKeyframeOutlineColor = new Vector4(0.04f, 0.04f, 0.05f, 0.95f);
            TimelinePlayheadColor = accent;
            TimelinePlayheadOutlineColor = new Vector4(0.04f, 0.04f, 0.05f, 0.95f);
            TimelineSidebarRowTopColor = surfaceTop;
            TimelineSidebarRowBottomColor = surfaceBot;
            TimelineSidebarRowHoverTopColor = hoverTop;
            TimelineSidebarRowHoverBottomColor = hoverBot;
            TimelineSidebarRowSelectedOverlay = accentDim;
            TimelineSidebarTextColor = textPrimary;
            TimelineSidebarSeparatorColor = new Vector4(0f, 0f, 0f, 0.40f);
            TimelineSidebarHighlightColor = new Vector4(1f, 1f, 1f, 0.04f);

            // Legacy
            ButtonColor = new Vector4(0.42f, 0.42f, 0.45f, 1.0f);
            ButtonHoverColor = new Vector4(0.58f, 0.58f, 0.62f, 1.0f);

            SetReaderDocumentPalette(
                new Vector4(WindowBgColorTop.X, WindowBgColorTop.Y, WindowBgColorTop.Z, 1f),
                TextColor,
                TabActiveHeaderLineColor);
        }
    }
}

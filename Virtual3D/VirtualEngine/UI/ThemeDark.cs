using OpenTK.Mathematics;

namespace Virtual3D.UI
{
    public class ThemeDark : UITheme
    {
        public ThemeDark()
        {
            Name = "Dark";
            TextColor = Vector4.One;
            TreeViewTextColor = Vector4.One;
            BackgroundColor = new Vector4(0.2f, 0.2f, 0.2f, 0.35f);
            TreeBright = new Vector4(1.0f, 1.0f, 1.0f, 0.03f);
            TreeDark = new Vector4(0.0f, 0.0f, 0.0f, 0.12f);
            CornerRadius = 8.0f;

            // IButton colors matching 100% of the current look
            ButtonNormalTopColor = new Vector4(0.16f, 0.16f, 0.17f, 1.0f);
            ButtonNormalBottomColor = new Vector4(0.26f, 0.26f, 0.28f, 1.0f);
            ButtonNormalBorderColor = new Vector4(0.55f, 0.55f, 0.57f, 1.0f);
            ButtonNormalHighlightOpacity = 0.08f;

            ButtonHoverTopColor = new Vector4(0.20f, 0.20f, 0.21f, 1.0f);
            ButtonHoverBottomColor = new Vector4(0.31f, 0.31f, 0.33f, 1.0f);
            ButtonHoverBorderColor = new Vector4(0.75f, 0.75f, 0.78f, 1.0f);
            ButtonHoverHighlightOpacity = 0.15f;

            ButtonPressedTopColor = new Vector4(0.13f, 0.14f, 0.14f, 1.0f);
            ButtonPressedBottomColor = new Vector4(0.20f, 0.20f, 0.21f, 1.0f);
            ButtonPressedBorderColor = new Vector4(0.3f, 0.6f, 1.0f, 1.0f);
            ButtonPressedHighlightOpacity = 0.0f;

            ButtonSelectedBorderColor = new Vector4(0.2f, 0.4f, 0.8f, 1.0f);
            ButtonCornerRadius = 5.0f;
            ButtonTextColor = Vector4.One;
            ButtonIconColor = Vector4.One;
            SelectedTextColor = Vector4.One;

            // IWindow colors matching 100% of the current look
            WindowBgColorTop = new Vector4(0.18f, 0.18f, 0.19f, 0.95f);
            WindowBgColorBottom = new Vector4(0.12f, 0.12f, 0.13f, 0.95f);
            WindowTitleBarColorTop = new Vector4(0.18f, 0.18f, 0.20f, 1.0f);
            WindowTitleBarColorBottom = new Vector4(0.11f, 0.11f, 0.13f, 1.0f);
            WindowBorderColor = new Vector4(0.5f, 0.5f, 0.5f, 1.0f);
            WindowTitleTextColor = Vector4.One;

            // Tab colors matching 100% of the current look
            TabActiveTopColor = new Vector4(0.24f, 0.24f, 0.27f, 1.0f);
            TabActiveBottomColor = new Vector4(0.16f, 0.16f, 0.19f, 1.0f);
            TabInactiveTopColor = new Vector4(0.14f, 0.14f, 0.16f, 1.0f);
            TabInactiveBottomColor = new Vector4(0.08f, 0.08f, 0.10f, 1.0f);
            TabActiveHeaderLineColor = new Vector4(0.35f, 0.55f, 0.95f, 1.0f);
            TabActiveTextColor = Vector4.One;
            TabInactiveTextColor = new Vector4(0.7f, 0.7f, 0.7f, 1.0f);

            // Tab Group and Bar colors matching 100% of the current look
            TabGroupBgColor = new Vector4(0.12f, 0.12f, 0.15f, 1.0f);
            TabBarBgColorTop = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);
            TabBarBgColorBottom = new Vector4(0.06f, 0.06f, 0.08f, 1.0f);
            TabBarSeparatorColor = new Vector4(0.2f, 0.2f, 0.25f, 1.0f);

            // Splitter colors matching 100% of the current look
            SplitterColor = new Vector4(0.3f, 0.3f, 0.3f, 1.0f);
            SplitterHoverColor = new Vector4(0.5f, 0.7f, 1.0f, 1.0f);

            // ToolBar colors matching 100% of the current look
            ToolBarBgColorTop = new Vector4(0.12f, 0.12f, 0.12f, 1.0f);
            ToolBarBgColorBottom = new Vector4(0.12f, 0.12f, 0.12f, 1.0f);
            ToolBarBorderColor = new Vector4(0.24f, 0.24f, 0.26f, 1.0f);
            // Derived from ButtonNormal / TabBar — clear top→bottom bevel
            ControlGroupBgColorTop = new Vector4(0.18f, 0.18f, 0.20f, 1.0f);
            ControlGroupBgColorBottom = new Vector4(0.07f, 0.07f, 0.08f, 1.0f);
            ControlGroupBorderColor = new Vector4(0.42f, 0.42f, 0.46f, 1.0f);
            ControlGroupTopHighlightOpacity = 0.12f;

            // Menu colors matching 100% of the current look
            MenuBgColor = new Vector4(0.12f, 0.12f, 0.12f, 1.0f);
            MenuBorderColor = new Vector4(0.24f, 0.24f, 0.26f, 1.0f);
            MenuHoverBgColor = new Vector4(0.22f, 0.22f, 0.24f, 1.0f);
            MenuSeparatorColor = new Vector4(0.24f, 0.24f, 0.26f, 1.0f);
            PanelSeparatorColor = new Vector4(0.48f, 0.52f, 0.60f, 0.92f);
            PanelSeparatorShadowColor = new Vector4(0.0f, 0.0f, 0.0f, 0.50f);

            // SearchBar colors matching 100% of the current look
            SearchBarBgColor = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);
            SearchBarFocusedBgColor = new Vector4(0.18f, 0.22f, 0.26f, 1.0f);
            SearchBarBorderColor = new Vector4(0.3f, 0.3f, 0.32f, 1.0f);
            SearchBarSelectionColor = new Vector4(0.1f, 0.4f, 0.7f, 0.6f);
            SearchBarCursorColor = Vector4.One;
            SearchBarTextColor = Vector4.One;
            SearchBarPlaceholderColor = new Vector4(0.5f, 0.5f, 0.5f, 1.0f);

            // Properties Editor colors matching 100% of the current look
            PropHeaderNormalColor = new Vector4(0.15f, 0.15f, 0.16f, 1.0f);
            PropHeaderHoverColor = new Vector4(0.20f, 0.20f, 0.22f, 1.0f);
            PropHeaderTextColor = new Vector4(0.85f, 0.85f, 0.85f, 1.0f);
            // Mid name / brighter value (quiet cool gray step, ~10–15% lift).
            PropRowLabelBgColor = new Vector4(0.26f, 0.28f, 0.33f, 1.0f);
            PropRowValueBgColor = new Vector4(0.40f, 0.42f, 0.48f, 1.0f);
            PropListHeaderTextColor = new Vector4(0.7f, 0.8f, 1.0f, 1.0f);

            // Content Browser colors matching 100% of the current look
            ContentItemHoverBgTop = new Vector4(1.0f, 1.0f, 1.0f, 0.12f);
            ContentItemHoverBgBottom = new Vector4(1.0f, 1.0f, 1.0f, 0.02f);
            ContentItemHoverOutline = new Vector4(1.0f, 1.0f, 1.0f, 0.25f);
            ContentItemSelectedBgTop = new Vector4(0.35f, 0.50f, 0.75f, 0.6f);
            ContentItemSelectedBgBottom = new Vector4(0.20f, 0.30f, 0.50f, 0.4f);
            ContentItemSelectedOutline = new Vector4(0.40f, 0.65f, 1.00f, 0.7f);

            // General Input colors matching 100% of the current look
            InputBgColor = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);
            InputFocusedBgColor = new Vector4(0.18f, 0.22f, 0.26f, 1.0f);
            InputBorderColor = new Vector4(0.3f, 0.3f, 0.32f, 1.0f);
            InputSelectionColor = new Vector4(0.1f, 0.4f, 0.7f, 0.6f);
            InputCursorColor = Vector4.One;

            // EnumSelector colors matching 100% of the current look
            EnumBgColorTop = new Vector4(0.18f, 0.18f, 0.20f, 1.0f);
            EnumBgColorBottom = new Vector4(0.08f, 0.08f, 0.10f, 1.0f);
            EnumBorderColor = new Vector4(0.25f, 0.25f, 0.28f, 1.0f);
            EnumBorderHoverColor = new Vector4(0.35f, 0.55f, 0.95f, 1.0f);

            // Dropdown colors matching 100% of the current look
            DropdownBgColorTop = new Vector4(0.18f, 0.18f, 0.18f, 1.0f);
            DropdownBgColorBottom = new Vector4(0.10f, 0.10f, 0.10f, 1.0f);
            DropdownBorderColor = new Vector4(0.35f, 0.55f, 0.95f, 1.0f);
            DropdownHoverColor = new Vector4(0.35f, 0.55f, 0.95f, 0.4f);
            DropdownSelectionBarColor = new Vector4(0.35f, 0.55f, 0.95f, 1.0f);

            ScrollbarTrackTopColor = new Vector4(0.08f, 0.08f, 0.10f, 1.0f);
            ScrollbarTrackBottomColor = new Vector4(0.04f, 0.04f, 0.06f, 1.0f);
            ScrollbarTrackBorderColor = new Vector4(0.20f, 0.22f, 0.28f, 1.0f);
            ScrollbarThumbTopColor = new Vector4(0.38f, 0.40f, 0.46f, 0.65f);
            ScrollbarThumbBottomColor = new Vector4(0.24f, 0.26f, 0.32f, 0.65f);
            ScrollbarThumbHoverTopColor = new Vector4(0.52f, 0.56f, 0.64f, 0.88f);
            ScrollbarThumbHoverBottomColor = new Vector4(0.34f, 0.38f, 0.46f, 0.88f);
            ScrollbarThumbActiveTopColor = new Vector4(0.68f, 0.74f, 0.86f, 1.0f);
            ScrollbarThumbActiveBottomColor = new Vector4(0.42f, 0.50f, 0.66f, 1.0f);
            ScrollbarThumbBorderColor = new Vector4(0.50f, 0.54f, 0.62f, 0.45f);
            ScrollbarThumbActiveBorderColor = new Vector4(0.35f, 0.55f, 0.95f, 1.0f);
            ScrollbarThumbShadowColor = new Vector4(0.0f, 0.0f, 0.0f, 0.35f);

            PanelContentBgColor = PropRowValueBgColor;
            CategorySidebarIdleBgColor = new Vector4(0.12f, 0.12f, 0.15f, 1f);
            CategorySidebarHoverBgColor = new Vector4(0.20f, 0.20f, 0.25f, 1f);
            CategorySidebarSelectedBgColor = new Vector4(0.25f, 0.45f, 0.75f, 1f);
            CategorySidebarTextColor = Vector4.One;
            CategorySidebarSelectedTextColor = Vector4.One;
            CategorySidebarSeparatorColor = new Vector4(0.08f, 0.08f, 0.08f, 1f);
            HintTextColor = new Vector4(0.6f, 0.65f, 0.7f, 1f);
            TooltipBgColor = new Vector4(0.10f, 0.11f, 0.14f, 0.98f);
            TooltipBorderColor = TabActiveHeaderLineColor;
            TooltipTextColor = new Vector4(0.85f, 0.90f, 1f, 1f);
            TooltipNameBgColor = new Vector4(0.12f, 0.12f, 0.15f, 1f);
            TooltipNameBorderColor = new Vector4(0.5f, 0.5f, 0.5f, 1f);
            DropZoneBgColor = InputBgColor;
            DropZoneHoverBgColor = new Vector4(0.22f, 0.4f, 0.55f, 0.95f);
            DropZoneBorderColor = InputBorderColor;
            DropZoneHoverBorderColor = EnumBorderHoverColor;
            DropZoneTextColor = TextColor;
            DropZoneMutedTextColor = HintTextColor;
            TimelineBgColor = WindowBgColorBottom;
            TimelineSidebarBgColor = new Vector4(0.10f, 0.10f, 0.12f, 1f);
            TimelineTrackTopColor = new Vector4(0.18f, 0.18f, 0.22f, 1f);
            TimelineTrackBottomColor = new Vector4(0.14f, 0.14f, 0.18f, 1f);
            TimelineTrackSeparatorColor = new Vector4(1f, 1f, 1f, 0.1f);
            TimelineRulerTextColor = new Vector4(0.7f, 0.7f, 0.7f, 1f);
            TimelineMarqueeFillColor = new Vector4(0.35f, 0.55f, 0.95f, 0.22f);
            TimelineMarqueeBorderColor = new Vector4(0.55f, 0.78f, 1.0f, 0.95f);
            TimelineKeyframeFillColor = new Vector4(1.0f, 0.85f, 0.3f, 1f);
            TimelineKeyframeOutlineColor = new Vector4(0.05f, 0.05f, 0.07f, 0.95f);
            TimelinePlayheadColor = TabActiveHeaderLineColor;
            TimelinePlayheadOutlineColor = new Vector4(0.05f, 0.05f, 0.07f, 0.95f);
            TimelineSidebarRowTopColor = new Vector4(0.20f, 0.20f, 0.23f, 1f);
            TimelineSidebarRowBottomColor = new Vector4(0.12f, 0.12f, 0.14f, 1f);
            TimelineSidebarRowHoverTopColor = new Vector4(0.26f, 0.26f, 0.30f, 1f);
            TimelineSidebarRowHoverBottomColor = new Vector4(0.16f, 0.16f, 0.19f, 1f);
            TimelineSidebarRowSelectedOverlay = new Vector4(0.30f, 0.45f, 0.70f, 0.35f);
            TimelineSidebarTextColor = TextColor;
            TimelineSidebarSeparatorColor = new Vector4(0f, 0f, 0f, 0.35f);
            TimelineSidebarHighlightColor = new Vector4(1f, 1f, 1f, 0.06f);

            // Legacy values to preserve compatibility with existing checks
            ButtonColor = new Vector4(0.5f, 0.5f, 0.5f, 1.0f);
            ButtonHoverColor = new Vector4(0.7f, 0.7f, 0.7f, 1.0f);

            SetReaderDocumentPalette(
                new Vector4(WindowBgColorTop.X, WindowBgColorTop.Y, WindowBgColorTop.Z, 1f),
                TextColor,
                TabActiveHeaderLineColor);
        }
    }
}

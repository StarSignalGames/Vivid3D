using OpenTK.Mathematics;

namespace Virtual3D.UI
{
    /// <summary>Dark theme with solid fills — no chrome gradients or bevel highlights.</summary>
    public class ThemeDarkFlat : UITheme
    {
        public ThemeDarkFlat()
        {
            Name = "Dark Flat";
            TextColor = Vector4.One;
            TreeViewTextColor = Vector4.One;
            BackgroundColor = new Vector4(0.08f, 0.08f, 0.09f, 0.35f);
            TreeBright = new Vector4(1.0f, 1.0f, 1.0f, 0.025f);
            TreeDark = new Vector4(0.0f, 0.0f, 0.0f, 0.18f);
            CornerRadius = 8.0f;

            // Buttons sit slightly above the deep chrome
            ButtonNormalTopColor = new Vector4(0.14f, 0.14f, 0.15f, 1.0f);
            ButtonNormalBottomColor = ButtonNormalTopColor;
            ButtonNormalBorderColor = new Vector4(0.40f, 0.40f, 0.42f, 1.0f);
            ButtonNormalHighlightOpacity = 0.0f;

            ButtonHoverTopColor = new Vector4(0.18f, 0.18f, 0.20f, 1.0f);
            ButtonHoverBottomColor = ButtonHoverTopColor;
            ButtonHoverBorderColor = new Vector4(0.55f, 0.55f, 0.58f, 1.0f);
            ButtonHoverHighlightOpacity = 0.0f;

            ButtonPressedTopColor = new Vector4(0.10f, 0.10f, 0.11f, 1.0f);
            ButtonPressedBottomColor = ButtonPressedTopColor;
            ButtonPressedBorderColor = new Vector4(0.3f, 0.6f, 1.0f, 1.0f);
            ButtonPressedHighlightOpacity = 0.0f;

            ButtonSelectedBorderColor = new Vector4(0.2f, 0.4f, 0.8f, 1.0f);
            ButtonCornerRadius = 5.0f;
            ButtonTextColor = Vector4.One;
            ButtonIconColor = Vector4.One;
            SelectedTextColor = Vector4.One;

            IconButtonBgTopColor = new Vector4(0.12f, 0.13f, 0.16f, 1.0f);
            IconButtonBgBottomColor = IconButtonBgTopColor;
            IconButtonBorderColor = new Vector4(0.28f, 0.32f, 0.38f, 1.0f);
            IconButtonHoverBgTopColor = new Vector4(0.18f, 0.24f, 0.38f, 1.0f);
            IconButtonHoverBgBottomColor = IconButtonHoverBgTopColor;
            IconButtonHoverBorderColor = new Vector4(0.35f, 0.55f, 0.95f, 1.0f);
            IconButtonIconColor = Vector4.One;

            DragPreviewBgTopColor = new Vector4(0.08f, 0.09f, 0.11f, 0.96f);
            DragPreviewBgBottomColor = DragPreviewBgTopColor;
            DragPreviewBorderColor = new Vector4(0.35f, 0.55f, 0.95f, 0.9f);
            DragPreviewIconPlateColor = new Vector4(0.16f, 0.18f, 0.22f, 0.30f);
            DragPreviewTextColor = Vector4.One;

            WindowBgColorTop = new Vector4(0.07f, 0.07f, 0.08f, 0.97f);
            WindowBgColorBottom = WindowBgColorTop;
            WindowTitleBarColorTop = new Vector4(0.055f, 0.055f, 0.065f, 1.0f);
            WindowTitleBarColorBottom = WindowTitleBarColorTop;
            WindowBorderColor = new Vector4(0.28f, 0.28f, 0.30f, 1.0f);
            WindowTitleTextColor = Vector4.One;

            TabActiveTopColor = new Vector4(0.10f, 0.10f, 0.12f, 1.0f);
            TabActiveBottomColor = TabActiveTopColor;
            TabInactiveTopColor = new Vector4(0.05f, 0.05f, 0.06f, 1.0f);
            TabInactiveBottomColor = TabInactiveTopColor;
            TabActiveHeaderLineColor = new Vector4(0.35f, 0.55f, 0.95f, 1.0f);
            TabActiveTextColor = Vector4.One;
            TabInactiveTextColor = new Vector4(0.55f, 0.55f, 0.58f, 1.0f);

            TabGroupBgColor = new Vector4(0.05f, 0.05f, 0.06f, 1.0f);
            TabBarBgColorTop = new Vector4(0.04f, 0.04f, 0.05f, 1.0f);
            TabBarBgColorBottom = TabBarBgColorTop;
            TabBarSeparatorColor = new Vector4(0.14f, 0.14f, 0.16f, 1.0f);

            SplitterColor = new Vector4(0.18f, 0.18f, 0.20f, 1.0f);
            SplitterHoverColor = new Vector4(0.5f, 0.7f, 1.0f, 1.0f);

            ToolBarBgColorTop = new Vector4(0.055f, 0.055f, 0.06f, 1.0f);
            ToolBarBgColorBottom = ToolBarBgColorTop;
            ToolBarBorderColor = new Vector4(0.16f, 0.16f, 0.18f, 1.0f);
            ControlGroupBgColorTop = new Vector4(0.08f, 0.08f, 0.09f, 1.0f);
            ControlGroupBgColorBottom = ControlGroupBgColorTop;
            ControlGroupBorderColor = new Vector4(0.28f, 0.28f, 0.32f, 1.0f);
            ControlGroupTopHighlightOpacity = 0.0f;

            MenuBgColor = new Vector4(0.06f, 0.06f, 0.07f, 1.0f);
            MenuBorderColor = new Vector4(0.18f, 0.18f, 0.20f, 1.0f);
            MenuHoverBgColor = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);
            MenuSeparatorColor = new Vector4(0.16f, 0.16f, 0.18f, 1.0f);
            PanelSeparatorColor = new Vector4(0.32f, 0.36f, 0.42f, 0.85f);
            PanelSeparatorShadowColor = new Vector4(0.0f, 0.0f, 0.0f, 0.55f);

            SearchBarBgColor = new Vector4(0.05f, 0.05f, 0.06f, 1.0f);
            SearchBarFocusedBgColor = new Vector4(0.09f, 0.11f, 0.14f, 1.0f);
            SearchBarBorderColor = new Vector4(0.22f, 0.22f, 0.24f, 1.0f);
            SearchBarSelectionColor = new Vector4(0.1f, 0.4f, 0.7f, 0.6f);
            SearchBarCursorColor = Vector4.One;
            SearchBarTextColor = Vector4.One;
            SearchBarPlaceholderColor = new Vector4(0.45f, 0.45f, 0.48f, 1.0f);

            PropHeaderNormalColor = new Vector4(0.07f, 0.07f, 0.08f, 1.0f);
            PropHeaderHoverColor = new Vector4(0.11f, 0.11f, 0.12f, 1.0f);
            PropHeaderTextColor = new Vector4(0.82f, 0.82f, 0.84f, 1.0f);
            // Mid name / brighter value (quiet cool gray step, ~10–15% lift).
            PropRowLabelBgColor = new Vector4(0.20f, 0.22f, 0.27f, 1.0f);
            PropRowValueBgColor = new Vector4(0.34f, 0.36f, 0.42f, 1.0f);
            PropListHeaderTextColor = new Vector4(0.7f, 0.8f, 1.0f, 1.0f);

            ContentItemHoverBgTop = new Vector4(1.0f, 1.0f, 1.0f, 0.06f);
            ContentItemHoverBgBottom = ContentItemHoverBgTop;
            ContentItemHoverOutline = new Vector4(1.0f, 1.0f, 1.0f, 0.22f);
            ContentItemSelectedBgTop = new Vector4(0.22f, 0.34f, 0.55f, 0.5f);
            ContentItemSelectedBgBottom = ContentItemSelectedBgTop;
            ContentItemSelectedOutline = new Vector4(0.40f, 0.65f, 1.00f, 0.7f);

            InputBgColor = new Vector4(0.05f, 0.05f, 0.06f, 1.0f);
            InputFocusedBgColor = new Vector4(0.09f, 0.11f, 0.14f, 1.0f);
            InputBorderColor = new Vector4(0.22f, 0.22f, 0.24f, 1.0f);
            InputSelectionColor = new Vector4(0.1f, 0.4f, 0.7f, 0.6f);
            InputCursorColor = Vector4.One;

            EnumBgColorTop = new Vector4(0.08f, 0.08f, 0.09f, 1.0f);
            EnumBgColorBottom = EnumBgColorTop;
            EnumBorderColor = new Vector4(0.20f, 0.20f, 0.22f, 1.0f);
            EnumBorderHoverColor = new Vector4(0.35f, 0.55f, 0.95f, 1.0f);

            DropdownBgColorTop = new Vector4(0.07f, 0.07f, 0.08f, 1.0f);
            DropdownBgColorBottom = DropdownBgColorTop;
            DropdownBorderColor = new Vector4(0.35f, 0.55f, 0.95f, 1.0f);
            DropdownHoverColor = new Vector4(0.35f, 0.55f, 0.95f, 0.4f);
            DropdownSelectionBarColor = new Vector4(0.35f, 0.55f, 0.95f, 1.0f);

            ToggleOffBgTopColor = new Vector4(0.07f, 0.07f, 0.08f, 1.0f);
            ToggleOffBgBottomColor = ToggleOffBgTopColor;
            ToggleOnBgTopColor = new Vector4(0.18f, 0.36f, 0.70f, 1.0f);
            ToggleOnBgBottomColor = ToggleOnBgTopColor;

            SliderTrackBgTopColor = new Vector4(0.04f, 0.04f, 0.05f, 1.0f);
            SliderTrackBgBottomColor = SliderTrackBgTopColor;
            SliderFillTopColor = new Vector4(0.24f, 0.42f, 0.80f, 1.0f);
            SliderFillBottomColor = SliderFillTopColor;
            SliderHandleTopColor = new Vector4(0.82f, 0.85f, 0.91f, 1.0f);
            SliderHandleBottomColor = SliderHandleTopColor;
            SliderHandleHoverTopColor = new Vector4(0.90f, 0.925f, 0.97f, 1.0f);
            SliderHandleHoverBottomColor = SliderHandleHoverTopColor;

            ScrollbarTrackTopColor = new Vector4(0.035f, 0.035f, 0.04f, 1.0f);
            ScrollbarTrackBottomColor = ScrollbarTrackTopColor;
            ScrollbarTrackBorderColor = new Vector4(0.14f, 0.15f, 0.18f, 1.0f);
            ScrollbarThumbTopColor = new Vector4(0.24f, 0.26f, 0.30f, 0.65f);
            ScrollbarThumbBottomColor = ScrollbarThumbTopColor;
            ScrollbarThumbHoverTopColor = new Vector4(0.36f, 0.40f, 0.46f, 0.88f);
            ScrollbarThumbHoverBottomColor = ScrollbarThumbHoverTopColor;
            ScrollbarThumbActiveTopColor = new Vector4(0.48f, 0.55f, 0.68f, 1.0f);
            ScrollbarThumbActiveBottomColor = ScrollbarThumbActiveTopColor;
            ScrollbarThumbBorderColor = new Vector4(0.40f, 0.44f, 0.50f, 0.45f);
            ScrollbarThumbActiveBorderColor = new Vector4(0.35f, 0.55f, 0.95f, 1.0f);
            ScrollbarThumbShadowColor = new Vector4(0.0f, 0.0f, 0.0f, 0.0f);

            CheckboxBgTopColor = new Vector4(0.06f, 0.06f, 0.07f, 1.0f);
            CheckboxBgBottomColor = CheckboxBgTopColor;
            CheckboxCheckedTopColor = new Vector4(0.20f, 0.37f, 0.74f, 1.0f);
            CheckboxCheckedBottomColor = CheckboxCheckedTopColor;

            HubBgTopColor = new Vector4(0.035f, 0.04f, 0.05f, 1.0f);
            HubBgBottomColor = HubBgTopColor;
            HubCardTopColor = new Vector4(0.07f, 0.075f, 0.09f, 0.98f);
            HubCardBottomColor = HubCardTopColor;
            HubCardHoverTopColor = new Vector4(0.10f, 0.11f, 0.14f, 0.98f);
            HubCardHoverBottomColor = HubCardHoverTopColor;

            PanelContentBgColor = PropRowValueBgColor;
            CategorySidebarIdleBgColor = new Vector4(0.05f, 0.05f, 0.06f, 1f);
            CategorySidebarHoverBgColor = new Vector4(0.10f, 0.10f, 0.12f, 1f);
            CategorySidebarSelectedBgColor = new Vector4(0.20f, 0.36f, 0.62f, 1f);
            CategorySidebarTextColor = Vector4.One;
            CategorySidebarSelectedTextColor = Vector4.One;
            CategorySidebarSeparatorColor = new Vector4(0.04f, 0.04f, 0.04f, 1f);
            HintTextColor = new Vector4(0.55f, 0.58f, 0.62f, 1f);
            TooltipBgColor = new Vector4(0.06f, 0.07f, 0.09f, 0.98f);
            TooltipBorderColor = TabActiveHeaderLineColor;
            TooltipTextColor = new Vector4(0.85f, 0.90f, 1f, 1f);
            TooltipNameBgColor = new Vector4(0.07f, 0.07f, 0.09f, 1f);
            TooltipNameBorderColor = new Vector4(0.35f, 0.35f, 0.38f, 1f);
            DropZoneBgColor = InputBgColor;
            DropZoneHoverBgColor = new Vector4(0.14f, 0.28f, 0.40f, 0.95f);
            DropZoneBorderColor = InputBorderColor;
            DropZoneHoverBorderColor = EnumBorderHoverColor;
            DropZoneTextColor = TextColor;
            DropZoneMutedTextColor = HintTextColor;
            TimelineBgColor = WindowBgColorBottom;
            TimelineSidebarBgColor = new Vector4(0.05f, 0.05f, 0.06f, 1f);
            TimelineTrackTopColor = new Vector4(0.08f, 0.08f, 0.10f, 1f);
            TimelineTrackBottomColor = TimelineTrackTopColor;
            TimelineTrackSeparatorColor = new Vector4(1f, 1f, 1f, 0.08f);
            TimelineRulerTextColor = new Vector4(0.65f, 0.65f, 0.68f, 1f);
            TimelineMarqueeFillColor = new Vector4(0.35f, 0.55f, 0.95f, 0.22f);
            TimelineMarqueeBorderColor = new Vector4(0.55f, 0.78f, 1.0f, 0.95f);
            TimelineKeyframeFillColor = new Vector4(1.0f, 0.85f, 0.3f, 1f);
            TimelineKeyframeOutlineColor = new Vector4(0.03f, 0.03f, 0.04f, 0.95f);
            TimelinePlayheadColor = TabActiveHeaderLineColor;
            TimelinePlayheadOutlineColor = new Vector4(0.03f, 0.03f, 0.04f, 0.95f);
            TimelineSidebarRowTopColor = new Vector4(0.08f, 0.08f, 0.09f, 1f);
            TimelineSidebarRowBottomColor = TimelineSidebarRowTopColor;
            TimelineSidebarRowHoverTopColor = new Vector4(0.12f, 0.12f, 0.14f, 1f);
            TimelineSidebarRowHoverBottomColor = TimelineSidebarRowHoverTopColor;
            TimelineSidebarRowSelectedOverlay = new Vector4(0.30f, 0.45f, 0.70f, 0.35f);
            TimelineSidebarTextColor = TextColor;
            TimelineSidebarSeparatorColor = new Vector4(0f, 0f, 0f, 0.45f);
            TimelineSidebarHighlightColor = new Vector4(1f, 1f, 1f, 0.0f);

            ButtonColor = new Vector4(0.4f, 0.4f, 0.4f, 1.0f);
            ButtonHoverColor = new Vector4(0.55f, 0.55f, 0.55f, 1.0f);

            SetReaderDocumentPalette(
                new Vector4(WindowBgColorTop.X, WindowBgColorTop.Y, WindowBgColorTop.Z, 1f),
                TextColor,
                TabActiveHeaderLineColor);
        }
    }
}

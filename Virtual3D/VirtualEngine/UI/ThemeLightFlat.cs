using OpenTK.Mathematics;

namespace Virtual3D.UI
{
    /// <summary>Light theme with solid fills — no chrome gradients or bevel highlights.</summary>
    public class ThemeLightFlat : UITheme
    {
        public ThemeLightFlat()
        {
            Name = "Light Flat";
            TextColor = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);
            TreeViewTextColor = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);
            BackgroundColor = new Vector4(0.96f, 0.96f, 0.96f, 0.35f);
            TreeBright = new Vector4(0.98f, 0.98f, 0.98f, 1.0f);
            TreeDark = new Vector4(0.92f, 0.92f, 0.94f, 1.0f);
            CornerRadius = 8.0f;

            ButtonNormalTopColor = new Vector4(0.89f, 0.89f, 0.91f, 1.0f);
            ButtonNormalBottomColor = ButtonNormalTopColor;
            ButtonNormalBorderColor = new Vector4(0.70f, 0.70f, 0.72f, 1.0f);
            ButtonNormalHighlightOpacity = 0.0f;

            ButtonHoverTopColor = new Vector4(0.93f, 0.93f, 0.95f, 1.0f);
            ButtonHoverBottomColor = ButtonHoverTopColor;
            ButtonHoverBorderColor = new Vector4(0.60f, 0.60f, 0.62f, 1.0f);
            ButtonHoverHighlightOpacity = 0.0f;

            ButtonPressedTopColor = new Vector4(0.78f, 0.78f, 0.80f, 1.0f);
            ButtonPressedBottomColor = ButtonPressedTopColor;
            ButtonPressedBorderColor = new Vector4(0.35f, 0.55f, 0.95f, 1.0f);
            ButtonPressedHighlightOpacity = 0.0f;

            ButtonSelectedBorderColor = new Vector4(0.2f, 0.4f, 0.8f, 1.0f);
            ButtonCornerRadius = 5.0f;
            ButtonTextColor = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);
            ButtonIconColor = new Vector4(0.40f, 0.42f, 0.46f, 1.0f);
            SelectedTextColor = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);

            IconButtonBgTopColor = new Vector4(0.46f, 0.52f, 0.60f, 1.0f);
            IconButtonBgBottomColor = IconButtonBgTopColor;
            IconButtonBorderColor = new Vector4(0.34f, 0.40f, 0.48f, 1.0f);
            IconButtonHoverBgTopColor = new Vector4(0.35f, 0.50f, 0.815f, 1.0f);
            IconButtonHoverBgBottomColor = IconButtonHoverBgTopColor;
            IconButtonHoverBorderColor = new Vector4(0.35f, 0.55f, 0.95f, 1.0f);
            IconButtonIconColor = Vector4.One;

            DragPreviewBgTopColor = new Vector4(0.915f, 0.915f, 0.935f, 0.97f);
            DragPreviewBgBottomColor = DragPreviewBgTopColor;
            DragPreviewBorderColor = new Vector4(0.35f, 0.55f, 0.95f, 0.9f);
            DragPreviewIconPlateColor = new Vector4(0.22f, 0.24f, 0.30f, 0.30f);
            DragPreviewTextColor = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);

            WindowBgColorTop = new Vector4(0.925f, 0.925f, 0.94f, 0.98f);
            WindowBgColorBottom = WindowBgColorTop;
            WindowTitleBarColorTop = new Vector4(0.885f, 0.885f, 0.905f, 1.0f);
            WindowTitleBarColorBottom = WindowTitleBarColorTop;
            WindowBorderColor = new Vector4(0.75f, 0.75f, 0.78f, 1.0f);
            WindowTitleTextColor = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);

            TabActiveTopColor = new Vector4(0.925f, 0.925f, 0.94f, 1.0f);
            TabActiveBottomColor = TabActiveTopColor;
            TabInactiveTopColor = new Vector4(0.83f, 0.83f, 0.85f, 0.8f);
            TabInactiveBottomColor = TabInactiveTopColor;
            TabActiveHeaderLineColor = new Vector4(0.35f, 0.55f, 0.95f, 1.0f);
            TabActiveTextColor = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);
            TabInactiveTextColor = new Vector4(0.45f, 0.45f, 0.47f, 1.0f);

            TabGroupBgColor = new Vector4(0.88f, 0.88f, 0.90f, 1.0f);
            TabBarBgColorTop = new Vector4(0.86f, 0.86f, 0.88f, 1.0f);
            TabBarBgColorBottom = TabBarBgColorTop;
            TabBarSeparatorColor = new Vector4(0.75f, 0.75f, 0.78f, 1.0f);

            SplitterColor = new Vector4(0.75f, 0.75f, 0.78f, 1.0f);
            SplitterHoverColor = new Vector4(0.35f, 0.55f, 0.95f, 1.0f);

            ToolBarBgColorTop = new Vector4(0.90f, 0.90f, 0.92f, 1.0f);
            ToolBarBgColorBottom = ToolBarBgColorTop;
            ToolBarBorderColor = new Vector4(0.78f, 0.78f, 0.80f, 1.0f);
            ControlGroupBgColorTop = new Vector4(0.77f, 0.77f, 0.805f, 1.0f);
            ControlGroupBgColorBottom = ControlGroupBgColorTop;
            ControlGroupBorderColor = new Vector4(0.50f, 0.50f, 0.54f, 1.0f);
            ControlGroupTopHighlightOpacity = 0.0f;

            MenuBgColor = new Vector4(0.95f, 0.95f, 0.97f, 1.0f);
            MenuBorderColor = new Vector4(0.78f, 0.78f, 0.80f, 1.0f);
            MenuHoverBgColor = new Vector4(0.85f, 0.85f, 0.87f, 1.0f);
            MenuSeparatorColor = new Vector4(0.85f, 0.85f, 0.87f, 1.0f);
            PanelSeparatorColor = new Vector4(0.52f, 0.54f, 0.58f, 0.88f);
            PanelSeparatorShadowColor = new Vector4(0.0f, 0.0f, 0.0f, 0.14f);

            SearchBarBgColor = new Vector4(0.96f, 0.96f, 0.98f, 1.0f);
            SearchBarFocusedBgColor = new Vector4(1.0f, 1.0f, 1.0f, 1.0f);
            SearchBarBorderColor = new Vector4(0.70f, 0.70f, 0.72f, 1.0f);
            SearchBarSelectionColor = new Vector4(0.2f, 0.55f, 0.85f, 0.2f);
            SearchBarCursorColor = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);
            SearchBarTextColor = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);
            SearchBarPlaceholderColor = new Vector4(0.55f, 0.55f, 0.57f, 1.0f);

            PropHeaderNormalColor = new Vector4(0.85f, 0.85f, 0.87f, 1.0f);
            PropHeaderHoverColor = new Vector4(0.80f, 0.80f, 0.82f, 1.0f);
            PropHeaderTextColor = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);
            PropRowLabelBgColor = new Vector4(0.92f, 0.92f, 0.94f, 1.0f);
            PropRowValueBgColor = new Vector4(0.96f, 0.96f, 0.98f, 1.0f);
            PropListHeaderTextColor = new Vector4(0.20f, 0.40f, 0.80f, 1.0f);

            ContentItemHoverBgTop = new Vector4(0.0f, 0.0f, 0.0f, 0.035f);
            ContentItemHoverBgBottom = ContentItemHoverBgTop;
            ContentItemHoverOutline = new Vector4(0.0f, 0.0f, 0.0f, 0.15f);
            ContentItemSelectedBgTop = new Vector4(0.275f, 0.475f, 0.775f, 0.25f);
            ContentItemSelectedBgBottom = ContentItemSelectedBgTop;
            ContentItemSelectedOutline = new Vector4(0.35f, 0.55f, 0.85f, 0.6f);

            InputBgColor = new Vector4(0.96f, 0.96f, 0.98f, 1.0f);
            InputFocusedBgColor = new Vector4(1.0f, 1.0f, 1.0f, 1.0f);
            InputBorderColor = new Vector4(0.70f, 0.70f, 0.72f, 1.0f);
            InputSelectionColor = new Vector4(0.2f, 0.55f, 0.85f, 0.2f);
            InputCursorColor = new Vector4(0.12f, 0.12f, 0.14f, 1.0f);

            EnumBgColorTop = new Vector4(0.91f, 0.91f, 0.93f, 1.0f);
            EnumBgColorBottom = EnumBgColorTop;
            EnumBorderColor = new Vector4(0.70f, 0.70f, 0.72f, 1.0f);
            EnumBorderHoverColor = new Vector4(0.35f, 0.55f, 0.95f, 1.0f);

            DropdownBgColorTop = new Vector4(0.93f, 0.93f, 0.95f, 1.0f);
            DropdownBgColorBottom = DropdownBgColorTop;
            DropdownBorderColor = new Vector4(0.70f, 0.70f, 0.72f, 1.0f);
            DropdownHoverColor = new Vector4(0.35f, 0.55f, 0.95f, 0.15f);
            DropdownSelectionBarColor = new Vector4(0.35f, 0.55f, 0.95f, 1.0f);

            ToggleOffBgTopColor = new Vector4(0.82f, 0.82f, 0.84f, 1.0f);
            ToggleOffBgBottomColor = ToggleOffBgTopColor;
            ToggleOffBorderColor = new Vector4(0.65f, 0.65f, 0.68f, 1.0f);
            ToggleOnBgTopColor = new Vector4(0.35f, 0.55f, 0.90f, 1.0f);
            ToggleOnBgBottomColor = ToggleOnBgTopColor;
            ToggleThumbShadowColor = new Vector4(0.0f, 0.0f, 0.0f, 0.12f);

            SliderTrackBgTopColor = new Vector4(0.86f, 0.86f, 0.88f, 1.0f);
            SliderTrackBgBottomColor = SliderTrackBgTopColor;
            SliderTrackBorderColor = new Vector4(0.70f, 0.70f, 0.74f, 1.0f);
            SliderFillTopColor = new Vector4(0.35f, 0.55f, 0.90f, 1.0f);
            SliderFillBottomColor = SliderFillTopColor;
            SliderHandleTopColor = new Vector4(0.98f, 0.98f, 1.0f, 1.0f);
            SliderHandleBottomColor = SliderHandleTopColor;
            SliderHandleHoverTopColor = Vector4.One;
            SliderHandleHoverBottomColor = SliderHandleHoverTopColor;

            ScrollbarTrackTopColor = new Vector4(0.87f, 0.87f, 0.89f, 1.0f);
            ScrollbarTrackBottomColor = ScrollbarTrackTopColor;
            ScrollbarTrackBorderColor = new Vector4(0.72f, 0.74f, 0.78f, 1.0f);
            ScrollbarThumbTopColor = new Vector4(0.70f, 0.72f, 0.76f, 0.70f);
            ScrollbarThumbBottomColor = ScrollbarThumbTopColor;
            ScrollbarThumbHoverTopColor = new Vector4(0.79f, 0.81f, 0.86f, 0.92f);
            ScrollbarThumbHoverBottomColor = ScrollbarThumbHoverTopColor;
            ScrollbarThumbActiveTopColor = new Vector4(0.83f, 0.87f, 0.94f, 1.0f);
            ScrollbarThumbActiveBottomColor = ScrollbarThumbActiveTopColor;
            ScrollbarThumbBorderColor = new Vector4(0.58f, 0.60f, 0.66f, 0.55f);
            ScrollbarThumbActiveBorderColor = new Vector4(0.35f, 0.55f, 0.95f, 1.0f);
            ScrollbarThumbShadowColor = new Vector4(0.0f, 0.0f, 0.0f, 0.0f);

            CheckboxBgTopColor = new Vector4(0.94f, 0.94f, 0.96f, 1.0f);
            CheckboxBgBottomColor = CheckboxBgTopColor;
            CheckboxBorderColor = new Vector4(0.70f, 0.70f, 0.74f, 1.0f);
            CheckboxCheckedTopColor = new Vector4(0.35f, 0.55f, 0.90f, 1.0f);
            CheckboxCheckedBottomColor = CheckboxCheckedTopColor;

            HubBgTopColor = new Vector4(0.91f, 0.91f, 0.93f, 1.0f);
            HubBgBottomColor = HubBgTopColor;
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
            HubCardTopColor = new Vector4(0.93f, 0.93f, 0.95f, 0.98f);
            HubCardBottomColor = HubCardTopColor;
            HubCardHoverTopColor = new Vector4(0.965f, 0.965f, 0.98f, 0.98f);
            HubCardHoverBottomColor = HubCardHoverTopColor;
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
            TimelineTrackTopColor = new Vector4(0.87f, 0.87f, 0.89f, 1f);
            TimelineTrackBottomColor = TimelineTrackTopColor;
            TimelineTrackSeparatorColor = new Vector4(0.35f, 0.55f, 0.95f, 0.12f);
            TimelineRulerTextColor = TextColor;
            TimelineMarqueeFillColor = new Vector4(0.20f, 0.45f, 0.90f, 0.28f);
            TimelineMarqueeBorderColor = new Vector4(0.15f, 0.40f, 0.85f, 1.0f);
            TimelineKeyframeFillColor = new Vector4(0.95f, 0.72f, 0.12f, 1f);
            TimelineKeyframeOutlineColor = new Vector4(0.12f, 0.12f, 0.14f, 0.95f);
            TimelinePlayheadColor = TabActiveHeaderLineColor;
            TimelinePlayheadOutlineColor = new Vector4(0.12f, 0.12f, 0.14f, 0.95f);
            TimelineSidebarRowTopColor = new Vector4(0.88f, 0.88f, 0.90f, 1f);
            TimelineSidebarRowBottomColor = TimelineSidebarRowTopColor;
            TimelineSidebarRowHoverTopColor = new Vector4(0.84f, 0.87f, 0.94f, 1f);
            TimelineSidebarRowHoverBottomColor = TimelineSidebarRowHoverTopColor;
            TimelineSidebarRowSelectedOverlay = new Vector4(0.35f, 0.55f, 0.95f, 0.22f);
            TimelineSidebarTextColor = TextColor;
            TimelineSidebarSeparatorColor = new Vector4(0.55f, 0.55f, 0.58f, 0.55f);
            TimelineSidebarHighlightColor = new Vector4(1f, 1f, 1f, 0.0f);

            ButtonColor = new Vector4(0.92f, 0.92f, 0.94f, 1.0f);
            ButtonHoverColor = new Vector4(0.96f, 0.96f, 0.98f, 1.0f);

            SetReaderDocumentPalette(
                new Vector4(WindowBgColorTop.X, WindowBgColorTop.Y, WindowBgColorTop.Z, 1f),
                TextColor,
                TabActiveHeaderLineColor);
        }
    }
}

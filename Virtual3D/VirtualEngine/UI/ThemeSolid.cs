using OpenTK.Mathematics;

namespace Virtual3D.UI
{
    /// <summary>Tactical UI inspired by Metal Gear Solid — olive drab, codec green, and amber menu accents.</summary>
    public class ThemeSolid : UITheme
    {
        public ThemeSolid()
        {
            Name = "Solid";
            TextColor = new Vector4(0.78f, 0.88f, 0.74f, 1.0f);
            TreeViewTextColor = new Vector4(0.72f, 0.84f, 0.68f, 1.0f);
            BackgroundColor = new Vector4(0.08f, 0.12f, 0.09f, 0.55f);
            TreeBright = new Vector4(0.14f, 0.20f, 0.14f, 1.0f);
            TreeDark = new Vector4(0.06f, 0.09f, 0.07f, 1.0f);
            CornerRadius = 3.0f;

            ButtonNormalTopColor = new Vector4(0.22f, 0.30f, 0.22f, 1.0f);
            ButtonNormalBottomColor = new Vector4(0.12f, 0.17f, 0.12f, 1.0f);
            ButtonNormalBorderColor = new Vector4(0.34f, 0.44f, 0.32f, 1.0f);
            ButtonNormalHighlightOpacity = 0.12f;

            ButtonHoverTopColor = new Vector4(0.28f, 0.38f, 0.26f, 1.0f);
            ButtonHoverBottomColor = new Vector4(0.16f, 0.22f, 0.15f, 1.0f);
            ButtonHoverBorderColor = new Vector4(0.52f, 0.88f, 0.34f, 1.0f);
            ButtonHoverHighlightOpacity = 0.20f;

            ButtonPressedTopColor = new Vector4(0.10f, 0.14f, 0.10f, 1.0f);
            ButtonPressedBottomColor = new Vector4(0.06f, 0.09f, 0.06f, 1.0f);
            ButtonPressedBorderColor = new Vector4(0.92f, 0.62f, 0.18f, 1.0f);
            ButtonPressedHighlightOpacity = 0.0f;

            ButtonSelectedBorderColor = new Vector4(0.52f, 0.88f, 0.34f, 1.0f);
            ButtonCornerRadius = 2.0f;
            ButtonTextColor = new Vector4(0.84f, 0.92f, 0.80f, 1.0f);
            ButtonIconColor = new Vector4(0.72f, 0.86f, 0.66f, 1.0f);
            SelectedTextColor = new Vector4(0.95f, 0.98f, 0.92f, 1.0f);

            IconButtonBgTopColor = new Vector4(0.20f, 0.28f, 0.18f, 1.0f);
            IconButtonBgBottomColor = new Vector4(0.10f, 0.14f, 0.10f, 1.0f);
            IconButtonBorderColor = new Vector4(0.36f, 0.48f, 0.32f, 1.0f);
            IconButtonHoverBgTopColor = new Vector4(0.26f, 0.38f, 0.20f, 1.0f);
            IconButtonHoverBgBottomColor = new Vector4(0.14f, 0.20f, 0.12f, 1.0f);
            IconButtonHoverBorderColor = new Vector4(0.52f, 0.88f, 0.34f, 1.0f);
            IconButtonIconColor = new Vector4(0.88f, 0.94f, 0.82f, 1.0f);

            DragPreviewBgTopColor = new Vector4(0.16f, 0.22f, 0.15f, 0.97f);
            DragPreviewBgBottomColor = new Vector4(0.08f, 0.11f, 0.08f, 0.97f);
            DragPreviewBorderColor = new Vector4(0.92f, 0.62f, 0.18f, 0.9f);
            DragPreviewIconPlateColor = new Vector4(0.04f, 0.06f, 0.04f, 0.55f);
            DragPreviewTextColor = new Vector4(0.82f, 0.92f, 0.76f, 1.0f);

            WindowBgColorTop = new Vector4(0.12f, 0.17f, 0.12f, 0.98f);
            WindowBgColorBottom = new Vector4(0.06f, 0.09f, 0.06f, 0.98f);
            WindowTitleBarColorTop = new Vector4(0.16f, 0.22f, 0.15f, 1.0f);
            WindowTitleBarColorBottom = new Vector4(0.08f, 0.12f, 0.08f, 1.0f);
            WindowBorderColor = new Vector4(0.36f, 0.48f, 0.32f, 1.0f);
            WindowTitleTextColor = new Vector4(0.92f, 0.96f, 0.86f, 1.0f);

            TabActiveTopColor = new Vector4(0.18f, 0.25f, 0.17f, 1.0f);
            TabActiveBottomColor = new Vector4(0.10f, 0.14f, 0.10f, 1.0f);
            TabInactiveTopColor = new Vector4(0.12f, 0.16f, 0.11f, 0.85f);
            TabInactiveBottomColor = new Vector4(0.07f, 0.10f, 0.07f, 0.85f);
            TabActiveHeaderLineColor = new Vector4(0.92f, 0.62f, 0.18f, 1.0f);
            TabActiveTextColor = new Vector4(0.88f, 0.94f, 0.82f, 1.0f);
            TabInactiveTextColor = new Vector4(0.48f, 0.58f, 0.44f, 1.0f);

            TabGroupBgColor = new Vector4(0.07f, 0.10f, 0.07f, 1.0f);
            TabBarBgColorTop = new Vector4(0.12f, 0.17f, 0.12f, 1.0f);
            TabBarBgColorBottom = new Vector4(0.06f, 0.09f, 0.06f, 1.0f);
            TabBarSeparatorColor = new Vector4(0.24f, 0.32f, 0.22f, 1.0f);

            SplitterColor = new Vector4(0.28f, 0.38f, 0.24f, 1.0f);
            SplitterHoverColor = new Vector4(0.52f, 0.88f, 0.34f, 1.0f);

            ToolBarBgColorTop = new Vector4(0.14f, 0.19f, 0.13f, 1.0f);
            ToolBarBgColorBottom = new Vector4(0.08f, 0.11f, 0.08f, 1.0f);
            ToolBarBorderColor = new Vector4(0.28f, 0.38f, 0.24f, 1.0f);
            ControlGroupBgColorTop = new Vector4(0.20f, 0.28f, 0.18f, 1.0f);
            ControlGroupBgColorBottom = new Vector4(0.08f, 0.11f, 0.08f, 1.0f);
            ControlGroupBorderColor = new Vector4(0.52f, 0.88f, 0.34f, 0.55f);
            ControlGroupTopHighlightOpacity = 0.10f;

            MenuBgColor = new Vector4(0.10f, 0.14f, 0.10f, 1.0f);
            MenuBorderColor = new Vector4(0.28f, 0.38f, 0.24f, 1.0f);
            MenuHoverBgColor = new Vector4(0.20f, 0.28f, 0.18f, 1.0f);
            MenuSeparatorColor = new Vector4(0.20f, 0.28f, 0.18f, 1.0f);
            PanelSeparatorColor = new Vector4(0.52f, 0.88f, 0.34f, 0.75f);
            PanelSeparatorShadowColor = new Vector4(0.0f, 0.0f, 0.0f, 0.55f);

            SearchBarBgColor = new Vector4(0.08f, 0.11f, 0.08f, 1.0f);
            SearchBarFocusedBgColor = new Vector4(0.12f, 0.17f, 0.12f, 1.0f);
            SearchBarBorderColor = new Vector4(0.32f, 0.42f, 0.28f, 1.0f);
            SearchBarSelectionColor = new Vector4(0.52f, 0.88f, 0.34f, 0.35f);
            SearchBarCursorColor = new Vector4(0.52f, 0.88f, 0.34f, 1.0f);
            SearchBarTextColor = new Vector4(0.84f, 0.92f, 0.80f, 1.0f);
            SearchBarPlaceholderColor = new Vector4(0.42f, 0.52f, 0.38f, 1.0f);

            PropHeaderNormalColor = new Vector4(0.16f, 0.22f, 0.15f, 1.0f);
            PropHeaderHoverColor = new Vector4(0.22f, 0.30f, 0.20f, 1.0f);
            PropHeaderTextColor = new Vector4(0.82f, 0.90f, 0.76f, 1.0f);
            PropRowLabelBgColor = new Vector4(0.10f, 0.14f, 0.10f, 1.0f);
            PropRowValueBgColor = new Vector4(0.14f, 0.19f, 0.13f, 1.0f);
            PropListHeaderTextColor = new Vector4(0.92f, 0.62f, 0.18f, 1.0f);

            ToggleOffBgTopColor = new Vector4(0.14f, 0.19f, 0.13f, 1.0f);
            ToggleOffBgBottomColor = new Vector4(0.08f, 0.11f, 0.08f, 1.0f);
            ToggleOffBorderColor = new Vector4(0.28f, 0.38f, 0.24f, 1.0f);
            ToggleOnBgTopColor = new Vector4(0.30f, 0.52f, 0.22f, 1.0f);
            ToggleOnBgBottomColor = new Vector4(0.16f, 0.30f, 0.12f, 1.0f);
            ToggleOnBorderColor = new Vector4(0.52f, 0.88f, 0.34f, 1.0f);
            ToggleThumbColor = new Vector4(0.92f, 0.96f, 0.88f, 1.0f);
            ToggleThumbShadowColor = new Vector4(0.0f, 0.0f, 0.0f, 0.40f);
            ToggleHoverGlowColor = new Vector4(0.52f, 0.88f, 0.34f, 0.18f);

            SliderTrackBgTopColor = new Vector4(0.10f, 0.14f, 0.10f, 1.0f);
            SliderTrackBgBottomColor = new Vector4(0.06f, 0.09f, 0.06f, 1.0f);
            SliderTrackBorderColor = new Vector4(0.24f, 0.32f, 0.22f, 1.0f);
            SliderFillTopColor = new Vector4(0.42f, 0.72f, 0.28f, 1.0f);
            SliderFillBottomColor = new Vector4(0.24f, 0.48f, 0.16f, 1.0f);
            SliderHandleTopColor = new Vector4(0.88f, 0.92f, 0.82f, 1.0f);
            SliderHandleBottomColor = new Vector4(0.62f, 0.70f, 0.58f, 1.0f);
            SliderHandleBorderColor = new Vector4(0.36f, 0.48f, 0.32f, 1.0f);
            SliderHandleHoverTopColor = new Vector4(0.94f, 0.96f, 0.88f, 1.0f);
            SliderHandleHoverBottomColor = new Vector4(0.72f, 0.78f, 0.66f, 1.0f);
            SliderHandleActiveBorderColor = new Vector4(0.92f, 0.62f, 0.18f, 1.0f);

            ScrollbarTrackTopColor = new Vector4(0.10f, 0.14f, 0.10f, 1.0f);
            ScrollbarTrackBottomColor = new Vector4(0.06f, 0.09f, 0.06f, 1.0f);
            ScrollbarTrackBorderColor = new Vector4(0.22f, 0.30f, 0.20f, 1.0f);
            ScrollbarThumbTopColor = new Vector4(0.28f, 0.38f, 0.24f, 0.78f);
            ScrollbarThumbBottomColor = new Vector4(0.16f, 0.22f, 0.15f, 0.78f);
            ScrollbarThumbHoverTopColor = new Vector4(0.36f, 0.52f, 0.28f, 0.92f);
            ScrollbarThumbHoverBottomColor = new Vector4(0.20f, 0.30f, 0.16f, 0.92f);
            ScrollbarThumbActiveTopColor = new Vector4(0.52f, 0.88f, 0.34f, 1.0f);
            ScrollbarThumbActiveBottomColor = new Vector4(0.30f, 0.52f, 0.20f, 1.0f);
            ScrollbarThumbBorderColor = new Vector4(0.32f, 0.42f, 0.28f, 0.55f);
            ScrollbarThumbActiveBorderColor = new Vector4(0.92f, 0.62f, 0.18f, 1.0f);
            ScrollbarThumbShadowColor = new Vector4(0.0f, 0.0f, 0.0f, 0.35f);

            CheckboxBgTopColor = new Vector4(0.12f, 0.17f, 0.12f, 1.0f);
            CheckboxBgBottomColor = new Vector4(0.07f, 0.10f, 0.07f, 1.0f);
            CheckboxBorderColor = new Vector4(0.30f, 0.40f, 0.26f, 1.0f);
            CheckboxHoverBorderColor = new Vector4(0.52f, 0.88f, 0.34f, 1.0f);
            CheckboxCheckedTopColor = new Vector4(0.30f, 0.52f, 0.22f, 1.0f);
            CheckboxCheckedBottomColor = new Vector4(0.16f, 0.30f, 0.12f, 1.0f);
            CheckboxCheckColor = new Vector4(0.94f, 0.98f, 0.90f, 1.0f);

            ContentItemHoverBgTop = new Vector4(0.52f, 0.88f, 0.34f, 0.18f);
            ContentItemHoverBgBottom = new Vector4(0.52f, 0.88f, 0.34f, 0.04f);
            ContentItemHoverOutline = new Vector4(0.52f, 0.88f, 0.34f, 0.35f);
            ContentItemSelectedBgTop = new Vector4(0.92f, 0.62f, 0.18f, 0.42f);
            ContentItemSelectedBgBottom = new Vector4(0.52f, 0.34f, 0.08f, 0.28f);
            ContentItemSelectedOutline = new Vector4(0.92f, 0.62f, 0.18f, 0.75f);

            InputBgColor = new Vector4(0.08f, 0.11f, 0.08f, 1.0f);
            InputFocusedBgColor = new Vector4(0.12f, 0.17f, 0.12f, 1.0f);
            InputBorderColor = new Vector4(0.30f, 0.40f, 0.26f, 1.0f);
            InputSelectionColor = new Vector4(0.52f, 0.88f, 0.34f, 0.35f);
            InputCursorColor = new Vector4(0.52f, 0.88f, 0.34f, 1.0f);

            EnumBgColorTop = new Vector4(0.14f, 0.19f, 0.13f, 1.0f);
            EnumBgColorBottom = new Vector4(0.08f, 0.11f, 0.08f, 1.0f);
            EnumBorderColor = new Vector4(0.28f, 0.38f, 0.24f, 1.0f);
            EnumBorderHoverColor = new Vector4(0.52f, 0.88f, 0.34f, 1.0f);

            DropdownBgColorTop = new Vector4(0.14f, 0.19f, 0.13f, 1.0f);
            DropdownBgColorBottom = new Vector4(0.08f, 0.11f, 0.08f, 1.0f);
            DropdownBorderColor = new Vector4(0.36f, 0.48f, 0.32f, 1.0f);
            DropdownHoverColor = new Vector4(0.52f, 0.88f, 0.34f, 0.22f);
            DropdownSelectionBarColor = new Vector4(0.92f, 0.62f, 0.18f, 1.0f);

            HubBgTopColor = new Vector4(0.10f, 0.14f, 0.10f, 1.0f);
            HubBgBottomColor = new Vector4(0.05f, 0.08f, 0.05f, 1.0f);
            HubOverlayColor = new Vector4(0.0f, 0.0f, 0.0f, 0.35f);
            HubSeparatorColor = new Vector4(0.28f, 0.38f, 0.24f, 0.55f);
            HubFooterBgColor = new Vector4(0.07f, 0.10f, 0.07f, 0.94f);
            HubSidebarDividerColor = new Vector4(0.20f, 0.28f, 0.18f, 0.5f);
            HubAccentColor = new Vector4(0.52f, 0.88f, 0.34f, 1.0f);
            HubTitleTextColor = new Vector4(0.90f, 0.95f, 0.86f, 1.0f);
            HubSubtitleTextColor = new Vector4(0.58f, 0.68f, 0.52f, 1.0f);
            HubProjectPathTextColor = new Vector4(0.58f, 0.68f, 0.52f, 1.0f);
            HubMutedTextColor = new Vector4(0.46f, 0.56f, 0.42f, 1.0f);
            HubSidebarSelectedBgColor = new Vector4(0.18f, 0.26f, 0.16f, 0.95f);
            HubSidebarHoverBgColor = new Vector4(0.14f, 0.20f, 0.13f, 0.85f);
            HubSidebarIdleBgColor = new Vector4(0.08f, 0.11f, 0.08f, 0.4f);
            HubSidebarSelectedTextColor = new Vector4(0.92f, 0.96f, 0.86f, 1.0f);
            HubSidebarTextColor = new Vector4(0.62f, 0.72f, 0.58f, 0.95f);
            HubSectionHeaderTextColor = new Vector4(0.92f, 0.62f, 0.18f, 0.95f);
            HubCardTopColor = new Vector4(0.14f, 0.19f, 0.13f, 0.98f);
            HubCardBottomColor = new Vector4(0.08f, 0.11f, 0.08f, 0.98f);
            HubCardHoverTopColor = new Vector4(0.20f, 0.28f, 0.18f, 0.98f);
            HubCardHoverBottomColor = new Vector4(0.10f, 0.14f, 0.10f, 0.98f);
            HubCardBorderColor = new Vector4(0.34f, 0.46f, 0.30f, 0.9f);
            HubCardTitleTextColor = new Vector4(0.88f, 0.94f, 0.82f, 1.0f);
            HubCardDescTextColor = new Vector4(0.58f, 0.68f, 0.52f, 0.95f);

            PanelContentBgColor = PropRowValueBgColor;
            CategorySidebarIdleBgColor = HubSidebarIdleBgColor;
            CategorySidebarHoverBgColor = HubSidebarHoverBgColor;
            CategorySidebarSelectedBgColor = HubSidebarSelectedBgColor;
            CategorySidebarTextColor = HubSidebarTextColor;
            CategorySidebarSelectedTextColor = HubSidebarSelectedTextColor;
            CategorySidebarSeparatorColor = new Vector4(0.34f, 0.46f, 0.30f, 0.55f);
            HintTextColor = HubMutedTextColor;
            TooltipBgColor = new Vector4(0.10f, 0.14f, 0.10f, 0.98f);
            TooltipBorderColor = ButtonSelectedBorderColor;
            TooltipTextColor = TextColor;
            TooltipNameBgColor = new Vector4(0.08f, 0.11f, 0.08f, 1f);
            TooltipNameBorderColor = EnumBorderColor;
            DropZoneBgColor = InputBgColor;
            DropZoneHoverBgColor = new Vector4(0.20f, 0.30f, 0.18f, 0.95f);
            DropZoneBorderColor = InputBorderColor;
            DropZoneHoverBorderColor = ButtonSelectedBorderColor;
            DropZoneTextColor = TextColor;
            DropZoneMutedTextColor = HubMutedTextColor;
            TimelineBgColor = WindowBgColorBottom;
            TimelineSidebarBgColor = new Vector4(0.06f, 0.09f, 0.07f, 1f);
            TimelineTrackTopColor = new Vector4(0.16f, 0.22f, 0.15f, 1f);
            TimelineTrackBottomColor = new Vector4(0.10f, 0.14f, 0.10f, 1f);
            TimelineTrackSeparatorColor = new Vector4(0.52f, 0.88f, 0.34f, 0.12f);
            TimelineRulerTextColor = new Vector4(0.62f, 0.72f, 0.58f, 1f);
            TimelineMarqueeFillColor = new Vector4(0.92f, 0.62f, 0.18f, 0.28f);
            TimelineMarqueeBorderColor = new Vector4(1.0f, 0.75f, 0.25f, 1.0f);
            TimelineKeyframeFillColor = new Vector4(0.92f, 0.62f, 0.18f, 1f);
            TimelineKeyframeOutlineColor = new Vector4(0.04f, 0.06f, 0.04f, 0.95f);
            TimelinePlayheadColor = ButtonSelectedBorderColor;
            TimelinePlayheadOutlineColor = new Vector4(0.04f, 0.06f, 0.04f, 0.95f);
            TimelineSidebarRowTopColor = new Vector4(0.18f, 0.24f, 0.16f, 1f);
            TimelineSidebarRowBottomColor = new Vector4(0.10f, 0.14f, 0.10f, 1f);
            TimelineSidebarRowHoverTopColor = new Vector4(0.24f, 0.32f, 0.20f, 1f);
            TimelineSidebarRowHoverBottomColor = new Vector4(0.14f, 0.20f, 0.13f, 1f);
            TimelineSidebarRowSelectedOverlay = new Vector4(0.92f, 0.62f, 0.18f, 0.28f);
            TimelineSidebarTextColor = TextColor;
            TimelineSidebarSeparatorColor = new Vector4(0f, 0f, 0f, 0.40f);
            TimelineSidebarHighlightColor = new Vector4(0.84f, 0.92f, 0.80f, 0.06f);

            ButtonColor = new Vector4(0.22f, 0.30f, 0.22f, 1.0f);
            ButtonHoverColor = new Vector4(0.28f, 0.38f, 0.26f, 1.0f);

            SetReaderDocumentPalette(
                new Vector4(WindowBgColorTop.X, WindowBgColorTop.Y, WindowBgColorTop.Z, 1f),
                TextColor,
                TabActiveHeaderLineColor);
        }
    }
}

using System;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using Virtual3D.UI;
using Virtual3D.World;
using VirtualEditor;
using VirtualEditor.Localization;
using VirtualEditor.Navigation;

namespace VirtualEditor.UI
{
    public class INavigationDialog : IWindow
    {
        private const float ContentWidth = 460f;
        private const float ContentHeight = 436f;

        private NumberInput _txtCellSize;
        private NumberInput _txtAgentHeight;
        private NumberInput _txtAgentRadius;
        private NumberInput _txtOffsetY;
        private NumberInput _txtMaxSlope;
        private ICheckbox _chkUseGpu;
        private ICheckbox _chkPreviewNav;
        private ICheckbox _chkShowInfluences;
        private NumberInput _txtInfluenceRadius;
        private NumberInput _txtInfluenceStrength;
        private TextLabel _lblStatus;
        private TextLabel _lblInfluenceCount;

        public INavigationDialog()
        {
            Title = Loc.T("Navigation");
            Size = new Vector2(ContentWidth + 30, ContentHeight + 42);
            ShowCloseButton = true;
            IsResizable = false;
            BackgroundColor = new Vector4(0.15f, 0.15f, 0.18f, 1.0f);

            var root = new IVBox
            {
                Padding = new Vector4(15, 15, 15, 15),
                Interval = 8,
                AutoSizeChildren = false,
                Size = new Vector2(ContentWidth, ContentHeight)
            };

            root.AddChild(new TextLabel
            {
                Text = Loc.T("Bake a nav mesh from static scene geometry and tune influence volumes."),
                Size = new Vector2(ContentWidth, 34),
                TextScale = 0.62f
            });

            root.AddChild(SectionLabel(Loc.T("Bake Settings")));
            _txtCellSize = AddNumericField(root, Loc.T("Cell Size"), NavigationEditor.Settings.CellSize, 0.1f, 4f);
            _txtAgentHeight = AddNumericField(root, Loc.T("Agent Height"), NavigationEditor.Settings.AgentHeight, 0.5f, 8f);
            _txtAgentRadius = AddNumericField(root, Loc.T("Agent Radius"), NavigationEditor.Settings.AgentRadius, 0.1f, 4f);
            _txtOffsetY = AddNumericField(root, Loc.T("Floor Offset"), NavigationEditor.Settings.OffsetY, 0f, 1f);
            _txtMaxSlope = AddNumericField(root, Loc.T("Max Slope"), NavigationEditor.Settings.MaxSlope, 5f, 75f);
            _chkUseGpu = AddCheckboxRow(root, Loc.T("Use GPU Baker"), NavigationEditor.Settings.UseGPU);

            root.AddChild(SectionLabel(Loc.T("Display")));
            _chkPreviewNav = AddCheckboxRow(root, Loc.T("Preview Nav"), NavigationEditor.PreviewNav);
            _chkPreviewNav.OnValueChanged = v => NavigationEditor.SetPreviewNav(EditorGlobals.CurrentGraph, v);
            _chkShowInfluences = AddCheckboxRow(root, Loc.T("Show Influence Volumes"), NavigationEditor.ShowInfluences);
            _chkShowInfluences.OnValueChanged = v => NavigationEditor.ShowInfluences = v;
            var chkShowPath = AddCheckboxRow(root, Loc.T("Show Agent Path"), NavigationEditor.ShowNavPath);
            chkShowPath.OnValueChanged = v => NavigationEditor.ShowNavPath = v;

            var previewRow = new IHBox { Size = new Vector2(ContentWidth, 28), Interval = 8, AutoSizeChildren = false };
            var btnPreviewNav = new IButton
            {
                Text = Loc.T("Preview Navigation Mesh"),
                Size = new Vector2(200, 28),
                TextScale = 0.68f,
                Color = new Vector4(0.2f, 0.35f, 0.5f, 1.0f)
            };
            btnPreviewNav.OnClick = () =>
            {
                _chkPreviewNav.IsChecked = true;
                _lblStatus.Text = NavigationEditor.RebuildPreviewMessage(EditorGlobals.CurrentGraph) ?? Loc.T("Preview failed.");
            };
            previewRow.AddChild(btnPreviewNav);
            root.AddChild(previewRow);

            root.AddChild(SectionLabel(Loc.T("Influences")));
            _txtInfluenceRadius = AddNumericField(root, Loc.T("Influence Radius"), 6f, 1f, 50f);
            _txtInfluenceStrength = AddNumericField(root, Loc.T("Influence Strength"), -5f, -50f, 50f);
            _lblInfluenceCount = new TextLabel
            {
                Text = InfluenceCountText(),
                Size = new Vector2(ContentWidth, 20),
                TextScale = 0.65f
            };
            root.AddChild(_lblInfluenceCount);

            var influenceRow = new IHBox { Size = new Vector2(ContentWidth, 28), Interval = 8, AutoSizeChildren = false };
            var btnAddInfluence = new IButton { Text = Loc.T("Add at Selected"), Size = new Vector2(130, 28), TextScale = 0.68f };
            btnAddInfluence.OnClick = () =>
            {
                if (EditorGlobals.SelectedNode == null)
                {
                    _lblStatus.Text = Loc.T("Select a node to place an influence.");
                    return;
                }

                NavigationEditor.AddInfluenceAtSelected(
                    (float)_txtInfluenceRadius.Value,
                    (float)_txtInfluenceStrength.Value);
                RefreshInfluenceCount();
                _lblStatus.Text = Loc.Tf("Added influence at {0}.", EditorGlobals.SelectedNode.Name);
            };
            var btnClearInfluences = new IButton { Text = Loc.T("Clear All"), Size = new Vector2(96, 28), TextScale = 0.68f };
            btnClearInfluences.OnClick = () =>
            {
                NavigationEditor.ClearInfluences();
                RefreshInfluenceCount();
                _lblStatus.Text = Loc.T("Cleared all influences.");
            };
            influenceRow.AddChild(btnAddInfluence);
            influenceRow.AddChild(btnClearInfluences);
            root.AddChild(influenceRow);

            _lblStatus = new TextLabel
            {
                Text = StatusText(),
                Size = new Vector2(ContentWidth, 36),
                TextScale = 0.65f
            };
            root.AddChild(_lblStatus);

            var btnRow = new IHBox { Interval = 8, Size = new Vector2(ContentWidth, 28), AutoSizeChildren = false };
            var btnClose = new IButton { Text = Loc.T("Close"), Size = new Vector2(88, 28) };
            btnClose.OnClick = CloseWindow;
            var btnClear = new IButton { Text = Loc.T("Clear"), Size = new Vector2(88, 28) };
            btnClear.OnClick = RunClear;
            var btnBake = new IButton
            {
                Text = Loc.T("Bake"),
                Size = new Vector2(96, 28),
                Color = new Vector4(0.2f, 0.45f, 0.35f, 1.0f)
            };
            btnBake.OnClick = RunBake;
            btnRow.AddChild(new UIControl { Size = new Vector2(1, 1) });
            btnRow.AddChild(btnClose);
            btnRow.AddChild(btnClear);
            btnRow.AddChild(btnBake);
            root.AddChild(btnRow);

            AddChild(root);
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            base.OnUpdate(args);
            if (!IsVisible)
                return;

            RefreshInfluenceCount();
            _chkPreviewNav.IsChecked = NavigationEditor.PreviewNav;
            _lblStatus.Text = StatusText();
        }

        private static TextLabel SectionLabel(string text)
        {
            return new TextLabel
            {
                Text = text,
                Size = new Vector2(ContentWidth, 20),
                TextScale = 0.72f
            };
        }

        private NumberInput AddNumericField(IVBox root, string label, float defaultValue, float min, float max)
        {
            var row = new IHBox { Size = new Vector2(ContentWidth, 22), Interval = 10, AutoSizeChildren = false };
            row.AddChild(new TextLabel { Text = label, Size = new Vector2(130, 22), TextScale = 0.7f });
            var input = new NumberInput
            {
                Text = defaultValue.ToString(),
                Size = new Vector2(ContentWidth - 140, 22),
                TextScale = 0.75f,
                DefaultValue = defaultValue,
                Min = min,
                Max = max
            };
            row.AddChild(input);
            root.AddChild(row);
            return input;
        }

        private static ICheckbox AddCheckboxRow(IVBox root, string label, bool isChecked)
        {
            var row = new IHBox { Size = new Vector2(ContentWidth, 24), Interval = 10, AutoSizeChildren = false };
            var checkbox = new ICheckbox
            {
                Text = label,
                Size = new Vector2(ContentWidth, 24),
                IsChecked = isChecked,
                TextScale = 0.7f
            };
            row.AddChild(checkbox);
            root.AddChild(row);
            return checkbox;
        }

        private void ApplySettingsFromUi()
        {
            var settings = NavigationEditor.Settings;
            settings.CellSize = (float)_txtCellSize.Value;
            settings.AgentHeight = (float)_txtAgentHeight.Value;
            settings.AgentRadius = (float)_txtAgentRadius.Value;
            settings.OffsetY = (float)_txtOffsetY.Value;
            settings.MaxSlope = (float)_txtMaxSlope.Value;
            settings.UseGPU = _chkUseGpu.IsChecked;
        }

        private void RunBake()
        {
            ApplySettingsFromUi();
            var result = NavigationEditor.Bake(EditorGlobals.CurrentGraph);
            _chkPreviewNav.IsChecked = NavigationEditor.PreviewNav;
            _lblStatus.Text = result.Message;
            RefreshInfluenceCount();
        }

        private void RunClear()
        {
            NavigationEditor.Clear(EditorGlobals.CurrentGraph);
            _chkPreviewNav.IsChecked = false;
            _lblStatus.Text = Loc.T("Nav mesh cleared.");
        }

        private void RefreshInfluenceCount()
        {
            _lblInfluenceCount.Text = InfluenceCountText();
        }

        private static string InfluenceCountText()
        {
            int count = EditorGlobals.CurrentGraph?.Influences.Count ?? 0;
            return Loc.Tf("Active influences: {0}", count);
        }

        private static string StatusText()
        {
            var graph = EditorGlobals.CurrentGraph;
            if (graph == null)
                return Loc.T("No scene loaded.");

            if (graph.NavMesh == null)
                return Loc.T("No nav mesh baked yet.");

            int verts = graph.NavMesh.Vertices.Count;
            int tris = graph.NavMesh.Indices.Count / 3;
            if (!NavigationEditor.PreviewNav)
                return Loc.Tf("Nav mesh loaded ({0} verts, {1} tris). Enable Preview Nav to visualize.", verts, tris);
            return Loc.Tf("Nav mesh: {0} verts, {1} tris", verts, tris);
        }

        private void CloseWindow()
        {
            IsVisible = false;
            IsEnabled = false;
            OnClose?.Invoke();
        }
    }
}

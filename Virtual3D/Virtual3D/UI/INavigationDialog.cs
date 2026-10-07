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
    /// <summary>
    /// Tools → Navigation: bake settings, viewport preview, and influence volumes.
    /// </summary>
    public class INavigationDialog : IWindow
    {
        private const float FieldW = 340f;
        private const float LabelW = 128f;

        private readonly IVBox _root;
        private NumberInput _txtCellSize = null!;
        private NumberInput _txtAgentHeight = null!;
        private NumberInput _txtAgentRadius = null!;
        private NumberInput _txtOffsetY = null!;
        private NumberInput _txtMaxSlope = null!;
        private ICheckbox _chkUseGpu = null!;
        private ICheckbox _chkPreviewNav = null!;
        private ICheckbox _chkShowInfluences = null!;
        private ICheckbox _chkShowPath = null!;
        private NumberInput _txtInfluenceRadius = null!;
        private NumberInput _txtInfluenceStrength = null!;
        private TextLabel _lblStatus = null!;
        private TextLabel _lblStats = null!;
        private TextLabel _lblInfluenceCount = null!;
        private IButton _btnBake = null!;
        private IButton _btnClear = null!;

        public INavigationDialog()
        {
            Title = Loc.T("Navigation");
            ShowCloseButton = true;
            IsResizable = true;
            Icon = ProceduralIcons.Physics;
            EnableScrollbar = true;
            DisableScrollbar = false;

            _root = new IVBox
            {
                Padding = new Vector4(14, 12, 14, 12),
                Interval = 7,
                AutoSizeChildren = false,
                StretchWidth = true
            };

            _root.AddChild(new TextLabel
            {
                Text = Loc.T("Bake walkable surfaces from static meshes, then preview in the Scene View."),
                Size = new Vector2(0, 32),
                TextScale = 0.60f,
                LabelTextStyle = LabelTextStyle.Hint
            });

            _root.AddChild(SectionLabel(Loc.T("Bake Settings")));
            _txtCellSize = AddNumericField(_root, Loc.T("Cell Size"), NavigationEditor.Settings.CellSize, 0.1f, 4f);
            _txtAgentHeight = AddNumericField(_root, Loc.T("Agent Height"), NavigationEditor.Settings.AgentHeight, 0.5f, 8f);
            _txtAgentRadius = AddNumericField(_root, Loc.T("Agent Radius"), NavigationEditor.Settings.AgentRadius, 0.1f, 4f);
            _txtOffsetY = AddNumericField(_root, Loc.T("Floor Offset"), NavigationEditor.Settings.OffsetY, 0f, 1f);
            _txtMaxSlope = AddNumericField(_root, Loc.T("Max Slope (°)"), NavigationEditor.Settings.MaxSlope, 5f, 75f);
            _chkUseGpu = AddCheckboxRow(_root, Loc.T("Use GPU Baker"), NavigationEditor.Settings.UseGPU);

            _root.AddChild(SectionLabel(Loc.T("Viewport Display")));
            _chkPreviewNav = AddCheckboxRow(_root, Loc.T("Preview Nav Mesh"), NavigationEditor.PreviewNav);
            _chkPreviewNav.OnValueChanged = v =>
            {
                NavigationEditor.SetPreviewNav(EditorGlobals.CurrentGraph, v);
                RefreshStatus();
            };
            _chkShowInfluences = AddCheckboxRow(_root, Loc.T("Show Influence Volumes"), NavigationEditor.ShowInfluences);
            _chkShowInfluences.OnValueChanged = v => NavigationEditor.ShowInfluences = v;
            _chkShowPath = AddCheckboxRow(_root, Loc.T("Show Agent Path"), NavigationEditor.ShowNavPath);
            _chkShowPath.OnValueChanged = v => NavigationEditor.ShowNavPath = v;

            var previewRow = new IHBox
            {
                Size = new Vector2(FieldW + LabelW, 28),
                Interval = 8,
                AutoSizeChildren = false
            };
            var btnRebuild = new IButton
            {
                Text = Loc.T("Rebuild Preview"),
                Size = new Vector2(150, 28),
                TextScale = 0.68f,
                Color = new Vector4(0.18f, 0.38f, 0.55f, 1f)
            };
            btnRebuild.OnClick = () =>
            {
                ApplySettingsFromUi();
                _chkPreviewNav.IsChecked = true;
                _lblStatus.Text = NavigationEditor.RebuildPreviewMessage(EditorGlobals.CurrentGraph)
                    ?? Loc.T("Preview failed.");
                RefreshStats();
            };
            previewRow.AddChild(btnRebuild);
            previewRow.AddChild(new TextLabel
            {
                Text = Loc.T("Cyan wire + translucent mesh in Scene View"),
                Size = new Vector2(0, 28),
                TextScale = 0.55f,
                LabelTextStyle = LabelTextStyle.Hint
            });
            _root.AddChild(previewRow);

            _lblStats = new TextLabel
            {
                Text = "",
                Size = new Vector2(0, 20),
                TextScale = 0.65f
            };
            _root.AddChild(_lblStats);

            _root.AddChild(SectionLabel(Loc.T("Influences")));
            _txtInfluenceRadius = AddNumericField(_root, Loc.T("Radius"), 6f, 1f, 50f);
            _txtInfluenceStrength = AddNumericField(_root, Loc.T("Strength"), -5f, -50f, 50f);
            _lblInfluenceCount = new TextLabel
            {
                Text = InfluenceCountText(),
                Size = new Vector2(0, 18),
                TextScale = 0.62f,
                LabelTextStyle = LabelTextStyle.Hint
            };
            _root.AddChild(_lblInfluenceCount);

            var influenceRow = new IHBox
            {
                Size = new Vector2(FieldW + LabelW, 28),
                Interval = 8,
                AutoSizeChildren = false
            };
            var btnAddInfluence = new IButton
            {
                Text = Loc.T("Add at Selected"),
                Size = new Vector2(140, 28),
                TextScale = 0.68f
            };
            btnAddInfluence.OnClick = () =>
            {
                if (EditorGlobals.SelectedNode == null)
                {
                    _lblStatus.Text = Loc.T("Select a scene node first.");
                    return;
                }

                NavigationEditor.AddInfluenceAtSelected(
                    (float)_txtInfluenceRadius.Value,
                    (float)_txtInfluenceStrength.Value);
                RefreshInfluenceCount();
                _lblStatus.Text = Loc.Tf("Added influence at {0}.", EditorGlobals.SelectedNode.Name);
            };
            var btnClearInfluences = new IButton
            {
                Text = Loc.T("Clear Influences"),
                Size = new Vector2(130, 28),
                TextScale = 0.68f
            };
            btnClearInfluences.OnClick = () =>
            {
                NavigationEditor.ClearInfluences();
                RefreshInfluenceCount();
                _lblStatus.Text = Loc.T("Cleared all influences.");
            };
            influenceRow.AddChild(btnAddInfluence);
            influenceRow.AddChild(btnClearInfluences);
            _root.AddChild(influenceRow);

            _lblStatus = new TextLabel
            {
                Text = StatusText(),
                Size = new Vector2(0, 34),
                TextScale = 0.62f
            };
            _root.AddChild(_lblStatus);

            var btnRow = new IHBox
            {
                Interval = 8,
                Size = new Vector2(FieldW + LabelW, 30),
                AutoSizeChildren = false
            };
            var btnClose = new IButton { Text = Loc.T("Close"), Size = new Vector2(88, 30) };
            btnClose.OnClick = CloseWindow;
            _btnClear = new IButton { Text = Loc.T("Clear Mesh"), Size = new Vector2(100, 30) };
            _btnClear.OnClick = RunClear;
            _btnBake = new IButton
            {
                Text = Loc.T("Bake"),
                Size = new Vector2(110, 30),
                Color = new Vector4(0.18f, 0.48f, 0.36f, 1f)
            };
            _btnBake.OnClick = RunBake;
            btnRow.AddChild(btnClose);
            btnRow.AddChild(_btnClear);
            btnRow.AddChild(_btnBake);
            _root.AddChild(btnRow);

            AddChild(_root);

            float contentHeight = _root.GetContentHeight();
            float chrome = TitleBarHeight + 8f;
            float maxClientH = 640f;
            Size = new Vector2(
                FieldW + LabelW + 56f,
                chrome + Math.Min(contentHeight, maxClientH));
            PullSettingsFromEditor();
        }

        /// <summary>Refresh numeric fields from <see cref="NavigationEditor.Settings"/> (e.g. after scene load).</summary>
        public void PullSettingsFromEditor()
        {
            var s = NavigationEditor.Settings;
            SetNumber(_txtCellSize, s.CellSize);
            SetNumber(_txtAgentHeight, s.AgentHeight);
            SetNumber(_txtAgentRadius, s.AgentRadius);
            SetNumber(_txtOffsetY, s.OffsetY);
            SetNumber(_txtMaxSlope, s.MaxSlope);
            _chkUseGpu.IsChecked = s.UseGPU;
            _chkPreviewNav.IsChecked = NavigationEditor.PreviewNav;
            _chkShowInfluences.IsChecked = NavigationEditor.ShowInfluences;
            _chkShowPath.IsChecked = NavigationEditor.ShowNavPath;
            RefreshStats();
            RefreshStatus();
            RefreshInfluenceCount();
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            base.OnUpdate(args);
            if (!IsVisible)
                return;

            RefreshInfluenceCount();
            _chkPreviewNav.IsChecked = NavigationEditor.PreviewNav;
            RefreshStats();
            RefreshStatus();
        }

        private void RefreshStatus() => _lblStatus.Text = StatusText();

        private void RefreshStats()
        {
            var graph = EditorGlobals.CurrentGraph;
            if (graph?.NavMesh == null || graph.NavMesh.Vertices.Count == 0)
            {
                _lblStats.Text = Loc.T("No nav mesh in this scene.");
                return;
            }

            int verts = graph.NavMesh.Vertices.Count;
            int tris = graph.NavMesh.Indices.Count / 3;
            string preview = NavigationEditor.PreviewNav ? Loc.T("preview ON") : Loc.T("preview OFF");
            _lblStats.Text = Loc.Tf("{0} verts · {1} tris · {2}", verts, tris, preview);
        }

        private static void SetNumber(NumberInput input, float value)
        {
            input.Value = value;
            input.Text = value.ToString("0.###");
        }

        private static TextLabel SectionLabel(string text)
        {
            return new TextLabel
            {
                Text = text,
                Size = new Vector2(0, 20),
                TextScale = 0.72f
            };
        }

        private static NumberInput AddNumericField(IVBox root, string label, float defaultValue, float min, float max)
        {
            var row = new IHBox
            {
                Size = new Vector2(FieldW + LabelW, 24),
                Interval = 10,
                AutoSizeChildren = false
            };
            row.AddChild(new TextLabel { Text = label, Size = new Vector2(LabelW, 24), TextScale = 0.68f });
            var input = new NumberInput
            {
                Text = defaultValue.ToString("0.###"),
                Size = new Vector2(FieldW, 24),
                TextScale = 0.72f,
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
            var row = new IHBox
            {
                Size = new Vector2(FieldW + LabelW, 24),
                Interval = 10,
                AutoSizeChildren = false
            };
            var checkbox = new ICheckbox
            {
                Text = label,
                Size = new Vector2(FieldW + LabelW, 24),
                IsChecked = isChecked,
                TextScale = 0.68f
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
            if (NavigationEditor.IsBakeActive)
            {
                _lblStatus.Text = Loc.T("Bake already running — see status bar.");
                return;
            }

            _btnBake.IsEnabled = false;
            _btnClear.IsEnabled = false;
            _lblStatus.Text = Loc.T("Baking… (see status bar)");

            NavigationEditor.ScheduleBake(EditorGlobals.CurrentGraph, result =>
            {
                _btnBake.IsEnabled = true;
                _btnClear.IsEnabled = true;
                _chkPreviewNav.IsChecked = NavigationEditor.PreviewNav;
                _lblStatus.Text = result.Message;
                RefreshStats();
                RefreshInfluenceCount();
            });
        }

        private void RunClear()
        {
            if (NavigationEditor.IsBakeActive)
            {
                _lblStatus.Text = Loc.T("Cannot clear while bake is running.");
                return;
            }

            NavigationEditor.Clear(EditorGlobals.CurrentGraph);
            _chkPreviewNav.IsChecked = false;
            _lblStatus.Text = Loc.T("Nav mesh cleared.");
            RefreshStats();
        }

        private void RefreshInfluenceCount() => _lblInfluenceCount.Text = InfluenceCountText();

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

            if (graph.NavMesh == null || graph.NavMesh.Vertices.Count == 0)
                return Loc.T("No nav mesh yet — adjust bake settings and press Bake.");

            if (!NavigationEditor.PreviewNav)
                return Loc.T("Nav mesh ready. Turn on Preview Nav Mesh to visualize.");

            return Loc.T("Preview active — cyan mesh/wires in the Scene View.");
        }

        private void CloseWindow()
        {
            IsVisible = false;
            IsEnabled = false;
            OnClose?.Invoke();
        }
    }
}

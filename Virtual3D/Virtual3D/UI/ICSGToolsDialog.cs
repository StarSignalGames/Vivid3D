using System;
using OpenTK.Mathematics;
using Virtual3D.UI;
using Virtual3D.World;
using VirtualEditor;
using VirtualEditor.Localization;

namespace VirtualEditor.UI
{
    public class ICSGToolsDialog : IWindow
    {
        private const float ContentWidth = 440f;
        private const float ContentHeight = 248f;

        public Action<GraphNode, GraphNode, CsgOperation>? OnProcess { get; set; }

        private ISceneNodeSelector _editNodeSelector;
        private ISceneNodeSelector _toolNodeSelector;
        private EnumSelector _operationSelector;
        private TextLabel _lblStatus;
        private IButton _btnProcess;

        public ICSGToolsDialog()
        {
            Title = Loc.T("CSG Tools");
            Size = new Vector2(ContentWidth + 30, ContentHeight + 42);
            ShowCloseButton = true;
            IsResizable = false;
            BackgroundColor = new Vector4(0.15f, 0.15f, 0.18f, 1.0f);

            var root = new IVBox
            {
                Padding = new Vector4(15, 15, 15, 15),
                Interval = 12,
                AutoSizeChildren = false,
                Size = new Vector2(ContentWidth, ContentHeight)
            };

            root.AddChild(new TextLabel
            {
                Text = Loc.T("Apply a boolean CSG operation between two mesh nodes."),
                Size = new Vector2(ContentWidth, 36),
                TextScale = 0.62f
            });

            _editNodeSelector = AddNodeRow(root, Loc.T("Node to Edit"));
            _toolNodeSelector = AddNodeRow(root, Loc.T("Node to Use"));

            var opRow = new IHBox { Size = new Vector2(ContentWidth, 26), Interval = 10, AutoSizeChildren = false };
            opRow.AddChild(new TextLabel { Text = Loc.T("Operation"), Size = new Vector2(112, 26), TextScale = 0.7f });
            _operationSelector = new EnumSelector(typeof(CsgOperation))
            {
                Size = new Vector2(ContentWidth - 122, 26),
                SelectedValue = CsgOperation.Cut,
                ShowTypePrefix = false
            };
            opRow.AddChild(_operationSelector);
            root.AddChild(opRow);

            _lblStatus = new TextLabel
            {
                Text = Loc.T("Select two nodes, then Process."),
                Size = new Vector2(ContentWidth, 32),
                TextScale = 0.65f
            };
            root.AddChild(_lblStatus);

            var btnRow = new IHBox { Interval = 10, Size = new Vector2(ContentWidth, 28), AutoSizeChildren = false };
            var btnClose = new IButton { Text = Loc.T("Close"), Size = new Vector2(96, 28) };
            btnClose.OnClick = CloseWindow;
            _btnProcess = new IButton
            {
                Text = Loc.T("Process"),
                Size = new Vector2(110, 28),
                Color = new Vector4(0.2f, 0.45f, 0.35f, 1.0f)
            };
            _btnProcess.OnClick = RunProcess;

            btnRow.AddChild(new UIControl { Size = new Vector2(1, 1) });
            btnRow.AddChild(btnClose);
            btnRow.AddChild(_btnProcess);
            root.AddChild(btnRow);

            AddChild(root);

            if (EditorGlobals.SelectedNode != null)
                _editNodeSelector.SetSelectedNode(EditorGlobals.SelectedNode, notify: false);
        }

        private ISceneNodeSelector AddNodeRow(IVBox root, string label)
        {
            var row = new IHBox { Size = new Vector2(ContentWidth, 26), Interval = 8, AutoSizeChildren = false };
            row.AddChild(new TextLabel { Text = label, Size = new Vector2(112, 26), TextScale = 0.7f });

            var selector = new ISceneNodeSelector
            {
                Size = new Vector2(250, 26)
            };
            row.AddChild(selector);

            var useSelectedBtn = new IButton { Text = Loc.T("Selected"), Size = new Vector2(62, 26), TextScale = 0.65f };
            useSelectedBtn.OnClick = () =>
            {
                if (!selector.TryUseEditorSelection())
                {
                    _lblStatus.Text = EditorGlobals.SelectedNode == null
                        ? Loc.T("No node selected in the scene.")
                        : Loc.T("Selected node has no static mesh.");
                    return;
                }

                _lblStatus.Text = Loc.Tf("Picked {0}.", ISceneNodeSelector.GetDisplayName(selector.SelectedNode));
            };
            row.AddChild(useSelectedBtn);

            root.AddChild(row);
            return selector;
        }

        private void RunProcess()
        {
            var editNode = _editNodeSelector.SelectedNode;
            var toolNode = _toolNodeSelector.SelectedNode;
            var operation = (CsgOperation)_operationSelector.SelectedValue;

            if (editNode == null || toolNode == null)
            {
                _lblStatus.Text = Loc.T("Select both nodes before processing.");
                return;
            }

            _btnProcess.IsEnabled = false;
            var result = CsgProcessor.Process(editNode, toolNode, operation);
            _btnProcess.IsEnabled = true;
            _lblStatus.Text = result.Message;

            if (result.Success)
            {
                Console.WriteLine($"[CSG Tools] {result.Message}");
                OnProcess?.Invoke(editNode, toolNode, operation);
            }
        }

        private void CloseWindow()
        {
            IsVisible = false;
            IsEnabled = false;
            OnClose?.Invoke();
        }
    }
}

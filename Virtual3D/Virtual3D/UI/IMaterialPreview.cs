using Virtual3D.UI;
using VirtualEditor.Localization;
using OpenTK.Mathematics;

namespace VirtualEditor.UI
{
    public class IMaterialPreview : IWindow
    {
        private IPreviewView _preview;
        private TextButton? _modeBtn;
        public IPreviewView Preview => _preview;

        public IMaterialPreview()
        {
            Title = Loc.T("Material Preview");
            ShowTitleBar = true;
            IsDraggable = false;
            TitleBarColor = new Vector4(0.12f, 0.12f, 0.15f, 1.0f); // Dark Slate
            IsResizable = false;
            BackgroundColor = new Vector4(0.15f, 0.15f, 0.18f, 1.0f);
            EnableScrollbar = false;

            _preview = new IPreviewView();
            AddChild(_preview);

            _modeBtn = new TextButton
            {
                Text = Loc.T("◌ Model"),
                Size = new Vector2(85, 24),
                ShowBody = true,
                TextScale = 0.8f,
                NormalColor = new Vector4(0.25f, 0.25f, 0.3f, 0.8f),
                HoverColor = new Vector4(0.35f, 0.55f, 0.95f, 1.0f),
                OnClick = () => ShowModelMenu()
            };
            AddChild(_modeBtn);
        }

        private void ShowModelMenu()
        {
            if (OwnerUI == null || _modeBtn == null) return;

            var menu = new IVerticalMenu();
            menu.AddItem(new IMenuItem { Text = Loc.T("Sphere"), Icon = ProceduralIcons.Sphere, OnClick = () => _preview.SetTargetNode(Virtual3D.World.PrefabGen.CreateSphere(1.0f)) });
            menu.AddItem(new IMenuItem { Text = Loc.T("Cube"), Icon = ProceduralIcons.Cube, OnClick = () => _preview.SetTargetNode(Virtual3D.World.PrefabGen.CreateCube(2.0f)) });
            menu.AddSeparator();
            menu.AddItem(new IMenuItem { Text = Loc.T("Import (FBX/OBJ)..."), Icon = ProceduralIcons.Import, OnClick = () => ImportModel() });

            Vector2 btnPos = _modeBtn.GetAbsolutePosition();
            OwnerUI.AddOverlay(menu);
            menu.Open(new Vector2(btnPos.X, btnPos.Y + _modeBtn.Size.Y + 2));
        }

        private void ImportModel()
        {
            if (OwnerUI == null) return;

            FileBrowser.Show(OwnerUI, new FileBrowserOptions
            {
                MemoryKey = "IMaterialPreview.ImportModel",
                Title = Loc.T("Select Preview Model"),
                Mode = FileBrowserMode.Open,
                Filter = "*.fbx;*.obj",
                FilterDisplayName = Loc.T("Model Files"),
                SelectButtonText = Loc.T("Open")
            }, path =>
            {
                if (string.IsNullOrWhiteSpace(path)) return;

                try
                {
                    var imported = Virtual3D.Draw.ModelImporter.Load(path);
                    if (imported != null && imported.RootNode != null)
                    {
                        _preview.SetTargetNode(imported.RootNode);
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[IMaterialPreview] Failed to import model: {ex.Message}");
                }
            });
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);
 
            // Fill the content area.
            float offset = GetContentOffset();
            _preview.Size = new Vector2(Size.X - 2, Size.Y - offset - 1);
            _preview.Position = Vector2.Zero;

            if (_modeBtn != null)
            {
                _modeBtn.Position = new Vector2(10, 10);
            }
        }
    }
}

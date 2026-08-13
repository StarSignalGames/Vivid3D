using System;
using System.Collections.Generic;
using Virtual3D.UI;

namespace VirtualEditor.Docs
{
    /// <summary>Named UI targets registered by SMaterialEditor for documentation screenshots.</summary>
    public sealed class MaterialEditorCaptureTargets
    {
        public GameUI? UI { get; set; }
        public IMainMenu? MainMenu { get; set; }
        public IToolBar? ToolBar { get; set; }
        public IWindow? MaterialPreview { get; set; }
        public IWindow? Properties { get; set; }
        public IWindow? Variables { get; set; }
        public IWindow? MaterialGraph { get; set; }
        public IWindow? ContentBrowser { get; set; }

        public List<DocsDialogCapture> Dialogs { get; } = new();
        public List<DocsOverlayCapture> Overlays { get; } = new();
    }

    /// <summary>Non-window overlay (node selector, new-material type picker).</summary>
    public sealed class DocsOverlayCapture
    {
        public string Id { get; init; } = "";
        public Func<UIControl?> EnsureVisible { get; init; } = () => null;
        public Action? AfterCapture { get; init; }
    }
}

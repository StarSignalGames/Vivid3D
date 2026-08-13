using System;
using System.Collections.Generic;
using Virtual3D.UI;

namespace VirtualEditor.Docs
{
    /// <summary>Named UI targets registered by S3DEditor for documentation screenshots.</summary>
    public sealed class S3DEditorCaptureTargets
    {
        public IMainMenu? MainMenu { get; set; }
        public IToolBar? ToolBar { get; set; }
        public ControlGroup? TransformGroup { get; set; }
        public ControlGroup? ModeGroup { get; set; }
        public ControlGroup? SnapGroup { get; set; }
        public ControlGroup? CameraGroup { get; set; }
        public ControlGroup? PlaybackGroup { get; set; }
        public IWindow? SceneView { get; set; }
        public IWindow? SceneGraph { get; set; }
        public IWindow? Properties { get; set; }
        public IWindow? ContentBrowser { get; set; }
        public IWindow? Console { get; set; }
        public GameUI? UI { get; set; }

        /// <summary>
        /// Optional: populate a small demo scene and select a node so Properties / overview
        /// screenshots show real content (not an empty inspector).
        /// </summary>
        public Action? PrepareSceneForDocs { get; set; }

        /// <summary>
        /// Lazily create/show a tool window, return it for capture, then optionally hide.
        /// </summary>
        public List<DocsDialogCapture> Dialogs { get; } = new();
    }

    public sealed class DocsDialogCapture
    {
        public string Id { get; init; } = "";
        public Func<IWindow?> EnsureVisible { get; init; } = () => null;
        public Action? AfterCapture { get; init; }
    }
}

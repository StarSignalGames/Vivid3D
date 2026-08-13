using Virtual3D.UI;
using VirtualEditor.UI;

namespace VirtualEditor.Docs
{
    /// <summary>Named UI targets registered by SEditorMain for documentation screenshots.</summary>
    public sealed class EditorHubCaptureTargets
    {
        public GameUI? UI { get; set; }
        public IWindow? MainWindow { get; set; }
        public EditorHubView? HubView { get; set; }
    }
}

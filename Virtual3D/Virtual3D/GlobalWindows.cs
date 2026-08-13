using VirtualEditor.UI;

namespace VirtualEditor
{
    public static class GlobalWindows
    {
        public static SceneView? SceneView { get; set; }
        public static ISceneGraph? SceneGraph { get; set; }
        public static IProperties? Properties { get; set; }
        public static IContent? ContentBrowser { get; set; }
        public static IConsoleWindow? ConsoleWindow { get; set; }
    }
}

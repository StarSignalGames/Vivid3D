using System.ComponentModel;
using Virtual3D.UI;

namespace Virtual3D.World
{
    /// <summary>
    /// Properties-sheet target for Tools → GUI Settings.
    /// Proxies <see cref="GameGraph.GuiTheme"/> / <see cref="GameGraph.GuiFontPath"/> so only GUI fields appear.
    /// </summary>
    public sealed class GuiSettingsSheet
    {
        private GameGraph? _graph;

        public void Bind(GameGraph? graph) => _graph = graph;

        [ShowInEditor]
        [Category("GUI")]
        [Description("Theme applied to in-game UI while the scene is playing.")]
        public ThemeKind GuiTheme
        {
            get => _graph?.GuiTheme ?? ThemeKind.Dark;
            set
            {
                if (_graph == null)
                    return;
                _graph.GuiTheme = value;
                _graph.IsDirty = true;
            }
        }

        [ShowInEditor]
        [Category("GUI")]
        [Description("TrueType font used by in-game UI (conversations, HUD text). Drag a .ttf from the Content Browser.")]
        public string? GuiFontPath
        {
            get => _graph?.GuiFontPath;
            set
            {
                if (_graph == null)
                    return;
                _graph.GuiFontPath = string.IsNullOrWhiteSpace(value) ? null : value;
                _graph.IsDirty = true;
            }
        }
    }
}

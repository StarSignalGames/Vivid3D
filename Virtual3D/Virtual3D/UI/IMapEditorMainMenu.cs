using Virtual3D.UI;
using OpenTK.Mathematics;
using System;

namespace VirtualEditor.UI
{
    public class IMapEditorMainMenu : IMainMenu
    {
        public Action? OnBackToEditor { get; set; }
        public Action? OnTileManagerClicked { get; set; }
        public Action? OnPostProcessClicked { get; set; }
        public Action? OnAddPointLight { get; set; }
        public Action? OnAddSpotLight { get; set; }
        public Action? OnSaveMap { get; set; }
        public Action? OnLoadMap { get; set; }
        public Action? OnUpdatePhysics { get; set; }
        public Action? OnMapSettingsClicked { get; set; }
        public Action? OnConversationEditorClicked { get; set; }
        public Action? OnEventEditorClicked { get; set; }
        public Action? OnCinematicEditorClicked { get; set; }
        public Action? OnBlendSpaceEditorClicked { get; set; }
        public Action? OnUndo { get; set; }
        public Action? OnRedo { get; set; }
        public Action? OnNewMap { get; set; }
        public Action? OnCut { get; set; }
        public Action? OnCopy { get; set; }
        public Action? OnPaste { get; set; }

        public IMapEditorMainMenu()
        {
            // File Menu
            var fileMenu = new IVerticalMenu();
            fileMenu.AddItem(new IMenuItem { Text = "New Map", Tooltip = "Create a new blank map", Icon = ProceduralIcons.New, OnClick = () => OnNewMap?.Invoke() });
            fileMenu.AddItem(new IMenuItem { IsSeparator = true });
            fileMenu.AddItem(new IMenuItem { Text = "Load Map", Tooltip = "Load an existing map file", Icon = ProceduralIcons.Load, OnClick = () => OnLoadMap?.Invoke() });
            fileMenu.AddItem(new IMenuItem { Text = "Save Map", Tooltip = "Save the current map to disk", Icon = ProceduralIcons.Save, OnClick = () => OnSaveMap?.Invoke() });
            fileMenu.AddItem(new IMenuItem { IsSeparator = true });
            fileMenu.AddItem(new IMenuItem { Text = "Back To Editor", Tooltip = "Close the Map Editor and return to the main workspace", Icon = ProceduralIcons.Back, OnClick = () => OnBackToEditor?.Invoke() });
            
            AddItem(new IMenuItem { Text = "File", SubMenu = fileMenu });

            // Edit Menu
            var editMenu = new IVerticalMenu();
            editMenu.AddItem(new IMenuItem { Text = "Undo", Tooltip = "Undo the last action", Icon = ProceduralIcons.Undo, OnClick = () => OnUndo?.Invoke(), ShortcutText = "Ctrl+Z" });
            editMenu.AddItem(new IMenuItem { Text = "Redo", Tooltip = "Redo the last undone action", Icon = ProceduralIcons.Redo, OnClick = () => OnRedo?.Invoke(), ShortcutText = "Ctrl+Y" });
            editMenu.AddItem(new IMenuItem { IsSeparator = true });
            editMenu.AddItem(new IMenuItem { Text = "Cut", Tooltip = "Cut selected tiles", Icon = ProceduralIcons.Cut, OnClick = () => OnCut?.Invoke(), ShortcutText = "Ctrl+X" });
            editMenu.AddItem(new IMenuItem { Text = "Copy", Tooltip = "Copy selected tiles", Icon = ProceduralIcons.Copy, OnClick = () => OnCopy?.Invoke(), ShortcutText = "Ctrl+C" });
            editMenu.AddItem(new IMenuItem { IsSeparator = true });
            editMenu.AddItem(new IMenuItem { Text = "Paste", Tooltip = "Paste copied tiles at cursor", Icon = ProceduralIcons.Paste, OnClick = () => OnPaste?.Invoke(), ShortcutText = "Ctrl+V" });
            
            AddItem(new IMenuItem { Text = "Edit", SubMenu = editMenu });

            // Create Menu
            var createMenu = new IVerticalMenu();
            var lightMenu = new IVerticalMenu();
            lightMenu.AddItem(new IMenuItem { Text = "Point Light", Tooltip = "Create a point light source", Icon = ProceduralIcons.Light, OnClick = () => OnAddPointLight?.Invoke() });
            lightMenu.AddItem(new IMenuItem { Text = "Spot Light", Tooltip = "Create a spotlight source", Icon = ProceduralIcons.Light, OnClick = () => OnAddSpotLight?.Invoke() });
            createMenu.AddItem(new IMenuItem { Text = "Light", SubMenu = lightMenu });

            AddItem(new IMenuItem { Text = "Create", SubMenu = createMenu });

            // Tools Menu
            var toolsMenu = new IVerticalMenu();
            toolsMenu.AddItem(new IMenuItem { Text = "Tile Manager", Tooltip = "Open the Tile Manager window to pick tiles for painting", Icon = ProceduralIcons.Tools, OnClick = () => OnTileManagerClicked?.Invoke() });
            toolsMenu.AddItem(new IMenuItem { Text = "Post Processing", Tooltip = "Open the Post Processing settings window", Icon = ProceduralIcons.Settings, OnClick = () => OnPostProcessClicked?.Invoke() });
            toolsMenu.AddItem(new IMenuItem { IsSeparator = true });
            toolsMenu.AddItem(new IMenuItem { Text = "Map Settings", Tooltip = "Configure general map settings and acceleration modes", Icon = ProceduralIcons.Settings, OnClick = () => OnMapSettingsClicked?.Invoke() });
            toolsMenu.AddItem(new IMenuItem { IsSeparator = true });
            toolsMenu.AddItem(new IMenuItem { Text = "Conversation Editor", Tooltip = "Open the Conversation Editor tool", Icon = ProceduralIcons.Conversation, OnClick = () => OnConversationEditorClicked?.Invoke() });
            toolsMenu.AddItem(new IMenuItem { Text = "Event Editor", Tooltip = "Open the Event Editor tool", Icon = ProceduralIcons.Event, OnClick = () => OnEventEditorClicked?.Invoke() });
            toolsMenu.AddItem(new IMenuItem { Text = "Cinematic Editor", Tooltip = "Open the Cinematic Editor workspace", Icon = ProceduralIcons.Cinematic, OnClick = () => OnCinematicEditorClicked?.Invoke() });
            toolsMenu.AddItem(new IMenuItem { Text = "Blend Space Editor", Tooltip = "Open the Blend Space Editor tool", Icon = ProceduralIcons.Cinematic, OnClick = () => OnBlendSpaceEditorClicked?.Invoke() });
            
            AddItem(new IMenuItem { Text = "Tools", SubMenu = toolsMenu });

            // Physics Menu
            var physicsMenu = new IVerticalMenu();
            physicsMenu.AddItem(new IMenuItem { Text = "Update Physics", Tooltip = "Reinitialize the physics world and collision meshes", Icon = ProceduralIcons.Physics, OnClick = () => OnUpdatePhysics?.Invoke() });
            
            AddItem(new IMenuItem { Text = "Physics", SubMenu = physicsMenu });
        }
    }
}

using Virtual3D.UI;
using OpenTK.Mathematics;
using System;

namespace VirtualEditor.UI
{
    /// <summary>
    /// Specialized main menu for the Cinematic Editor.
    /// Provides File operations and Track creation commands.
    /// </summary>
    public class ICinematicEditorMainMenu : IMainMenu
    {
        public Action? OnNew { get; set; }
        public Action? OnLoad { get; set; }
        public Action? OnSave { get; set; }
        
        public Action? OnAddSpriteTrack { get; set; }
        public Action? OnAddAudioTrack { get; set; }
        public Action? OnAddMusicTrack
        {
            get => OnAddAudioTrack;
            set => OnAddAudioTrack = value;
        }
        public Action? OnAddCameraTrack { get; set; }
        public Action? OnAddPostProcessTrack { get; set; }
        public Action? OnAddScriptTrack { get; set; }
        public Action? OnAddNarrationTrack { get; set; }
        public Action? OnAdd3DNodeTrack { get; set; }
        public Action? OnAddGameEventTrack { get; set; }
        public Action? OnAddTimeTrack { get; set; }
        public Action? OnAddParticleTrack { get; set; }
        public Action? OnAdd3DSoundTrack { get; set; }
        public Action? OnAddSkeletalAnimTrack { get; set; }

        public ICinematicEditorMainMenu()
        {
            // File Menu
            var fileMenu = new IVerticalMenu();
            fileMenu.AddItem(new IMenuItem { Text = "New Cine", Tooltip = "Create a new blank cinematic", OnClick = () => OnNew?.Invoke() });
            fileMenu.AddItem(new IMenuItem { IsSeparator = true });
            fileMenu.AddItem(new IMenuItem { Text = "Load Cine", Tooltip = "Load an existing cinematic file", OnClick = () => OnLoad?.Invoke() });
            fileMenu.AddItem(new IMenuItem { Text = "Save Cine", Tooltip = "Save the current cinematic to disk", OnClick = () => OnSave?.Invoke() });
            
            AddItem(new IMenuItem { Text = "File", SubMenu = fileMenu });

            // Add Menu
            var addMenu = new IVerticalMenu();
            addMenu.AddItem(new IMenuItem { Text = "Sprite Track", Tooltip = "Add a new Sprite animation track", OnClick = () => OnAddSpriteTrack?.Invoke() });
            addMenu.AddItem(new IMenuItem { Text = "Music Track", Tooltip = "Add a 2D music bed track (only one plays at a time)", OnClick = () => OnAddMusicTrack?.Invoke() });
            addMenu.AddItem(new IMenuItem { Text = "3D Sound Track", Tooltip = "Add a track to animate a SoundNode (drop from Scene Graph)", OnClick = () => OnAdd3DSoundTrack?.Invoke() });
            addMenu.AddItem(new IMenuItem { Text = "Map Camera", Tooltip = "Add a track to animate the viewport camera", OnClick = () => OnAddCameraTrack?.Invoke() });
            addMenu.AddItem(new IMenuItem { Text = "3D Node Track", Tooltip = "Add a track to animate a 3D scene node (drop from Scene Graph)", OnClick = () => OnAdd3DNodeTrack?.Invoke() });
            addMenu.AddItem(new IMenuItem { Text = "Skeletal Anim Track", Tooltip = "Add a track to play skeletal clips on a mesh (drop mesh from Scene Graph, drop FBX onto track)", OnClick = () => OnAddSkeletalAnimTrack?.Invoke() });
            addMenu.AddItem(new IMenuItem { Text = "Particle FX Track", Tooltip = "Add a track to Begin/Stop and animate a ParticleFXNode (drop from Scene Graph)", OnClick = () => OnAddParticleTrack?.Invoke() });
            addMenu.AddItem(new IMenuItem { Text = "Post Processing", Tooltip = "Add a track to animate render effects", OnClick = () => OnAddPostProcessTrack?.Invoke() });
            addMenu.AddItem(new IMenuItem { IsSeparator = true });
            addMenu.AddItem(new IMenuItem { Text = "C# Script", Tooltip = "Add a custom C# scripting execution track", OnClick = () => OnAddScriptTrack?.Invoke() });
            addMenu.AddItem(new IMenuItem { Text = "Narration", Tooltip = "Add a narration track for subtitled dialogue", OnClick = () => OnAddNarrationTrack?.Invoke() });
            addMenu.AddItem(new IMenuItem { Text = "Game Event", Tooltip = "Add a track that fires .event files at keyframes (drop from Content Browser)", OnClick = () => OnAddGameEventTrack?.Invoke() });
            addMenu.AddItem(new IMenuItem { Text = "Time Track", Tooltip = "Add a track that slows or speeds cinematic/engine time", OnClick = () => OnAddTimeTrack?.Invoke() });
            
            AddItem(new IMenuItem { Text = "Add", SubMenu = addMenu });
        }
    }
}

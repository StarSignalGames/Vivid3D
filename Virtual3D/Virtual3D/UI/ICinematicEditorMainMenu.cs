using Virtual3D.UI;
using OpenTK.Mathematics;
using System;
using VirtualEditor.Localization;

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
        public Action? OnUndo { get; set; }
        public Action? OnRedo { get; set; }
        
        public Action? OnAddSpriteTrack { get; set; }
        public Action? OnAddAudioTrack { get; set; }
        public Action? OnAddMusicTrack
        {
            get => OnAddAudioTrack;
            set => OnAddAudioTrack = value;
        }
        public Action? OnAddCameraTrack { get; set; }
        public Action? OnAddCameraShotTrack { get; set; }
        public Action? OnAddPostProcessTrack { get; set; }
        public Action? OnAddScriptTrack { get; set; }
        public Action? OnAddNarrationTrack { get; set; }
        public Action? OnAdd3DNodeTrack { get; set; }
        public Action? OnAddGameEventTrack { get; set; }
        public Action? OnAddTimeTrack { get; set; }
        public Action? OnAddParticleTrack { get; set; }
        public Action? OnAddParticleOneShotTrack { get; set; }
        public Action? OnAdd3DSoundTrack { get; set; }
        public Action? OnAddSkeletalAnimTrack { get; set; }
        public Action? OnAddVideoTrack { get; set; }
        public Action? OnAddCinematicTrack { get; set; }
        public Action? OnAddTextTrack { get; set; }
        public Action? OnAddScreenColorTrack { get; set; }
        public Action? OnExportCineToVideo { get; set; }

        public ICinematicEditorMainMenu()
        {
            // File Menu
            var fileMenu = new IVerticalMenu();
            fileMenu.AddItem(new IMenuItem { Text = Loc.T("New Cine"), Tooltip = Loc.T("Create a new blank cinematic"), OnClick = () => OnNew?.Invoke() });
            fileMenu.AddItem(new IMenuItem { IsSeparator = true });
            fileMenu.AddItem(new IMenuItem { Text = Loc.T("Load Cine"), Tooltip = Loc.T("Load an existing cinematic file"), OnClick = () => OnLoad?.Invoke() });
            fileMenu.AddItem(new IMenuItem { Text = Loc.T("Save Cine"), Tooltip = Loc.T("Save the current cinematic to disk"), OnClick = () => OnSave?.Invoke() });
            
            AddItem(new IMenuItem { Text = Loc.T("File"), SubMenu = fileMenu });

            var editMenu = new IVerticalMenu();
            editMenu.AddItem(new IMenuItem { Text = Loc.T("Undo"), Tooltip = "Ctrl+Z", OnClick = () => OnUndo?.Invoke() });
            editMenu.AddItem(new IMenuItem { Text = Loc.T("Redo"), Tooltip = "Ctrl+Y", OnClick = () => OnRedo?.Invoke() });
            AddItem(new IMenuItem { Text = Loc.T("Edit"), SubMenu = editMenu });

            // Add Menu
            var addMenu = new IVerticalMenu();
            addMenu.AddItem(new IMenuItem { Text = Loc.T("Sprite Track"), Tooltip = Loc.T("Add a new Sprite animation track"), OnClick = () => OnAddSpriteTrack?.Invoke() });
            addMenu.AddItem(new IMenuItem { Text = Loc.T("Music Track"), Tooltip = Loc.T("Add a 2D music bed track (only one plays at a time)"), OnClick = () => OnAddMusicTrack?.Invoke() });
            addMenu.AddItem(new IMenuItem { Text = Loc.T("Video Track"), Tooltip = Loc.T("Add a fullscreen video clip track (drop mp4/mov from Content Browser)"), OnClick = () => OnAddVideoTrack?.Invoke() });
            addMenu.AddItem(new IMenuItem { Text = Loc.T("Cinematic Track"), Tooltip = Loc.T("Add a cinematic sequence track (drop .cine from Content Browser)"), OnClick = () => OnAddCinematicTrack?.Invoke() });
            addMenu.AddItem(new IMenuItem { Text = Loc.T("Text Track"), Tooltip = Loc.T("Add a credits / title text track (double-click to add 3s text keys)"), OnClick = () => OnAddTextTrack?.Invoke() });
            addMenu.AddItem(new IMenuItem { Text = Loc.T("Screen Color Track"), Tooltip = Loc.T("Add a fullscreen RGBA color wash (Hold holds, Linear/Ease fades between keys)"), OnClick = () => OnAddScreenColorTrack?.Invoke() });
            addMenu.AddItem(new IMenuItem { Text = Loc.T("3D Sound Track"), Tooltip = Loc.T("Add a track to animate a SoundNode (drop from Scene Graph)"), OnClick = () => OnAdd3DSoundTrack?.Invoke() });
            addMenu.AddItem(new IMenuItem { Text = Loc.T("Map Camera"), Tooltip = Loc.T("Add a track to animate the viewport camera"), OnClick = () => OnAddCameraTrack?.Invoke() });
            addMenu.AddItem(new IMenuItem { Text = Loc.T("3D Node Track"), Tooltip = Loc.T("Add a track to animate a 3D scene node (drop from Scene Graph)"), OnClick = () => OnAdd3DNodeTrack?.Invoke() });
            addMenu.AddItem(new IMenuItem { Text = Loc.T("Camera Shot Track"), Tooltip = Loc.T("Director track for multi-camera cuts and blends"), OnClick = () => OnAddCameraShotTrack?.Invoke() });
            addMenu.AddItem(new IMenuItem { Text = Loc.T("Skeletal Anim Track"), Tooltip = Loc.T("Add a track to play skeletal clips on a mesh (drop mesh from Scene Graph, drop FBX onto track)"), OnClick = () => OnAddSkeletalAnimTrack?.Invoke() });
            addMenu.AddItem(new IMenuItem { Text = Loc.T("Particle FX Track"), Tooltip = Loc.T("Add a track to Begin/Stop and animate a ParticleFXNode (drop from Scene Graph)"), OnClick = () => OnAddParticleTrack?.Invoke() });
            addMenu.AddItem(new IMenuItem { Text = Loc.T("Particle FX One-Shot Track"), Tooltip = Loc.T("Add one-shot Begin keys for ParticleFXNodes (drop FX from Scene Graph onto the timeline)"), OnClick = () => OnAddParticleOneShotTrack?.Invoke() });
            addMenu.AddItem(new IMenuItem { Text = Loc.T("Post Processing"), Tooltip = Loc.T("Add a track to animate render effects"), OnClick = () => OnAddPostProcessTrack?.Invoke() });
            addMenu.AddItem(new IMenuItem { IsSeparator = true });
            addMenu.AddItem(new IMenuItem { Text = Loc.T("C# Script"), Tooltip = Loc.T("Add a custom C# scripting execution track"), OnClick = () => OnAddScriptTrack?.Invoke() });
            addMenu.AddItem(new IMenuItem { Text = Loc.T("Narration"), Tooltip = Loc.T("Add a narration track for subtitled dialogue"), OnClick = () => OnAddNarrationTrack?.Invoke() });
            addMenu.AddItem(new IMenuItem { Text = Loc.T("Game Event"), Tooltip = Loc.T("Add a track that fires .event files at keyframes (drop from Content Browser)"), OnClick = () => OnAddGameEventTrack?.Invoke() });
            addMenu.AddItem(new IMenuItem { Text = Loc.T("Time Track"), Tooltip = Loc.T("Add a track that slows or speeds cinematic/engine time"), OnClick = () => OnAddTimeTrack?.Invoke() });
            
            AddItem(new IMenuItem { Text = Loc.T("Add"), SubMenu = addMenu });

            var exportMenu = new IVerticalMenu();
            exportMenu.AddItem(new IMenuItem
            {
                Text = Loc.T("Export Cine to Video"),
                Tooltip = Loc.T("Render the cinematic to an MP4 file (3D scene, overlays, and audio)"),
                OnClick = () => OnExportCineToVideo?.Invoke()
            });
            AddItem(new IMenuItem { Text = Loc.T("Export"), SubMenu = exportMenu });
        }
    }
}

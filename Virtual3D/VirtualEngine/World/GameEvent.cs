using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Text.Json.Serialization;
using Virtual3D.Core;
using Virtual3D.UI;
using OpenTK.Mathematics;

namespace Virtual3D.World
{
    /// <summary>Condition evaluated by <see cref="GameActionType.BranchIf"/> against the global <see cref="Register"/>.</summary>
    public enum BranchCondition
    {
        [Description("Register Exists")] Exists,
        [Description("Register Missing")] NotExists,
        [Description("Is True")] IsTrue,
        [Description("Is False")] IsFalse,
        [Description("Equals")] Equals,
        [Description("Not Equals")] NotEquals,
        [Description("Greater Than")] GreaterThan,
        [Description("Greater Or Equal")] GreaterOrEqual,
        [Description("Less Than")] LessThan,
        [Description("Less Or Equal")] LessOrEqual,
        [Description("Value Is Bool")] ValueIsBool,
        [Description("Value Is Int")] ValueIsInt,
        [Description("Value Is Float")] ValueIsFloat,
        [Description("Value Is String")] ValueIsString,
        [Description("String Contains")] StringContains,
        [Description("String Starts With")] StringStartsWith,
        [Description("String Ends With")] StringEndsWith,
    }

    /// <summary>Which first-interaction method <see cref="GameActionType.UseInteraction"/> invokes.</summary>
    public enum InteractionInvokeMode
    {
        [Description("Click")] Click,
        [Description("Double Click")] DoubleClick,
        [Description("Use")] Use
    }

    /// <summary>Value type written by <see cref="GameActionType.SetRegister"/>.</summary>
    public enum RegisterValueType
    {
        [Description("Bool")] Bool,
        [Description("Int")] Int,
        [Description("Float")] Float,
        [Description("String")] String
    }

    public enum GameActionType
    {
        [Description("Play Music")] PlayMusic,
        [Description("Stop Music")] StopMusic,
        [Description("Delay/Wait")] Wait,
        [Description("Activate Game Object")] ActivateObject,
        [Description("Deactivate Game Object")] DeactivateObject,
        [Description("Start Event")] StartEvent,
        [Description("Stop Event")] StopEvent,
        [Description("Start Conversation")] StartConversation,
        [Description("Set Variable")] SetVariable,
        [Description("Call Script")] CallScript,
        [Description("Shake Camera")] ShakeCamera,
        [Description("Fade Out")] FadeOut,
        [Description("Fade In")] FadeIn,
        [Description("Change Map")] ChangeMap,
        [Description("Open Scene")] OpenScene,
        [Description("Teleport Player")] TeleportPlayer,
        [Description("Play Cinematic")] PlayCinematic,
        [Description("Custom Event")] CustomEvent,
        [Description("Branch If")] BranchIf,
        [Description("Branch Label")] BranchLabel,
        [Description("Click Interaction")] ClickInteraction,
        [Description("End Event")] EndEvent,
        [Description("Set Register")] SetRegister,
        [Description("Toggle Register")] ToggleRegister,
        [Description("Remove Register")] RemoveRegister,
        [Description("Add Register")] AddRegister,
        [Description("Set Register Once")] SetRegisterOnce,
        [Description("Wait Until Register")] WaitUntilRegister,
        [Description("Compare And Set Register")] CompareAndSetRegister,
        [Description("Copy Register")] CopyRegister,
        [Description("Clear Registers")] ClearRegisters,
        [Description("Play SFX")] PlaySfx,
        [Description("Play SFX At")] PlaySfxAt,
        [Description("Begin Particle FX")] BeginParticleFX,
        [Description("Stop Particle FX")] StopParticleFX,
        [Description("Play Sound Node")] PlaySoundNode,
        [Description("Stop Sound Node")] StopSoundNode,
        [Description("Spawn Prefab")] SpawnPrefab,
        [Description("Destroy Object")] DestroyObject,
        [Description("Use Interaction")] UseInteraction,
        /// <summary>Sets <see cref="GraphNode.Interaction"/> (aim / Use-prompt pickability).</summary>
        [Description("Enable Interaction")] EnableInteraction,
        [Description("Toggle Interaction")] ToggleInteraction,
        [Description("Goto Label")] GotoLabel,
        [Description("Print Log")] PrintLog,
        [Description("Set Light")] SetLight,
        [Description("Navigate To")] NavigateTo,
        [Description("Show UI")] ShowUI,
        [Description("Hide UI")] HideUI,
        [Description("Wait Until Interaction")] WaitUntilInteraction,
        [Description("Set Node Active")] SetNodeActive,
        [Description("Play Animation")] PlayAnimation,
        [Description("Display Text")] DisplayText,
        [Description("Clear Display Text")] ClearDisplayText,
        /// <summary>Unconditional jump to a <see cref="BranchLabel"/> (above or below).</summary>
        [Description("Branch")] Branch,
        /// <summary>Sets <see cref="GraphNode.Interaction"/> = true on the target node (inspector Interaction toggle).</summary>
        [Description("Activate Interaction")] ActivateInteraction,
        /// <summary>Sets <see cref="GraphNode.Interaction"/> = false on the target node (inspector Interaction toggle).</summary>
        [Description("Deactivate Interaction")] DeactivateInteraction
    }

    public class GameAction : IDynamicProperties
    {
        [Category("General")] public string Name { get; set; } = "Action";
        [Category("General")] public GameActionType Type { get; set; }
        [Category("General")] public bool Enabled { get; set; } = true;

        // Specific properties for different action types
        [Category("Parameters")] public string? ObjectPath { get; set; }
        [Category("Parameters")] public string? EventPath { get; set; }
        [Category("Parameters")] public string? ConversationPath { get; set; }
        [Category("Parameters")] public float Duration { get; set; }
        [Category("Parameters")] public string? Value { get; set; }
        [Category("Parameters")] public string? MusicPath { get; set; }
        /// <summary>Path to a <c>.scene</c> for <see cref="GameActionType.OpenScene"/> / <see cref="GameActionType.ChangeMap"/>.</summary>
        [Category("Parameters")] public string? ScenePath { get; set; }
        /// <summary>One-shot SFX / sound file path for Play SFX actions.</summary>
        [Category("Parameters")] public string? AudioPath { get; set; }
        /// <summary>Prefab asset path for <see cref="GameActionType.SpawnPrefab"/>.</summary>
        [Category("Parameters")] public string? PrefabPath { get; set; }
        /// <summary>Playback gain for Play Music (0–1). Defaults to 50%.</summary>
        [Category("Parameters")]
        [Range(0f, 1f)]
        public float Volume { get; set; } = 0.5f;
        /// <summary>Movement speed for <see cref="GameActionType.NavigateTo"/>.</summary>
        [Category("Parameters")] public float Speed { get; set; } = 2f;
        /// <summary>Max 3D attenuation distance for <see cref="GameActionType.PlaySfxAt"/>.</summary>
        [Category("Parameters")] public float MaxDistance { get; set; } = 50f;
        [Category("Parameters")] public string? CinematicPath { get; set; }
        [Category("Parameters")] public string? VariableName { get; set; }
        [Category("Parameters")] public string? VariableValue { get; set; }
        /// <summary>Value type for <see cref="GameActionType.SetRegister"/>.</summary>
        [Category("Parameters")] public RegisterValueType RegisterType { get; set; } = RegisterValueType.Bool;
        [Category("Parameters")] public bool RegisterBoolValue { get; set; }
        [Category("Parameters")] public int RegisterIntValue { get; set; }
        [Category("Parameters")] public float RegisterFloatValue { get; set; }
        /// <summary>Destination register name for <see cref="GameActionType.CopyRegister"/>.</summary>
        [Category("Parameters")] public string? RegisterDestName { get; set; }
        /// <summary>New value (as text) for <see cref="GameActionType.CompareAndSetRegister"/> when type is String.</summary>
        [Category("Parameters")] public string? RegisterNewValue { get; set; }
        /// <summary>
        /// Label id for <see cref="GameActionType.BranchLabel"/>, or jump target for
        /// <see cref="GameActionType.Branch"/> / <see cref="GameActionType.BranchIf"/> / <see cref="GameActionType.GotoLabel"/>.
        /// </summary>
        [Category("Parameters")] public string? BranchLabel { get; set; }
        /// <summary>Register check used by <see cref="GameActionType.BranchIf"/>.</summary>
        [Category("Parameters")] public BranchCondition BranchCondition { get; set; } = BranchCondition.IsTrue;
        /// <summary>When true, inverts the <see cref="BranchCondition"/> result before jumping.</summary>
        [Category("Parameters")] public bool InvertCondition { get; set; }
        /// <summary>Click / DoubleClick / Use for <see cref="GameActionType.UseInteraction"/>.</summary>
        [Category("Parameters")] public InteractionInvokeMode InteractionMode { get; set; } = InteractionInvokeMode.Click;
        /// <summary>
        /// Target value for <see cref="GameActionType.EnableInteraction"/> —
        /// sets <see cref="GraphNode.Interaction"/> (player pickability), not per-script.
        /// </summary>
        [Category("Parameters")] public bool InteractionEnabled { get; set; } = true;
        [Category("Parameters")] public string? ScriptName { get; set; }
        [Category("Parameters")] public string? ScriptParams { get; set; }
        /// <summary>Class name of a project <see cref="CustomEvent"/> subclass (also stored in <see cref="ScriptName"/>).</summary>
        [Browsable(false)]
        public string? CustomEventClass
        {
            get => ScriptName;
            set => ScriptName = value;
        }
        /// <summary>Serialized public properties of the selected <see cref="CustomEvent"/> instance.</summary>
        [Browsable(false)]
        public Dictionary<string, object>? CustomProperties { get; set; }
        [Category("Parameters")] public bool DoNotWait { get; set; } = false;
        [Category("Transform")] public Vector2 Position { get; set; }
        [Category("Appearance")] public Vector4 Color { get; set; } = Vector4.One;
        /// <summary>Pixel size for <see cref="GameActionType.DisplayText"/> (on-screen height).</summary>
        [Category("Appearance")] public float FontSize { get; set; } = 48f;
        /// <summary>Text content for <see cref="GameActionType.DisplayText"/>.</summary>
        [Category("Parameters")] public string? DisplayText { get; set; }
        /// <summary>
        /// DisplayText fade-in style: true = reveal left-to-right; false = whole string fades in together.
        /// </summary>
        [Category("Appearance")]
        [Description("Left-to-right character reveal. Off = fade the whole string in together.")]
        public bool FadeLeftToRight { get; set; }

        [Browsable(false)] public List<GameAction> Children { get; set; } = new List<GameAction>();

        public GameAction() { }

        public GameAction(GameActionType type, string name = "")
        {
            Type = type;
            Name = string.IsNullOrEmpty(name) ? type.ToString() : name;
        }

        public bool IsPropertyVisible(string propertyName)
        {
            switch (propertyName)
            {
                case nameof(Name):
                case nameof(Type):
                case nameof(Enabled):
                    return true;

                case nameof(MusicPath):
                    return Type == GameActionType.PlayMusic;

                case nameof(ScenePath):
                    return Type == GameActionType.OpenScene || Type == GameActionType.ChangeMap;

                case nameof(AudioPath):
                    return Type == GameActionType.PlaySfx || Type == GameActionType.PlaySfxAt;

                case nameof(PrefabPath):
                    return Type == GameActionType.SpawnPrefab;

                case nameof(Volume):
                    return Type == GameActionType.PlayMusic
                           || Type == GameActionType.PlaySfx
                           || Type == GameActionType.PlaySfxAt;

                case nameof(Speed):
                    return Type == GameActionType.NavigateTo;

                case nameof(MaxDistance):
                    return Type == GameActionType.PlaySfxAt;

                case nameof(CinematicPath):
                    return Type == GameActionType.PlayCinematic;

                case nameof(Duration):
                    return Type == GameActionType.Wait || Type == GameActionType.ShakeCamera ||
                           Type == GameActionType.FadeIn || Type == GameActionType.FadeOut ||
                           Type == GameActionType.WaitUntilRegister ||
                           Type == GameActionType.WaitUntilInteraction;

                case nameof(DisplayText):
                    return Type == GameActionType.DisplayText;

                case nameof(FontSize):
                    return Type == GameActionType.DisplayText;

                case nameof(FadeLeftToRight):
                    return Type == GameActionType.DisplayText;

                case nameof(ObjectPath):
                    return Type == GameActionType.ActivateObject
                           || Type == GameActionType.DeactivateObject
                           || Type == GameActionType.ClickInteraction
                           || Type == GameActionType.UseInteraction
                           || Type == GameActionType.EnableInteraction
                           || Type == GameActionType.ToggleInteraction
                           || Type == GameActionType.ActivateInteraction
                           || Type == GameActionType.DeactivateInteraction
                           || Type == GameActionType.BeginParticleFX
                           || Type == GameActionType.StopParticleFX
                           || Type == GameActionType.PlaySoundNode
                           || Type == GameActionType.StopSoundNode
                           || Type == GameActionType.DestroyObject
                           || Type == GameActionType.PlaySfxAt
                           || Type == GameActionType.SetLight
                           || Type == GameActionType.NavigateTo
                           || Type == GameActionType.SetNodeActive
                           || Type == GameActionType.PlayAnimation
                           || Type == GameActionType.WaitUntilInteraction
                           || Type == GameActionType.ShowUI
                           || Type == GameActionType.HideUI;

                case nameof(EventPath):
                    return Type == GameActionType.StartEvent || Type == GameActionType.StopEvent;

                case nameof(ConversationPath):
                    return Type == GameActionType.StartConversation;

                case nameof(VariableName):
                    return Type == GameActionType.SetVariable
                           || Type == GameActionType.BranchIf
                           || Type == GameActionType.SetRegister
                           || Type == GameActionType.ToggleRegister
                           || Type == GameActionType.RemoveRegister
                           || Type == GameActionType.AddRegister
                           || Type == GameActionType.SetRegisterOnce
                           || Type == GameActionType.WaitUntilRegister
                           || Type == GameActionType.CompareAndSetRegister
                           || Type == GameActionType.CopyRegister
                           || Type == GameActionType.ClearRegisters;

                case nameof(VariableValue):
                    return Type == GameActionType.SetVariable
                           || (Type == GameActionType.BranchIf && BranchNeedsCompareValue(BranchCondition))
                           || (Type == GameActionType.WaitUntilRegister && BranchNeedsCompareValue(BranchCondition))
                           || (Type == GameActionType.SetRegister && RegisterType == RegisterValueType.String)
                           || (Type == GameActionType.SetRegisterOnce && RegisterType == RegisterValueType.String)
                           || Type == GameActionType.CompareAndSetRegister
                           || Type == GameActionType.PrintLog
                           || Type == GameActionType.NavigateTo; // target node name

                case nameof(RegisterType):
                    return Type == GameActionType.SetRegister
                           || Type == GameActionType.SetRegisterOnce
                           || Type == GameActionType.AddRegister
                           || Type == GameActionType.CompareAndSetRegister;

                case nameof(RegisterBoolValue):
                    return (Type == GameActionType.SetRegister && RegisterType == RegisterValueType.Bool)
                           || (Type == GameActionType.SetRegisterOnce && RegisterType == RegisterValueType.Bool)
                           || (Type == GameActionType.CompareAndSetRegister && RegisterType == RegisterValueType.Bool)
                           || Type == GameActionType.SetNodeActive
                           || Type == GameActionType.SetLight;

                case nameof(RegisterIntValue):
                    return (Type == GameActionType.SetRegister && RegisterType == RegisterValueType.Int)
                           || (Type == GameActionType.SetRegisterOnce && RegisterType == RegisterValueType.Int)
                           || (Type == GameActionType.AddRegister && RegisterType == RegisterValueType.Int)
                           || (Type == GameActionType.CompareAndSetRegister && RegisterType == RegisterValueType.Int);

                case nameof(RegisterFloatValue):
                    return (Type == GameActionType.SetRegister && RegisterType == RegisterValueType.Float)
                           || (Type == GameActionType.SetRegisterOnce && RegisterType == RegisterValueType.Float)
                           || (Type == GameActionType.AddRegister && RegisterType == RegisterValueType.Float)
                           || (Type == GameActionType.CompareAndSetRegister && RegisterType == RegisterValueType.Float)
                           || Type == GameActionType.SetLight; // intensity

                case nameof(RegisterDestName):
                    return Type == GameActionType.CopyRegister;

                case nameof(RegisterNewValue):
                    return Type == GameActionType.CompareAndSetRegister && RegisterType == RegisterValueType.String;

                case nameof(BranchLabel):
                    return Type == GameActionType.BranchIf
                           || Type == GameActionType.BranchLabel
                           || Type == GameActionType.GotoLabel
                           || Type == GameActionType.Branch;

                case nameof(BranchCondition):
                    return Type == GameActionType.BranchIf || Type == GameActionType.WaitUntilRegister;

                case nameof(InvertCondition):
                    return Type == GameActionType.BranchIf || Type == GameActionType.WaitUntilRegister;

                case nameof(InteractionMode):
                    return Type == GameActionType.UseInteraction;

                case nameof(InteractionEnabled):
                    return Type == GameActionType.EnableInteraction;

                case nameof(ScriptName):
                case nameof(ScriptParams):
                    return false; // CallScript retired — use CustomEvent

                case nameof(Value):
                    return Type == GameActionType.ShakeCamera
                           || Type == GameActionType.ChangeMap
                           || Type == GameActionType.TeleportPlayer
                           || Type == GameActionType.PlayAnimation;

                case nameof(Position):
                    return Type == GameActionType.TeleportPlayer
                           || Type == GameActionType.SpawnPrefab
                           || Type == GameActionType.DisplayText;

                case nameof(Color):
                    return Type == GameActionType.SetLight || Type == GameActionType.DisplayText;

                case nameof(DoNotWait):
                    return Type == GameActionType.Wait || Type == GameActionType.FadeIn || 
                           Type == GameActionType.FadeOut || Type == GameActionType.PlayCinematic ||
                           Type == GameActionType.StartEvent || Type == GameActionType.StartConversation ||
                           Type == GameActionType.WaitUntilRegister ||
                           Type == GameActionType.WaitUntilInteraction ||
                           Type == GameActionType.DisplayText;

                case nameof(Children):
                case nameof(CustomEventClass):
                case nameof(CustomProperties):
                    return false;

                default:
                    return false;
            }
        }

        private static bool BranchNeedsCompareValue(BranchCondition condition) =>
            condition is BranchCondition.Equals
                or BranchCondition.NotEquals
                or BranchCondition.GreaterThan
                or BranchCondition.GreaterOrEqual
                or BranchCondition.LessThan
                or BranchCondition.LessOrEqual
                or BranchCondition.StringContains
                or BranchCondition.StringStartsWith
                or BranchCondition.StringEndsWith;
    }

    public class GameEvent
    {
        public string EventID { get; set; } = "new_event";
        public string Description { get; set; } = "";
        public List<GameAction> Actions { get; set; } = new List<GameAction>();

        public GameEvent() { }

        public void Save(string path)
        {
            var options = new System.Text.Json.JsonSerializerOptions { WriteIndented = true };
            options.Converters.Add(new Vector2Converter());
            options.Converters.Add(new Vector3Converter());
            options.Converters.Add(new Vector4Converter());
            
            string json = System.Text.Json.JsonSerializer.Serialize(this, options);
            System.IO.File.WriteAllText(path, json);
        }

        public static GameEvent? Load(string json)
        {
            try
            {
                var options = new System.Text.Json.JsonSerializerOptions();
                options.Converters.Add(new Vector2Converter());
                options.Converters.Add(new Vector3Converter());
                options.Converters.Add(new Vector4Converter());

                var ev = System.Text.Json.JsonSerializer.Deserialize<GameEvent>(json, options);
                if (ev != null)
                    MigrateLegacyActionTypes(ev);
                return ev;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GameEvent] Load error: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Reconcile stale numeric <see cref="GameAction.Type"/> values saved before enum inserts
        /// (e.g. PlayCinematic was 15 until TeleportPlayer was added at 15).
        /// </summary>
        private static void MigrateLegacyActionTypes(GameEvent ev)
        {
            foreach (var action in ev.Actions)
                MigrateLegacyActionType(action);
        }

        private static void MigrateLegacyActionType(GameAction action)
        {
            if (action.Type == GameActionType.TeleportPlayer
                && !string.IsNullOrEmpty(action.CinematicPath))
            {
                action.Type = GameActionType.PlayCinematic;
            }

            foreach (var child in action.Children)
                MigrateLegacyActionType(child);
        }
    }
}

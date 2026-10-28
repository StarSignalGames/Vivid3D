using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.AI;
using Virtual3D.UI;

namespace Virtual3D.Graphs
{
    /// <summary>
    /// Visual node for hierarchical state machines — top-down Flow pins (In=Top, Out=Bottom).
    /// Chrome is drawn by <see cref="StateGraphVisualStyle"/> (no inline TextLabels).
    /// </summary>
    [NodeCategory("State")]
    public sealed class StateMachineEditorNode : EditorNode
    {
        public string AssetId { get; }
        public StateNodeKind Kind { get; set; }
        public string? TypeName { get; set; }
        public bool IsEntryOrDefault { get; set; }
        public bool IsDebugActive { get; set; }
        public new string? Description
        {
            get => base.Description;
            set => base.Description = value ?? "";
        }

        public EditorPin InPin { get; }
        public EditorPin OutPin { get; }

        public bool IsComposite => Kind is StateNodeKind.Composite or StateNodeKind.Parallel;

        public StateMachineEditorNode(string assetId, string name, StateNodeKind kind)
            : base(name, "")
        {
            AssetId = assetId;
            Kind = kind;
            // Defaults are a floor — StateGraphVisualStyle.FitNodeSize grows width/height to text
            bool chrome = kind is StateNodeKind.Entry or StateNodeKind.Exit or StateNodeKind.Any
                or StateNodeKind.History or StateNodeKind.Conduit or StateNodeKind.Alias;
            Size = new Vector2(chrome ? 212f : 248f, chrome ? 82f : 96f);

            InPin = AddInput("In", PinType.Flow);
            InPin.Side = EditorPinSide.Top;
            OutPin = AddOutput("Out", PinType.Flow);
            OutPin.Side = EditorPinSide.Bottom;
        }

        public override Vector4 GetTitleColor()
        {
            if (IsDebugActive)
                return new Vector4(0.95f, 0.62f, 0.18f, 1f);
            return Kind switch
            {
                StateNodeKind.Entry => new Vector4(0.22f, 0.72f, 0.48f, 1f),
                StateNodeKind.Exit => new Vector4(0.86f, 0.32f, 0.38f, 1f),
                StateNodeKind.Any => new Vector4(0.92f, 0.68f, 0.28f, 1f),
                StateNodeKind.Conduit => new Vector4(0.55f, 0.58f, 0.78f, 1f),
                StateNodeKind.Alias => new Vector4(0.5f, 0.7f, 0.78f, 1f),
                StateNodeKind.History => new Vector4(0.72f, 0.52f, 0.88f, 1f),
                StateNodeKind.Final => new Vector4(0.9f, 0.35f, 0.4f, 1f),
                StateNodeKind.Parallel => new Vector4(0.35f, 0.7f, 0.88f, 1f),
                StateNodeKind.Composite => new Vector4(0.62f, 0.5f, 0.9f, 1f),
                _ when IsEntryOrDefault => new Vector4(0.35f, 0.65f, 0.95f, 1f),
                _ => new Vector4(0.35f, 0.72f, 0.55f, 1f)
            };
        }

        public override float GetBodyContentHeight() => 0f;

        public override List<UIControl> CreateInlineControls(float nodeWidth)
            => new(); // StateGraphVisualStyle paints title/subtitle; avoid overlapping TextLabels
    }
}

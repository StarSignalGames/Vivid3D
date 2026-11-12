using OpenTK.Mathematics;

namespace VirtualEditor.Gizmos
{
    public enum GizmoDragKind
    {
        None,
        Translate,
        Rotate
    }

    public struct GizmoDragVisual
    {
        public bool IsActive;
        public GizmoDragKind Kind;
        public string AxisLabel;
        public Vector3 WorldStart;
        public Vector3 WorldEnd;
        public Vector3 AxisDirection;
        public Vector3 ArcBasisU;
        public Vector3 ArcBasisV;
        public Vector3 ReferenceArcBasisU;
        public Vector3 ReferenceArcBasisV;
        public float ReferenceArcSpan;
        public float ArcRadius;
        public float Value;
        public float DisplayValue;
        public string ValueText;
        public Vector4 Color;
        public bool StepMode;

        public static GizmoDragVisual Inactive => default;

        public void Clear()
        {
            this = Inactive;
        }
    }
}

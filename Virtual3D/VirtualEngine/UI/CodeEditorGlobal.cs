using OpenTK.Mathematics;

namespace Virtual3D.UI
{
    public class CodeTheme
    {
        public Vector4 KeywordColor { get; set; } = new Vector4(0.3f, 0.6f, 0.9f, 1.0f);
        public Vector4 NumberColor { get; set; } = new Vector4(0.9f, 0.6f, 0.3f, 1.0f);
        public Vector4 ClassColor { get; set; } = new Vector4(0.3f, 0.8f, 0.6f, 1.0f);
        public Vector4 VariableColor { get; set; } = new Vector4(0.7f, 0.7f, 0.8f, 1.0f);
        public Vector4 StringColor { get; set; } = new Vector4(0.8f, 0.5f, 0.3f, 1.0f);
        public Vector4 CommentColor { get; set; } = new Vector4(0.4f, 0.6f, 0.4f, 1.0f);
        public Vector4 NormalColor { get; set; } = new Vector4(0.9f, 0.9f, 0.9f, 1.0f);
    }

    public class CodeDark : CodeTheme
    {
        public CodeDark()
        {
            KeywordColor = new Vector4(0.2f, 0.6f, 0.9f, 1.0f);    // Custom Keyword Blue
            NumberColor = new Vector4(0.9f, 0.6f, 0.3f, 1.0f);     // Amber for Numbers
            ClassColor = new Vector4(0.1f, 0.8f, 0.6f, 1.0f);      // Teal/Cyan for Classes
            VariableColor = new Vector4(0.6f, 0.8f, 1.0f, 1.0f);   // Light Blue for Variables
            StringColor = new Vector4(0.8f, 0.5f, 0.3f, 1.0f);     // Soft Orange for Strings
            CommentColor = new Vector4(0.4f, 0.5f, 0.4f, 1.0f);    // Dimmed Green for Comments
            NormalColor = new Vector4(0.9f, 0.9f, 0.9f, 1.0f);     // Off-White for standard text
        }
    }

    public enum IntellisenseMode
    {
        Smart,
        Verbose
    }

    public static class CodeEditorGlobal
    {
        public static CodeTheme Theme { get; set; } = new CodeDark();
        public static IntellisenseMode IntellisenseMode { get; set; } = IntellisenseMode.Smart;
    }
}

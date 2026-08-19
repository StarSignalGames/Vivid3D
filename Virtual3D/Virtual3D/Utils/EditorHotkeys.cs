using Virtual3D.Input;
using Virtual3D.UI;
using Keys = OpenTK.Windowing.GraphicsLibraryFramework.Keys;

namespace VirtualEditor.Utils
{
    public static class EditorHotkeys
    {
        public static bool ControlDown =>
            GameInput.IsKeyDown(Keys.LeftControl) || GameInput.IsKeyDown(Keys.RightControl);

        public static bool IsTyping()
        {
            var focused = GameUI.FocusedControl;
            if (focused == null)
                return false;
            if (focused is TextInput or NumberInput or ITextEditor)
                return true;
            string name = focused.GetType().Name;
            return name is "ICodeView" or "ICodeEditorWindow";
        }
    }
}

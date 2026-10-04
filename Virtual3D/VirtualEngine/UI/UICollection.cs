using System.Collections.Generic;
using System.Linq;

namespace Virtual3D.UI
{
    public class UICollection : List<UIControl>
    {
        /// <summary>When true, this document uses <see cref="Opacity"/> as a GUI-wide alpha.</summary>
        public bool UseOpacity { get; set; }

        /// <summary>GUI-wide alpha (0 = invisible, 1 = fully visible). Used only when <see cref="UseOpacity"/> is on.</summary>
        public float Opacity { get; set; } = 1f;

        /// <summary>
        /// Optional per-document GUI MSAA override for the host <see cref="GameUI"/>.
        /// Null inherits editor/game Performance defaults.
        /// </summary>
        public Virtual3D.Draw.GameRenderer.MsaaQuality? MsaaQuality { get; set; }

        public UICollection() { }
        public UICollection(IEnumerable<UIControl> collection) : base(collection) { }

        public T? FindControl<T>(string textOrName) where T : UIControl
        {
            foreach (var root in this)
            {
                var found = FindControlRecursive<T>(root, textOrName);
                if (found != null) 
                {
                    Console.WriteLine($"[UICollection] Found '{textOrName}' as {typeof(T).Name}");
                    return found;
                }
            }
            Console.WriteLine($"[UICollection] FAILED to find '{textOrName}' as {typeof(T).Name}");
            return null;
        }

        private T? FindControlRecursive<T>(UIControl control, string textOrName) where T : UIControl
        {
            // Console.WriteLine($"[UICollection] Checking {control.GetType().Name} (Text: '{control.Text}', Name: '{control.Name}') vs '{textOrName}'");
            if (control is T t && (control.Text == textOrName || control.Name == textOrName))
                return t;

            foreach (var child in control.Children)
            {
                var found = FindControlRecursive<T>(child, textOrName);
                if (found != null) return found;
            }
            return null;
        }
    }
}

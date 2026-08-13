using Virtual3D.Core;
using System;

namespace VirtualEditor
{
    public static class Editor
    {
        public static LightWindow? ActiveWindow { get; set; }

        public static void BeginSplash()
        {
            ActiveWindow?.StartSplash();
        }

        public static void BeginSplas()
        {
            BeginSplash();
        }

        public static void EndSplash()
        {
            ActiveWindow?.EndSplash();
        }
    }
}

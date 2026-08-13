using Virtual3D.Draw;
using Virtual3D.UI;

namespace VirtualEditor.Utils
{
    /// <summary>
    /// Themed toast notifications rendered in a floating OS window (bottom-right).
    /// </summary>
    public static class Notifications
    {
        public static void Send(string title, string content, float durationSeconds = NotificationManager.DefaultDuration, Tex2D? image = null)
        {
            NotificationManager.Send(title, content, durationSeconds, image);
        }
    }
}

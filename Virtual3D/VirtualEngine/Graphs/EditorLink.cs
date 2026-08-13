namespace Virtual3D.UI
{
    public class EditorLink
    {
        public EditorPin Start { get; } // Output
        public EditorPin End { get; }   // Input

        public EditorLink(EditorPin start, EditorPin end)
        {
            Start = start;
            End = end;
        }
    }
}

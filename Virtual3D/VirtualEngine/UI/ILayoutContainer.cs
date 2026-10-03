namespace Virtual3D.UI
{
    /// <summary>
    /// Layout containers (IVBox/IHBox) that relayout children on demand instead of every frame.
    /// </summary>
    public interface ILayoutContainer
    {
        /// <summary>True while <see cref="PerformLayout"/> is assigning child Position/Size.</summary>
        bool IsPerformingLayout { get; }

        /// <summary>Mark for relayout on the next Update (or call RecalculateLayout to run now).</summary>
        void FlagLayoutDirty();
    }
}

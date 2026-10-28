using System;

namespace Virtual3D.AI
{
    /// <summary>
    /// Marks a concrete <see cref="GameSubState"/> for the State Editor palette and .stm type binding.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, Inherited = false)]
    public sealed class GameSubStateAttribute : Attribute
    {
        public string DisplayName { get; }
        public string Category { get; set; } = "General";
        public string Description { get; set; } = "";

        public GameSubStateAttribute(string displayName)
        {
            DisplayName = displayName;
        }
    }
}

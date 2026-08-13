using System;

namespace Virtual3D.Graphs
{
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
    public class NodeAttribute : Attribute
    {
        public string DisplayName { get; }

        public NodeAttribute(string displayName)
        {
            DisplayName = displayName;
        }
    }

    [AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = true)]
    public class NodeCategoryAttribute : Attribute
    {
        public string Category { get; }

        public NodeCategoryAttribute(string category)
        {
            Category = category;
        }
    }
    [AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
    public class NodePropertyAttribute : Attribute
    {
        public NodePropertyAttribute() { }
    }

    [AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
    public class GraphVariableAttribute : Attribute
    {
        public GraphVariableAttribute() { }
    }
}

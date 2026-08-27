using System;

namespace Virtual3D.UI
{
    [AttributeUsage(AttributeTargets.Property)]
    public class RangeAttribute : Attribute
    {
        public float Min { get; }
        public float Max { get; }

        public RangeAttribute(float min, float max)
        {
            Min = min;
            Max = max;
        }
    }

    [AttributeUsage(AttributeTargets.Property)]
    public class HideInEditorAttribute : Attribute { }

    [AttributeUsage(AttributeTargets.Property)]
    public class ShowInEditorAttribute : Attribute { }

    [AttributeUsage(AttributeTargets.Property)]
    public class UserPropertyAttribute : Attribute { }

    /// <summary>
    /// Marks a property as design-time configuration rather than gameplay state. Play does not
    /// snapshot it and Stop does not revert it, so edits made while the scene runs survive into
    /// the saved scene (Stop would otherwise restore the value from when Play started).
    /// </summary>
    [AttributeUsage(AttributeTargets.Property)]
    public class AuthoringPropertyAttribute : Attribute { }

    /// <summary>
    /// Marks a string property as a script class reference. The properties editor shows an
    /// <see cref="IClassReferenceField"/> filtered to <see cref="FilterType"/>.
    /// </summary>
    [AttributeUsage(AttributeTargets.Property)]
    public class ClassReferenceAttribute : Attribute
    {
        public Type FilterType { get; }

        public ClassReferenceAttribute(Type filterType)
        {
            FilterType = filterType ?? throw new ArgumentNullException(nameof(filterType));
        }
    }

    /// <summary>
    /// Marks a string property for a multi-line text editor in the properties panel
    /// (newlines preserved; word-wrap in the editor).
    /// </summary>
    [AttributeUsage(AttributeTargets.Property)]
    public class MultilineTextAttribute : Attribute
    {
        /// <summary>Visible height of the editor, in text lines (pushes following properties down).</summary>
        public int Lines { get; set; } = 4;

        public MultilineTextAttribute() { }

        public MultilineTextAttribute(int lines)
        {
            Lines = Math.Max(1, lines);
        }
    }
}


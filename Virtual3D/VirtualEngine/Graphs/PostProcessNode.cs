using Virtual3D.UI;
using OpenTK.Mathematics;
using System.Collections.Generic;
using System;
using System.IO;

namespace Virtual3D.Graphs
{
    /// <summary>
    /// Base class for all post-process graph nodes.
    /// Decoupled from the Material system.
    /// </summary>
    public abstract class PostProcessNode : EditorNode
    {
        public PostProcessNode(string name, string description = "") : base(name, description)
        {
        }

        /// <summary>
        /// Returns the professional category color for Post-Process nodes.
        /// </summary>
        public override Vector4 GetTitleColor()
        {
            var type = this.GetType();
            var categoryAttr = Attribute.GetCustomAttribute(type, typeof(NodeCategoryAttribute)) as NodeCategoryAttribute;
            
            if (categoryAttr == null) return base.GetTitleColor();

            return categoryAttr.Category.ToUpper() switch
            {
                "FILTERS" => new Vector4(0.50f, 0.20f, 0.70f, 1.0f),    // Purple
                "INPUT" => new Vector4(0.12f, 0.45f, 0.45f, 1.0f),      // Teal
                "GRADING" => new Vector4(0.70f, 0.40f, 0.15f, 1.0f),    // Orange
                "OUTPUT" => new Vector4(0.65f, 0.15f, 0.15f, 1.0f),     // Red
                _ => base.GetTitleColor()
            };
        }
    }

    /// <summary>
    /// A dynamic node that represents a Post-Process Pass (a compiled material).
    /// </summary>
    public class PPPassNode : PostProcessNode
    {
        public override Vector4 GetTitleColor()
        {
            return new Vector4(0.15f, 0.35f, 0.65f, 1.0f); // Action Blue
        }

        private string _materialTypeName = "";
        public string MaterialTypeName 
        { 
            get => _materialTypeName;
            set
            {
                if (_materialTypeName == value) 
                {
                    // Even if the name hasn't changed, we might need to try instantiating 
                    // if it was null due to a previous load failure.
                    if (Material == null) EnsureMaterialInstance();
                    return;
                }
                _materialTypeName = value;
                EnsureMaterialInstance();
            }
        }

        public void EnsureMaterialInstance()
        {
            if (string.IsNullOrEmpty(_materialTypeName)) return;
            if (Material != null) return;

            var type = Virtual3D.Scripting.ScriptManager.Instance.GetScriptType(_materialTypeName);
            if (type != null)
            {
                InstantiateMaterial(type);
                
                // Re-initialize pins
                Inputs.Clear();
                Outputs.Clear();

                foreach (var prop in type.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
                {
                    if (prop.PropertyType.Name == "Tex2D" && Attribute.IsDefined(prop, typeof(GraphVariableAttribute)))
                    {
                        AddInput(prop.Name, PinType.Tex2D);
                    }
                }
                AddOutput("Result", PinType.Tex2D);
            }
        }
        
        [System.ComponentModel.Browsable(false)]
        public Virtual3D.Draw.UserMaterial? Material { get; set; }

        public PPPassNode() : base("Pass", "Post-Process Pass")
        {
        }

        public PPPassNode(Type materialType) : base(materialType.Name, "Post-Process Pass")
        {
            MaterialTypeName = materialType.FullName ?? materialType.Name;
            InstantiateMaterial(materialType);

            Inputs.Clear();
            Outputs.Clear();

            // Use reflection to find all Tex2D properties (these are our pass inputs)
            foreach (var prop in materialType.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
            {
                if (prop.PropertyType.Name == "Tex2D" && Attribute.IsDefined(prop, typeof(GraphVariableAttribute)))
                {
                    AddInput(prop.Name, PinType.Tex2D);
                }
            }

            // Standard Tex2D output for all passes (the resulting buffer)
            AddOutput("Result", PinType.Tex2D);
        }

        private void InstantiateMaterial(Type type)
        {
            // Temporarily switch CWD so the material's constructor can find its shaders
            string oldDir = Directory.GetCurrentDirectory();
            string? scriptDir = Virtual3D.Scripting.ScriptManager.Instance.ScriptsDirectory;
            bool changedDir = false;

            if (!string.IsNullOrEmpty(scriptDir) && Directory.Exists(scriptDir))
            {
                Directory.SetCurrentDirectory(scriptDir);
                changedDir = true;
            }

            try
            {
                Material = Activator.CreateInstance(type) as Virtual3D.Draw.UserMaterial;
            }
            finally
            {
                if (changedDir) Directory.SetCurrentDirectory(oldDir);
            }
        }

        public void SyncMaterialProperties(Dictionary<string, string> properties)
        {
            if (Material == null) return;
            var type = Material.GetType();
            foreach (var entry in properties)
            {
                var prop = type.GetProperty(entry.Key);
                if (prop != null && prop.CanWrite)
                {
                    try
                    {
                        if (prop.PropertyType == typeof(float)) prop.SetValue(Material, float.Parse(entry.Value));
                        else if (prop.PropertyType == typeof(int)) prop.SetValue(Material, int.Parse(entry.Value));
                        else if (prop.PropertyType == typeof(bool)) prop.SetValue(Material, bool.Parse(entry.Value));
                        else if (prop.PropertyType == typeof(string)) prop.SetValue(Material, entry.Value);
                    }
                    catch { }
                }
            }
        }
    }
}

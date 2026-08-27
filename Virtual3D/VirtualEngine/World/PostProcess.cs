using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Reflection;
using Virtual3D.Draw;
using Silk.NET.Vulkan;
using Virtual3D.ECS;

namespace Virtual3D.World
{
    /// <summary>
    /// A named snapshot of a PostProcess's property values that can be applied in one click.
    /// </summary>
    public class PostProcessPreset
    {
        public string Name { get; }
        private readonly Dictionary<string, object> _values;

        public PostProcessPreset(string name, Dictionary<string, object> values)
        {
            Name = name;
            _values = values;
        }

        /// <summary>Apply this preset's property values to the given PostProcess instance.</summary>
        public void Apply(PostProcess target)
        {
            var type = target.GetType();
            foreach (var kv in _values)
            {
                var prop = type.GetProperty(kv.Key, BindingFlags.Public | BindingFlags.Instance);
                if (prop != null && prop.CanWrite)
                {
                    try
                    {
                        object? value = kv.Value;
                        // Convert.ChangeType cannot construct Vector2/3/4; assign when already the right type.
                        if (value != null && prop.PropertyType.IsInstanceOfType(value))
                            prop.SetValue(target, value);
                        else
                            prop.SetValue(target, Convert.ChangeType(value, prop.PropertyType));
                    }
                    catch { /* silently skip mismatched types */ }
                }
            }
        }
    }

    public abstract class PostProcess : IDisposable
    {
        [Browsable(false)]
        public abstract string Name { get; }

        /// <summary>Toggled only via the Post Processes list checkbox — not shown in the property grid.</summary>
        [Browsable(false)]
        public bool Enabled { get; set; } = false;
        
        [Browsable(false)]
        public bool IsAltered { get; set; } = false;

        /// <summary>Override to supply named presets. Return empty list for no presets.</summary>
        [Browsable(false)]
        public virtual IReadOnlyList<PostProcessPreset> Presets { get; } = Array.Empty<PostProcessPreset>();

        public abstract void Apply(Draw2D renderer, RenderTarget2D source, RenderTarget2D? destination, Action<Draw2D, string>? maskRequest = null);
        
        public virtual void ApplyVulkan(VulkanRTManager rt, CommandBuffer cmd, Image sourceImage, ImageView sourceView, Image dstImage, ImageView dstView, CameraComponent camera) { }

        public virtual void Resize(int width, int height) { }

        public virtual void Dispose() { }
    }
}


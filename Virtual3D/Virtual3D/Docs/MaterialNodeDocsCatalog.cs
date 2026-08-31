using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Virtual3D.Graphs;
using Virtual3D.UI;

namespace VirtualEditor.Docs
{
    public sealed class MaterialNodePinDoc
    {
        public string Name { get; set; } = "";
        public string Type { get; set; } = "";
        public string Direction { get; set; } = "";
        public string Description { get; set; } = "";
        public string? DefaultValue { get; set; }
    }

    public sealed class MaterialNodePropDoc
    {
        public string Name { get; set; } = "";
        public string Type { get; set; } = "";
        public string Description { get; set; } = "";
    }

    public sealed class MaterialNodeDocEntry
    {
        public string Id { get; set; } = "";
        public string DisplayName { get; set; } = "";
        public string Category { get; set; } = "";
        public string ClassName { get; set; } = "";
        public string Description { get; set; } = "";
        public List<MaterialNodePinDoc> Inputs { get; set; } = new();
        public List<MaterialNodePinDoc> Outputs { get; set; } = new();
        public List<MaterialNodePropDoc> Properties { get; set; } = new();
        public string Image { get; set; } = "";
    }

    /// <summary>
    /// Discovers Material Editor palette nodes via <see cref="NodeRegistry"/> and builds pin docs from live instances.
    /// </summary>
    public static class MaterialNodeDocsCatalog
    {
        public static List<MaterialNodeDocEntry> Build()
        {
            NodeRegistry.Initialize();
            var usedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var entries = new List<MaterialNodeDocEntry>();

            foreach (var info in NodeRegistry.FindNodes("", typeof(MaterialNode))
                         .GroupBy(n => n.Type)
                         .Select(g => g.First())
                         .OrderBy(n => n.Category, StringComparer.OrdinalIgnoreCase)
                         .ThenBy(n => n.DisplayName, StringComparer.OrdinalIgnoreCase))
            {
                if (!typeof(MaterialNode).IsAssignableFrom(info.Type) || info.Type.IsAbstract)
                    continue;

                EditorNode? instance;
                try
                {
                    instance = Activator.CreateInstance(info.Type) as EditorNode;
                }
                catch
                {
                    continue;
                }

                if (instance == null)
                    continue;

                string id = MakeUniqueId(info.Type.Name, info.DisplayName, usedIds);
                var entry = new MaterialNodeDocEntry
                {
                    Id = id,
                    DisplayName = string.IsNullOrWhiteSpace(info.DisplayName) ? info.Type.Name : info.DisplayName,
                    Category = string.IsNullOrWhiteSpace(info.Category) ? "Uncategorized" : info.Category,
                    ClassName = info.Type.Name,
                    Description = string.IsNullOrWhiteSpace(instance.Description)
                        ? DescribeNode(info.DisplayName, info.Category, info.Type.Name)
                        : instance.Description,
                    Image = $"nodes/{id}.png"
                };

                foreach (var pin in instance.Inputs)
                {
                    entry.Inputs.Add(new MaterialNodePinDoc
                    {
                        Name = pin.Name,
                        Type = pin.Type.ToString(),
                        Direction = "Input",
                        DefaultValue = string.IsNullOrEmpty(pin.VisualDefaultValue) ? null : pin.VisualDefaultValue,
                        Description = DescribePin(pin.Name, pin.Type, isInput: true)
                    });
                }

                foreach (var pin in instance.Outputs)
                {
                    entry.Outputs.Add(new MaterialNodePinDoc
                    {
                        Name = pin.Name,
                        Type = pin.Type.ToString(),
                        Direction = "Output",
                        Description = DescribePin(pin.Name, pin.Type, isInput: false)
                    });
                }

                foreach (var prop in info.Type.GetProperties(BindingFlags.Instance | BindingFlags.Public)
                             .Where(p => p.CanRead && p.CanWrite && p.DeclaringType != typeof(EditorNode) && p.DeclaringType != typeof(object)))
                {
                    if (prop.GetCustomAttribute<System.ComponentModel.BrowsableAttribute>()?.Browsable == false)
                        continue;
                    if (prop.Name is "Id" or "Name" or "Description" or "Position" or "Size" or "OwnerGraph" or "SideBySideLayout")
                        continue;
                    if (prop.PropertyType == typeof(Guid) || typeof(Delegate).IsAssignableFrom(prop.PropertyType))
                        continue;
                    if (prop.GetIndexParameters().Length > 0)
                        continue;

                    entry.Properties.Add(new MaterialNodePropDoc
                    {
                        Name = prop.Name,
                        Type = SimplifyTypeName(prop.PropertyType),
                        Description = DescribeProperty(prop.Name, prop.PropertyType)
                    });
                }

                entries.Add(entry);
            }

            return entries;
        }

        public static string MakeUniqueId(string className, string displayName, HashSet<string> used)
        {
            string baseId = ToSlug(className);
            // Prefer class-based ids so duplicate display names stay unique.
            if (string.IsNullOrEmpty(baseId))
                baseId = ToSlug(displayName);
            if (string.IsNullOrEmpty(baseId))
                baseId = "node";

            string id = "node-" + baseId;
            if (used.Add(id))
                return id;

            int i = 2;
            while (!used.Add(id + "-" + i))
                i++;
            return id + "-" + i;
        }

        public static string ToSlug(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return "";
            string s = Regex.Replace(text, @"([a-z0-9])([A-Z])", "$1-$2");
            s = Regex.Replace(s, @"[^a-zA-Z0-9]+", "-").Trim('-').ToLowerInvariant();
            return s;
        }

        public static string CategorySlug(string category)
        {
            string s = ToSlug(category);
            return string.IsNullOrEmpty(s) ? "uncategorized" : s;
        }

        private static string SimplifyTypeName(Type t)
        {
            if (t == typeof(float)) return "float";
            if (t == typeof(int)) return "int";
            if (t == typeof(bool)) return "bool";
            if (t == typeof(string)) return "string";
            if (t.Name.StartsWith("Vector", StringComparison.Ordinal)) return t.Name;
            return t.Name;
        }

        private static string DescribeNode(string displayName, string category, string className)
        {
            if (!string.IsNullOrWhiteSpace(displayName))
                return $"{displayName} node in the {category} category ({className}).";
            return $"{className} material graph node ({category}).";
        }

        private static string DescribeProperty(string name, Type type)
        {
            string key = name.ToLowerInvariant();
            return key switch
            {
                "value" => "Constant value stored on the node and written into the generated shader.",
                "texturepath" => "Project-relative path of the texture asset sampled by this node.",
                "issrgb" => "When true, the texture is sampled as sRGB color data.",
                "flipy" => "When true, flips the green channel of the normal map (OpenGL vs DirectX convention).",
                "discardthreshold" => "Alpha cutoff; fragments below this threshold are discarded.",
                "flipnormaly" => "When true, flips the Y component of the tangent-space normal.",
                "transparentpath" => "When true, alpha is blended in a forward pass after lighting instead of deferred cutout.",
                "refractionpath" => "When true, the lit scene is grabbed and distorted by this material's normal. Forward alpha blending is skipped so the undistorted scene is not composited on top.",
                "refractionstrength" => "How far screen UVs are offset by the view-space shading normal during refraction.",
                "cullbackface" => "When true, back faces are culled; when false the material is double-sided.",
                "variablename" => "Name of the graph variable this node reads.",
                "r" => "Include the red (X) component in the masked output.",
                "g" => "Include the green (Y) component in the masked output.",
                "b" => "Include the blue (Z) component in the masked output.",
                "a" => "Include the alpha (W) component in the masked output.",
                _ => type == typeof(bool)
                    ? $"Boolean option '{name}' exposed on the node."
                    : $"Editable property '{name}' ({SimplifyTypeName(type)}) on the node."
            };
        }

        public static string DescribePin(string name, PinType type, bool isInput)
        {
            string dir = isInput ? "Input" : "Output";
            string typeEn = PinTypeEnglish(type);
            string key = name.Trim().ToLowerInvariant();

            string? meaning = key switch
            {
                "albedo" => "Base color of the surface. RGB is color; W is often treated as alpha when wired to alpha workflows.",
                "metallic" => "Metallic factor. 0 is dielectric, 1 is fully metallic.",
                "roughness" => "Surface roughness. 0 is mirror-smooth, 1 is fully rough.",
                "normal" => "Tangent-space or world-space normal vector used for lighting.",
                "emissive" => "Self-illumination color added on top of lit shading.",
                "ao" => "Ambient occlusion factor that darkens recessed areas.",
                "alpha" => "Opacity / alpha mask value.",
                "displacement" => "Displacement or height offset vector applied to the surface.",
                "color" => "Color value (typically RGBA).",
                "value" => isInput ? "Value fed into the node." : "Resulting constant or computed value.",
                "sampler" => "Texture sampler resource used for lookups.",
                "uv" => "Texture coordinates (usually 0–1 across the surface).",
                "tiling" => "Scale applied to UVs (repeat density).",
                "offset" => "Translation applied to UVs or another vector.",
                "speed" => "Scroll speed for UV animation.",
                "time" => "Time value in seconds (or a custom time input).",
                "dt" => "Frame delta time in seconds.",
                "sin(t)" => "Sine of the current time.",
                "cos(t)" => "Cosine of the current time.",
                "pos" => "Position vector.",
                "dir" => "Direction vector (typically normalized).",
                "tangent" => "Surface tangent vector.",
                "bitangent" => "Surface bitangent (binormal) vector.",
                "in" => isInput ? "Primary value to process." : "Processed result.",
                "out" => "Node result.",
                "a" => isInput ? "First operand." : "Result channel A / first component path.",
                "b" => type == PinType.Float
                    ? (isInput ? "Blue / Z channel, or second operand when used as a math input." : "Blue channel extracted from the input.")
                    : (isInput ? "Second operand." : "Result channel B."),
                "base" => "Base of a power / exponential expression.",
                "exp" => "Exponent.",
                "edge" => "Threshold edge for step functions.",
                "edge0" => "Lower edge of a smooth step.",
                "edge1" => "Upper edge of a smooth step.",
                "min" => "Minimum bound.",
                "max" => "Maximum bound.",
                "t" => "Interpolation factor (typically 0-1).",
                "x" => "X component.",
                "y" => "Y component.",
                "z" => "Z component.",
                "w" => "W component.",
                "r" => isInput ? "Red / X channel." : "Red channel extracted from the input.",
                "g" => isInput ? "Green / Y channel." : "Green channel extracted from the input.",
                "rgba" => "Full RGBA color sample.",
                "rgb" => "RGB color without alpha.",
                "cells" => "Voronoi cell coordinate feature.",
                "height" => "Height / elevation scalar.",
                "heightmap" => "Height map sampler used for parallax or displacement.",
                "viewdir" => "View direction from the surface toward the camera.",
                "scale" => "Scalar scale controlling frequency or strength.",
                "blend" => "Blend sharpness or mix weight.",
                "position" => "World or local position used for sampling.",
                "anchor" => "Pivot point for rotation.",
                "rotation" => "Rotation angle (radians unless noted by the node).",
                "width" => "Horizontal tile count or width parameter.",
                "tile" => "Flipbook frame index.",
                "steps" => "Number of quantization steps.",
                "strength" => "Effect intensity multiplier.",
                "hue" => "Hue adjustment amount.",
                "sat" => "Saturation adjustment amount.",
                "val" => "Value / brightness adjustment amount.",
                "near" => "Near distance for a fade.",
                "far" => "Far distance for a fade.",
                "true" => "Value used when the switch is on / true.",
                "false" => "Value used when the switch is off / false.",
                "switch" => "Selector; non-zero typically chooses the True path.",
                "amount" => "Blur or effect amount.",
                "threshold" => "Cutoff value for comparison.",
                "matrix" => "Transform matrix applied to the vector.",
                "vec" => "Vector to transform.",
                "eta" => "Index-of-refraction ratio for refraction.",
                "inmin" => "Lower bound of the input range for remap.",
                "inmax" => "Upper bound of the input range for remap.",
                "outmin" => "Lower bound of the output range for remap.",
                "outmax" => "Upper bound of the output range for remap.",
                _ => null
            };

            string typeNote = type == PinType.Wildcard
                ? " Type is Wildcard and adapts to the connected wire."
                : $" Type: {typeEn}.";

            if (meaning != null)
                return $"{dir}. {meaning}{typeNote}";

            return $"{dir} pin named '{name}'.{typeNote}";
        }

        private static string PinTypeEnglish(PinType type) => type switch
        {
            PinType.Float => "Float (scalar)",
            PinType.Int => "Int",
            PinType.Vec2 => "Vector2",
            PinType.Vec3 => "Vector3",
            PinType.Vec4 => "Vector4",
            PinType.Mat3 => "Matrix3",
            PinType.Mat4 => "Matrix4",
            PinType.Tex2D => "Tex2D (texture asset)",
            PinType.Sampler2D => "Sampler2D (2D texture)",
            PinType.SamplerCube => "SamplerCube (cube map)",
            PinType.Wildcard => "Wildcard (adapts on connect)",
            PinType.String => "String",
            PinType.Flow => "Flow (execution)",
            PinType.Bool => "Bool",
            PinType.GraphNode => "GraphNode reference",
            _ => type.ToString()
        };
    }
}

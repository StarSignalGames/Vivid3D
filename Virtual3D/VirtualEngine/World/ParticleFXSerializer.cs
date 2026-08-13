using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.ComponentModel;
using OpenTK.Mathematics;

namespace Virtual3D.World
{
    public static class ParticleFXSerializer
    {
        public class PFXData
        {
            public string Version { get; set; } = "1.0";
            public EmitterData Root { get; set; } = new EmitterData();
        }

        public class EmitterData
        {
            public string Type { get; set; } = "";
            public string Name { get; set; } = "";
            public Dictionary<string, object> Properties { get; set; } = new Dictionary<string, object>();
            public List<EmitterData> Children { get; set; } = new List<EmitterData>();
        }

        public static string Save(ParticleEmitter root)
        {
            var pfx = new PFXData
            {
                Root = SerializeEmitterRecursive(root, true)
            };

            var options = new JsonSerializerOptions { WriteIndented = true };
            return JsonSerializer.Serialize(pfx, options);
        }

        public static ParticleEmitter? Load(string json)
        {
            if (string.IsNullOrEmpty(json)) return null;

            try
            {
                var pfx = JsonSerializer.Deserialize<PFXData>(json);
                if (pfx == null) return null;

                return DeserializeEmitterRecursive(pfx.Root);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[PFXSerializer] Error loading PFX: {ex.Message}");
                return null;
            }
        }

        private static EmitterData SerializeEmitterRecursive(ParticleEmitter emitter, bool forceLocalZero)
        {
            var data = new EmitterData
            {
                Type = emitter.GetType().FullName ?? emitter.GetType().Name,
                Name = emitter.Name,
                Properties = new Dictionary<string, object>(),
                Children = new List<EmitterData>()
            };

            // Recursively serialize children that are emitters
            foreach (var child in emitter.Children)
            {
                if (child is ParticleEmitter childEmitter)
                {
                    data.Children.Add(SerializeEmitterRecursive(childEmitter, false));
                }
            }

            // Capture properties
            var props = emitter.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0 &&
                       p.GetCustomAttribute<BrowsableAttribute>()?.Browsable != false);

            foreach (var prop in props)
            {
                // Basic exclusions
                if (prop.Name == "Parent" || prop.Name == "Children" || prop.Name == "OwnerUI" || prop.Name == "Name") continue;
                
                // Force root position to 0,0 and ensure IsPlaying is false for templates
                if (forceLocalZero && prop.Name == "Position")
                {
                    data.Properties[prop.Name] = new float[] { 0, 0 };
                    continue;
                }

                if (prop.Name == "IsPlaying")
                {
                    data.Properties[prop.Name] = false;
                    continue;
                }

                try
                {
                    object? val = prop.GetValue(emitter);
                    if (val == null) continue;

                    Type pt = prop.PropertyType;
                    
                    // Simple types
                    if (pt.IsPrimitive || pt == typeof(string) || pt.IsEnum ||
                        pt == typeof(Vector2) || pt == typeof(Vector3) || pt == typeof(Vector4))
                    {
                        if (val is Vector2 v2) data.Properties[prop.Name] = new float[] { v2.X, v2.Y };
                        else if (val is Vector3 v3) data.Properties[prop.Name] = new float[] { v3.X, v3.Y, v3.Z };
                        else if (val is Vector4 v4) data.Properties[prop.Name] = new float[] { v4.X, v4.Y, v4.Z, v4.W };
                        else if (val.GetType().IsEnum) data.Properties[prop.Name] = val.ToString();
                        else data.Properties[prop.Name] = val;
                    }
                    // Special case: List<string> for TexturePaths
                    else if (pt == typeof(List<string>))
                    {
                        data.Properties[prop.Name] = val;
                    }
                }
                catch { }
            }

            return data;
        }

        private static ParticleEmitter? DeserializeEmitterRecursive(EmitterData data)
        {
            Type? type = ResolveType(data.Type);
            if (type == null) return null;

            try
            {
                var emitter = (ParticleEmitter?)Activator.CreateInstance(type);
                if (emitter == null) return null;

                ApplyEmitterData(emitter, data);
                return emitter;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[PFXSerializer] Error instantiating {data.Type}: {ex.Message}");
                return null;
            }
        }

        public static void ApplyEmitterData(ParticleEmitter emitter, EmitterData data)
        {
            emitter.Name = data.Name;

            // Set properties
            Type type = emitter.GetType();
            foreach (var prop in type.GetProperties())
            {
                if (data.Properties.TryGetValue(prop.Name, out var rawVal))
                {
                    try
                    {
                        object? converted = ConvertJsonElement(rawVal, prop.PropertyType);
                        if (converted != null) prop.SetValue(emitter, converted);
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[PFXSerializer] Property Error {prop.Name} on {data.Type}: {ex.Message}");
                    }
                }
            }

            // Sync textures if needed (handled by ParticleEmitter internally usually, but good to trigger)
            if (emitter is Standard2DEmitter s2d) s2d.OnInit();

            // Clear existing children that were loaded from PFX previously? 
            // Or just add new ones? 
            // For a soft-reference recharge, we should probably clear children that are NOT meant to be persistent.
            // But for now, let's just handle properties.
            
            // Recursively add children
            foreach (var childData in data.Children)
            {
                var child = DeserializeEmitterRecursive(childData);
                if (child != null)
                {
                    emitter.AddChild(child, false);
                }
            }
        }

        private static object? ConvertJsonElement(object raw, Type targetType)
        {
            if (raw is JsonElement je)
            {
                bool isNullable = targetType.IsGenericType && targetType.GetGenericTypeDefinition() == typeof(Nullable<>);
                Type innerType = isNullable ? Nullable.GetUnderlyingType(targetType)! : targetType;

                if (innerType == typeof(Vector2))
                {
                    var arr = je.EnumerateArray().Select(x => x.GetSingle()).ToArray();
                    return new Vector2(arr[0], arr[1]);
                }
                if (innerType == typeof(Vector3))
                {
                    var arr = je.EnumerateArray().Select(x => x.GetSingle()).ToArray();
                    return new Vector3(arr[0], arr[1], arr[2]);
                }
                if (innerType == typeof(Vector4))
                {
                    var arr = je.EnumerateArray().Select(x => x.GetSingle()).ToArray();
                    return new Vector4(arr[0], arr[1], arr[2], arr[3]);
                }
                if (innerType == typeof(List<string>))
                {
                    return je.Deserialize<List<string>>();
                }
                if (innerType.IsEnum)
                {
                    if (je.ValueKind == JsonValueKind.String)
                        return Enum.Parse(innerType, je.GetString()!);
                    if (je.ValueKind == JsonValueKind.Number)
                        return Enum.ToObject(innerType, je.GetInt32());
                }

                if (je.ValueKind == JsonValueKind.Number) return Convert.ChangeType(je.GetDouble(), innerType);
                if (je.ValueKind == JsonValueKind.True) return true;
                if (je.ValueKind == JsonValueKind.False) return false;
                if (je.ValueKind == JsonValueKind.String) return je.GetString();
                return null;
            }
            return raw;
        }

        private static Type? ResolveType(string fullName)
        {
            Type? type = Type.GetType(fullName);
            if (type != null) return type;

            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                type = asm.GetType(fullName);
                if (type != null) return type;
            }

            // Simple name fallback
            string simpleName = fullName;
            if (simpleName.Contains('.')) simpleName = simpleName.Substring(simpleName.LastIndexOf('.') + 1);
            
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                type = asm.GetTypes().FirstOrDefault(t => t.Name == simpleName);
                if (type != null) return type;
            }

            return null;
        }
    }
}

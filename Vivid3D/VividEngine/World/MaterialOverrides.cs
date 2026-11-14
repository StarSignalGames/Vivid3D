using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using OpenTK.Mathematics;
using Vivid3D.Core;
using Vivid3D.Draw;

namespace Vivid3D.World
{
    /// <summary>
    /// Persists material edits made in the Properties editor's "[Material]" sections.
    /// The values are stored as JSON on the owning <see cref="RlGameNode"/> (so they are saved with the
    /// scene) and re-applied after scene load / init. This is what makes edits survive for materials
    /// that are not saved themselves, such as a world's runtime corona sphere or a custom material's
    /// graph variables.
    ///
    /// JSON shape: <c>{ "Corona|FresnalMat": { "CoronaStrength": "0.6" } }</c>, keyed by
    /// "<c>node path|material name</c>" (see <see cref="EnumerateMaterials"/>).
    /// </summary>
    public static class MaterialOverrides
    {
        private const int MaxDepth = 16;
        private const int MaxMaterials = 64;

        /// <summary>
        /// Every distinct material on <paramref name="root"/> and its descendants, with the display path
        /// the Properties editor shows. Shared by the editor (listing, recording) and <see cref="Apply"/>.
        /// </summary>
        public static IEnumerable<(string Path, Material Material)> EnumerateMaterials(GraphNode root)
        {
            var seen = new HashSet<Material>();
            var results = new List<(string, Material)>();
            Visit(root, root.Name, 0, seen, results);
            return results;
        }

        private static void Visit(GraphNode node, string path, int depth, HashSet<Material> seen, List<(string, Material)> results)
        {
            if (results.Count >= MaxMaterials || depth > MaxDepth)
                return;
            foreach (var comp in node.Components)
            {
                Material? mat = comp switch
                {
                    StaticMeshComponent sm => sm.Material,
                    SkeletalMeshComponent sk => sk.Material,
                    _ => null
                };
                if (mat == null || !seen.Add(mat))
                    continue;
                if (results.Count >= MaxMaterials)
                    return;
                results.Add((path, mat));
            }
            foreach (var child in node.GraphChildren)
            {
                if (child is GraphNode g)
                    Visit(g, depth == 0 ? g.Name : $"{path}/{g.Name}", depth + 1, seen, results);
            }
        }

        public static string MaterialLabel(Material mat) =>
            string.IsNullOrWhiteSpace(mat.Name) ? mat.GetType().Name : mat.Name;

        private static string Key(string path, Material mat) => $"{path}|{MaterialLabel(mat)}";

        // -------------------------------------------------------------------------------------
        // Record
        // -------------------------------------------------------------------------------------

        /// <summary>Store the current value of <paramref name="prop"/> on <paramref name="mat"/> as an override.</summary>
        public static void Record(GraphNode ownerRoot, string path, Material mat, PropertyInfo prop)
        {
            if (ownerRoot is not RlGameNode owner)
                return;
            string? text = Format(prop.GetValue(mat), prop.PropertyType);
            if (text == null)
                return;

            var all = Load(owner.MaterialOverridesJson);
            string key = Key(path, mat);
            if (!all.TryGetValue(key, out var forMat))
                all[key] = forMat = new Dictionary<string, string>();
            forMat[prop.Name] = text;
            owner.MaterialOverridesJson = JsonSerializer.Serialize(all);
            if (owner.Graph != null)
                owner.Graph.IsDirty = true;
        }

        /// <summary>Drop every saved override on <paramref name="owner"/> (the materials keep their current values until reload).</summary>
        public static void Clear(RlGameNode owner) => owner.MaterialOverridesJson = "";

        // -------------------------------------------------------------------------------------
        // Apply
        // -------------------------------------------------------------------------------------

        /// <summary>Re-apply saved overrides to the materials currently under <paramref name="owner"/>.</summary>
        public static void Apply(RlGameNode owner)
        {
            if (string.IsNullOrWhiteSpace(owner.MaterialOverridesJson))
                return;
            var all = Load(owner.MaterialOverridesJson);
            if (all.Count == 0)
                return;

            foreach (var (path, mat) in EnumerateMaterials(owner))
            {
                if (!all.TryGetValue(Key(path, mat), out var values))
                    continue;
                foreach (var (name, text) in values)
                {
                    var prop = mat.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
                    if (prop == null || !prop.CanWrite)
                        continue;
                    try
                    {
                        if (Parse(text, prop.PropertyType, out object? value))
                            prop.SetValue(mat, value);
                    }
                    catch (System.Exception ex)
                    {
                        EngineDiagnostics.PrintError($"[MaterialOverrides] {owner.Name}/{name}: {ex.Message}");
                    }
                }
            }
        }

        // -------------------------------------------------------------------------------------
        // Helpers
        // -------------------------------------------------------------------------------------

        private static Dictionary<string, Dictionary<string, string>> Load(string? json)
        {
            if (!string.IsNullOrWhiteSpace(json))
            {
                try
                {
                    var parsed = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(json);
                    if (parsed != null)
                        return parsed;
                }
                catch { /* corrupt JSON: start over */ }
            }
            return new Dictionary<string, Dictionary<string, string>>();
        }

        private static string? Format(object? v, System.Type type)
        {
            var inv = CultureInfo.InvariantCulture;
            return v switch
            {
                null when type == typeof(Tex2D) => "",
                Tex2D tex => tex.Path ?? "",
                float f => f.ToString("R", inv),
                int i => i.ToString(inv),
                bool b => b ? "true" : "false",
                string s => s,
                Vector2 v2 => string.Format(inv, "{0:R},{1:R}", v2.X, v2.Y),
                Vector3 v3 => string.Format(inv, "{0:R},{1:R},{2:R}", v3.X, v3.Y, v3.Z),
                Vector4 v4 => string.Format(inv, "{0:R},{1:R},{2:R},{3:R}", v4.X, v4.Y, v4.Z, v4.W),
                System.Enum e => e.ToString(),
                _ => null
            };
        }

        private static bool Parse(string text, System.Type type, out object? value)
        {
            var inv = CultureInfo.InvariantCulture;
            value = null;
            if (type == typeof(float)) { value = float.Parse(text, inv); return true; }
            if (type == typeof(int)) { value = int.Parse(text, inv); return true; }
            if (type == typeof(bool)) { value = text == "true"; return true; }
            if (type == typeof(string)) { value = text; return true; }
            if (type == typeof(Vector2)) { var p = Split(text, 2); value = new Vector2(p[0], p[1]); return true; }
            if (type == typeof(Vector3)) { var p = Split(text, 3); value = new Vector3(p[0], p[1], p[2]); return true; }
            if (type == typeof(Vector4)) { var p = Split(text, 4); value = new Vector4(p[0], p[1], p[2], p[3]); return true; }
            if (type.IsEnum) { value = System.Enum.Parse(type, text, ignoreCase: true); return true; }
            if (type == typeof(Tex2D))
            {
                value = string.IsNullOrEmpty(text) ? null : ResourceManager.LoadTexture(text);
                return true;
            }
            return false;
        }

        private static float[] Split(string s, int n)
        {
            var parts = s.Split(',');
            var r = new float[n];
            for (int i = 0; i < n && i < parts.Length; i++)
                float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out r[i]);
            return r;
        }
    }
}

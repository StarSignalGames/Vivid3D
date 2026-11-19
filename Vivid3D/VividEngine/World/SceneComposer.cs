using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using Vivid3D.Core;

namespace Vivid3D.World
{
    /// <summary>
    /// Builds ONE scene out of a base scene plus any number of "layer" scenes (sub scenes) laid on top of it, by working on
    /// the scenes' JSON before anything is loaded. The result is an ordinary scene file, so everything that loads a scene
    /// (OpenScene events, <see cref="SceneSwap"/>, the editor) loads a composed scene exactly like an authored one.
    ///
    /// A layer is a normal .scene file, authored in the editor, and it does four things to the base:
    ///   1. ADDS its root nodes to the base's.
    ///   2. REPLACES a base node (anywhere in the base's hierarchy) when it has a root with the SAME NAME: the base node,
    ///      with its children, is swapped for the layer's. (Name a layer's camera node like the base's, and the layer's
    ///      camera, with its own script properties, takes over.)
    ///   3. REMOVES the base nodes named in <see cref="Layer.Remove"/> (a scene file cannot say "this is gone").
    ///   4. SETS scene options: each of <see cref="OptionKeys"/> that the layer gives a value (non-null) overrides the
    ///      base's (start event, conversation UI, HUD, active camera, name...).
    ///
    /// Layers are applied in the order given, so a later layer can replace or remove what an earlier one added. Callers
    /// pass them lowest priority first.
    /// </summary>
    public static class SceneComposer
    {
        public sealed class Layer
        {
            /// <summary>Project-relative path of the layer's .scene file.</summary>
            public string ScenePath = "";
            /// <summary>Names of base (or earlier layer) nodes to remove, with everything under them.</summary>
            public List<string> Remove = new();
        }

        /// <summary>The top-level scene settings a layer may override.</summary>
        public static readonly string[] OptionKeys =
        {
            "SceneName", "SceneImage", "SceneScenario", "ActiveGameCameraNodeName", "SceneHud", "ConversationUI",
            "StartEvent", "GuiTheme", "GuiFontPath"
        };

        /// <summary>
        /// Compose <paramref name="basePath"/> with <paramref name="layers"/> and write the result to
        /// <paramref name="outPath"/> (project-relative, e.g. "temp/landing/composed.scene"). Returns the normalized
        /// project-relative path to open, or null when something could not be read (the caller then opens the base).
        /// </summary>
        public static string? ComposeToFile(string basePath, IReadOnlyList<Layer> layers, string outPath)
        {
            string? json = Compose(basePath, layers);
            if (json == null)
                return null;
            try
            {
                string full = ResourceManager.ResolveWritablePath(outPath);
                string? dir = Path.GetDirectoryName(full);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                File.WriteAllText(full, json, new UTF8Encoding(false));
                return ResourceManager.NormalizePath(outPath);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SceneComposer] Could not write '{outPath}': {ex.Message}");
                return null;
            }
        }

        /// <summary>The composed scene as JSON text, or null when the base (or a layer) cannot be read.</summary>
        public static string? Compose(string basePath, IReadOnlyList<Layer> layers)
        {
            JsonNode? baseScene = Read(basePath);
            if (baseScene is not JsonObject baseObj || baseObj["Roots"] is not JsonArray baseRoots)
            {
                Console.WriteLine($"[SceneComposer] Base scene '{basePath}' unreadable or has no Roots.");
                return null;
            }

            foreach (Layer layer in layers)
            {
                JsonNode? sub = Read(layer.ScenePath);
                if (sub is not JsonObject subObj)
                {
                    Console.WriteLine($"[SceneComposer] Layer '{layer.ScenePath}' unreadable; skipped.");
                    continue;
                }

                int removed = 0;
                foreach (string name in layer.Remove)
                    removed += RemoveNamed(baseRoots, name);

                int added = 0, replaced = 0;
                if (subObj["Roots"] is JsonArray subRoots)
                {
                    // Copy first: adding to the base while walking the layer's own array is not a problem, but the
                    // clone detaches each node from the layer so it can be placed in the base.
                    var incoming = new List<JsonNode>();
                    foreach (JsonNode? node in subRoots)
                        if (node != null)
                            incoming.Add(node.DeepClone());
                    foreach (JsonNode node in incoming)
                    {
                        string? name = NameOf(node);
                        if (name != null && ReplaceFirst(baseRoots, name, node))
                            replaced++;
                        else
                        {
                            baseRoots.Add(node);
                            added++;
                        }
                    }
                }

                int options = 0;
                foreach (string key in OptionKeys)
                {
                    JsonNode? value = subObj[key];
                    if (value == null)
                        continue;
                    if (value is JsonValue v && v.TryGetValue(out string? text) && string.IsNullOrWhiteSpace(text))
                        continue;
                    baseObj[key] = value.DeepClone();
                    options++;
                }

                Console.WriteLine($"[SceneComposer] + '{layer.ScenePath}': {added} added, {replaced} replaced, {removed} removed, {options} option(s).");
            }

            return baseObj.ToJsonString();
        }

        private static JsonNode? Read(string path)
        {
            try
            {
                byte[]? bytes = ResourceManager.LoadVFileData(path);
                if (bytes == null || bytes.Length == 0)
                    return null;
                return JsonNode.Parse(Encoding.UTF8.GetString(bytes).TrimStart('﻿'));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SceneComposer] Cannot read '{path}': {ex.Message}");
                return null;
            }
        }

        private static string? NameOf(JsonNode? node) =>
            node is JsonObject o && o["Name"] is JsonValue v && v.TryGetValue(out string? s) ? s : null;

        /// <summary>Replace the first node called <paramref name="name"/> (depth first) with <paramref name="with"/>.</summary>
        private static bool ReplaceFirst(JsonArray nodes, string name, JsonNode with)
        {
            for (int i = 0; i < nodes.Count; i++)
            {
                JsonNode? node = nodes[i];
                if (string.Equals(NameOf(node), name, StringComparison.OrdinalIgnoreCase))
                {
                    nodes[i] = with;
                    return true;
                }
                if (node is JsonObject o && o["Children"] is JsonArray children && ReplaceFirst(children, name, with))
                    return true;
            }
            return false;
        }

        /// <summary>Remove every node called <paramref name="name"/>, anywhere. Returns how many.</summary>
        private static int RemoveNamed(JsonArray nodes, string name)
        {
            int removed = 0;
            for (int i = nodes.Count - 1; i >= 0; i--)
            {
                JsonNode? node = nodes[i];
                if (string.Equals(NameOf(node), name, StringComparison.OrdinalIgnoreCase))
                {
                    nodes.RemoveAt(i);
                    removed++;
                }
                else if (node is JsonObject o && o["Children"] is JsonArray children)
                {
                    removed += RemoveNamed(children, name);
                }
            }
            return removed;
        }
    }
}

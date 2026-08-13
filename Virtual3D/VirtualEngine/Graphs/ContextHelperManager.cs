using System;
using System.Collections.Generic;
using System.Linq;
using Virtual3D.UI;
using OpenTK.Mathematics;

namespace Virtual3D.Graphs
{
    public class HelperSuggestion
    {
        public string Title { get; set; } = "";
        public Action<EditorGraph, Action<EditorNode>?> Action { get; set; }
    }

    public static class ContextHelperManager
    {
        public static List<HelperSuggestion> GetConnectionHelpers(EditorPin start, EditorPin end, Vector2 dropPos)
        {
            var results = new List<HelperSuggestion>();

            // Ensure start is output and end is input for logic
            EditorPin output = start.IsOutput ? start : end;
            EditorPin input  = start.IsInput  ? start : end;

            // Pattern: Vec4 -> Vec3
            if (output.Type == PinType.Vec4 && input.Type == PinType.Vec3)
            {
                results.Add(new HelperSuggestion
                {
                    Title = "Connect as Vec3 (Split & Make)",
                    Action = (g, cb) => HelperActions.InsertVec4ToVec3Conversion(g, output, input, cb)
                });
            }

            // Pattern: Auto-Complete Vector (e.g. Split -> MakeVec3)
            // If they just made a connection, and both nodes have more compatible components
            if (output.Type == PinType.Float && input.Type == PinType.Float)
            {
                // Heuristic: If we are connecting to a Vec-composer like "Make Vec3" 
                // and the source is a Vec-decomposer like "Split"
                if (output.Owner.Outputs.Count > 1 && input.Owner.Inputs.Count > 1)
                {
                    results.Add(new HelperSuggestion
                    {
                        Title = $"Fill remaining components of {input.Owner.Name}?",
                        Action = (g, cb) => HelperActions.AutoCompleteVector(g, output, input)
                    });
                }
            }

            return results;
        }

        public static List<HelperSuggestion> GetDropHelpers(string filePath, Vector2 dropPos)
        {
            var results = new List<HelperSuggestion>();

            string lowered = filePath.ToLower();
            if (lowered.EndsWith(".png") || lowered.EndsWith(".jpg") || lowered.EndsWith(".tga"))
            {
                // Pattern: Smart Material Import
                if (lowered.Contains("_albedo") || lowered.Contains("_basecolor") || lowered.Contains("_color"))
                {
                    results.Add(new HelperSuggestion
                    {
                        Title = "Import Full Material (Auto-find siblings)?",
                        Action = (g, cb) => HelperActions.ImportFullMaterial(g, filePath, dropPos, cb)
                    });
                }
            }

            return results;
        }
    }
}

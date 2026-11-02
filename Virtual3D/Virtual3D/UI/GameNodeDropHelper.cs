using System;
using System.IO;
using Virtual3D.Core;
using Virtual3D.Scripting;
using Virtual3D.UI;
using Virtual3D.World;
using VirtualEngine.Resonance;

namespace VirtualEditor.UI
{
    /// <summary>
    /// Shared drag-drop validation for GameNode / GraphNode / component / interaction / NodeLogic scripts in the 3D editor.
    /// Also supports Resonance <c>.rl</c> scripts that inherit Node.GameNode / FPSController / GameComponent / NodeInteraction.
    /// </summary>
    public static class GameNodeDropHelper
    {
        public readonly struct DropResult
        {
            public bool Success { get; init; }
            public string Error { get; init; }
            public GraphNode? Node { get; init; }
            public NodeComponent? Component { get; init; }
            public NodeInteraction? Interaction { get; init; }
            public NodeLogic? Logic { get; init; }

            public static DropResult Ok(GraphNode node) => new() { Success = true, Node = node };
            public static DropResult OkComponent(NodeComponent component) => new() { Success = true, Component = component };
            public static DropResult OkInteraction(NodeInteraction interaction) => new() { Success = true, Interaction = interaction };
            public static DropResult OkLogic(NodeLogic logic) => new() { Success = true, Logic = logic };
            public static DropResult Fail(string error) => new() { Success = false, Error = error };
        }

        public static void ShowError(GameUI? ui, string message)
        {
            Console.WriteLine($"[GameNodeDrop] {message}");
            if (ui != null)
                IMessageBox.Show(ui, "Script Drop Failed", message);
        }

        static bool IsResonanceScript(string filePath) =>
            string.Equals(Path.GetExtension(filePath), ".rl", StringComparison.OrdinalIgnoreCase);

        static string ToProjectRelative(string filePath)
        {
            var full = Path.GetFullPath(filePath);
            var project = ProjectInfo.CurrentProjectPath;
            if (!string.IsNullOrEmpty(project))
            {
                var root = Path.GetFullPath(project);
                if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                {
                    var rel = full.Substring(root.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    return rel.Replace('\\', '/');
                }
            }
            return full.Replace('\\', '/');
        }

        public static DropResult TryCreateFromResonanceScript(string filePath, string expectedKind)
        {
            if (!ResonanceSession.Current.TryResolveClass(filePath, preferredClass: null,
                    out var className, out var baseKind, out var error))
                return DropResult.Fail(error);

            if (!string.Equals(baseKind, expectedKind, StringComparison.Ordinal))
            {
                return DropResult.Fail(
                    $"'{Path.GetFileName(filePath)}' is < {baseKind}, not < {expectedKind}.\n" +
                    $"Resolved class: {className}");
            }

            var rel = ToProjectRelative(filePath);
            switch (baseKind)
            {
                case "GameNode":
                {
                    // One GameNode script identity per scene node (the node IS the GameNode).
                    var node = new RlGameNode
                    {
                        Name = className,
                        ScriptPath = rel,
                        ClassName = className
                    };
                    try
                    {
                        // Bind early so ScriptProperties schema is ready for the inspector.
                        node.EnsureBound();
                        node.OnInit();
                        node.OnPlacedInEditor();
                    }
                    catch (Exception ex)
                    {
                        return DropResult.Fail($"OnInit() threw for '{className}':\n{ex.Message}");
                    }
                    return DropResult.Ok(node);
                }
                case "FPSController":
                {
                    var node = new RlFpsController
                    {
                        Name = className,
                        ScriptPath = rel,
                        ClassName = className
                    };
                    try
                    {
                        node.EnsureBound();
                        node.OnInit();
                        node.OnPlacedInEditor();
                    }
                    catch (Exception ex)
                    {
                        return DropResult.Fail($"OnInit() threw for '{className}':\n{ex.Message}");
                    }
                    return DropResult.Ok(node);
                }
                case "GameComponent":
                {
                    var comp = new RlGameComponent
                    {
                        Name = className,
                        ScriptPath = rel,
                        ClassName = className
                    };
                    return DropResult.OkComponent(comp);
                }
                case "NodeInteraction":
                {
                    var ix = new RlNodeInteraction
                    {
                        Name = className,
                        ScriptPath = rel,
                        ClassName = className
                    };
                    return DropResult.OkInteraction(ix);
                }
                default:
                    return DropResult.Fail($"Unsupported Resonance base '{baseKind}'.");
            }
        }

        public static DropResult TryCreateGraphNodeFromScript(string filePath)
        {
            if (IsResonanceScript(filePath))
            {
                // Prefer FPSController when the script inherits it; otherwise GameNode.
                if (ResonanceSession.Current.TryResolveClass(filePath, preferredClass: null,
                        out _, out var kind, out _)
                    && string.Equals(kind, "FPSController", StringComparison.Ordinal))
                    return TryCreateFromResonanceScript(filePath, "FPSController");
                return TryCreateFromResonanceScript(filePath, "GameNode");
            }

            if (!TryResolveScriptType(filePath, out Type? type, out string scriptName, out string error))
                return DropResult.Fail(error);

            if (!typeof(GraphNode).IsAssignableFrom(type!))
            {
                return DropResult.Fail(
                    $"'{scriptName}' cannot be added as a scene node.\n\n" +
                    $"Type: {type!.FullName}\n\n" +
                    "Drop a class that inherits GraphNode or GameNode into the scene view or scene tree.\n" +
                    "To attach NodeLogic, NodeInteraction, or NodeComponent, drop it onto an existing node in the scene tree.");
            }

            return InstantiateGraphNode(type!, scriptName);
        }

        public static DropResult TryCreateLogicFromScript(string filePath)
        {
            if (!TryResolveScriptType(filePath, out Type? type, out string scriptName, out string error))
                return DropResult.Fail(error);

            if (!typeof(NodeLogic).IsAssignableFrom(type!))
            {
                return DropResult.Fail(
                    $"'{scriptName}' is not a NodeLogic.\n\n" +
                    $"Type: {type!.FullName}\n\n" +
                    "Drop NodeLogic scripts onto any GraphNode in the scene tree (including imported meshes).");
            }

            NodeLogic? logic;
            try
            {
                logic = (NodeLogic?)Activator.CreateInstance(type!);
            }
            catch (Exception ex)
            {
                return DropResult.Fail($"Failed to create NodeLogic '{scriptName}':\n{ex.Message}");
            }

            if (logic == null)
                return DropResult.Fail($"Activator.CreateInstance returned null for '{scriptName}'.");

            logic.Name = scriptName;
            return DropResult.OkLogic(logic);
        }

        public static DropResult TryCreateInteractionFromScript(string filePath)
        {
            if (IsResonanceScript(filePath))
                return TryCreateFromResonanceScript(filePath, "NodeInteraction");

            if (!TryResolveScriptType(filePath, out Type? type, out string scriptName, out string error))
                return DropResult.Fail(error);

            if (!typeof(NodeInteraction).IsAssignableFrom(type!))
            {
                return DropResult.Fail(
                    $"'{scriptName}' is not a node interaction.\n\n" +
                    $"Type: {type!.FullName}\n\n" +
                    "Drop NodeInteraction scripts onto any GraphNode in the scene tree (including imported meshes).");
            }

            NodeInteraction? interaction;
            try
            {
                interaction = (NodeInteraction?)Activator.CreateInstance(type!);
            }
            catch (Exception ex)
            {
                return DropResult.Fail($"Failed to create interaction '{scriptName}':\n{ex.Message}");
            }

            if (interaction == null)
                return DropResult.Fail($"Activator.CreateInstance returned null for '{scriptName}'.");

            interaction.Name = scriptName;
            return DropResult.OkInteraction(interaction);
        }

        public static DropResult TryCreateComponentFromScript(string filePath)
        {
            if (IsResonanceScript(filePath))
                return TryCreateFromResonanceScript(filePath, "GameComponent");

            if (!TryResolveScriptType(filePath, out Type? type, out string scriptName, out string error))
                return DropResult.Fail(error);

            if (!typeof(NodeComponent).IsAssignableFrom(type!))
            {
                return DropResult.Fail(
                    $"'{scriptName}' is not a component.\n\n" +
                    $"Type: {type!.FullName}\n\n" +
                    "Drop component scripts onto an existing node in the scene tree.");
            }

            NodeComponent? component;
            try
            {
                component = (NodeComponent?)Activator.CreateInstance(type!);
            }
            catch (Exception ex)
            {
                return DropResult.Fail($"Failed to create component '{scriptName}':\n{ex.Message}");
            }

            if (component == null)
                return DropResult.Fail($"Activator.CreateInstance returned null for '{scriptName}'.");

            component.Name = scriptName;
            return DropResult.OkComponent(component);
        }

        private static bool TryResolveScriptType(
            string filePath,
            out Type? type,
            out string scriptName,
            out string error)
        {
            type = null;
            scriptName = "";
            error = "";

            if (string.IsNullOrWhiteSpace(filePath))
            {
                error = "Drag data did not include a file path.";
                return false;
            }

            string physical = ResourceManager.GetPath(ResourceManager.NormalizePath(filePath));
            if (!File.Exists(physical) && !File.Exists(filePath))
            {
                error = $"Script file not found:\n{filePath}";
                return false;
            }

            scriptName = Path.GetFileNameWithoutExtension(filePath);
            // Always recompile so drop uses the latest script on disk (GetScriptType alone
            // would keep a stale assembly after the user edits FanInteraction etc.).
            ScriptManager.Instance.CompileScripts();
            if (!string.IsNullOrWhiteSpace(ScriptManager.Instance.LastCompilationError))
            {
                error =
                    "Script compilation failed. Fix these errors first:\n\n" +
                    ScriptManager.Instance.LastCompilationError;
                return false;
            }

            type = ScriptManager.Instance.GetScriptType(scriptName);
            if (type != null)
                return true;

            error =
                $"Could not find class '{scriptName}' in compiled project scripts.\n\n" +
                "Ensure the class name matches the file name and the file is under your project folder.";
            return false;
        }

        private static DropResult InstantiateGraphNode(Type type, string scriptName)
        {
            GraphNode? nodeInstance;
            try
            {
                nodeInstance = (GraphNode?)Activator.CreateInstance(type);
            }
            catch (Exception ex)
            {
                return DropResult.Fail($"Failed to create instance of '{scriptName}':\n{ex.Message}");
            }

            if (nodeInstance == null)
                return DropResult.Fail($"Activator.CreateInstance returned null for '{scriptName}'.");

            nodeInstance.Name = scriptName;

            if (nodeInstance is GameNode gameNode)
            {
            try
            {
                gameNode.OnInit();
                gameNode.OnPlacedInEditor();
            }
                catch (Exception ex)
                {
                    return DropResult.Fail($"OnInit() threw an exception for '{scriptName}':\n{ex.Message}");
                }
            }

            return DropResult.Ok(nodeInstance);
        }
    }
}

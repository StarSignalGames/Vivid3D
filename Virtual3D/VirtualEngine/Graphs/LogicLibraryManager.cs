using System.Linq;
using Virtual3D.Core;
using Virtual3D.UI;

namespace Virtual3D.Graphs
{
    public static class LogicLibraryManager
    {
        private static bool _isLoaded = false;
        private static Dictionary<string, EditorGraph> _libraryCache = new Dictionary<string, EditorGraph>();

        public static EditorGraph? GetLibrary(string libName)
        {
            if (_libraryCache.TryGetValue(libName, out var graph)) return graph;
            return null;
        }
        
        public static void Initialize()
        {
            global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[LogicLibraryManager] Initializing Logic Function Libraries...");
            
            // 1. Clear existing dynamic nodes and cache
            NodeRegistry.ClearDynamicNodes();
            _libraryCache.Clear();
            
            // 2. Resolve Library Path
            // Based on earlier findings: C:\GameProjects\YProject\assets\libs\
            string projectPath = ProjectInfo.CurrentProjectPath;
            if (string.IsNullOrEmpty(projectPath))
            {
                Console.WriteLine("[LogicLibraryManager] Warning: No project path set. Skipping library scan.");
                return;
            }
            
            string libsDir = Path.Combine(projectPath, "assets", "libs");
            if (!Directory.Exists(libsDir))
            {
                // Sample projects under Program Files are read-only — skip create, scan nothing.
                if (VirtualInstall.IsPathUnderProtectedInstall(libsDir)
                    || VirtualInstall.IsPathUnderProtectedInstall(projectPath))
                {
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose(
                        $"[LogicLibraryManager] Skipping library create under protected path: {libsDir}");
                    _isLoaded = true;
                    return;
                }

                try
                {
                    Directory.CreateDirectory(libsDir);
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[LogicLibraryManager] Created library directory: {libsDir}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[LogicLibraryManager] Error creating library directory: {ex.Message}");
                    _isLoaded = true;
                    return;
                }
            }
            
            // 3. Scan for logic graph files (.lgraph preferred; legacy .json if no sibling)
            string[] lgraphFiles = Directory.GetFiles(libsDir, "*" + LogicGraphSerializer.FileExtension);
            var lgraphNames = new HashSet<string>(
                lgraphFiles.Select(f => Path.GetFileNameWithoutExtension(f)),
                StringComparer.OrdinalIgnoreCase);
            string[] libFiles = lgraphFiles
                .Concat(Directory.GetFiles(libsDir, "*" + LogicGraphSerializer.LegacyFileExtension)
                    .Where(f => !lgraphNames.Contains(Path.GetFileNameWithoutExtension(f))))
                .ToArray();
            int totalFunctions = 0;
            
            foreach (var file in libFiles)
            {
                string libName = Path.GetFileNameWithoutExtension(file);
                int foundInFile = 0;
                
                try
                {
                    // Load the graph for discovery
                    EditorGraph graph = LogicGraphSerializer.Load(file);
                    _libraryCache[libName] = graph;
                    
                    foreach (var node in graph.Nodes)
                    {
                        if (node is DefineFunctionNode entry)
                        {
                            var namePin = entry.Inputs.Find(p => p.Name == "Name");
                            string funcName = namePin?.LiteralDefaultValue ?? "UnnamedFunction";
                            
                            // Prevent empty names which break the UI
                            if (string.IsNullOrWhiteSpace(funcName)) funcName = "UnnamedFunction";

                            // Register with the NodeRegistry
                            // DynamicData format: "LibName:FuncName:EntryGuid:Param1:Type,Param2:Type"
                            string dynamicData = $"{libName}:{funcName}:{entry.Id}:{entry.Parameters}";
                            string category = libName; 
                            
                            NodeRegistry.RegisterDynamicNode(category, $"{libName}.{funcName}", $"Call function {funcName} from library {libName}.", dynamicData);
                            
                            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[LogicLibraryManager] Found Function: {libName}.{funcName} (ID: {entry.Id})");
                            foundInFile++;
                            totalFunctions++;
                        }
                        else if (node.Name == "Define Function" || node.GetType().Name.Contains("DefineFunction"))
                        {
                            Console.WriteLine($"[LogicLibraryManager] Warning: Found node named '{node.Name}' but it's not a ResolveType<DefineFunctionNode>. Actual Type: {node.GetType().FullName}");
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[LogicLibraryManager] Error parsing library {file}: {ex.Message}");
                }
                
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[LogicLibraryManager] Library '{libName}': Functions Found: {foundInFile}");
            }
            
            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[LogicLibraryManager] Initialization complete. Total Functions Registered: {totalFunctions}");
            _isLoaded = true;
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Virtual3D.Core;
using Virtual3D.UI;

namespace Virtual3D.Scripting
{
    /// <summary>
    /// Compiles all project <c>*.cs</c> sources via Roslyn into an in-memory assembly.
    /// The Visual Studio / MSBuild project DLL is cosmetic only and is never loaded or referenced.
    /// Hot-reload: every ~2s, timestamps of project scripts are scanned; any change recompiles all.
    /// </summary>
    public class ScriptManager
    {
        private static ScriptManager? _instance;
        public static ScriptManager Instance => _instance ??= new ScriptManager();

        private const double ScanIntervalSeconds = 2.0;

        private string _scriptsDirectory = string.Empty;
        public string ScriptsDirectory => _scriptsDirectory;

        private Assembly? _currentScriptAssembly;
        public Assembly? CurrentAssembly
        {
            get => _currentScriptAssembly;
            set => _currentScriptAssembly = value;
        }

        public string LastCompilationError { get; private set; } = string.Empty;

        /// <summary>Absolute paths of the scripts included in the last compile attempt.</summary>
        public IReadOnlyList<string> LastCompiledFiles { get; private set; } = Array.Empty<string>();

        private readonly object _compileLock = new object();
        private readonly Dictionary<string, DateTime> _fileTimestamps =
            new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private DateTime _lastScanUtc = DateTime.MinValue;
        private bool _initialized;
        private string _lastReportedError = string.Empty;
        private string? _pendingErrorMessage;

        // Material types compiled on demand — kept separate from the game-script assembly so a
        // game class with the same name (e.g. States/test1.cs) cannot shadow assets/materials/test1.cs.
        private readonly Dictionary<string, Type> _materialTypeCache = new(StringComparer.OrdinalIgnoreCase);

        public event Action? OnScriptsReloaded;

        /// <summary>Raised after a compile attempt finishes with one or more errors (all failures listed).</summary>
        public event Action<string>? OnScriptsCompileFailed;

        /// <summary>
        /// Point at the project root and immediately compile every eligible <c>*.cs</c> file.
        /// </summary>
        public void Init(string scriptsDirectory)
        {
            _scriptsDirectory = scriptsDirectory ?? string.Empty;
            if (!string.IsNullOrEmpty(_scriptsDirectory) && !Directory.Exists(_scriptsDirectory))
            {
                Directory.CreateDirectory(_scriptsDirectory);
            }

            _initialized = true;
            _lastScanUtc = DateTime.MinValue;
            _fileTimestamps.Clear();

            Console.WriteLine($"[ScriptManager] Init: compiling all scripts under '{_scriptsDirectory}'");
            CompileScripts();
            CaptureTimestampSnapshot();
            _lastScanUtc = DateTime.UtcNow;
        }

        /// <summary>
        /// Call once per frame from the editor. Every 2 seconds, scans project <c>*.cs</c>
        /// timestamps and hot-reloads (full recompile) when anything changed, was added, or removed.
        /// </summary>
        public void Update()
        {
            if (!_initialized || string.IsNullOrEmpty(_scriptsDirectory))
                return;

            // Init often runs before CurrentUI is assigned — show any deferred failure now.
            if (_pendingErrorMessage != null)
                TryShowCompileErrorBox(_pendingErrorMessage);

            if ((DateTime.UtcNow - _lastScanUtc).TotalSeconds < ScanIntervalSeconds)
                return;

            _lastScanUtc = DateTime.UtcNow;

            if (DetectScriptChanges())
            {
                Console.WriteLine("[ScriptManager] Script change detected — hot-reloading...");
                CompileScripts();
                // Always snapshot so we don't recompile every 2s on the same broken sources.
                // The next edit changes timestamps and triggers another attempt.
                CaptureTimestampSnapshot();
            }
        }

        private Dictionary<string, DateTime> CollectScriptTimestamps()
        {
            var map = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(_scriptsDirectory) || !Directory.Exists(_scriptsDirectory))
                return map;

            foreach (string file in EnumerateProjectScriptFiles(_scriptsDirectory))
            {
                try
                {
                    map[file] = File.GetLastWriteTimeUtc(file);
                }
                catch
                {
                    // Skip locked / inaccessible files for this scan.
                }
            }

            return map;
        }

        private void CaptureTimestampSnapshot()
        {
            _fileTimestamps.Clear();
            foreach (var kvp in CollectScriptTimestamps())
                _fileTimestamps[kvp.Key] = kvp.Value;
        }

        /// <summary>True if any script was added, removed, or its LastWriteTimeUtc changed.</summary>
        private bool DetectScriptChanges()
        {
            var current = CollectScriptTimestamps();

            if (current.Count != _fileTimestamps.Count)
                return true;

            foreach (var kvp in current)
            {
                if (!_fileTimestamps.TryGetValue(kvp.Key, out DateTime prev))
                    return true;
                if (prev != kvp.Value)
                    return true;
            }

            foreach (var key in _fileTimestamps.Keys)
            {
                if (!current.ContainsKey(key))
                    return true;
            }

            return false;
        }

        /// <summary>All project <c>*.cs</c> files eligible for game-script compilation.</summary>
        public static IEnumerable<string> EnumerateProjectScriptFiles(string projectDirectory)
        {
            if (string.IsNullOrEmpty(projectDirectory) || !Directory.Exists(projectDirectory))
                yield break;

            foreach (string file in Directory.GetFiles(projectDirectory, "*.cs", SearchOption.AllDirectories))
            {
                if (ShouldCompileGameScript(file))
                    yield return file;
            }
        }

        private List<MetadataReference> GetStandardReferences()
        {
            var refs = new List<MetadataReference>();
            string projectRoot = string.IsNullOrEmpty(_scriptsDirectory)
                ? string.Empty
                : Path.GetFullPath(_scriptsDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                  + Path.DirectorySeparatorChar;

            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    // Dynamic assemblies (e.g. previously compiled scripts) have no location
                    if (assembly.IsDynamic || string.IsNullOrWhiteSpace(assembly.Location))
                        continue;

                    string location = Path.GetFullPath(assembly.Location);

                    // Never reference the cosmetic VS/MSBuild project output under the project folder.
                    if (!string.IsNullOrEmpty(projectRoot) &&
                        location.StartsWith(projectRoot, StringComparison.OrdinalIgnoreCase))
                        continue;

                    refs.Add(MetadataReference.CreateFromFile(location));
                }
                catch
                {
                    // Some assemblies may throw — skip them silently
                }
            }

            return refs;
        }

        public void CompileScripts()
        {
            lock (_compileLock)
            {
                CompileScriptsInternal();
                if (string.IsNullOrEmpty(LastCompilationError))
                {
                    _lastReportedError = string.Empty;
                    OnScriptsReloaded?.Invoke();
                }
                else
                {
                    ReportCompileFailure(LastCompilationError);
                }
            }
        }

        private void ReportCompileFailure(string errorText)
        {
            OnScriptsCompileFailed?.Invoke(errorText);

            // Skip duplicate popups for the same unresolved error set (unless still waiting on UI).
            if (string.Equals(_lastReportedError, errorText, StringComparison.Ordinal) &&
                _pendingErrorMessage == null)
                return;

            _lastReportedError = errorText;
            TryShowCompileErrorBox(errorText);
        }

        private void TryShowCompileErrorBox(string errorText)
        {
            var ui = GameManager.CurrentUI;
            if (ui == null)
            {
                _pendingErrorMessage = errorText;
                Console.WriteLine("[ScriptManager] Compile failed; deferring message box until UI is ready.");
                return;
            }

            _pendingErrorMessage = null;

            int errorCount = errorText.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Length;
            string header = errorCount == 1
                ? "Script compilation failed with 1 error:\n\n"
                : $"Script compilation failed with {errorCount} errors:\n\n";

            IMessageBox.Show(ui, "Script Compilation Failed", header + errorText);
        }

        private void CompileScriptsInternal()
        {
            if (string.IsNullOrEmpty(_scriptsDirectory) || !Directory.Exists(_scriptsDirectory))
            {
                LastCompilationError = "Scripts directory is not set or does not exist.";
                Console.WriteLine($"[ScriptManager] {LastCompilationError}");
                return;
            }

            string[] files = EnumerateProjectScriptFiles(_scriptsDirectory)
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            LastCompiledFiles = files;

            if (files.Length == 0)
            {
                LastCompilationError = string.Empty;
                Console.WriteLine($"[ScriptManager] No .cs scripts found under '{_scriptsDirectory}'.");
                return;
            }

            Console.WriteLine($"[ScriptManager] Compiling {files.Length} script(s) from '{_scriptsDirectory}':");
            foreach (string file in files)
            {
                string rel;
                try { rel = Path.GetRelativePath(_scriptsDirectory, file); }
                catch { rel = file; }
                Console.WriteLine($"  - {rel}");
            }

            List<SyntaxTree> syntaxTrees = new List<SyntaxTree>(files.Length);
            var readErrors = new List<string>();
            foreach (string file in files)
            {
                try
                {
                    string text = File.ReadAllText(file);
                    syntaxTrees.Add(CSharpSyntaxTree.ParseText(text, path: file));
                }
                catch (Exception ex)
                {
                    string rel;
                    try { rel = Path.GetRelativePath(_scriptsDirectory, file); }
                    catch { rel = file; }
                    readErrors.Add($"{rel}: failed to read file — {ex.Message}");
                    Console.WriteLine($"[ScriptManager] {readErrors[^1]}");
                }
            }

            if (readErrors.Count > 0 && syntaxTrees.Count == 0)
            {
                LastCompilationError = string.Join("\n", readErrors);
                return;
            }

            string assemblyName = $"Virtual3DScripts_{Guid.NewGuid()}";
            var references = GetStandardReferences();

            var compilation = CSharpCompilation.Create(
                assemblyName,
                syntaxTrees: syntaxTrees,
                references: references,
                options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
            );

            using (var ms = new MemoryStream())
            {
                EmitResult result = compilation.Emit(ms);

                if (!result.Success)
                {
                    IEnumerable<Diagnostic> failures = result.Diagnostics
                        .Where(diagnostic =>
                            diagnostic.IsWarningAsError ||
                            diagnostic.Severity == DiagnosticSeverity.Error)
                        .OrderBy(d => d.Location.GetLineSpan().Path ?? "")
                        .ThenBy(d => d.Location.GetLineSpan().StartLinePosition.Line);

                    Console.WriteLine("--- Script Compilation Failed ---");
                    var errorList = new List<string>(readErrors);
                    foreach (Diagnostic diagnostic in failures)
                    {
                        string msg = FormatDiagnostic(diagnostic);
                        Console.WriteLine(msg);
                        errorList.Add(msg);
                    }

                    if (errorList.Count == 0)
                        errorList.Add("Compilation failed with no diagnostic details.");

                    LastCompilationError = string.Join("\n", errorList);
                }
                else if (readErrors.Count > 0)
                {
                    // Emitted OK but some files could not be read — still report those.
                    LastCompilationError = string.Join("\n", readErrors);
                    Console.WriteLine("--- Script Compilation Partial Failure (unread files) ---");
                }
                else
                {
                    LastCompilationError = string.Empty;
                    ms.Seek(0, SeekOrigin.Begin);
                    _currentScriptAssembly = Assembly.Load(ms.ToArray());
                    _materialTypeCache.Clear();

                    var types = _currentScriptAssembly.GetTypes();
                    Console.WriteLine($"[ScriptManager] Compiled OK ({assemblyName}) — {types.Length} type(s): {string.Join(", ", types.Select(t => t.Name))}");
                }
            }
        }

        private string FormatDiagnostic(Diagnostic diagnostic)
        {
            var span = diagnostic.Location.GetLineSpan();
            string path = span.Path ?? "";
            if (!string.IsNullOrEmpty(_scriptsDirectory) && !string.IsNullOrEmpty(path))
            {
                try { path = Path.GetRelativePath(_scriptsDirectory, path); }
                catch { /* keep absolute */ }
            }

            // Roslyn lines are 0-based; show 1-based for editors.
            int line = span.StartLinePosition.Line + 1;
            int col = span.StartLinePosition.Character + 1;

            if (!string.IsNullOrEmpty(path) && diagnostic.Location.IsInSource)
                return $"{path}({line},{col}): error {diagnostic.Id}: {diagnostic.GetMessage()}";

            return $"error {diagnostic.Id}: {diagnostic.GetMessage()}";
        }

        /// <summary>
        /// Game-node / state scripts only. Material shaders and build artifacts live elsewhere.
        /// </summary>
        public static bool ShouldCompileGameScript(string filePath)
        {
            string normalized = filePath.Replace('\\', '/');

            // Exclude absolute-path or relative-path references to build intermediates.
            // Check both "/obj/" (substring in an abs path) and "obj/" prefix (relative path).
            if (normalized.Contains("/obj/", StringComparison.OrdinalIgnoreCase) ||
                normalized.Contains("/bin/", StringComparison.OrdinalIgnoreCase) ||
                normalized.StartsWith("obj/", StringComparison.OrdinalIgnoreCase) ||
                normalized.StartsWith("bin/", StringComparison.OrdinalIgnoreCase))
                return false;

            if (normalized.Contains("/.git/", StringComparison.OrdinalIgnoreCase) ||
                normalized.Contains("/.vs/", StringComparison.OrdinalIgnoreCase))
                return false;

            if (normalized.Contains("/assets/Materials/", StringComparison.OrdinalIgnoreCase) ||
                normalized.Contains("/temp/", StringComparison.OrdinalIgnoreCase) ||
                normalized.Contains("/New folder/", StringComparison.OrdinalIgnoreCase))
                return false;

            // Exclude MSBuild auto-generated files by filename pattern regardless of path.
            // These appear in obj/Debug and obj/Release and contain duplicate assembly-level
            // attributes that cause Roslyn to report CS0579 errors at compile time.
            string fileName = normalized.Contains('/') ? normalized[(normalized.LastIndexOf('/') + 1)..] : normalized;
            if (fileName.EndsWith(".AssemblyInfo.cs", StringComparison.OrdinalIgnoreCase) ||
                fileName.EndsWith(".AssemblyAttributes.cs", StringComparison.OrdinalIgnoreCase) ||
                fileName.EndsWith(".GlobalUsings.g.cs", StringComparison.OrdinalIgnoreCase) ||
                normalized.Contains(".NETCoreApp,", StringComparison.OrdinalIgnoreCase) ||
                normalized.Contains(".NETFramework,", StringComparison.OrdinalIgnoreCase))
                return false;

            return true;
        }

        /// <summary>
        /// Collects game scripts for runtime compilation. States are only included when listed in
        /// <paramref name="listedStatePaths"/>; other scripts (classes/, components/) are auto-discovered.
        /// </summary>
        public static List<string> CollectGameCompileFiles(
            string projectDir,
            string initialStatePath,
            IReadOnlyList<string> listedStatePaths)
        {
            var compileList = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var listedStates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            string normalizedInitial = initialStatePath.Replace('\\', '/').Trim();
            if (!string.IsNullOrEmpty(normalizedInitial))
            {
                compileList.Add(normalizedInitial);
                listedStates.Add(normalizedInitial);
            }

            foreach (string statePath in listedStatePaths)
            {
                string normalized = statePath.Replace('\\', '/').Trim();
                if (string.IsNullOrEmpty(normalized))
                    continue;
                listedStates.Add(normalized);
                compileList.Add(normalized);
            }

            void TryAddScript(string relativePath)
            {
                string normalized = relativePath.Replace('\\', '/').Trim();
                if (string.IsNullOrEmpty(normalized) || !ShouldCompileGameScript(normalized))
                    return;

                bool isStateScript = normalized.StartsWith("States/", StringComparison.OrdinalIgnoreCase)
                    || normalized.Contains("/States/", StringComparison.OrdinalIgnoreCase);

                if (isStateScript && !listedStates.Contains(normalized))
                    return;

                compileList.Add(normalized);
            }

            if (!string.IsNullOrEmpty(projectDir) && Directory.Exists(projectDir))
            {
                foreach (string file in Directory.GetFiles(projectDir, "*.cs", SearchOption.AllDirectories))
                {
                    string lowerPath = file.ToLowerInvariant();
                    if (lowerPath.Contains("/bin/") || lowerPath.Contains("/obj/") || lowerPath.Contains("/.git/") ||
                        lowerPath.Contains("\\bin\\") || lowerPath.Contains("\\obj\\") || lowerPath.Contains("\\.git\\"))
                    {
                        continue;
                    }

                    TryAddScript(Path.GetRelativePath(projectDir, file));
                }
            }

            return compileList.ToList();
        }

        public Type? GetScriptType(string className)
        {
            if (string.IsNullOrWhiteSpace(className))
                return null;

            if (_currentScriptAssembly != null)
            {
                var types = _currentScriptAssembly.GetTypes();
                var type = types.FirstOrDefault(t => t.Name == className || t.FullName == className);
                if (type != null)
                    return type;
            }
            else
            {
                EngineDiagnostics.LogVerbose("[ScriptManager] No current script assembly loaded.");
            }

            // Fallback: game project DLL / previously loaded assemblies (GetState on-the-fly
            // compile must not leave HUD / interaction types unresolvable).
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    if (assembly.IsDynamic)
                        continue;
                    var type = assembly.GetType(className)
                        ?? assembly.GetTypes().FirstOrDefault(t => t.Name == className || t.FullName == className);
                    if (type != null)
                        return type;
                }
                catch
                {
                    // ReflectionTypeLoadException on some assemblies — skip.
                }
            }

            EngineDiagnostics.LogVerbose($"[ScriptManager] GetScriptType: Could not find '{className}'.");
            return null;
        }

        public World.GameScriptObject? InstantiateScript(string className)
        {
            Type? type = GetScriptType(className);
            if (type == null)
            {
                // Already logged in GetScriptType
                return null;
            }

            if (!typeof(World.GameScriptObject).IsAssignableFrom(type))
            {
                Console.WriteLine($"[ScriptManager] Type {className} is not assignable to GameScriptObject.");
                return null;
            }

            var instance = (World.GameScriptObject?)Activator.CreateInstance(type);
            if (instance != null)
            {
                instance.Name = className;
                EngineDiagnostics.LogVerbose($"[ScriptManager] Successfully instantiated {className}");
            }
            return instance;
        }

        public World.GameScriptObject? CloneScriptInstanceDynamic(World.GameScriptObject oldInstance)
        {
            Type? newType = GetScriptType(oldInstance.GetType().Name);
            if (newType == null) return null;

            var newInstance = (World.GameScriptObject?)Activator.CreateInstance(newType);
            if (newInstance == null) return null;

            // Copy base GameObject properties
            newInstance.Name = oldInstance.Name;
            newInstance.Position = oldInstance.Position;
            newInstance.Rotation = oldInstance.Rotation;
            newInstance.Scale = oldInstance.Scale;
            newInstance.Z = oldInstance.Z;
            newInstance.IsExpanded = oldInstance.IsExpanded;

            // Replace children in parent
            newInstance.Parent = oldInstance.Parent;
            if (oldInstance.Parent != null)
            {
                int idx = oldInstance.Parent.Children.IndexOf(oldInstance);
                if (idx != -1)
                {
                    oldInstance.Parent.Children[idx] = newInstance;
                }
            }

            // Move children to new instance
            foreach (var child in oldInstance.Children.ToList())
            {
                oldInstance.RemoveChild(child);
                newInstance.AddChild(child);
            }

            // Attempt to copy custom serializable/public properties
            var oldProps = oldInstance.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance);
            var newProps = newType.GetProperties(BindingFlags.Public | BindingFlags.Instance);

            foreach (var oldProp in oldProps)
            {
                if (!oldProp.CanRead) continue;

                var newProp = newProps.FirstOrDefault(p => p.Name == oldProp.Name && p.PropertyType == oldProp.PropertyType);
                if (newProp != null && newProp.CanWrite)
                {
                    try
                    {
                        newProp.SetValue(newInstance, oldProp.GetValue(oldInstance));
                    }
                    catch { } // Ignore properties that fail to set
                }
            }

            // Important metadata
            newInstance.ScriptFilePath = oldInstance.ScriptFilePath;

            return newInstance;
        }

        /// <summary>
        /// Compiles a material .cs file into an isolated assembly cached by <paramref name="cacheKey"/>.
        /// Does not replace the game-script assembly.
        /// </summary>
        public Type? CompileMaterialSource(string source, string className, string cacheKey)
        {
            if (string.IsNullOrWhiteSpace(cacheKey))
                cacheKey = className;

            lock (_compileLock)
            {
                if (_materialTypeCache.TryGetValue(cacheKey, out var cached))
                    return cached;

                Type? type = CompileIsolatedSource(source, className, $"Material_{className}");
                if (type != null)
                    _materialTypeCache[cacheKey] = type;
                return type;
            }
        }

        /// <summary>
        /// Compiles a single in-memory source string (material editor preview). Does not scan the project tree.
        /// Replaces <see cref="CurrentAssembly"/> so the material editor can instantiate the preview type.
        /// </summary>
        public Type? CompilePreviewSource(string source, string className)
        {
            lock (_compileLock)
            {
                LastCompilationError = string.Empty;

                Type? type = CompileIsolatedSource(source, className, $"MaterialPreview_{className}");
                if (type?.Assembly != null)
                    _currentScriptAssembly = type.Assembly;
                return type;
            }
        }

        private Type? CompileIsolatedSource(string source, string className, string assemblyNamePrefix)
        {
            LastCompilationError = string.Empty;

            try
            {
                var syntaxTree = CSharpSyntaxTree.ParseText(source, path: $"{className}.cs");
                string assemblyName = $"{assemblyNamePrefix}_{Guid.NewGuid()}";

                var compilation = CSharpCompilation.Create(
                    assemblyName,
                    syntaxTrees: new[] { syntaxTree },
                    references: GetStandardReferences(),
                    options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
                );

                using (var ms = new MemoryStream())
                {
                    EmitResult result = compilation.Emit(ms);
                    if (result.Success)
                    {
                        ms.Seek(0, SeekOrigin.Begin);
                        var assembly = Assembly.Load(ms.ToArray());
                        var type = assembly.GetType(className)
                            ?? assembly.GetTypes().FirstOrDefault(t => t.Name == className);

                        if (type != null)
                        {
                            EngineDiagnostics.LogVerbose($"[ScriptManager] Isolated compile: {className} ({assemblyName})");
                            return type;
                        }

                        LastCompilationError = $"Compiled assembly did not contain type '{className}'.";
                    }
                    else
                    {
                        var errors = result.Diagnostics.Where(d =>
                            d.IsWarningAsError || d.Severity == DiagnosticSeverity.Error);
                        var errorList = new List<string>();
                        foreach (var diagnostic in errors)
                        {
                            string msg = $"{diagnostic.Id}: {diagnostic.GetMessage()} at {diagnostic.Location}";
                            Console.WriteLine($"[ScriptManager] Isolated compile error: {msg}");
                            errorList.Add(msg);
                        }
                        LastCompilationError = string.Join("\n", errorList);
                    }
                }
            }
            catch (Exception ex)
            {
                LastCompilationError = ex.Message;
                Console.WriteLine($"[ScriptManager] Isolated compilation exception for {className}: {ex.Message}");
            }

            return null;
        }

        /// <summary>
        /// Compiles a single source string into an isolated assembly without replacing
        /// <see cref="CurrentAssembly"/>. Used by <see cref="Virtual3D.Core.ResourceManager.GetState"/>
        /// so late-loaded states (e.g. intro) do not wipe HUD / interaction scripts.
        /// </summary>
        public Type? AddAndCompileSource(string source, string className)
            => CompileIsolatedSource(source, className, $"State_{className}");
    }
}

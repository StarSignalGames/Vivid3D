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

            EngineDiagnostics.Print($"[ScriptManager] Init: compiling all scripts under '{_scriptsDirectory}'");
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
                EngineDiagnostics.Print("[ScriptManager] Script change detected — hot-reloading...");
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

            // Forwarded facades (e.g. System.IO.Compression) may not be loaded yet — pin them explicitly.
            TryAddAssemblyReference(refs, typeof(System.IO.Compression.DeflateStream).Assembly);

            return refs;
        }

        private static void TryAddAssemblyReference(List<MetadataReference> refs, System.Reflection.Assembly assembly)
        {
            try
            {
                if (assembly.IsDynamic || string.IsNullOrWhiteSpace(assembly.Location))
                    return;
                string location = Path.GetFullPath(assembly.Location);
                for (int i = 0; i < refs.Count; i++)
                {
                    if (refs[i] is PortableExecutableReference pe &&
                        !string.IsNullOrEmpty(pe.FilePath) &&
                        string.Equals(pe.FilePath, location, StringComparison.OrdinalIgnoreCase))
                        return;
                }
                refs.Add(MetadataReference.CreateFromFile(location));
            }
            catch
            {
                // ignore
            }
        }

        public void CompileScripts()
        {
            lock (_compileLock)
            {
                try
                {
                    CompileScriptsInternal();
                }
                catch (Exception ex)
                {
                    LastCompilationError = $"Script compiler crashed:\n{ex}";
                    EngineDiagnostics.PrintError($"[ScriptManager] {LastCompilationError}");
                }

                if (string.IsNullOrEmpty(LastCompilationError))
                {
                    _lastReportedError = string.Empty;
                    _pendingErrorMessage = null;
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

            // Always keep the latest failure queued until it is shown on the active state's UI.
            // Skip only when the same text was already displayed successfully (not merely attempted).
            if (string.Equals(_lastReportedError, errorText, StringComparison.Ordinal) &&
                _pendingErrorMessage == null)
                return;

            _lastReportedError = errorText;
            _pendingErrorMessage = errorText;
            TryShowCompileErrorBox(errorText);
        }

        /// <summary>
        /// Prefer the top state's UI — <see cref="GameManager.CurrentUI"/> can still point at the
        /// previous state while a new state's <c>InitState</c> runs (before sync), which used to
        /// swallow compile-error dialogs on an invisible Hub UI.
        /// </summary>
        private static GameUI? ResolveActiveUi()
        {
            var stateUi = GameManager.StateHost?.GetCurrentState()?.UI;
            if (stateUi != null)
                return stateUi;
            return GameManager.CurrentUI;
        }

        private void TryShowCompileErrorBox(string errorText)
        {
            var ui = ResolveActiveUi();
            if (ui == null)
            {
                _pendingErrorMessage = errorText;
                EngineDiagnostics.PrintWarning("[ScriptManager] Compile failed; deferring message box until UI is ready.");
                return;
            }

            // Avoid stacking identical dialogs if Init + Update both flush.
            if (ui.Overlays.OfType<IMessageBox>().Any(b => b.Title == "Script Compilation Failed"))
            {
                _pendingErrorMessage = null;
                return;
            }

            _pendingErrorMessage = null;

            int errorCount = errorText.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Length;
            string header = errorCount == 1
                ? "Script compilation failed with 1 error:\n\n"
                : $"Script compilation failed with {errorCount} errors:\n\n";

            IMessageBox.Show(ui, "Script Compilation Failed", header + errorText);
        }

        /// <summary>
        /// Call after editor chrome is ready so a compile failure from <see cref="Init"/>
        /// always surfaces as a message window (not only Console).
        /// </summary>
        public void EnsureCompileErrorVisible()
        {
            if (string.IsNullOrEmpty(LastCompilationError))
                return;

            _pendingErrorMessage = LastCompilationError;
            TryShowCompileErrorBox(LastCompilationError);
        }

        private void CompileScriptsInternal()
        {
            if (string.IsNullOrEmpty(_scriptsDirectory) || !Directory.Exists(_scriptsDirectory))
            {
                LastCompilationError = "Scripts directory is not set or does not exist.";
                EngineDiagnostics.PrintError($"[ScriptManager] {LastCompilationError}");
                return;
            }

            string[] files = EnumerateProjectScriptFiles(_scriptsDirectory)
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            LastCompiledFiles = files;

            if (files.Length == 0)
            {
                LastCompilationError = string.Empty;
                EngineDiagnostics.PrintWarning($"[ScriptManager] No .cs scripts found under '{_scriptsDirectory}'.");
                return;
            }

            EngineDiagnostics.Print($"[ScriptManager] Compiling {files.Length} script(s) from '{_scriptsDirectory}':");
            foreach (string file in files)
            {
                string rel;
                try { rel = Path.GetRelativePath(_scriptsDirectory, file); }
                catch { rel = file; }
                EngineDiagnostics.Print($"  - {rel}");
            }

            List<SyntaxTree> syntaxTrees = new List<SyntaxTree>(files.Length)
            {
                // Match SDK ImplicitUsings so scripts can use Console / List / LINQ without usings.
                CreateProjectGlobalUsingsTree()
            };
            var readErrors = new List<string>();
            CSharpParseOptions parseOptions = CreateProjectParseOptions();
            foreach (string file in files)
            {
                try
                {
                    string text = File.ReadAllText(file);
                    syntaxTrees.Add(CSharpSyntaxTree.ParseText(text, parseOptions, path: file));
                }
                catch (Exception ex)
                {
                    string rel;
                    try { rel = Path.GetRelativePath(_scriptsDirectory, file); }
                    catch { rel = file; }
                    readErrors.Add($"{rel}: failed to read file — {ex.Message}");
                    EngineDiagnostics.PrintError($"[ScriptManager] {readErrors[^1]}");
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
                options: CreateProjectCompilationOptions()
            );

            using (var ms = new MemoryStream())
            {
                EmitResult result = compilation.Emit(ms);

                // Always surface Roslyn warnings in the editor console (filterable).
                foreach (Diagnostic warning in result.Diagnostics
                    .Where(d => d.Severity == DiagnosticSeverity.Warning && !d.IsWarningAsError)
                    .OrderBy(d => d.Location.GetLineSpan().Path ?? "")
                    .ThenBy(d => d.Location.GetLineSpan().StartLinePosition.Line))
                {
                    EngineDiagnostics.PrintWarning(FormatDiagnostic(warning));
                }

                if (!result.Success)
                {
                    IEnumerable<Diagnostic> failures = result.Diagnostics
                        .Where(diagnostic =>
                            diagnostic.IsWarningAsError ||
                            diagnostic.Severity == DiagnosticSeverity.Error)
                        .OrderBy(d => d.Location.GetLineSpan().Path ?? "")
                        .ThenBy(d => d.Location.GetLineSpan().StartLinePosition.Line);

                    EngineDiagnostics.PrintError("--- Script Compilation Failed ---");
                    var errorList = new List<string>(readErrors);
                    foreach (Diagnostic diagnostic in failures)
                    {
                        string msg = FormatDiagnostic(diagnostic);
                        EngineDiagnostics.PrintError(msg);
                        errorList.Add(msg);
                    }

                    if (errorList.Count == 0)
                    {
                        errorList.Add("Compilation failed with no diagnostic details.");
                        EngineDiagnostics.PrintError(errorList[^1]);
                    }

                    LastCompilationError = string.Join("\n", errorList);
                }
                else if (readErrors.Count > 0)
                {
                    // Emitted OK but some files could not be read — still report those.
                    LastCompilationError = string.Join("\n", readErrors);
                    EngineDiagnostics.PrintError("--- Script Compilation Partial Failure (unread files) ---");
                    foreach (string err in readErrors)
                        EngineDiagnostics.PrintError(err);
                }
                else
                {
                    LastCompilationError = string.Empty;
                    ms.Seek(0, SeekOrigin.Begin);
                    _currentScriptAssembly = Assembly.Load(ms.ToArray());
                    _materialTypeCache.Clear();

                    var types = _currentScriptAssembly.GetTypes();
                    EngineDiagnostics.Print(
                        $"[ScriptManager] Compiled OK ({assemblyName}) — {types.Length} type(s): {string.Join(", ", types.Select(t => t.Name))}");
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
            string severity = diagnostic.Severity switch
            {
                DiagnosticSeverity.Error => "error",
                DiagnosticSeverity.Warning => "warning",
                DiagnosticSeverity.Info => "info",
                _ => "message"
            };
            if (diagnostic.IsWarningAsError)
                severity = "error";

            if (!string.IsNullOrEmpty(path) && diagnostic.Location.IsInSource)
                return $"{path}({line},{col}): {severity} {diagnostic.Id}: {diagnostic.GetMessage()}";

            return $"{severity} {diagnostic.Id}: {diagnostic.GetMessage()}";
        }

        /// <summary>
        /// Match typical SDK project settings (<c>Nullable</c> enable) so <c>T?</c> in scripts compiles.
        /// </summary>
        private static CSharpCompilationOptions CreateProjectCompilationOptions()
            => new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
                .WithNullableContextOptions(NullableContextOptions.Enable)
                .WithOptimizationLevel(OptimizationLevel.Debug)
                .WithAllowUnsafe(false);

        private static CSharpParseOptions CreateProjectParseOptions()
            => CSharpParseOptions.Default
                .WithLanguageVersion(LanguageVersion.Latest)
                .WithPreprocessorSymbols("DEBUG");

        /// <summary>
        /// Synthetic global usings approximating SDK <c>ImplicitUsings</c> for game scripts.
        /// </summary>
        private static SyntaxTree CreateProjectGlobalUsingsTree()
        {
            const string source =
                """
                global using System;
                global using System.Collections.Generic;
                global using System.IO;
                global using System.Linq;
                global using System.Threading;
                global using System.Threading.Tasks;
                global using System.Text;
                """;
            return CSharpSyntaxTree.ParseText(source, CreateProjectParseOptions(), path: "__Virtual3D_GlobalUsings.cs");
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

            // Editor-only plugins / tools — not for GamePlayer or Test Project runtime packs.
            if (normalized.StartsWith("Editor/", StringComparison.OrdinalIgnoreCase) ||
                normalized.Contains("/Editor/", StringComparison.OrdinalIgnoreCase) ||
                normalized.StartsWith("EditorWindows/", StringComparison.OrdinalIgnoreCase) ||
                normalized.Contains("/EditorWindows/", StringComparison.OrdinalIgnoreCase) ||
                normalized.StartsWith("Code/Editor/", StringComparison.OrdinalIgnoreCase))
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
        /// Collects game scripts for runtime compilation. Includes every <c>States/**/*.cs</c>
        /// (transitions via <see cref="Virtual3D.Core.ResourceManager.GetState"/> need them) plus
        /// all other project scripts. <paramref name="listedStatePaths"/> still seeds the set when
        /// the disk scan is empty (VFS-only packs).
        /// </summary>
        public static List<string> CollectGameCompileFiles(
            string projectDir,
            string initialStatePath,
            IReadOnlyList<string> listedStatePaths)
        {
            var compileList = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            string normalizedInitial = initialStatePath.Replace('\\', '/').Trim();
            if (!string.IsNullOrEmpty(normalizedInitial))
                compileList.Add(normalizedInitial);

            foreach (string statePath in listedStatePaths)
            {
                string normalized = statePath.Replace('\\', '/').Trim();
                if (!string.IsNullOrEmpty(normalized))
                    compileList.Add(normalized);
            }

            void TryAddScript(string relativePath)
            {
                string normalized = relativePath.Replace('\\', '/').Trim();
                if (string.IsNullOrEmpty(normalized) || !ShouldCompileGameScript(normalized))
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
                var syntaxTree = CSharpSyntaxTree.ParseText(source, CreateProjectParseOptions(), path: $"{className}.cs");
                string assemblyName = $"{assemblyNamePrefix}_{Guid.NewGuid()}";

                var compilation = CSharpCompilation.Create(
                    assemblyName,
                    syntaxTrees: new[] { CreateProjectGlobalUsingsTree(), syntaxTree },
                    references: GetStandardReferences(),
                    options: CreateProjectCompilationOptions()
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
                        foreach (var warning in result.Diagnostics.Where(d =>
                            d.Severity == DiagnosticSeverity.Warning && !d.IsWarningAsError))
                        {
                            EngineDiagnostics.PrintWarning(
                                $"[ScriptManager] Isolated compile warning: {warning.Id}: {warning.GetMessage()}");
                        }

                        var errors = result.Diagnostics.Where(d =>
                            d.IsWarningAsError || d.Severity == DiagnosticSeverity.Error);
                        var errorList = new List<string>();
                        foreach (var diagnostic in errors)
                        {
                            string msg = $"{diagnostic.Id}: {diagnostic.GetMessage()} at {diagnostic.Location}";
                            EngineDiagnostics.PrintError($"[ScriptManager] Isolated compile error: {msg}");
                            errorList.Add(msg);
                        }
                        LastCompilationError = string.Join("\n", errorList);
                    }
                }
            }
            catch (Exception ex)
            {
                LastCompilationError = ex.Message;
                EngineDiagnostics.PrintError(
                    $"[ScriptManager] Isolated compilation exception for {className}: {ex.Message}");
            }

            return null;
        }

        /// <summary>
        /// Compiles a single source string into an isolated assembly without replacing
        /// <see cref="CurrentAssembly"/>. Used by <see cref="Virtual3D.Core.ResourceManager.GetState"/>
        /// so late-loaded states (e.g. intro) do not wipe HUD / interaction scripts.
        /// When the state references other game scripts, falls back to a full project compile
        /// into a side assembly (still does not replace <see cref="CurrentAssembly"/>).
        /// </summary>
        public Type? AddAndCompileSource(string source, string className)
        {
            Type? isolated = CompileIsolatedSource(source, className, $"State_{className}");
            if (isolated != null)
                return isolated;

            return TryCompileStateWithFullProject(className);
        }

        private Type? TryCompileStateWithFullProject(string className)
        {
            string projectDir = ProjectInfo.CurrentProjectPath ?? "";
            if (string.IsNullOrEmpty(projectDir) || !Directory.Exists(projectDir))
                return null;

            string? stateRel = null;
            try
            {
                foreach (string file in Directory.GetFiles(projectDir, className + ".cs", SearchOption.AllDirectories))
                {
                    string lower = file.ToLowerInvariant();
                    if (lower.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                        || lower.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
                        continue;
                    stateRel = Path.GetRelativePath(projectDir, file).Replace('\\', '/');
                    break;
                }
            }
            catch { return null; }

            if (string.IsNullOrEmpty(stateRel))
                return null;

            Console.WriteLine($"[ScriptManager] Retrying state '{className}' with full project compile ({stateRel})...");
            var files = CollectGameCompileFiles(projectDir, stateRel, Array.Empty<string>());
            if (files.Count == 0)
                return null;

            try
            {
                LastCompilationError = string.Empty;
                var trees = new List<SyntaxTree> { CreateProjectGlobalUsingsTree() };
                foreach (string rel in files)
                {
                    string? text = Virtual3D.Core.ResourceManager.LoadVFileText(rel);
                    if (text == null)
                    {
                        string full = Path.Combine(projectDir, rel.Replace('/', Path.DirectorySeparatorChar));
                        if (!File.Exists(full))
                            continue;
                        text = File.ReadAllText(full);
                    }
                    trees.Add(CSharpSyntaxTree.ParseText(text, CreateProjectParseOptions(), path: rel));
                }

                string assemblyName = $"StateProject_{className}_{Guid.NewGuid()}";
                var compilation = CSharpCompilation.Create(
                    assemblyName,
                    syntaxTrees: trees,
                    references: GetStandardReferences(),
                    options: CreateProjectCompilationOptions());

                using var ms = new MemoryStream();
                EmitResult result = compilation.Emit(ms);
                if (!result.Success)
                {
                    var errorList = new List<string>();
                    foreach (var diagnostic in result.Diagnostics.Where(d =>
                        d.IsWarningAsError || d.Severity == DiagnosticSeverity.Error))
                    {
                        string msg = $"{diagnostic.Id}: {diagnostic.GetMessage()} at {diagnostic.Location}";
                        EngineDiagnostics.PrintError($"[ScriptManager] Project state compile error: {msg}");
                        errorList.Add(msg);
                    }
                    LastCompilationError = string.Join("\n", errorList);
                    return null;
                }

                ms.Seek(0, SeekOrigin.Begin);
                var assembly = Assembly.Load(ms.ToArray());
                var type = assembly.GetTypes().FirstOrDefault(t => t.Name == className);
                if (type != null)
                    EngineDiagnostics.LogVerbose($"[ScriptManager] Full-project state compile OK: {className}");
                else
                    LastCompilationError = $"Compiled project assembly did not contain type '{className}'.";
                return type;
            }
            catch (Exception ex)
            {
                LastCompilationError = ex.Message;
                EngineDiagnostics.PrintError(
                    $"[ScriptManager] Full-project state compile exception for {className}: {ex.Message}");
                return null;
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Virtual3D.AI
{
    /// <summary>Node roles inspired by Unity Animator, UE AnimSM, and XState.</summary>
    public enum StateNodeKind
    {
        /// <summary>Runnable <see cref="GameSubState"/> leaf.</summary>
        Leaf = 0,
        /// <summary>Nested state machine (Unity sub-SM / XState compound).</summary>
        Composite = 1,
        /// <summary>All child regions active at once (XState parallel).</summary>
        Parallel = 2,
        /// <summary>Scope entry hub (Unity Entry).</summary>
        Entry = 3,
        /// <summary>Completes the parent composite when reached (Unity Exit).</summary>
        Exit = 4,
        /// <summary>Wildcard source for shared transitions (Unity Any State).</summary>
        Any = 5,
        /// <summary>Shared transition hub (UE conduit).</summary>
        Conduit = 6,
        /// <summary>Consolidates outgoing edges from many states (UE state alias).</summary>
        Alias = 7,
        /// <summary>Restore last child of a composite (XState history).</summary>
        History = 8,
        /// <summary>Terminal leaf that completes its parent (XState final).</summary>
        Final = 9
    }

    public enum StateTransitionTrigger
    {
        /// <summary>Leaf called <see cref="GameSubState.Complete"/>.</summary>
        OnComplete = 0,
        /// <summary>Named event via <see cref="StateMachineInstance.SendEvent"/>.</summary>
        OnEvent = 1,
        /// <summary>Fire after the source state has been active for <see cref="StateMachineTransitionDef.DelaySeconds"/>.</summary>
        AfterDelay = 2,
        /// <summary>Taken as soon as the source is entered / conduit is reached (Entry default, conduit pass).</summary>
        Automatic = 3,
        /// <summary>Blackboard bool guard — see <see cref="StateMachineTransitionDef.GuardKey"/>.</summary>
        Guard = 4
    }

    public enum HistoryMode
    {
        Shallow = 0,
        Deep = 1
    }

    public sealed class StateMachineNodeDef
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "State";
        public string? ParentId { get; set; }
        public StateNodeKind Kind { get; set; } = StateNodeKind.Leaf;

        /// <summary>v1 compat — JSON may set this; prefer <see cref="Kind"/>.</summary>
        public bool IsComposite
        {
            get => Kind is StateNodeKind.Composite or StateNodeKind.Parallel;
            set
            {
                // Only upgrade Leaf→Composite from legacy files; never downgrade Kind.
                if (value && Kind == StateNodeKind.Leaf)
                    Kind = StateNodeKind.Composite;
            }
        }

        /// <summary>Default child when entering this composite (Unity default / Entry fallback).</summary>
        public string? DefaultChildId { get; set; }

        /// <summary>Full type name of a <see cref="GameSubState"/> subclass (leaves / finals).</summary>
        public string? TypeName { get; set; }

        public HistoryMode HistoryMode { get; set; } = HistoryMode.Shallow;

        /// <summary>Alias: when true, every sibling state feeds this alias (UE Global Alias).</summary>
        public bool GlobalAlias { get; set; }

        /// <summary>Alias: explicit source state ids when not global.</summary>
        public List<string> AliasSourceIds { get; set; } = new();

        /// <summary>Optional author note shown in the editor.</summary>
        public string? Description { get; set; }

        public float X { get; set; }
        public float Y { get; set; }

        [JsonIgnore]
        public bool IsPseudo => Kind is StateNodeKind.Entry or StateNodeKind.Exit
            or StateNodeKind.Any or StateNodeKind.Conduit or StateNodeKind.Alias
            or StateNodeKind.History;

        [JsonIgnore]
        public bool IsRunnableLeaf => Kind is StateNodeKind.Leaf or StateNodeKind.Final;
    }

    public sealed class StateMachineTransitionDef
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string FromId { get; set; } = "";
        public string ToId { get; set; } = "";
        public StateTransitionTrigger Trigger { get; set; } = StateTransitionTrigger.OnComplete;
        public string? EventName { get; set; }
        /// <summary>Seconds for <see cref="StateTransitionTrigger.AfterDelay"/>.</summary>
        public float DelaySeconds { get; set; }
        /// <summary>Blackboard bool key for <see cref="StateTransitionTrigger.Guard"/> (prefix ! to invert).</summary>
        public string? GuardKey { get; set; }
        public int Priority { get; set; }
        /// <summary>Relative weight when several OnComplete edges compete.</summary>
        public float Weight { get; set; } = 1f;
        /// <summary>Authoring flag — editor may mirror as a second edge; runtime treats as one-way.</summary>
        public bool Bidirectional { get; set; }
    }

    /// <summary>Authoring + disk representation of a hierarchical state machine (.stm).</summary>
    public sealed class StateMachineAsset
    {
        public const string FileExtension = ".stm";
        public const int CurrentVersion = 2;

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Converters = { new JsonStringEnumConverter() }
        };

        public int Version { get; set; } = CurrentVersion;
        /// <summary>Root composite id (the machine container).</summary>
        public string? EntryNodeId { get; set; }
        public List<string> Events { get; set; } = new();
        public List<string> BlackboardKeys { get; set; } = new();
        public List<StateMachineNodeDef> Nodes { get; set; } = new();
        public List<StateMachineTransitionDef> Transitions { get; set; } = new();

        public static bool IsStateMachinePath(string? path)
            => !string.IsNullOrWhiteSpace(path)
               && path.EndsWith(FileExtension, StringComparison.OrdinalIgnoreCase);

        public static string EnsureExtension(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return "Machine" + FileExtension;
            if (path.EndsWith(FileExtension, StringComparison.OrdinalIgnoreCase))
                return path;
            return path + FileExtension;
        }

        public static StateMachineAsset CreateEmpty(string rootName = "Root")
        {
            var root = new StateMachineNodeDef
            {
                Name = rootName,
                Kind = StateNodeKind.Composite,
                X = 200,
                Y = 40
            };
            var entry = new StateMachineNodeDef
            {
                Name = "Entry",
                Kind = StateNodeKind.Entry,
                ParentId = root.Id,
                X = 220,
                Y = 120
            };
            var any = new StateMachineNodeDef
            {
                Name = "Any State",
                Kind = StateNodeKind.Any,
                ParentId = root.Id,
                X = 40,
                Y = 120
            };
            var exit = new StateMachineNodeDef
            {
                Name = "Exit",
                Kind = StateNodeKind.Exit,
                ParentId = root.Id,
                X = 400,
                Y = 120
            };
            root.DefaultChildId = entry.Id;
            return new StateMachineAsset
            {
                EntryNodeId = root.Id,
                Nodes = { root, entry, any, exit }
            };
        }

        public StateMachineNodeDef? FindNode(string? id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            for (int i = 0; i < Nodes.Count; i++)
            {
                if (Nodes[i].Id == id)
                    return Nodes[i];
            }
            return null;
        }

        public StateMachineNodeDef? FindNodeByName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            for (int i = 0; i < Nodes.Count; i++)
            {
                if (string.Equals(Nodes[i].Name, name, StringComparison.OrdinalIgnoreCase))
                    return Nodes[i];
            }
            return null;
        }

        public StateMachineNodeDef? FindChildOfKind(string? parentId, StateNodeKind kind)
        {
            foreach (var n in ChildrenOf(parentId))
            {
                if (n.Kind == kind) return n;
            }
            return null;
        }

        public IEnumerable<StateMachineNodeDef> ChildrenOf(string? parentId)
        {
            for (int i = 0; i < Nodes.Count; i++)
            {
                var n = Nodes[i];
                if (string.Equals(n.ParentId, parentId, StringComparison.Ordinal))
                    yield return n;
            }
        }

        /// <summary>Ensure Entry / Any / Exit exist under a composite (Unity-style chrome).</summary>
        public void EnsureScopeChrome(string compositeId)
        {
            var composite = FindNode(compositeId);
            if (composite == null || !composite.IsComposite) return;

            float baseX = composite.X;
            float baseY = composite.Y + 80f;

            if (FindChildOfKind(compositeId, StateNodeKind.Entry) == null)
            {
                var entry = new StateMachineNodeDef
                {
                    Name = "Entry",
                    Kind = StateNodeKind.Entry,
                    ParentId = compositeId,
                    X = baseX + 20,
                    Y = baseY
                };
                Nodes.Add(entry);
                if (string.IsNullOrEmpty(composite.DefaultChildId))
                    composite.DefaultChildId = entry.Id;
            }

            if (FindChildOfKind(compositeId, StateNodeKind.Any) == null)
            {
                Nodes.Add(new StateMachineNodeDef
                {
                    Name = "Any State",
                    Kind = StateNodeKind.Any,
                    ParentId = compositeId,
                    X = baseX - 160,
                    Y = baseY
                });
            }

            if (FindChildOfKind(compositeId, StateNodeKind.Exit) == null)
            {
                Nodes.Add(new StateMachineNodeDef
                {
                    Name = "Exit",
                    Kind = StateNodeKind.Exit,
                    ParentId = compositeId,
                    X = baseX + 200,
                    Y = baseY
                });
            }
        }

        public void MigrateToCurrent()
        {
            foreach (var n in Nodes)
            {
                // v1 only had IsComposite bool in JSON — Kind may still be Leaf default.
                if (n.Kind == StateNodeKind.Leaf && n.IsComposite)
                    n.Kind = StateNodeKind.Composite;
            }

            // Ensure root chrome
            string? rootId = EntryNodeId ?? Nodes.FirstOrDefault(n => n.ParentId == null)?.Id;
            if (rootId != null)
            {
                var root = FindNode(rootId);
                if (root != null && root.Kind == StateNodeKind.Leaf && string.IsNullOrEmpty(root.TypeName))
                    root.Kind = StateNodeKind.Composite;
                if (root != null && root.IsComposite)
                    EnsureScopeChrome(root.Id);
            }

            foreach (var n in Nodes.Where(n => n.Kind is StateNodeKind.Composite or StateNodeKind.Parallel).ToList())
                EnsureScopeChrome(n.Id);

            Version = CurrentVersion;
        }

        public void Save(string path)
        {
            path = EnsureExtension(path);
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            Version = CurrentVersion;
            File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
        }

        public static StateMachineAsset Load(string path)
        {
            if (!File.Exists(path))
                return CreateEmpty();
            try
            {
                string json = File.ReadAllText(path);
                var asset = JsonSerializer.Deserialize<StateMachineAsset>(json, JsonOptions);
                if (asset == null || asset.Nodes.Count == 0)
                    return CreateEmpty();
                asset.MigrateToCurrent();
                return asset;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[StateMachineAsset] Load failed '{path}': {ex.Message}");
                return CreateEmpty();
            }
        }
    }
}

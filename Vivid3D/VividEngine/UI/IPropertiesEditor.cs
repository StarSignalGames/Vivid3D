using System;
using System.Reflection;
using System.Collections.Generic;
using System.Linq;
using System.ComponentModel;
using System.Text.RegularExpressions;
using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Vivid3D.Input;
using Vivid3D.Draw;
using Vivid3D.World;
using Vivid3D.World.Modifiers;
using Vivid3D.Core;
using Vivid3D.Scripting;

namespace Vivid3D.UI
{
    public class CustomProperty
    {
        public string Name { get; set; } = "";
        public string Category { get; set; } = "General";
        public string Description { get; set; } = "";
        public Type? PropertyType { get; set; }
        public Func<object?>? Getter { get; set; }
        public Action<object?>? Setter { get; set; }
        public (float min, float max)? Range { get; set; }
    }

    /// <summary>Properties panel scope: full node/module vs script-authored sections only.</summary>
    public enum PropertiesViewMode
    {
        FullModule,
        ScriptMode
    }

    public class IPropertiesEditor : UIControl
    {
        private class PropertyBinder
        {
            public PropertyData Property { get; set; }
            public UIControl Control { get; set; }
            public ISlider? Slider { get; set; }
            public PropertyRowBackground? Background { get; set; }
            public int VectorIndex { get; set; } = -1; // For Vector types
            public Type? TypeOverride { get; set; }
            /// <summary>Last value written into the control (skip redundant Convert/UI work).</summary>
            public object? LastSyncedValue;
            public bool LastSyncedMixed;
            public bool HasLastSynced;
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> s_displayNameCache = new();

        private static string FormatDisplayName(string name)
            => s_displayNameCache.GetOrAdd(name, static n => Regex.Replace(n, "([a-z])([A-Z])", "$1 $2"));

        private static string FormatUpper(string s)
            => s_displayNameCache.GetOrAdd(s + "        private static string FormatDisplayNameLower(string name)up", static key => key.Substring(0, key.Length - 3).ToUpperInvariant());

        private static string FormatDisplayNameUpper(string name)
            => s_displayNameCache.GetOrAdd(name + "        private static string FormatDisplayNameLower(string name)upper", static key =>
                Regex.Replace(key.Substring(0, key.Length - "        private static string FormatDisplayNameLower(string name)upper".Length), "([a-z])([A-Z])", "$1 $2").ToUpperInvariant());

        private static string FormatDisplayNameLower(string name)
            => s_displayNameCache.GetOrAdd(name + "\0lower", static key =>
            {
                string n = key.Substring(0, key.Length - "\0lower".Length);
                return Regex.Replace(n, "([a-z])([A-Z])", "$1 $2").ToLowerInvariant();
            });

        /// <summary>When set, properties are drawn under this upper header and their categories become sub-headers.</summary>
        public string? GroupTitle
        {
            get => _groupTitle;
            set
            {
                if (_groupTitle == value) return;
                _groupTitle = value;
                _bannerCaptionCached = null; // force identity banner refresh
            }
        }
        private string? _groupTitle;

        /// <summary>When set, only this category's properties are listed under <see cref="GroupTitle"/>.</summary>
        public string? CategoryFilter { get; set; }

        /// <summary>Optional subtitle under the identity banner when using manual / custom inspectors.</summary>
        public string? BannerEyebrow { get; set; }

        /// <summary>Category names the properties editor would show for this object, in discovery order.</summary>
        public static List<string> DiscoverCategories(object target)
        {
            var names = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var props = SelectMostDerivedProperties(target.GetType());
            bool typeHasShowInEditor = props.Any(p => Attribute.IsDefined(p, typeof(ShowInEditorAttribute)));
            foreach (var prop in props)
            {
                if (!prop.CanRead) continue;
                if (typeHasShowInEditor && !Attribute.IsDefined(prop, typeof(ShowInEditorAttribute)) && !Attribute.IsDefined(prop, typeof(UserPropertyAttribute)))
                    continue;
                var browsableAttr = prop.GetCustomAttribute<BrowsableAttribute>();
                if (browsableAttr != null && !browsableAttr.Browsable) continue;
                if (Attribute.IsDefined(prop, typeof(HideInEditorAttribute))) continue;
                string cat = InferRootCategory(prop, target);
                if (seen.Add(cat))
                    names.Add(cat);
            }
            return names;
        }

        private class PropertyData
        {
            public string Name { get; set; } = "";
            public string Category { get; set; } = "General";
            public string Description { get; set; } = "";
            public Type? PropertyType { get; set; }
            public Func<object?>? Getter { get; set; }
            public Action<object?>? Setter { get; set; }
            public (float min, float max)? Range { get; set; }
            public PropertyInfo? Info { get; set; }
            public object? TargetObject { get; set; }
            /// <summary>Set on "[Material]" rows: the selected node and the material's display path, so edits can be saved (<see cref="MaterialOverrides"/>).</summary>
            public GraphNode? MaterialOwnerRoot { get; set; }
            public string? MaterialPath { get; set; }
            /// <summary>Optional Resonance node-ref filter (class name / subclass).</summary>
            public Func<GraphNode, bool>? NodeAcceptPredicate { get; set; }

            public bool CanWrite => Info?.CanWrite ?? (Setter != null);

            public object? GetValue(object? target)
            {
                if (Info != null)
                {
                    var actualTarget = TargetObject ?? target;
                    if (actualTarget == null) return null;
                    // Prefer the PropertyInfo from discovery — GetProperty(name) alone throws
                    // AmbiguousMatchException when types hide members (e.g. Cine3DNodeKeyframe
                    // Vector3 Position vs GameObject / CineKeyframe Vector2 Position).
                    return ResolveProperty(actualTarget, Info).GetValue(actualTarget);
                }
                return Getter?.Invoke();
            }

            public void SetValue(object? target, object? val)
            {
                var actualTarget = TargetObject ?? target;
                if (Info != null) 
                {
                    if (actualTarget == null) return;
                    var pi = ResolveProperty(actualTarget, Info);
                    object? coerced = CoerceForProperty(val, pi.PropertyType);
                    pi.SetValue(actualTarget, coerced);
                }
                else Setter?.Invoke(val);

                if (actualTarget is NodeComponent comp && comp.Owner?.Graph != null)
                {
                    comp.Owner.Graph.IsDirty = true;
                    GameRenderer.InvalidateAllCaches();
                }
                else if (actualTarget is GraphNode gn && gn.Graph != null)
                {
                    gn.Graph.IsDirty = true;
                    GameRenderer.InvalidateAllCaches();
                }
                else if (actualTarget is Vivid3D.World.PostProcess)
                {
                    GameRenderer.InvalidateAllCaches();
                }
                else if (actualTarget is NodeInteraction nix && nix.Node?.Graph != null)
                {
                    nix.Node.Graph.IsDirty = true;
                }
                else if (actualTarget is Vivid3D.World.Modifiers.NodeModifier mod && mod.Source?.Graph != null)
                {
                    mod.Source.Graph.IsDirty = true;
                }
                else if (actualTarget is Vivid3D.Draw.Material editedMat)
                {
                    MaterialEditNotify.Notify(editedMat);
                    if (MaterialOwnerRoot != null && MaterialPath != null && Info != null)
                        MaterialOverrides.Record(MaterialOwnerRoot, MaterialPath, editedMat, ResolveProperty(editedMat, Info));
                }
            }

            private static object? CoerceForProperty(object? value, Type targetType)
            {
                if (value == null) return null;
                Type nonNull = Nullable.GetUnderlyingType(targetType) ?? targetType;
                if (nonNull.IsInstanceOfType(value)) return value;
                try
                {
                    if (nonNull.IsEnum)
                    {
                        if (value is string s) return Enum.Parse(nonNull, s);
                        return Enum.ToObject(nonNull, value);
                    }
                    return Convert.ChangeType(value, nonNull, System.Globalization.CultureInfo.InvariantCulture);
                }
                catch
                {
                    return value;
                }
            }

            /// <summary>
            /// Resolves a property by name when the runtime type has ambiguous matches
            /// (same name, different declaring types / property types).
            /// Never returns a <see cref="PropertyInfo"/> that cannot be invoked on
            /// <paramref name="actualTarget"/> (avoids TargetException on multi-select).
            /// </summary>
            private static PropertyInfo ResolveProperty(object actualTarget, PropertyInfo info)
            {
                if (TryResolvePropertyForTarget(actualTarget, info, out var resolved))
                    return resolved;
                // Only reuse original metadata when it was reflected on this exact runtime type.
                if (info.ReflectedType == actualTarget.GetType()
                    && info.DeclaringType != null
                    && info.DeclaringType.IsInstanceOfType(actualTarget))
                    return info;
                throw new TargetException(
                    $"Object type '{actualTarget.GetType().FullName}' does not match target type '{info.ReflectedType?.FullName ?? info.DeclaringType?.FullName}'.");
            }

            public T? GetCustomAttribute<T>() where T : Attribute
            {
                return Info?.GetCustomAttribute<T>();
            }
        }

        private static bool IsAssignableByTypeName(Type type, Type targetType)
        {
            if (type.Name == targetType.Name) return true;
            Type? current = type.BaseType;
            while (current != null)
            {
                if (current.Name == targetType.Name) return true;
                current = current.BaseType;
            }
            foreach (var iface in type.GetInterfaces())
            {
                if (iface.Name == targetType.Name) return true;
            }
            return false;
        }

        /// <summary>
        /// Icon for GraphNode / GameNode / SoundNode (etc.) reference slots in the inspector.
        /// </summary>
        private static Tex2D? ResolveGraphNodeReferenceIcon(Type propType)
        {
            if (typeof(SoundNode).IsAssignableFrom(propType))
                return ProceduralIcons.Audio;
            if (typeof(GameNode).IsAssignableFrom(propType) || typeof(GraphNode).IsAssignableFrom(propType))
                return ProceduralIcons.Node;
            return null;
        }

        /// <summary>Large type icon shown in the asset-preview box for scene/reference drops.</summary>
        private static Tex2D ResolveReferenceTypeIcon(Type propType)
        {
            if (typeof(SoundNode).IsAssignableFrom(propType))
                return ProceduralIcons.Audio32;
            if (typeof(GameLight3D).IsAssignableFrom(propType))
                return ProceduralIcons.Light32;
            if (typeof(NodeInteraction).IsAssignableFrom(propType))
                return ProceduralIcons.Interaction32;
            if (typeof(NodeComponent).IsAssignableFrom(propType))
                return ProceduralIcons.Component32;
            if (typeof(GraphNode).IsAssignableFrom(propType) || typeof(GameNode).IsAssignableFrom(propType))
                return ProceduralIcons.Node32;
            return ProceduralIcons.Node32;
        }

        private static Vector4 ResolveReferenceTypeBackdrop(Type propType)
        {
            if (typeof(SoundNode).IsAssignableFrom(propType))
                return new Vector4(0.25f, 0.45f, 0.55f, 0.35f);
            if (typeof(GameLight3D).IsAssignableFrom(propType))
                return new Vector4(0.45f, 0.4f, 0.15f, 0.35f);
            if (typeof(NodeInteraction).IsAssignableFrom(propType))
                return new Vector4(0.25f, 0.4f, 0.55f, 0.35f);
            if (typeof(NodeComponent).IsAssignableFrom(propType))
                return new Vector4(0.2f, 0.35f, 0.55f, 0.35f);
            return new Vector4(0.3f, 0.32f, 0.36f, 0.35f);
        }

        /// <summary>
        /// First <see cref="NodeInteraction"/> on <paramref name="node"/> assignable to
        /// <paramref name="interactionType"/> (script assemblies compared by type name).
        /// </summary>
        private static NodeInteraction? FindInteractionOnNode(GraphNode node, Type interactionType)
        {
            foreach (var ix in node.Interactions)
            {
                if (ix == null) continue;
                if (interactionType.IsInstanceOfType(ix)) return ix;
                if (IsAssignableByTypeName(ix.GetType(), interactionType)) return ix;
            }
            return null;
        }


        public static Action<NodeComponent>? OnMeshMaterialAssigned;

        private object? _target;
        private readonly List<object> _extraTargets = new();
        /// <summary>Per-target values at focus-gain, so multi undo works after live WritePropertyToAllTargets.</summary>
        private List<(object Target, object? OldValue)>? _multiEditBaselines;
        private IVBox _rootContainer;
        private IScrollContainer _scroller;
        private IVBox _propertiesContainer;
        private IHBox _modeBar = null!;
        private IButton _btnFullModule = null!;
        private IButton _btnScriptMode = null!;
        private IHBox _searchArea = null!;
        private TextInput _searchBar;
        private TargetIdentityBanner _targetBanner;
        private IHBox? _modifierActions;
        private IButton? _btnCancelModifier;
        private IButton? _btnApplyModifier;
        private string _searchFilter = "";
        private float _padding = 10f;
        private const float ModeBarHeight = 34f;
        private const float SearchBarHeight = 40f;
        private const float TargetBannerHeight = 36f;
        private float _labelColumn = PropertyDefaultLabelColumn;
        private const float ModifierActionsHeight = 36f;

        /// <summary>Shared across Properties panels — Full Module vs Script Mode.</summary>
        private static PropertiesViewMode s_viewMode = PropertiesViewMode.FullModule;

        /// <summary>Current inspect mode (persists for the editor session).</summary>
        public PropertiesViewMode ViewMode
        {
            get => s_viewMode;
            set
            {
                if (s_viewMode == value) return;
                s_viewMode = value;
                SyncModeButtons();
                RebuildUI();
            }
        }
        private List<PropertyBinder> _binders = new List<PropertyBinder>();
        private Dictionary<string, bool> _categoryExpanded = new Dictionary<string, bool>();
        private readonly Dictionary<string, bool> _listExpanded = new Dictionary<string, bool>();
        private Dictionary<string, List<PropertyInfo>> _categoryProperties = new Dictionary<string, List<PropertyInfo>>();
        private static object? _propertyClipboard;
        private Dictionary<(object Target, string PropName), object?> _defaultValues = new Dictionary<(object Target, string PropName), object?>();
        private IPropertyRangePopup? _activeRangePopup;
        private bool _isRebuilding = false;
        private bool _inUpdateLoop = false;
        private bool _needsRebuild = false;
        /// <summary>Next rebuild was caused by a toggle that can insert or remove rows. Keep that control under the cursor.</summary>
        private bool _anchorPointerOnNextRebuild;
        private UIControl? _anchorSource;
        private ScrollAnchor? _pointerAnchor;
        private bool _holdPointerAnchor;
        private bool _aligningPointer;
        private int _anchorStablePasses;
        private int _materialAssignCooldown = 0;

        /// <summary>
        /// Optional object used only for the top identity banner when properties are driven by
        /// <see cref="ManualProperties"/> (e.g. particle FX) and <see cref="TargetObject"/> is null.
        /// </summary>
        public object? BannerSource { get; set; }

        /// <summary>Editor shell: true while the inspected object stays put when selection changes.</summary>
        public Func<bool>? IsSubjectLocked { get; set; }
        /// <summary>Editor shell: toggle that pin. The banner refreshes after this returns.</summary>
        public Action? ToggleSubjectLock { get; set; }
        /// <summary>Parent name for the breadcrumb. Null hides it.</summary>
        public Func<string?>? SubjectParentName { get; set; }
        /// <summary>Open the parent named by <see cref="SubjectParentName"/>.</summary>
        public Action? OpenSubjectParent { get; set; }

        /// <summary>Localized caption when nothing is selected.</summary>
        public string EmptyTargetCaption { get; set; } = "No selection";

        /// <summary>Suffix for multi-select, with <c>{0}</c> = extra count (not including primary).</summary>
        public string MultiSelectSuffixFormat { get; set; } = " (+{0})";

        /// <summary>Localized captions for modifier Cancel/Apply (set by the editor shell).</summary>
        public string CancelModifierCaption { get; set; } = "Cancel";
        /// <summary>Finalize modifier outputs into the scene and remove the modifier from the node.</summary>
        public string ApplyModifierCaption { get; set; } = "Apply";

        /// <summary>Optional editor-shell override for the modifier Apply button.</summary>
        public Action? ModifierApplyOverride { get; set; }
        /// <summary>Optional editor-shell override for the modifier Cancel button.</summary>
        public Action? ModifierCancelOverride { get; set; }

        public object? TargetObject
        {
            get => _target;
            set
            {
                if (_target != value)
                {
                    _target = value;
                    _extraTargets.Clear();
                    _manualProperties = null; // Clear manual properties when target is set
                    if (value != null)
                        BannerSource = value;
                    _binders.Clear(); // Clear immediately to prevent SyncBoundProperties crash before rebuild
                    CaptureDefaultValues();
                    UpdateModifierActionsVisibility();
                    RebuildUI();
                }
            }
        }

        /// <summary>
        /// Primary + additional targets for multi-edit. Shared properties apply to all.
        /// </summary>
        public void SetTargets(object? primary, IEnumerable<object>? additional)
        {
            _manualProperties = null;
            _binders.Clear();
            _extraTargets.Clear();
            _target = primary;
            BannerSource = primary;
            if (additional != null)
            {
                foreach (var t in additional)
                {
                    if (t == null || ReferenceEquals(t, primary)) continue;
                    if (_extraTargets.Exists(x => ReferenceEquals(x, t))) continue;
                    _extraTargets.Add(t);
                }
            }
            CaptureDefaultValues();
            UpdateModifierActionsVisibility();
            RebuildUI();
        }

        public bool HasMultipleTargets => _extraTargets.Count > 0 && _target != null;

        private static PropertyInfo ResolvePropertyInfo(object actualTarget, PropertyInfo info)
        {
            if (TryResolvePropertyForTarget(actualTarget, info, out var resolved))
                return resolved;
            throw new TargetException(
                $"Object type '{actualTarget.GetType().FullName}' does not match target type '{info.ReflectedType?.FullName ?? info.DeclaringType?.FullName}'.");
        }

        // Thin wrapper so helpers outside PropertyData can resolve ambiguous members.
        private static PropertyInfo PropertyDataResolve(object actualTarget, PropertyInfo info)
            => ResolvePropertyInfo(actualTarget, info);

        /// <summary>
        /// Finds a property on <paramref name="actualTarget"/>'s runtime type that matches
        /// <paramref name="info"/> by name / declaring type / property type.
        /// Always returns a <see cref="PropertyInfo"/> whose <see cref="MemberInfo.ReflectedType"/>
        /// is compatible with the target — never reuse another subclass's PropertyInfo
        /// (that causes TargetException on GetValue/SetValue across CineAudioTrack vs CineNarrationTrack etc.).
        /// </summary>
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<(Type, PropertyInfo), PropertyInfo> s_resolveCache = new();

        /// <summary>Cached per (runtime type, discovered property): the lookup used to run GetProperty/GetProperties+LINQ on every per-frame value read.</summary>
        private static bool TryResolvePropertyForTarget(object actualTarget, PropertyInfo info, out PropertyInfo resolved)
        {
            resolved = null!;
            if (actualTarget == null || info == null) return false;
            var key = (actualTarget.GetType(), info);
            if (s_resolveCache.TryGetValue(key, out var hit))
            {
                resolved = hit;
                return true;
            }
            if (!TryResolvePropertyForTargetUncached(actualTarget, info, out resolved))
                return false;
            s_resolveCache[key] = resolved;
            return true;
        }

        private static bool TryResolvePropertyForTargetUncached(object actualTarget, PropertyInfo info, out PropertyInfo resolved)
        {
            resolved = null!;
            if (actualTarget == null || info == null) return false;

            Type runtimeType = actualTarget.GetType();

            // Same runtime type — original metadata is valid.
            if (info.ReflectedType == runtimeType
                && info.DeclaringType != null
                && info.DeclaringType.IsInstanceOfType(actualTarget))
            {
                resolved = info;
                return true;
            }

            PropertyInfo[] matches;
            try
            {
                PropertyInfo? single = runtimeType.GetProperty(info.Name, BindingFlags.Public | BindingFlags.Instance);
                matches = single != null
                    ? new[] { single }
                    : Array.Empty<PropertyInfo>();
            }
            catch (AmbiguousMatchException)
            {
                matches = runtimeType.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                    .Where(p => p.Name == info.Name)
                    .ToArray();
            }

            if (matches.Length == 0)
                return false;

            PropertyInfo? best = matches.FirstOrDefault(p =>
                    p.DeclaringType == info.DeclaringType && p.PropertyType == info.PropertyType)
                ?? matches.FirstOrDefault(p =>
                    p.PropertyType == info.PropertyType
                    && p.DeclaringType != null
                    && p.DeclaringType.IsInstanceOfType(actualTarget))
                ?? matches.FirstOrDefault(p => p.DeclaringType == info.DeclaringType)
                ?? matches.FirstOrDefault(p =>
                    p.DeclaringType != null && p.DeclaringType.IsInstanceOfType(actualTarget));

            if (best == null || best.DeclaringType == null || !best.DeclaringType.IsInstanceOfType(actualTarget))
                return false;

            // Same name but unrelated property type → not a shared editable field.
            if (best.PropertyType != info.PropertyType
                && !info.PropertyType.IsAssignableFrom(best.PropertyType)
                && !best.PropertyType.IsAssignableFrom(info.PropertyType))
                return false;

            resolved = best;
            return true;
        }

        private bool IsSharedAcrossExtraTargets(PropertyData prop)
        {
            if (prop.Info == null || _extraTargets.Count == 0) return true;
            // Component/interaction-scoped rows are single-target only for now.
            if (prop.TargetObject != null && !ReferenceEquals(prop.TargetObject, _target))
                return false;
            // Lists are mutated in place — not safe to fan out across multi-select.
            if (prop.PropertyType != null && prop.PropertyType.IsGenericType
                && prop.PropertyType.GetGenericTypeDefinition() == typeof(List<>))
                return false;

            foreach (var t in _extraTargets)
            {
                if (!TryFindWritableProperty(t, prop, out _))
                    return false;
            }
            return true;
        }

        private static bool TryFindWritableProperty(object target, PropertyData prop, out PropertyInfo pi)
        {
            pi = null!;
            if (prop.Info == null) return false;
            if (!TryResolvePropertyForTarget(target, prop.Info, out pi))
                return false;
            return pi.CanWrite;
        }

        /// <summary>
        /// Writes <paramref name="newVal"/> to the primary target and every multi-select extra
        /// that exposes the same property (live typing / toggles before undo commit).
        /// </summary>
        private void WritePropertyToAllTargets(PropertyData prop, object? newVal)
        {
            prop.SetValue(_target, newVal);

            if (_target is GameObject primaryGo)
                primaryGo.SaveConfig();

            if (prop.Info == null || _extraTargets.Count == 0)
                return;
            if (prop.TargetObject != null && !ReferenceEquals(prop.TargetObject, _target))
                return;

            foreach (var t in _extraTargets)
            {
                if (!TryFindWritableProperty(t, prop, out var pi))
                    continue;
                object? converted = CoerceValue(newVal, pi.PropertyType);
                try
                {
                    pi.SetValue(t, converted);
                }
                catch (TargetException)
                {
                    continue;
                }

                if (t is GameObject go) go.SaveConfig();
                if (t is NodeComponent comp && comp.Owner?.Graph != null)
                {
                    comp.Owner.Graph.IsDirty = true;
                    GameRenderer.InvalidateAllCaches();
                }
                else if (t is GraphNode gn && gn.Graph != null)
                {
                    gn.Graph.IsDirty = true;
                    GameRenderer.InvalidateAllCaches();
                }
                else if (t is Vivid3D.Draw.Material editedMat)
                {
                    MaterialEditNotify.Notify(editedMat);
                }
            }
        }

        private object? CoerceValue(object? value, Type targetType)
        {
            if (value == null) return null;
            Type nonNull = Nullable.GetUnderlyingType(targetType) ?? targetType;
            if (nonNull.IsInstanceOfType(value)) return value;
            try
            {
                if (nonNull.IsEnum)
                {
                    if (value is string s) return Enum.Parse(nonNull, s);
                    return Enum.ToObject(nonNull, value);
                }
                return Convert.ChangeType(value, nonNull, System.Globalization.CultureInfo.InvariantCulture);
            }
            catch
            {
                return value;
            }
        }

        private static bool ValuesEqual(object? a, object? b)
        {
            if (a == null && b == null) return true;
            if (a == null || b == null) return false;
            if (a is float fa && b is float fb) return Math.Abs(fa - fb) < 0.0001f;
            if (a is double da && b is double db) return Math.Abs(da - db) < 0.0001;
            return Equals(a, b);
        }

        /// <summary>
        /// Localized label for mixed multi-select property values (default <c>&lt;Diff&gt;</c>).
        /// Wired from the editor via <see cref="MixedValueLabelProvider"/>.
        /// </summary>
        public static Func<string>? MixedValueLabelProvider { get; set; }

        /// <summary>Editor hook: true while the scene select mode is Material. A selected node with materials then lists only its material sections.</summary>
        public static Func<bool>? MaterialOnlyModeProvider { get; set; }
        private bool _lastMaterialOnly;

        private static string MixedValueLabel => MixedValueLabelProvider?.Invoke() ?? "<Diff>";

        private readonly struct DisplayValue
        {
            public object? Value { get; }
            public bool IsMixed { get; }
            public DisplayValue(object? value, bool isMixed)
            {
                Value = value;
                IsMixed = isMixed;
            }
        }

        /// <summary>
        /// Value shown in the inspector for the current target set.
        /// When multi-selected targets disagree, <see cref="DisplayValue.IsMixed"/> is true.
        /// </summary>
        private DisplayValue GetDisplayValue(PropertyData prop)
        {
            object? primary = prop.GetValue(_target);
            if (_extraTargets.Count == 0)
                return new DisplayValue(primary, false);

            foreach (var t in _extraTargets)
            {
                if (!TryFindWritableProperty(t, prop, out var pi))
                    return new DisplayValue(primary, true);
                object? v = pi.GetValue(t);
                if (!ValuesEqual(primary, v))
                    return new DisplayValue(primary, true);
            }
            return new DisplayValue(primary, false);
        }

        /// <summary>
        /// Per-component mixed check for Vector2/3/4 fields.
        /// </summary>
        private bool IsVectorComponentMixed(PropertyData prop, int vectorIndex)
        {
            if (_extraTargets.Count == 0 || vectorIndex < 0) return false;
            object? primary = prop.GetValue(_target);
            if (primary == null) return true;
            double p = GetVectorValue(primary, vectorIndex);
            foreach (var t in _extraTargets)
            {
                if (!TryFindWritableProperty(t, prop, out var pi))
                    return true;
                object? v = pi.GetValue(t);
                if (v == null) return true;
                if (Math.Abs(GetVectorValue(v, vectorIndex) - p) > 0.0001)
                    return true;
            }
            return false;
        }

        private bool AnyExtraDiffers(PropertyData prop, object? newVal)
        {
            foreach (var t in _extraTargets)
            {
                if (!TryFindWritableProperty(t, prop, out var pi))
                    continue;
                if (!ValuesEqual(pi.GetValue(t), newVal))
                    return true;
            }
            return false;
        }

        private bool ShouldCommitPropertyChange(PropertyData prop, object? oldPrimary, object? newVal)
        {
            if (!Equals(oldPrimary, newVal))
                return true;
            return _extraTargets.Count > 0 && AnyExtraDiffers(prop, newVal);
        }

        private void CaptureMultiEditBaselines(PropertyData prop)
        {
            _multiEditBaselines = null;
            if (_target == null || prop.Info == null || _extraTargets.Count == 0)
                return;
            if (prop.TargetObject != null && !ReferenceEquals(prop.TargetObject, _target))
                return;

            var list = new List<(object Target, object? OldValue)>(_extraTargets.Count + 1)
            {
                (_target, prop.GetValue(_target))
            };
            foreach (var t in _extraTargets)
            {
                if (!TryFindWritableProperty(t, prop, out var pi))
                    continue;
                list.Add((t, pi.GetValue(t)));
            }
            _multiEditBaselines = list;
        }

        private void ClearMultiEditBaselines() => _multiEditBaselines = null;

        /// <summary>
        /// Records undo and fans the edit out to extra multi-select targets.
        /// Call after the primary target has already been written (existing call-site pattern),
        /// or with <paramref name="primaryAlreadyApplied"/> false to write primary as well.
        /// When <see cref="_multiEditBaselines"/> is set (focus-gain capture), those old values
        /// are used so undo stays correct after live multi writes.
        /// </summary>
        private void PushPropertyChange(
            PropertyData prop,
            object? targetObj,
            object? oldVal,
            object? newVal,
            string? description = null,
            bool primaryAlreadyApplied = true)
        {
            if (prop.Info == null || targetObj == null) return;

            var extras = new List<object>();
            if (prop.TargetObject == null || ReferenceEquals(prop.TargetObject, _target))
            {
                foreach (var t in _extraTargets)
                {
                    if (TryFindWritableProperty(t, prop, out _))
                        extras.Add(t);
                }
            }

            if (extras.Count == 0)
            {
                var pi = PropertyDataResolve(targetObj, prop.Info);
                if (!primaryAlreadyApplied)
                    pi.SetValue(targetObj, CoerceValue(newVal, pi.PropertyType));
                HistoryManager.Push(new PropertyChangeCommand(targetObj, pi, oldVal, newVal, description));
                ClearMultiEditBaselines();
                return;
            }

            var entries = new List<MultiPropertyChangeCommand.Entry>();
            var primaryPi = PropertyDataResolve(targetObj, prop.Info);
            object? primaryNew = CoerceValue(newVal, primaryPi.PropertyType);
            object? primaryOld = oldVal;
            if (_multiEditBaselines != null)
            {
                foreach (var b in _multiEditBaselines)
                {
                    if (ReferenceEquals(b.Target, targetObj))
                    {
                        primaryOld = b.OldValue;
                        break;
                    }
                }
            }

            if (!primaryAlreadyApplied)
                primaryPi.SetValue(targetObj, primaryNew);
            entries.Add(new MultiPropertyChangeCommand.Entry(targetObj, primaryPi, primaryOld, primaryNew));

            foreach (var t in extras)
            {
                if (!TryFindWritableProperty(t, prop, out var pi))
                    continue;
                object? converted = CoerceValue(newVal, pi.PropertyType);
                object? old = pi.GetValue(t);
                if (_multiEditBaselines != null)
                {
                    foreach (var b in _multiEditBaselines)
                    {
                        if (ReferenceEquals(b.Target, t))
                        {
                            old = b.OldValue;
                            break;
                        }
                    }
                }

                if (!ValuesEqual(old, converted))
                    pi.SetValue(t, converted);

                if (t is GameObject go) go.SaveConfig();
                if (t is NodeComponent comp && comp.Owner?.Graph != null)
                {
                    comp.Owner.Graph.IsDirty = true;
                    GameRenderer.InvalidateAllCaches();
                }
                else if (t is GraphNode gn && gn.Graph != null)
                {
                    gn.Graph.IsDirty = true;
                    GameRenderer.InvalidateAllCaches();
                }
                entries.Add(new MultiPropertyChangeCommand.Entry(t, pi, old, converted));
            }

            HistoryManager.PushExecuted(new MultiPropertyChangeCommand(entries, description ?? prop.Name));
            ClearMultiEditBaselines();
        }

        private List<CustomProperty>? _manualProperties;
        public List<CustomProperty>? ManualProperties
        {
            get => _manualProperties;
            set
            {
                if (_manualProperties != value)
                {
                    _manualProperties = value;
                    _target = null; // Clear target when manual properties are set
                    _extraTargets.Clear();
                    _binders.Clear();
                    _defaultValues.Clear();
                    RebuildUI();
                }
            }
        }

        private void CaptureDefaultValues()
        {
            _defaultValues.Clear();
            if (_target == null) return;
            CaptureObjectDefaults(_target);

            if (_target is GraphNode gn)
            {
                foreach (var comp in gn.Components)
                    CaptureObjectDefaults(comp);
            }

            var ixNode = ResolveNodeForInteractions(_target);
            if (ixNode != null)
            {
                foreach (var interaction in ixNode.Interactions)
                    CaptureObjectDefaults(interaction);
            }
        }

        private void CaptureObjectDefaults(object obj)
        {
            var props = SelectMostDerivedProperties(obj.GetType());

            foreach (var p in props)
            {
                if (p.CanRead)
                {
                    try
                    {
                        _defaultValues[(obj, p.Name)] = p.GetValue(obj);
                    }
                    catch { }
                }
            }
        }

        private static GraphNode? ResolveNodeForInteractions(object? target)
        {
            if (target is GraphNode node)
                return node;

            if (target is NodeComponent comp)
                return comp.Owner;

            return null;
        }

        private void AppendInteractionCategories(
            GraphNode owner,
            Dictionary<string, List<PropertyData>> categories)
        {
            var usedIxHeaders = new HashSet<string>(StringComparer.Ordinal);
            for (int ix = 0; ix < owner.Interactions.Count; ix++)
            {
                var interaction = owner.Interactions[ix];
                string headerName = BuildUniqueInteractionHeader(interaction, ix, usedIxHeaders);

                var visibleProps = GetInteractionEditorProperties(interaction).ToList();
                foreach (var prop in visibleProps)
                {
                    var catAttr = prop.GetCustomAttribute<System.ComponentModel.CategoryAttribute>();
                    string destCategory = catAttr != null && catAttr.Category == "Interaction"
                        ? "Interaction"
                        : headerName;
                    if (!MatchesSearch(prop.Name, destCategory, headerName, SearchCategoryOf(prop), interaction.GetType().Name, interaction.Name))
                        continue;

                    if (!categories.ContainsKey(destCategory))
                        categories[destCategory] = new List<PropertyData>();

                    categories[destCategory].Add(new PropertyData
                    {
                        Name = prop.Name,
                        Info = prop,
                        PropertyType = prop.PropertyType,
                        TargetObject = interaction,
                        Category = destCategory,
                    });
                }
            }
        }

        private static IEnumerable<PropertyInfo> GetInteractionEditorProperties(NodeInteraction interaction)
        {
            var interactionType = interaction.GetType();
            var props = interactionType.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .GroupBy(p => p.Name)
                .Select(g => g.First())
                .ToList();

            foreach (var prop in props)
            {
                if (!prop.CanRead) continue;
                var browsableAttr = prop.GetCustomAttribute<System.ComponentModel.BrowsableAttribute>();
                if (browsableAttr != null && !browsableAttr.Browsable) continue;
                if (Attribute.IsDefined(prop, typeof(HideInEditorAttribute))) continue;

                // Skip GameObject clutter; keep Name / IsActive for identity.
                if (prop.DeclaringType == typeof(GameObject)
                    && prop.Name != "Name"
                    && prop.Name != "IsActive")
                    continue;

                // Owner back-ref is Browsable(false). Allow ShowInEditor base fields (ColliderForPlayer).
                if (prop.DeclaringType == typeof(NodeInteraction)
                    && !Attribute.IsDefined(prop, typeof(ShowInEditorAttribute))
                    && !Attribute.IsDefined(prop, typeof(UserPropertyAttribute)))
                    continue;

                if (interaction is IDynamicProperties dyn && !dyn.IsPropertyVisible(prop.Name))
                    continue;

                yield return prop;
            }
        }

        private static string BuildUniqueInteractionHeader(NodeInteraction interaction, int index, HashSet<string> usedHeaders)
        {
            string typeName = interaction.GetType().Name;
            string header = $"[Interaction] {typeName}";
            if (!string.IsNullOrEmpty(interaction.Name)
                && interaction.Name != "Interaction"
                && interaction.Name != "Object"
                && !string.Equals(interaction.Name, typeName, StringComparison.Ordinal))
            {
                header = $"[Interaction] {typeName} ({interaction.Name})";
            }

            if (!usedHeaders.Add(header))
            {
                header = $"{header} #{index + 1}";
                usedHeaders.Add(header);
            }

            return header;
        }

        private const string MaterialCategoryPrefix = "[Material] ";

        /// <summary>
        /// Bottom-of-inspector sections for the materials on the selected node and every descendant
        /// (e.g. a world's planet mesh and its runtime corona sphere): PBR parameters and maps, or a
        /// custom material's graph variables. Edits go through the normal property path, so
        /// <see cref="MaterialEditNotify"/> fires and the change shows live.
        /// </summary>
        private void AppendMaterialCategories(Dictionary<string, List<PropertyData>> categories)
        {
            if (_target is not GraphNode root)
                return;
            // Editor: material sections belong to Material select mode only (Node / Mesh modes stay free of them).
            if (MaterialOnlyModeProvider != null && !MaterialOnlyModeProvider())
                return;

            foreach (var (path, mat) in MaterialOverrides.EnumerateMaterials(root))
            {
                string matName = MaterialOverrides.MaterialLabel(mat);
                string cat = $"{MaterialCategoryPrefix}{path} — {matName}";
                foreach (var prop in GetEditableMaterialProperties(mat))
                {
                    if (!MatchesSearch(prop.Name, cat, matName, path)) continue;
                    if (!categories.TryGetValue(cat, out var list))
                        categories[cat] = list = new List<PropertyData>();
                    list.Add(new PropertyData
                    {
                        Name = prop.Name,
                        Info = prop,
                        PropertyType = prop.PropertyType,
                        TargetObject = mat,
                        Category = cat,
                        MaterialOwnerRoot = root,
                        MaterialPath = path
                    });
                }
            }
        }

        private static IEnumerable<PropertyInfo> GetEditableMaterialProperties(Vivid3D.Draw.Material mat)
        {
            bool isUser = mat is Vivid3D.Draw.UserMaterial;
            foreach (var p in mat.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!p.CanRead || !p.CanWrite || p.GetIndexParameters().Length > 0) continue;
                var t = p.PropertyType;
                bool supported = t == typeof(float) || t == typeof(int) || t == typeof(bool) || t == typeof(string)
                    || t == typeof(Vector2) || t == typeof(Vector3) || t == typeof(Vector4)
                    || t == typeof(Tex2D) || t.IsEnum;
                if (!supported) continue;

                var browsable = p.GetCustomAttribute<System.ComponentModel.BrowsableAttribute>();
                if (browsable != null && !browsable.Browsable) continue;
                if (Attribute.IsDefined(p, typeof(HideInEditorAttribute))) continue;

                if (isUser)
                {
                    // Custom materials: the graph's variables (+ culling). Engine plumbing stays hidden.
                    if (!Attribute.IsDefined(p, typeof(Vivid3D.Graphs.GraphVariableAttribute)) && p.Name != "CullBackface")
                        continue;
                }
                else
                {
                    switch (p.Name)
                    {
                        case "Name": case "FilePath": case "IsPostProcess": case "IsSkeletal":
                        case "ImportedAlbedoSourcePath": case "LightmapMap": case "Shader":
                            continue;
                    }
                }
                yield return p;
            }
        }

        private void AppendResonanceScriptCategories(Dictionary<string, List<PropertyData>> categories)
        {
            if (_target is RlGameNode rlNode)
            {
                rlNode.EnsureBound();
                AppendRlExposedFields(
                    categories,
                    $"[RL GameNode] {(!string.IsNullOrEmpty(rlNode.ClassName) ? rlNode.ClassName : rlNode.Name)}",
                    rlNode.ScriptProperties,
                    () => rlNode.Graph);
            }

            if (_target is RlFpsController rlFps)
            {
                rlFps.EnsureBound();
                AppendRlExposedFields(
                    categories,
                    $"[RL FPS] {(!string.IsNullOrEmpty(rlFps.ClassName) ? rlFps.ClassName : rlFps.Name)}",
                    rlFps.ScriptProperties,
                    () => rlFps.Graph);
            }

            if (_target is GraphNode gn)
            {
                foreach (var comp in gn.Components)
                {
                    if (comp is not RlGameComponent rlComp) continue;
                    rlComp.EnsureBound();
                    string title = !string.IsNullOrEmpty(rlComp.ClassName) ? rlComp.ClassName : rlComp.Name;
                    AppendRlExposedFields(
                        categories,
                        $"[RL Component] {title} — Script",
                        rlComp.ScriptProperties,
                        () => rlComp.Owner?.Graph);
                }
            }
        }

        /// <summary>
        /// Script Mode keeps RL script sections, Resonance host wiring on RL types,
        /// and every NodeInteraction block (C# and RL).
        /// </summary>
        private void FilterCategoriesForScriptMode(Dictionary<string, List<PropertyData>> categories)
        {
            // Inspecting an interaction / RL host directly — its own property set is already script-scoped.
            if (_target is NodeInteraction or RlGameComponent)
                return;

            foreach (var key in categories.Keys.ToList())
            {
                if (IsScriptModeCategory(key))
                    continue;
                categories.Remove(key);
            }
        }

        private bool IsScriptModeCategory(string catName)
        {
            if (string.Equals(catName, PinnedCategoryName, StringComparison.OrdinalIgnoreCase))
                return true;

            // RL GameNode / Component script fields and host Resonance subsections
            if (catName.StartsWith("[RL ", StringComparison.Ordinal))
                return true;

            // All NodeInteraction sections (C# UsePrompt, triggers, etc. + RlNodeInteraction)
            if (catName.StartsWith("[Interaction]", StringComparison.Ordinal))
                return true;
            if (string.Equals(catName, "Interaction", StringComparison.OrdinalIgnoreCase))
                return true;

            // ScriptPath / ClassName on an RlGameNode / RlFpsController root
            if (string.Equals(catName, "Resonance", StringComparison.OrdinalIgnoreCase)
                && _target is RlGameNode or RlFpsController)
                return true;

            return false;
        }

        /// <summary>
        /// Drops node-level categories that mean nothing for the selected kind of node, and folds duplicates.
        /// Runs on the node's own property set, before interaction/script/material sections are appended.
        /// Lights, cameras, sound, particle FX and transform (pivot) nodes have no mesh and no body, so Rendering,
        /// Physics and Interaction are noise there. A collision box keeps Physics (its Collision settings are merged
        /// into it) but has nothing to render.
        /// </summary>
        private void PruneIrrelevantNodeCategories(Dictionary<string, List<PropertyData>> categories)
        {
            if (_target is not GraphNode node)
                return;

            bool meshless = node is SoundNode or ParticleFXNode or TransformNode
                || node.GetComponent<GameLight3D>() != null
                || node.GetComponent<CameraComponent>() != null;
            if (meshless)
            {
                categories.Remove("Rendering");
                categories.Remove("Physics");
                categories.Remove("Interaction");
                if (categories.TryGetValue("General", out var general))
                    general.RemoveAll(p => p.Name == "IsPlayer");
            }

            // Script nodes (.rl GameNode / FPS controller) with no mesh and no collider are logic-only hosts: Rendering,
            // Physics, Interaction and the Resonance binding rows (script path / class) are noise on them. A script
            // node that does carry a mesh or a physics type keeps the sections it can actually use.
            if (node is RlGameNode or RlFpsController)
            {
                bool hasMesh = node.GetComponent<StaticMeshComponent>() != null
                    || node.GetComponent<SkeletalMeshComponent>() != null;
                categories.Remove("Resonance");
                if (!hasMesh)
                {
                    categories.Remove("Rendering");
                    categories.Remove("Interaction");
                    if (node.PhysicsType == PhysicsType.None)
                        categories.Remove("Physics");
                    if (categories.TryGetValue("General", out var rlGeneral))
                        rlGeneral.RemoveAll(p => p.Name == "IsPlayer");
                }
            }

            // The logic-graph row only appears once a graph is attached.
            if (string.IsNullOrWhiteSpace(node.LogicGraphPath) && categories.TryGetValue("General", out var gen2))
                gen2.RemoveAll(p => p.Name == "LogicGraphPath");

            if (node is CollisionBoxNode)
            {
                categories.Remove("Rendering");
                if (categories.Remove("Collision", out var collision))
                {
                    if (!categories.TryGetValue("Physics", out var physics))
                        categories["Physics"] = physics = new List<PropertyData>();
                    physics.InsertRange(0, collision);
                }
            }
        }

        private void AppendRlExposedFields(
            Dictionary<string, List<PropertyData>> categories,
            string category,
            VirtualEngine.Resonance.RlScriptProperties props,
            Func<GameGraph?> getGraph)
        {
            foreach (var field in props.Schema)
            {
                if (!MatchesSearch(field.Name, category)) continue;

                Type? propType = field.Kind switch
                {
                    VirtualEngine.Resonance.RlExposedKind.Float => typeof(float),
                    VirtualEngine.Resonance.RlExposedKind.Bool => typeof(bool),
                    VirtualEngine.Resonance.RlExposedKind.String => typeof(string),
                    VirtualEngine.Resonance.RlExposedKind.Vec2 => typeof(Vector2),
                    VirtualEngine.Resonance.RlExposedKind.Vec3 => typeof(Vector3),
                    VirtualEngine.Resonance.RlExposedKind.Vec4 => typeof(Vector4),
                    VirtualEngine.Resonance.RlExposedKind.NodeRef => typeof(GraphNode),
                    _ => null
                };
                if (propType == null) continue;

                string fieldName = field.Name;
                string? filter = field.NodeClassFilter;
                var data = new PropertyData
                {
                    Name = fieldName,
                    Category = category,
                    PropertyType = propType,
                    Getter = () =>
                    {
                        props.ResolveNodeRefs(getGraph());
                        return props.Get(fieldName);
                    },
                    Setter = field.IsMut
                        ? (v =>
                        {
                            props.Set(fieldName, v);
                            props.ResolveNodeRefs(getGraph());
                        })
                        : null,
                    NodeAcceptPredicate = field.Kind == VirtualEngine.Resonance.RlExposedKind.NodeRef && filter != null
                        ? (node => VirtualEngine.Resonance.RlScriptProperties.IsRlClassOrSubclass(node, filter))
                        : null
                };

                if (!categories.ContainsKey(category))
                    categories[category] = new List<PropertyData>();
                categories[category].Add(data);
            }
        }

        private static string GetPropertyRangeKey(PropertyData prop)
        {
            if (prop.Info?.DeclaringType != null)
                return $"{prop.Info.DeclaringType.FullName}.{prop.Name}";

            return $"{prop.Category}.{prop.Name}";
        }

        private (float min, float max) GetDefaultPropertyRange(PropertyData prop)
        {
            if (prop.Range.HasValue) return prop.Range.Value;

            if (prop.Info != null)
            {
                var attrs = prop.Info.GetCustomAttributes();
                foreach (var attr in attrs)
                {
                    var type = attr.GetType();
                    if (type.Name == "RangeAttribute" || type.Name == "RangeXAttribute")
                    {
                        var minP = type.GetProperty("Minimum") ?? type.GetProperty("Min");
                        var maxP = type.GetProperty("Maximum") ?? type.GetProperty("Max");
                        if (minP != null && maxP != null)
                        {
                            return (Convert.ToSingle(minP.GetValue(attr)), Convert.ToSingle(maxP.GetValue(attr)));
                        }
                    }
                }
            }

            if (prop.Name.Contains("Intensity")) return (0, 80);
            if (prop.Name.Contains("Threshold")) return (0, 1);
            if (prop.Name.Contains("Range")) return (0, 1500);
            // Material scalars are 0..1 (default (0,10) made Roughness / Metallic sliders useless).
            if (prop.Info?.DeclaringType != null && typeof(Vivid3D.Draw.Material).IsAssignableFrom(prop.Info.DeclaringType)
                && prop.Name is "Metallic" or "Roughness" or "AO")
                return (0, 1);
            // Top-down overworld camera height (OverworldControls.CameraHeight) — default (0,10) clamped it.
            if (prop.Name.Contains("CameraHeight", StringComparison.OrdinalIgnoreCase)) return (0, 3000);
            if (prop.Name.Contains("MaxSteps") || prop.Name.Contains("StepCount")) return (1, 512);
            // HDR emissive factors (neon / lasers) — default (0,10) crushed overdrive edits.
            if (prop.Name.Contains("Emissive", StringComparison.OrdinalIgnoreCase)) return (0, 256);
            // GameItem projectile flight (m/s) — default (0,10) was too low for blaster bolts.
            if (prop.Name.Contains("ProjectileSpeed", StringComparison.OrdinalIgnoreCase)) return (0, 50);
            if (prop.Name.Contains("TraceScale", StringComparison.OrdinalIgnoreCase)
                || prop.Name.Contains("TraceResolution", StringComparison.OrdinalIgnoreCase))
                return (0.25f, 1f);
            return (0, 10);
        }

        private (float min, float max) GetPropertyRange(PropertyData prop)
        {
            var defaults = GetDefaultPropertyRange(prop);
            string key = GetPropertyRangeKey(prop);
            if (PropertyRangeOverrideStore.TryGetOverride(key, out float min, out float max))
                return (min, max);

            return defaults;
        }

        private void ShowPropertyRangePopup(PropertyData prop, UIControl anchor, Type propType)
        {
            if (OwnerUI == null)
                return;

            string key = GetPropertyRangeKey(prop);
            var defaultRange = GetDefaultPropertyRange(prop);
            var currentRange = GetPropertyRange(prop);
            bool hasOverride = PropertyRangeOverrideStore.HasOverride(key);
            string label = prop.Name;

            _activeRangePopup?.Close();
            _activeRangePopup = null;

            var popup = new IPropertyRangePopup(label, currentRange.min, currentRange.max, defaultRange.min, defaultRange.max, hasOverride);
            popup.OnClosed = () =>
            {
                if (_activeRangePopup == popup)
                    _activeRangePopup = null;
            };
            popup.OnApply = (min, max) =>
            {
                PropertyRangeOverrideStore.SetOverride(key, min, max);

                var currentVal = prop.GetValue(_target);
                if (currentVal != null)
                {
                    float f = Convert.ToSingle(currentVal);
                    float clamped = Math.Clamp(f, min, max);
                    if (Math.Abs(clamped - f) > 0.0001f)
                    {
                        object finalVal = propType == typeof(int) ? (object)(int)MathF.Round(clamped) : clamped;
                        WritePropertyToAllTargets(prop, finalVal);
                    }
                }

                RebuildUI();
            };
            popup.OnResetDefault = () =>
            {
                PropertyRangeOverrideStore.ClearOverride(key);
                popup.Close();
                RebuildUI();
            };

            Vector2 anchorPos = anchor.GetAbsolutePosition();
            popup.Position = anchorPos + new Vector2(0, anchor.Size.Y + 4);

            float maxX = OwnerUI.Size.X - popup.Size.X - 8;
            float maxY = OwnerUI.Size.Y - popup.Size.Y - 8;
            popup.Position = new Vector2(
                Math.Clamp(popup.Position.X, 8, Math.Max(8, maxX)),
                Math.Clamp(popup.Position.Y, 8, Math.Max(8, maxY)));

            _activeRangePopup = popup;
            OwnerUI.AddOverlay(popup);
        }
        
        private int CountModified(List<PropertyData> props)
        {
            int count = 0;
            for (int i = 0; i < props.Count; i++)
            {
                PropertyData prop = props[i];
                var display = GetDisplayValue(prop);
                if (display.IsMixed || display.Value == null)
                    continue;
                object? targetObj = prop.TargetObject ?? _target;
                if (targetObj != null
                    && _defaultValues.TryGetValue((targetObj, prop.Name), out var def)
                    && !Equals(display.Value, def))
                    count++;
            }
            return count;
        }

        private void ResetValue(PropertyData prop)
        {
            var targetObj = prop.TargetObject ?? _target;
            if (targetObj == null) return;
            if (_defaultValues.TryGetValue((targetObj, prop.Name), out var def))
            {
                var current = prop.GetValue(_target);
                CaptureMultiEditBaselines(prop);
                if (ShouldCommitPropertyChange(prop, current, def))
                {
                    if (prop.Info != null)
                        PushPropertyChange(prop, targetObj, current, def, null, primaryAlreadyApplied: false);
                    else
                        WritePropertyToAllTargets(prop, def);
                    RebuildUI();
                }
                else
                {
                    ClearMultiEditBaselines();
                }
            }
        }

        public IPropertiesEditor()
        {
            _rootContainer = new IVBox { Padding = new Vector4(0), Interval = 0, AutoSizeChildren = false };
            AddChild(_rootContainer);

            // Mode selector — Full Module (everything) vs Script Mode (RL + interactions)
            _modeBar = new IHBox
            {
                Size = new Vector2(250, ModeBarHeight),
                Padding = new Vector4(10, 4, 10, 2),
                Interval = 6,
                AutoSizeChildren = false
            };
            _btnFullModule = CreateModeButton(GameUI.L("Full Module"), PropertiesViewMode.FullModule);
            _btnScriptMode = CreateModeButton(GameUI.L("Script Mode"), PropertiesViewMode.ScriptMode);
            _modeBar.AddChild(_btnFullModule);
            _modeBar.AddChild(_btnScriptMode);
            _rootContainer.AddChild(_modeBar);
            SyncModeButtons();

            // Search Bar Area
            _searchArea = new IHBox { Size = new Vector2(250, SearchBarHeight), Padding = new Vector4(10, 5, 10, 5), Interval = 5, AutoSizeChildren = false };
            _searchBar = new TextInput { Placeholder = "Search Properties...", Size = new Vector2(230, 28), TextScale = 0.72f };
            _searchBar.OnTextChanged = (text) => {
                _searchFilter = text.ToLower();
                RebuildUI();
            };
            _searchBar.Tooltip = GameUI.L("Filter by property or category · Esc clears");
            _searchBar.OnUpdateAction = (_) =>
            {
                if (_searchBar.IsFocused && GameInput.IsKeyPressed(Keys.Escape) && !string.IsNullOrEmpty(_searchBar.Text))
                {
                    _searchBar.Text = "";
                    _searchFilter = "";
                    RebuildUI();
                }
            };
            _searchArea.AddChild(_searchBar);
            _rootContainer.AddChild(_searchArea);

            _targetBanner = new TargetIdentityBanner
            {
                Size = new Vector2(250, TargetBannerHeight),
                CanFocus = false
            };
            _targetBanner.OnToggleLock = () =>
            {
                ToggleSubjectLock?.Invoke();
                _bannerCaptionCached = null;
                RefreshTargetBanner();
            };
            _targetBanner.OnOpenParent = () => OpenSubjectParent?.Invoke();
            _rootContainer.AddChild(_targetBanner);

            _modifierActions = new IHBox
            {
                Size = new Vector2(250, ModifierActionsHeight),
                Interval = 8,
                AutoSizeChildren = false,
                IsVisible = false,
                Padding = new Vector4(10, 4, 10, 4)
            };
            _btnCancelModifier = new IButton
            {
                Text = CancelModifierCaption,
                Size = new Vector2(96, 28),
                TextScale = 0.75f,
                Color = new Vector4(0.22f, 0.22f, 0.26f, 1f),
                HoverColor = new Vector4(0.30f, 0.30f, 0.36f, 1f)
            };
            _btnCancelModifier.OnClick = () =>
            {
                if (ModifierCancelOverride != null)
                {
                    ModifierCancelOverride.Invoke();
                    return;
                }
                if (_target is NodeModifier mod)
                    mod.Cancel();
            };
            _btnApplyModifier = new IButton
            {
                Text = ApplyModifierCaption,
                Size = new Vector2(96, 28),
                TextScale = 0.75f,
                Color = new Vector4(0.20f, 0.42f, 0.78f, 1f),
                HoverColor = new Vector4(0.28f, 0.52f, 0.90f, 1f)
            };
            _btnApplyModifier.OnClick = () =>
            {
                if (ModifierApplyOverride != null)
                {
                    ModifierApplyOverride.Invoke();
                    return;
                }
                if (_target is NodeModifier mod)
                    mod.Apply();
            };
            _modifierActions.AddChild(_btnCancelModifier);
            _modifierActions.AddChild(_btnApplyModifier);
            _rootContainer.AddChild(_modifierActions);

            // Properties Area (Scrollable)
            _scroller = new IScrollContainer { AllowScrolling = true, Position = Vector2.Zero, FastSection = true };
            _propertiesContainer = new IVBox { Padding = new Vector4(5, 5, 5, 40), Interval = 0, AutoSizeChildren = false };
            _scroller.SetContent(_propertiesContainer);
            _scroller.AfterUpdateLayout = AlignPointerAnchor;
            _scroller.UserScrolled = () =>
            {
                if (!_aligningPointer)
                    _holdPointerAnchor = false;
            };
            _rootContainer.AddChild(_scroller);

            RefreshTargetBanner();
            UpdateModifierActionsVisibility();
        }

        private float ChromeHeight =>
            ModeBarHeight + SearchBarHeight + TargetBannerHeight
            + ((_modifierActions != null && _modifierActions.IsVisible) ? ModifierActionsHeight : 0f);

        private IButton CreateModeButton(string text, PropertiesViewMode mode)
        {
            var btn = new IButton
            {
                Text = text,
                Size = new Vector2(108, 26),
                TextScale = 0.72f,
                TintIcon = false,
                SelectionColor = new Vector4(0.22f, 0.48f, 0.82f, 1f),
                Color = new Vector4(0.18f, 0.18f, 0.22f, 1f),
                HoverColor = new Vector4(0.26f, 0.26f, 0.32f, 1f),
                Tooltip = mode == PropertiesViewMode.FullModule
                    ? GameUI.L("Show all module / node / component properties")
                    : GameUI.L("Show only script sections (RL GameNode / Component / Interaction + C# NodeInteractions)")
            };
            btn.OnClick = () => ViewMode = mode;
            return btn;
        }

        private void SyncModeButtons()
        {
            if (_btnFullModule == null || _btnScriptMode == null) return;
            _btnFullModule.IsSelected = s_viewMode == PropertiesViewMode.FullModule;
            _btnScriptMode.IsSelected = s_viewMode == PropertiesViewMode.ScriptMode;
        }

        public override float GetContentHeight()
        {
            return ChromeHeight;
        }

        /// <summary>Total height needed to show all property rows without scrolling.</summary>
        public float GetDesiredContentHeight()
        {
            _propertiesContainer.RecalculateLayout();
            return ChromeHeight + _propertiesContainer.GetContentHeight() + 8f;
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            if (_inUpdateLoop) return; // Prevent horizontal recursion
            _inUpdateLoop = true;
            try
            {
                base.OnUpdate(args);
                Vector2 rootSize = new Vector2(Size.X, Size.Y);
            if (rootSize.X > 0)
            {
                _rootContainer.Size = rootSize;
                float headerH = ChromeHeight;
                float halfW = Math.Max(80f, (rootSize.X - 20f - 6f) * 0.5f);
                if (_modeBar != null)
                {
                    _modeBar.Size = new Vector2(rootSize.X, ModeBarHeight);
                    if (_btnFullModule != null) _btnFullModule.Size = new Vector2(halfW, 26);
                    if (_btnScriptMode != null) _btnScriptMode.Size = new Vector2(halfW, 26);
                }
                if (_searchArea != null)
                {
                    _searchArea.Size = new Vector2(rootSize.X, SearchBarHeight);
                    _searchBar.Size = new Vector2(rootSize.X - 20, 26);
                }
                _targetBanner.Size = new Vector2(rootSize.X, TargetBannerHeight);
                if (_modifierActions != null)
                {
                    _modifierActions.Size = new Vector2(rootSize.X, ModifierActionsHeight);
                    if (_btnCancelModifier != null && _btnCancelModifier.Text != CancelModifierCaption)
                        _btnCancelModifier.Text = CancelModifierCaption;
                    if (_btnApplyModifier != null && _btnApplyModifier.Text != ApplyModifierCaption)
                        _btnApplyModifier.Text = ApplyModifierCaption;
                }
                _scroller.Size = new Vector2(rootSize.X, Math.Max(0f, rootSize.Y - headerH));
                if (_propertiesContainer.Size.X != rootSize.X)
                {
                    _propertiesContainer.Size = new Vector2(rootSize.X, _propertiesContainer.Size.Y);
                }
            }
            _rootContainer.Position = Vector2.Zero;

                // Keep banner text in sync (e.g. node rename without rebuild).
                RefreshTargetBanner();
                UpdateModifierActionsVisibility();
            
                // Sync from target to UI if UI is not focused
                if (_materialAssignCooldown > 0)
                    _materialAssignCooldown--;

                bool materialOnly = MaterialOnlyModeProvider?.Invoke() == true;
                if (materialOnly != _lastMaterialOnly)
                {
                    _lastMaterialOnly = materialOnly;
                    _needsRebuild = true;
                }

                SyncBoundProperties();

                if (_needsRebuild)
                {
                    _needsRebuild = false;
                    PerformRebuildUI();
                    _propertiesContainer.RecalculateLayout();
                }

                // Sync properties container height to its content for scroller.
                // Layout runs via IVBox dirty flag when children size/visibility change.
                float contentH = _propertiesContainer.GetContentHeight();
                if (_propertiesContainer.Size.X != Size.X || Math.Abs(_propertiesContainer.Size.Y - contentH) > 0.5f)
                {
                    _propertiesContainer.Size = new Vector2(Size.X, contentH);
                    _propertiesContainer.RecalculateLayout();
                    _scroller.UpdateLayout(); // Force immediate refresh of scroll range
                }
            }
            finally
            {
                _inUpdateLoop = false;
            }
        }

        private void UpdateModifierActionsVisibility()
        {
            if (_modifierActions == null)
                return;
            bool show = _target is NodeModifier;
            if (_modifierActions.IsVisible != show)
                _modifierActions.IsVisible = show;
        }

        private float GetVectorValue(object vector, int index)
        {
            if (vector is Vector2 v2) return index == 0 ? v2.X : v2.Y;
            if (vector is Vector3 v3) return index == 0 ? v3.X : (index == 1 ? v3.Y : v3.Z);
            if (vector is Vector4 v4) return index == 0 ? v4.X : (index == 1 ? v4.Y : (index == 2 ? v4.Z : v4.W));
            return 0;
        }

        private static void ApplyMixedDisplay(UIControl control, string diffLabel)
        {
            if (control is NumberInput num)
            {
                if (num.Text != diffLabel)
                    num.Text = diffLabel;
            }
            else if (control is TextInput text)
            {
                if (text.Text != diffLabel)
                    text.Text = diffLabel;
            }
            else if (control is TextLabel label)
            {
                if (label.Text != diffLabel)
                    label.Text = diffLabel;
            }
            else if (control is EnumSelector selector)
            {
                selector.ValueDisplayOverride = diffLabel;
            }
            else if (control is IToggleSwitch toggle)
            {
                toggle.StateTextOverride = diffLabel;
            }
            else if (control is ColorSwatch swatch)
            {
                swatch.Color = new Vector4(0.35f, 0.35f, 0.38f, 1f);
            }
            else if (control is IReferenceField refField)
            {
                refField.PlaceholderOverride = diffLabel;
            }
        }

        private static void ClearMixedDisplay(UIControl control)
        {
            if (control is EnumSelector selector)
                selector.ValueDisplayOverride = null;
            if (control is IToggleSwitch toggle)
                toggle.StateTextOverride = null;
            if (control is IReferenceField refField)
                refField.PlaceholderOverride = null;
        }

        /// <summary>
        /// Simple y test: is this binder's control within the scroll viewport (plus a margin)? Off-screen rows skip the
        /// per-frame value fetch/compare in <see cref="SyncBoundProperties"/>; they sync as they scroll into the margin.
        /// Unknown placement (control not under the properties container) counts as visible.
        /// </summary>
        private bool IsBinderNearViewport(PropertyBinder binder) => IsNearViewport(binder.Control);

        private bool IsNearViewport(UIControl control)
        {
            const float margin = 160f;
            float top = -_propertiesContainer.Position.Y - margin;
            float bottom = top + _scroller.Size.Y + margin * 2f;
            float y = 0f;
            UIControl? c = control;
            int guard = 0;
            while (c != null && c != _propertiesContainer && guard++ < 32)
            {
                if (!c.IsVisible) return false; // collapsed section body or hidden row
                y += c.Position.Y;
                c = c.Parent as UIControl;
            }
            if (c != _propertiesContainer)
                return true;
            return y + control.Size.Y >= top && y <= bottom;
        }

        private void SyncBoundProperties()
        {
            if (_needsRebuild) return;
            if (_target == null && (_manualProperties == null || _manualProperties.Count == 0)) return;

            string diffLabel = MixedValueLabel;
            PropertyData? prevProp = null; DisplayValue prevDisplay = default;
            var binders = _binders;
            for (int i = 0; i < binders.Count; i++)
            {
                var binder = binders[i];
                if (UIControl.FastGuiEnabled && !IsBinderNearViewport(binder)) continue;
                // Vector rows have one binder per component: fetch the property once per frame, not once per component.
                DisplayValue display;
                if (ReferenceEquals(binder.Property, prevProp)) display = prevDisplay;
                else { display = GetDisplayValue(binder.Property); prevProp = binder.Property; prevDisplay = display; }
                object? val = display.Value;
                bool isMixed = display.IsMixed;
                if (binder.VectorIndex >= 0 && !isMixed)
                    isMixed = IsVectorComponentMixed(binder.Property, binder.VectorIndex);

                // Skip UI writes when the displayed value has not changed since last sync.
                if (binder.HasLastSynced
                    && binder.LastSyncedMixed == isMixed
                    && ValuesEqual(binder.LastSyncedValue, val)
                    && GameUI.MouseLockedControl != binder.Slider
                    && !IsControlOrChildrenFocused(binder.Control))
                {
                    continue;
                }
                binder.LastSyncedValue = val;
                binder.LastSyncedMixed = isMixed;
                binder.HasLastSynced = true;

                bool keepMaterialPreview = binder.Control is AssetPreviewControl matPreview
                    && binder.Property.Name == "Material"
                    && (matPreview.IgnoreSyncFrames > 0 || _materialAssignCooldown > 0);
                if (val == null && !keepMaterialPreview && !isMixed) continue;

                // Update Slider if present and not being dragged
                if (binder.Slider != null && GameUI.MouseLockedControl != binder.Slider && !isMixed && val != null)
                {
                    var range = GetPropertyRange(binder.Property);
                    float span = range.max - range.min;
                    if (span > 1e-6f)
                    {
                        float fVal = (float)Convert.ChangeType(binder.VectorIndex >= 0 ? GetVectorValue(val, binder.VectorIndex) : val, typeof(float));
                        binder.Slider.Value = Math.Clamp((fVal - range.min) / span, 0, 1);
                        binder.Slider.FillOrigin = range.min < 0f && range.max > 0f
                            ? -range.min / span
                            : null;
                    }
                }

                // Update Modified Indicator (Always, even if focused)
                if (binder.Background != null)
                {
                    var targetObj = binder.Property.TargetObject ?? _target;
                    bool isModified = !isMixed && targetObj != null && val != null
                        && _defaultValues.TryGetValue((targetObj, binder.Property.Name), out var def) && !Equals(val, def);
                    if (binder.Background.IsModified != isModified) binder.Background.IsModified = isModified;
                }

                // Skip if current control or its parents are focused (to avoid interrupting typing)
                if (IsControlOrChildrenFocused(binder.Control)) continue;

                if (isMixed)
                {
                    ApplyMixedDisplay(binder.Control, diffLabel);
                    continue;
                }

                ClearMixedDisplay(binder.Control);

                if (binder.Control is NumberInput numInput)
                {
                    var culture = System.Globalization.CultureInfo.InvariantCulture;
                    double dVal = 0;
                    if (binder.VectorIndex == -1)
                        dVal = Convert.ToDouble(val, culture);
                    else
                        dVal = GetVectorValue(val!, binder.VectorIndex);

                    numInput.SetValue(dVal, notify: false);
                }
                else if (binder.Control is TextInput input)
                {
                    string newVal = "";
                    var culture = System.Globalization.CultureInfo.InvariantCulture;
                    if (binder.VectorIndex == -1) newVal = Convert.ToString(val, culture) ?? "";
                    else if (val is Vector2 v2) newVal = (binder.VectorIndex == 0 ? v2.X : v2.Y).ToString(culture);
                    else if (val is Vector3 v3) newVal = (binder.VectorIndex == 0 ? v3.X : binder.VectorIndex == 1 ? v3.Y : v3.Z).ToString(culture);
                    else if (val is Vector4 v4) newVal = (binder.VectorIndex == 0 ? v4.X : binder.VectorIndex == 1 ? v4.Y : binder.VectorIndex == 2 ? v4.Z : v4.W).ToString(culture);

                    if (!input.IsFocused && newVal.IndexOfAny(new[] { '/', '\\' }) >= 0)
                    {
                        string file = System.IO.Path.GetFileName(newVal);
                        if (!string.IsNullOrEmpty(file))
                            newVal = file;
                    }
                    if (input.Text != newVal) input.Text = newVal;
                }
                else if (binder.Control is ITextEditor textEditor)
                {
                    string newVal = Convert.ToString(val, System.Globalization.CultureInfo.InvariantCulture) ?? "";
                    if (textEditor.FullText != newVal && !textEditor.IsFocused)
                        textEditor.FullText = newVal;
                }
                else if (binder.Control is INodeReferenceField nodeField)
                {
                    GraphNode? expected = val as GraphNode;
                    if (expected == null && val is string nodeName && !string.IsNullOrWhiteSpace(nodeName))
                        expected = CurrentScene.FindNodeByName(nodeName);

                    if (!ReferenceEquals(nodeField.Value, expected))
                    {
                        var cb = nodeField.OnValueChanged;
                        nodeField.OnValueChanged = null;
                        nodeField.Value = expected;
                        nodeField.OnValueChanged = cb;
                    }
                }
                else if (binder.Control is IClassReferenceField classField)
                {
                    Type? expected = null;
                    if (val is string className && !string.IsNullOrWhiteSpace(className))
                        expected = ScriptManager.Instance?.GetScriptType(className);

                    bool same = (classField.Value == null && expected == null)
                        || (classField.Value != null && expected != null
                            && string.Equals(classField.Value.Name, expected.Name, StringComparison.Ordinal));
                    if (!same)
                    {
                        var cb = classField.OnValueChanged;
                        classField.OnValueChanged = null;
                        classField.Value = expected;
                        classField.OnValueChanged = cb;
                    }
                }
                else if (binder.Control is TextLabel label)
                {
                    string displayText = "Null";
                    if (val != null)
                    {
                        if (val is GraphNode node)
                        {
                            displayText = node.Name ?? "Unnamed Node";
                        }
                        else if (val is NodeComponent comp)
                        {
                            string ownerName = comp.Owner?.Name ?? "Unowned";
                            string compName = !string.IsNullOrEmpty(comp.Name) && comp.Name != "Component" && comp.Name != "Object"
                                ? comp.Name
                                : comp.GetType().Name;
                            displayText = $"{ownerName} / {compName}";
                        }
                        else if (val is NodeInteraction nix)
                        {
                            string ownerName = nix.Node?.Name ?? "Unowned";
                            string ixName = !string.IsNullOrEmpty(nix.Name) && nix.Name != "Interaction" && nix.Name != "Object"
                                ? nix.Name
                                : nix.GetType().Name;
                            displayText = $"{ownerName} / {ixName}";
                        }
                        else
                        {
                            var nameProp = val.GetType().GetProperty("Name");
                            if (nameProp != null)
                            {
                                displayText = nameProp.GetValue(val)?.ToString() ?? "Unnamed";
                            }
                            else
                            {
                                displayText = val.ToString() ?? "Null";
                            }
                        }
                    }
                    else if (binder.Property.PropertyType != null &&
                             (typeof(NodeComponent).IsAssignableFrom(binder.Property.PropertyType)
                              || typeof(NodeInteraction).IsAssignableFrom(binder.Property.PropertyType)
                              || typeof(GraphNode).IsAssignableFrom(binder.Property.PropertyType)))
                    {
                        displayText = binder.Property.PropertyType != null
                            ? $"Drop a scene node with a {binder.Property.PropertyType.Name}"
                            : "Drop a scene node";
                        // Prefer the shorter placeholder used at creation for GraphNode slots.
                        if (typeof(GraphNode).IsAssignableFrom(binder.Property.PropertyType!))
                            displayText = $"Drop a {binder.Property.PropertyType!.Name}";
                    }
                    if (label.Text != displayText) label.Text = displayText;
                }
                else if (binder.Control is IToggleSwitch toggle)
                {
                    if (val is bool b && toggle.IsOn != b)
                        toggle.SetIsOn(b, animate: false);
                }
                else if (binder.Control is ICheckbox check)
                {
                    if (val is bool b && check.IsChecked != b) check.IsChecked = b;
                }
                else if (binder.Control is EnumSelector selector)
                {
                    if (val != null && !Equals(selector.SelectedValue, val))
                        selector.SelectedValue = val;
                }
                else if (binder.Control is ColorSwatch swatch)
                {
                    Vector4 colorVal = (val is Vector3 v3) ? new Vector4(v3, 1.0f) : (Vector4)val;
                    if (swatch.Color != colorVal) swatch.Color = colorVal;
                }
                else if (binder.Control is AssetPreviewControl preview)
                {
                    if (preview.IgnoreSyncFrames > 0)
                    {
                        preview.IgnoreSyncFrames--;
                        continue;
                    }

                    if (preview.TypeIconOverride != null)
                    {
                        bool assigned = val != null;
                        if (preview.TypeIconAssigned != assigned)
                            preview.TypeIconAssigned = assigned;
                        continue;
                    }

                    if (val is Tex2D tex)
                    {
                        if (preview.Texture != tex) preview.Texture = tex;
                    }
                    else if (val is Vivid3D.Draw.Material mat)
                    {
                        string expectedPath = Vivid3D.Core.ResourceManager.NormalizePath(mat.FilePath ?? mat.Name ?? "");
                        string previewPath = Vivid3D.Core.ResourceManager.NormalizePath(preview.AssetPath);
                        if (!string.Equals(previewPath, expectedPath, StringComparison.OrdinalIgnoreCase))
                        {
                            preview.AssetPath = expectedPath;
                            preview.Texture = null;
                        }
                    }
                    else if (val is string str)
                    {
                        if (preview.AssetPath != str)
                        {
                            preview.AssetPath = str;
                            preview.Texture = null;
                        }
                    }
                    else if (val == null)
                    {
                        if (preview.AssetPath != "" || preview.Texture != null)
                        {
                            preview.AssetPath = "";
                            preview.Texture = null;
                        }
                    }
                }
            }
        }

        private bool IsControlOrChildrenFocused(UIControl control)
        {
            UIControl? focused = GameUI.FocusedControl;
            if (focused == null) return false;
            UIControl? curr = focused;
            while (curr != null)
            {
                if (curr == control) return true;
                curr = curr.Parent;
            }
            return false;
        }

        public void RebuildUI()
        {
            // Never rebuild mid-drop / mid-ProcessInput — destroys hit targets and makes DnD flaky.
            if (_inUpdateLoop || GameUI.DragData != null || _isRebuilding)
            {
                _needsRebuild = true;
                return;
            }
            PerformRebuildUI();
        }

        private static string GetPropertyVisibilityKey(object owner, string propertyName) =>
            $"{owner.GetType().FullName}:{owner.GetHashCode()}:{propertyName}";

        /// <summary>
        /// GetProperties can return both a hidden base property and the derived one
        /// (e.g. IWindow.BackgroundColor vs UIControl.BackgroundColor). Always bind the
        /// most-derived so the editor edits the color that is actually drawn.
        /// </summary>
        private static List<PropertyInfo> SelectMostDerivedProperties(Type type)
        {
            return type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .GroupBy(p => p.Name, StringComparer.Ordinal)
                .Select(g => g.OrderBy(p => InheritanceDistance(type, p.DeclaringType)).First())
                .ToList();
        }

        private static int InheritanceDistance(Type owner, Type? declaring)
        {
            int d = 0;
            for (Type? t = owner; t != null; t = t.BaseType, d++)
            {
                if (t == declaring)
                    return d;
            }
            return int.MaxValue;
        }

        private static readonly HashSet<string> GuiDesignerHiddenProperties = new(StringComparer.Ordinal)
        {
            "Direction",
            "IsActive",
            "TooltipShortcut",
        };

        private bool ShouldListInspectedProperty(PropertyInfo prop)
        {
            if (_target is UIControl && GuiDesignerHiddenProperties.Contains(prop.Name))
                return false;
            return true;
        }

        private HashSet<string> GetVisiblePropertyKeys()
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            if (_target == null && (_manualProperties == null || _manualProperties.Count == 0))
                return keys;

            if (_target != null)
            {
                var type = _target.GetType();
                var props = SelectMostDerivedProperties(type);
                bool typeHasShowInEditor = props.Any(p => Attribute.IsDefined(p, typeof(ShowInEditorAttribute)));

                foreach (var prop in props)
                {
                    if (!prop.CanRead) continue;
                    if (!ShouldListInspectedProperty(prop)) continue;
                    if (typeHasShowInEditor && !Attribute.IsDefined(prop, typeof(ShowInEditorAttribute)) && !Attribute.IsDefined(prop, typeof(UserPropertyAttribute))) continue;
                    var browsableAttr = prop.GetCustomAttribute<System.ComponentModel.BrowsableAttribute>();
                    if (browsableAttr != null && !browsableAttr.Browsable) continue;
                    if (_target is IDynamicProperties dp && !dp.IsPropertyVisible(prop.Name)) continue;
                    if (Attribute.IsDefined(prop, typeof(HideInEditorAttribute))) continue;
                    if (!MatchesSearch(prop.Name, InferRootCategory(prop), SearchCategoryOf(prop))) continue;

                    keys.Add(GetPropertyVisibilityKey(_target, prop.Name));
                }

                if (_target is GraphNode gn)
                {
                    foreach (var comp in gn.Components)
                    {
                        var compType = comp.GetType();
                        var compProps = compType.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                            .GroupBy(p => p.Name)
                            .Select(g => g.First())
                            .ToList();
                        // Only ShowInEditor declared on NodeComponent+ counts. GameObject/UIControl
                        // also use ShowInEditor — treating those as "opt-in mode" hid AssetPath etc.
                        bool compTypeHasShowInEditor = compProps.Any(p =>
                            Attribute.IsDefined(p, typeof(ShowInEditorAttribute))
                            && p.DeclaringType != null
                            && typeof(NodeComponent).IsAssignableFrom(p.DeclaringType));

                        foreach (var prop in compProps)
                        {
                            if (!prop.CanRead) continue;
                            var browsableAttr = prop.GetCustomAttribute<System.ComponentModel.BrowsableAttribute>();
                            if (browsableAttr != null && !browsableAttr.Browsable) continue;
                            if (Attribute.IsDefined(prop, typeof(HideInEditorAttribute))) continue;
                            if (prop.DeclaringType == typeof(GameObject)) continue;
                            if (prop.DeclaringType == typeof(NodeComponent) && !Attribute.IsDefined(prop, typeof(ShowInEditorAttribute))) continue;
                            if (compTypeHasShowInEditor && !Attribute.IsDefined(prop, typeof(ShowInEditorAttribute)) && !Attribute.IsDefined(prop, typeof(UserPropertyAttribute))) continue;
                            if (comp is IDynamicProperties compDynamic && !compDynamic.IsPropertyVisible(prop.Name)) continue;
                            if (!MatchesSearch(prop.Name, SearchCategoryOf(prop), compType.Name, comp.Name)) continue;

                            keys.Add(GetPropertyVisibilityKey(comp, prop.Name));
                        }
                    }
                }

                var ixNode = ResolveNodeForInteractions(_target);
                if (ixNode != null)
                {
                    foreach (var interaction in ixNode.Interactions)
                    {
                        foreach (var prop in GetInteractionEditorProperties(interaction))
                        {
                            if (!MatchesSearch(prop.Name, SearchCategoryOf(prop), interaction.GetType().Name, interaction.Name)) continue;
                            keys.Add(GetPropertyVisibilityKey(interaction, prop.Name));
                        }
                    }
                }
            }
            else if (_manualProperties != null)
            {
                foreach (var prop in _manualProperties)
                {
                    if (!MatchesSearch(prop.Name, SearchCategoryOf(prop))) continue;
                    keys.Add($"manual:{prop.Name}");
                }
            }

            return keys;
        }

        private bool UsesDynamicPropertyVisibility()
        {
            if (_target is IDynamicProperties)
                return true;
            if (_target is GraphNode gn)
            {
                foreach (var comp in gn.Components)
                {
                    if (comp is IDynamicProperties)
                        return true;
                }
            }

            var ixNode = ResolveNodeForInteractions(_target);
            if (ixNode != null)
            {
                foreach (var interaction in ixNode.Interactions)
                {
                    if (interaction is IDynamicProperties)
                        return true;
                }
            }
            return false;
        }

        private void RebuildIfDynamicVisibilityChanged(HashSet<string> beforeKeys, UIControl source)
        {
            if (!beforeKeys.SetEquals(GetVisiblePropertyKeys()))
            {
                _anchorPointerOnNextRebuild = true;
                _anchorSource = source;
                RebuildUI();
            }
        }

        private void PerformRebuildUI()
        {
            if (_isRebuilding) return;
            _isRebuilding = true;

            try
            {
                bool anchorPointer = _anchorPointerOnNextRebuild;
                _anchorPointerOnNextRebuild = false;
                ScrollAnchor? pointerAnchor = anchorPointer ? TryCapturePointerAnchor() : null;

                // --- FOCUS PRESERVATION ---
                PropertyBinder? focusedBinder = null;
                UIControl? focused = GameUI.FocusedControl;
                if (focused != null)
                {
                    focusedBinder = _binders.Find(b => b.Control == focused || b.Control.Children.Contains(focused));
                }
                string? focusedPropName = focusedBinder?.Property.Name;
                int focusedVectorIndex = focusedBinder?.VectorIndex ?? -1;
                int focusedCursorPos = (focused as TextInput)?.CursorPos ?? 0;
                int focusedSelectionStart = (focused as TextInput)?.SelectionStart ?? 0;
                string? focusedText = (focused as TextInput)?.Text;

            if (_target == null && (_manualProperties == null || _manualProperties.Count == 0)) 
            {
                _propertiesContainer.ReplaceChildren(new List<UIControl>());
                _binders.Clear();
                RefreshTargetBanner();
                return;
            }

            if (_propertiesContainer.Size.X <= 0) _propertiesContainer.Size = new Vector2(500, 500);

            // --- SCROLL PRESERVATION ---
            var scroller = FindParentScroller();
            float savedScroll = scroller?.Scroller.Value ?? 0;

            var newChildren = new List<UIControl>();
            var newBinders = new List<PropertyBinder>();

            // --- PROPERTY DISCOVERY & GROUPING ---
            var categories = new Dictionary<string, List<PropertyData>>();
            var preferredOrder = new List<string> { "Particle FX Control", "Transform", "Timeline", "Keyframe Data", "General", "Node", "State", "Transition", "Machine", "Events", "Actions", "Emission", "Movement", "Particle", "Color", "Size", "Appearance", "Interaction" };

            if (_target != null)
            {
                var type = _target.GetType();
                var props = SelectMostDerivedProperties(type);

                bool typeHasShowInEditor = props.Any(p => Attribute.IsDefined(p, typeof(ShowInEditorAttribute)));

                foreach (var prop in props)
                {
                    if (!prop.CanRead) continue;
                    if (!ShouldListInspectedProperty(prop)) continue;
                    if (typeHasShowInEditor && !Attribute.IsDefined(prop, typeof(ShowInEditorAttribute)) && !Attribute.IsDefined(prop, typeof(UserPropertyAttribute))) continue;
                    var browsableAttr = prop.GetCustomAttribute<System.ComponentModel.BrowsableAttribute>();
                    if (browsableAttr != null && !browsableAttr.Browsable) continue;
                    if (_target is IDynamicProperties dp && !dp.IsPropertyVisible(prop.Name)) continue;
                    if (Attribute.IsDefined(prop, typeof(HideInEditorAttribute))) continue;
                    if (IsHiddenGraphPinList(prop)) continue;

                    string catName = InferRootCategory(prop, _target);
                    if (!MatchesSearch(prop.Name, catName, SearchCategoryOf(prop))) continue;

                    var data = new PropertyData { Name = prop.Name, Info = prop, PropertyType = prop.PropertyType, Category = catName };

                    if (!categories.ContainsKey(catName)) categories[catName] = new List<PropertyData>();
                    categories[catName].Add(data);
                }

                // Multi-edit: only shared root properties (skip components / interactions).
                if (_target is GraphNode gn && _extraTargets.Count == 0)
                {
                    foreach (var comp in gn.Components)
                    {
                        var compType = comp.GetType();
                        var compProps = compType.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                            .GroupBy(p => p.Name)
                            .Select(g => g.First())
                            .ToList();

                        // Only ShowInEditor on NodeComponent+ — not GameObject.Name/IsActive etc.
                        bool compTypeHasShowInEditor = compProps.Any(p =>
                            Attribute.IsDefined(p, typeof(ShowInEditorAttribute))
                            && p.DeclaringType != null
                            && typeof(NodeComponent).IsAssignableFrom(p.DeclaringType));

                        string compHeaderName = $"[Component] {compType.Name}";
                        if (comp is RlGameComponent rlCompHdr)
                        {
                            string rlName = !string.IsNullOrEmpty(rlCompHdr.ClassName)
                                ? rlCompHdr.ClassName
                                : (string.IsNullOrEmpty(rlCompHdr.Name) ? "RlGameComponent" : rlCompHdr.Name);
                            compHeaderName = $"[RL Component] {rlName}";
                        }
                        else if (comp.Name != "Component" && comp.Name != "Object" && !string.IsNullOrEmpty(comp.Name))
                        {
                            compHeaderName = $"[Component] {compType.Name} ({comp.Name})";
                        }

                        var compKeys = new HashSet<string>();
                        foreach (var prop in compProps)
                        {
                            if (!prop.CanRead) continue;
                            var browsableAttr = prop.GetCustomAttribute<System.ComponentModel.BrowsableAttribute>();
                            if (browsableAttr != null && !browsableAttr.Browsable) continue;
                            if (Attribute.IsDefined(prop, typeof(HideInEditorAttribute))) continue;
                            if (prop.DeclaringType == typeof(GameObject)) continue; // skip GameObject base properties
                            if (prop.DeclaringType == typeof(NodeComponent) && !Attribute.IsDefined(prop, typeof(ShowInEditorAttribute))) continue;
                            if (compTypeHasShowInEditor && !Attribute.IsDefined(prop, typeof(ShowInEditorAttribute)) && !Attribute.IsDefined(prop, typeof(UserPropertyAttribute))) continue;
                            if (comp is IDynamicProperties compDynamic && !compDynamic.IsPropertyVisible(prop.Name)) continue;

                            string catName = compHeaderName;
                            var catAttr = prop.GetCustomAttribute<System.ComponentModel.CategoryAttribute>();
                            if (catAttr != null && !string.IsNullOrEmpty(catAttr.Category))
                                catName = $"{compHeaderName} — {catAttr.Category}";
                            if (!MatchesSearch(prop.Name, catName, SearchCategoryOf(prop), compType.Name, comp.Name, compHeaderName)) continue;

                            var data = new PropertyData 
                            { 
                                Name = prop.Name, 
                                Info = prop, 
                                PropertyType = prop.PropertyType,
                                TargetObject = comp,
                            };

                            data.Category = catName;

                            if (!categories.ContainsKey(catName)) categories[catName] = new List<PropertyData>();
                            categories[catName].Add(data);
                            compKeys.Add(catName);
                        }
                        // A component with a single category needs no "Component — Category" sub-header: use the component header alone.
                        if (compKeys.Count == 1 && compKeys.First() != compHeaderName && !categories.ContainsKey(compHeaderName)
                            && categories.Remove(compKeys.First(), out var onlyList))
                        {
                            foreach (var d in onlyList) d.Category = compHeaderName;
                            categories[compHeaderName] = onlyList;
                        }
                    }
                }

                if (_extraTargets.Count == 0)
                    PruneIrrelevantNodeCategories(categories);

                var ixOwner = ResolveNodeForInteractions(_target);
                if (ixOwner != null && _extraTargets.Count == 0)
                    AppendInteractionCategories(ixOwner, categories);

                if (_extraTargets.Count == 0)
                {
                    AppendResonanceScriptCategories(categories);
                    AppendMaterialCategories(categories);
                }

                // Material select mode (editor-provided): a node with materials shows only its material sections.
                if (MaterialOnlyModeProvider?.Invoke() == true && _target is GraphNode
                    && categories.Keys.Any(k => k.StartsWith(MaterialCategoryPrefix, StringComparison.Ordinal)))
                {
                    foreach (var key in categories.Keys.ToList())
                        if (!key.StartsWith(MaterialCategoryPrefix, StringComparison.Ordinal))
                            categories.Remove(key);
                }

                if (_extraTargets.Count > 0)
                {
                    foreach (var cat in categories.Keys.ToList())
                    {
                        categories[cat] = categories[cat].Where(IsSharedAcrossExtraTargets).ToList();
                        if (categories[cat].Count == 0)
                            categories.Remove(cat);
                    }
                }
            }
            else if (_manualProperties != null)
            {
                foreach (var prop in _manualProperties)
                {
                    if (!MatchesSearch(prop.Name, SearchCategoryOf(prop))) continue;

                    var data = new PropertyData 
                    { 
                        Name = prop.Name, 
                        Category = prop.Category, 
                        Description = prop.Description, 
                        PropertyType = prop.PropertyType,
                        Getter = prop.Getter,
                        Setter = prop.Setter,
                        Range = prop.Range
                    };

                    string catName = data.Category;
                    if (!categories.ContainsKey(catName)) categories[catName] = new List<PropertyData>();
                    categories[catName].Add(data);
                }
            }

            if (s_viewMode == PropertiesViewMode.ScriptMode)
                FilterCategoriesForScriptMode(categories);

            // --- RENDER CATEGORIES ---
            var sortedCategoryNames = categories.Keys.ToList();
            sortedCategoryNames.Sort((a, b) => {
                bool isRlA = a.StartsWith("[RL ", StringComparison.Ordinal);
                bool isRlB = b.StartsWith("[RL ", StringComparison.Ordinal);
                bool isCompA = a.StartsWith("[Component]");
                bool isCompB = b.StartsWith("[Component]");
                bool isIxA = a.StartsWith("[Interaction]") || string.Equals(a, "Interaction", StringComparison.OrdinalIgnoreCase);
                bool isIxB = b.StartsWith("[Interaction]") || string.Equals(b, "Interaction", StringComparison.OrdinalIgnoreCase);
                // Script mode order: RL hosts → interactions → remaining; full mode keeps prior groups.
                bool isMatA = a.StartsWith(MaterialCategoryPrefix, StringComparison.Ordinal);
                bool isMatB = b.StartsWith(MaterialCategoryPrefix, StringComparison.Ordinal);
                int groupA = isRlA ? 0 : isIxA ? 1 : isCompA ? 2 : isMatA ? 4 : 3;
                int groupB = isRlB ? 0 : isIxB ? 1 : isCompB ? 2 : isMatB ? 4 : 3;
                if (groupA != groupB) return groupA.CompareTo(groupB);

                int idxA = preferredOrder.IndexOf(a);
                int idxB = preferredOrder.IndexOf(b);
                if (idxA != -1 && idxB != -1) return idxA.CompareTo(idxB);
                if (idxA != -1) return -1;
                if (idxB != -1) return 1;
                return a.CompareTo(b);
            });

            // Pinned (favourites) card on top; rows also stay in their home category.
            var pinnedProps = categories.Values.SelectMany(l => l).Where(PropertyIsPinned).ToList();
            if (pinnedProps.Count > 0)
            {
                categories[PinnedCategoryName] = pinnedProps;
                sortedCategoryNames.Insert(0, PinnedCategoryName);
                if (!_categoryExpanded.ContainsKey(PinnedCategoryName))
                    _categoryExpanded[PinnedCategoryName] = true;
            }

            string? groupTitle = GroupTitle;
            if (string.IsNullOrWhiteSpace(groupTitle) && _target is PostProcess postGroup)
                groupTitle = postGroup.Name;
            bool grouped = !string.IsNullOrWhiteSpace(groupTitle);
            bool groupEmitted = false;
            foreach (var catName in sortedCategoryNames)
                EnsureCategoryExpansionDefault(catName, sortedCategoryNames.Count);
            ComputeSharedLabelColumn(categories, sortedCategoryNames);

            foreach (var catName in sortedCategoryNames)
            {
                if (!string.IsNullOrEmpty(CategoryFilter)
                    && !string.Equals(catName, CategoryFilter, StringComparison.OrdinalIgnoreCase))
                    continue;

                var propsInCat = categories[catName];
                float w = _propertiesContainer.Size.X - 10;
                if (newChildren.Count > 0)
                {
                    newChildren.Add(new UIControl { Size = new Vector2(w, GameUI.CurrentTheme.FlatChrome ? 10 : 5), CanFocus = false, IsEnabled = false });
                }

                EnsureCategoryExpansionDefault(catName, sortedCategoryNames.Count);

                if (grouped && !groupEmitted)
                {
                    newChildren.Add(new PropertyGroupHeader
                    {
                        Title = GameUI.L(groupTitle!),
                        Size = new Vector2(w, 32f)
                    });
                    groupEmitted = true;
                }

                var section = new PropertyCategorySection(
                    GameUI.L(catName),
                    w,
                    _categoryExpanded[catName],
                    expanded =>
                    {
                        _categoryExpanded[catName] = expanded;
                    });
                if (grouped)
                    section.Header.LabelIndent = 14f;
                section.Header.PropertyCount = propsInCat.Count;
                section.Header.ModifiedCount = CountModified(propsInCat);
                section.Header.OnSetAll = SetAllCategoriesExpanded;
                section.CategoryKey = catName;
                section.NearViewport = IsNearViewport;
                newChildren.Add(section);

                foreach (var prop in propsInCat)
                {
                    AddPropertyRow(prop, section.Content, newBinders);
                }

                section.InitializeLayout(w);
            }

            // --- SWAP ---
            _binders = newBinders;
            _propertiesContainer.ReplaceChildren(newChildren);
            RefreshTargetBanner();

            // --- RESTORE SCROLL ---
            if (scroller != null)
            {
                // Force an immediate layout update so the scroller knows the new content height
                // before we try to restore the value. Otherwise it might clamp to 0.
                _propertiesContainer.RecalculateLayout();
                
                scroller.UpdateLayout(); 
                scroller.Scroller.Value = savedScroll;
                scroller.UpdateLayout(); 
            }

            if (pointerAnchor is ScrollAnchor anchor)
            {
                _pointerAnchor = anchor;
                _holdPointerAnchor = true;
                _anchorStablePasses = 0;
                FlushPropertyLayout();
                _scroller.UpdateLayout();
            }
            else
            {
                _holdPointerAnchor = false;
                _pointerAnchor = null;
            }

            // --- RESTORE FOCUS ---
            if (focusedPropName != null)
            {
                var newBinder = _binders.Find(b => b.Property.Name == focusedPropName && b.VectorIndex == focusedVectorIndex);
                if (newBinder != null)
                {
                    // If it's a vector input, the actual focusable control is inside an IHBox
                    UIControl targetFocus = newBinder.Control;
                    if (targetFocus is IHBox box && box.Children.Count >= 2 && box.Children[1] is NumberInput)
                    {
                        targetFocus = box.Children[1];
                    }

                    if (targetFocus is TextInput ti)
                    {
                        ti.Focus();
                        if (focusedText != null) ti.Text = focusedText;
                        ti.CursorPos = focusedCursorPos;
                        ti.SelectionStart = focusedSelectionStart;
                    }
                }
            }
        }
        finally
        {
            _isRebuilding = false;
        }
    }

        private enum ScrollAnchorKind { Property, Category, List }

        private readonly struct ScrollAnchor
        {
            public ScrollAnchorKind Kind { get; init; }
            public string? PropName { get; init; }
            public int VectorIndex { get; init; }
            public object? Target { get; init; }
            public string? CategoryKey { get; init; }
            public string? Title { get; init; }
            public float AbsY { get; init; }
            public float ContentY { get; init; }
        }

        /// <summary>
        /// The control that fired the change. Hit-testing the cursor picks a neighbor when
        /// rows overlap or the toggle does not fill its row, so the source control wins.
        /// </summary>
        private ScrollAnchor? TryCapturePointerAnchor()
        {
            UIControl? origin = _anchorSource;
            _anchorSource = null;
            if (origin == null)
            {
                Vector2 mouse = OwnerUI != null ? OwnerUI.LocalMousePosition : GameInput.MousePosition;
                origin = HitDeepest(_propertiesContainer, mouse);
            }
            if (origin == null)
                return null;

            for (UIControl? n = origin; n != null && !ReferenceEquals(n, _propertiesContainer); n = n.Parent)
            {
                PropertyBinder? binder = _binders.Find(b => ReferenceEquals(b.Control, n));
                if (binder != null)
                {
                    return new ScrollAnchor
                    {
                        Kind = ScrollAnchorKind.Property,
                        PropName = binder.Property.Name,
                        VectorIndex = binder.VectorIndex,
                        Target = AnchorTarget(binder.Property),
                        CategoryKey = CategoryKeyOf(n),
                        AbsY = n.GetAbsolutePosition().Y,
                        ContentY = ContentTop(n)
                    };
                }

                if (n is PropertyListHeader list)
                {
                    return new ScrollAnchor
                    {
                        Kind = ScrollAnchorKind.List,
                        PropName = list.PropertyName,
                        Title = list.Title,
                        CategoryKey = CategoryKeyOf(n),
                        AbsY = n.GetAbsolutePosition().Y,
                        ContentY = ContentTop(n)
                    };
                }

                if (n is PropertyCategoryHeader header)
                {
                    return new ScrollAnchor
                    {
                        Kind = ScrollAnchorKind.Category,
                        Title = header.Title,
                        CategoryKey = CategoryKeyOf(header),
                        AbsY = n.GetAbsolutePosition().Y,
                        ContentY = ContentTop(n)
                    };
                }
            }

            return null;
        }

        /// <summary>
        /// Runs at the end of every scroll layout while a toggle rebuild is settling.
        /// Places the content by the measured pixel error, then checks again, so a later
        /// width or height pass cannot leave the control a few pixels off the cursor.
        /// </summary>
        private void AlignPointerAnchor()
        {
            if (!_holdPointerAnchor || _pointerAnchor is not ScrollAnchor anchor || _aligningPointer)
                return;

            _aligningPointer = true;
            try
            {
                UIControl? widget = FindAnchoredControl(anchor);
                if (widget == null)
                {
                    _holdPointerAnchor = false;
                    _pointerAnchor = null;
                    return;
                }

                float drift = widget.GetAbsolutePosition().Y - anchor.AbsY;
                if (Math.Abs(drift) < 0.01f)
                {
                    // Release only after the draw layout agrees. Earlier passes still
                    // change the content width, and releasing before that leaves a pixel gap.
                    if (_scroller.InRenderLayout)
                    {
                        _anchorStablePasses++;
                        if (_anchorStablePasses >= 2)
                        {
                            _holdPointerAnchor = false;
                            _pointerAnchor = null;
                        }
                    }
                    return;
                }

                _anchorStablePasses = 0;
                float contentHeight = _propertiesContainer.GetContentHeight();
                float maxScroll = contentHeight - _scroller.Size.Y;
                if (maxScroll <= 0.5f)
                {
                    _scroller.Scroller.Value = 0f;
                    _propertiesContainer.Position = Vector2.Zero;
                    return;
                }

                float pixels = Math.Clamp(-_propertiesContainer.Position.Y + drift, 0f, maxScroll);
                _scroller.Scroller.Value = pixels / maxScroll;
                _propertiesContainer.Position = new Vector2(0f, -pixels);

                float residual = widget.GetAbsolutePosition().Y - anchor.AbsY;
                if (Math.Abs(residual) >= 0.01f)
                {
                    pixels = Math.Clamp(pixels + residual, 0f, maxScroll);
                    _scroller.Scroller.Value = pixels / maxScroll;
                    _propertiesContainer.Position = new Vector2(0f, -pixels);
                }
            }
            finally
            {
                _aligningPointer = false;
            }
        }

        /// <summary>Lay out nested rows at the width the scroll view will actually use.</summary>
        private void FlushPropertyLayout()
        {
            float width = _scroller.ContentViewportWidth;
            if (width > 1f && Math.Abs(_propertiesContainer.Size.X - width) > 0.5f)
                _propertiesContainer.Size = new Vector2(width, _propertiesContainer.Size.Y);

            LayoutTree(_propertiesContainer);
            float height = _propertiesContainer.GetContentHeight();
            if (Math.Abs(_propertiesContainer.Size.Y - height) > 0.01f)
                _propertiesContainer.Size = new Vector2(_propertiesContainer.Size.X, height);
            LayoutTree(_propertiesContainer);
        }

        private static void LayoutTree(UIControl node)
        {
            var children = node.Children;
            for (int i = 0; i < children.Count; i++)
            {
                if (children[i] is UIControl child)
                    LayoutTree(child);
            }

            if (node is IVBox vbox)
                vbox.RecalculateLayout();
            else if (node is IHBox hbox)
                hbox.RecalculateLayout();
        }

        private object? AnchorTarget(PropertyData prop) => prop.TargetObject ?? _target;

        private float ContentTop(UIControl control) =>
            control.GetAbsolutePosition().Y - _propertiesContainer.GetAbsolutePosition().Y;

        private UIControl? FindAnchoredControl(ScrollAnchor anchor)
        {
            if (anchor.Kind == ScrollAnchorKind.Category)
            {
                UIControl? byTitle = null;
                foreach (UIControl child in _propertiesContainer.Children)
                {
                    if (child is not PropertyCategorySection section)
                        continue;
                    if (!string.IsNullOrEmpty(anchor.CategoryKey)
                        && string.Equals(section.CategoryKey, anchor.CategoryKey, StringComparison.Ordinal))
                        return section.Header;
                    if (byTitle == null && string.Equals(section.Header.Title, anchor.Title, StringComparison.Ordinal))
                        byTitle = section.Header;
                }
                return byTitle;
            }

            if (anchor.Kind == ScrollAnchorKind.List)
                return FindBestListHeader(anchor);

            UIControl? best = null;
            float bestDist = float.MaxValue;
            bool bestExact = false;
            foreach (PropertyBinder binder in _binders)
            {
                if (!string.Equals(binder.Property.Name, anchor.PropName, StringComparison.Ordinal))
                    continue;
                if (binder.VectorIndex != anchor.VectorIndex)
                    continue;
                if (!ReferenceEquals(AnchorTarget(binder.Property), anchor.Target))
                    continue;

                bool exact = string.Equals(CategoryKeyOf(binder.Control), anchor.CategoryKey, StringComparison.Ordinal);
                float dist = Math.Abs(ContentTop(binder.Control) - anchor.ContentY);
                if (best == null || (exact && !bestExact) || (exact == bestExact && dist < bestDist))
                {
                    best = binder.Control;
                    bestExact = exact;
                    bestDist = dist;
                }
            }

            return best;
        }

        private UIControl? FindBestListHeader(ScrollAnchor anchor)
        {
            UIControl? best = null;
            float bestDist = float.MaxValue;
            bool bestExact = false;
            foreach (UIControl child in _propertiesContainer.Children)
            {
                if (child is not PropertyCategorySection section)
                    continue;
                PropertyListHeader? header = FindListHeader(section, anchor.PropName, anchor.Title);
                if (header == null)
                    continue;

                bool exact = string.Equals(section.CategoryKey, anchor.CategoryKey, StringComparison.Ordinal);
                float dist = Math.Abs(ContentTop(header) - anchor.ContentY);
                if (best == null || (exact && !bestExact) || (exact == bestExact && dist < bestDist))
                {
                    best = header;
                    bestExact = exact;
                    bestDist = dist;
                }
            }

            return best;
        }

        private static PropertyListHeader? FindListHeader(UIControl root, string? propertyName, string? title)
        {
            if (root is PropertyListHeader header)
            {
                if (!string.IsNullOrEmpty(propertyName)
                    && string.Equals(header.PropertyName, propertyName, StringComparison.Ordinal))
                    return header;
                if (string.IsNullOrEmpty(propertyName) && string.Equals(header.Title, title, StringComparison.Ordinal))
                    return header;
            }

            foreach (UIControl child in root.Children)
            {
                PropertyListHeader? found = FindListHeader(child, propertyName, title);
                if (found != null)
                    return found;
            }

            return null;
        }

        private static string? CategoryKeyOf(UIControl control)
        {
            for (UIControl? n = control; n != null; n = n.Parent)
            {
                if (n is PropertyCategorySection section)
                    return section.CategoryKey;
            }
            return null;
        }

        private static UIControl? HitDeepest(UIControl root, Vector2 mouse)
        {
            if (!root.IsVisible || root.Size.X <= 0f || root.Size.Y <= 0f)
                return null;

            Vector2 abs = root.GetAbsolutePosition();
            if (mouse.X < abs.X || mouse.Y < abs.Y || mouse.X >= abs.X + root.Size.X || mouse.Y >= abs.Y + root.Size.Y)
                return null;

            for (int i = root.Children.Count - 1; i >= 0; i--)
            {
                UIControl? hit = HitDeepest(root.Children[i], mouse);
                if (hit != null)
                    return hit;
            }

            return root;
        }

        private IScrollContainer? FindParentScroller()
        {
            UIControl? p = Parent;
            while (p != null)
            {
                if (p is IScrollContainer sc) return sc;
                if (p is IWindow win)
                {
                    var field = typeof(IWindow).GetField("_scrollContainer", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                    if (field != null) return field.GetValue(win) as IScrollContainer;
                }
                p = p.Parent;
            }
            return null;
        }

        private object? _bannerCaptionSource;
        private int _bannerCaptionExtras = int.MinValue;
        private string? _bannerCaptionInstanceName;
        private string? _bannerCaptionCached;
        private string? _bannerParentName;
        private bool _bannerLocked;
        private string? _bannerGroup;
        private string? _bannerFilter;

        private void RefreshTargetBanner()
        {
            if (_targetBanner == null)
                return;

            object? source = _target ?? BannerSource;
            int extras = _extraTargets.Count;
            string? instanceName = source != null ? TryGetInstanceName(source) : null;
            string? parentName = SubjectParentName?.Invoke();
            bool locked = IsSubjectLocked?.Invoke() ?? false;
            bool grouped = !string.IsNullOrWhiteSpace(GroupTitle);
            string? shownParent = grouped
                ? (string.IsNullOrWhiteSpace(CategoryFilter) ? null : GroupTitle)
                : parentName;
            bool shownLocked = grouped ? false : locked;
            if (ReferenceEquals(source, _bannerCaptionSource)
                && extras == _bannerCaptionExtras
                && string.Equals(instanceName, _bannerCaptionInstanceName, StringComparison.Ordinal)
                && string.Equals(shownParent, _bannerParentName, StringComparison.Ordinal)
                && string.Equals(GroupTitle, _bannerGroup, StringComparison.Ordinal)
                && string.Equals(CategoryFilter, _bannerFilter, StringComparison.Ordinal)
                && shownLocked == _bannerLocked
                && _bannerCaptionCached != null)
            {
                return;
            }

            _bannerGroup = GroupTitle;
            _bannerFilter = CategoryFilter;
            if (!string.IsNullOrWhiteSpace(GroupTitle))
            {
                string page = string.IsNullOrWhiteSpace(CategoryFilter) ? GroupTitle! : CategoryFilter!;
                string? eyebrow = !string.IsNullOrWhiteSpace(CategoryFilter)
                    ? GroupTitle
                    : BannerEyebrow;
                _bannerCaptionSource = source;
                _bannerCaptionExtras = extras;
                _bannerCaptionInstanceName = instanceName;
                _bannerParentName = eyebrow;
                _bannerLocked = false;
                _bannerCaptionCached = page + "\0" + (eyebrow ?? "");
                _targetBanner.SetIdentity(page, eyebrow, null, false);
                return;
            }

            string typeName = source == null ? EmptyTargetCaption : GetFriendlyTypeName(source.GetType());
            string title = !string.IsNullOrWhiteSpace(instanceName) ? instanceName : typeName;
            string? typeEyebrow = !string.IsNullOrWhiteSpace(instanceName) ? typeName : null;
            if (extras > 0)
                title = string.Concat(title, string.Format(MultiSelectSuffixFormat, extras));
            _bannerCaptionSource = source;
            _bannerCaptionExtras = extras;
            _bannerCaptionInstanceName = instanceName;
            _bannerParentName = parentName;
            _bannerLocked = locked;
            _bannerCaptionCached = title;
            _targetBanner.SetIdentity(title, typeEyebrow, parentName, locked);
        }

        private string FormatTargetCaption(object? source, int extraCount, string? instanceName = null)
        {
            if (source == null)
                return EmptyTargetCaption;

            string typeName = GetFriendlyTypeName(source.GetType());
            instanceName ??= TryGetInstanceName(source);

            string caption = !string.IsNullOrWhiteSpace(instanceName)
                ? string.Concat(typeName, " — ", instanceName)
                : typeName;

            if (extraCount > 0)
                caption = string.Concat(caption, string.Format(MultiSelectSuffixFormat, extraCount));

            return caption;
        }

        private static string GetFriendlyTypeName(Type type)
        {
            string name = type.Name;
            int tick = name.IndexOf('`');
            if (tick >= 0)
                name = name.Substring(0, tick);
            // EditorSettings / EngineSettings → "Editor Settings" / "Engine Settings"
            return FormatDisplayName(name);
        }

        private static string? TryGetInstanceName(object source)
        {
            if (source is GameObject go && !string.IsNullOrWhiteSpace(go.Name)
                && !string.Equals(go.Name, "Object", StringComparison.Ordinal)
                && !string.Equals(go.Name, "Component", StringComparison.Ordinal))
            {
                return go.Name;
            }

            try
            {
                var prop = source.GetType().GetProperty("Name", BindingFlags.Public | BindingFlags.Instance);
                if (prop != null && prop.PropertyType == typeof(string) && prop.CanRead)
                {
                    string? n = prop.GetValue(source) as string;
                    if (!string.IsNullOrWhiteSpace(n)
                        && !string.Equals(n, "Object", StringComparison.Ordinal)
                        && !string.Equals(n, source.GetType().Name, StringComparison.Ordinal))
                    {
                        return n;
                    }
                }
            }
            catch { /* ignore */ }

            return null;
        }

        /// <summary>Fixed header strip showing the inspected type / instance name.</summary>
        private sealed class TargetIdentityBanner : UIControl
        {
            private readonly TextLabel _label;
            private string _title = "";
            private string? _eyebrow;
            private string? _parentName;
            private bool _locked;
            private float _parentWidth;
            public Action? OnToggleLock { get; set; }
            public Action? OnOpenParent { get; set; }

            public TargetIdentityBanner()
            {
                CanBeEdited = false;
                _label = new TextLabel
                {
                    Text = "",
                    TextScale = 0.72f,
                    CanFocus = false,
                    IsEnabled = false,
                    Position = new Vector2(10, 5),
                    Size = new Vector2(200, 18)
                };
                AddChild(_label);
            }

            public void SetIdentity(string title, string? eyebrow, string? parentName, bool locked)
            {
                _title = title ?? "";
                _eyebrow = string.IsNullOrWhiteSpace(eyebrow) ? null : eyebrow;
                _parentName = string.IsNullOrWhiteSpace(parentName) ? null : parentName;
                _locked = locked;
                if (_label.Text != _title)
                    _label.Text = _title;
            }

            public override void OnMouseDown(MouseButton button)
            {
                base.OnMouseDown(button);
                if (button != MouseButton.Left)
                    return;
                float x = LocalMouseHit.X;
                if (x >= Size.X - 28f)
                {
                    OnToggleLock?.Invoke();
                    return;
                }
                if (_parentName != null && x <= 28f + _parentWidth + 8f)
                    OnOpenParent?.Invoke();
            }

            public override void OnRender(Draw2D renderer, Font? font)
            {
                var theme = GameUI.CurrentTheme;
                if (theme.FlatChrome)
                {
                    Vector4 a = theme.ButtonSelectedBorderColor;
                    renderer.DrawRoundedRect(new Vector2(5f, 2f), new Vector2(Size.X - 10f, Size.Y - 4f), theme.PropHeaderNormalColor, 6f);
                    Font? drawFont = font ?? theme.Font ?? GameUI.CurrentFont;
                    float textX = 12f;
                    bool hasMeta = _parentName != null || _eyebrow != null;
                    if (drawFont != null && hasMeta)
                    {
                        float metaScale = 0.52f;
                        float metaY = 5f + drawFont.Ascent * metaScale;
                        Vector4 meta = theme.PropListHeaderTextColor;
                        if (_parentName != null)
                        {
                            _parentWidth = drawFont.MeasureString(_parentName, metaScale).X;
                            drawFont.DrawString(renderer, _parentName, new Vector2(textX, metaY), metaScale, meta);
                            textX += _parentWidth;
                            drawFont.DrawString(renderer, "  ›  ", new Vector2(textX, metaY), metaScale, meta);
                            textX += drawFont.MeasureString("  ›  ", metaScale).X;
                        }
                        else
                            _parentWidth = 0f;
                        if (_eyebrow != null)
                            drawFont.DrawString(renderer, _eyebrow, new Vector2(textX, metaY), metaScale, meta);
                    }
                    _label.TextColor = theme.PropHeaderTextColor;
                    _label.TextScale = 0.72f;
                    float titleY = hasMeta ? 16f : Math.Max(2f, (Size.Y - 16f) * 0.5f);
                    _label.Position = new Vector2(12f, titleY);
                    _label.Size = new Vector2(Math.Max(40f, Size.X - 48f), 16f);
                    DrawLock(renderer, a);
                    base.OnRender(renderer, font);
                    return;
                }
                renderer.DrawRect(Vector2.Zero, Size, theme.PropRowLabelBgColor, null);
                renderer.DrawRect(new Vector2(0, Size.Y - 1f), new Vector2(Size.X, 1f), theme.PropHeaderNormalColor, null);

                _label.TextColor = theme.PropListHeaderTextColor;
                _label.Position = new Vector2(10f, Math.Max(2f, (Size.Y - 16f) * 0.5f));
                _label.Size = new Vector2(Math.Max(40f, Size.X - 40f), 18f);
                DrawLock(renderer, theme.ButtonSelectedBorderColor);

                base.OnRender(renderer, font);
            }

            private void DrawLock(Draw2D renderer, Vector4 accent)
            {
                float cx = Size.X - 16f;
                float cy = Size.Y * 0.5f;
                Vector4 col = _locked
                    ? accent
                    : new Vector4(accent.X, accent.Y, accent.Z, 0.35f);
                renderer.DrawRoundedRect(new Vector2(cx - 5f, cy - 2f), new Vector2(10f, 8f), col, 2f);
                renderer.DrawRoundedRectOutline(new Vector2(cx - 3.5f, cy - 7f), new Vector2(7f, 6f), col, 3f, 1.3f);
                if (_locked)
                    renderer.DrawRect(new Vector2(cx - 0.6f, cy - 1f), new Vector2(1.2f, 4f), new Vector4(0.05f, 0.06f, 0.08f, 1f), null);
            }
        }

        private class PropertyGroupHeader : UIControl
        {
            public string Title { get; set; } = "";

            public PropertyGroupHeader()
            {
                CanFocus = false;
            }

            public override void OnRender(Draw2D renderer, Font? font)
            {
                var theme = GameUI.CurrentTheme;
                Font? drawFont = font ?? theme.Font ?? GameUI.CurrentFont;
                if (drawFont == null)
                    return;
                float scale = theme.FlatChrome ? 0.62f : 0.78f;
                float textY = (Size.Y - drawFont.Height * scale) * 0.5f + drawFont.Ascent * scale;
                string title = theme.FlatChrome ? FormatUpper(Title) : Title;
                Vector4 color = theme.FlatChrome ? theme.PropListHeaderTextColor : theme.PropHeaderTextColor;
                float x = theme.FlatChrome ? 16f : 22f;
                if (!theme.FlatChrome)
                    renderer.DrawRect(new Vector2(10f, 8f), new Vector2(3f, Size.Y - 16f), theme.HubAccentColor, null);
                drawFont.DrawString(renderer, title, new Vector2(x, textY), scale, color);
            }
        }

        private class PropertyCategorySection : UIControl
        {
            private const float AnimSpeed = 14f;

            public PropertyCategoryHeader Header { get; }
            public IVBox Content { get; }
            public string CategoryKey { get; set; } = "";
            /// <summary>Fast GUI: a settled section wholly outside the scroll viewport skips update and input (set by the editor).</summary>
            public Func<UIControl, bool>? NearViewport;

            public override bool ProcessInput(bool inputConsumed = false)
            {
                if (UIControl.FastGuiEnabled && NearViewport != null && !NearViewport(this))
                    return inputConsumed;
                return base.ProcessInput(inputConsumed);
            }

            private readonly Action<bool> _onExpandedChanged;
            private bool _expanded;
            private float _currentContentHeight;
            private float _targetContentHeight;
            private bool _isAnimating;

            public PropertyCategorySection(string name, float width, bool expanded, Action<bool> onExpandedChanged)
            {
                AcceptsChildren = true;
                CanFocus = false;
                _expanded = expanded;
                _onExpandedChanged = onExpandedChanged;

                Header = new PropertyCategoryHeader
                {
                    Title = name,
                    Size = new Vector2(width, (GameUI.CurrentTheme.FlatChrome ? 40f : 34f) * 0.6f),
                    IsExpanded = expanded
                };
                Header.OnToggle = Toggle;
                AddChild(Header);

                Content = new IVBox
                {
                    Interval = 0,
                    AutoSizeChildren = false,
                    ClipsContent = true,
                    CanFocus = false,
                    Padding = GameUI.CurrentTheme.FlatChrome ? new Vector4(4, 2, 4, 8) : Vector4.Zero
                };
                AddChild(Content);
                // Fast GUI path: the section clip + culling bound the rows, so the per-section scissor is redundant
                // unless the section is easing open/closed (rows then overflow the shrinking viewport).
                Content.FastClipRedundant = () => !_isAnimating;
            }

            /// <summary>Laid-out section height — do not walk clipped children (under-scroll otherwise).</summary>
            public override float GetContentHeight() => Size.Y > 0.5f ? Size.Y : Header.Size.Y;

            private float MeasureContentHeight()
            {
                Content.RecalculateLayoutIfChanged();
                // Slack so the last row is not clipped under the section / scroll viewport.
                return Content.GetContentHeight() + 4f;
            }

            public void InitializeLayout(float width)
            {
                float fullHeight = MeasureContentHeight();
                _targetContentHeight = _expanded ? fullHeight : 0f;
                _currentContentHeight = _targetContentHeight;
                _isAnimating = false;
                ApplyLayout(width);
            }

            public void Toggle()
            {
                SetExpanded(!_expanded);
            }

            /// <summary>Fold or open this section. Height eases; the row list is not rebuilt.</summary>
            public void SetExpanded(bool expanded)
            {
                _expanded = expanded;
                Header.IsExpanded = expanded;
                _onExpandedChanged(_expanded);
                _targetContentHeight = _expanded ? MeasureContentHeight() : 0f;
                _isAnimating = Math.Abs(_currentContentHeight - _targetContentHeight) > 0.5f;
                if (!_isAnimating)
                    _currentContentHeight = _targetContentHeight;
                ApplyLayout(Size.X > 0 ? Size.X : Header.Size.X);
            }

            public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
            {
                if (UIControl.FastGuiEnabled && NearViewport != null && !_isAnimating && !NearViewport(this))
                    return;
                base.OnUpdate(args);

                float fullHeight = MeasureContentHeight();
                if (_expanded)
                    _targetContentHeight = fullHeight;

                if (!_isAnimating && Math.Abs(_currentContentHeight - _targetContentHeight) < 0.5f)
                {
                    _currentContentHeight = _targetContentHeight;
                    ApplyLayout(Size.X > 0 ? Size.X : Header.Size.X);
                    return;
                }

                float dt = Math.Max(0.0001f, (float)args.Time);
                _currentContentHeight += (_targetContentHeight - _currentContentHeight) * (1f - MathF.Exp(-AnimSpeed * dt));

                if (Math.Abs(_currentContentHeight - _targetContentHeight) < 0.5f)
                {
                    _currentContentHeight = _targetContentHeight;
                    _isAnimating = false;
                }
                else
                {
                    _isAnimating = true;
                }

                ApplyLayout(Size.X > 0 ? Size.X : Header.Size.X);
            }

            public override void OnRender(Draw2D renderer, Font? font)
            {
                if (GameUI.CurrentTheme.FlatChrome)
                    Header.ContentOpen = _currentContentHeight > 1f;
                base.OnRender(renderer, font);
            }

            private void ApplyLayout(float width)
            {
                float headerH = Header.Size.Y;
                float contentH = Math.Max(0f, _currentContentHeight);

                Header.Position = Vector2.Zero;
                Header.Size = new Vector2(width, headerH);

                Content.Position = new Vector2(0, headerH);
                Content.Size = new Vector2(width, contentH);
                Content.IsEnabled = contentH > 1f;
                // Collapsed sections: hide the body so its rows are not updated, input-walked or synced at all.
                Content.IsVisible = contentH > 1f;
                Content.RecalculateLayoutIfChanged();

                Size = new Vector2(width, headerH + contentH);
            }
        }

        private class PropertyCategoryHeader : UIControl
        {
            public string Title { get; set; } = "";
            public bool IsExpanded { get; set; } = true;
            public Action? OnToggle { get; set; }
            public Action<bool>? OnSetAll { get; set; }
            public int PropertyCount { get; set; }
            public int ModifiedCount { get; set; }
            public float LabelIndent { get; set; }
            internal bool ContentOpen { get; set; } = true;

            private float _hoverT;
            private float _chevT = -1f;
            private float _fillT = -1f;
            private float _pressT;
            private float _frameDt = 1f / 60f;

            private enum HeaderKind { Category, Component, Interaction, Pinned }

            public PropertyCategoryHeader()
            {
                CanFocus = false;
            }

            public override void OnMouseDown(MouseButton button)
            {
                base.OnMouseDown(button);
                if (button == MouseButton.Left)
                {
                    // Alt+click toggles every category (Unity foldout convention).
                    bool alt = GameInput.IsKeyDown(Keys.LeftAlt) || GameInput.IsKeyDown(Keys.RightAlt);
                    if (alt && OnSetAll != null) OnSetAll(!IsExpanded);
                    else OnToggle?.Invoke();
                }
                else if (button == MouseButton.Right && OnSetAll != null && OwnerUI != null && GameUI.CurrentTheme.FlatChrome)
                {
                    if (GameUI.ActiveContextMenu != null && GameUI.ActiveContextMenu.IsVisible)
                        GameUI.ActiveContextMenu.Close();
                    var ctx = new IVerticalMenu();
                    ctx.AddItem(new IMenuItem(GameUI.L("Expand All"), () => OnSetAll(true)));
                    ctx.AddItem(new IMenuItem(GameUI.L("Collapse All"), () => OnSetAll(false)));
                    OwnerUI.AddOverlay(ctx);
                    ctx.Open(OwnerUI.LocalMousePosition);
                }
            }

            public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
            {
                base.OnUpdate(args);
                _frameDt = Math.Clamp((float)args.Time, 0.0001f, 0.1f);
                if (GameUI.CurrentTheme.FlatChrome)
                {
                    CursorKind = UICursorKind.Hand;
                    if (_isHovered)
                        Tooltip = GameUI.L("Click to fold · Alt+click folds all · Right-click for more");
                }
            }

            // Derived header text (regex split, upper-casing, count strings, measured widths) is cached: it used to be
            // rebuilt with allocations and a Regex on every frame for every header.
            private string? _cTitle, _cPrimary, _cSecondary, _cCountStr, _cChangedStr;
            private int _cCount = -1, _cMod = -1;
            private Font? _cFont;
            private float _cScale = -1f, _cPrimaryW, _cSecondaryW, _cCountW, _cChangedW;
            private HeaderKind _cKind;

            private void EnsureTextCache(Font f, float scale, HeaderKind kind)
            {
                bool fontOrScale = !ReferenceEquals(_cFont, f) || _cScale != scale || _cKind != kind;
                if (!fontOrScale && _cTitle == Title && _cCount == PropertyCount && _cMod == ModifiedCount)
                    return;
                var inv = System.Globalization.CultureInfo.InvariantCulture;
                if (_cTitle != Title || _cKind != kind || _cPrimary == null)
                {
                    if (!TrySplitTaggedTitle(Title, out string p, out string s))
                    {
                        p = Regex.Replace(Title, "([a-z])([A-Z])", "$1 $2");
                        s = "";
                    }
                    if (kind == HeaderKind.Category)
                        p = p.ToUpperInvariant();
                    _cPrimary = p;
                    _cSecondary = s;
                }
                _cPrimaryW = f.MeasureString(_cPrimary!, scale).X;
                _cSecondaryW = string.IsNullOrEmpty(_cSecondary) ? 0f : f.MeasureString(_cSecondary!, scale * 0.90f).X;
                _cCountStr = PropertyCount > 0 ? PropertyCount.ToString(inv) : "";
                _cCountW = PropertyCount > 0 ? f.MeasureString(_cCountStr, 0.58f).X : 0f;
                _cChangedStr = ModifiedCount > 0 ? ModifiedCount.ToString(inv) : "";
                _cChangedW = ModifiedCount > 0 ? f.MeasureString(_cChangedStr, 0.58f).X : 0f;
                _cTitle = Title; _cCount = PropertyCount; _cMod = ModifiedCount;
                _cFont = f; _cScale = scale; _cKind = kind;
            }

            private void RenderFlat(Draw2D renderer, Font? font)
            {
                var theme = GameUI.CurrentTheme;
                HeaderKind kind = DetectKind(Title);
                Vector4 kindCol = KindColor(kind, theme);
                Vector4 textCol = theme.PropHeaderTextColor;
                Vector4 mutedCol = theme.PropListHeaderTextColor;

                _hoverT = UIAnim.Approach(_hoverT, _isHovered ? 1f : 0f, _frameDt, UIAnim.Fast);
                _pressT = UIAnim.Approach(_pressT, _isPressed ? 1f : 0f, _frameDt, UIAnim.Fast);
                float chevTarget = IsExpanded ? 1f : 0f;
                _chevT = _chevT < 0f ? chevTarget : UIAnim.Approach(_chevT, chevTarget, _frameDt, UIAnim.Medium);
                _fillT = _fillT < 0f ? chevTarget : UIAnim.Approach(_fillT, chevTarget, _frameDt, UIAnim.Medium);

                Font? drawFont = font ?? theme.Font ?? GameUI.CurrentFont;
                if (drawFont == null)
                    return;

                float dim = 1f;
                textCol = theme.PropHeaderTextColor;
                textCol.W *= dim;
                mutedCol.W *= dim;
                float textScale = (kind == HeaderKind.Category ? 0.86f : 0.92f) * 0.85f * 0.80f;

                Vector4 plateTop = theme.PropHeaderHoverColor;
                Vector4 plateBot = new Vector4(
                    plateTop.X * 0.82f,
                    plateTop.Y * 0.82f,
                    plateTop.Z * 0.82f,
                    1f);
                if (_hoverT > 0.01f)
                {
                    Vector4 hover = new Vector4(
                        Math.Min(1f, plateTop.X + 0.06f),
                        Math.Min(1f, plateTop.Y + 0.06f),
                        Math.Min(1f, plateTop.Z + 0.07f),
                        1f);
                    plateTop = Vector4.Lerp(plateTop, hover, _hoverT);
                    plateBot = Vector4.Lerp(plateBot, hover, _hoverT * 0.45f);
                }

                const float inset = 3f;
                var platePos = new Vector2(inset, 1f);
                var plateSize = new Vector2(Math.Max(1f, Size.X - inset * 2f), Math.Max(1f, Size.Y - 2f));
                renderer.DrawRectGradientVertical(platePos, plateSize, plateTop, plateBot, null, BlendMode.Solid);
                renderer.DrawRect(new Vector2(inset, 1f), new Vector2(plateSize.X, 1f), new Vector4(1f, 1f, 1f, 0.10f), null, BlendMode.Alpha);
                renderer.DrawRect(new Vector2(inset, Size.Y - 2f), new Vector2(plateSize.X, 1f), new Vector4(0f, 0f, 0f, 0.45f), null, BlendMode.Alpha);
                Vector4 barCol = kindCol;
                barCol.W = 0.95f;
                renderer.DrawRect(new Vector2(inset, 5f), new Vector2(3f, Math.Max(1f, Size.Y - 10f)), barCol, null, BlendMode.Solid);
                float textY = (Size.Y - drawFont.Height * textScale) * 0.5f + drawFont.Ascent * textScale;
                float x = 14f + LabelIndent;
                EnsureTextCache(drawFont, textScale, kind);
                string primary = _cPrimary!;
                string secondary = _cSecondary!;

                drawFont.DrawString(renderer, primary, new Vector2(x, textY), textScale, textCol);
                x += _cPrimaryW + 8f;

                if (!string.IsNullOrEmpty(secondary))
                {
                    float ss = textScale * 0.90f;
                    drawFont.DrawString(renderer, secondary, new Vector2(x, textY), ss, mutedCol);
                    x += _cSecondaryW + 8f;
                }

                // Header shows only its name: the right-side count, modified badge and +/- mark were removed.
            }

            private static HeaderKind DetectKind(string title)
            {
                if (title.StartsWith("[Component]", StringComparison.Ordinal)) return HeaderKind.Component;
                if (title.StartsWith("[Interaction]", StringComparison.Ordinal)) return HeaderKind.Interaction;
                if (title.Equals("Pinned", StringComparison.OrdinalIgnoreCase)
                    || title.StartsWith("Pinned", StringComparison.OrdinalIgnoreCase))
                    return HeaderKind.Pinned;
                return HeaderKind.Category;
            }

            private static Vector4 KindColor(HeaderKind kind, UITheme theme)
            {
                Vector4 accent = theme.ButtonSelectedBorderColor;
                bool light = theme.IsLight;
                return kind switch
                {
                    HeaderKind.Component => light
                        ? new Vector4(0.05f, 0.52f, 0.50f, 1f)
                        : new Vector4(0.36f, 0.86f, 0.80f, 1f),
                    HeaderKind.Interaction => light
                        ? new Vector4(0.80f, 0.42f, 0.06f, 1f)
                        : new Vector4(0.98f, 0.72f, 0.34f, 1f),
                    HeaderKind.Pinned => accent,
                    _ => accent
                };
            }

            private static bool TrySplitTaggedTitle(string raw, out string primary, out string secondary)
            {
                if (TrySplitComponentTitle(raw, out primary, out secondary))
                    return true;
                primary = "";
                secondary = "";
                const string tag = "[Interaction]";
                if (!raw.StartsWith(tag, StringComparison.Ordinal))
                    return false;
                string rest = raw.Substring(tag.Length).Trim();
                int sep = rest.IndexOf(" — ", StringComparison.Ordinal);
                if (sep < 0)
                {
                    int paren = rest.IndexOf(" (", StringComparison.Ordinal);
                    if (paren > 0 && rest.EndsWith(")", StringComparison.Ordinal))
                    {
                        primary = rest.Substring(0, paren).Trim();
                        secondary = rest.Substring(paren + 2, rest.Length - paren - 3).Trim();
                        return true;
                    }
                    primary = rest;
                    return true;
                }
                primary = rest.Substring(0, sep).Trim();
                secondary = rest.Substring(sep + 3).Trim();
                return true;
            }

            /// <summary>t=0 plus (folded), t=1 minus (open). No enclosing disc.</summary>
            private static void DrawPlusMinus(Draw2D renderer, Vector2 c, float t, Vector4 color, float scale = 1f)
            {
                float s = 4.6f * scale;
                float thick = 1.55f;
                renderer.DrawLine(c + new Vector2(-s, 0f), c + new Vector2(s, 0f), color, thick);
                float v = s * (1f - Math.Clamp(t, 0f, 1f));
                if (v > 0.25f)
                    renderer.DrawLine(c + new Vector2(0f, -v), c + new Vector2(0f, v), color, thick);
            }

            public override void OnRender(Draw2D renderer, Font? font)
            {
                var theme = GameUI.CurrentTheme;
                if (theme.FlatChrome)
                {
                    RenderFlat(renderer, font);
                    return;
                }
                bool isComponent = Title.StartsWith("[Component]", StringComparison.Ordinal);

                Vector4 bgTop = theme.PropHeaderNormalColor;
                Vector4 bgBottom = ScaleColor(bgTop, 0.82f);
                if (_isHovered)
                {
                    bgTop = theme.PropHeaderHoverColor;
                    bgBottom = ScaleColor(bgTop, 0.90f);
                }

                renderer.DrawRectGradientVertical(Vector2.Zero, Size, bgTop, bgBottom, null, BlendMode.Solid);
                renderer.DrawRect(new Vector2(0, 0), new Vector2(3, Size.Y), theme.TabActiveHeaderLineColor, null, BlendMode.Solid);
                renderer.DrawRect(new Vector2(3, 0), new Vector2(Size.X - 3, 1), new Vector4(1f, 1f, 1f, 0.07f), null, BlendMode.Alpha);
                renderer.DrawRect(new Vector2(0, Size.Y - 1), new Vector2(Size.X, 1), theme.TabBarSeparatorColor, null, BlendMode.Solid);

                if (_isHovered)
                {
                    renderer.DrawRect(Vector2.Zero, Size, theme.TabActiveHeaderLineColor * new Vector4(1f, 1f, 1f, 0.06f), null, BlendMode.Alpha);
                }

                float chevronX = 11f;
                float chevronY = Size.Y * 0.5f;
                DrawChevron(renderer, new Vector2(chevronX, chevronY), IsExpanded, theme.PropHeaderTextColor * new Vector4(1f, 1f, 1f, 0.75f));

                Font? drawFont = font ?? theme.Font ?? GameUI.CurrentFont;
                if (drawFont == null)
                    return;

                float textX = 24f;
                float textScale = (isComponent ? 0.78f : 0.86f) * 0.85f * 0.80f;
                float textY = (Size.Y - drawFont.Height * textScale) * 0.5f + drawFont.Ascent * textScale;

                EnsureTitleLayout(drawFont, textScale);
                if (_titleSplit)
                {
                    drawFont.DrawString(renderer, _titlePrimaryUpper, new Vector2(textX, textY), textScale, theme.PropHeaderTextColor);
                    drawFont.DrawString(renderer, TitleDivider, new Vector2(textX + _titlePrimaryWidth, textY), textScale, theme.PropHeaderTextColor * new Vector4(1f, 1f, 1f, 0.35f));
                    drawFont.DrawString(renderer, _titleSecondary, new Vector2(textX + _titlePrimaryWidth + _titleDividerWidth, textY), textScale, theme.PropListHeaderTextColor * new Vector4(1f, 1f, 1f, 0.95f));
                }
                else
                {
                    drawFont.DrawString(renderer, _titleDisplay, new Vector2(textX, textY), textScale, theme.PropHeaderTextColor);
                }
            }

            private const string TitleDivider = "  ·  ";
            private string? _titleKey;
            private bool _titleSplit;
            private string _titlePrimaryUpper = "";
            private string _titleSecondary = "";
            private string _titleDisplay = "";
            private Font? _titleFont;
            private float _titleScale = float.NaN;
            private float _titlePrimaryWidth;
            private float _titleDividerWidth;

            // Title parsing and divider measurement only depend on Title, font and scale.
            private void EnsureTitleLayout(Font font, float scale)
            {
                if (!string.Equals(_titleKey, Title, StringComparison.Ordinal))
                {
                    _titleKey = Title;
                    _titleFont = null;
                    _titleSplit = TrySplitComponentTitle(Title, out string primary, out string secondary);
                    if (_titleSplit)
                    {
                        _titlePrimaryUpper = primary.ToUpperInvariant();
                        _titleSecondary = secondary;
                    }
                    else
                    {
                        _titleDisplay = FormatSimpleTitle(Title);
                    }
                }
                if (!_titleSplit || (ReferenceEquals(_titleFont, font) && _titleScale == scale))
                    return;
                _titleFont = font;
                _titleScale = scale;
                _titlePrimaryWidth = font.MeasureString(_titlePrimaryUpper, scale).X;
                _titleDividerWidth = font.MeasureString(TitleDivider, scale).X;
            }

            private static Vector4 ScaleColor(Vector4 color, float factor) =>
                new Vector4(color.X * factor, color.Y * factor, color.Z * factor, color.W);

            private static string FormatSimpleTitle(string raw) =>
                Regex.Replace(raw, "([a-z])([A-Z])", "$1 $2").ToUpperInvariant();

            private static bool TrySplitComponentTitle(string raw, out string primary, out string secondary)
            {
                primary = "";
                secondary = "";
                if (!raw.StartsWith("[Component]", StringComparison.Ordinal))
                    return false;

                string rest = raw.Substring("[Component]".Length).Trim();
                int sep = rest.IndexOf(" — ", StringComparison.Ordinal);
                if (sep < 0)
                {
                    int paren = rest.IndexOf(" (", StringComparison.Ordinal);
                    if (paren > 0 && rest.EndsWith(")", StringComparison.Ordinal))
                    {
                        primary = TrimComponentSuffix(rest.Substring(0, paren).Trim());
                        secondary = rest.Substring(paren + 2, rest.Length - paren - 3).Trim();
                        return true;
                    }
                    primary = TrimComponentSuffix(rest);
                    return true;
                }

                primary = TrimComponentSuffix(rest.Substring(0, sep).Trim());
                secondary = rest.Substring(sep + 3).Trim();
                return true;
            }

            private static string TrimComponentSuffix(string name)
            {
                if (name.EndsWith("Component", StringComparison.Ordinal) && name.Length > "Component".Length)
                    return name.Substring(0, name.Length - "Component".Length);
                return name;
            }

            private static void DrawChevron(Draw2D renderer, Vector2 center, bool expanded, Vector4 color)
            {
                if (expanded)
                {
                    renderer.DrawLine(center + new Vector2(-4, -2), center + new Vector2(0, 2), color, 1.5f);
                    renderer.DrawLine(center + new Vector2(0, 2), center + new Vector2(4, -2), color, 1.5f);
                }
                else
                {
                    renderer.DrawLine(center + new Vector2(-2, -4), center + new Vector2(2, 0), color, 1.5f);
                    renderer.DrawLine(center + new Vector2(2, 0), center + new Vector2(-2, 4), color, 1.5f);
                }
            }
        }

        private class PropertyListHeader : UIControl
        {
            public string Title { get; set; } = "";
            public string PropertyName { get; set; } = "";
            public int Count { get; set; }
            public bool IsExpanded { get; set; } = true;
            public Action? OnAddClicked { get; set; }
            public Action? OnToggle { get; set; }

            private readonly TextButton _addButton;

            public PropertyListHeader()
            {
                CanFocus = false;
                _addButton = new TextButton
                {
                    Text = "+",
                    Size = new Vector2(22, 20),
                    TextScale = 0.78f,
                    ShowBody = true,
                    HorizontalAlignment = UIAlignment.Center,
                    NormalColor = GameUI.CurrentTheme.PropHeaderNormalColor,
                    HoverColor = GameUI.CurrentTheme.PropHeaderHoverColor,
                    IgnoreThemeTextures = true
                };
                _addButton.OnClick = () => OnAddClicked?.Invoke();
                AddChild(_addButton);
            }

            public override void OnMouseDown(MouseButton button)
            {
                base.OnMouseDown(button);
                if (button != MouseButton.Left || OnToggle == null)
                    return;
                if (LocalMouseHit.X > Size.X - 36f)
                    return;
                OnToggle.Invoke();
            }

            public override void OnRender(Draw2D renderer, Font? font)
            {
                var theme = GameUI.CurrentTheme;

                if (theme.FlatChrome)
                {
                    Font? f = font ?? theme.Font ?? GameUI.CurrentFont;
                    if (f != null)
                    {
                        string display = FormatDisplayName(Title);
                        float ts = 0.62f;
                        float ty = (Size.Y - f.Height * ts) * 0.5f + f.Ascent * ts;
                        Vector4 col = theme.PropListHeaderTextColor;
                        if (!IsExpanded)
                            col.W *= 0.75f;
                        float cx = 16f;
                        float cy = Size.Y * 0.5f;
                        Vector4 chev = col;
                        if (IsExpanded)
                        {
                            renderer.DrawLine(new Vector2(cx - 3.5f, cy - 1.5f), new Vector2(cx, cy + 2f), chev, 1.3f);
                            renderer.DrawLine(new Vector2(cx, cy + 2f), new Vector2(cx + 3.5f, cy - 1.5f), chev, 1.3f);
                        }
                        else
                        {
                            renderer.DrawLine(new Vector2(cx - 1.5f, cy - 3.5f), new Vector2(cx + 2f, cy), chev, 1.3f);
                            renderer.DrawLine(new Vector2(cx + 2f, cy), new Vector2(cx - 1.5f, cy + 3.5f), chev, 1.3f);
                        }
                        f.DrawString(renderer, display, new Vector2(28f, ty), ts, col);
                        string count = Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
                        float cs = 0.58f;
                        Vector2 csz = f.MeasureString(count, cs);
                        float countX = Size.X - 36f - csz.X;
                        f.DrawString(renderer, count, new Vector2(countX, ty), cs, col);
                    }
                    _addButton.Position = new Vector2(Size.X - 28, (Size.Y - _addButton.Size.Y) * 0.5f);
                    _addButton.NormalColor = theme.PropHeaderNormalColor;
                    _addButton.HoverColor = theme.ButtonSelectedBorderColor;
                    _addButton.TextColor = _addButton.IsHovered ? theme.CheckboxCheckColor : theme.PropHeaderTextColor;
                    _addButton.Tooltip = GameUI.L("Add element");
                    base.OnRender(renderer, font);
                    return;
                }

                Vector4 bgTop = theme.PropHeaderNormalColor;
                Vector4 bgBottom = new Vector4(bgTop.X * 0.82f, bgTop.Y * 0.82f, bgTop.Z * 0.88f, bgTop.W);
                renderer.DrawRectGradientVertical(Vector2.Zero, Size, bgTop, bgBottom, null, BlendMode.Solid);
                renderer.DrawRect(new Vector2(0, 0), new Vector2(3, Size.Y), theme.TabActiveHeaderLineColor, null, BlendMode.Solid);
                renderer.DrawRect(new Vector2(3, 0), new Vector2(Size.X - 3, 1), new Vector4(1f, 1f, 1f, 0.07f), null, BlendMode.Alpha);
                renderer.DrawRect(new Vector2(0, Size.Y - 1), new Vector2(Size.X, 1), theme.TabBarSeparatorColor, null, BlendMode.Solid);

                Font? drawFont = font ?? theme.Font ?? GameUI.CurrentFont;
                if (drawFont != null)
                {
                    string display = FormatDisplayNameUpper(Title);
                    float textScale = 0.60f;
                    float textY = (Size.Y - drawFont.Height * textScale) * 0.5f + drawFont.Ascent * textScale;
                    drawFont.DrawString(renderer, display, new Vector2(24, textY), textScale, theme.PropListHeaderTextColor);
                }

                _addButton.Position = new Vector2(Size.X - 28, (Size.Y - _addButton.Size.Y) * 0.5f);
                _addButton.NormalColor = _addButton.IsHovered ? theme.PropHeaderHoverColor : theme.PropRowValueBgColor;
                _addButton.HoverColor = theme.TabActiveHeaderLineColor * new Vector4(1f, 1f, 1f, 0.35f);
                _addButton.TextColor = theme.PropHeaderTextColor;

                base.OnRender(renderer, font);
            }
        }

        private NumberInput CreateVectorInput(UIControl container, float value, float width, Vector4 color, Action<string> onChanged, PropertyData prop, bool showMixed = false, char axis = ' ')
        {
            var box = new IHBox { Size = new Vector2(width, 24), Interval = 0, AutoSizeChildren = false };
            bool flat = GameUI.CurrentTheme.FlatChrome;
            float accentW = flat && axis != ' ' ? 13f : 4f;
            var accent = new VectorAccentControl { Size = new Vector2(accentW, 24), Color = color, Axis = axis };
            var input = new NumberInput { Value = value, Size = new Vector2(Math.Max(20f, width - accentW), 24), TextScale = 0.65f, CanFocus = true, SquareCorners = flat && axis != ' ', ShowSpinner = axis == ' ' };
            if (showMixed)
                input.Text = MixedValueLabel;

            // LocalScale: don't apply each keystroke — typing "0.2" briefly becomes "0" and
            // used to singularize the transform / crash skeletal skinning.
            bool deferLiveApply = string.Equals(prop.Name, "LocalScale", StringComparison.Ordinal);
            
            object? originalVal = null;
            HashSet<string>? visibilityBeforeEdit = null;
            input.OnFocusGained = (t) => {
                originalVal = prop.GetValue(_target);
                CaptureMultiEditBaselines(prop);
                visibilityBeforeEdit = UsesDynamicPropertyVisibility() ? GetVisiblePropertyKeys() : null;
            };
            
            input.OnTextChanged = (t) => {
                if (!deferLiveApply)
                    onChanged(t);
            };
            
            Action<string> commit = (t) => {
                if (deferLiveApply)
                    onChanged(t);

                var currentVal = prop.GetValue(_target);
                if (ShouldCommitPropertyChange(prop, originalVal, currentVal))
                {
                    var targetObj = prop.TargetObject ?? _target;
                    if (prop.Info != null)
                        PushPropertyChange(prop, targetObj, originalVal, currentVal);
                    else
                        prop.SetValue(_target, currentVal);

                    originalVal = currentVal; // Update original to avoid double push if both Enter and FocusLost fire
                    if (visibilityBeforeEdit != null)
                        RebuildIfDynamicVisibilityChanged(visibilityBeforeEdit, input);
                }
                else
                {
                    ClearMultiEditBaselines();
                }
            };
            
            input.OnFocusLost = commit;
            input.OnEnter = commit;

            if (prop.CanWrite && axis != ' ')
            {
                float scrubValue = value;
                accent.OnScrubStart = () =>
                {
                    originalVal = prop.GetValue(_target);
                    CaptureMultiEditBaselines(prop);
                    visibilityBeforeEdit = UsesDynamicPropertyVisibility() ? GetVisiblePropertyKeys() : null;
                    scrubValue = (float)input.Value;
                };
                accent.OnScrub = (dx) =>
                {
                    scrubValue += dx * 0.01f;
                    string text = scrubValue.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
                    PointerReadout.Set(axis + "  " + text);
                    onChanged(text);
                    input.SetValue(scrubValue, notify: false);
                };
                accent.OnScrubEnd = () => commit(input.Text);
                accent.Tooltip = GameUI.L("Drag to change " + axis);
            }

            box.AddChild(accent);
            box.AddChild(input);
            container.AddChild(box);
            return input;
        }

        /// <summary>
        /// Picks near-black or white, whichever has the higher WCAG contrast against the fill.
        /// </summary>
        private static Vector4 ContrastingText(Vector4 bg)
        {
            static float Lin(float c) => c <= 0.03928f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
            float l = 0.2126f * Lin(bg.X) + 0.7152f * Lin(bg.Y) + 0.0722f * Lin(bg.Z);
            float contrastWhite = 1.05f / (l + 0.05f);
            float contrastDark = (l + 0.05f) / (0.012f + 0.05f); // near-black ~ L 0.012
            return contrastDark >= contrastWhite ? new Vector4(0.06f, 0.06f, 0.08f, 1f) : Vector4.One;
        }

        private class VectorAccentControl : UIControl
        {
            private string? _letter; private char _letterAxis = '0'; private Font? _letterFont; private Vector2 _letterSize;
            public Vector4 Color { get; set; }
            public char Axis { get; set; }
            public Action? OnScrubStart { get; set; }
            public Action<float>? OnScrub { get; set; }
            public Action? OnScrubEnd { get; set; }

            private bool _armed;
            private bool _scrubbing;
            private float _pressX;
            private float _lastX;

            public override void OnMouseDown(MouseButton button)
            {
                base.OnMouseDown(button);
                if (button != MouseButton.Left || OnScrub == null)
                    return;
                _armed = true;
                _pressX = GameInput.MousePosition.X;
                _lastX = _pressX;
                GameUI.MouseLockedControl = this;
            }

            public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
            {
                base.OnUpdate(args);
                if (OnScrub != null)
                    CursorKind = (_isHovered || _scrubbing) ? UICursorKind.SizeWestEast : null;
                if (!_armed)
                    return;

                if (GameInput.IsButtonDown((int)MouseButton.Left))
                {
                    float x = GameInput.MousePosition.X;
                    if (!_scrubbing && Math.Abs(x - _pressX) > 3f)
                    {
                        _scrubbing = true;
                        OnScrubStart?.Invoke();
                    }
                    if (_scrubbing && x != _lastX)
                    {
                        float mul = 1f;
                        if (GameInput.IsKeyDown(Keys.LeftShift) || GameInput.IsKeyDown(Keys.RightShift)) mul = 0.1f;
                        else if (GameInput.IsKeyDown(Keys.LeftControl) || GameInput.IsKeyDown(Keys.RightControl)) mul = 10f;
                        OnScrub?.Invoke((x - _lastX) * mul);
                    }
                    _lastX = x;
                    return;
                }

                if (_scrubbing)
                    OnScrubEnd?.Invoke();
                _armed = false;
                _scrubbing = false;
                if (GameUI.MouseLockedControl == this)
                    GameUI.MouseLockedControl = null;
            }

            public override void OnRender(Draw2D renderer, Font? font)
            {
                var theme = GameUI.CurrentTheme;
                if (theme.FlatChrome)
                {
                    // Dark neutral chip matching the panel; the axis colour is a thin top line.
                    Vector4 fill = theme.PropRowLabelBgColor;
                    fill.W = 1f;
                    if (_scrubbing) fill = Vector4.Lerp(fill, theme.PropHeaderHoverColor, 0.6f);
                    else if (_isHovered) fill = Vector4.Lerp(fill, theme.PropHeaderHoverColor, 0.3f);
                    Vector4 letterColor = theme.PropHeaderTextColor;

                    // Full-height, square chip flush with the field beside it.
                    renderer.DrawRect(Vector2.Zero, Size, fill, null, BlendMode.Solid);
                    Vector4 axisLine = Color;
                    axisLine.W = 1f;
                    renderer.DrawRect(Vector2.Zero, new Vector2(2f, Size.Y), axisLine, null, BlendMode.Solid);

                    Font? drawFont = font ?? theme.Font ?? GameUI.CurrentFont;
                    if (drawFont != null && Axis != ' ')
                    {
                        // Cached: the letter string and its measured size used to be rebuilt every frame.
                        if (_letterAxis != Axis || !ReferenceEquals(_letterFont, drawFont))
                        {
                            _letter = Axis.ToString();
                            _letterSize = drawFont.MeasureString(_letter, 0.66f);
                            _letterAxis = Axis; _letterFont = drawFont;
                        }
                        string letter = _letter!;
                        float ts = 0.66f;
                        Vector2 m = _letterSize;
                        float cx = (Size.X - m.X) * 0.5f + 1f;
                        float cy = (Size.Y - drawFont.Height * ts) * 0.5f + drawFont.Ascent * ts;
                        // Second pass offset by 0.5px for a heavier stroke.
                        drawFont.DrawString(renderer, letter, new Vector2(cx, cy), ts, letterColor);
                        drawFont.DrawString(renderer, letter, new Vector2(cx + 0.5f, cy), ts, letterColor);
                    }
                    return;
                }
                renderer.DrawRect(Vector2.Zero, Size, Color, null);
            }
        }

        private class HighlightedTextLabel : TextLabel  
        {
            public string HighlightText { get; set; } = "";
            public Vector4 HighlightColor { get; set; } = new Vector4(1, 1, 0, 0.3f);

            /// <summary>
            /// Label drag-to-scrub (Unity / Unreal numeric labels). Delta is in pixels, already
            /// scaled: Shift = fine (×0.1), Ctrl = coarse (×10).
            /// </summary>
            public Action? OnScrubStart { get; set; }
            public Action<float>? OnScrub { get; set; }
            public Action? OnScrubEnd { get; set; }
            public bool IsScrubbing => _scrubbing;

            private bool _armed;
            private bool _scrubbing;
            private float _pressX;
            private float _lastX;

            public override void OnMouseDown(MouseButton button)
            {
                base.OnMouseDown(button);
                if (button != MouseButton.Left || OnScrub == null)
                    return;
                _armed = true;
                _pressX = GameInput.MousePosition.X;
                _lastX = _pressX;
                GameUI.MouseLockedControl = this;
            }

            public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
            {
                base.OnUpdate(args);
                if (OnScrub != null)
                    CursorKind = (_isHovered || _scrubbing) ? UICursorKind.SizeWestEast : null;
                if (!_armed)
                    return;

                if (GameInput.IsButtonDown((int)MouseButton.Left))
                {
                    float x = GameInput.MousePosition.X;
                    if (!_scrubbing && Math.Abs(x - _pressX) > 3f)
                    {
                        _scrubbing = true;
                        OnScrubStart?.Invoke();
                    }
                    if (_scrubbing && x != _lastX)
                    {
                        float mul = 1f;
                        if (GameInput.IsKeyDown(Keys.LeftShift) || GameInput.IsKeyDown(Keys.RightShift)) mul = 0.1f;
                        else if (GameInput.IsKeyDown(Keys.LeftControl) || GameInput.IsKeyDown(Keys.RightControl)) mul = 10f;
                        OnScrub?.Invoke((x - _lastX) * mul);
                    }
                    _lastX = x;
                    return;
                }

                if (_scrubbing)
                    OnScrubEnd?.Invoke();
                _armed = false;
                _scrubbing = false;
                if (GameUI.MouseLockedControl == this)
                    GameUI.MouseLockedControl = null;
            }

            public override void OnRender(Draw2D renderer, Font? font)
            {
                Vector4 restColor = TextColor;
                if (_scrubbing && GameUI.CurrentTheme.FlatChrome)
                    TextColor = GameUI.CurrentTheme.ButtonSelectedBorderColor;
                try { RenderLabel(renderer, font); }
                finally { TextColor = restColor; }
            }

            private void RenderLabel(Draw2D renderer, Font? font)
            {

                if (string.IsNullOrEmpty(HighlightText) || string.IsNullOrEmpty(Text) || font == null)
                {
                    base.OnRender(renderer, font);
                    return;
                }

                if (GameUI.CurrentTheme.FlatChrome)
                {
                    Vector4 a = GameUI.CurrentTheme.ButtonSelectedBorderColor;
                    HighlightColor = new Vector4(a.X, a.Y, a.Z, 0.30f);
                }

                string lowerText = Text.ToLower();
                string lowerHighlight = HighlightText.ToLower();
                int index = lowerText.IndexOf(lowerHighlight);

                if (index >= 0)
                {
                    // Draw highlight box
                    string before = Text.Substring(0, index);
                    string match = Text.Substring(index, HighlightText.Length);
                    Vector2 beforeSize = font.MeasureString(before, TextScale);
                    Vector2 matchSize = font.MeasureString(match, TextScale);
                    float x0 = LeftPadding;
                    if (HorizontalAlignment == UIAlignment.Right)
                        x0 = Math.Max(0f, Size.X - font.MeasureString(Text, TextScale).X);
                    else if (HorizontalAlignment == UIAlignment.Center)
                        x0 = Math.Max(0f, (Size.X - font.MeasureString(Text, TextScale).X) * 0.5f);
                    
                    if (GameUI.CurrentTheme.FlatChrome)
                        renderer.DrawRoundedRect(new Vector2(x0 + beforeSize.X - 1f, 1f), new Vector2(matchSize.X + 2f, Size.Y - 2f), HighlightColor, 3f);
                    else
                        renderer.DrawRect(new Vector2(x0 + beforeSize.X, 0), new Vector2(matchSize.X, Size.Y), HighlightColor, null);
                }

                base.OnRender(renderer, font);
            }
        }

        private class ColorSwatch : UIControl
        {
            public Vector4 Color { get; set; }
            public Action? OnClick { get; set; }

            public override void OnMouseDown(MouseButton button)
            {
                base.OnMouseDown(button);
                if (button == MouseButton.Left) OnClick?.Invoke();
            }

            public override void OnRender(Draw2D renderer, Font? font)
            {
                var theme = GameUI.CurrentTheme;
                if (theme.FlatChrome)
                {
                    // Left half opaque; right half over a checker so alpha stays readable.
                    float half = Size.X * 0.5f;
                    float q = Size.Y * 0.5f;
                    Vector2 rPos = new Vector2(half, 1f);
                    Vector2 rSize = new Vector2(Size.X - half - 1f, Size.Y - 2f);
                    renderer.DrawRoundedRect(Vector2.Zero, Size, new Vector4(Color.X, Color.Y, Color.Z, 1f), 3f);
                    renderer.DrawRect(rPos, rSize, new Vector4(0.86f, 0.86f, 0.86f, 1f), null);
                    renderer.DrawRect(rPos, new Vector2(rSize.X, q - 1f), new Vector4(0.56f, 0.56f, 0.56f, 1f), null);
                    renderer.DrawRect(rPos, rSize, Color, null);
                    renderer.DrawRoundedRectOutline(Vector2.Zero, Size, _isHovered ? theme.ButtonSelectedBorderColor : theme.InputBorderColor, 3f, 1f);
                    return;
                }
                renderer.DrawRect(Vector2.Zero, Size, Color, null);
                renderer.DrawRectOutline(Vector2.Zero, Size, new Vector4(1, 1, 1, 0.5f), 1.0f);
            }
        }

        private void OpenColorPicker(PropertyData prop, ColorSwatch swatch)
        {
            // Calculate screen-space position using world matrix to support 3D transformation
            Matrix4 worldM = swatch.GetWorldMatrix();
            Vector4 localPos = new Vector4(20, -100, 0, 1);
            Vector4 screenPos4 = localPos * worldM;
            
            float invW = 1.0f / (screenPos4.W != 0 ? screenPos4.W : 1.0f);
            Vector2 targetPos = new Vector2(screenPos4.X * invW, screenPos4.Y * invW);

            var picker = new IColorPicker { Color = swatch.Color, Position = targetPos };
            object? oldValue = prop.GetValue(_target);
            CaptureMultiEditBaselines(prop);
            picker.OnColorChanged = (c) => {
                object newValue = (prop.PropertyType == typeof(Vector3)) ? new Vector3(c.X, c.Y, c.Z) : c;
                WritePropertyToAllTargets(prop, newValue);
                swatch.Color = c;
            };
            picker.OnClose = () => {
                object? newValue = prop.GetValue(_target);
                if (ShouldCommitPropertyChange(prop, oldValue, newValue))
                {
                    var targetObj = prop.TargetObject ?? _target;
                    if (prop.Info != null)
                        PushPropertyChange(prop, targetObj, oldValue, newValue);
                    else
                        WritePropertyToAllTargets(prop, newValue);
                }
                else
                {
                    ClearMultiEditBaselines();
                }
            };
            OwnerUI?.AddEditorControl(picker);
        }

        private static string GetPropertyDisplayName(PropertyData prop)
        {
            var displayName = prop.Info?.GetCustomAttribute<System.ComponentModel.DisplayNameAttribute>()?.DisplayName;
            string name = !string.IsNullOrWhiteSpace(displayName)
                ? displayName
                : FormatDisplayName(prop.Name);
            return GameUI.L(name);
        }

        private const float PropertyLabelLeftPadding = 15f;
        private const float PropertyLabelMinLeftPadding = 4f;
        private const float PropertyPinGutter = 22f;
        private const float PropertyLabelValueGap = 5f;
        private const float PropertyMinValueWidth = 96f;
        private const float PropertyDefaultLabelColumn = 160f;
        private const float PropertyLabelTextScale = 0.68f;

        private static float MeasurePropertyLabelText(string labelText)
        {
            Font? font = GameUI.CurrentFont ?? GameUI.CurrentTheme?.Font;
            if (font == null || string.IsNullOrEmpty(labelText))
                return 0f;
            // +1px slack so rounding / hinting does not clip the last glyph.
            return font.MeasureString(labelText, PropertyLabelTextScale).X + 1f;
        }

        /// <summary>
        /// Label column width so value controls start at least <see cref="PropertyLabelValueGap"/>
        /// px after the measured property name (Inter and long DisplayName-safe).
        /// Capped so the value side keeps <see cref="PropertyMinValueWidth"/>.
        /// </summary>
        private static float ComputePropertyLabelColumnWidth(string labelText, float rowWidth)
        {
            float measured = MeasurePropertyLabelText(labelText);
            bool flat = GameUI.CurrentTheme.FlatChrome;
            float reserve = flat ? PropertyPinGutter : PropertyLabelValueGap;
            float needed = PropertyLabelLeftPadding + measured + reserve;
            float maxCol = Math.Max(64f, rowWidth - PropertyMinValueWidth);
            return Math.Min(needed, maxCol);
        }

        /// <summary>
        /// Prefer the default left pad; when the name would clip against the value/pin edge,
        /// slide the label left (down to <see cref="PropertyLabelMinLeftPadding"/>).
        /// </summary>
        private static float ResolvePropertyLabelLeftPad(float measuredText, float labelWidth, float rightReserve)
        {
            float needed = PropertyLabelLeftPadding + measuredText + rightReserve;
            if (needed <= labelWidth + 0.5f)
                return PropertyLabelLeftPadding;
            return Math.Max(PropertyLabelMinLeftPadding, labelWidth - rightReserve - measuredText);
        }

        private void EnsureCategoryExpansionDefault(string catName, int categoryCount)
        {
            // Tools → Settings binds one left-rail category via CategoryFilter. That page
            // must open immediately — otherwise the user picks the category, then still
            // has to click the property-section header to see the fields.
            if (!string.IsNullOrEmpty(CategoryFilter)
                && string.Equals(catName, CategoryFilter, StringComparison.OrdinalIgnoreCase))
            {
                _categoryExpanded[catName] = true;
                return;
            }

            if (_categoryExpanded.ContainsKey(catName))
                return;
            // Dense composite FX (explosions) create many emitter categories. Expanding
            // all of them by default exhausts Draw2D's per-frame VBO and blanks the UI.
            bool keepOpen =
                categoryCount <= 4
                || catName.Equals("Particle FX Control", StringComparison.OrdinalIgnoreCase)
                || catName.Equals("Transform", StringComparison.OrdinalIgnoreCase)
                || catName.Equals("Particle FX", StringComparison.OrdinalIgnoreCase)
                || catName.StartsWith("Item ", StringComparison.OrdinalIgnoreCase);
            if (catName.Equals("Node", StringComparison.OrdinalIgnoreCase))
                keepOpen = false;
            _categoryExpanded[catName] = keepOpen;
        }

        /// <summary>Material and logic graphs edit pins on the node, not as property lists.</summary>
        private bool IsHiddenGraphPinList(PropertyInfo prop)
        {
            if (prop.Name is not ("Inputs" or "Outputs"))
                return false;
            if (prop.DeclaringType != typeof(EditorNode) || _target == null)
                return false;
            for (var type = _target.GetType(); type != null; type = type.BaseType)
            {
                if (type.Name is "MaterialNode" or "LogicNode")
                    return true;
            }
            return false;
        }

        private void ComputeSharedLabelColumn(Dictionary<string, List<PropertyData>> categories, List<string> names)
        {
            float rowW = Math.Max(200f, _propertiesContainer.Size.X - 20f);
            bool flat = GameUI.CurrentTheme.FlatChrome;
            float col = flat ? 0f : PropertyDefaultLabelColumn;
            foreach (var catName in names)
            {
                if (!string.IsNullOrEmpty(CategoryFilter)
                    && !string.Equals(catName, CategoryFilter, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (flat && _categoryExpanded.TryGetValue(catName, out bool open) && !open)
                    continue;
                if (!categories.TryGetValue(catName, out var list))
                    continue;
                foreach (var prop in list)
                    col = Math.Max(col, ComputePropertyLabelColumnWidth(GetPropertyDisplayName(prop), rowW));
            }
            if (flat && col < 1f)
                col = PropertyLabelLeftPadding + PropertyPinGutter + 48f;
            float maxCol = Math.Max(64f, rowW - PropertyMinValueWidth);
            _labelColumn = Math.Min(col, maxCol);
        }

        private static void MarkMeshMaterialOverride(object targetObj, Vivid3D.Draw.Material? material, string propertyName)
        {
            if (propertyName != nameof(StaticMeshComponent.Material) &&
                propertyName != nameof(SkeletalMeshComponent.Material))
                return;

            if (targetObj is StaticMeshComponent sm)
                sm.HasCustomMaterial = material != null;
            else if (targetObj is SkeletalMeshComponent sk)
                sk.HasCustomMaterial = material != null;
        }

        private bool TryAssignMaterialToProperty(PropertyData prop, AssetPreviewControl preview, string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                return false;

            string normalizedPath = Vivid3D.Core.ResourceManager.NormalizePath(path);
            var loadedMat = Vivid3D.Core.ResourceManager.LoadMaterial(normalizedPath);
            if (loadedMat == null && !string.Equals(normalizedPath, path, StringComparison.OrdinalIgnoreCase))
                loadedMat = Vivid3D.Core.ResourceManager.LoadMaterial(path);
            if (loadedMat == null)
            {
                string physicalPath = Vivid3D.Core.ResourceManager.GetPath(normalizedPath);
                if (!string.Equals(physicalPath, normalizedPath, StringComparison.OrdinalIgnoreCase))
                    loadedMat = Vivid3D.Core.ResourceManager.LoadMaterial(physicalPath);
            }
            if (loadedMat == null)
            {
                Console.WriteLine($"[IPropertiesEditor] Failed to load material from '{path}' (normalized: '{normalizedPath}')");
                return false;
            }

            var targetObjLocal = prop.TargetObject ?? _target;
            if (targetObjLocal is not NodeComponent meshComp)
            {
                Console.WriteLine($"[IPropertiesEditor] Material drop target is not a mesh component: {targetObjLocal?.GetType().Name ?? "null"}");
                return false;
            }

            var matProp = prop.Info ?? targetObjLocal.GetType().GetProperty("Material");
            if (matProp == null || !matProp.CanWrite)
                return false;

            object? oldVal = matProp.GetValue(targetObjLocal);
            if (Equals(oldVal, loadedMat))
            {
                MarkMeshMaterialOverride(meshComp, loadedMat, matProp.Name);
                ProceduralMaterialPersistence.SyncNodePath(meshComp.Owner, loadedMat);
                preview.AssetPath = Vivid3D.Core.ResourceManager.NormalizePath(loadedMat.FilePath ?? normalizedPath);
                preview.IgnoreSyncFrames = 8;
                _materialAssignCooldown = 8;
                return true;
            }

            Vivid3D.Core.HistoryManager.Push(
                new Vivid3D.Core.PropertyChangeCommand(targetObjLocal, matProp, oldVal, loadedMat));
            MarkMeshMaterialOverride(meshComp, loadedMat, matProp.Name);
            ProceduralMaterialPersistence.SyncNodePath(meshComp.Owner, loadedMat);
            OnMeshMaterialAssigned?.Invoke(meshComp);

            _defaultValues[(targetObjLocal, matProp.Name)] = loadedMat;

            string displayPath = Vivid3D.Core.ResourceManager.NormalizePath(loadedMat.FilePath ?? normalizedPath);
            preview.AssetPath = displayPath;
            preview.IgnoreSyncFrames = 8;
            _materialAssignCooldown = 8;

            Console.WriteLine($"[IPropertiesEditor] Assigned material '{displayPath}' to {meshComp.GetType().Name} on '{meshComp.Owner?.Name ?? "?"}'");
            return true;
        }

        private class PropertyRow : UIControl
        {
            public PropertyRowBackground? Bg { get; set; }
            /// <summary>Fast GUI: rows far outside the scroll viewport skip their per-frame update (set by the editor).</summary>
            public Func<UIControl, bool>? NearViewport;

            public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
            {
                if (UIControl.FastGuiEnabled && NearViewport != null && !NearViewport(this))
                    return;
                base.OnUpdate(args);
            }

            public override bool ProcessInput(bool inputConsumed = false)
            {
                // Off-screen rows (outside the scroll viewport + margin) cannot be hit: skip their input walk.
                if (UIControl.FastGuiEnabled && NearViewport != null && !NearViewport(this))
                    return inputConsumed;
                UpdateLocalMouseHit();
                if (!inputConsumed && Bg != null && Bg.OnPinClick != null
                    && Vivid3D.Input.GameInput.IsButtonPressed((int)MouseButton.Left)
                    && Bg.IsPinHit(LocalMouseHit))
                {
                    Bg.OnPinClick.Invoke();
                    return true;
                }

                // Claim sticky drop target before children run so release on label/preview
                // still completes against this row instead of a no-op chrome control.
                void ClaimStickyIfAccepting()
                {
                    if (GameUI.DragData == null || GameUI.DragData is IWindow || Bg == null)
                        return;
                    if (!UpdateLocalMouseHit())
                        return;
                    if (!Bg.IsDragOver)
                        Bg.OnDragEnter(GameUI.DragData);
                    if (Bg.IsDragOver)
                        GameUI.DragDropTarget = Bg;
                }

                ClaimStickyIfAccepting();
                bool result = base.ProcessInput(inputConsumed);
                ClaimStickyIfAccepting();
                return result;
            }

            public override void OnDragEnter(object data)
            {
                if (Bg != null) Bg.OnDragEnter(data);
                else base.OnDragEnter(data);
            }
            public override void OnDragLeave(object data)
            {
                if (Bg != null) Bg.OnDragLeave(data);
                else base.OnDragLeave(data);
            }
            public override void OnDrop(object data)
            {
                if (Bg != null) Bg.OnDrop(data);
                else base.OnDrop(data);
            }
        }

        private class PropertyRowBackground : UIControl
        {
            public float LabelWidth { get; set; }
            public Action? OnRightClick { get; set; }
            public bool IsModified { get; set; }

            public Action? OnResetClick { get; set; }
            public bool IsPinned { get; set; }
            public Action? OnPinClick { get; set; }

            public Action<object>? OnDragEnterAction { get; set; }
            public Action<object>? OnDragLeaveAction { get; set; }
            public Action<object>? OnDropAction { get; set; }
            public bool IsDragOver { get; set; }

            public override void OnDragEnter(object data)
            {
                OnDragEnterAction?.Invoke(data);
                if (IsDragOver)
                    GameUI.DragDropTarget = this;
            }

            public override void OnDragLeave(object data)
            {
                // Label / value controls sit on top of this full-row background. When they take
                // hover, ProcessInput clears our hover and fires OnDragLeave even though the
                // pointer is still inside the row — keep the drop highlight until we truly leave.
                if (UpdateLocalMouseHit())
                    return;
                if (Parent is PropertyRow row && row.UpdateLocalMouseHit())
                    return;
                OnDragLeaveAction?.Invoke(data);
            }

            public override void OnDrop(object data)
            {
                // Keep DragData available for OnDropAction; EndDrag after handlers run.
                OnDropAction?.Invoke(data);
                if (GameUI.DragData != null)
                    GameUI.EndDrag();
            }

            public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
            {
                base.OnUpdate(args);
                _frameDt = Math.Clamp((float)args.Time, 0.0001f, 0.1f);
                if (IsDragOver && GameUI.DragData == null)
                    IsDragOver = false;
            }

            public override void OnMouseDown(MouseButton button)
            {
                base.OnMouseDown(button);
                if (button == MouseButton.Right) OnRightClick?.Invoke();
                
                if (button == MouseButton.Left)
                {
                    Vector2 mousePos = LocalMouseHit;
                    if (OnPinClick != null && IsPinHit(mousePos))
                    {
                        OnPinClick.Invoke();
                        return;
                    }
                    if (IsModified)
                    {
                        float hitW = GameUI.CurrentTheme.FlatChrome ? 14f : 8f;
                        if (mousePos.X >= 0 && mousePos.X <= hitW)
                            OnResetClick?.Invoke();
                    }
                }
            }

            private float _frameDt = 1f / 60f;
            private float _hoverT;
            private float _focusT;
            private float _resetHoverT;

            private bool HasFocusedChild()
            {
                UIControl? focused = GameUI.FocusedControl;
                while (focused != null && focused != this)
                {
                    if (focused.Parent == this || focused.Parent?.Parent == this) return true;
                    focused = focused.Parent;
                }
                return false;
            }

            private bool RowHovered()
            {
                if (IsHovered) return true;
                return Parent is PropertyRow row && row.IsMouseWithinBounds();
            }

            private void RenderFlat(Draw2D renderer)
            {
                var theme = GameUI.CurrentTheme;
                float dt = _frameDt;
                bool hovered = RowHovered() && !IsDragOver;
                bool focused = HasFocusedChild();
                bool resetHot = IsModified && IsHovered && LocalMouseHit.X >= 0 && LocalMouseHit.X <= 14f;
                _hoverT = UIAnim.Approach(_hoverT, hovered ? 1f : 0f, dt, UIAnim.Fast);
                _focusT = UIAnim.Approach(_focusT, focused ? 1f : 0f, dt, UIAnim.Fast);
                _resetHoverT = UIAnim.Approach(_resetHoverT, resetHot ? 1f : 0f, dt, UIAnim.Fast);
                bool pinHot = hovered && IsPinHit(LocalMouseHit);
                if (resetHot || pinHot) CursorKind = UICursorKind.Hand;
                else if (CursorKind == UICursorKind.Hand) CursorKind = null;

                // Full row split: quieter name column + brighter value column (pro inspector ramp).
                float labelW = Math.Clamp(LabelWidth, 0f, Size.X);
                if (labelW > 0.5f)
                    renderer.DrawRect(Vector2.Zero, new Vector2(labelW, Size.Y), theme.PropRowLabelBgColor, null);
                float valueW = Size.X - labelW;
                if (valueW > 0.5f)
                    renderer.DrawRect(new Vector2(labelW, 0f), new Vector2(valueW, Size.Y), theme.PropRowValueBgColor, null);

                // Single hairline between rows (rows are packed with no gap).
                Vector4 rowLine = theme.PropRowValueBgColor;
                renderer.DrawRect(Vector2.Zero, new Vector2(Size.X, 1f), new Vector4(rowLine.X * 0.6f, rowLine.Y * 0.6f, rowLine.Z * 0.6f, 1f), null);

                Vector4 accent = theme.ButtonSelectedBorderColor;
                Vector4 wash = theme.PropHeaderHoverColor;
                Vector2 inset = new Vector2(4f, 1f);
                Vector2 pillSize = new Vector2(Size.X - 8f, Size.Y - 2f);

                if (_hoverT > 0.01f)
                    renderer.DrawRoundedRect(inset, pillSize, new Vector4(wash.X, wash.Y, wash.Z, wash.W * 0.55f * _hoverT), 5f);
                if (_focusT > 0.01f)
                {
                    renderer.DrawRoundedRect(inset, pillSize, new Vector4(accent.X, accent.Y, accent.Z, (theme.IsLight ? 0.07f : 0.10f) * _focusT), 5f);
                    renderer.DrawRoundedRect(new Vector2(4f, 4f), new Vector2(2f, Size.Y - 8f), new Vector4(accent.X, accent.Y, accent.Z, _focusT), 1f);
                }

                if (IsModified)
                {
                    // Persistent dot, plus a reset arrow while the pointer is on the row.
                    float cy = Size.Y * 0.5f;
                    renderer.DrawRoundedRect(new Vector2(3f, cy - 3f), new Vector2(6f, 6f), accent, 3f);
                    if (_resetHoverT > 0.01f)
                        renderer.DrawRoundedRect(new Vector2(1f, cy - 7f), new Vector2(13f, 14f), new Vector4(accent.X, accent.Y, accent.Z, 0.22f * _resetHoverT), 4f);
                    if (_hoverT > 0.05f || _resetHoverT > 0.05f)
                    {
                        float glyphA = 0.35f + 0.65f * Math.Max(_hoverT, _resetHoverT);
                        DrawResetGlyph(renderer, new Vector2(7.5f, cy), new Vector4(accent.X, accent.Y, accent.Z, glyphA));
                    }
                }

                if (IsDragOver)
                {
                    renderer.DrawRoundedRect(inset, pillSize, new Vector4(accent.X, accent.Y, accent.Z, 0.18f), 5f);
                    renderer.DrawRoundedRectOutline(inset, pillSize, accent, 5f, 1.5f);
                }

                // Decorator only when pinned or the row is hot (Blender keyframe dot).
                bool showPin = IsPinned || _hoverT > 0.08f;
                if (showPin)
                {
                    float pinA = IsPinned ? 0.95f : (0.35f + 0.55f * _hoverT);
                    Vector4 pinCol = IsPinned
                        ? new Vector4(accent.X, accent.Y, accent.Z, pinA)
                        : new Vector4(theme.PropListHeaderTextColor.X, theme.PropListHeaderTextColor.Y, theme.PropListHeaderTextColor.Z, pinA);
                    Vector2 pinC = PinCenter();
                    if (pinHot)
                        renderer.DrawRoundedRect(pinC - new Vector2(8f, 8f), new Vector2(16f, 16f),
                            new Vector4(accent.X, accent.Y, accent.Z, 0.16f), 4f);
                    DrawPinStar(renderer, pinC, 4.4f, pinCol);
                }
            }

            internal bool IsPinHit(Vector2 p)
            {
                Vector2 c = PinCenter();
                return p.X >= c.X - 10f && p.X <= c.X + 10f && p.Y >= 0f && p.Y <= Size.Y;
            }

            private Vector2 PinCenter()
            {
                float x = GameUI.CurrentTheme.FlatChrome
                    ? LabelWidth - PropertyPinGutter * 0.5f
                    : LabelWidth - 9f;
                return new Vector2(x, Size.Y * 0.5f);
            }

            private static void DrawPinStar(Draw2D renderer, Vector2 c, float r, Vector4 color)
            {
                Vector2 Pt(int i)
                {
                    float a = -MathF.PI * 0.5f + i * (MathF.PI * 2f / 5f);
                    return c + new Vector2(MathF.Cos(a), MathF.Sin(a)) * r;
                }
                for (int i = 0; i < 5; i++)
                    renderer.DrawLine(Pt(i), Pt((i + 2) % 5), color, 1.25f);
            }

            private static void DrawResetGlyph(Draw2D renderer, Vector2 c, Vector4 color)
            {
                // Counter-clockwise arc with an arrow head (Unreal-style "reset to default").
                const float r = 3.6f;
                Vector2 prev = c + new Vector2(r, 0f);
                for (int i = 1; i <= 7; i++)
                {
                    float a = -i / 7f * MathF.PI * 1.45f;
                    Vector2 p = c + new Vector2(MathF.Cos(a) * r, MathF.Sin(a) * r);
                    renderer.DrawLine(prev, p, color, 1.3f);
                    prev = p;
                }
                Vector2 tip = c + new Vector2(r, 0f);
                renderer.DrawLine(tip, tip + new Vector2(-2.2f, -1.6f), color, 1.3f);
                renderer.DrawLine(tip, tip + new Vector2(1.6f, -2.2f), color, 1.3f);
            }

            public override void OnRender(Draw2D renderer, Font? font)
            {
                if (GameUI.CurrentTheme.FlatChrome)
                {
                    RenderFlat(renderer);
                    return;
                }

                // Label area (Dark integrated grey)
                renderer.DrawRect(Vector2.Zero, new Vector2(LabelWidth, Size.Y), GameUI.CurrentTheme.PropRowLabelBgColor, null);
                
                // Value area (Professional dark grey) - Matches row width
                renderer.DrawRect(new Vector2(LabelWidth, 0), new Vector2(Size.X - LabelWidth, Size.Y), GameUI.CurrentTheme.PropRowValueBgColor, null);

                // Row highlight on hover (after opaque fills so it stays visible)
                if (IsHovered && !IsDragOver)
                {
                    renderer.DrawRect(Vector2.Zero, Size, new Vector4(0.4f, 0.6f, 1.0f, 0.08f), null);
                }

                // Focus Glow
                bool hasFocusedChild = false;
                UIControl? focused = GameUI.FocusedControl;
                while (focused != null && focused != this)
                {
                    if (focused.Parent == this || focused.Parent?.Parent == this) { hasFocusedChild = true; break; }
                    focused = focused.Parent;
                }

                if (hasFocusedChild)
                {
                    renderer.DrawRect(Vector2.Zero, Size, new Vector4(0.3f, 0.5f, 1.0f, 0.15f), null);
                    renderer.DrawRect(new Vector2(0, 0), new Vector2(2, Size.Y), new Vector4(0.3f, 0.5f, 1.0f, 1.0f), null);
                }

                // Modified indicator (Blue vertical bar)
                if (IsModified)
                {
                    renderer.DrawRect(new Vector2(1, 2), new Vector2(3, Size.Y - 4), new Vector4(0.2f, 0.5f, 1.0f, 1.0f), null);
                }

                // Compatible drag-over: fill + outline on top of row chrome
                if (IsDragOver)
                {
                    var accent = GameUI.CurrentTheme.EnumBorderHoverColor;
                    renderer.DrawRect(Vector2.Zero, Size, new Vector4(accent.X, accent.Y, accent.Z, 0.22f), null);
                    renderer.DrawRectOutline(Vector2.Zero, Size, accent, 1.5f);
                }

                // Separator lines (Softer)
                renderer.DrawRect(new Vector2(LabelWidth, 0), new Vector2(1, Size.Y), new Vector4(0.0f, 0.0f, 0.0f, 0.1f), null);
                renderer.DrawRect(new Vector2(0, Size.Y - 1), new Vector2(Size.X, 1), new Vector4(0.0f, 0.0f, 0.0f, 0.05f), null);
            }
        }

        /// <summary>
        /// Wire the full property row background so drops on the title, preview box, or path
        /// field all go through the same accept/assign handlers.
        /// </summary>
        private static void WireRowDrop(
            PropertyRowBackground bg,
            Func<object, bool> canAccept,
            Action<object> onDrop)
        {
            bg.OnDragEnterAction = (data) =>
            {
                if (canAccept(data))
                    bg.IsDragOver = true;
            };
            bg.OnDragLeaveAction = (_) => bg.IsDragOver = false;
            bg.OnDropAction = (data) =>
            {
                bg.IsDragOver = false;
                if (canAccept(data))
                    onDrop(data);
            };
        }

        private static bool IsSceneNodeNameStringProperty(PropertyData prop)
        {
            if (prop.PropertyType != typeof(string))
                return false;

            string name = prop.Name;
            return name.Equals("ObjectPath", StringComparison.OrdinalIgnoreCase)
                   || name.Equals("ObjectName", StringComparison.OrdinalIgnoreCase)
                   || name.EndsWith("NodeName", StringComparison.OrdinalIgnoreCase)
                   || name.EndsWith("NodePath", StringComparison.OrdinalIgnoreCase);
        }

        private void ApplyStringPropertyDrop(PropertyData prop, string path)
        {
            if ((prop.Name.Equals("CollisionFxPath", StringComparison.OrdinalIgnoreCase)
                    || prop.Name.Equals("FireVfxPath", StringComparison.OrdinalIgnoreCase)) &&
                !Vivid3D.World.ParticleFXNode.IsParticleFxPath(path))
                return;

            if ((prop.Name.Equals("CollisionSoundPath", StringComparison.OrdinalIgnoreCase)
                    || prop.Name.Equals("FirePrimarySoundPath", StringComparison.OrdinalIgnoreCase)
                    || prop.Name.Equals("FireSecondarySoundPath", StringComparison.OrdinalIgnoreCase)) &&
                !Vivid3D.World.SoundNode.IsAudioPath(path))
                return;

            if (prop.Name.Equals("KeypadKeySound", StringComparison.OrdinalIgnoreCase) &&
                !Vivid3D.World.SoundNode.IsAudioPath(path))
                return;

            if ((prop.Name.Equals("KeypadErrorSound", StringComparison.OrdinalIgnoreCase)
                    || prop.Name.Equals("KeypadSuccessSound", StringComparison.OrdinalIgnoreCase)) &&
                !Vivid3D.World.SoundNode.IsAudioPath(path))
                return;

            object? oldVal = prop.GetValue(_target);
            string normalized = Vivid3D.Core.ResourceManager.NormalizePath(path);
            CaptureMultiEditBaselines(prop);
            if (!ShouldCommitPropertyChange(prop, oldVal, normalized))
            {
                ClearMultiEditBaselines();
                return;
            }
            WritePropertyToAllTargets(prop, normalized);
            var targetObjLocal = prop.TargetObject ?? _target;
            if (prop.Info != null)
                PushPropertyChange(prop, targetObjLocal, oldVal, normalized);
            RebuildUI();
        }

        private static bool IsImageExtension(string? ext)
        {
            if (string.IsNullOrEmpty(ext)) return false;
            ext = ext.ToLowerInvariant();
            return ext is ".png" or ".jpg" or ".jpeg" or ".tga" or ".bmp";
        }

        private static bool TryGetDragExtension(object data, out string ext, out DragContent? content)
        {
            content = null;
            ext = "";
            if (data is not DragContent dc || dc.IsFolder)
                return false;
            content = dc;
            ext = dc.Extension;
            if (string.IsNullOrEmpty(ext))
                ext = System.IO.Path.GetExtension(dc.FilePath);
            ext = (ext ?? "").ToLowerInvariant();
            return !string.IsNullOrEmpty(ext);
        }

        private static bool CanAcceptImageDrag(object data)
        {
            return TryGetDragExtension(data, out string ext, out _) && IsImageExtension(ext);
        }

        private static string[] GetAcceptedExtensionsForProperty(PropertyData prop)
        {
            string name = prop.Name;
            if (name.Equals("StartEvent", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith("EventPath", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("EventPath", StringComparison.OrdinalIgnoreCase))
                return new[] { ".event" };

            if (name.Equals("ConversationUI", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("ConversationPath", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("KeypadUI", StringComparison.OrdinalIgnoreCase))
                return new[] { ".ui", ".conv" };

            if (name.Equals("MusicPath", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("AudioPath", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("FileName", StringComparison.OrdinalIgnoreCase))
                return new[] { ".wav", ".mp3" };

            if (name.Equals("PrefabPath", StringComparison.OrdinalIgnoreCase))
                return new[] { ".json", ".prefab" };

            if (name.EndsWith("MeshPath", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Shield Mesh", StringComparison.OrdinalIgnoreCase))
                return new[] { ".fbx", ".obj" };

            if (name.EndsWith("FXPath", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("PFXPath", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("CollisionFxPath", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("FireVfxPath", StringComparison.OrdinalIgnoreCase))
                return new[] { ".particlefx.json", ".pfx", ".json" };

            if (name.Equals("CollisionSoundPath", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("FirePrimarySoundPath", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("FireSecondarySoundPath", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("KeypadKeySound", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("KeypadErrorSound", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("KeypadSuccessSound", StringComparison.OrdinalIgnoreCase))
                return new[] { ".wav", ".mp3" };

            if (name.Equals("CinematicPath", StringComparison.OrdinalIgnoreCase))
                return new[] { ".cine", ".json" };

            if (name.Equals("ScenePath", StringComparison.OrdinalIgnoreCase))
                return new[] { ".scene" };

            if (name.Equals("LogicGraphPath", StringComparison.OrdinalIgnoreCase))
                return new[] { ".lgraph", ".json" };

            if (name.EndsWith("OrdersPath", StringComparison.OrdinalIgnoreCase))
                return new[] { ".aiorders.json" };

            if (name.Equals("QuestPath", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("QuestFile", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith("QuestPath", StringComparison.OrdinalIgnoreCase))
                return new[] { ".quest.json", ".json" };

            if (name.Equals("GuiFontPath", StringComparison.OrdinalIgnoreCase))
                return new[] { ".ttf", ".otf" };

            if (name.EndsWith("TexturePath", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("IconPath", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Particle Image", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(prop.Category, "Materials", StringComparison.OrdinalIgnoreCase))
                return new[] { ".png", ".jpg", ".jpeg", ".tga", ".bmp", ".cs" };

            // Generic asset-path fallback used by the preview control.
            return new[] { ".png", ".jpg", ".jpeg", ".tga", ".bmp", ".event", ".ui", ".conv",
                ".wav", ".mp3", ".fbx", ".obj", ".pfx", ".cs", ".ttf", ".otf", ".cine", ".scene", ".lgraph",
                ".quest.json", ".json" };
        }

        private static bool TryAcceptAssetPathDrop(PropertyData prop, object data, out string path)
        {
            path = "";
            if (data is not DragContent dc || dc.IsFolder)
                return false;

            string ext = dc.Extension;
            if (string.IsNullOrEmpty(ext))
                ext = System.IO.Path.GetExtension(dc.FilePath);
            ext = (ext ?? "").ToLowerInvariant();
            string filePath = dc.FilePath ?? "";

            var accepted = GetAcceptedExtensionsForProperty(prop);
            bool ok = false;
            foreach (var a in accepted)
            {
                // Compound extensions (e.g. .quest.json / .particlefx.json) — Path.GetExtension is only .json.
                if (string.Equals(a, ext, StringComparison.OrdinalIgnoreCase)
                    || filePath.EndsWith(a, StringComparison.OrdinalIgnoreCase))
                {
                    ok = true;
                    break;
                }
            }

            // QuestPath: only accept *.quest.json even when .json is listed.
            if (ok && (prop.Name.Equals("QuestPath", StringComparison.OrdinalIgnoreCase)
                || prop.Name.Equals("QuestFile", StringComparison.OrdinalIgnoreCase)
                || prop.Name.EndsWith("QuestPath", StringComparison.OrdinalIgnoreCase)))
            {
                ok = filePath.EndsWith(QuestAssetExtension, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(ext, QuestAssetExtension, StringComparison.OrdinalIgnoreCase);
            }

            // *OrdersPath: only *.aiorders.json (AI order sets from the Order Creator).
            if (ok && prop.Name.EndsWith("OrdersPath", StringComparison.OrdinalIgnoreCase))
                ok = filePath.EndsWith(".aiorders.json", StringComparison.OrdinalIgnoreCase);

            if (!ok) return false;

            path = Vivid3D.Core.ResourceManager.NormalizePath(dc.FilePath);
            return !string.IsNullOrEmpty(path);
        }

        private const string QuestAssetExtension = ".quest.json";

        private void AddPropertyRow(PropertyData prop, UIControl targetContainer, List<PropertyBinder> binders)
        {
            var propType = prop.PropertyType;
            if (propType == null) return;

            bool isUserProp = prop.GetCustomAttribute<UserPropertyAttribute>() != null;
            bool isReferenceProp = typeof(GraphNode).IsAssignableFrom(propType)
                || typeof(NodeComponent).IsAssignableFrom(propType)
                || typeof(NodeInteraction).IsAssignableFrom(propType);
            bool isList = propType.IsGenericType && propType.GetGenericTypeDefinition() == typeof(List<>);
            bool isSupported = propType == typeof(string) || propType == typeof(float) || 
                               propType == typeof(int) || propType == typeof(bool) || 
                               propType.IsEnum || propType == typeof(Vector2) || 
                               propType == typeof(Vector3) || propType == typeof(Vector4) ||
                               propType == typeof(Tex2D) ||
                               typeof(Vivid3D.Draw.Material).IsAssignableFrom(propType) ||
                               isList ||
                               isReferenceProp;

            if (!isSupported) return;


            if (isList)
            {
                if (_extraTargets.Count > 0) return;
                AddListPropertyRow(prop, targetContainer, binders);
                return;
            }

            float w = _propertiesContainer.Size.X - 20; // Increased margin
            bool isClassRef = propType == typeof(string) && prop.GetCustomAttribute<ClassReferenceAttribute>() != null;
            var multiLineAttr = propType == typeof(string) ? prop.GetCustomAttribute<MultilineTextAttribute>() : null;
            bool isMultiline = multiLineAttr != null;
            const float multiLineRowPad = 4f;
            const float multiLineLineH = 18f;
            int multiLines = isMultiline ? Math.Max(1, multiLineAttr!.Lines) : 0;
            float multiEditorH = isMultiline
                ? multiLineRowPad * 2f + multiLines * multiLineLineH
                : 0f;
            bool isAssetPath = prop.Name.EndsWith("TexturePath", StringComparison.OrdinalIgnoreCase)
                || prop.Name == "Particle Image"
                || prop.Name == "Shield Mesh"
                || prop.Name.EndsWith("MeshPath", StringComparison.OrdinalIgnoreCase)
                || prop.Name == "IconPath"
                || prop.Name.EndsWith("FXPath", StringComparison.OrdinalIgnoreCase)
                || prop.Name == "PFXPath"
                || prop.Name == "CollisionFxPath"
                || prop.Name == "FireVfxPath"
                || prop.Name == "CollisionSoundPath"
                || prop.Name == "FirePrimarySoundPath"
                || prop.Name == "FireSecondarySoundPath"
                || prop.Name == "KeypadKeySound"
                || prop.Name == "KeypadErrorSound"
                || prop.Name == "KeypadSuccessSound"
                || prop.Name.EndsWith("EventPath", StringComparison.OrdinalIgnoreCase)
                || prop.Name == "StartEvent"
                || prop.Name == "MusicPath"
                || prop.Name == "AudioPath"
                || prop.Name == "PrefabPath"
                || prop.Name == "ConversationUI"
                || prop.Name == "ConversationPath"
                || prop.Name == "KeypadUI"
                || prop.Name == "GuiFontPath"
                || prop.Name == "FileName"
                || prop.Name == "AudioPath"
                || prop.Name == "MusicPath"
                || prop.Name == "CinematicPath"
                || prop.Name == "ScenePath"
                || prop.Name == "LogicGraphPath"
                || prop.Name == "QuestPath"
                || prop.Name == "QuestFile"
                || prop.Name.EndsWith("QuestPath", StringComparison.OrdinalIgnoreCase)
                || prop.Name.EndsWith("OrdersPath", StringComparison.OrdinalIgnoreCase)
                || prop.Category == "Materials"
                || typeof(Vivid3D.Draw.Material).IsAssignableFrom(propType);
            bool compactPath = GameUI.CurrentTheme.FlatChrome
                && isAssetPath
                && !typeof(Vivid3D.Draw.Material).IsAssignableFrom(propType);
            bool largePreview = !compactPath && (isAssetPath || isClassRef || isReferenceProp || propType == typeof(Tex2D));
            float rowHeight = isMultiline
                ? multiEditorH + 4f
                : (largePreview ? 74 : (GameUI.CurrentTheme.FlatChrome ? 26 : 24));
            var row = new PropertyRow { Size = new Vector2(w, rowHeight), NearViewport = IsNearViewport };

            string formattedName = GetPropertyDisplayName(prop);
            float labelWidth = _labelColumn > 1f ? _labelColumn : ComputePropertyLabelColumnWidth(formattedName, w);

            // Background
            var display = GetDisplayValue(prop);
            object? val = display.Value;
            bool isMixed = display.IsMixed;
            var targetObj = prop.TargetObject ?? _target;
            bool isModified = !isMixed && targetObj != null && val != null
                && _defaultValues.TryGetValue((targetObj, prop.Name), out var def) && !Equals(val, def);

            var bg = new PropertyRowBackground { Position = Vector2.Zero, Size = row.Size, LabelWidth = labelWidth, IsModified = isModified };
            row.Bg = bg;
            bg.OnRightClick = () => ShowContextMenu(prop, bg);
            bg.OnResetClick = () => ResetValue(prop);
            bg.IsPinned = PropertyIsPinned(prop);
            bg.OnPinClick = () => TogglePinned(prop);
            bg.Tooltip = prop.Description;

            if (isReferenceProp)
            {
                bg.OnDragEnterAction = (data) => {
                    if (data is GraphNode node)
                    {
                        if (propType != null)
                        {
                            if (propType.IsAssignableFrom(node.GetType()))
                            {
                                bg.IsDragOver = true;
                            }
                            else if (typeof(NodeComponent).IsAssignableFrom(propType))
                            {
                                var comp = node.Components.FirstOrDefault(c => IsAssignableByTypeName(c.GetType(), propType));
                                if (comp != null)
                                {
                                    bg.IsDragOver = true;
                                }
                            }
                            else if (typeof(NodeInteraction).IsAssignableFrom(propType))
                            {
                                if (FindInteractionOnNode(node, propType) != null)
                                    bg.IsDragOver = true;
                            }
                        }
                    }
                };

                bg.OnDragLeaveAction = (data) => {
                    bg.IsDragOver = false;
                };

                bg.OnDropAction = (data) => {
                    bg.IsDragOver = false;
                    if (data is GraphNode node)
                    {
                        if (propType != null)
                        {
                            if (propType.IsAssignableFrom(node.GetType()))
                            {
                                var targetObjLocal = prop.TargetObject ?? _target;
                                object? oldVal = prop.GetValue(_target);
                                CaptureMultiEditBaselines(prop);
                                WritePropertyToAllTargets(prop, node);
                                if (prop.Info != null)
                                    PushPropertyChange(prop, targetObjLocal, oldVal, node);
                                RebuildUI();
                            }
                            else if (typeof(NodeComponent).IsAssignableFrom(propType))
                            {
                                var comp = node.Components.FirstOrDefault(c => IsAssignableByTypeName(c.GetType(), propType));
                                if (comp != null)
                                {
                                    var targetObjLocal = prop.TargetObject ?? _target;
                                    object? oldVal = prop.GetValue(_target);
                                    CaptureMultiEditBaselines(prop);
                                    WritePropertyToAllTargets(prop, comp);
                                    if (prop.Info != null)
                                        PushPropertyChange(prop, targetObjLocal, oldVal, comp);
                                    RebuildUI();
                                }
                            }
                            else if (typeof(NodeInteraction).IsAssignableFrom(propType))
                            {
                                var interaction = FindInteractionOnNode(node, propType);
                                if (interaction != null)
                                {
                                    var targetObjLocal = prop.TargetObject ?? _target;
                                    object? oldVal = prop.GetValue(_target);
                                    CaptureMultiEditBaselines(prop);
                                    WritePropertyToAllTargets(prop, interaction);
                                    if (prop.Info != null)
                                        PushPropertyChange(prop, targetObjLocal, oldVal, interaction);
                                    RebuildUI();
                                }
                            }
                        }
                    }
                };
            }

            row.AddChild(bg);
            

            // Label column — full left strip bg is drawn by PropertyRowBackground; slide left if needed
            float labelY = (rowHeight - 18) / 2f;
            var description = prop.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()?.Description;
            bool flatChrome = GameUI.CurrentTheme.FlatChrome;
            float labelRightReserve = flatChrome ? PropertyPinGutter : PropertyLabelValueGap;
            float measuredName = MeasurePropertyLabelText(formattedName);
            float labelPad = ResolvePropertyLabelLeftPad(measuredName, labelWidth, labelRightReserve);
            float labelTextWidth = Math.Max(20f, labelWidth - labelPad - labelRightReserve);
            bool nameFits = measuredName <= labelTextWidth + 0.5f;
            var label = new HighlightedTextLabel { 
                Text = formattedName, 
                HighlightText = _searchFilter,
                Position = new Vector2(labelPad, labelY), 
                Size = new Vector2(labelTextWidth, 18), 
                TextScale = PropertyLabelTextScale,
                HorizontalAlignment = UIAlignment.Left,
                TextColor = GameUI.CurrentTheme.TextColor,
                Tooltip = string.IsNullOrEmpty(description) ? null : GameUI.L(description),
                ClipsContent = !nameFits
            };
            row.AddChild(label);

            // Color Swatch Detection (RL Tint/Color fields may be null until initialized)
            if ((propType == typeof(Vector3) || propType == typeof(Vector4)) && (prop.Name.Contains("Color") || prop.Name.Contains("Tint") || prop.Name.Contains("Color4")))
            {
                Vector4 colorVal = propType == typeof(Vector3)
                    ? new Vector4(val is Vector3 v3 ? v3 : Vector3.One, 1.0f)
                    : (val is Vector4 v4 ? v4 : Vector4.One);
                var swatch = new ColorSwatch { Position = new Vector2(labelWidth + 4f, (rowHeight - 14) / 2f), Size = new Vector2(14, 14), Color = colorVal };
                swatch.OnClick = () => OpenColorPicker(prop, swatch);
                row.AddChild(swatch);
                binders.Add(new PropertyBinder { Property = prop, Control = swatch, Background = bg });
            }

            float valX = labelWidth;
            if (isAssetPath && !typeof(Vivid3D.Draw.Material).IsAssignableFrom(propType))
            {
                if (!compactPath)
                {
                    var preview = new AssetPreviewControl { Position = new Vector2(labelWidth + 5, 5), Size = new Vector2(64, 64) };
                    preview.AssetPath = val?.ToString() ?? "";
                    preview.AcceptedExtensions = GetAcceptedExtensionsForProperty(prop);
                    preview.OnPathDropped = (path) => {
                        ApplyStringPropertyDrop(prop, path);
                    };
                    row.AddChild(preview);
                    binders.Add(new PropertyBinder { Property = prop, Control = preview, TypeOverride = typeof(string), Background = bg });
                    valX += 64 + 5;
                }

                // Entire row (label / preview / path) accepts the same asset drop.
                WireRowDrop(bg, data => TryAcceptAssetPathDrop(prop, data, out _), data =>
                {
                    if (TryAcceptAssetPathDrop(prop, data, out string path))
                        ApplyStringPropertyDrop(prop, path);
                });
            }
            else if (typeof(Vivid3D.Draw.Material).IsAssignableFrom(propType))
            {
                var preview = new AssetPreviewControl { Position = new Vector2(labelWidth + 5, 5), Size = new Vector2(64, 64) };
                if (val is Vivid3D.Draw.Material mat)
                {
                    preview.AssetPath = Vivid3D.Core.ResourceManager.NormalizePath(mat.FilePath ?? mat.Name ?? "");
                }
                preview.AcceptedExtensions = new[] { ".cs" };
                preview.OnPathDropped = (path) => TryAssignMaterialToProperty(prop, preview, path);

                WireRowDrop(bg,
                    data => TryGetDragExtension(data, out string ext, out _) &&
                            string.Equals(ext, ".cs", StringComparison.OrdinalIgnoreCase),
                    data =>
                    {
                        if (TryGetDragExtension(data, out string ext, out DragContent? dc) &&
                            string.Equals(ext, ".cs", StringComparison.OrdinalIgnoreCase) &&
                            dc != null)
                            TryAssignMaterialToProperty(prop, preview, Vivid3D.Core.ResourceManager.NormalizePath(dc.FilePath));
                    });

                row.AddChild(preview);
                binders.Add(new PropertyBinder { Property = prop, Control = preview, Background = bg });
                valX += 64 + 5;
            }
            else if (propType == typeof(Tex2D))
            {
                var preview = new AssetPreviewControl { Position = new Vector2(labelWidth + 5, 5), Size = new Vector2(64, 64) };
                if (val is Tex2D tex) preview.Texture = tex;
                preview.AcceptedExtensions = new[] { ".png", ".jpg", ".jpeg", ".tga", ".bmp" };
                preview.OnPathDropped = (path) => {
                    var newTex = Core.ResourceManager.LoadTexture(path);
                    CaptureMultiEditBaselines(prop);
                    WritePropertyToAllTargets(prop, newTex);
                    preview.Texture = newTex;
                    RebuildUI();
                };
                WireRowDrop(bg,
                    CanAcceptImageDrag,
                    data =>
                    {
                        if (!CanAcceptImageDrag(data) || data is not DragContent dc)
                            return;
                        string path = Core.ResourceManager.NormalizePath(dc.FilePath);
                        var newTex = Core.ResourceManager.LoadTexture(path);
                        CaptureMultiEditBaselines(prop);
                        WritePropertyToAllTargets(prop, newTex);
                        RebuildUI();
                    });
                row.AddChild(preview);
                binders.Add(new PropertyBinder { Property = prop, Control = preview, Background = bg });
                valX += 64 + 5;
            }
            else if (isClassRef && prop.GetCustomAttribute<ClassReferenceAttribute>() is ClassReferenceAttribute earlyClassRef)
            {
                Type? currentType = null;
                if (val is string className && !string.IsNullOrWhiteSpace(className))
                    currentType = ScriptManager.Instance?.GetScriptType(className);

                var preview = new AssetPreviewControl { Position = new Vector2(labelWidth + 5, 5), Size = new Vector2(64, 64) };
                preview.AcceptedExtensions = new[] { ".cs" };
                if (currentType != null)
                    preview.AssetPath = currentType.Name + ".cs";
                // Path applied via row drop / field; preview just visualizes.
                preview.OnPathDropped = (path) =>
                {
                    var fake = new DragContent
                    {
                        FilePath = path,
                        Extension = System.IO.Path.GetExtension(path)
                    };
                    if (string.IsNullOrEmpty(fake.Extension))
                        fake.Extension = ".cs";
                    Type? dropped = IClassReferenceField.TryResolveScriptType(fake, earlyClassRef.FilterType);
                    if (dropped == null) return;
                    object? oldVal = prop.GetValue(_target);
                    string? newVal = dropped.Name;
                    CaptureMultiEditBaselines(prop);
                    WritePropertyToAllTargets(prop, newVal);
                    var targetObjLocal = prop.TargetObject ?? _target;
                    if (prop.Info != null && ShouldCommitPropertyChange(prop, oldVal, newVal))
                        PushPropertyChange(prop, targetObjLocal, oldVal, newVal);
                    else
                        ClearMultiEditBaselines();
                    RebuildUI();
                };
                row.AddChild(preview);
                binders.Add(new PropertyBinder { Property = prop, Control = preview, Background = bg });
                valX += 64 + 5;

                WireRowDrop(bg,
                    data => IClassReferenceField.TryResolveScriptType(data, earlyClassRef.FilterType) != null,
                    data =>
                    {
                        Type? dropped = IClassReferenceField.TryResolveScriptType(data, earlyClassRef.FilterType);
                        if (dropped == null) return;
                        object? oldVal = prop.GetValue(_target);
                        string? newVal = dropped.Name;
                        CaptureMultiEditBaselines(prop);
                        WritePropertyToAllTargets(prop, newVal);
                        var targetObjLocal = prop.TargetObject ?? _target;
                        if (prop.Info != null && ShouldCommitPropertyChange(prop, oldVal, newVal))
                            PushPropertyChange(prop, targetObjLocal, oldVal, newVal);
                        else
                            ClearMultiEditBaselines();
                        if (data is DragContent dc)
                            preview.AssetPath = Vivid3D.Core.ResourceManager.NormalizePath(dc.FilePath);
                        else
                            preview.AssetPath = dropped.Name + ".cs";
                        RebuildUI();
                    });
            }
            else if (isReferenceProp && propType != null)
            {
                var preview = new AssetPreviewControl { Position = new Vector2(labelWidth + 5, 5), Size = new Vector2(64, 64) };
                preview.TypeIconOverride = ResolveReferenceTypeIcon(propType);
                preview.TypeBackdropOverride = ResolveReferenceTypeBackdrop(propType);
                preview.TypeIconAssigned = val != null;
                row.AddChild(preview);
                binders.Add(new PropertyBinder { Property = prop, Control = preview, Background = bg });
                valX += 64 + 5;
            }

            float valWidth = w - valX;
            float valAreaH = isMultiline ? multiEditorH : 22f;
            float valAreaY = isMultiline ? (rowHeight - valAreaH) * 0.5f : (rowHeight - 22) / 2f;
            var valArea = new IHBox
            {
                Position = new Vector2(valX, valAreaY),
                Size = new Vector2(valWidth, valAreaH),
                Padding = new Vector4(5, 0, 5, 0),
                AutoSizeChildren = false,
                VerticalAlignment = isMultiline ? VAlignment.Top : VAlignment.Center
            };
            row.AddChild(valArea);

            if (propType == typeof(Tex2D))
            {
                var clearBtn = new TextButton
                {
                    Text = "Clear",
                    Size = new Vector2(56, 22),
                    TextScale = 0.65f,
                    ShowBody = true
                };
                clearBtn.OnClick = () =>
                {
                    object? oldVal = prop.GetValue(_target);
                    if (oldVal == null)
                        return;
                    var targetObjLocal = prop.TargetObject ?? _target;
                    CaptureMultiEditBaselines(prop);
                    WritePropertyToAllTargets(prop, null);
                    if (prop.Info != null)
                        PushPropertyChange(prop, targetObjLocal, oldVal, null);
                    RebuildUI();
                };
                valArea.AddChild(clearBtn);
            }

            // Keep every editor on the shared value edge and fill the space to the right of it.
            row.OnUpdateAction = (args) => {
                if (bg.Size.X != row.Size.X || bg.Size.Y != row.Size.Y)
                    bg.Size = new Vector2(row.Size.X, row.Size.Y);

                float currentValWidth = Math.Max(48f, row.Size.X - valX);
                valArea.Size = new Vector2(currentValWidth, valArea.Size.Y);
                valArea.Position = new Vector2(valX, valArea.Position.Y);

                float reserved = 0f;
                foreach (var child in valArea.Children)
                {
                    if (child is IToggleSwitch or AssetPreviewControl)
                        reserved += child.Size.X + valArea.Interval;
                }
                float fillW = Math.Max(32f, currentValWidth - valArea.Padding.X - valArea.Padding.Z - reserved);

                foreach (var child in valArea.Children)
                {
                    if (child is IToggleSwitch or AssetPreviewControl)
                        continue;
                    if (child is INodeReferenceField or TextInput or ITextEditor or EnumSelector)
                    {
                        if (child is TextInput ti && ti.GetType().Name.Contains("Number"))
                            continue;
                        child.Size = new Vector2(fillW, child.Size.Y);
                    }
                    else if (child is IHBox vrow && !vrow.AutoSizeChildren)
                    {
                        vrow.Size = new Vector2(fillW, vrow.Size.Y);
                        float spacing = (vrow.Children.Count - 1) * vrow.Interval;
                        bool isSliderRow = vrow.Children.Count == 2 && vrow.Children[0] is NumberInput && vrow.Children[1] is ISlider;
                        if (isSliderRow)
                        {
                            vrow.Children[0].Size = new Vector2(55, vrow.Children[0].Size.Y);
                            vrow.Children[1].Size = new Vector2(Math.Max(24f, fillW - 60), vrow.Children[1].Size.Y);
                        }
                        else
                        {
                            float itemW = (fillW - spacing) / Math.Max(1, vrow.Children.Count);
                            foreach (var vitem in vrow.Children)
                            {
                                vitem.Size = new Vector2(itemW, vitem.Size.Y);
                                if (vitem is IHBox box && box.Children.Count >= 2)
                                    box.Children[1].Size = new Vector2(Math.Max(16f, itemW - box.Children[0].Size.X), box.Children[1].Size.Y);
                            }
                        }
                    }
                }
            };

            if (isReferenceProp && typeof(GraphNode).IsAssignableFrom(propType))
            {
                var nodeField = new INodeReferenceField
                {
                    Size = new Vector2(valWidth, 22),
                    FilterType = propType!,
                    Placeholder = $"Drop a {propType!.Name}",
                    Value = val as GraphNode,
                    Icon = ResolveGraphNodeReferenceIcon(propType!),
                    AcceptPredicate = prop.NodeAcceptPredicate
                };
                if (prop.NodeAcceptPredicate != null)
                    nodeField.Placeholder = "Drop matching RL GameNode";
                nodeField.OnValueChanged = (node) =>
                {
                    var targetObjLocal = prop.TargetObject ?? _target;
                    object? oldVal = prop.GetValue(_target);
                    if (ReferenceEquals(oldVal, node)) return;
                    // Accept GraphNode / GameNode / SoundNode (any GraphNode subclass) into typed slots.
                    if (node != null && !propType!.IsInstanceOfType(node))
                        return;
                    if (node != null && prop.NodeAcceptPredicate != null && !prop.NodeAcceptPredicate(node))
                        return;
                    CaptureMultiEditBaselines(prop);
                    WritePropertyToAllTargets(prop, node);
                    if (prop.Info != null)
                        PushPropertyChange(prop, targetObjLocal, oldVal, node);
                };
                valArea.AddChild(nodeField);
                binders.Add(new PropertyBinder { Property = prop, Control = nodeField, Background = bg });
            }
            else if (isReferenceProp)
            {
                // NodeComponent / GameLight3D / NodeInteraction slots: drop a scene node that owns the match.
                string displayText = "None (drop node)";
                if (val != null)
                {
                    if (val is GraphNode node)
                    {
                        displayText = node.Name ?? "Unnamed Node";
                    }
                    else if (val is NodeComponent comp)
                    {
                        string ownerName = comp.Owner?.Name ?? "Unowned";
                        string compName = !string.IsNullOrEmpty(comp.Name) && comp.Name != "Component" && comp.Name != "Object"
                            ? comp.Name
                            : comp.GetType().Name;
                        displayText = $"{ownerName} / {compName}";
                    }
                    else if (val is NodeInteraction nix)
                    {
                        string ownerName = nix.Node?.Name ?? "Unowned";
                        string ixName = !string.IsNullOrEmpty(nix.Name) && nix.Name != "Interaction" && nix.Name != "Object"
                            ? nix.Name
                            : nix.GetType().Name;
                        displayText = $"{ownerName} / {ixName}";
                    }
                    else
                    {
                        var nameProp = val.GetType().GetProperty("Name");
                        if (nameProp != null)
                            displayText = nameProp.GetValue(val)?.ToString() ?? "Unnamed";
                        else
                            displayText = val.ToString() ?? "Null";
                    }
                }

                string dropHint = propType != null
                    ? $"Drop a scene node with a {propType.Name}"
                    : "Drop a scene node";

                var valueLabel = new TextLabel
                {
                    Text = displayText,
                    Size = new Vector2(valWidth, 18),
                    TextScale = 0.70f,
                    TextColor = GameUI.CurrentTheme.TextColor,
                    Tooltip = dropHint
                };
                valArea.AddChild(valueLabel);
                binders.Add(new PropertyBinder { Property = prop, Control = valueLabel, Background = bg });
            }
            else if (!prop.CanWrite)
            {
                var valueLabel = new TextLabel { Text = val?.ToString() ?? "", Size = new Vector2(valWidth, 18), TextScale = 0.70f, TextColor = GameUI.CurrentTheme.TextColor };
                valArea.AddChild(valueLabel);
                binders.Add(new PropertyBinder { Property = prop, Control = valueLabel, Background = bg });
            }
            else if (propType == typeof(string) && IsSceneNodeNameStringProperty(prop))
            {
                string? currentName = val as string;
                GraphNode? currentNode = !string.IsNullOrWhiteSpace(currentName)
                    ? CurrentScene.FindNodeByName(currentName)
                    : null;

                var nodeField = new INodeReferenceField
                {
                    Size = new Vector2(valWidth, 22),
                    FilterType = typeof(GraphNode),
                    Placeholder = "Drop a scene node",
                    Value = currentNode,
                    Icon = ResolveGraphNodeReferenceIcon(typeof(GraphNode))
                };
                nodeField.OnValueChanged = node =>
                {
                    var targetObjLocal = prop.TargetObject ?? _target;
                    object? oldVal = prop.GetValue(_target);
                    string? newName = node?.Name;
                    if (Equals(oldVal, newName)) return;
                    CaptureMultiEditBaselines(prop);
                    WritePropertyToAllTargets(prop, newName);
                    if (prop.Info != null)
                        PushPropertyChange(prop, targetObjLocal, oldVal, newName);
                };
                valArea.AddChild(nodeField);
                binders.Add(new PropertyBinder { Property = prop, Control = nodeField, Background = bg });

                WireRowDrop(bg,
                    data => data is GraphNode,
                    data =>
                    {
                        if (data is not GraphNode node) return;
                        var targetObjLocal = prop.TargetObject ?? _target;
                        object? oldVal = prop.GetValue(_target);
                        string? newName = node.Name;
                        if (Equals(oldVal, newName)) return;
                        CaptureMultiEditBaselines(prop);
                        WritePropertyToAllTargets(prop, newName);
                        if (prop.Info != null)
                            PushPropertyChange(prop, targetObjLocal, oldVal, newName);
                        // Keep field in sync immediately.
                        var cb = nodeField.OnValueChanged;
                        nodeField.OnValueChanged = null;
                        nodeField.Value = node;
                        nodeField.OnValueChanged = cb;
                    });
            }
            else if (propType == typeof(string) && prop.GetCustomAttribute<ClassReferenceAttribute>() is ClassReferenceAttribute classRefAttr)
            {
                Type? currentType = null;
                if (val is string className && !string.IsNullOrWhiteSpace(className))
                    currentType = ScriptManager.Instance?.GetScriptType(className);

                var classField = new IClassReferenceField
                {
                    FilterType = classRefAttr.FilterType,
                    Placeholder = $"Drop a {classRefAttr.FilterType.Name} script",
                    Size = new Vector2(valWidth, 24),
                    Value = currentType
                };
                classField.OnValueChanged = t =>
                {
                    object? oldVal = prop.GetValue(_target);
                    string? newVal = t?.Name;
                    CaptureMultiEditBaselines(prop);
                    WritePropertyToAllTargets(prop, newVal);
                    var targetObjLocal = prop.TargetObject ?? _target;
                    if (prop.Info != null && ShouldCommitPropertyChange(prop, oldVal, newVal))
                        PushPropertyChange(prop, targetObjLocal, oldVal, newVal);
                    else
                        ClearMultiEditBaselines();
                    RebuildUI();
                };

                binders.Add(new PropertyBinder { Property = prop, Control = classField, Background = bg });
                valArea.AddChild(classField);
            }
            else if (propType == typeof(string) && prop.GetCustomAttribute<MultilineTextAttribute>() is MultilineTextAttribute multiAttr)
            {
                int lines = Math.Max(1, multiAttr.Lines);
                float editorH = multiLineRowPad * 2f + lines * multiLineLineH;
                var editor = new ITextEditor
                {
                    FullText = isMixed ? MixedValueLabel : (val?.ToString() ?? ""),
                    Size = new Vector2(Math.Max(40f, valWidth - 10f), editorH),
                    TextScale = 0.7f,
                    LineHeight = multiLineLineH,
                    Padding = multiLineRowPad,
                    WordWrap = true,
                    ShowScrollbar = true,
                    CanFocus = true,
                    IsReadOnly = false
                };
                object? originalVal = null;
                bool captured = false;
                editor.OnTextChanged = (text) =>
                {
                    if (!captured)
                    {
                        originalVal = prop.GetValue(_target);
                        CaptureMultiEditBaselines(prop);
                        captured = true;
                    }
                    WritePropertyToAllTargets(prop, text);
                };
                editor.OnFocusLost = () =>
                {
                    var currentVal = prop.GetValue(_target);
                    if (ShouldCommitPropertyChange(prop, originalVal, currentVal))
                    {
                        var targetObjLocal = prop.TargetObject ?? _target;
                        if (prop.Info != null)
                            PushPropertyChange(prop, targetObjLocal, originalVal, currentVal);
                        else
                            prop.SetValue(_target, currentVal);
                        originalVal = currentVal;
                    }
                    else
                    {
                        ClearMultiEditBaselines();
                    }
                    captured = false;
                };
                binders.Add(new PropertyBinder { Property = prop, Control = editor, Background = bg });
                valArea.AddChild(editor);
            }
            else if (propType == typeof(string))
            {
                string pathText = compactPath ? (val?.ToString() ?? "") : "";
                if (compactPath)
                {
                    var glyph = new AssetPreviewControl
                    {
                        Size = new Vector2(16, 16),
                        Compact = true,
                        AssetPath = pathText,
                        AcceptedExtensions = GetAcceptedExtensionsForProperty(prop),
                        OnPathDropped = path => ApplyStringPropertyDrop(prop, path)
                    };
                    valArea.AddChild(glyph);
                    valArea.StretchLastChild = true;
                }
                var input = new TextInput { Text = isMixed ? MixedValueLabel : (val?.ToString() ?? ""), Size = new Vector2(valWidth, 22), TextScale = 0.75f, CanFocus = true };
                if (!string.IsNullOrEmpty(pathText))
                    input.Tooltip = pathText;
                object? originalVal = null;
                input.OnFocusGained = (t) =>
                {
                    originalVal = prop.GetValue(_target);
                    CaptureMultiEditBaselines(prop);
                    string full = originalVal?.ToString() ?? "";
                    if (full.IndexOfAny(new[] { '/', '\\' }) >= 0 && input.Text != full)
                        input.Text = full;
                };
                input.OnTextChanged = (text) => {
                    WritePropertyToAllTargets(prop, text);
                };
                Action<string> commit = (t) => {
                    var currentVal = prop.GetValue(_target);
                    if (ShouldCommitPropertyChange(prop, originalVal, currentVal)) {
                        var targetObjLocal = prop.TargetObject ?? _target;
                        if (prop.Info != null)
                            PushPropertyChange(prop, targetObjLocal, originalVal, currentVal);
                        else
                            prop.SetValue(_target, currentVal);

                        originalVal = currentVal;
                    }
                    else
                    {
                        ClearMultiEditBaselines();
                    }
                };
                input.OnFocusLost = commit;
                input.OnEnter = commit;
                binders.Add(new PropertyBinder { Property = prop, Control = input, Background = bg });
                valArea.AddChild(input);
            }
            else if (propType == typeof(float) || propType == typeof(int))
            {
                var valContainer = new IHBox { Size = new Vector2(valWidth, 24), Interval = 5, AutoSizeChildren = false };
                ISlider? slider = null;
                float? startValue = isMixed ? null : (float?)Convert.ChangeType(val, typeof(float));
                var fullRange = GetPropertyRange(prop);
                float min = fullRange.min;
                float max = fullRange.max;

                var input = new NumberInput { Value = Convert.ToDouble(val ?? 0), Size = new Vector2(55, 24), TextScale = 0.70f, Min = min, Max = max, CanFocus = true, IntegerMode = propType == typeof(int), ShowSpinner = false };
                if (isMixed)
                    input.Text = MixedValueLabel;

                object? originalVal = null;
                bool sliderDragCaptured = false;

                if (max > min)
                {
                    float span = max - min;
                    slider = new ISlider
                    {
                        Size = new Vector2(valWidth - 60, 24),
                        Value = Math.Clamp(((startValue ?? 0) - min) / span, 0, 1),
                        FillOrigin = min < 0f && max > 0f ? -min / span : null
                    };
                    slider.OnRightClick = () => ShowPropertyRangePopup(prop, slider, propType);
                    // RenderScale rebuilds all Vulkan RTs — live slider writes mid-drag raced
                    // Draw2D (destroyed UiStable ImageView → invalid CB / Debug crash).
                    bool deferLiveGpuWrite = string.Equals(prop.Name, "RenderScale", StringComparison.Ordinal);

                    slider.OnValueChanged = (v) => {
                        // Only apply from real slider drags. Text typing also assigns
                        // slider.Value for the thumb — that must not re-capture baselines
                        // after live WritePropertyToAllTargets already ran.
                        bool fromDrag = ReferenceEquals(GameUI.MouseLockedControl, slider);
                        if (!fromDrag)
                            return;

                        if (!sliderDragCaptured)
                        {
                            originalVal = prop.GetValue(_target);
                            CaptureMultiEditBaselines(prop);
                            sliderDragCaptured = true;
                        }
                        float fval = min + v * (max - min);
                        if (propType == typeof(int)) fval = MathF.Round(fval);

                        // Ternary int/float promotes to float before boxing — cast through object.
                        object finalVal = propType == typeof(int) ? (object)(int)fval : fval;
                        if (!deferLiveGpuWrite)
                            WritePropertyToAllTargets(prop, finalVal);
                        input.SetValue(Convert.ToDouble(finalVal, System.Globalization.CultureInfo.InvariantCulture), notify: false);
                    };

                    slider.OnDragEnd = (v) => {
                        if (deferLiveGpuWrite && sliderDragCaptured)
                        {
                            float fval = min + v * (max - min);
                            if (propType == typeof(int)) fval = MathF.Round(fval);
                            object finalVal = propType == typeof(int) ? (object)(int)fval : fval;
                            WritePropertyToAllTargets(prop, finalVal);
                            input.SetValue(Convert.ToDouble(finalVal, System.Globalization.CultureInfo.InvariantCulture), notify: false);
                        }
                        sliderDragCaptured = false;
                        var currentVal = prop.GetValue(_target);
                        if (ShouldCommitPropertyChange(prop, originalVal, currentVal))
                        {
                            var targetObjLocal = prop.TargetObject ?? _target;
                            if (prop.Info != null)
                                PushPropertyChange(prop, targetObjLocal, originalVal, currentVal);
                            else
                                prop.SetValue(_target, currentVal);

                            originalVal = currentVal;
                        }
                        else
                        {
                            ClearMultiEditBaselines();
                        }
                    };
                }

                input.OnFocusGained = (t) =>
                {
                    originalVal = prop.GetValue(_target);
                    CaptureMultiEditBaselines(prop);
                };
                
                input.OnTextChanged = (text) => {
                    var culture = System.Globalization.CultureInfo.InvariantCulture;
                    // Live typing must not write the property — e.g. Render Scale "0.5" would
                    // apply 0→0.25 then 0.5 and rebuild all Vulkan targets mid-keystroke (freeze).
                    // Slider thumb may preview; WriteProperty runs on focus-lost / Enter below.
                    if (input.IsEditing)
                    {
                        if (propType == typeof(float) && float.TryParse(text, culture, out float previewF) && slider != null && max > min)
                            slider.Value = Math.Clamp((previewF - min) / (max - min), 0, 1);
                        else if (propType == typeof(int) && int.TryParse(text, culture, out int previewI) && slider != null && max > min)
                            slider.Value = Math.Clamp(((float)previewI - min) / (max - min), 0, 1);
                        return;
                    }

                    if (propType == typeof(float)) {
                        if (float.TryParse(text, culture, out float r)) {
                            WritePropertyToAllTargets(prop, r);
                            if (slider != null && max > min) slider.Value = Math.Clamp((r - min) / (max - min), 0, 1);
                        }
                    }
                    else {
                        if (int.TryParse(text, culture, out int r)) {
                            WritePropertyToAllTargets(prop, r);
                            if (slider != null && max > min) slider.Value = Math.Clamp(((float)r - min) / (max - min), 0, 1);
                        }
                    }
                };

                Action<string> commit = (t) => {
                    // Ensure the typed value is written once (OnTextChanged was skipped while editing).
                    input.CommitPendingEdit();
                    var culture = System.Globalization.CultureInfo.InvariantCulture;
                    if (propType == typeof(float) && float.TryParse(input.Text, culture, out float rf))
                        WritePropertyToAllTargets(prop, rf);
                    else if (propType == typeof(int) && int.TryParse(input.Text, culture, out int ri))
                        WritePropertyToAllTargets(prop, ri);

                    var currentVal = prop.GetValue(_target);
                    if (ShouldCommitPropertyChange(prop, originalVal, currentVal)) {
                        var targetObjLocal = prop.TargetObject ?? _target;
                        if (prop.Info != null)
                            PushPropertyChange(prop, targetObjLocal, originalVal, currentVal);
                        else
                            prop.SetValue(_target, currentVal);

                        originalVal = currentVal;
                    }
                    else
                    {
                        ClearMultiEditBaselines();
                    }
                };
                input.OnFocusLost = commit;
                input.OnEnter = commit;

                if (prop.CanWrite)
                {
                    float scrubValue = 0f;
                    float scrubStep = max > min && max - min < 1e6f ? (max - min) / 300f : 0.01f;
                    if (propType == typeof(int)) scrubStep = Math.Max(scrubStep, 0.1f);
                    label.OnScrubStart = () =>
                    {
                        originalVal = prop.GetValue(_target);
                        CaptureMultiEditBaselines(prop);
                        scrubValue = Convert.ToSingle(originalVal ?? 0f, System.Globalization.CultureInfo.InvariantCulture);
                    };
                    label.OnScrub = (dx) =>
                    {
                        scrubValue += dx * scrubStep;
                        if (max > min) scrubValue = Math.Clamp(scrubValue, min, max);
                        object finalVal = propType == typeof(int) ? (object)(int)MathF.Round(scrubValue) : scrubValue;
                        // Same as slider: RenderScale must not rebuild RTs on every scrub tick.
                        if (!string.Equals(prop.Name, "RenderScale", StringComparison.Ordinal))
                            WritePropertyToAllTargets(prop, finalVal);
                        double d = Convert.ToDouble(finalVal, System.Globalization.CultureInfo.InvariantCulture);
                        input.SetValue(d, notify: false);
                        if (slider != null && max > min) slider.Value = Math.Clamp(((float)d - min) / (max - min), 0, 1);
                    };
                    label.OnScrubEnd = () =>
                    {
                        if (string.Equals(prop.Name, "RenderScale", StringComparison.Ordinal))
                        {
                            object finalVal = propType == typeof(int) ? (object)(int)MathF.Round(scrubValue) : scrubValue;
                            WritePropertyToAllTargets(prop, finalVal);
                        }
                        commit(input.Text);
                    };
                }
                binders.Add(new PropertyBinder { Property = prop, Control = input, Slider = slider, Background = bg });
                valContainer.AddChild(input);
                if (slider != null) valContainer.AddChild(slider);
                valArea.AddChild(valContainer);
            }
            else if (propType == typeof(bool))
            {
                var toggle = new IToggleSwitch { Size = new Vector2(92, 22) };
                if (isMixed)
                    toggle.StateTextOverride = MixedValueLabel;
                else
                    toggle.SetIsOn(val is bool b && b, animate: false);
                toggle.OnValueChanged = (on) => {
                    toggle.StateTextOverride = null;
                    var targetObjLocal = prop.TargetObject ?? _target;
                    CaptureMultiEditBaselines(prop);
                    object? oldVal = prop.GetValue(_target);
                    HashSet<string>? beforeKeys = UsesDynamicPropertyVisibility() ? GetVisiblePropertyKeys() : null;
                    WritePropertyToAllTargets(prop, on);
                    if (prop.Name == "IsActive" || prop.Name == "IsVisible")
                    {
                        if (_target is GraphNode graphNode)
                            GraphNode.NotifySceneGraphStateChanged(graphNode);
                        foreach (var t in _extraTargets)
                        {
                            if (t is GraphNode extraNode)
                                GraphNode.NotifySceneGraphStateChanged(extraNode);
                        }
                    }
                    if (prop.Info != null)
                        PushPropertyChange(prop, targetObjLocal, oldVal, on);

                    if (beforeKeys != null)
                        RebuildIfDynamicVisibilityChanged(beforeKeys, toggle);
                };
                binders.Add(new PropertyBinder { Property = prop, Control = toggle, Background = bg });
                
                valArea.AutoSizeChildren = false;
                valArea.HorizontalAlignment = HAlignment.Left;
                valArea.AddChild(toggle);
            }
            else if (propType.IsEnum)
            {
                var selector = new EnumSelector(propType)
                {
                    Size = new Vector2(150, 24),
                    TextScale = 0.75f,
                    SortAlphabetically = propType == typeof(GameActionType)
                };
                selector.SelectedValue = val ?? Enum.GetValues(propType).GetValue(0)!;
                if (isMixed)
                    selector.ValueDisplayOverride = MixedValueLabel;
                selector.OnValueChanged = (v) => {
                    selector.ValueDisplayOverride = null;
                    var targetObjLocal = prop.TargetObject ?? _target;
                    CaptureMultiEditBaselines(prop);
                    object? oldVal = prop.GetValue(_target);
                    HashSet<string>? beforeKeys = UsesDynamicPropertyVisibility() ? GetVisiblePropertyKeys() : null;
                    WritePropertyToAllTargets(prop, v);
                    if (prop.Info != null)
                        PushPropertyChange(prop, targetObjLocal, oldVal, v);

                    if (beforeKeys != null)
                        RebuildIfDynamicVisibilityChanged(beforeKeys, selector);
                };
                binders.Add(new PropertyBinder { Property = prop, Control = selector, Background = bg });
                
                valArea.AutoSizeChildren = false;
                selector.Size = new Vector2(valWidth, 24);
                selector.Position = Vector2.Zero;
                valArea.AddChild(selector);
            }
            else if (propType == typeof(Vector2))
            {
                Vector2 v = (Vector2)(val ?? Vector2.Zero);
                float itemW = valWidth / 2;
                var vrow = new IHBox { Size = new Vector2(valWidth, 24), Interval = 0, AutoSizeChildren = false };
                bool mixX = isMixed || IsVectorComponentMixed(prop, 0);
                bool mixY = isMixed || IsVectorComponentMixed(prop, 1);
                
                var xIn = CreateVectorInput(vrow, v.X, itemW, new Vector4(0.78f, 0.36f, 0.38f, 1.0f), (t) => {
                    if (float.TryParse(t, System.Globalization.CultureInfo.InvariantCulture, out float x)) {
                        var val2 = prop.GetValue(_target) as Vector2? ?? Vector2.Zero;
                        WritePropertyToAllTargets(prop, new Vector2(x, val2.Y));
                    }
                }, prop, mixX, 'X');
                var yIn = CreateVectorInput(vrow, v.Y, itemW, new Vector4(0.56f, 0.70f, 0.38f, 1.0f), (t) => {
                    if (float.TryParse(t, System.Globalization.CultureInfo.InvariantCulture, out float y)) {
                        var val2 = prop.GetValue(_target) as Vector2? ?? Vector2.Zero;
                        WritePropertyToAllTargets(prop, new Vector2(val2.X, y));
                    }
                }, prop, mixY, 'Y');
                
                binders.Add(new PropertyBinder { Property = prop, Control = xIn, VectorIndex = 0, Background = bg });
                binders.Add(new PropertyBinder { Property = prop, Control = yIn, VectorIndex = 1, Background = bg });
                valArea.AddChild(vrow);
            }
            else if (propType == typeof(Vector3))
            {
                Vector3 v = (Vector3)(val ?? Vector3.Zero);
                float itemW = valWidth / 3;
                var vrow = new IHBox { Size = new Vector2(valWidth, 24), Interval = 0, AutoSizeChildren = false };
                var xIn = CreateVectorInput(vrow, v.X, itemW, new Vector4(0.78f, 0.36f, 0.38f, 1.0f), (t) => {
                    if (float.TryParse(t, System.Globalization.CultureInfo.InvariantCulture, out float x)) { var curVal = prop.GetValue(_target) as Vector3? ?? Vector3.Zero; WritePropertyToAllTargets(prop, new Vector3(x, curVal.Y, curVal.Z)); }
                }, prop, isMixed || IsVectorComponentMixed(prop, 0), 'X');
                var yIn = CreateVectorInput(vrow, v.Y, itemW, new Vector4(0.56f, 0.70f, 0.38f, 1.0f), (t) => {
                    if (float.TryParse(t, System.Globalization.CultureInfo.InvariantCulture, out float y)) { var curVal = prop.GetValue(_target) as Vector3? ?? Vector3.Zero; WritePropertyToAllTargets(prop, new Vector3(curVal.X, y, curVal.Z)); }
                }, prop, isMixed || IsVectorComponentMixed(prop, 1), 'Y');
                var zIn = CreateVectorInput(vrow, v.Z, itemW, new Vector4(0.38f, 0.54f, 0.80f, 1.0f), (t) => {
                    if (float.TryParse(t, System.Globalization.CultureInfo.InvariantCulture, out float z)) { var curVal = prop.GetValue(_target) as Vector3? ?? Vector3.Zero; WritePropertyToAllTargets(prop, new Vector3(curVal.X, curVal.Y, z)); }
                }, prop, isMixed || IsVectorComponentMixed(prop, 2), 'Z');
                
                binders.Add(new PropertyBinder { Property = prop, Control = xIn, VectorIndex = 0, Background = bg });
                binders.Add(new PropertyBinder { Property = prop, Control = yIn, VectorIndex = 1, Background = bg });
                binders.Add(new PropertyBinder { Property = prop, Control = zIn, VectorIndex = 2, Background = bg });
                valArea.AddChild(vrow);
            }
            else if (propType == typeof(Vector4))
            {
                Vector4 v = (Vector4)(val ?? Vector4.Zero);
                float itemW = valWidth / 4;
                var vrow = new IHBox { Size = new Vector2(valWidth, 24), Interval = 0, AutoSizeChildren = false };
                var xIn = CreateVectorInput(vrow, v.X, itemW, new Vector4(0.78f, 0.36f, 0.38f, 1.0f), (t) => {
                    if (float.TryParse(t, System.Globalization.CultureInfo.InvariantCulture, out float x)) { var curVal = prop.GetValue(_target) as Vector4? ?? Vector4.Zero; WritePropertyToAllTargets(prop, new Vector4(x, curVal.Y, curVal.Z, curVal.W)); }
                }, prop, isMixed || IsVectorComponentMixed(prop, 0), 'X');
                var yIn = CreateVectorInput(vrow, v.Y, itemW, new Vector4(0.56f, 0.70f, 0.38f, 1.0f), (t) => {
                    if (float.TryParse(t, System.Globalization.CultureInfo.InvariantCulture, out float y)) { var curVal = prop.GetValue(_target) as Vector4? ?? Vector4.Zero; WritePropertyToAllTargets(prop, new Vector4(curVal.X, y, curVal.Z, curVal.W)); }
                }, prop, isMixed || IsVectorComponentMixed(prop, 1), 'Y');
                var zIn = CreateVectorInput(vrow, v.Z, itemW, new Vector4(0.38f, 0.54f, 0.80f, 1.0f), (t) => {
                    if (float.TryParse(t, System.Globalization.CultureInfo.InvariantCulture, out float z)) { var curVal = prop.GetValue(_target) as Vector4? ?? Vector4.Zero; WritePropertyToAllTargets(prop, new Vector4(curVal.X, curVal.Y, z, curVal.W)); }
                }, prop, isMixed || IsVectorComponentMixed(prop, 2), 'Z');
                var wIn = CreateVectorInput(vrow, v.W, itemW, new Vector4(0.8f, 0.8f, 0.8f, 1.0f), (t) => {
                    if (float.TryParse(t, System.Globalization.CultureInfo.InvariantCulture, out float w)) { var curVal = prop.GetValue(_target) as Vector4? ?? Vector4.Zero; WritePropertyToAllTargets(prop, new Vector4(curVal.X, curVal.Y, curVal.Z, w)); }
                }, prop, isMixed || IsVectorComponentMixed(prop, 3), 'W');
                
                binders.Add(new PropertyBinder { Property = prop, Control = xIn, VectorIndex = 0, Background = bg });
                binders.Add(new PropertyBinder { Property = prop, Control = yIn, VectorIndex = 1, Background = bg });
                binders.Add(new PropertyBinder { Property = prop, Control = zIn, VectorIndex = 2, Background = bg });
                binders.Add(new PropertyBinder { Property = prop, Control = wIn, VectorIndex = 3, Background = bg });
                
                valArea.AddChild(vrow);
            }

            if (valArea.Children.Count == 0)
                valArea.IgnoresHitTest = true;

            targetContainer.AddChild(row);
        }

        private void AddListPropertyRow(PropertyData prop, UIControl targetContainer, List<PropertyBinder> binders)
        {
            float w = _propertiesContainer.Size.X - 14;
            string formattedName = GetPropertyDisplayName(prop);
            var list = prop.GetValue(_target) as System.Collections.IList;
            if (list == null) return;

            string listKey = prop.Name;
            if (!_listExpanded.ContainsKey(listKey))
                _listExpanded[listKey] = list.Count <= 3;

            // List Header — Unity/Unreal array: count on the row, elements folded until opened.
            var headerRow = new PropertyListHeader
            {
                Title = formattedName,
                PropertyName = prop.Name,
                Count = list.Count,
                IsExpanded = _listExpanded[listKey],
                Size = new Vector2(w, 28)
            };
            headerRow.OnToggle = () =>
            {
                _listExpanded[listKey] = !_listExpanded[listKey];
                _anchorSource = headerRow;
                _anchorPointerOnNextRebuild = true;
                RebuildUI();
            };
            headerRow.OnAddClicked = () =>
            {
                Type itemType = prop.PropertyType.GetGenericArguments()[0];
                if (itemType == typeof(string)) list.Add("");
                else if (itemType == typeof(float)) list.Add(0.0f);
                else if (itemType == typeof(int)) list.Add(0);
                _listExpanded[listKey] = true;
                RebuildUI();
            };
            targetContainer.AddChild(headerRow);

            if (!_listExpanded[listKey])
                return;

            // List Items
            bool isAssetList = prop.Name.ToLower().Contains("texture") || prop.Name.ToLower().Contains("image") || prop.Name.ToLower().Contains("icon") || prop.Name.ToLower().Contains("fx") || prop.Name.ToLower().Contains("effect") || prop.Name.ToLower().Contains("event");
            
            for (int i = 0; i < list.Count; i++)
            {
                int index = i;
                float rowHeight = isAssetList ? 74 : 24;
                var itemBg = new PropertyRowBackground { Size = new Vector2(w, rowHeight), LabelWidth = 160 };
                var row = new PropertyRow { Size = new Vector2(w, rowHeight), Bg = itemBg };
                row.AddChild(itemBg);

                string itemLabel = $"  [{i}]";
                string? itemMeta = null;
                if (list[index] is EditorPin pin)
                {
                    itemLabel = pin.Name;
                    itemMeta = pin.Type.ToString();
                }
                row.AddChild(new TextLabel { Text = itemLabel, Position = new Vector2(28, isAssetList ? (rowHeight - 18) / 2f : 3), Size = new Vector2(itemMeta != null ? 110 : 130, 18), TextScale = 0.6f, TextColor = new Vector4(0.78f, 0.80f, 0.84f, 1.0f) });
                if (itemMeta != null)
                {
                    row.AddChild(new TextLabel
                    {
                        Text = itemMeta,
                        Position = new Vector2(140, isAssetList ? (rowHeight - 18) / 2f : 3),
                        Size = new Vector2(w - 180, 18),
                        TextScale = 0.58f,
                        TextColor = new Vector4(0.55f, 0.58f, 0.64f, 1.0f)
                    });
                }

                float valX = 160;
                if (isAssetList)
                {
                    var preview = new AssetPreviewControl { Position = new Vector2(valX + 5, 5), Size = new Vector2(64, 64) };
                    preview.AssetPath = Convert.ToString(list[index], System.Globalization.CultureInfo.InvariantCulture) ?? "";
                    preview.OnPathDropped = (path) => {
                        list[index] = path;
                        preview.AssetPath = path;
                        RebuildUI();
                    };
                    row.AddChild(preview);
                    valX += 64 + 5;

                    WireRowDrop(itemBg,
                        data => data is DragContent dc && !dc.IsFolder,
                        data =>
                        {
                            if (data is not DragContent dc || dc.IsFolder) return;
                            string path = Vivid3D.Core.ResourceManager.NormalizePath(dc.FilePath);
                            list[index] = path;
                            RebuildUI();
                        });
                }

                float valWidth = w - valX;
                var inputArea = new IHBox { Position = new Vector2(valX, (rowHeight - 22) / 2f), Size = new Vector2(valWidth, 22), Padding = new Vector4(5, 0, 5, 0), AutoSizeChildren = false, VerticalAlignment = VAlignment.Center };
                row.AddChild(inputArea);

                var removeBtn = new TextButton { Text = "×", Position = new Vector2(w - 24, (rowHeight - 20) / 2f), Size = new Vector2(20, 20), TextScale = 0.8f, ShowBody = true, NormalColor = new Vector4(0.4f, 0.2f, 0.2f, 1.0f) };
                
                if (list[index] is string s)
                {
                    var input = new TextInput { Text = s, Size = new Vector2(valWidth, 24), TextScale = 0.7f, CanFocus = true };
                    object? originalVal = null;
                    input.OnFocusGained = (t) => originalVal = list[index];
                    input.OnTextChanged = (text) => list[index] = text;
                    Action<string> commit = (t) => {
                        if (originalVal != null && !Equals(originalVal, list[index])) {
                            if (prop.Info != null)
                                PushPropertyChange(prop, _target, originalVal, list[index], $"Edit List Item [{index}]");
                            
                            originalVal = list[index];
                        }
                    };
                    input.OnFocusLost = commit;
                    input.OnEnter = commit;
                    inputArea.AddChild(input);

                    row.OnUpdateAction = (args) => {
                        if (itemBg.Size.X != row.Size.X)
                        {
                            itemBg.Size = row.Size;
                            float currentValWidth = row.Size.X - valX;
                            inputArea.Size = new Vector2(currentValWidth, inputArea.Size.Y);
                            float intW = currentValWidth - 10;
                            input.Size = new Vector2(intW, input.Size.Y);
                            removeBtn.Position = new Vector2(row.Size.X - 24, removeBtn.Position.Y);
                        }
                    };
                }
                else if (list[index] is float f)
                {
                    var input = new NumberInput { Value = f, Size = new Vector2(valWidth, 24), TextScale = 0.7f, CanFocus = true };
                    object? originalVal = null;
                    input.OnFocusGained = (t) => originalVal = list[index];
                    input.OnTextChanged = (text) => { if (float.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out float r)) list[index] = r; };
                    Action<string> commit = (t) => {
                        if (originalVal != null && !Equals(originalVal, list[index])) {
                            if (prop.Info != null)
                                PushPropertyChange(prop, _target, originalVal, list[index], $"Edit List Item [{index}]");
                            
                            originalVal = list[index];
                        }
                    };
                    input.OnFocusLost = commit;
                    input.OnEnter = commit;
                    inputArea.AddChild(input);

                    row.OnUpdateAction = (args) => {
                        if (itemBg.Size.X != row.Size.X)
                        {
                            itemBg.Size = row.Size;
                            float currentValWidth = row.Size.X - valX;
                            inputArea.Size = new Vector2(currentValWidth, inputArea.Size.Y);
                            float intW = currentValWidth - 10;
                            input.Size = new Vector2(intW, input.Size.Y);
                            removeBtn.Position = new Vector2(row.Size.X - 24, removeBtn.Position.Y);
                        }
                    };
                }

                removeBtn.OnClick = () => {
                    list.RemoveAt(index);
                    RebuildUI();
                };
                row.AddChild(removeBtn);

                targetContainer.AddChild(row);
            }
        }

        private void ShowContextMenu(PropertyData prop, UIControl anchor)
        {
            if (GameUI.CurrentTheme.FlatChrome && OwnerUI != null)
            {
                if (GameUI.ActiveContextMenu != null && GameUI.ActiveContextMenu.IsVisible)
                    GameUI.ActiveContextMenu.Close();
                bool canPaste = prop.CanWrite && _propertyClipboard != null && _propertyClipboard.GetType() == prop.PropertyType;
                bool canEditRange = prop.PropertyType == typeof(float) || prop.PropertyType == typeof(int);
                var ctx = new IVerticalMenu();
                ctx.AddItem(new IMenuItem(GameUI.L("Reset to Default"), () => ResetValue(prop)) { IsEnabled = prop.CanWrite });
                ctx.AddSeparator();
                ctx.AddItem(new IMenuItem(GameUI.L("Copy Value"), () => _propertyClipboard = prop.GetValue(_target)));
                ctx.AddItem(new IMenuItem(GameUI.L("Paste Value"), () => PasteValue(prop)) { IsEnabled = canPaste });
                ctx.AddItem(new IMenuItem(GameUI.L("Copy Property Name"), () => GameInput.ClipboardString = prop.Name));
                if (canEditRange)
                {
                    ctx.AddSeparator();
                    ctx.AddItem(new IMenuItem(GameUI.L("Edit Slider Range…"), () =>
                    {
                        if (prop.PropertyType != null)
                            ShowPropertyRangePopup(prop, anchor, prop.PropertyType);
                    }));
                }
                ctx.AddSeparator();
                ctx.AddItem(new IMenuItem(GameUI.L(PropertyIsPinned(prop) ? "Unpin" : "Pin to Top"), () => TogglePinned(prop)));
                ctx.AddSeparator();
                ctx.AddItem(new IMenuItem(GameUI.L("Expand All"), () => SetAllCategoriesExpanded(true)));
                ctx.AddItem(new IMenuItem(GameUI.L("Collapse All"), () => SetAllCategoriesExpanded(false)));
                OwnerUI.AddOverlay(ctx);
                ctx.Open(OwnerUI.LocalMousePosition);
                return;
            }

            bool canEditRangeLegacy = prop.PropertyType == typeof(float) || prop.PropertyType == typeof(int);
            float menuH = canEditRangeLegacy ? 96f : 72f;
            var menu = new IVBox { Size = new Vector2(140, menuH), Padding = new Vector4(2), BackgroundColor = new Vector4(0.15f, 0.15f, 0.18f, 1.0f) };
            menu.Position = anchor.GetAbsolutePosition() + new Vector2(20, 10);
            
            var resetBtn = new TextButton { Text = "Reset to Default", Size = new Vector2(136, 22), TextScale = 0.65f };
            resetBtn.OnClick = () => {
                ResetValue(prop);
                OwnerUI?.Roots.Remove(menu);
            };

            var copyBtn = new TextButton { Text = "Copy Value", Size = new Vector2(136, 22), TextScale = 0.65f };
            copyBtn.OnClick = () => {
                _propertyClipboard = prop.GetValue(_target);
                OwnerUI?.Roots.Remove(menu);
            };

            var pasteBtn = new TextButton { Text = "Paste Value", Size = new Vector2(136, 22), TextScale = 0.65f, IsEnabled = _propertyClipboard != null && _propertyClipboard.GetType() == prop.PropertyType };
            pasteBtn.OnClick = () => {
                PasteValue(prop);
                OwnerUI?.Roots.Remove(menu);
            };

            menu.AddChild(resetBtn);
            menu.AddChild(copyBtn);
            menu.AddChild(pasteBtn);

            if (canEditRangeLegacy && prop.PropertyType != null)
            {
                var rangeBtn = new TextButton { Text = "Edit Slider Range…", Size = new Vector2(136, 22), TextScale = 0.65f };
                rangeBtn.OnClick = () => {
                    OwnerUI?.Roots.Remove(menu);
                    ShowPropertyRangePopup(prop, anchor, prop.PropertyType);
                };
                menu.AddChild(rangeBtn);
            }

            // Add to GameUI.Roots to overlay everything
            OwnerUI?.Roots.Add(menu);
            
            // Dismiss menu on click elsewhere
            menu.OnUpdateAction = (args) => {
                if (GameInput.IsButtonPressed((int)MouseButton.Left) && !menu.IsMouseWithinBounds())
                    OwnerUI?.Roots.Remove(menu);
            };
        }

        private void PasteValue(PropertyData prop)
        {
            CaptureMultiEditBaselines(prop);
            object? oldVal = prop.GetValue(_target);
            WritePropertyToAllTargets(prop, _propertyClipboard);
            var targetObjLocal = prop.TargetObject ?? _target;
            if (prop.Info != null && ShouldCommitPropertyChange(prop, oldVal, _propertyClipboard))
                PushPropertyChange(prop, targetObjLocal, oldVal, _propertyClipboard);
            else
                ClearMultiEditBaselines();
            RebuildUI();
        }

        private const string PinnedCategoryName = "Pinned";
        private static HashSet<string>? _pinnedKeys;

        private static string PinsFilePath =>
            System.IO.Path.Combine(AppContext.BaseDirectory, "propertypins.info");

        private static HashSet<string> PinnedKeys
        {
            get
            {
                if (_pinnedKeys != null) return _pinnedKeys;
                _pinnedKeys = new HashSet<string>(StringComparer.Ordinal);
                try
                {
                    if (System.IO.File.Exists(PinsFilePath))
                        foreach (var line in System.IO.File.ReadAllLines(PinsFilePath))
                            if (!string.IsNullOrWhiteSpace(line)) _pinnedKeys.Add(line.Trim());
                }
                catch { }
                return _pinnedKeys;
            }
        }

        private string PinKeyOf(PropertyData prop)
        {
            var owner = prop.TargetObject ?? _target;
            return (owner?.GetType().FullName ?? "manual") + "." + prop.Name;
        }

        private bool PropertyIsPinned(PropertyData prop) => PinnedKeys.Contains(PinKeyOf(prop));

        private void TogglePinned(PropertyData prop)
        {
            string key = PinKeyOf(prop);
            if (!PinnedKeys.Remove(key))
                PinnedKeys.Add(key);
            try { System.IO.File.WriteAllLines(PinsFilePath, PinnedKeys.OrderBy(k => k, StringComparer.Ordinal)); }
            catch { }
            RebuildUI();
        }

        private string InferRootCategory(PropertyInfo prop) => InferRootCategory(prop, _target);

        private static string InferRootCategory(PropertyInfo prop, object? target)
        {
            var catAttr = prop.GetCustomAttribute<System.ComponentModel.CategoryAttribute>();
            if (catAttr != null) return catAttr.Category;
            // Graph chrome is not a domain property. Keep it in its own folded section.
            if (prop.DeclaringType == typeof(EditorNode)
                && prop.Name is "Name" or "Description" or "Position" or "Size" or "SideBySideLayout")
                return "Node";
            if (target is GameObject go && go.Category != "General") return go.Category;
            string nameLower = prop.Name.ToLowerInvariant();
            if (nameLower.Contains("position") || nameLower.Contains("rotation") || nameLower.Contains("scale") || nameLower.Contains("pivot") || nameLower.Contains("anchor"))
                return "Transform";
            if (nameLower.Contains("color") || nameLower.Contains("tint") || nameLower.Contains("texture") || nameLower.Contains("opacity") || nameLower.Contains("visible"))
                return "Appearance";
            if (nameLower.Contains("click") || nameLower.Contains("hover") || nameLower.Contains("enabled") || nameLower.Contains("drag"))
                return "Interaction";
            return "General";
        }

        private bool MatchesSearch(string name, params string?[] extras)
        {
            if (string.IsNullOrEmpty(_searchFilter)) return true;
            if (HaystackMatches(_searchFilter, name)) return true;
            foreach (var extra in extras)
            {
                if (HaystackMatches(_searchFilter, extra)) return true;
            }
            return false;
        }

        private static bool HaystackMatches(string filter, string? text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            if (text.ToLowerInvariant().Contains(filter)) return true;
            return FormatDisplayNameLower(text).Contains(filter);
        }

        private static string? SearchCategoryOf(PropertyInfo prop) =>
            prop.GetCustomAttribute<System.ComponentModel.CategoryAttribute>()?.Category;

        private static string? SearchCategoryOf(CustomProperty prop) => prop.Category;

        private void SetAllCategoriesExpanded(bool expanded)
        {
            foreach (var key in _categoryExpanded.Keys.ToList())
                _categoryExpanded[key] = expanded;

            bool any = false;
            foreach (UIControl child in _propertiesContainer.Children)
            {
                if (child is not PropertyCategorySection section)
                    continue;
                section.SetExpanded(expanded);
                any = true;
            }

            if (!any)
                RebuildUI();
        }

        private class AssetPreviewControl : UIControl
        {
            private string _assetPath = "";
            private string _loadedPreviewForPath = "";

            public string AssetPath
            {
                get => _assetPath;
                set
                {
                    if (string.Equals(_assetPath, value, StringComparison.OrdinalIgnoreCase))
                        return;
                    _assetPath = value ?? "";
                    _previewTex = null;
                    _loadedPreviewForPath = "";
                }
            }

            /// <summary>
            /// When set, only these extensions are accepted on drop (e.g. <c>.event</c>).
            /// Null/empty means the built-in generic asset list.
            /// </summary>
            public string[]? AcceptedExtensions { get; set; }

            /// <summary>
            /// When set, draw this icon instead of resolving from file extension
            /// (used for scene-node / component / interaction reference slots).
            /// </summary>
            public Tex2D? TypeIconOverride { get; set; }

            /// <summary>Optional backdrop tint when <see cref="TypeIconOverride"/> is set.</summary>
            public Vector4? TypeBackdropOverride { get; set; }

            /// <summary>False = muted empty-state icon; true = full opacity assigned state.</summary>
            public bool TypeIconAssigned { get; set; }
            /// <summary>Draw a 16px glyph with no plate. Used inside a path field.</summary>
            public bool Compact { get; set; }

            public Action<string>? OnPathDropped { get; set; }
            public int IgnoreSyncFrames { get; set; }
            private Tex2D? _previewTex;
            public Tex2D? Texture
            {
                get => _previewTex;
                set
                {
                    _previewTex = value;
                    _loadedPreviewForPath = value != null ? _assetPath : "";
                }
            }

            private static Tex2D? ResolveTypeIcon(string? ext)
            {
                if (string.IsNullOrEmpty(ext)) return ProceduralIcons.File32;
                ext = ext.ToLowerInvariant();
                if (ext is ".wav" or ".mp3") return ProceduralIcons.Audio32;
                if (ext == ".event") return ProceduralIcons.Event32;
                if (ext == ".cs") return ProceduralIcons.Script32;
                if (ext == ".ui") return ProceduralIcons.Window32;
                if (ext == ".conv") return ProceduralIcons.Conversation32;
                if (ext is ".cine" or ".json") return ProceduralIcons.Cinematic32;
                if (ext == ".lgraph") return ProceduralIcons.LogicGraph32;
                if (ext == ".fbx") return ProceduralIcons.Model32;
                if (ext == ".pfx") return ProceduralIcons.PFX32;
                if (ext is ".png" or ".jpg" or ".jpeg" or ".tga" or ".bmp") return ProceduralIcons.Image32;
                if (ext is ".ttf" or ".otf") return ProceduralIcons.File32;
                return ProceduralIcons.File32;
            }

            private static Vector4 ResolveTypeBackdrop(string? ext)
            {
                if (string.IsNullOrEmpty(ext)) return new Vector4(0.2f, 0.2f, 0.22f, 0.35f);
                ext = ext.ToLowerInvariant();
                return ext switch
                {
                    ".wav" or ".mp3" => new Vector4(0.25f, 0.45f, 0.55f, 0.35f),
                    ".event" => new Vector4(0.2f, 0.4f, 0.8f, 0.3f),
                    ".cs" => new Vector4(0.15f, 0.35f, 0.15f, 0.3f),
                    ".ui" => new Vector4(0.25f, 0.45f, 0.35f, 0.35f),
                    ".conv" => new Vector4(0.45f, 0.3f, 0.55f, 0.35f),
                    ".cine" or ".json" => new Vector4(0.45f, 0.25f, 0.35f, 0.35f),
                    ".lgraph" => new Vector4(0.45f, 0.35f, 0.7f, 0.35f),
                    ".fbx" => new Vector4(0.35f, 0.2f, 0.45f, 0.35f),
                    ".pfx" => new Vector4(0.45f, 0.35f, 0.15f, 0.35f),
                    ".png" or ".jpg" or ".jpeg" or ".tga" or ".bmp" => new Vector4(0.2f, 0.3f, 0.4f, 0.3f),
                    _ => new Vector4(0.2f, 0.2f, 0.22f, 0.35f)
                };
            }

            private string? ResolveDisplayExtension()
            {
                if (!string.IsNullOrEmpty(AssetPath))
                {
                    string ext = System.IO.Path.GetExtension(AssetPath);
                    if (!string.IsNullOrEmpty(ext)) return ext;
                }

                if (AcceptedExtensions != null && AcceptedExtensions.Length > 0)
                    return AcceptedExtensions[0];

                return null;
            }

            private void DrawTypeIcon(Draw2D renderer, string? ext, bool muted)
            {
                Vector4 backdrop = TypeBackdropOverride ?? ResolveTypeBackdrop(ext);
                renderer.DrawRect(new Vector2(5), Size - new Vector2(10), backdrop, null);

                Tex2D? icon = TypeIconOverride ?? ResolveTypeIcon(ext);
                if (icon == null) return;

                float iconSize = Math.Min(Size.X, Size.Y) * 0.6f;
                Vector2 iconPos = new Vector2((Size.X - iconSize) * 0.5f, (Size.Y - iconSize) * 0.5f);
                Vector4 tint = muted
                    ? new Vector4(1f, 1f, 1f, 0.35f)
                    : Vector4.One;
                renderer.DrawRect(iconPos, new Vector2(iconSize), tint, icon);
            }

            private void EnsurePreviewLoaded()
            {
                if (string.IsNullOrEmpty(_assetPath))
                    return;
                if (_previewTex != null && string.Equals(_loadedPreviewForPath, _assetPath, StringComparison.OrdinalIgnoreCase))
                    return;

                _previewTex = null;
                _loadedPreviewForPath = _assetPath;

                string ext = System.IO.Path.GetExtension(_assetPath).ToLower();
                if (ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".tga" || ext == ".bmp")
                {
                    _previewTex = Core.ResourceManager.LoadTexture(_assetPath);
                }
                else if (ext == ".cs")
                {
                    string normalized = Core.ResourceManager.NormalizePath(_assetPath);
                    string previewRel = normalized + ".preview.dat";
                    if (!Core.ResourceManager.VFileExists(previewRel))
                        previewRel = System.IO.Path.ChangeExtension(normalized, ".preview.dat");
                    if (Core.ResourceManager.VFileExists(previewRel))
                        _previewTex = Core.ResourceManager.LoadTexture(previewRel);
                }
            }

            public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
            {
                base.OnUpdate(args);
                EnsurePreviewLoaded();
            }

            public override void OnRender(Draw2D renderer, Font? font)
            {
                if (Compact)
                {
                    string? ext = string.IsNullOrEmpty(AssetPath)
                        ? ResolveDisplayExtension()
                        : System.IO.Path.GetExtension(AssetPath);
                    Tex2D? icon = TypeIconOverride ?? ResolveTypeIcon(ext);
                    if (icon != null)
                    {
                        Vector4 tint = string.IsNullOrEmpty(AssetPath)
                            ? new Vector4(1f, 1f, 1f, 0.4f)
                            : GameUI.CurrentTheme.TextColor;
                        renderer.DrawRect(Vector2.Zero, Size, tint, icon);
                    }
                    return;
                }

                renderer.DrawRect(Vector2.Zero, Size, new Vector4(0, 0, 0, 0.2f), null);
                renderer.DrawRectOutline(Vector2.Zero, Size, new Vector4(1, 1, 1, 0.3f), 1f);

                if (TypeIconOverride != null)
                {
                    DrawTypeIcon(renderer, null, muted: !TypeIconAssigned);
                    return;
                }

                if (_previewTex != null)
                {
                    renderer.DrawRect(new Vector2(2), Size - new Vector2(4), Vector4.One, _previewTex);
                }
                else if (!string.IsNullOrEmpty(AssetPath))
                {
                    string ext = System.IO.Path.GetExtension(AssetPath);
                    DrawTypeIcon(renderer, ext, muted: false);
                }
                else
                {
                    DrawTypeIcon(renderer, ResolveDisplayExtension(), muted: true);
                }
            }

            public override void OnDrop(object data)
            {
                // Reference-slot previews only visualize type; row background accepts GraphNode drops.
                if (TypeIconOverride != null)
                {
                    base.OnDrop(data);
                    return;
                }

                if (data is DragContent content && !content.IsFolder)
                {
                    string ext = content.Extension;
                    if (string.IsNullOrEmpty(ext))
                        ext = System.IO.Path.GetExtension(content.FilePath);
                    ext = (ext ?? "").ToLowerInvariant();

                    if (AcceptedExtensions != null && AcceptedExtensions.Length > 0)
                    {
                        bool allowed = false;
                        foreach (var a in AcceptedExtensions)
                        {
                            if (string.Equals(a, ext, StringComparison.OrdinalIgnoreCase))
                            {
                                allowed = true;
                                break;
                            }
                        }
                        if (!allowed)
                        {
                            // Let the parent row handle / reject the drop.
                            base.OnDrop(data);
                            return;
                        }

                        AssetPath = Core.ResourceManager.NormalizePath(content.FilePath);
                        _previewTex = IsImageExtension(ext) ? Core.ResourceManager.LoadTexture(AssetPath) : null;
                        OnPathDropped?.Invoke(AssetPath);
                        return;
                    }

                    bool isImage = IsImageExtension(ext);
                    bool isPFX = ext == ".pfx";
                    bool isEvent = ext == ".event";
                    bool isMaterial = ext == ".cs";
                    bool isMesh = ext == ".fbx" || ext == ".obj";
                    bool isUI = ext == ".ui";
                    bool isConv = ext == ".conv";
                    bool isFont = ext == ".ttf" || ext == ".otf";
                    bool isAudio = ext == ".wav" || ext == ".mp3";

                    if (isMaterial || isImage || isPFX || isEvent || isMesh || isUI || isConv || isFont || isAudio)
                    {
                        AssetPath = Core.ResourceManager.NormalizePath(content.FilePath);
                        _previewTex = isImage ? Core.ResourceManager.LoadTexture(AssetPath) : null;
                        OnPathDropped?.Invoke(AssetPath);
                        return;
                    }
                }

                base.OnDrop(data);
            }
        }
    }
}

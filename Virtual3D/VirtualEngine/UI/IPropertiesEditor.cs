using System;
using System.Reflection;
using System.Collections.Generic;
using System.Linq;
using System.ComponentModel;
using System.Text.RegularExpressions;
using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Input;
using Virtual3D.Draw;
using Virtual3D.World;
using Virtual3D.World.Modifiers;
using Virtual3D.Core;
using Virtual3D.Scripting;

namespace Virtual3D.UI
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

        private static string FormatDisplayNameLower(string name)
            => s_displayNameCache.GetOrAdd(name + "\0lower", static key =>
            {
                string n = key.Substring(0, key.Length - "\0lower".Length);
                return Regex.Replace(n, "([a-z])([A-Z])", "$1 $2").ToLowerInvariant();
            });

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
                else if (actualTarget is Virtual3D.World.PostProcess)
                {
                    GameRenderer.InvalidateAllCaches();
                }
                else if (actualTarget is NodeInteraction nix && nix.Node?.Graph != null)
                {
                    nix.Node.Graph.IsDirty = true;
                }
                else if (actualTarget is Virtual3D.World.Modifiers.NodeModifier mod && mod.Source?.Graph != null)
                {
                    mod.Source.Graph.IsDirty = true;
                }
                else if (actualTarget is Virtual3D.Draw.Material editedMat)
                {
                    MaterialEditNotify.Notify(editedMat);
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
        private TextInput _searchBar;
        private TargetIdentityBanner _targetBanner;
        private IHBox? _modifierActions;
        private IButton? _btnCancelModifier;
        private IButton? _btnApplyModifier;
        private string _searchFilter = "";
        private float _padding = 10f;
        private const float SearchBarHeight = 40f;
        private const float TargetBannerHeight = 28f;
        private const float ModifierActionsHeight = 36f;
        private List<PropertyBinder> _binders = new List<PropertyBinder>();
        private Dictionary<string, bool> _categoryExpanded = new Dictionary<string, bool>();
        private Dictionary<string, List<PropertyInfo>> _categoryProperties = new Dictionary<string, List<PropertyInfo>>();
        private static object? _propertyClipboard;
        private Dictionary<(object Target, string PropName), object?> _defaultValues = new Dictionary<(object Target, string PropName), object?>();
        private IPropertyRangePopup? _activeRangePopup;
        private bool _isRebuilding = false;
        private bool _inUpdateLoop = false;
        private bool _needsRebuild = false;
        private int _materialAssignCooldown = 0;

        /// <summary>
        /// Optional object used only for the top identity banner when properties are driven by
        /// <see cref="ManualProperties"/> (e.g. particle FX) and <see cref="TargetObject"/> is null.
        /// </summary>
        public object? BannerSource { get; set; }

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
        private static bool TryResolvePropertyForTarget(object actualTarget, PropertyInfo info, out PropertyInfo resolved)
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
                else if (t is Virtual3D.Draw.Material editedMat)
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
                    string formattedName = FormatDisplayNameLower(prop.Name);
                    if (!string.IsNullOrEmpty(_searchFilter) && !formattedName.Contains(_searchFilter) && !prop.Name.ToLowerInvariant().Contains(_searchFilter))
                        continue;

                    // Base Interaction-category fields (e.g. Collider For Player) sit with GraphNode's Interaction section.
                    var catAttr = prop.GetCustomAttribute<System.ComponentModel.CategoryAttribute>();
                    string destCategory = catAttr != null && catAttr.Category == "Interaction"
                        ? "Interaction"
                        : headerName;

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
            if (prop.Name.Contains("MaxSteps") || prop.Name.Contains("StepCount")) return (1, 512);
            // HDR emissive factors (neon / lasers) — default (0,10) crushed overdrive edits.
            if (prop.Name.Contains("Emissive", StringComparison.OrdinalIgnoreCase)) return (0, 256);
            // GameItem projectile flight (m/s) — default (0,10) was too low for blaster bolts.
            if (prop.Name.Contains("ProjectileSpeed", StringComparison.OrdinalIgnoreCase)) return (0, 50);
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

            // Search Bar Area
            var searchArea = new IHBox { Size = new Vector2(250, SearchBarHeight), Padding = new Vector4(10, 5, 10, 5), Interval = 5, AutoSizeChildren = false };
            _searchBar = new TextInput { Placeholder = "Search Properties...", Size = new Vector2(230, 26), TextScale = 0.8f };
            _searchBar.OnTextChanged = (text) => {
                _searchFilter = text.ToLower();
                RebuildUI();
            };
            searchArea.AddChild(_searchBar);
            _rootContainer.AddChild(searchArea);

            _targetBanner = new TargetIdentityBanner
            {
                Size = new Vector2(250, TargetBannerHeight),
                CanFocus = false,
                IsEnabled = false
            };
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
            _scroller = new IScrollContainer { AllowScrolling = true, Position = Vector2.Zero };
            _propertiesContainer = new IVBox { Padding = new Vector4(5, 5, 5, 40), Interval = 2, AutoSizeChildren = false };
            _scroller.SetContent(_propertiesContainer);
            _rootContainer.AddChild(_scroller);

            RefreshTargetBanner();
            UpdateModifierActionsVisibility();
        }

        private float ChromeHeight =>
            SearchBarHeight + TargetBannerHeight
            + ((_modifierActions != null && _modifierActions.IsVisible) ? ModifierActionsHeight : 0f);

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
                if (_rootContainer.Children.Count > 0)
                {
                    _rootContainer.Children[0].Size = new Vector2(rootSize.X, SearchBarHeight); // Search area
                    _searchBar.Size = new Vector2(rootSize.X - 20, 26);
                }
                _targetBanner.Size = new Vector2(rootSize.X, TargetBannerHeight);
                if (_modifierActions != null)
                {
                    _modifierActions.Size = new Vector2(rootSize.X, ModifierActionsHeight);
                    if (_btnCancelModifier != null)
                        _btnCancelModifier.Text = CancelModifierCaption;
                    if (_btnApplyModifier != null)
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

        private void SyncBoundProperties()
        {
            if (_needsRebuild) return;
            if (_target == null && (_manualProperties == null || _manualProperties.Count == 0)) return;

            string diffLabel = MixedValueLabel;
            var binders = _binders;
            for (int i = 0; i < binders.Count; i++)
            {
                var binder = binders[i];
                var display = GetDisplayValue(binder.Property);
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
                    float fVal = (float)Convert.ChangeType(binder.VectorIndex >= 0 ? GetVectorValue(val, binder.VectorIndex) : val, typeof(float));
                    binder.Slider.Value = Math.Clamp((fVal - range.min) / (range.max - range.min), 0, 1);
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
                    else if (val is Virtual3D.Draw.Material mat)
                    {
                        string expectedPath = Virtual3D.Core.ResourceManager.NormalizePath(mat.FilePath ?? mat.Name ?? "");
                        string previewPath = Virtual3D.Core.ResourceManager.NormalizePath(preview.AssetPath);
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

                    string formattedName = FormatDisplayNameLower(prop.Name);
                    if (!string.IsNullOrEmpty(_searchFilter) && !formattedName.Contains(_searchFilter) && !prop.Name.ToLowerInvariant().Contains(_searchFilter)) continue;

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
                        bool compTypeHasShowInEditor = compProps.Any(p => Attribute.IsDefined(p, typeof(ShowInEditorAttribute)));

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

                            string formattedName = FormatDisplayNameLower(prop.Name);
                            if (!string.IsNullOrEmpty(_searchFilter) && !formattedName.Contains(_searchFilter) && !prop.Name.ToLowerInvariant().Contains(_searchFilter)) continue;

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
                            string formattedName = FormatDisplayNameLower(prop.Name);
                            if (!string.IsNullOrEmpty(_searchFilter) && !formattedName.Contains(_searchFilter) && !prop.Name.ToLowerInvariant().Contains(_searchFilter)) continue;
                            keys.Add(GetPropertyVisibilityKey(interaction, prop.Name));
                        }
                    }
                }
            }
            else if (_manualProperties != null)
            {
                foreach (var prop in _manualProperties)
                {
                    string formattedSearch = FormatDisplayNameLower(prop.Name);
                    if (!string.IsNullOrEmpty(_searchFilter) && !formattedSearch.Contains(_searchFilter) && !prop.Name.ToLowerInvariant().Contains(_searchFilter)) continue;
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

        private void RebuildIfDynamicVisibilityChanged(HashSet<string> beforeKeys)
        {
            if (!beforeKeys.SetEquals(GetVisiblePropertyKeys()))
                RebuildUI();
        }

        private void PerformRebuildUI()
        {
            if (_isRebuilding) return;
            _isRebuilding = true;

            try
            {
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
            var preferredOrder = new List<string> { "Particle FX Control", "Transform", "Timeline", "Keyframe Data", "General", "State", "Emission", "Movement", "Particle", "Color", "Size", "Appearance", "Interaction" };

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

                    // Search Filter
                    string formattedName = FormatDisplayNameLower(prop.Name);
                    if (!string.IsNullOrEmpty(_searchFilter) && !formattedName.Contains(_searchFilter) && !prop.Name.ToLowerInvariant().Contains(_searchFilter)) continue;

                    var data = new PropertyData { Name = prop.Name, Info = prop, PropertyType = prop.PropertyType };
                    
                    // Category resolution
                    string catName = "General";
                    var catAttr = prop.GetCustomAttribute<System.ComponentModel.CategoryAttribute>();
                    if (catAttr != null) catName = catAttr.Category;
                    else if (_target is GameObject go && go.Category != "General") catName = go.Category;
                    else
                    {
                        string nameLower = prop.Name.ToLower();
                        if (nameLower.Contains("position") || nameLower.Contains("rotation") || nameLower.Contains("scale") || nameLower.Contains("pivot") || nameLower.Contains("anchor"))
                            catName = "Transform";
                        else if (nameLower.Contains("color") || nameLower.Contains("tint") || nameLower.Contains("texture") || nameLower.Contains("opacity") || nameLower.Contains("visible"))
                            catName = "Appearance";
                        else if (nameLower.Contains("click") || nameLower.Contains("hover") || nameLower.Contains("enabled") || nameLower.Contains("drag"))
                            catName = "Interaction";
                    }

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

                        bool compTypeHasShowInEditor = compProps.Any(p => Attribute.IsDefined(p, typeof(ShowInEditorAttribute)));

                        string compHeaderName = $"[Component] {compType.Name}";
                        if (comp.Name != "Component" && comp.Name != "Object" && !string.IsNullOrEmpty(comp.Name))
                        {
                            compHeaderName = $"[Component] {compType.Name} ({comp.Name})";
                        }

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

                            // Search Filter
                            string formattedName = FormatDisplayNameLower(prop.Name);
                            if (!string.IsNullOrEmpty(_searchFilter) && !formattedName.Contains(_searchFilter) && !prop.Name.ToLowerInvariant().Contains(_searchFilter)) continue;

                            var data = new PropertyData 
                            { 
                                Name = prop.Name, 
                                Info = prop, 
                                PropertyType = prop.PropertyType,
                                TargetObject = comp,
                            };

                            string catName = compHeaderName;
                            var catAttr = prop.GetCustomAttribute<System.ComponentModel.CategoryAttribute>();
                            if (catAttr != null && !string.IsNullOrEmpty(catAttr.Category))
                                catName = $"{compHeaderName} — {catAttr.Category}";
                            data.Category = catName;

                            if (!categories.ContainsKey(catName)) categories[catName] = new List<PropertyData>();
                            categories[catName].Add(data);
                        }
                    }
                }

                var ixOwner = ResolveNodeForInteractions(_target);
                if (ixOwner != null && _extraTargets.Count == 0)
                    AppendInteractionCategories(ixOwner, categories);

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
                    // Search Filter
                    string formattedSearch = FormatDisplayNameLower(prop.Name);
                    if (!string.IsNullOrEmpty(_searchFilter) && !formattedSearch.Contains(_searchFilter) && !prop.Name.ToLowerInvariant().Contains(_searchFilter)) continue;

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

            // --- RENDER CATEGORIES ---
            var sortedCategoryNames = categories.Keys.ToList();
            sortedCategoryNames.Sort((a, b) => {
                bool isCompA = a.StartsWith("[Component]");
                bool isCompB = b.StartsWith("[Component]");
                bool isIxA = a.StartsWith("[Interaction]");
                bool isIxB = b.StartsWith("[Interaction]");
                int groupA = isCompA ? 1 : isIxA ? 2 : 0;
                int groupB = isCompB ? 1 : isIxB ? 2 : 0;
                if (groupA != groupB) return groupA.CompareTo(groupB);

                int idxA = preferredOrder.IndexOf(a);
                int idxB = preferredOrder.IndexOf(b);
                if (idxA != -1 && idxB != -1) return idxA.CompareTo(idxB);
                if (idxA != -1) return -1;
                if (idxB != -1) return 1;
                return a.CompareTo(b);
            });

            foreach (var catName in sortedCategoryNames)
            {
                var propsInCat = categories[catName];
                float w = _propertiesContainer.Size.X - 10;
                if (newChildren.Count > 0)
                {
                    newChildren.Add(new UIControl { Size = new Vector2(w, 5), CanFocus = false, IsEnabled = false });
                }

                if (!_categoryExpanded.ContainsKey(catName))
                {
                    // Dense composite FX (explosions) create many emitter categories. Expanding
                    // all of them by default exhausts Draw2D's per-frame VBO and blanks the UI.
                    bool keepOpen =
                        sortedCategoryNames.Count <= 4
                        || catName.Equals("Particle FX Control", StringComparison.OrdinalIgnoreCase)
                        || catName.Equals("Transform", StringComparison.OrdinalIgnoreCase)
                        || catName.Equals("Particle FX", StringComparison.OrdinalIgnoreCase)
                        || catName.StartsWith("Item ", StringComparison.OrdinalIgnoreCase);
                    _categoryExpanded[catName] = keepOpen;
                }

                var section = new PropertyCategorySection(
                    GameUI.L(catName),
                    w,
                    _categoryExpanded[catName],
                    expanded => _categoryExpanded[catName] = expanded);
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

        private void RefreshTargetBanner()
        {
            if (_targetBanner == null)
                return;

            object? source = _target ?? BannerSource;
            int extras = _extraTargets.Count;
            string? instanceName = source != null ? TryGetInstanceName(source) : null;
            if (ReferenceEquals(source, _bannerCaptionSource)
                && extras == _bannerCaptionExtras
                && string.Equals(instanceName, _bannerCaptionInstanceName, StringComparison.Ordinal)
                && _bannerCaptionCached != null)
            {
                return; // SetCaption already applied; caption unchanged
            }

            string caption = FormatTargetCaption(source, extras, instanceName);
            _bannerCaptionSource = source;
            _bannerCaptionExtras = extras;
            _bannerCaptionInstanceName = instanceName;
            _bannerCaptionCached = caption;
            _targetBanner.SetCaption(caption);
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

            public void SetCaption(string caption)
            {
                if (_label.Text != caption)
                    _label.Text = caption ?? "";
            }

            public override void OnRender(Draw2D renderer, Font? font)
            {
                var theme = GameUI.CurrentTheme;
                renderer.DrawRect(Vector2.Zero, Size, theme.PropRowLabelBgColor, null);
                renderer.DrawRect(new Vector2(0, Size.Y - 1f), new Vector2(Size.X, 1f), theme.PropHeaderNormalColor, null);

                _label.TextColor = theme.PropListHeaderTextColor;
                _label.Position = new Vector2(10f, Math.Max(2f, (Size.Y - 16f) * 0.5f));
                _label.Size = new Vector2(Math.Max(40f, Size.X - 20f), 18f);

                base.OnRender(renderer, font);
            }
        }

        private class PropertyCategorySection : UIControl
        {
            private const float AnimSpeed = 18f;

            public PropertyCategoryHeader Header { get; }
            public IVBox Content { get; }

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
                    Size = new Vector2(width, name.StartsWith("[Component]", StringComparison.Ordinal) ? 26 : 28),
                    IsExpanded = expanded
                };
                Header.OnToggle = Toggle;
                AddChild(Header);

                Content = new IVBox
                {
                    Interval = 0,
                    AutoSizeChildren = false,
                    ClipsContent = true,
                    CanFocus = false
                };
                AddChild(Content);
            }

            public void InitializeLayout(float width)
            {
                float fullHeight = Content.GetContentHeight();
                _targetContentHeight = _expanded ? fullHeight : 0f;
                _currentContentHeight = _targetContentHeight;
                _isAnimating = false;
                ApplyLayout(width);
            }

            public void Toggle()
            {
                _expanded = !_expanded;
                Header.IsExpanded = _expanded;
                _onExpandedChanged(_expanded);
                _targetContentHeight = _expanded ? Content.GetContentHeight() : 0f;
                _isAnimating = true;
            }

            public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
            {
                base.OnUpdate(args);

                float fullHeight = Content.GetContentHeight();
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

            private void ApplyLayout(float width)
            {
                float headerH = Header.Size.Y;
                float contentH = Math.Max(0f, _currentContentHeight);

                Header.Position = Vector2.Zero;
                Header.Size = new Vector2(width, headerH);

                Content.Position = new Vector2(0, headerH);
                Content.Size = new Vector2(width, contentH);
                Content.IsEnabled = contentH > 1f;
                Content.RecalculateLayout();

                Size = new Vector2(width, headerH + contentH);
            }
        }

        private class PropertyCategoryHeader : UIControl
        {
            public string Title { get; set; } = "";
            public bool IsExpanded { get; set; } = true;
            public Action? OnToggle { get; set; }

            public PropertyCategoryHeader()
            {
                CanFocus = false;
            }

            public override void OnMouseDown(MouseButton button)
            {
                base.OnMouseDown(button);
                if (button == MouseButton.Left)
                    OnToggle?.Invoke();
            }

            public override void OnRender(Draw2D renderer, Font? font)
            {
                var theme = GameUI.CurrentTheme;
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
                float textScale = isComponent ? 0.58f : 0.62f;
                float textY = (Size.Y - drawFont.Height * textScale) * 0.5f + drawFont.Ascent * textScale;

                if (TrySplitComponentTitle(Title, out string primary, out string secondary))
                {
                    string primaryText = primary.ToUpperInvariant();
                    drawFont.DrawString(renderer, primaryText, new Vector2(textX, textY), textScale, theme.PropHeaderTextColor);

                    float primaryWidth = drawFont.MeasureString(primaryText, textScale).X;
                    string divider = "  ·  ";
                    drawFont.DrawString(renderer, divider, new Vector2(textX + primaryWidth, textY), textScale, theme.PropHeaderTextColor * new Vector4(1f, 1f, 1f, 0.35f));

                    float dividerWidth = drawFont.MeasureString(divider, textScale).X;
                    drawFont.DrawString(renderer, secondary, new Vector2(textX + primaryWidth + dividerWidth, textY), textScale, theme.PropListHeaderTextColor * new Vector4(1f, 1f, 1f, 0.95f));
                }
                else
                {
                    string display = FormatSimpleTitle(Title);
                    drawFont.DrawString(renderer, display, new Vector2(textX, textY), textScale, theme.PropHeaderTextColor);
                }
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
            public Action? OnAddClicked { get; set; }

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

            public override void OnRender(Draw2D renderer, Font? font)
            {
                var theme = GameUI.CurrentTheme;

                Vector4 bgTop = theme.PropHeaderNormalColor;
                Vector4 bgBottom = new Vector4(bgTop.X * 0.82f, bgTop.Y * 0.82f, bgTop.Z * 0.88f, bgTop.W);
                renderer.DrawRectGradientVertical(Vector2.Zero, Size, bgTop, bgBottom, null, BlendMode.Solid);
                renderer.DrawRect(new Vector2(0, 0), new Vector2(3, Size.Y), theme.TabActiveHeaderLineColor, null, BlendMode.Solid);
                renderer.DrawRect(new Vector2(3, 0), new Vector2(Size.X - 3, 1), new Vector4(1f, 1f, 1f, 0.07f), null, BlendMode.Alpha);
                renderer.DrawRect(new Vector2(0, Size.Y - 1), new Vector2(Size.X, 1), theme.TabBarSeparatorColor, null, BlendMode.Solid);

                Font? drawFont = font ?? theme.Font ?? GameUI.CurrentFont;
                if (drawFont != null)
                {
                    string display = Regex.Replace(Title, "([a-z])([A-Z])", "$1 $2").ToUpperInvariant();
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

        private NumberInput CreateVectorInput(UIControl container, float value, float width, Vector4 color, Action<string> onChanged, PropertyData prop, bool showMixed = false)
        {
            var box = new IHBox { Size = new Vector2(width, 24), Interval = 0, AutoSizeChildren = false };
            var accent = new VectorAccentControl { Size = new Vector2(4, 24), Color = color };
            var input = new NumberInput { Value = value, Size = new Vector2(width - 4, 24), TextScale = 0.65f, CanFocus = true };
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
                        RebuildIfDynamicVisibilityChanged(visibilityBeforeEdit);
                }
                else
                {
                    ClearMultiEditBaselines();
                }
            };
            
            input.OnFocusLost = commit;
            input.OnEnter = commit;

            box.AddChild(accent);
            box.AddChild(input);
            container.AddChild(box);
            return input;
        }

        private class VectorAccentControl : UIControl
        {
            public Vector4 Color { get; set; }
            public override void OnRender(Draw2D renderer, Font? font)
            {
                renderer.DrawRect(Vector2.Zero, Size, Color, null);
            }
        }

        private class HighlightedTextLabel : TextLabel  
        {
            public string HighlightText { get; set; } = "";
            public Vector4 HighlightColor { get; set; } = new Vector4(1, 1, 0, 0.3f);

            public override void OnRender(Draw2D renderer, Font? font)
            {
                if (string.IsNullOrEmpty(HighlightText) || string.IsNullOrEmpty(Text) || font == null)
                {
                    base.OnRender(renderer, font);
                    return;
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
                    
                    renderer.DrawRect(new Vector2(beforeSize.X, 0), new Vector2(matchSize.X, Size.Y), HighlightColor, null);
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
        private const float PropertyLabelValueGap = 5f;
        private const float PropertyMinValueWidth = 72f;
        private const float PropertyDefaultLabelColumn = 160f;
        private const float PropertyLabelTextScale = 0.68f;

        /// <summary>
        /// Label column width so value controls start at least <see cref="PropertyLabelValueGap"/>
        /// px after the measured property name (Inter and long DisplayName-safe).
        /// </summary>
        private static float ComputePropertyLabelColumnWidth(string labelText, float rowWidth)
        {
            Font? font = GameUI.CurrentFont ?? GameUI.CurrentTheme?.Font;
            float measured = 0f;
            if (font != null && !string.IsNullOrEmpty(labelText))
                measured = font.MeasureString(labelText, PropertyLabelTextScale).X;

            float required = PropertyLabelLeftPadding + measured + PropertyLabelValueGap;
            float labelColumn = Math.Max(PropertyDefaultLabelColumn, required);
            float maxColumn = Math.Max(PropertyDefaultLabelColumn, rowWidth - PropertyMinValueWidth);
            return Math.Min(labelColumn, maxColumn);
        }

        private static void MarkMeshMaterialOverride(object targetObj, Virtual3D.Draw.Material? material, string propertyName)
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

            string normalizedPath = Virtual3D.Core.ResourceManager.NormalizePath(path);
            var loadedMat = Virtual3D.Core.ResourceManager.LoadMaterial(normalizedPath);
            if (loadedMat == null && !string.Equals(normalizedPath, path, StringComparison.OrdinalIgnoreCase))
                loadedMat = Virtual3D.Core.ResourceManager.LoadMaterial(path);
            if (loadedMat == null)
            {
                string physicalPath = Virtual3D.Core.ResourceManager.GetPath(normalizedPath);
                if (!string.Equals(physicalPath, normalizedPath, StringComparison.OrdinalIgnoreCase))
                    loadedMat = Virtual3D.Core.ResourceManager.LoadMaterial(physicalPath);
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
                preview.AssetPath = Virtual3D.Core.ResourceManager.NormalizePath(loadedMat.FilePath ?? normalizedPath);
                preview.IgnoreSyncFrames = 8;
                _materialAssignCooldown = 8;
                return true;
            }

            Virtual3D.Core.HistoryManager.Push(
                new Virtual3D.Core.PropertyChangeCommand(targetObjLocal, matProp, oldVal, loadedMat));
            MarkMeshMaterialOverride(meshComp, loadedMat, matProp.Name);
            ProceduralMaterialPersistence.SyncNodePath(meshComp.Owner, loadedMat);
            OnMeshMaterialAssigned?.Invoke(meshComp);

            _defaultValues[(targetObjLocal, matProp.Name)] = loadedMat;

            string displayPath = Virtual3D.Core.ResourceManager.NormalizePath(loadedMat.FilePath ?? normalizedPath);
            preview.AssetPath = displayPath;
            preview.IgnoreSyncFrames = 8;
            _materialAssignCooldown = 8;

            Console.WriteLine($"[IPropertiesEditor] Assigned material '{displayPath}' to {meshComp.GetType().Name} on '{meshComp.Owner?.Name ?? "?"}'");
            return true;
        }

        private class PropertyRow : UIControl
        {
            public PropertyRowBackground? Bg { get; set; }

            public override bool ProcessInput(bool inputConsumed = false)
            {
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
                if (IsDragOver && GameUI.DragData == null)
                    IsDragOver = false;
            }

            public override void OnMouseDown(MouseButton button)
            {
                base.OnMouseDown(button);
                if (button == MouseButton.Right) OnRightClick?.Invoke();
                
                // Reset on clicking the blue indicator
                if (button == MouseButton.Left && IsModified)
                {
                    Vector2 mousePos = LocalMouseHit;
                    if (mousePos.X >= 0 && mousePos.X <= 8)
                    {
                        OnResetClick?.Invoke();
                    }
                }
            }

            public override void OnRender(Draw2D renderer, Font? font)
            {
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
                !Virtual3D.World.ParticleFXNode.IsParticleFxPath(path))
                return;

            if ((prop.Name.Equals("CollisionSoundPath", StringComparison.OrdinalIgnoreCase)
                    || prop.Name.Equals("FirePrimarySoundPath", StringComparison.OrdinalIgnoreCase)
                    || prop.Name.Equals("FireSecondarySoundPath", StringComparison.OrdinalIgnoreCase)) &&
                !Virtual3D.World.SoundNode.IsAudioPath(path))
                return;

            if (prop.Name.Equals("KeypadKeySound", StringComparison.OrdinalIgnoreCase) &&
                !Virtual3D.World.SoundNode.IsAudioPath(path))
                return;

            if ((prop.Name.Equals("KeypadErrorSound", StringComparison.OrdinalIgnoreCase)
                    || prop.Name.Equals("KeypadSuccessSound", StringComparison.OrdinalIgnoreCase)) &&
                !Virtual3D.World.SoundNode.IsAudioPath(path))
                return;

            object? oldVal = prop.GetValue(_target);
            string normalized = Virtual3D.Core.ResourceManager.NormalizePath(path);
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
                return new[] { ".fbx" };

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
                ".wav", ".mp3", ".fbx", ".pfx", ".cs", ".ttf", ".otf", ".cine", ".scene", ".lgraph",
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

            if (!ok) return false;

            path = Virtual3D.Core.ResourceManager.NormalizePath(dc.FilePath);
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
                               typeof(Virtual3D.Draw.Material).IsAssignableFrom(propType) ||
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
                || prop.Category == "Materials"
                || typeof(Virtual3D.Draw.Material).IsAssignableFrom(propType);
            float rowHeight = isMultiline
                ? multiEditorH + 4f
                : ((isAssetPath || isClassRef || isReferenceProp || propType == typeof(Tex2D)) ? 74 : 24);
            var row = new PropertyRow { Size = new Vector2(w, rowHeight) };

            string formattedName = GetPropertyDisplayName(prop);
            float labelWidth = ComputePropertyLabelColumnWidth(formattedName, w);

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
            

            // Label column — width follows measured text + gap before value controls
            float labelY = (isAssetPath || isClassRef || isReferenceProp || propType == typeof(Tex2D) || isMultiline)
                ? (rowHeight - 18) / 2f
                : 3;
            var description = prop.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()?.Description;
            float labelTextWidth = Math.Max(20f, labelWidth - PropertyLabelLeftPadding - PropertyLabelValueGap);
            var label = new HighlightedTextLabel { 
                Text = formattedName, 
                HighlightText = _searchFilter,
                Position = new Vector2(PropertyLabelLeftPadding, labelY), 
                Size = new Vector2(labelTextWidth, 18), 
                TextScale = PropertyLabelTextScale, 
                TextColor = GameUI.CurrentTheme.TextColor,
                Tooltip = string.IsNullOrEmpty(description) ? null : GameUI.L(description),
                ClipsContent = true
            };
            row.AddChild(label);

            // Color Swatch Detection
            if ((propType == typeof(Vector3) || propType == typeof(Vector4)) && (prop.Name.Contains("Color") || prop.Name.Contains("Tint") || prop.Name.Contains("Color4")))
            {
                Vector4 colorVal = (propType == typeof(Vector3)) ? new Vector4((Vector3)val!, 1.0f) : (Vector4)val!;
                var swatch = new ColorSwatch { Position = new Vector2(labelWidth - 22, (rowHeight - 14) / 2f), Size = new Vector2(14, 14), Color = colorVal };
                swatch.OnClick = () => OpenColorPicker(prop, swatch);
                row.AddChild(swatch);
                binders.Add(new PropertyBinder { Property = prop, Control = swatch, Background = bg });
            }

            float valX = labelWidth;
            if (isAssetPath && !typeof(Virtual3D.Draw.Material).IsAssignableFrom(propType))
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

                // Entire row (label / preview / path) accepts the same asset drop.
                WireRowDrop(bg, data => TryAcceptAssetPathDrop(prop, data, out _), data =>
                {
                    if (TryAcceptAssetPathDrop(prop, data, out string path))
                        ApplyStringPropertyDrop(prop, path);
                });
            }
            else if (typeof(Virtual3D.Draw.Material).IsAssignableFrom(propType))
            {
                var preview = new AssetPreviewControl { Position = new Vector2(labelWidth + 5, 5), Size = new Vector2(64, 64) };
                if (val is Virtual3D.Draw.Material mat)
                {
                    preview.AssetPath = Virtual3D.Core.ResourceManager.NormalizePath(mat.FilePath ?? mat.Name ?? "");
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
                            TryAssignMaterialToProperty(prop, preview, Virtual3D.Core.ResourceManager.NormalizePath(dc.FilePath));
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
                            preview.AssetPath = Virtual3D.Core.ResourceManager.NormalizePath(dc.FilePath);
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

            // Sync background and value area size if row is resized by IVBox
            row.OnUpdateAction = (args) => {
                if (bg.Size.X != row.Size.X)
                {
                    bg.Size = new Vector2(row.Size.X, row.Size.Y);
                    
                    // Update value area width
                    float currentValWidth = row.Size.X - valX;
                    valArea.Size = new Vector2(currentValWidth, valArea.Size.Y);
                    float internalW = currentValWidth - 10;

                    // Update children of value area
                    foreach (var child in valArea.Children)
                    {
                        if (child is INodeReferenceField nodeRef)
                        {
                            nodeRef.Size = new Vector2(internalW, nodeRef.Size.Y);
                        }
                        else if (child is TextInput ti && !ti.GetType().Name.Contains("Number"))
                        {
                            ti.Size = new Vector2(internalW, ti.Size.Y);
                        }
                        else if (child is ITextEditor multiEditor)
                        {
                            multiEditor.Size = new Vector2(internalW, multiEditor.Size.Y);
                        }
                        else if (child is EnumSelector sel)
                        {
                            sel.Size = new Vector2(internalW, sel.Size.Y);
                            sel.Position = new Vector2(0, sel.Position.Y);
                        }
                        else if (child is IHBox vrow && !vrow.AutoSizeChildren)
                        {
                            vrow.Size = new Vector2(currentValWidth, vrow.Size.Y);
                            // Vector items or Slider Row need a share of the space
                            float spacing = (vrow.Children.Count - 1) * vrow.Interval;
                            
                            // Special case: Slider Row [NumberInput, Slider]
                            bool isSliderRow = vrow.Children.Count == 2 && vrow.Children[0] is NumberInput && vrow.Children[1] is ISlider;
                            
                            if (isSliderRow)
                            {
                                vrow.Children[0].Size = new Vector2(55, vrow.Children[0].Size.Y);
                                vrow.Children[1].Size = new Vector2(internalW - 60, vrow.Children[1].Size.Y);
                            }
                            else
                            {
                                float itemW = (internalW - spacing) / Math.Max(1, vrow.Children.Count);
                                foreach (var vitem in vrow.Children)
                                {
                                    vitem.Size = new Vector2(itemW, vitem.Size.Y);
                                    // Vector inputs are IHBoxes with a color accent + NumberInput
                                    if (vitem is IHBox box && box.Children.Count >= 2)
                                    {
                                        box.Children[1].Size = new Vector2(itemW - box.Children[0].Size.X, box.Children[1].Size.Y);
                                    }
                                }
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
                    Icon = ResolveGraphNodeReferenceIcon(propType!)
                };
                nodeField.OnValueChanged = (node) =>
                {
                    var targetObjLocal = prop.TargetObject ?? _target;
                    object? oldVal = prop.GetValue(_target);
                    if (ReferenceEquals(oldVal, node)) return;
                    // Accept GraphNode / GameNode / SoundNode (any GraphNode subclass) into typed slots.
                    if (node != null && !propType!.IsInstanceOfType(node))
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
                var input = new TextInput { Text = isMixed ? MixedValueLabel : (val?.ToString() ?? ""), Size = new Vector2(valWidth, 24), TextScale = 0.75f, CanFocus = true };
                object? originalVal = null;
                input.OnFocusGained = (t) =>
                {
                    originalVal = prop.GetValue(_target);
                    CaptureMultiEditBaselines(prop);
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

                var input = new NumberInput { Value = Convert.ToDouble(val ?? 0), Size = new Vector2(55, 24), TextScale = 0.70f, Min = min, Max = max, CanFocus = true, IntegerMode = propType == typeof(int) };
                if (isMixed)
                    input.Text = MixedValueLabel;

                object? originalVal = null;
                bool sliderDragCaptured = false;

                if (propType == typeof(float) || (propType == typeof(int) && (min != 0 || max != 10)))
                {
                    if (max > min)
                    {
                        slider = new ISlider { Size = new Vector2(valWidth - 60, 24), Value = Math.Clamp(((startValue ?? 0) - min) / (max - min), 0, 1) };
                        slider.OnRightClick = () => ShowPropertyRangePopup(prop, slider, propType);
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
                            WritePropertyToAllTargets(prop, finalVal);
                            input.SetValue(Convert.ToDouble(finalVal, System.Globalization.CultureInfo.InvariantCulture), notify: false);
                        };

                        slider.OnDragEnd = (v) => {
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
                }

                input.OnFocusGained = (t) =>
                {
                    originalVal = prop.GetValue(_target);
                    CaptureMultiEditBaselines(prop);
                };
                
                input.OnTextChanged = (text) => {
                    var culture = System.Globalization.CultureInfo.InvariantCulture;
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
                binders.Add(new PropertyBinder { Property = prop, Control = input, Slider = slider, Background = bg });
                valContainer.AddChild(input);
                if (slider != null) valContainer.AddChild(slider);
                valArea.AddChild(valContainer);
            }
            else if (propType == typeof(bool))
            {
                var toggle = new IToggleSwitch { Size = new Vector2(92, 24) };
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
                        RebuildIfDynamicVisibilityChanged(beforeKeys);
                };
                binders.Add(new PropertyBinder { Property = prop, Control = toggle, Background = bg });
                
                valArea.AutoSizeChildren = false;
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
                        RebuildIfDynamicVisibilityChanged(beforeKeys);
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
                float itemW = (valWidth - 5) / 2;
                var vrow = new IHBox { Size = new Vector2(valWidth, 24), Interval = 5, AutoSizeChildren = false };
                bool mixX = isMixed || IsVectorComponentMixed(prop, 0);
                bool mixY = isMixed || IsVectorComponentMixed(prop, 1);
                
                var xIn = CreateVectorInput(vrow, v.X, itemW, new Vector4(0.8f, 0.2f, 0.2f, 1.0f), (t) => {
                    if (float.TryParse(t, System.Globalization.CultureInfo.InvariantCulture, out float x)) {
                        var val2 = (Vector2)prop.GetValue(_target)!;
                        var final = new Vector2(x, val2.Y);
                        WritePropertyToAllTargets(prop, final);
                    }
                }, prop, mixX);
                var yIn = CreateVectorInput(vrow, v.Y, itemW, new Vector4(0.2f, 0.8f, 0.2f, 1.0f), (t) => {
                    if (float.TryParse(t, System.Globalization.CultureInfo.InvariantCulture, out float y)) {
                        var val2 = (Vector2)prop.GetValue(_target)!;
                        var final = new Vector2(val2.X, y);
                        WritePropertyToAllTargets(prop, final);
                    }
                }, prop, mixY);
                
                binders.Add(new PropertyBinder { Property = prop, Control = xIn, VectorIndex = 0, Background = bg });
                binders.Add(new PropertyBinder { Property = prop, Control = yIn, VectorIndex = 1, Background = bg });
                valArea.AddChild(vrow);
            }
            else if (propType == typeof(Vector3))
            {
                Vector3 v = (Vector3)(val ?? Vector3.Zero);
                float itemW = (valWidth - 10) / 3;
                var vrow = new IHBox { Size = new Vector2(valWidth, 24), Interval = 5, AutoSizeChildren = false };
                var xIn = CreateVectorInput(vrow, v.X, itemW, new Vector4(0.8f, 0.2f, 0.2f, 1.0f), (t) => {
                    if (float.TryParse(t, System.Globalization.CultureInfo.InvariantCulture, out float x)) { var curVal = (Vector3)prop.GetValue(_target)!; WritePropertyToAllTargets(prop, new Vector3(x, curVal.Y, curVal.Z)); }
                }, prop, isMixed || IsVectorComponentMixed(prop, 0));
                var yIn = CreateVectorInput(vrow, v.Y, itemW, new Vector4(0.2f, 0.8f, 0.2f, 1.0f), (t) => {
                    if (float.TryParse(t, System.Globalization.CultureInfo.InvariantCulture, out float y)) { var curVal = (Vector3)prop.GetValue(_target)!; WritePropertyToAllTargets(prop, new Vector3(curVal.X, y, curVal.Z)); }
                }, prop, isMixed || IsVectorComponentMixed(prop, 1));
                var zIn = CreateVectorInput(vrow, v.Z, itemW, new Vector4(0.2f, 0.2f, 0.8f, 1.0f), (t) => {
                    if (float.TryParse(t, System.Globalization.CultureInfo.InvariantCulture, out float z)) { var curVal = (Vector3)prop.GetValue(_target)!; WritePropertyToAllTargets(prop, new Vector3(curVal.X, curVal.Y, z)); }
                }, prop, isMixed || IsVectorComponentMixed(prop, 2));
                
                binders.Add(new PropertyBinder { Property = prop, Control = xIn, VectorIndex = 0, Background = bg });
                binders.Add(new PropertyBinder { Property = prop, Control = yIn, VectorIndex = 1, Background = bg });
                binders.Add(new PropertyBinder { Property = prop, Control = zIn, VectorIndex = 2, Background = bg });
                valArea.AddChild(vrow);
            }
            else if (propType == typeof(Vector4))
            {
                Vector4 v = (Vector4)(val ?? Vector4.Zero);
                float itemW = (valWidth - 15) / 4;
                var vrow = new IHBox { Size = new Vector2(valWidth, 24), Interval = 5, AutoSizeChildren = false };
                var xIn = CreateVectorInput(vrow, v.X, itemW, new Vector4(0.8f, 0.2f, 0.2f, 1.0f), (t) => {
                    if (float.TryParse(t, System.Globalization.CultureInfo.InvariantCulture, out float x)) { var curVal = (Vector4)prop.GetValue(_target)!; WritePropertyToAllTargets(prop, new Vector4(x, curVal.Y, curVal.Z, curVal.W)); }
                }, prop, isMixed || IsVectorComponentMixed(prop, 0));
                var yIn = CreateVectorInput(vrow, v.Y, itemW, new Vector4(0.2f, 0.8f, 0.2f, 1.0f), (t) => {
                    if (float.TryParse(t, System.Globalization.CultureInfo.InvariantCulture, out float y)) { var curVal = (Vector4)prop.GetValue(_target)!; WritePropertyToAllTargets(prop, new Vector4(curVal.X, y, curVal.Z, curVal.W)); }
                }, prop, isMixed || IsVectorComponentMixed(prop, 1));
                var zIn = CreateVectorInput(vrow, v.Z, itemW, new Vector4(0.2f, 0.2f, 0.8f, 1.0f), (t) => {
                    if (float.TryParse(t, System.Globalization.CultureInfo.InvariantCulture, out float z)) { var curVal = (Vector4)prop.GetValue(_target)!; WritePropertyToAllTargets(prop, new Vector4(curVal.X, curVal.Y, z, curVal.W)); }
                }, prop, isMixed || IsVectorComponentMixed(prop, 2));
                var wIn = CreateVectorInput(vrow, v.W, itemW, new Vector4(0.8f, 0.8f, 0.8f, 1.0f), (t) => {
                    if (float.TryParse(t, System.Globalization.CultureInfo.InvariantCulture, out float w)) { var curVal = (Vector4)prop.GetValue(_target)!; WritePropertyToAllTargets(prop, new Vector4(curVal.X, curVal.Y, curVal.Z, w)); }
                }, prop, isMixed || IsVectorComponentMixed(prop, 3));
                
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

            // List Header
            var headerRow = new PropertyListHeader
            {
                Title = formattedName,
                Size = new Vector2(w, 28)
            };
            headerRow.OnAddClicked = () =>
            {
                Type itemType = prop.PropertyType.GetGenericArguments()[0];
                if (itemType == typeof(string)) list.Add("");
                else if (itemType == typeof(float)) list.Add(0.0f);
                else if (itemType == typeof(int)) list.Add(0);
                RebuildUI();
            };
            targetContainer.AddChild(headerRow);

            // List Items
            bool isAssetList = prop.Name.ToLower().Contains("texture") || prop.Name.ToLower().Contains("image") || prop.Name.ToLower().Contains("icon") || prop.Name.ToLower().Contains("fx") || prop.Name.ToLower().Contains("effect") || prop.Name.ToLower().Contains("event");
            
            for (int i = 0; i < list.Count; i++)
            {
                int index = i;
                float rowHeight = isAssetList ? 74 : 24;
                var itemBg = new PropertyRowBackground { Size = new Vector2(w, rowHeight), LabelWidth = 160 };
                var row = new PropertyRow { Size = new Vector2(w, rowHeight), Bg = itemBg };
                row.AddChild(itemBg);

                row.AddChild(new TextLabel { Text = $"  [{i}]", Position = new Vector2(30, isAssetList ? (rowHeight - 18) / 2f : 3), Size = new Vector2(130, 18), TextScale = 0.6f, TextColor = new Vector4(0.6f, 0.6f, 0.6f, 1.0f) });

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
                            string path = Virtual3D.Core.ResourceManager.NormalizePath(dc.FilePath);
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
            var menu = new IVBox { Size = new Vector2(140, 72), Padding = new Vector4(2), BackgroundColor = new Vector4(0.15f, 0.15f, 0.18f, 1.0f) };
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
                CaptureMultiEditBaselines(prop);
                object? oldVal = prop.GetValue(_target);
                WritePropertyToAllTargets(prop, _propertyClipboard);
                var targetObjLocal = prop.TargetObject ?? _target;
                if (prop.Info != null && ShouldCommitPropertyChange(prop, oldVal, _propertyClipboard))
                    PushPropertyChange(prop, targetObjLocal, oldVal, _propertyClipboard);
                else
                    ClearMultiEditBaselines();
                RebuildUI();
                OwnerUI?.Roots.Remove(menu);
            };

            menu.AddChild(resetBtn);
            menu.AddChild(copyBtn);
            menu.AddChild(pasteBtn);

            // Add to GameUI.Roots to overlay everything
            OwnerUI?.Roots.Add(menu);
            
            // Dismiss menu on click elsewhere
            menu.OnUpdateAction = (args) => {
                if (GameInput.IsButtonPressed((int)MouseButton.Left) && !menu.IsMouseWithinBounds())
                    OwnerUI?.Roots.Remove(menu);
            };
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
                    bool isMesh = ext == ".fbx";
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

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.ComponentModel;
using OpenTK.Mathematics;

namespace Virtual3D.UI
{
    public static class UISerializer
    {
        public class UIData
        {
            public float[] ReferenceResolution { get; set; } = new float[] { 1920, 1080 };
            public bool UseOpacity { get; set; }
            public float Opacity { get; set; } = 1f;
            public List<ControlData> Roots { get; set; } = new List<ControlData>();
        }

        public class ControlData
        {
            public string Type { get; set; } = "";
            public string Name { get; set; } = "";
            public Dictionary<string, object> Properties { get; set; } = new Dictionary<string, object>();
            public List<ControlData> Children { get; set; } = new List<ControlData>();
        }

        public static void Save(string path, GameUI ui, Vector2 referenceResolution)
        {
            var data = new UIData
            {
                ReferenceResolution = new float[] { referenceResolution.X, referenceResolution.Y },
                UseOpacity = ui.UseOpacity,
                Opacity = ui.Opacity,
                Roots = SerializeControlsRecursive(ui.Roots, new HashSet<UIControl>(), referenceResolution, true)
            };

            var options = new JsonSerializerOptions { WriteIndented = true };
            string json = JsonSerializer.Serialize(data, options);
            File.WriteAllText(path, json);
        }

        public static UICollection LoadFromJson(string json, Vector2? targetResolution = null)
        {
            if (string.IsNullOrEmpty(json)) return new UICollection();

            try
            {
                var data = JsonSerializer.Deserialize<UIData>(json);
                if (data == null) return new UICollection();

                Vector2 scale = Vector2.One;
                Vector2 centeringOffset = Vector2.Zero;
                Vector2 refRes = (data.ReferenceResolution != null && data.ReferenceResolution.Length >= 2) 
                    ? new Vector2(data.ReferenceResolution[0], data.ReferenceResolution[1]) 
                    : new Vector2(1920, 1080);

                Vector2 axialScale = Vector2.One;
                if (targetResolution.HasValue && refRes.X > 0 && refRes.Y > 0)
                {
                    // Map designer canvas → play surface on both axes so a full-screen layout
                    // fills Test Project / builds the way it filled the GUI Viewport.
                    float scaleX = targetResolution.Value.X / refRes.X;
                    float scaleY = targetResolution.Value.Y / refRes.Y;
                    axialScale = new Vector2(scaleX, scaleY);
                    scale = axialScale;
                    centeringOffset = Vector2.Zero;

                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[UISerializer] Applying UI scale (axial {axialScale}) (Ref: {refRes}, Target: {targetResolution})");
                }
                else
                {
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[UISerializer] Applying UI scale {scale} (Ref: {refRes}, Target: {targetResolution})");
                }

                var roots = DeserializeControlsRecursive(data.Roots, scale, axialScale, centeringOffset, refRes, targetResolution, true, targetResolution ?? refRes, refRes);
                var finalRoots = new UICollection
                {
                    UseOpacity = data.UseOpacity,
                    Opacity = data.Opacity
                };
                foreach (var root in roots)
                {
                    if (root.GetType().Name == "IDesignerBoard")
                    {
                        foreach (var child in root.Children.OfType<UIControl>().ToList()) // Use ToList and cast to UIControl
                        {
                            child.Parent = null; // Detach from the board
                            finalRoots.Add(child);
                        }
                    }
                    else
                    {
                        finalRoots.Add(root);
                    }
                }
                return finalRoots;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[UISerializer] Error loading UI from JSON: {ex.Message}");
                return new UICollection();
            }
        }

        public static UICollection Load(string path, Vector2? targetResolution = null)
        {
            if (!File.Exists(path)) return new UICollection();
            return LoadFromJson(File.ReadAllText(path), targetResolution);
        }

        /// <summary>
        /// Deep-clone a control (and its children) via the same serialize/deserialize path as .ui files.
        /// No resolution scaling is applied — the copy keeps design-space sizes and positions.
        /// </summary>
        public static UIControl? CloneControl(UIControl source)
        {
            if (source == null) return null;

            try
            {
                var dataList = SerializeControlsRecursive(new[] { source }, new HashSet<UIControl>());
                if (dataList.Count == 0) return null;

                // Round-trip through JSON so property values become JsonElement (same as Load).
                var envelope = new UIData
                {
                    ReferenceResolution = new float[] { 1f, 1f },
                    Roots = dataList
                };
                string json = JsonSerializer.Serialize(envelope);
                var restored = JsonSerializer.Deserialize<UIData>(json);
                if (restored?.Roots == null || restored.Roots.Count == 0)
                    return null;

                var roots = DeserializeControlsRecursive(
                    restored.Roots,
                    Vector2.One,
                    Vector2.One,
                    Vector2.Zero,
                    Vector2.One,
                    null,
                    false,
                    Vector2.One,
                    Vector2.One);

                return roots.Count > 0 ? roots[0] : null;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[UISerializer] CloneControl failed: {ex.Message}");
                return null;
            }
        }

        private static List<UIControl> DeserializeControlsRecursive(List<ControlData> controls, Vector2 uniformScale, Vector2 axialScale, Vector2 centeringOffset, Vector2 refRes, Vector2? targetResolution, bool isRootContext, Vector2 currentContextSize, Vector2 designContextSize)
        {
            var result = new List<UIControl>();
            if (controls == null) return result;

            foreach (var data in controls)
            {
                Type? type = null;
                string typeKey = data.Type ?? "";
                // Short name "RlUIControl" or full name
                if (typeKey == "RlUIControl" || typeKey.EndsWith(".RlUIControl", StringComparison.Ordinal))
                    type = typeof(Virtual3D.World.RlUIControl);
                else
                {
                    foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        type = assembly.GetType(data.Type);
                        if (type != null) break;
                        // Also try simple name match
                        if (!typeKey.Contains('.'))
                        {
                            foreach (var t in assembly.GetTypes())
                            {
                                if (t.Name == typeKey && typeof(UIControl).IsAssignableFrom(t))
                                {
                                    type = t;
                                    break;
                                }
                            }
                            if (type != null) break;
                        }
                    }
                }

                // Resonance: RL UIControl class by simple Type name (GameConv.ui, custom chrome).
                if (type == null && !string.IsNullOrEmpty(typeKey) && !typeKey.Contains('.'))
                {
                    try
                    {
                        var session = VirtualEngine.Resonance.ResonanceSession.Current;
                        if (session.TryFindScriptForClass(typeKey, out _, out _) &&
                            session.IsRlClassOfKind(typeKey, "UIControl"))
                            type = typeof(Virtual3D.World.RlUIControl);
                    }
                    catch { /* best-effort */ }
                }

                // Resonance: Type is an RL class name with ScriptPath in properties (or discover by class).
                if (type == null &&
                    data.Properties != null &&
                    (data.Properties.ContainsKey("ScriptPath") || data.Properties.ContainsKey("ClassName")))
                {
                    type = typeof(Virtual3D.World.RlUIControl);
                }

                if (type == null)
                {
                    // Special case for IDesignerBoard (ignore in game)
                    if (data.Type.Contains("IDesignerBoard"))
                    {
                        result.AddRange(DeserializeControlsRecursive(data.Children, uniformScale, axialScale, centeringOffset, refRes, targetResolution, isRootContext, currentContextSize, designContextSize));
                    }
                    else
                    {
                        Console.WriteLine($"[UISerializer] Warning: Could not resolve type '{data.Type}'. Skipping.");
                    }
                    continue;
                }

                if (type.IsAbstract) continue;

                try
                {
                    var control = Activator.CreateInstance(type) as UIControl;
                    if (control == null) continue;

                    if (!string.IsNullOrEmpty(data.Name))
                        control.Name = data.Name;

                    // 1. Set all internal properties first
                    foreach (var prop in type.GetProperties())
                    {
                        if (data.Properties.TryGetValue(prop.Name, out var rawVal))
                        {
                            try
                            {
                                object? finalVal = rawVal;
                                if (finalVal is JsonElement je) finalVal = ConvertJsonElement(je, prop.PropertyType);
                                prop.SetValue(control, finalVal);
                            }
                            catch (Exception ex)
                            {
                                Console.WriteLine(
                                    $"[UISerializer] Failed to set {type.Name}.{prop.Name}: {ex.Message}");
                            }
                        }
                    }

                    // If Type was an RL class name, bind ScriptPath/ClassName.
                    if (control is Virtual3D.World.RlUIControl rlCtrl)
                    {
                        if (string.IsNullOrWhiteSpace(rlCtrl.ClassName) &&
                            !typeKey.Contains('.') &&
                            typeKey != "RlUIControl")
                            rlCtrl.ClassName = typeKey;
                        if (string.IsNullOrWhiteSpace(rlCtrl.ScriptPath) &&
                            !string.IsNullOrWhiteSpace(rlCtrl.ClassName))
                        {
                            try
                            {
                                var session = VirtualEngine.Resonance.ResonanceSession.Current;
                                if (session.TryFindScriptForClass(rlCtrl.ClassName, out var path, out _))
                                    rlCtrl.ScriptPath = path;
                            }
                            catch { /* best-effort */ }
                        }
                        rlCtrl.EnsureBound();
                    }

                    // .ui layouts (menus, HUDs, game chrome) always stay in-display.
                    // Detachable OS floating panels are created from editor code, not .ui files.
                    if (control is IWindow loadedWindow)
                        loadedWindow.CanBeOSWindow = false;

                    Vector2 designSize = control.Size;

                    // 2. Apply Custom Anchoring/Scaling logic
                    if (targetResolution.HasValue)
                    {
                        Vector2 designPos = control.Position;
                        Vector2 parentLive = currentContextSize;
                        Vector2 parentDesign = designContextSize.X > 0.5f && designContextSize.Y > 0.5f
                            ? designContextSize
                            : refRes;
                        float parentScaleX = parentLive.X / Math.Max(1f, parentDesign.X);
                        float parentScaleY = parentLive.Y / Math.Max(1f, parentDesign.Y);

                        // Default Left/Top: scale into the live parent (not a uniform letterbox).
                        // A canvas-sized title image then fills Test Project / standalone output.
                        float newW = designSize.X * parentScaleX;
                        float newH = designSize.Y * parentScaleY;
                        float newX = designPos.X * parentScaleX;
                        float newY = designPos.Y * parentScaleY;

                        if (isRootContext && centeringOffset != Vector2.Zero)
                        {
                            newX += centeringOffset.X;
                            newY += centeringOffset.Y;
                        }

                        // Roots only. A child within 30px of its parent (the conversation portrait)
                        // was being stretched to the full parent, so authored insets never showed.
                        const float coverSnap = 30.0f;
                        bool coversParent = isRootContext
                            && designPos.X <= coverSnap && designPos.Y <= coverSnap
                            && (designPos.X + designSize.X) >= parentDesign.X - coverSnap
                            && (designPos.Y + designSize.Y) >= parentDesign.Y - coverSnap;

                        if (coversParent)
                        {
                            newX = 0f;
                            newY = 0f;
                            newW = parentLive.X;
                            newH = parentLive.Y;
                        }

                        bool hasHorizontalAnchor = control.HorizontalAnchor != UIAnchorX.Left;
                        bool hasVerticalAnchor = control.VerticalAnchor != UIAnchorY.Top;

                        if (!coversParent && (isRootContext || hasHorizontalAnchor || hasVerticalAnchor))
                        {
                            Vector2 anchorTargetSize = parentLive;

                            if (control.HorizontalAnchor == UIAnchorX.Right)
                            {
                                float distFromRight = parentDesign.X - (designPos.X + designSize.X);
                                newX = anchorTargetSize.X - distFromRight * parentScaleX - newW;
                                if (distFromRight < 5.0f) newX = anchorTargetSize.X - newW;
                            }
                            else if (control.HorizontalAnchor == UIAnchorX.Center)
                            {
                                float offsetFromCenter = (designPos.X + designSize.X * 0.5f) - parentDesign.X * 0.5f;
                                newX = anchorTargetSize.X * 0.5f + (offsetFromCenter * parentScaleX) - newW * 0.5f;
                            }
                            else if (control.HorizontalAnchor == UIAnchorX.Stretch)
                            {
                                float distFromLeft = designPos.X;
                                float distFromRight = parentDesign.X - (designPos.X + designSize.X);

                                float snapThresholdX = isRootContext ? coverSnap : 5.0f;
                                if (distFromLeft < snapThresholdX) distFromLeft = 0;
                                if (distFromRight < snapThresholdX) distFromRight = 0;

                                newX = distFromLeft * parentScaleX;
                                newW = anchorTargetSize.X - distFromRight * parentScaleX - newX;

                                if (isRootContext && distFromRight == 0 && distFromLeft == 0)
                                {
                                    newX = 0;
                                    newW = anchorTargetSize.X;
                                }
                            }

                            if (control.VerticalAnchor == UIAnchorY.Bottom)
                            {
                                float distFromBottom = parentDesign.Y - (designPos.Y + designSize.Y);
                                newY = anchorTargetSize.Y - distFromBottom * parentScaleY - newH;
                                if (distFromBottom < 5.0f) newY = anchorTargetSize.Y - newH;
                            }
                            else if (control.VerticalAnchor == UIAnchorY.Middle)
                            {
                                float offsetFromMiddle = (designPos.Y + designSize.Y * 0.5f) - parentDesign.Y * 0.5f;
                                newY = anchorTargetSize.Y * 0.5f + (offsetFromMiddle * parentScaleY) - newH * 0.5f;
                            }
                            else if (control.VerticalAnchor == UIAnchorY.Stretch)
                            {
                                float distFromTop = designPos.Y;
                                float distFromBottom = parentDesign.Y - (designPos.Y + designSize.Y);

                                float snapThresholdY = isRootContext ? coverSnap : 5.0f;
                                if (distFromTop < snapThresholdY) distFromTop = 0;
                                if (distFromBottom < snapThresholdY) distFromBottom = 0;

                                newY = distFromTop * parentScaleY;
                                newH = anchorTargetSize.Y - distFromBottom * parentScaleY - newY;

                                if (isRootContext && distFromBottom == 0 && distFromTop == 0)
                                {
                                    newY = 0;
                                    newH = anchorTargetSize.Y;
                                }
                            }
                        }

                        control.Position = new Vector2(newX, newY);
                        control.Size = new Vector2(newW, newH);

                        float avgScale = (parentScaleX + parentScaleY) * 0.5f;
                        foreach (var prop in type.GetProperties())
                        {
                            if (data.Properties.TryGetValue(prop.Name, out var rawVal))
                            {
                                if (prop.Name == "Padding" && rawVal is JsonElement jPad && jPad.ValueKind == JsonValueKind.Array)
                                {
                                   var pad = (Vector4)ConvertJsonElement(jPad, typeof(Vector4));
                                   prop.SetValue(control, new Vector4(pad.X * parentScaleX, pad.Y * parentScaleY, pad.Z * parentScaleX, pad.W * parentScaleY));
                                }
                                else if ((prop.Name == "Interval" || prop.Name == "TextScale" || prop.Name == "FontSize")
                                         && (rawVal is JsonElement jNum && jNum.ValueKind == JsonValueKind.Number))
                                {
                                   float val = jNum.GetSingle();
                                   prop.SetValue(control, val * avgScale);
                                }
                            }
                        }
                    }

                    // Load children
                    // Pass BOTH the live scaled size (control.Size) and the original design size (designSize)
                    var children = DeserializeControlsRecursive(data.Children, uniformScale, axialScale, Vector2.Zero, refRes, targetResolution, false, control.Size, designSize);
                    foreach (var child in children)
                    {
                        // IMPORTANT: Disable world transform preservation during load.
                        // The saved positions are already local to the intended parent (after scaling).
                        control.AddChild(child, false);
                    }

                    result.Add(control);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[UISerializer] Error instantiating {data.Type}: {ex.Message}");
                }
            }

            return result;
        }

        private static Type? ResolveType(string fullName)
        {
            Type? type = Type.GetType(fullName);
            if (type != null) return type;

            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                type = asm.GetType(fullName);
                if (type != null) return type;
            }

            // Simple name fallback
            string simpleName = fullName;
            if (simpleName.Contains('.')) simpleName = simpleName.Substring(simpleName.LastIndexOf('.') + 1);
            
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                type = asm.GetTypes().FirstOrDefault(t => t.Name == simpleName);
                if (type != null) return type;
            }

            return null;
        }

        private static object? ConvertJsonElement(JsonElement je, Type targetType)
        {
            bool isNullable = targetType.IsGenericType && targetType.GetGenericTypeDefinition() == typeof(Nullable<>);
            Type innerType = isNullable ? Nullable.GetUnderlyingType(targetType)! : targetType;

            if (innerType == typeof(Vector2))
            {
                var arr = je.EnumerateArray().Select(x => x.GetSingle()).ToArray();
                return new Vector2(arr[0], arr[1]);
            }
            if (innerType == typeof(Vector3))
            {
                var arr = je.EnumerateArray().Select(x => x.GetSingle()).ToArray();
                return new Vector3(arr[0], arr[1], arr[2]);
            }
            if (innerType == typeof(Vector4))
            {
                var arr = je.EnumerateArray().Select(x => x.GetSingle()).ToArray();
                return new Vector4(arr[0], arr[1], arr[2], arr[3]);
            }
            if (innerType == typeof(bool))
            {
                if (je.ValueKind == JsonValueKind.True) return true;
                if (je.ValueKind == JsonValueKind.False) return false;
                if (je.ValueKind == JsonValueKind.Number) return je.GetInt32() != 0;
                if (je.ValueKind == JsonValueKind.String
                    && bool.TryParse(je.GetString(), out bool parsed))
                    return parsed;
                return false;
            }

            if (innerType.IsEnum)
            {
                if (je.ValueKind == JsonValueKind.String)
                    return Enum.Parse(innerType, je.GetString()!);
                if (je.ValueKind == JsonValueKind.Number)
                    return Enum.ToObject(innerType, je.GetInt32());
            }

            if (je.ValueKind == JsonValueKind.Number) return Convert.ChangeType(je.GetDouble(), innerType);
            if (je.ValueKind == JsonValueKind.True) return true;
            if (je.ValueKind == JsonValueKind.False) return false;
            if (je.ValueKind == JsonValueKind.String) return je.GetString();

            return null;
        }

        private static List<ControlData> SerializeControlsRecursive(
            IEnumerable<UIControl> controls,
            HashSet<UIControl> visited,
            Vector2? canvasSize = null,
            bool isRootContext = true)
        {
            var result = new List<ControlData>();
            foreach (var control in controls)
            {
                if (control == null || visited.Contains(control)) continue;
                visited.Add(control);

                // If the control is internal (like Window.ContentRoot) or it's the DesignerBoard itself,
                // we don't save IT, but we should save its children into this list (flattening).
                if (control.IsInternal || control.GetType().Name == "IDesignerBoard")
                {
                    result.AddRange(SerializeControlsRecursive(control.Children, visited, canvasSize, isRootContext));
                    continue;
                }

                var data = new ControlData
                {
                    Type = control.GetType().FullName ?? control.GetType().Name,
                    Name = control.Name,
                    Properties = new Dictionary<string, object>(),
                    Children = SerializeControlsRecursive(control.Children, visited, canvasSize, false)
                };

                // Use reflection to get browsable properties
                var props = control.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
                    .Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0 && 
                           p.GetCustomAttribute<BrowsableAttribute>()?.Browsable != false);

                foreach (var prop in props)
                {
                    // Skip hierarchy properties
                    if (prop.Name == "Parent" || prop.Name == "Children" || prop.Name == "Name" || prop.Name == "OwnerUI" || prop.Name == "IsInternal") continue;
                    
                    try
                    {
                        object? val = prop.GetValue(control);
                        if (val == null) continue;

                        Type pt = prop.PropertyType;
                        bool isSimple = pt.IsPrimitive || pt == typeof(string) || pt.IsEnum || 
                                        pt == typeof(Vector2) || pt == typeof(Vector3) || pt == typeof(Vector4);

                        if (!isSimple) continue; // Skip complex types like Tex2D, UIControl, etc

                        // Convert complex types for JSON
                        if (val is Vector2 v2) data.Properties[prop.Name] = new float[] { v2.X, v2.Y };
                        else if (val is Vector3 v3) data.Properties[prop.Name] = new float[] { v3.X, v3.Y, v3.Z };
                        else if (val is Vector4 v4) data.Properties[prop.Name] = new float[] { v4.X, v4.Y, v4.Z, v4.W };
                        else if (val.GetType().IsEnum) data.Properties[prop.Name] = val.ToString();
                        else data.Properties[prop.Name] = val;
                    }
                    catch { }
                }

                // Persist fill intent for canvas-covering roots so play/load stretches to the output.
                if (isRootContext && canvasSize.HasValue
                    && canvasSize.Value.X > 1f && canvasSize.Value.Y > 1f)
                {
                    const float coverSnap = 30f;
                    Vector2 canvas = canvasSize.Value;
                    if (control.Position.X <= coverSnap && control.Position.Y <= coverSnap
                        && control.Position.X + control.Size.X >= canvas.X - coverSnap
                        && control.Position.Y + control.Size.Y >= canvas.Y - coverSnap)
                    {
                        data.Properties["HorizontalAnchor"] = nameof(UIAnchorX.Stretch);
                        data.Properties["VerticalAnchor"] = nameof(UIAnchorY.Stretch);
                        data.Properties["Position"] = new float[] { 0f, 0f };
                        data.Properties["Size"] = new float[] { canvas.X, canvas.Y };
                    }
                }

                result.Add(data);
            }
            return result;
        }
    }
}

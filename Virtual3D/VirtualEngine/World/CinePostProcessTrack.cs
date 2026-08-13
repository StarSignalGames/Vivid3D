using System;
using System.Collections.Generic;
using System.Reflection;
using System.Linq;
using OpenTK.Mathematics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Virtual3D.Core;

namespace Virtual3D.World
{
    /// <summary>
    /// A snapshot of all post-processing effects and their properties.
    /// </summary>
    public class PostProcessState
    {
        public Dictionary<string, EffectState> Effects { get; set; } = new Dictionary<string, EffectState>();
    }

    /// <summary>
    /// State for a single post-processing effect.
    /// </summary>
    public class EffectState
    {
        public bool Enabled { get; set; }
        public Dictionary<string, object> Properties { get; set; } = new Dictionary<string, object>();
    }

    /// <summary>
    /// A cinematic track that controls all post-processing effects simultaneously.
    /// Captures snapshots of every effect and lerps values between them.
    /// </summary>
    public class CinePostProcessTrack : CineTrack<PostProcessState>
    {
        public CinePostProcessTrack()
        {
            Name = "Post Processing";
            TrackColor = new Vector4(0.6f, 0.4f, 0.9f, 1.0f); // Purple-ish
        }

        public override PostProcessState Evaluate(float time)
        {
            if (Keyframes.Count == 0) return new PostProcessState();
            if (Keyframes.Count == 1) return Keyframes[0].Value;

            var (prevIdx, nextIdx) = FindBracket(time);
            if (prevIdx == -1) return Keyframes[nextIdx].Value;
            if (nextIdx == -1) return Keyframes[prevIdx].Value;

            var prev = Keyframes[prevIdx];
            var next = Keyframes[nextIdx];
            float t = (time - prev.Time) / (next.Time - prev.Time);
            float easedT = Easing.Evaluate(prev.Easing, t);

            return InterpolateState(prev.Value, next.Value, easedT);
        }

        private PostProcessState InterpolateState(PostProcessState a, PostProcessState b, float t)
        {
            var result = new PostProcessState();

            // We iterate over all effects present in the 'a' state (Hold/Step semantics for existence)
            foreach (var kv in a.Effects)
            {
                string effectName = kv.Key;
                var stateA = kv.Value;
                
                if (b.Effects.TryGetValue(effectName, out var stateB))
                {
                    var interpolated = new EffectState
                    {
                        // "should remain enabled until the next keyframe" -> use stateA's enabled status until we hit B
                        Enabled = stateA.Enabled, 
                        Properties = new Dictionary<string, object>()
                    };

                    foreach (var propKv in stateA.Properties)
                    {
                        string propName = propKv.Key;
                        object valA = propKv.Value;

                        if (stateB.Properties.TryGetValue(propName, out object? valB))
                        {
                            interpolated.Properties[propName] = InterpolateValue(valA, valB, t);
                        }
                        else
                        {
                            interpolated.Properties[propName] = valA;
                        }
                    }
                    result.Effects[effectName] = interpolated;
                }
                else
                {
                    // Effect only in A, just keep it
                    result.Effects[effectName] = stateA;
                }
            }

            return result;
        }

        private object InterpolateValue(object a, object b, float t)
        {
            // Handle JsonElement from deserialization
            a = UnwrapJsonElement(a);
            b = UnwrapJsonElement(b);

            if (a is float fa && b is float fb) return fa + (fb - fa) * t;
            if (a is double da && b is double db) return (float)(da + (db - da) * t);
            if (a is int ia && b is int ib) return (int)Math.Round(ia + (ib - ia) * t);
            
            if (a is Vector2 v2a && b is Vector2 v2b) return v2a + (v2b - v2a) * t;
            if (a is Vector3 v3a && b is Vector3 v3b) return v3a + (v3b - v3a) * t;
            if (a is Vector4 v4a && b is Vector4 v4b) return v4a + (v4b - v4a) * t;

            // Fallback to start value (Step/Hold)
            return a;
        }

        private object UnwrapJsonElement(object val)
        {
            if (val is JsonElement el)
            {
                switch (el.ValueKind)
                {
                    case JsonValueKind.Number:
                        return el.GetSingle();
                    case JsonValueKind.True: return true;
                    case JsonValueKind.False: return false;
                    case JsonValueKind.String: return el.GetString() ?? "";
                    case JsonValueKind.Object:
                        // Handle Vectors sent as {X, Y, ...}
                        if (el.TryGetProperty("X", out var x))
                        {
                            float fx = x.GetSingle();
                            float fy = el.TryGetProperty("Y", out var y) ? y.GetSingle() : 0;
                            if (el.TryGetProperty("Z", out var z))
                            {
                                float fz = z.GetSingle();
                                if (el.TryGetProperty("W", out var w)) return new Vector4(fx, fy, fz, w.GetSingle());
                                return new Vector3(fx, fy, fz);
                            }
                            return new Vector2(fx, fy);
                        }
                        return el.ToString();
                }
            }
            // Ensure numbers are floats for interpolation
            if (val is double d) return (float)d;
            if (val is int i) return (float)i;
            return val;
        }

        public override void Apply(float time, object? context = null)
        {
            if (!IsEnabled || IsMuted || Keyframes.Count == 0) return;

            var manager = GameManager.CurrentMap?.PostProcesses;
            if (context is CinePlaybackContext playbackContext && playbackContext.Map != null)
                manager = playbackContext.Map.PostProcesses;

            if (manager == null) return;

            var state = Evaluate(time);
            foreach (var kv in state.Effects)
            {
                var effect = manager.Get(kv.Key);
                if (effect == null) continue;

                var effectState = kv.Value;
                effect.Enabled = effectState.Enabled;

                var type = effect.GetType();
                foreach (var propKv in effectState.Properties)
                {
                    var prop = type.GetProperty(propKv.Key, BindingFlags.Public | BindingFlags.Instance);
                    if (prop != null && prop.CanWrite)
                    {
                        try
                        {
                            object val = UnwrapJsonElement(propKv.Value);
                            if (prop.PropertyType == typeof(float) && val is int i) val = (float)i;
                            if (prop.PropertyType == typeof(float) && val is double d) val = (float)d;
                            
                            // Specific handling for Vector conversions if needed
                            if (prop.PropertyType == typeof(Vector2) && val is Vector2 v2) prop.SetValue(effect, v2);
                            else if (prop.PropertyType == typeof(Vector3) && val is Vector3 v3) prop.SetValue(effect, v3);
                            else if (prop.PropertyType == typeof(Vector4) && val is Vector4 v4) prop.SetValue(effect, v4);
                            else prop.SetValue(effect, Convert.ChangeType(val, prop.PropertyType));
                        }
                        catch { /* Skip errors */ }
                    }
                }
            }
        }

        public void RecordKeyframe(float time, PostProcessManager manager, float threshold = 0f)
        {
            var state = new PostProcessState();
            foreach (var effect in manager.GetAll())
            {
                var effectState = new EffectState
                {
                    Enabled = effect.Enabled
                };

                var props = effect.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance);
                foreach (var prop in props)
                {
                    if (!prop.CanRead || !prop.CanWrite) continue;
                    
                    // Skip internal/hidden properties
                    var browsable = prop.GetCustomAttribute<System.ComponentModel.BrowsableAttribute>();
                    if (browsable != null && !browsable.Browsable) continue;
                    
                    if (prop.GetCustomAttribute<JsonIgnoreAttribute>() != null) continue;

                    // Only capture supported types for now (to keep it clean)
                    var t = prop.PropertyType;
                    if (t == typeof(float) || t == typeof(int) || t == typeof(bool) || t == typeof(string) ||
                        t == typeof(Vector2) || t == typeof(Vector3) || t == typeof(Vector4))
                    {
                        effectState.Properties[prop.Name] = prop.GetValue(effect)!;
                    }
                }
                state.Effects[effect.Name] = effectState;
            }

            AddKeyframe(time, state, threshold);
        }
    }
}

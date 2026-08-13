using System;
using System.Reflection;
using Virtual3D.Scripting;
using System.Text.Json.Serialization;

namespace Virtual3D.World
{
    public class CineScriptTrack : CineEventTrack
    {
        public string ScriptClassName { get; set; } = "ScriptClass";

        [JsonIgnore]
        private object? _instance;
        
        [JsonIgnore]
        private Type? _scriptType;

        public CineScriptTrack()
        {
            Name = "C# Script";
            TrackColor = new OpenTK.Mathematics.Vector4(0.2f, 0.8f, 0.5f, 1.0f); // Greenish code color
            
            // This callback is triggered by CineEventTrack's Evaluate loop when passing a string keyframe
            this.OnApply = InvokeMethod;
        }

        public override void OnPlaybackStart(object? context)
        {
            base.OnPlaybackStart(context);
            _instance = null;
            _scriptType = null;
        }

        public override void Stop()
        {
            base.Stop();
            _instance = null;
            _scriptType = null;
            ResetPlayback();
        }
        
        private void TryInstantiate()
        {
            if (_instance != null) return;
            
            _scriptType = ScriptManager.Instance.GetScriptType(ScriptClassName);
            if (_scriptType != null)
            {
                try
                {
                    _instance = Activator.CreateInstance(_scriptType);
                    Console.WriteLine($"[CineScriptTrack] Instantiated '{ScriptClassName}'.");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[CineScriptTrack] Failed to instantiate '{ScriptClassName}': {ex.Message}");
                }
            }
            else
            {
                Console.WriteLine($"[CineScriptTrack] Type '{ScriptClassName}' not found in ScriptManager.");
            }
        }

        private void InvokeMethod(string methodName)
        {
            if (string.IsNullOrWhiteSpace(methodName)) return;

            TryInstantiate();
            if (_instance == null || _scriptType == null) return;

            try
            {
                var method = _scriptType.GetMethod(methodName, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
                if (method != null)
                {
                    method.Invoke(_instance, null);
                    Console.WriteLine($"[CineScriptTrack] Invoked '{methodName}' on '{ScriptClassName}'.");
                }
                else
                {
                    Console.WriteLine($"[CineScriptTrack] Method '{methodName}' not found on '{ScriptClassName}'.");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[CineScriptTrack] Error invoking '{methodName}' on '{ScriptClassName}': {ex.InnerException?.Message ?? ex.Message}");
            }
        }
    }
}

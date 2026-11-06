using System;
using Virtual3D.Core;

namespace Virtual3D.World
{
    /// <summary>
    /// Project-scoped session object (player profile, quests, …).
    /// Created once when play/game starts; survives scene loads; disposed on stop.
    /// Assign the concrete script class via Tools → Project Settings (not Scene Settings).
    /// </summary>
    public abstract class GameGlobal
    {
        /// <summary>Called once when the play session / game run begins.</summary>
        public virtual void OnStart() { }

        /// <summary>Called when play stops or the game state is destroyed.</summary>
        public virtual void OnStop() { }

        /// <summary>Per-frame while playing (editor play or standalone).</summary>
        public virtual void OnUpdate(float deltaSeconds) { }

        /// <summary>
        /// Fired after a scene finishes loading while this global is already alive
        /// (mid-play map change). Not called for the first scene of a session —
        /// use <see cref="OnStart"/> for that.
        /// </summary>
        public virtual void OnSceneLoaded(GameGraph? graph) { }
    }

    /// <summary>Creates / ticks / stops the project <see cref="GameGlobal"/> for a play session.</summary>
    public static class GameGlobalRuntime
    {
        /// <summary>Active session instance, if any.</summary>
        public static GameGlobal? Current { get; private set; }

        /// <summary>
        /// Resolve <see cref="ProjectSettings.GameGlobalClass"/> and start it if not already running.
        /// Safe to call on every scene load — does not recreate an existing instance.
        /// </summary>
        public static GameGlobal? EnsureStarted()
        {
            if (Current != null)
                return Current;
            return TryStart();
        }

        /// <summary>Create and <see cref="GameGlobal.OnStart"/> the configured class. No-op if unset or already running.</summary>
        public static GameGlobal? TryStart()
        {
            if (Current != null)
                return Current;

            string? className = ProjectSettings.Current.GameGlobalClass;
            if (string.IsNullOrWhiteSpace(className))
                return null;

            GameGlobal? instance = null;

            // Prefer C# GameGlobal when both exist (quest/save CLR types). Fall back to RL.
            var type = Scripting.ScriptManager.Instance?.GetScriptType(className);
            if (type != null && typeof(GameGlobal).IsAssignableFrom(type) && !type.IsAbstract)
            {
                try
                {
                    instance = Activator.CreateInstance(type) as GameGlobal;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[GameGlobal] C# create failed for '{className}': {ex.Message}");
                }
            }

            if (instance == null)
            {
                try
                {
                    var session = VirtualEngine.Resonance.ResonanceSession.Current;
                    if (session.TryFindScriptForClass(className, out var rlPath, out _) &&
                        session.IsRlClassOfKind(className, "GameGlobal"))
                    {
                        instance = new RlGameGlobal(rlPath, className);
                        global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[GameGlobal] Using RL GameGlobal '{className}' ({System.IO.Path.GetFileName(rlPath)})");
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[GameGlobal] RL resolve failed for '{className}': {ex.Message}");
                }
            }

            if (instance == null)
            {
                Console.WriteLine($"[GameGlobal] Could not resolve GameGlobal type '{className}'.");
                return null;
            }

            try
            {
                Current = instance;
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[GameGlobal] Starting '{className}'");
                instance.OnStart();
                return instance;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GameGlobal] OnStart failed for '{className}': {ex.Message}");
                Current = null;
                return null;
            }
        }

        /// <summary>Notify the live global that a new scene finished loading (does not recreate).</summary>
        public static void NotifySceneLoaded(GameGraph? graph)
        {
            if (Current == null)
                return;
            try
            {
                Current.OnSceneLoaded(graph);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GameGlobal] OnSceneLoaded failed: {ex.Message}");
            }
        }

        /// <summary>Tick the live global while playing.</summary>
        public static void Tick(float deltaSeconds)
        {
            if (Current == null)
                return;
            try
            {
                Current.OnUpdate(deltaSeconds);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GameGlobal] OnUpdate failed: {ex.Message}");
            }
        }

        /// <summary>Stop and clear the session instance.</summary>
        public static void Stop()
        {
            var instance = Current;
            Current = null;
            if (instance == null)
                return;

            try
            {
                instance.OnStop();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GameGlobal] OnStop failed: {ex.Message}");
            }
        }

        /// <summary>Typed accessor for the active global (null if missing or wrong type).</summary>
        public static T? Get<T>() where T : GameGlobal => Current as T;
    }
}

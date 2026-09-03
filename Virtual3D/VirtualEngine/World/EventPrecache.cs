using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Virtual3D.Audio;
using Virtual3D.Core;

namespace Virtual3D.World
{
    /// <summary>
    /// Precaches event graphs and their referenced resources (music, nested events, cinematics)
    /// so play-mode startup and action execution do not hitch on disk/decode.
    /// </summary>
    public static class EventPrecache
    {
        private static readonly ConcurrentDictionary<string, GameEvent> _events =
            new ConcurrentDictionary<string, GameEvent>(StringComparer.OrdinalIgnoreCase);

        private static readonly ConcurrentDictionary<string, string> _cineJson =
            new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private static readonly ConcurrentDictionary<string, Conversation> _conversations =
            new ConcurrentDictionary<string, Conversation>(StringComparer.OrdinalIgnoreCase);

        public static GameEvent? GetOrLoadEvent(string eventPath)
        {
            if (string.IsNullOrEmpty(eventPath))
                return null;

            string key = ResourceManager.NormalizePath(eventPath);

            // Always reload from disk so Event Editor saves are picked up on the next Play.
            // (Stale in-memory events previously dropped newly added actions like StartConversation.)
            try
            {
                string? json = ResourceManager.LoadVFileText(key);
                if (string.IsNullOrEmpty(json))
                    return null;

                var ev = GameEvent.Load(json);
                if (ev != null)
                    _events[key] = ev;
                return ev;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[EventPrecache] Failed to load event {key}: {ex.Message}");
                return _events.TryGetValue(key, out var fallback) ? fallback : null;
            }
        }

        public static Conversation? GetOrLoadConversation(string conversationPath)
        {
            if (string.IsNullOrEmpty(conversationPath))
                return null;

            string key = ResourceManager.NormalizePath(conversationPath);

            // Always reload from disk so Conversation Editor saves apply on the next Play.
            try
            {
                var conv = ResourceManager.LoadConversation(key);
                if (conv != null)
                    _conversations[key] = conv;
                return conv;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[EventPrecache] Failed to load conversation {key}: {ex.Message}");
                return _conversations.TryGetValue(key, out var fallback) ? fallback : null;
            }
        }

        public static GameCine? GetOrLoadCinematic(string cinematicPath)
        {
            if (string.IsNullOrEmpty(cinematicPath))
                return null;

            string key = ResourceManager.NormalizePath(cinematicPath);
            try
            {
                // Always reload from disk so Cinematic Editor saves apply on the next Play
                // (previously cached JSON forever, so scrub-in-editor worked on memory while
                // Start Event kept playing an old identical-keyframe snapshot).
                string? json = ResourceManager.LoadVFileText(key);
                if (string.IsNullOrEmpty(json))
                    return null;

                _cineJson[key] = json;
                return GameCine.Load(json);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[EventPrecache] Failed to load cinematic {key}: {ex.Message}");
                if (_cineJson.TryGetValue(key, out var fallbackJson))
                    return GameCine.Load(fallbackJson);
                return null;
            }
        }

        /// <summary>Drop cached cinematic JSON so the next load hits disk.</summary>
        public static void InvalidateCinematic(string? cinematicPath)
        {
            if (string.IsNullOrEmpty(cinematicPath))
                return;
            _cineJson.TryRemove(ResourceManager.NormalizePath(cinematicPath), out _);
        }

        public static void ClearCinematicCache() => _cineJson.Clear();

        /// <summary>
        /// Walk an event (and nested StartEvent / cinematic references) and cache music PCM.
        /// </summary>
        public static void Precache(string? eventPath)
        {
            if (string.IsNullOrEmpty(eventPath))
                return;

            PrecacheEventRecursive(eventPath, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        }

        public static void PrecacheMany(IEnumerable<string>? eventPaths)
        {
            if (eventPaths == null)
                return;

            foreach (var path in eventPaths)
                Precache(path);
        }

        private static void PrecacheEventRecursive(string eventPath, HashSet<string> visitedEvents)
        {
            string key = ResourceManager.NormalizePath(eventPath);
            if (!visitedEvents.Add(key))
                return;

            var ev = GetOrLoadEvent(key);
            if (ev == null)
                return;

            PrecacheActions(ev.Actions, visitedEvents);
        }

        private static void PrecacheActions(IEnumerable<GameAction> actions, HashSet<string> visitedEvents)
        {
            foreach (var action in actions)
            {
                if (!action.Enabled)
                    continue;

                switch (action.Type)
                {
                    case GameActionType.PlayMusic:
                        if (!string.IsNullOrEmpty(action.MusicPath))
                            GameMusic.Precache(action.MusicPath);
                        break;

                    case GameActionType.OpenScene:
                        break;

                    case GameActionType.StartEvent:
                        if (!string.IsNullOrEmpty(action.EventPath))
                            PrecacheEventRecursive(action.EventPath, visitedEvents);
                        break;

                    case GameActionType.PlayCinematic:
                        if (!string.IsNullOrEmpty(action.CinematicPath))
                            PrecacheCinematicRecursive(action.CinematicPath, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                        break;

                    case GameActionType.StartConversation:
                        if (!string.IsNullOrEmpty(action.ConversationPath))
                            PrecacheConversation(action.ConversationPath);
                        break;
                }

                if (action.Children != null && action.Children.Count > 0)
                    PrecacheActions(action.Children, visitedEvents);
            }
        }

        private static void PrecacheCinematicRecursive(string cinematicPath, HashSet<string> visitedCines)
        {
            string key = ResourceManager.NormalizePath(cinematicPath);
            if (string.IsNullOrEmpty(key) || !visitedCines.Add(key))
                return;

            var cine = GetOrLoadCinematic(key);
            if (cine == null)
                return;

            foreach (var track in cine.Tracks)
            {
                if (track is not CineCinematicTrack cinematicTrack)
                    continue;
                foreach (var kf in cinematicTrack.Keyframes)
                {
                    if (kf == null || string.IsNullOrWhiteSpace(kf.CinematicPath))
                        continue;
                    PrecacheCinematicRecursive(kf.CinematicPath, visitedCines);
                }
            }
        }

        private static void PrecacheConversation(string conversationPath)
        {
            var conv = GetOrLoadConversation(conversationPath);
            if (conv?.RootNode == null)
                return;

            PrecacheConversationNode(conv.RootNode, new HashSet<ConversationNode>());
        }

        /// <summary>
        /// Decode conversation voice clips (and speaker images / nested events) into the PCM cache.
        /// </summary>
        public static void PrecacheConversationAssets(string conversationPath)
        {
            if (string.IsNullOrEmpty(conversationPath))
                return;
            PrecacheConversation(conversationPath);
        }

        private static void PrecacheConversationNode(ConversationNode node, HashSet<ConversationNode> visited)
        {
            if (!visited.Add(node))
                return;

            if (!string.IsNullOrWhiteSpace(node.SpeakerImagePath))
            {
                try { ResourceManager.LoadTexture(node.SpeakerImagePath, forGuiPreview: true); }
                catch (Exception ex) { Console.WriteLine($"[EventPrecache] Speaker image failed: {ex.Message}"); }
            }

            if (!string.IsNullOrWhiteSpace(node.AudioPath))
                GameMusic.Precache(node.AudioPath);

            if (!string.IsNullOrWhiteSpace(node.PreEvent))
                Precache(node.PreEvent);
            if (!string.IsNullOrWhiteSpace(node.PostEvent))
                Precache(node.PostEvent);

            if (node.Choices == null)
                return;

            foreach (var choice in node.Choices)
                PrecacheConversationNode(choice, visited);
        }
    }
}

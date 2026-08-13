using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Virtual3D.World;
using System.Linq;

namespace Virtual3D.Core
{
    public static class PrefabManager
    {
        private static Dictionary<string, List<GameMap.ObjectData>> _prefabCache = new Dictionary<string, List<GameMap.ObjectData>>();

        public static void ClearCache()
        {
            _prefabCache.Clear();
        }

        public static List<GameMap.ObjectData>? LoadPrefabData(string path)
        {
            if (_prefabCache.TryGetValue(path, out var cached)) return cached;

            try
            {
                string? json = ResourceManager.LoadVFileText(path);
                if (string.IsNullOrEmpty(json)) return null;

                // We support both a single ObjectData or a List<ObjectData> for flexibility
                List<GameMap.ObjectData>? data = null;
                
                if (json.TrimStart().StartsWith("["))
                {
                    data = JsonSerializer.Deserialize<List<GameMap.ObjectData>>(json);
                }
                else
                {
                    var single = JsonSerializer.Deserialize<GameMap.ObjectData>(json);
                    if (single != null) data = new List<GameMap.ObjectData> { single };
                }

                if (data != null)
                {
                    _prefabCache[path] = data;
                }
                return data;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[PrefabManager] Error loading prefab '{path}': {ex.Message}");
                return null;
            }
        }

        public static GameObject? InstantiatePrefab(string path)
        {
            var dataList = LoadPrefabData(path);
            if (dataList == null || dataList.Count == 0) return null;

            var targetList = new List<GameObject>();
            GameMap.DeserializeObjectsRecursive(dataList, targetList);
            return targetList.FirstOrDefault();
        }

        public static void SavePrefab(GameObject obj, string path)
        {
            var dataList = GameMap.SerializeObjectsRecursive(new List<GameObject> { obj });
            if (dataList.Count == 0) return;

            var options = new JsonSerializerOptions { WriteIndented = true };
            string json = JsonSerializer.Serialize(dataList[0], options);
            File.WriteAllText(path, json);
            
            // Invalidate cache if we overwrite
            _prefabCache[path] = dataList;
        }
    }
}

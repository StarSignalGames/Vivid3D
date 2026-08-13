using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using OpenTK.Mathematics;
using Virtual3D.Core;

namespace Virtual3D.World
{
    public static class NavigationSerializer
    {
        public const int CurrentVersion = 1;

        public class NavigationData
        {
            public int Version { get; set; } = CurrentVersion;
            public NavMeshSettingsData BakeSettings { get; set; } = new();
            public List<Vector3Data> Vertices { get; set; } = new();
            public List<uint> Indices { get; set; } = new();
            public List<InfluenceData> Influences { get; set; } = new();
        }

        public class NavMeshSettingsData
        {
            public float CellSize { get; set; } = 0.5f;
            public float AgentHeight { get; set; } = 2.0f;
            public float AgentRadius { get; set; } = 0.5f;
            public float MaxSlope { get; set; } = 45.0f;
            public bool UseGPU { get; set; } = true;
            public float OffsetY { get; set; } = 0.05f;

            public static NavMeshSettingsData FromSettings(NavMeshSettings settings) => new()
            {
                CellSize = settings.CellSize,
                AgentHeight = settings.AgentHeight,
                AgentRadius = settings.AgentRadius,
                MaxSlope = settings.MaxSlope,
                UseGPU = settings.UseGPU,
                OffsetY = settings.OffsetY
            };

            public void ApplyTo(NavMeshSettings settings)
            {
                settings.CellSize = CellSize;
                settings.AgentHeight = AgentHeight;
                settings.AgentRadius = AgentRadius;
                settings.MaxSlope = MaxSlope;
                settings.UseGPU = UseGPU;
                settings.OffsetY = OffsetY;
            }
        }

        public class Vector3Data
        {
            public float X { get; set; }
            public float Y { get; set; }
            public float Z { get; set; }

            public Vector3Data() { }

            public Vector3Data(Vector3 v)
            {
                X = v.X;
                Y = v.Y;
                Z = v.Z;
            }

            public Vector3 ToVector3() => new(X, Y, Z);
        }

        public class InfluenceData
        {
            public Vector3Data Position { get; set; } = new();
            public float Radius { get; set; } = 5.0f;
            public float Strength { get; set; } = 1.0f;
        }

        public static NavigationData FromGraph(GameGraph graph, NavMeshSettings? settings = null)
        {
            var data = new NavigationData();
            if (settings != null)
                data.BakeSettings = NavMeshSettingsData.FromSettings(settings);

            if (graph.NavMesh == null)
                return data;

            foreach (var vertex in graph.NavMesh.Vertices)
                data.Vertices.Add(new Vector3Data(vertex));

            data.Indices.AddRange(graph.NavMesh.Indices);

            foreach (var influence in graph.Influences)
            {
                data.Influences.Add(new InfluenceData
                {
                    Position = new Vector3Data(influence.Position),
                    Radius = influence.Radius,
                    Strength = influence.Strength
                });
            }

            return data;
        }

        public static bool ApplyToGraph(GameGraph graph, NavigationData data)
        {
            if (data.Vertices.Count == 0 || data.Indices.Count == 0)
            {
                graph.NavMesh = null;
                graph.Influences.Clear();
                return false;
            }

            var navMesh = new NavMesh();
            foreach (var vertex in data.Vertices)
                navMesh.Vertices.Add(vertex.ToVector3());

            navMesh.Indices.AddRange(data.Indices);
            navMesh.BuildAdjacency();

            graph.NavMesh = navMesh;
            graph.Influences.Clear();
            foreach (var influence in data.Influences)
            {
                graph.Influences.Add(new NavInfluence(
                    influence.Position.ToVector3(),
                    influence.Radius,
                    influence.Strength));
            }

            return true;
        }

        public static string Serialize(NavigationData data)
        {
            var options = new JsonSerializerOptions
            {
                WriteIndented = true,
                PropertyNameCaseInsensitive = true
            };
            return JsonSerializer.Serialize(data, options);
        }

        public static NavigationData? Deserialize(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return null;

            try
            {
                var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                var data = JsonSerializer.Deserialize<NavigationData>(json, options);
                if (data == null)
                    return null;

                data.BakeSettings ??= new NavMeshSettingsData();
                data.Vertices ??= new List<Vector3Data>();
                data.Indices ??= new List<uint>();
                data.Influences ??= new List<InfluenceData>();
                return data;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[NavigationSerializer] Deserialize error: {ex.Message}");
                return null;
            }
        }

        public static void SaveToFile(string path, GameGraph graph, NavMeshSettings? settings = null)
        {
            var data = FromGraph(graph, settings);
            string json = Serialize(data);
            string dir = Path.GetDirectoryName(path) ?? "";
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllText(path, json);
        }

        public static NavigationData? LoadFromPath(string path)
        {
            string? json = ResourceManager.LoadNavigationJson(path);
            return json != null ? Deserialize(json) : null;
        }
    }
}

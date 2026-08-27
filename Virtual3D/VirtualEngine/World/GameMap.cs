using Virtual3D.Draw;
using Virtual3D.Core;
using OpenTK.Mathematics;
using OpenTK.Graphics.OpenGL4;
using Virtual3D.UI;
using System.Collections.Generic;
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Reflection;
using System.ComponentModel;
using nkast.Aether.Physics2D.Dynamics;
using nkast.Aether.Physics2D.Common;
using nkast.Aether.Physics2D.Common.Decomposition;

namespace Virtual3D.World
{
    public enum RaycastMode
    {
        Cpu,
        Gpu
    }

    public class GameMap : GameObject, IDisposable
    {
        [Browsable(false)]
        public nkast.Aether.Physics2D.Dynamics.World? PhysicsWorld { get; private set; }
        
        private float[,] _distanceField;

        public bool DebugPhysics { get; set; }
        public int DebugExportMode { get; set; } = 0; // 0=None, 1=Color, 2=Normal, 3=Depth, 4=ShadowMap

        public void RenderPhysics(Draw2D renderer, GameCamera camera, OpenTK.Mathematics.Vector2 viewportSize)
        {
            if (PhysicsWorld == null) return;

            float centerX = viewportSize.X * 0.5f;
            float centerY = viewportSize.Y * 0.5f;
            OpenTK.Mathematics.Vector2 viewCenter = new OpenTK.Mathematics.Vector2(centerX, centerY);
            Vector4 green = new Vector4(0, 1, 0, 1);

            foreach (var body in PhysicsWorld.BodyList)
            {
                var bodyPos = body.Position.ToOpenTK();
                float bodyRot = body.Rotation;

                foreach (var fixture in body.FixtureList)
                {
                    if (fixture.Shape is nkast.Aether.Physics2D.Collision.Shapes.PolygonShape poly)
                    {
                        for (int i = 0; i < poly.Vertices.Count; i++)
                        {
                            var w1 = body.GetWorldPoint(poly.Vertices[i]).ToOpenTK();
                            var w2 = body.GetWorldPoint(poly.Vertices[(i + 1) % poly.Vertices.Count]).ToOpenTK();

                            // Project to screen
                            var s1 = viewCenter + GameMaths.RotateVec2((w1 - camera.Position) * camera.Scale, camera.Rotation);
                            var s2 = viewCenter + GameMaths.RotateVec2((w2 - camera.Position) * camera.Scale, camera.Rotation);

                            renderer.DrawLine(s1, s2, green, 2.0f);
                        }
                    }
                    else if (fixture.Shape is nkast.Aether.Physics2D.Collision.Shapes.CircleShape circle)
                    {
                        var wPos = body.GetWorldPoint(circle.Position).ToOpenTK();
                        var sPos = viewCenter + GameMaths.RotateVec2((wPos - camera.Position) * camera.Scale, camera.Rotation);
                        float sRadius = circle.Radius * camera.Scale;

                        renderer.DrawCircleOutline(sPos, sRadius, green, 2.0f);
                    }
                }
            }
        }

        public OpenTK.Mathematics.Vector2 MouseToWorld(GameCamera camera, OpenTK.Mathematics.Vector2 viewportSize)
        {
            OpenTK.Mathematics.Vector2 viewCenter = new OpenTK.Mathematics.Vector2(viewportSize.X * 0.5f, viewportSize.Y * 0.5f);
            OpenTK.Mathematics.Vector2 p_rel = GameMaths.RotateVec2(Virtual3D.Input.GameInput.MousePosition - viewCenter, -camera.Rotation);
            return (p_rel / camera.Scale) + camera.Position;
        }

        public OpenTK.Mathematics.Vector2 MouseToWorld()
        {
            return MouseToWorld(GameManager.Camera, GameManager.ScreenSize);
        }

        public void InitPhysics()
        {
            // Reset existing physics
            if (PhysicsWorld != null)
            {
                foreach (var obj in Objects)
                {
                    ClearPhysicsRecursive(obj);
                }
                PhysicsWorld = null;
            }

            PhysicsWorld = new nkast.Aether.Physics2D.Dynamics.World(nkast.Aether.Physics2D.Common.Vector2.Zero);

            // 1. Create Tile Colliders
            for (int z = 0; z < Depth; z++)
            {
                for (int y = 0; y < Height; y++)
                {
                    for (int x = 0; x < Width; x++)
                    {
                        var tile = _tiles[x, y, z];
                        if (tile != null && tile.HasCollider)
                        {
                            var pos = new OpenTK.Mathematics.Vector2(x * TileWidth + TileWidth * 0.5f, y * TileHeight + TileHeight * 0.5f);
                            var body = PhysicsWorld.CreateBody(pos.ToAether(), 0, BodyType.Static);
                            
                            List<OpenTK.Mathematics.Vector2>? verticesToTriangulate = tile.CollisionVertices;

                            if (verticesToTriangulate != null && verticesToTriangulate.Count >= 3)
                            {
                                // Center vertices on tile (assuming vertices are in 0..TileWidth, 0..TileHeight space)
                                var centered = verticesToTriangulate.Select(v => v - new OpenTK.Mathematics.Vector2(TileWidth * 0.5f, TileHeight * 0.5f));
                                var fixture = body.CreateFixture(new nkast.Aether.Physics2D.Collision.Shapes.PolygonShape(centered.ToAetherVertices(), 1.0f));
                                fixture.Friction = 0.0f;
                            }
                            else
                            {
                                var fixture = body.CreateFixture(new nkast.Aether.Physics2D.Collision.Shapes.PolygonShape(nkast.Aether.Physics2D.Common.PolygonTools.CreateRectangle(TileWidth * 0.5f, TileHeight * 0.5f), 1.0f));
                                fixture.Friction = 0.0f;
                            }
                            tile.PhysicsBody = body;
                        }
                    }
                }
            }

            // 2. Create Object Colliders
            foreach (var obj in Objects)
            {
                InitObjectPhysicsRecursive(obj);
            }

            UpdateDistanceField();
        }

        private void UpdateDistanceField()
        {
            _distanceField = new float[Width, Height];
            var queue = new Queue<Vector2i>();
            
            // Initialize
            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    if (IsBlocked(x, y))
                    {
                        _distanceField[x, y] = 0;
                        queue.Enqueue(new Vector2i(x, y));
                    }
                    else
                    {
                        _distanceField[x, y] = float.MaxValue;
                    }
                }
            }

            // Brushfire BFS
            int[] dx = { 0, 0, 1, -1, 1, 1, -1, -1 };
            int[] dy = { 1, -1, 0, 0, 1, -1, 1, -1 };

            while (queue.Count > 0)
            {
                var curr = queue.Dequeue();
                float currDist = _distanceField[curr.X, curr.Y];

                for (int i = 0; i < 8; i++)
                {
                    int nx = curr.X + dx[i];
                    int ny = curr.Y + dy[i];

                    if (nx >= 0 && nx < Width && ny >= 0 && ny < Height)
                    {
                        float step = (i < 4) ? 1.0f : 1.414f;
                        if (_distanceField[nx, ny] > currDist + step)
                        {
                            _distanceField[nx, ny] = currDist + step;
                            queue.Enqueue(new Vector2i(nx, ny));
                        }
                    }
                }
            }
        }

        private void ClearPhysicsRecursive(GameObject obj)
        {
            if (obj.PhysicsBody != null)
            {
                PhysicsWorld?.Remove(obj.PhysicsBody);
                obj.PhysicsBody = null;
            }
            foreach (var child in obj.Children) ClearPhysicsRecursive(child);
        }

        private void InitObjectPhysicsRecursive(GameObject obj)
        {
            if (obj is GameSprite sprite)
            {
                var body = PhysicsWorld!.CreateBody(sprite.WorldPosition.ToAether(), MathHelper.DegreesToRadians(sprite.WorldRotation), sprite.BodyType);
                body.Tag = sprite;
                body.LinearDamping = sprite.LinearDamping;
                body.AngularDamping = sprite.AngularDamping;

                switch (sprite.PhysicsMode)
                {
                    case PhysicsKind.Rect:
                        {
                            float pw = (sprite.UseCustomPhysicsSize ? (sprite.CustomPhysicsWidth ?? sprite.RenderWidth) : sprite.RenderWidth) * sprite.WorldScale;
                            float ph = (sprite.UseCustomPhysicsSize ? (sprite.CustomPhysicsHeight ?? sprite.RenderHeight) : sprite.RenderHeight) * sprite.WorldScale;
                            var fixture = body.CreateRectangle(pw, ph, 1.0f, nkast.Aether.Physics2D.Common.Vector2.Zero);
                             fixture.Friction = sprite.Friction;
                             fixture.Restitution = sprite.Restitution;
                             fixture.IsSensor = sprite.IsSensor;
                        }
                        break;
                    case PhysicsKind.Sphere:
                        {
                            float pr = (sprite.UseCustomPhysicsSize ? Math.Max(sprite.CustomPhysicsWidth ?? sprite.RenderWidth, sprite.CustomPhysicsHeight ?? sprite.RenderHeight) : Math.Max(sprite.RenderWidth, sprite.RenderHeight)) * 0.5f * sprite.WorldScale;
                            var fixture = body.CreateCircle(pr, 1.0f);
                             fixture.Friction = sprite.Friction;
                             fixture.Restitution = sprite.Restitution;
                             fixture.IsSensor = sprite.IsSensor;
                        }
                        break;
                    case PhysicsKind.Triangulated:
                        {
                            float pw = (sprite.UseCustomPhysicsSize ? (sprite.CustomPhysicsWidth ?? sprite.RenderWidth) : sprite.RenderWidth) * sprite.WorldScale;
                            float ph = (sprite.UseCustomPhysicsSize ? (sprite.CustomPhysicsHeight ?? sprite.RenderHeight) : sprite.RenderHeight) * sprite.WorldScale;
                            var fixture = body.CreateRectangle(pw, ph, 1.0f, nkast.Aether.Physics2D.Common.Vector2.Zero);
                             fixture.Friction = sprite.Friction;
                             fixture.Restitution = sprite.Restitution;
                             fixture.IsSensor = sprite.IsSensor;
                        }
                        break;
                }
                sprite.PhysicsBody = body;
            }

            foreach (var child in obj.Children) InitObjectPhysicsRecursive(child);
        }
        public class MapData
        {
            public int Width { get; set; }
            public int Height { get; set; }
            public int Depth { get; set; }
            public int TileWidth { get; set; }
            public int TileHeight { get; set; }
            public int[] Grid { get; set; }
            public float[] CameraPos { get; set; }
            public float CameraRot { get; set; }
            public float CameraScale { get; set; }
            public List<ObjectData> Objects { get; set; }
            public List<ObjectData> ParticleEmitters { get; set; }
            public List<PostProcessData> PostProcesses { get; set; }
            public List<string> StartEvents { get; set; } = new List<string>();
        }

        public class PostProcessData
        {
            public string Name { get; set; }
            public bool Enabled { get; set; }
            public Dictionary<string, object> Settings { get; set; }
        }

        public class ObjectData
        {
            public string Type { get; set; }
            public string Name { get; set; }
            public Dictionary<string, object> Properties { get; set; }
            public List<ObjectData> Children { get; set; }
        }
        public int Width { get; private set; }
        public int Height { get; private set; }
        public int Depth { get; private set; }
        public float TileWidth { get; private set; } = 64.0f;
        public float TileHeight { get; private set; } = 64.0f;

        [Category("Raycasting")]
        [Description("The acceleration mode for raycasting (CPU Multi-threaded or GPU OpenCL).")]
        public RaycastMode RaycastMode { get; set; } = RaycastMode.Cpu;

        [Category("Lighting")]
        [Description("The base ambient color for the map when no lights are present.")]
        public OpenTK.Mathematics.Vector3 AmbientColor { get; set; } = new OpenTK.Mathematics.Vector3(0.05f, 0.05f, 0.1f); // Dark blue night default

        [Category("Events")]
        [Description("List of event files that fire when the map starts.")]
        public List<string> StartEvents { get; set; } = new List<string>();

        public PostProcessManager PostProcesses { get; } = new PostProcessManager();
 
        private MapAccelerator? _accelerator;
        public int Revision { get; private set; } = 0;
        public event Action<int, int, int, GameTile?, GameTile?>? OnTileChanged;

        private static Shader? _shadowDepthShader;


        public void BatchRaycast(OpenTK.Mathematics.Vector2[] starts, OpenTK.Mathematics.Vector2[] ends, GameMap.RayCastResult?[] results)
        {
            if (_accelerator == null) _accelerator = new MapAccelerator(this);
            _accelerator.BatchRaycast(starts, ends, results);
        }
        public class PathNode
        {
            public int X { get; set; }
            public int Y { get; set; }

            public PathNode(int x, int y)
            {
                X = x;
                Y = y;
            }
        }

        private class AStarNode
        {
            public int X;
            public int Y;
            public float G; // Cost from start
            public float H; // Heuristic to end
            public float F => G + H;
            public AStarNode? Parent;

            public AStarNode(int x, int y)
            {
                X = x;
                Y = y;
            }
        }

        public List<PathNode> FindPath(OpenTK.Mathematics.Vector2 startWorld, OpenTK.Mathematics.Vector2 endWorld)
        {
            int startX = (int)(startWorld.X / TileWidth);
            int startY = (int)(startWorld.Y / TileHeight);
            int endX = (int)(endWorld.X / TileWidth);
            int endY = (int)(endWorld.Y / TileHeight);

            // Clamp and validate
            startX = Math.Max(0, Math.Min(startX, Width - 1));
            startY = Math.Max(0, Math.Min(startY, Height - 1));
            endX = Math.Max(0, Math.Min(endX, Width - 1));
            endY = Math.Max(0, Math.Min(endY, Height - 1));

            if (IsBlocked(startX, startY) || IsBlocked(endX, endY))
            {
                // If start/end is blocked, we can't find a path or we should find the closest free?
                // Returning empty for now.
                return new List<PathNode>();
            }

            var openList = new List<AStarNode>();
            var closedSet = new HashSet<Vector2i>();
            
            var startNode = new AStarNode(startX, startY)
            {
                G = 0,
                H = CalculateHeuristic(startX, startY, endX, endY)
            };
            openList.Add(startNode);

            while (openList.Count > 0)
            {
                // Get node with lowest F cost
                var current = openList[0];
                for (int i = 1; i < openList.Count; i++)
                {
                    if (openList[i].F < current.F) current = openList[i];
                }

                if (current.X == endX && current.Y == endY)
                {
                    return RetracePath(current);
                }

                openList.Remove(current);
                closedSet.Add(new Vector2i(current.X, current.Y));

                // Neighbors: 8-way movement
                int[] dx = { 0, 0, 1, -1, 1, 1, -1, -1 };
                int[] dy = { 1, -1, 0, 0, 1, -1, 1, -1 };

                for (int i = 0; i < 8; i++)
                {
                    int nx = current.X + dx[i];
                    int ny = current.Y + dy[i];

                    if (nx < 0 || nx >= Width || ny < 0 || ny >= Height) continue;
                    if (IsBlocked(nx, ny) || closedSet.Contains(new Vector2i(nx, ny))) continue;

                    // Diagonal safety: don't cut corners
                    if (i >= 4)
                    {
                        if (IsBlocked(current.X + dx[i], current.Y) || IsBlocked(current.X, current.Y + dy[i])) continue;
                    }

                    float stepDist = (i < 4) ? 1.0f : 1.414f;
                    float newG = current.G + stepDist;
                    
                    // Add penalty from distance field to stay in the middle of corridors
                    if (_distanceField != null)
                    {
                        float dist = _distanceField[nx, ny];
                        if (dist < 4.0f) // Apply penalty within 4 tiles of any wall
                        {
                            newG += (4.0f - dist) * 2.0f;
                        }
                    }

                    var neighbor = openList.FirstOrDefault(n => n.X == nx && n.Y == ny);
                    if (neighbor == null)
                    {
                        neighbor = new AStarNode(nx, ny)
                        {
                            G = newG,
                            H = CalculateHeuristic(nx, ny, endX, endY),
                            Parent = current
                        };
                        openList.Add(neighbor);
                    }
                    else if (newG < neighbor.G)
                    {
                        neighbor.G = newG;
                        neighbor.Parent = current;
                    }
                }
            }

            return new List<PathNode>(); // No path found
        }

        private float CalculateHeuristic(int x1, int y1, int x2, int y2)
        {
            // Manhattan distance for 4-way movement
            return Math.Abs(x1 - x2) + Math.Abs(y1 - y2);
        }

        private List<PathNode> RetracePath(AStarNode endNode)
        {
            var path = new List<PathNode>();
            var current = endNode;
            while (current != null)
            {
                path.Add(new PathNode(current.X, current.Y));
                current = current.Parent;
            }
            path.Reverse();
            return path;
        }

        public bool IsBlocked(int x, int y)
        {
            if (x < 0 || x >= Width || y < 0 || y >= Height) return true;
            for (int z = 0; z < Depth; z++)
            {
                var tile = _tiles[x, y, z];
                if (tile != null && tile.HasCollider) return true;
            }
            return false;
        }

        public bool IsNearWall(int x, int y)
        {
            for (int dy = -1; dy <= 1; dy++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dy == 0) continue;
                    if (IsBlocked(x + dx, y + dy)) return true;
                }
            }
            return false;
        }

        public bool IsPathNearWall(OpenTK.Mathematics.Vector2 start, OpenTK.Mathematics.Vector2 end)
        {
            float dist = (end - start).Length;
            int steps = (int)(dist / (TileWidth * 0.25f)) + 1; // Sample every quarter-tile
            
            for (int i = 0; i <= steps; i++)
            {
                var point = start + (end - start) * ((float)i / steps);
                int tx = (int)(point.X / TileWidth);
                int ty = (int)(point.Y / TileHeight);
                if (IsNearWall(tx, ty)) return true;
            }
            return false;
        }

        public class RayCastResult
        {
            public OpenTK.Mathematics.Vector2 HitPoint { get; set; }
            public OpenTK.Mathematics.Vector2 HitNormal { get; set; }
            public Vector2i TileXY { get; set; } = new Vector2i(-1, -1);
            public GameObject? HitObject { get; set; }
            public float Fraction { get; set; }
        }

        public RayCastResult? Raycast(OpenTK.Mathematics.Vector2 start, OpenTK.Mathematics.Vector2 end, List<GameSprite>? ignoreSprites = null)
        {
            if (PhysicsWorld == null) return null;

            RayCastResult? finalResult = null;
            PhysicsWorld.RayCast((fixture, point, normal, fraction) =>
            {
                var body = fixture.Body;
                if (body == null) return 1.0f;
                var tag = body.Tag;

                if (tag is GameSprite sprite)
                {
                    if (ignoreSprites != null && ignoreSprites.Contains(sprite))
                        return -1.0f; // Continue ray

                    finalResult = new RayCastResult
                    {
                        HitPoint = point.ToOpenTK(),
                        HitNormal = normal.ToOpenTK(),
                        HitObject = sprite,
                        Fraction = fraction
                    };
                    return fraction; // Clip ray
                }

                if (tag is GameTile tile)
                {
                    finalResult = new RayCastResult
                    {
                        HitPoint = point.ToOpenTK(),
                        HitNormal = normal.ToOpenTK(),
                        HitObject = tile,
                        Fraction = fraction
                    };
                    return fraction; // Clip ray
                }
                else
                {
                    // Likely a tile
                    finalResult = new RayCastResult
                    {
                        HitPoint = point.ToOpenTK(),
                        HitNormal = normal.ToOpenTK(),
                        Fraction = fraction,
                        TileXY = new Vector2i((int)(point.ToOpenTK().X / TileWidth), (int)(point.ToOpenTK().Y / TileHeight))
                    };
                    return fraction; // Clip ray
                }
            }, start.ToAether(), end.ToAether());

            return finalResult;
        }

        public RayCastResult? RaycastAccelerated(OpenTK.Mathematics.Vector2 start, OpenTK.Mathematics.Vector2 end)
        {
            return _accelerator?.Raycast(start, end);
        }

        public struct SelectedTile
        {
            public int X;
            public int Y;
            public int Z;
            public GameObject? Object;
        }

        public List<SelectedTile> SelectedTiles { get; } = new List<SelectedTile>();
        public List<GameObject> Objects { get; } = new List<GameObject>();
        public List<ParticleEmitter> ParticleEmitters { get; } = new List<ParticleEmitter>();
        public List<GameObject> GameTimeObjects { get; } = new List<GameObject>();

        public List<GameLight> GetLights()
        {
            var lights = new List<GameLight>();
            GetLightsRecursive(Objects, lights);
            return lights;
        }

        private void GetLightsRecursive(IEnumerable<GameObject> objects, List<GameLight> lights)
        {
            foreach (var obj in objects)
            {
                if (obj is GameLight light) lights.Add(light);
                GetLightsRecursive(obj.Children, lights);
            }
        }

        public bool HasAnyLight()
        {
            return HasAnyLightRecursive(Objects);
        }

        private bool HasAnyLightRecursive(IEnumerable<GameObject> objects)
        {
            foreach (var obj in objects)
            {
                if (obj is GameLight) return true;
                if (HasAnyLightRecursive(obj.Children)) return true;
            }
            return false;
        }

        public List<string> GetAllObjectNames()
        {
            var names = new List<string>();
            GetAllObjectNamesRecursive(Objects, names);
            return names;
        }

        private void GetAllObjectNamesRecursive(IEnumerable<GameObject> objects, List<string> names)
        {
            foreach (var obj in objects)
            {
                names.Add(obj.Name);
                GetAllObjectNamesRecursive(obj.Children, names);
            }
        }

        public GameObject? FindObject(string name)
        {
            return FindObjectRecursive(Objects, name);
        }

        public T? FindObject<T>(string name) where T : GameObject
        {
            return FindObjectRecursive(Objects, name) as T;
        }

        private GameObject? FindObjectRecursive(IEnumerable<GameObject> objects, string name)
        {
            foreach (var obj in objects)
            {
                if (obj.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return obj;
                var found = FindObjectRecursive(obj.Children, name);
                if (found != null) return found;
            }
            return null;
        }

        private GameTile?[,,] _tiles;

        public GameMap(int width, int height, int depth, int tileWidth = 64, int tileHeight = 64)
        {
            Width = width;
            Height = height;
            Depth = depth;
            TileWidth = tileWidth;
            TileHeight = tileHeight;
            _tiles = new GameTile?[width, height, depth];

            // Register default post-processing effects
            PostProcesses.Register(new BloomPostProcess());
            PostProcesses.Register(new LensFlarePostProcess());
            PostProcesses.Register(new OutlinePostProcess { Enabled = true });
            PostProcesses.Register(new AtmosphericPostProcess());
            PostProcesses.Register(new ColorGradingPostProcess());
            PostProcesses.Register(new EmissiveBloomPostProcess());  // Dedicated emissive-glow bloom
            PostProcesses.Register(new AcesTonemapPostProcess());    // Hollywood tone mapping (last in chain)
        }

        public void SetTile(int x, int y, int z, GameTile? tile)
        {
            if (IsValidCoordinate(x, y, z))
            {
                var oldTile = _tiles[x, y, z];
                if (oldTile == tile) return;
                
                _tiles[x, y, z] = tile;
                Revision++;
                
                // Update distance field if collision state might have changed
                if ((oldTile?.HasCollider ?? false) || (tile?.HasCollider ?? false))
                {
                    UpdateDistanceField();
                }

                OnTileChanged?.Invoke(x, y, z, oldTile, tile);
            }
        }

        public GameTile? GetTile(int x, int y, int z)
        {
            if (IsValidCoordinate(x, y, z))
            {
                return _tiles[x, y, z];
            }
            return null;
        }

        public bool IsValidCoordinate(int x, int y, int z)
        {
            return x >= 0 && x < Width &&
                   y >= 0 && y < Height &&
                   z >= 0 && z < Depth;
        }

        public void Save(string path, GameCamera camera)
        {
            string mapPath = path.EndsWith(".map") ? path : path + ".map";
            string tilesPath = System.IO.Path.ChangeExtension(mapPath, ".tiles");

            // 1. Collect unique tiles
            var uniqueTiles = new List<GameTile>();
            int[] gridFlattened = new int[Width * Height * Depth];

            for (int z = 0; z < Depth; z++)
            {
                for (int y = 0; y < Height; y++)
                {
                    for (int x = 0; x < Width; x++)
                    {
                        var tile = _tiles[x, y, z];
                        int flatIdx = x + y * Width + z * Width * Height;
                        
                        if (tile == null)
                        {
                            gridFlattened[flatIdx] = -1;
                        }
                        else
                        {
                            int index = uniqueTiles.IndexOf(tile);
                            if (index == -1)
                            {
                                index = uniqueTiles.Count;
                                uniqueTiles.Add(tile);
                            }
                            gridFlattened[flatIdx] = index;
                        }
                    }
                }
            }

            // 2. Save Binary Tiles
            using (var bw = new BinaryWriter(File.Open(tilesPath, FileMode.Create)))
            {
                bw.Write(uniqueTiles.Count);
                foreach (var tile in uniqueTiles)
                {
                    bw.Write(tile.CastsShadows);
                    bw.Write(tile.ReceivesShadows);
                    bw.Write(tile.HasCollider);

                    if (tile.HasCollider && tile.CollisionVertices != null)
                    {
                        bw.Write(tile.CollisionVertices.Count);
                        foreach (var v in tile.CollisionVertices)
                        {
                            bw.Write(v.X);
                            bw.Write(v.Y);
                        }
                    }
                    else if (tile.HasCollider)
                    {
                        bw.Write(0); // No vertices
                    }
                    
                    // Save Paths instead of pixel data
                    bw.Write(ResourceManager.NormalizePath(tile.SourcePath ?? ""));
                    
                    // Normal map is implicitly handled by tile.info or the Norm_ prefix upon reload
                    // but we can save the path if it's custom. For now, let's keep it simple as paths.
                    string normPath = "";
                    if (tile.NormalMap != null && tile.NormalMap != GameManager.BlankNormal)
                    {
                        // Optimization: if it's the standard Norm_ prefix, we don't strictly need to save it, 
                        // but saving it explicitly is safer.
                        // However, Tex2D doesn't store its SourcePath currently? 
                        // Let's check if we can get it. 
                        // For now, we'll assume the Norm_ convention or just save the main path and let Load handle it.
                    }
                }
            }

            // 3. Save JSON Map
            var mapData = new MapData
            {
                Width = Width,
                Height = Height,
                Depth = Depth,
                TileWidth = (int)TileWidth,
                TileHeight = (int)TileHeight,
                Grid = gridFlattened,
                CameraPos = new float[] { camera.Position.X, camera.Position.Y },
                CameraRot = camera.Rotation,
                CameraScale = camera.Scale,
                Objects = SerializeObjectsRecursive(Objects),
                ParticleEmitters = SerializeObjectsRecursive(ParticleEmitters),
                PostProcesses = SerializePostProcesses(),
                StartEvents = new List<string>(StartEvents)
            };

            string json = JsonSerializer.Serialize(mapData, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(mapPath, json);
        }

        private List<PostProcessData> SerializePostProcesses()
        {
            var result = new List<PostProcessData>();
            foreach (var pp in PostProcesses.GetAll())
            {
                var data = new PostProcessData
                {
                    Name = pp.Name,
                    Enabled = pp.Enabled,
                    Settings = new Dictionary<string, object>()
                };

                var props = pp.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance);
                foreach (var prop in props)
                {
                    if (prop.GetCustomAttribute<CategoryAttribute>() != null && prop.CanRead && prop.CanWrite)
                    {
                        var val = prop.GetValue(pp);
                        if (val != null)
                        {
                            if (val is OpenTK.Mathematics.Vector2 v2) data.Settings[prop.Name] = new float[] { v2.X, v2.Y };
                            else if (val is OpenTK.Mathematics.Vector3 v3) data.Settings[prop.Name] = new float[] { v3.X, v3.Y, v3.Z };
                            else if (val is Vector4 v4) data.Settings[prop.Name] = new float[] { v4.X, v4.Y, v4.Z, v4.W };
                            else data.Settings[prop.Name] = val;
                        }
                    }
                }
                result.Add(data);
            }
            return result;
        }

        public static List<ObjectData> SerializeObjectsRecursive(IEnumerable<GameObject> objects)
        {
            var result = new List<ObjectData>();
            foreach (var obj in objects)
            {
                var data = new ObjectData
                {
                    Type = obj.GetType().FullName,
                    Name = obj.Name,
                    Properties = new Dictionary<string, object>(),
                    Children = SerializeObjectsRecursive(obj.Children)
                };

                var props = obj.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
                    .Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0 && p.GetCustomAttribute<BrowsableAttribute>()?.Browsable != false);

                foreach (var prop in props)
                {
                    if (prop.PropertyType == typeof(GameObject) || typeof(IEnumerable<GameObject>).IsAssignableFrom(prop.PropertyType)) continue;
                    if (prop.Name == "Name") continue; // Already handled

                    try
                    {
                        object val = prop.GetValue(obj);
                        // Convert complex types to basic ones for JSON if needed
                        if (val is OpenTK.Mathematics.Vector2 v2) data.Properties[prop.Name] = new float[] { v2.X, v2.Y };
                        else if (val is OpenTK.Mathematics.Vector3 v3) data.Properties[prop.Name] = new float[] { v3.X, v3.Y, v3.Z };
                        else if (val is OpenTK.Mathematics.Vector4 v4) data.Properties[prop.Name] = new float[] { v4.X, v4.Y, v4.Z, v4.W };
                        else data.Properties[prop.Name] = val;
                    }
                    catch { }
                }

                result.Add(data);
            }
            return result;
        }

        public static System.Threading.Tasks.Task<GameMap> BeginLoadAsync(string path, GameCamera camera)
        {
            var map = new GameMap(1, 1, 1);
            return System.Threading.Tasks.Task.Run(() =>
            {
                map.Load(path, camera);
                return map;
            });
        }

        public void Load(string path, GameCamera camera)
        {
            string mapPath = path.EndsWith(".map") ? path : path + ".map";
            string tilesPath = System.IO.Path.ChangeExtension(mapPath, ".tiles");

            // 1. Load Binary Tiles
            byte[]? tilesData = ResourceManager.LoadVFileData(tilesPath);
            if (tilesData == null)
            {
                Console.WriteLine($"[GameMap] Warning: Could not load tiles file: {tilesPath}");
                return;
            }

            var uniqueTiles = new List<GameTile>();
            using (var ms = new MemoryStream(tilesData))
            using (var br = new BinaryReader(ms))
            {
                int count = br.ReadInt32();
                for (int i = 0; i < count; i++)
                {
                    var tile = new GameTile
                    {
                        CastsShadows = br.ReadBoolean(),
                        ReceivesShadows = br.ReadBoolean(),
                        HasCollider = br.ReadBoolean()
                    };

                    if (tile.HasCollider)
                    {
                        int vertCount = br.ReadInt32();
                        if (vertCount > 0)
                        {
                            tile.CollisionVertices = new List<OpenTK.Mathematics.Vector2>();
                            for (int v = 0; v < vertCount; v++)
                            {
                                float vx = br.ReadSingle();
                                float vy = br.ReadSingle();
                                tile.CollisionVertices.Add(new OpenTK.Mathematics.Vector2(vx, vy));
                            }
                        }
                    }

                    // Read the relative path
                    string relPath = br.ReadString();
                    if (!string.IsNullOrEmpty(relPath))
                    {
                        tile.SourcePath = ResourceManager.GetPath(relPath);
                        tile.Texture = ResourceManager.LoadTexture(relPath);
                        
                        // Overwrite settings from .info if they exist (allows global tile updates)
                        tile.LoadConfig();

                        // Resolve Normal and Height Maps if not set by LoadConfig
                        // Resolve Normal and Height Maps if not set by LoadConfig
                        if (tile.NormalMap == null || tile.NormalMap == GameManager.BlankNormal)
                        {
                            string normPath = relPath.Replace("_albedo.png", "_normal.png");
                            if (normPath != relPath && ResourceManager.VFileExists(normPath))
                            {
                                tile.NormalMap = ResourceManager.LoadTexture(normPath);
                            }
                            else
                            {
                                tile.NormalMap = GameManager.BlankNormal;
                            }
                        }

                        if (tile.SpecularMap == null || tile.SpecularMap == GameManager.BlankBlack)
                        {
                            string specPath = relPath.Replace("_albedo.png", "_specular.png");
                            if (specPath != relPath && ResourceManager.VFileExists(specPath))
                            {
                                tile.SpecularMap = ResourceManager.LoadTexture(specPath);
                            }
                            else
                            {
                                tile.SpecularMap = GameManager.BlankBlack;
                            }
                        }

                        // Use uniform flat depth (16/255) for all tiles
                        tile.DepthMap = GameManager.BlankFlatTileDepth;
                    }
                    else
                    {
                        tile.NormalMap = GameManager.BlankNormal;
                        tile.DepthMap = GameManager.BlankDepth;
                    }
                    uniqueTiles.Add(tile);
                }
            }

            // 2. Load JSON Map
            string? json = ResourceManager.LoadVFileText(mapPath);
            if (string.IsNullOrEmpty(json))
            {
                Console.WriteLine($"[GameMap] Warning: Could not load map file: {mapPath}");
                return;
            }

            var mapData = JsonSerializer.Deserialize<MapData>(json);
            if (mapData == null) return;

            Width = mapData.Width;
            Height = mapData.Height;
            Depth = mapData.Depth;
            TileWidth = mapData.TileWidth;
            TileHeight = mapData.TileHeight;
            _tiles = new GameTile?[Width, Height, Depth];

            for (int z = 0; z < Depth; z++)
            {
                for (int y = 0; y < Height; y++)
                {
                    for (int x = 0; x < Width; x++)
                    {
                        int flatIdx = x + y * Width + z * Width * Height;
                        int index = mapData.Grid[flatIdx];
                        if (index != -1 && index < uniqueTiles.Count)
                        {
                            _tiles[x, y, z] = uniqueTiles[index];
                        }
                    }
                }
            }

            if (mapData.CameraPos != null && mapData.CameraPos.Length >= 2)
            {
                camera.Position = new OpenTK.Mathematics.Vector2(mapData.CameraPos[0], mapData.CameraPos[1]);
            }
            camera.Rotation = mapData.CameraRot;
            camera.Scale = mapData.CameraScale;

            Objects.Clear();
            DeserializeObjectsRecursive(mapData.Objects, Objects);

            ParticleEmitters.Clear();
            if (mapData.ParticleEmitters != null)
            {
                var tempEmitters = new List<GameObject>();
                DeserializeObjectsRecursive(mapData.ParticleEmitters, tempEmitters);
                foreach (var obj in tempEmitters)
                {
                    if (obj is ParticleEmitter emitter) ParticleEmitters.Add(emitter);
                }
            }

            if (mapData.PostProcesses != null)
            {
                foreach (var ppData in mapData.PostProcesses)
                {
                    var pp = PostProcesses.Get(ppData.Name);
                    if (pp != null)
                    {
                        pp.Enabled = ppData.Enabled;
                        foreach (var setting in ppData.Settings)
                        {
                            var prop = pp.GetType().GetProperty(setting.Key);
                            if (prop != null && prop.CanWrite)
                            {
                                object? val = setting.Value;
                                if (val is JsonElement je) val = DeserializeJsonValue(je, prop.PropertyType);
                                if (val != null) prop.SetValue(pp, val);
                            }
                        }
                    }
                }
            }

            StartEvents.Clear();
            if (mapData.StartEvents != null)
            {
                StartEvents.AddRange(mapData.StartEvents);
                EventPrecache.PrecacheMany(StartEvents);
            }

            // Re-initialize physics after loading
            InitPhysics();
        }

        public static object? DeserializeJsonValue(JsonElement je, Type targetType)
        {
            bool isNullable = targetType.IsGenericType && targetType.GetGenericTypeDefinition() == typeof(Nullable<>);
            Type innerType = isNullable ? Nullable.GetUnderlyingType(targetType)! : targetType;

            if (innerType == typeof(OpenTK.Mathematics.Vector2))
            {
                var arr = je.EnumerateArray().Select(x => x.GetSingle()).ToArray();
                return new OpenTK.Mathematics.Vector2(arr[0], arr[1]);
            }
            else if (innerType == typeof(OpenTK.Mathematics.Vector3))
            {
                var arr = je.EnumerateArray().Select(x => x.GetSingle()).ToArray();
                return new OpenTK.Mathematics.Vector3(arr[0], arr[1], arr[2]);
            }
            else if (innerType == typeof(Vector4))
            {
                var arr = je.EnumerateArray().Select(x => x.GetSingle()).ToArray();
                return new Vector4(arr[0], arr[1], arr[2], arr[3]);
            }
            else if (je.ValueKind == JsonValueKind.Number)
            {
                if (innerType.IsEnum)
                    return Enum.ToObject(innerType, je.GetInt32());
                else
                    return Convert.ChangeType(je.GetDouble(), innerType);
            }
            else if (je.ValueKind == JsonValueKind.True) return true;
            else if (je.ValueKind == JsonValueKind.False) return false;
            else if (je.ValueKind == JsonValueKind.String)
            {
                var str = je.GetString();
                if (innerType.IsEnum && str != null) return Enum.Parse(innerType, str);
                return str;
            }

            return null;
        }

        public static void DeserializeObjectsRecursive<T>(List<ObjectData> dataList, List<T> targetList) where T : GameObject
        {
            foreach (var data in dataList)
            {
                Type? type = Type.GetType(data.Type);
                if (type == null)
                {
                    // Fallback: search all loaded assemblies
                    foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        type = assembly.GetType(data.Type);
                        if (type != null) break;
                    }
                }

                if (type == null)
                {
                    Console.WriteLine($"[GameMap] Warning: Could not find type '{data.Type}'. Trying simple name fallback...");
                    // Try simple name search (e.g. ActorStryker instead of YProject.ActorStryker)
                    string simpleName = data.Type;
                    if (simpleName.Contains('.')) simpleName = simpleName.Substring(simpleName.LastIndexOf('.') + 1);

                    foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        type = assembly.GetTypes().FirstOrDefault(t => t.Name == simpleName);
                        if (type != null) break;
                    }
                }

                if (type == null)
                {
                    Console.WriteLine($"[GameMap] Error: Type '{data.Type}' not found in any assembly. Skipping object.");
                    continue;
                }

                if (type.IsAbstract)
                {
                    Console.WriteLine($"[GameMap] Error: Cannot instantiate abstract type '{type.FullName}'. Skipping object.");
                    continue;
                }

                T? obj = null;
                try
                {
                   obj = (T?)Activator.CreateInstance(type);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[GameMap] Error creating instance of {type.FullName}: {ex.Message}");
                    continue;
                }

                obj.Name = data.Name;

                // First pass: PFXPath initialization
                if (data.Properties.TryGetValue("PFXPath", out var pfxPathRaw))
                {
                    var pfxProp = type.GetProperty("PFXPath");
                    if (pfxProp != null && pfxProp.CanWrite)
                    {
                        try
                        {
                            object? pfxVal = pfxPathRaw;
                            if (pfxVal is JsonElement je && je.ValueKind == JsonValueKind.String)
                            {
                                pfxVal = je.GetString();
                            }
                            if (pfxVal != null) pfxProp.SetValue(obj, pfxVal);
                        }
                        catch { }
                    }
                }

                // Second pass: all other properties (these will override the PFX defaults!)
                foreach (var kvp in data.Properties)
                {
                    if (kvp.Key == "PFXPath") continue;

                    var prop = type.GetProperty(kvp.Key);
                    if (prop != null && prop.CanWrite)
                    {
                        try
                        {
                            object? val = kvp.Value;
                            if (val is JsonElement je)
                            {
                                val = DeserializeJsonValue(je, prop.PropertyType);
                            }
                            if (val != null) prop.SetValue(obj, val);
                        }
                        catch { }
                    }
                }

                // Special handling for GameSprite animation loading
                if (obj is GameSprite sprite)
                {
                    if (!string.IsNullOrEmpty(sprite.AnimationPath)) sprite.LoadAnimation(sprite.AnimationPath);
                    sprite.LoadAnimations();
                }

                targetList.Add(obj);
                DeserializeObjectsRecursive(data.Children, obj.Children);
                foreach (var child in obj.Children) child.Parent = obj;
            }
        }

        private HashSet<string> _loadedTextures = new HashSet<string>();
        private float _time = 0.0f;

        public virtual void Update(float dt)
        {
            _time += dt;
            
            // Clamp dt to a reasonable maximum (e.g. 0.1s) to prevent simulation spikes
            // that cause "particle trails" or physics glitches during slow frames or after loading.
            //dt = Math.Min(dt, 0.1f);


            if (PhysicsWorld != null && ProjectInfo.CurrentRunMode == RunMode.Playing)
            {
                PhysicsWorld.Step(dt);
                // Sync Physics -> Engine
                SyncPhysicsToTransformsRecursive(Objects);
            }

            for (int i = Objects.Count - 1; i >= 0; i--)
            {
                if (i < Objects.Count && Objects[i].IsActive)
                    Objects[i].Update(dt);
            }

            // Update transient game-time objects (like EventRunners)
            for (int i = GameTimeObjects.Count - 1; i >= 0; i--)
            {
                if (i < GameTimeObjects.Count)
                    GameTimeObjects[i].Update(dt);
            }

            if (ProjectInfo.CurrentRunMode == RunMode.Playing)
                GlobalEventHost.Update(dt);

            for (int i = ParticleEmitters.Count - 1; i >= 0; i--)
            {
                var emitter = ParticleEmitters[i];
                emitter.Update(dt); // Recursive update via ParticleEmitter.Update override
                if (emitter.AutoDestroyWhenFinished && emitter.IsFinished && emitter.Particles.Count == 0)
                {
                    ParticleEmitters.RemoveAt(i);
                }
            }
        }

        private void SyncPhysicsToTransformsRecursive(IEnumerable<GameObject> objects)
        {
            foreach (var obj in objects)
            {
                if (!obj.IsActive) continue;
                if (obj.PhysicsBody != null && obj.PhysicsBody.BodyType != BodyType.Static)
                {
                    obj.WorldPosition = obj.PhysicsBody.Position.ToOpenTK();
                    obj.WorldRotation = MathHelper.RadiansToDegrees(obj.PhysicsBody.Rotation);
                }
                SyncPhysicsToTransformsRecursive(obj.Children);
            }
        }

        public void Play()
        {
            if (ProjectInfo.CurrentRunMode == RunMode.Stopped)
            {
                // Save current state as baseline for restoration later
                foreach (var obj in Objects) obj.SaveState();
                foreach (var obj in ParticleEmitters) obj.SaveState();

                ProjectInfo.CurrentRunMode = RunMode.Playing;

                // Fresh play session â€” no save loaded yet, so gameplay flags start blank.
                Register.Clear();
                GlobalEventHost.Clear();

                FireOnPlayRecursive(Objects);
                FireOnPlayRecursive(ParticleEmitters);

                FireInitRecursive(Objects);
                FireInitRecursive(ParticleEmitters);

                // Start events
                EventPrecache.PrecacheMany(StartEvents);
                foreach (var eventPath in StartEvents)
                {
                    if (string.IsNullOrEmpty(eventPath)) continue;
                    EventRunner.Start(eventPath, map: this);
                }
            }
            else
            {
                ProjectInfo.CurrentRunMode = RunMode.Playing;
            }
        }

        private void FireInitRecursive(IEnumerable<GameObject> objects)
        {
            foreach (var obj in objects)
            {
                if (obj is GameScriptObject scriptObj) scriptObj.OnInit();
                FireInitRecursive(obj.Children);
            }
        }

        public void Pause()
        {
            if (ProjectInfo.CurrentRunMode == RunMode.Playing)
            {
                ProjectInfo.CurrentRunMode = RunMode.Paused;
                FireOnPauseRecursive(Objects);
                FireOnPauseRecursive(ParticleEmitters);
            }
        }

        public void Stop()
        {
            if (ProjectInfo.CurrentRunMode != RunMode.Stopped)
            {
                ProjectInfo.CurrentRunMode = RunMode.Stopped;
                
                // Stop music / cine / conversation audio when exiting play mode
                Virtual3D.Core.GameManager.StateHost?.ThemeMusic.Stop();
                CineAudioTrack.StopAllActive();
                CineVideoTrack.StopAllActive();
                CineTextTrack.StopAllActive();
                Virtual3D.Core.GameManager.ActiveNarrationText = null;
                Virtual3D.Core.GameManager.ActiveNarrationProgress = 0f;
                ConversationRuntime.Stop(invokeFinished: false);

                GlobalEventHost.Clear();

                // Fire stop events first
                FireOnStopRecursive(Objects);
                FireOnStopRecursive(ParticleEmitters);
                FireEmitterStopRecursive(Objects);
                FireEmitterStopRecursive(ParticleEmitters);

                // Notify and remove transient objects spawned during play
                foreach (var obj in GameTimeObjects)
                {
                    obj.OnStop();
                    if (obj is ParticleEmitter emitter) ParticleEmitters.Remove(emitter);
                    else Objects.Remove(obj);
                }
                GameTimeObjects.Clear();

                // Restore non-transient objects back to their original state
                foreach (var obj in Objects) obj.RestoreState();
                foreach (var obj in ParticleEmitters) obj.RestoreState();

                // Re-initialize physics for the restored state
                InitPhysics();
            }
        }

        private void FireEmitterStopRecursive(IEnumerable<GameObject> objects)
        {
            foreach (var obj in objects)
            {
                if (obj is ParticleEmitter emitter) { emitter.IsPlaying = false; emitter.Reset(); }
                FireEmitterStopRecursive(obj.Children);
            }
        }

        private void FireOnPlayRecursive(IEnumerable<GameObject> objects)
        {
            foreach (var obj in objects)
            {
                if (obj is GameScriptObject script) script.OnPlay();
                FireOnPlayRecursive(obj.Children);
            }
        }

        private void FireOnPauseRecursive(IEnumerable<GameObject> objects)
        {
            foreach (var obj in objects)
            {
                if (obj is GameScriptObject script) script.OnPause();
                FireOnPauseRecursive(obj.Children);
            }
        }

        private void FireOnStopRecursive(IEnumerable<GameObject> objects)
        {
            foreach (var obj in objects)
            {
                obj.OnStop();
                FireOnStopRecursive(obj.Children);
            }
        }

        public SelectedTile? GetSelectedTileAt(OpenTK.Mathematics.Vector2 globalMousePos, GameCamera camera, OpenTK.Mathematics.Vector2 viewportPos, OpenTK.Mathematics.Vector2 viewportSize)
        {
            // Convert to local viewport coordinates
            OpenTK.Mathematics.Vector2 localMouse = globalMousePos - viewportPos;
 
            // Screen to World projection
            OpenTK.Mathematics.Vector2 viewCenter = new OpenTK.Mathematics.Vector2(viewportSize.X * 0.5f, viewportSize.Y * 0.5f);
            OpenTK.Mathematics.Vector2 p_rel = GameMaths.RotateVec2(localMouse - viewCenter, -camera.Rotation);
            OpenTK.Mathematics.Vector2 worldPos = (p_rel / camera.Scale) + camera.Position;

            // 1. Check for Objects first (recursive)
            float selectionRadius = 24.0f / camera.Scale;
            
            GameObject? hit = null;

            foreach (var obj in Objects)
            {
                hit = CheckObjectHitRecursive(obj, worldPos, selectionRadius);
                if (hit != null) break;
            }

            if (hit == null)
            {
                foreach (var emitter in ParticleEmitters)
                {
                    hit = CheckObjectHitRecursive(emitter, worldPos, selectionRadius);
                    if (hit != null) break;
                }
            }

            if (hit != null)
            {
                return new SelectedTile { X = -1, Y = -1, Z = -1, Object = hit };
            }

            int tileX = (int)System.Math.Floor(worldPos.X / TileWidth);
            int tileY = (int)System.Math.Floor(worldPos.Y / TileHeight);
            int tileZ = 0;

            if (IsValidCoordinate(tileX, tileY, tileZ))
            {
                return new SelectedTile { X = tileX, Y = tileY, Z = tileZ, Object = null };
            }
            return null;
        }

        private GameObject? CheckObjectHitRecursive(GameObject obj, OpenTK.Mathematics.Vector2 worldPos, float radius)
        {
            // Check children first (top-most in tree usually means "on top" if we had Z-order logic, 
            // but here we just want children to be selectable specifically)
            foreach (var child in obj.Children)
            {
                var hit = CheckObjectHitRecursive(child, worldPos, radius);
                if (hit != null) return hit;
            }
            if (obj is GameSprite sprite)
            {
                var size = new OpenTK.Mathematics.Vector2(sprite.RenderWidth * sprite.WorldScale, sprite.RenderHeight * sprite.WorldScale);
                if (GameMaths.PointInRotatedRect(worldPos, sprite.WorldPosition, size, MathHelper.DegreesToRadians(sprite.WorldRotation)))
                    return obj;
            }

            float dist = OpenTK.Mathematics.Vector2.Distance(worldPos, obj.WorldPosition);
            if (dist < radius) return obj;

            return null;
        }

        public void SelectSingleTile(OpenTK.Mathematics.Vector2 globalMousePos, GameCamera camera, OpenTK.Mathematics.Vector2 viewportPos, OpenTK.Mathematics.Vector2 viewportSize)
        {
            SelectedTiles.Clear();
            SelectedTile? tile = GetSelectedTileAt(globalMousePos, camera, viewportPos, viewportSize);
            if (tile.HasValue)
            {
                SelectedTiles.Add(tile.Value);
            }
        }

        public List<SelectedTile> GetLineList(int x1, int y1, int x2, int y2)
        {
            List<SelectedTile> points = new List<SelectedTile>();
            int dx = Math.Abs(x2 - x1);
            int dy = Math.Abs(y2 - y1);
            int sx = x1 < x2 ? 1 : -1;
            int sy = y1 < y2 ? 1 : -1;
            int err = dx - dy;

            while (true)
            {
                if (IsValidCoordinate(x1, y1, 0))
                {
                    points.Add(new SelectedTile { X = x1, Y = y1, Z = 0 });
                }

                if (x1 == x2 && y1 == y2) break;
                int e2 = 2 * err;
                if (e2 > -dy)
                {
                    err -= dy;
                    x1 += sx;
                }
                if (e2 < dx)
                {
                    err += dx;
                    y1 += sy;
                }
            }
            return points;
        }

        public void ApplyTiles(List<SelectedTile> coords, GameTile? tile)
        {
            foreach (var coord in coords)
            {
                SetTile(coord.X, coord.Y, coord.Z, tile);
            }
        }

        public void SmartFill(int x, int y, int z, GameTile? replacement)
        {
            if (!IsValidCoordinate(x, y, z)) return;

            var targetTile = _tiles[x, y, z];
            Tex2D? targetTex = targetTile?.Texture;
            Tex2D? replacementTex = replacement?.Texture;

            // If target and replacement are the same, nothing to do
            if (targetTex == replacementTex) return;

            Queue<Vector3i> queue = new Queue<Vector3i>();
            queue.Enqueue(new Vector3i(x, y, z));

            HashSet<Vector3i> visited = new HashSet<Vector3i>();

            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                if (visited.Contains(current)) continue;
                visited.Add(current);

                var currentTile = _tiles[current.X, current.Y, current.Z];
                Tex2D? currentTex = currentTile?.Texture;

                if (currentTex == targetTex)
                {
                    SetTile(current.X, current.Y, current.Z, replacement);

                    // Add neighbors
                    int[] dx = { 1, -1, 0, 0 };
                    int[] dy = { 0, 0, 1, -1 };

                    for (int i = 0; i < 4; i++)
                    {
                        int nx = current.X + dx[i];
                        int ny = current.Y + dy[i];

                        if (IsValidCoordinate(nx, ny, current.Z))
                        {
                            queue.Enqueue(new Vector3i(nx, ny, current.Z));
                        }
                    }
                }
            }
        }

        public List<SelectedTile> GetRectList(int x1, int y1, int x2, int y2, bool filled)
        {
            List<SelectedTile> points = new List<SelectedTile>();
            int minX = Math.Min(x1, x2);
            int maxX = Math.Max(x1, x2);
            int minY = Math.Min(y1, y2);
            int maxY = Math.Max(y1, y2);

            for (int y = minY; y <= maxY; y++)
            {
                for (int x = minX; x <= maxX; x++)
                {
                    bool isBorder = x == minX || x == maxX || y == minY || y == maxY;
                    if (filled || isBorder)
                    {
                        if (IsValidCoordinate(x, y, 0))
                            points.Add(new SelectedTile { X = x, Y = y, Z = 0 });
                    }
                }
            }
            return points;
        }

        public List<SelectedTile> GetCircleList(int x1, int y1, int x2, int y2, bool filled)
        {
            List<SelectedTile> points = new List<SelectedTile>();
            int minX = Math.Min(x1, x2);
            int maxX = Math.Max(x1, x2);
            int minY = Math.Min(y1, y2);
            int maxY = Math.Max(y1, y2);

            float radiusX = (maxX - minX) / 2.0f;
            float radiusY = (maxY - minY) / 2.0f;
            float centerX = minX + radiusX;
            float centerY = minY + radiusY;

            if (radiusX <= 0 || radiusY <= 0)
            {
                if (IsValidCoordinate((int)centerX, (int)centerY, 0))
                    points.Add(new SelectedTile { X = (int)centerX, Y = (int)centerY, Z = 0 });
                return points;
            }

            for (int y = minY; y <= maxY; y++)
            {
                for (int x = minX; x <= maxX; x++)
                {
                    float dx = (x - centerX) / radiusX;
                    float dy = (y - centerY) / radiusY;
                    float distSq = dx * dx + dy * dy;

                    if (filled)
                    {
                        if (distSq <= 1.05f) // Slight buffer for rounding
                        {
                            if (IsValidCoordinate(x, y, 0))
                                points.Add(new SelectedTile { X = x, Y = y, Z = 0 });
                        }
                    }
                    else
                    {
                        // Outline
                        if (distSq >= 0.8f && distSq <= 1.2f)
                        {
                            if (IsValidCoordinate(x, y, 0))
                                points.Add(new SelectedTile { X = x, Y = y, Z = 0 });
                        }
                    }
                }
            }
            return points;
        }

        public void Fill(int x, int y, int z, GameTile? replacement)
        {
            // Simple flood fill is currently same as SmartFill logic (standard bucket fill)
            SmartFill(x, y, z, replacement);
        }

        public void RenderNoLighting(Draw2D renderer, GameCamera camera, OpenTK.Mathematics.Vector2 viewportSize)
        {
            float centerX = viewportSize.X * 0.5f;
            float centerY = viewportSize.Y * 0.5f;
            OpenTK.Mathematics.Vector2 viewCenter = new OpenTK.Mathematics.Vector2(centerX, centerY);

            for (int z = 0; z < Depth; z++)
            {
                for (int y = 0; y < Height; y++)
                {
                    for (int x = 0; x < Width; x++)
                    {
                        var tile = _tiles[x, y, z];
                        if (tile == null || tile.Texture == null) continue;

                        float worldX = x * TileWidth;
                        float worldY = y * TileHeight;
                        float relX = (worldX - camera.Position.X) * camera.Scale;
                        float relY = (worldY - camera.Position.Y) * camera.Scale;
                        float sizeX = TileWidth * camera.Scale;
                        float sizeY = TileHeight * camera.Scale;

                        OpenTK.Mathematics.Vector2 p1 = viewCenter + GameMaths.RotateVec2(new OpenTK.Mathematics.Vector2(relX, relY), camera.Rotation);
                        OpenTK.Mathematics.Vector2 p2 = viewCenter + GameMaths.RotateVec2(new OpenTK.Mathematics.Vector2(relX, relY + sizeY), camera.Rotation);
                        OpenTK.Mathematics.Vector2 p3 = viewCenter + GameMaths.RotateVec2(new OpenTK.Mathematics.Vector2(relX + sizeX, relY + sizeY), camera.Rotation);
                        OpenTK.Mathematics.Vector2 p4 = viewCenter + GameMaths.RotateVec2(new OpenTK.Mathematics.Vector2(relX + sizeX, relY), camera.Rotation);
 
                        renderer.DrawQuad(p1, p2, p3, p4, Vector4.One, tile.Texture, OpenTK.Mathematics.Vector2.Zero, OpenTK.Mathematics.Vector2.One);
                    }
                }
            }
            
            // Add recursive object rendering (if they had visual representation other than tiles)
            // For now only lights are objects, and they don't have a "NoLighting" visual other than being selectable.
            if (ProjectInfo.CurrentRunMode == RunMode.Playing)
            {
                RenderScriptsRecursive(Objects, renderer);
            }

            RenderSpritesRecursive(Objects, renderer, camera, viewCenter, null, null);

            RenderParticleEmittersRecursive(ParticleEmitters, renderer, camera, viewportSize);
            RenderParticleEmittersRecursive(Objects, renderer, camera, viewportSize);
        }

        private void GetAllLightsRecursive(IEnumerable<GameObject> objects, List<GameLight> lights)
        {
            foreach (var obj in objects)
            {
                if (!obj.IsActive) continue;
                if (obj is GameLight light) lights.Add(light);
                GetAllLightsRecursive(obj.Children, lights);
            }
        }

        public void RenderSpritesMask(Draw2D renderer, GameCamera camera, OpenTK.Mathematics.Vector2 viewCenter, GameObject? selectedOnly = null)
        {
            RenderSpritesMaskRecursive(Objects, renderer, camera, viewCenter, selectedOnly);
        }

        private void RenderSpritesMaskRecursive(IEnumerable<GameObject> objects, Draw2D renderer, GameCamera camera, OpenTK.Mathematics.Vector2 viewCenter, GameObject? selectedOnly)
        {
            foreach (var obj in objects)
            {
                if (!obj.IsActive) continue;
                if (obj is GameSprite sprite)
                {
                    bool shouldRender = (selectedOnly == null) || (sprite == selectedOnly);
                    
                    if (shouldRender)
                    {
                        var frame = sprite.GetCurrentFrame();
                        if (frame != null)
                        {
                            float relX = (sprite.WorldPosition.X - camera.Position.X) * camera.Scale;
                            float relY = (sprite.WorldPosition.Y - camera.Position.Y) * camera.Scale;
                            float rot = MathHelper.DegreesToRadians(sprite.WorldRotation);

                            float sw = sprite.RenderWidth * sprite.WorldScale * camera.Scale;
                            float sh = sprite.RenderHeight * sprite.WorldScale * camera.Scale;

                            OpenTK.Mathematics.Vector2 p = viewCenter + GameMaths.RotateVec2(new OpenTK.Mathematics.Vector2(relX, relY), camera.Rotation);
                            OpenTK.Mathematics.Vector2 halfSize = new OpenTK.Mathematics.Vector2(sw * 0.5f, sh * 0.5f);
                            float totalRot = camera.Rotation + rot;

                            OpenTK.Mathematics.Vector2 c1 = p + GameMaths.RotateVec2(new OpenTK.Mathematics.Vector2(-halfSize.X, -halfSize.Y), totalRot);
                            OpenTK.Mathematics.Vector2 c2 = p + GameMaths.RotateVec2(new OpenTK.Mathematics.Vector2(-halfSize.X,  halfSize.Y), totalRot);
                            OpenTK.Mathematics.Vector2 c3 = p + GameMaths.RotateVec2(new OpenTK.Mathematics.Vector2( halfSize.X,  halfSize.Y), totalRot);
                            OpenTK.Mathematics.Vector2 c4 = p + GameMaths.RotateVec2(new OpenTK.Mathematics.Vector2( halfSize.X, -halfSize.Y), totalRot);

                            renderer.DrawQuad(c1, c2, c3, c4, sprite.Color, frame.ColorMap, OpenTK.Mathematics.Vector2.Zero, OpenTK.Mathematics.Vector2.One, BlendMode.Alpha);
                        }
                    }
                }
                RenderSpritesMaskRecursive(obj.Children, renderer, camera, viewCenter, selectedOnly);
            }
        }

        private void RenderSpritesRecursive(IEnumerable<GameObject> objects, Draw2D renderer, GameCamera camera, OpenTK.Mathematics.Vector2 viewCenter, Shader? litShader, GameLight? light, BlendMode blendMode = BlendMode.Alpha)
        {
            if (objects == null) return;

            Tex2D? lastNormalMap = null;
            bool? lastRecvShadows = null;
            Tex2D? lastDepthMap = null;
            Tex2D? lastSpecularMap = null;
            Tex2D? lastEmissiveMap = null;
            int lastZ = -1;

            foreach (var obj in objects)
            {
                if (!obj.IsActive) continue;
                
                if (obj is GameSprite sprite)
                {
                    var frame = sprite.GetCurrentFrame();
                    if (frame != null)
                    {
                        float sw = sprite.RenderWidth * sprite.WorldScale * camera.Scale;
                        float sh = sprite.RenderHeight * sprite.WorldScale * camera.Scale;

                        float relX = (sprite.WorldPosition.X - camera.Position.X) * camera.Scale;
                        float relY = (sprite.WorldPosition.Y - camera.Position.Y) * camera.Scale;
                        float rot = MathHelper.DegreesToRadians(sprite.WorldRotation);

                        OpenTK.Mathematics.Vector2 p = viewCenter + GameMaths.RotateVec2(new OpenTK.Mathematics.Vector2(relX, relY), camera.Rotation);
                        OpenTK.Mathematics.Vector2 halfSize = new OpenTK.Mathematics.Vector2(sw * 0.5f, sh * 0.5f);
                        float totalRot = camera.Rotation + rot;

                        OpenTK.Mathematics.Vector2 c1 = p + GameMaths.RotateVec2(new OpenTK.Mathematics.Vector2(-halfSize.X, -halfSize.Y), totalRot);
                        OpenTK.Mathematics.Vector2 c2 = p + GameMaths.RotateVec2(new OpenTK.Mathematics.Vector2(-halfSize.X,  halfSize.Y), totalRot);
                        OpenTK.Mathematics.Vector2 c3 = p + GameMaths.RotateVec2(new OpenTK.Mathematics.Vector2( halfSize.X,  halfSize.Y), totalRot);
                        OpenTK.Mathematics.Vector2 c4 = p + GameMaths.RotateVec2(new OpenTK.Mathematics.Vector2( halfSize.X, -halfSize.Y), totalRot);
                        if (litShader != null)
                        {
                            var currentNormal = frame.NormalMap ?? GameManager.BlankNormal;
                            var currentDepth = frame.DepthMap ?? GameManager.BlankDepth;
                            var currentSpec = frame.SpecularMap ?? GameManager.BlankBlack;
                            var currentEmiss = frame.EmissiveMap ?? GameManager.BlankBlack;

                            if (lastRecvShadows == null || lastRecvShadows != sprite.ReceivesShadows || 
                                lastDepthMap != currentDepth || lastNormalMap != currentNormal ||
                                lastSpecularMap != currentSpec || lastEmissiveMap != currentEmiss || lastZ != (int)sprite.Z)
                            {
                                renderer.End();
                                renderer.Begin(blendMode);
                                renderer.SetShader(litShader);
                                
                                // Re-set global uniforms that might be lost during Program switch or Flush
                                litShader.SetVector2("uCameraPos", camera.Position);
                                litShader.SetFloat("uCameraScale", camera.Scale);
                                litShader.SetFloat("uCameraRotation", camera.Rotation);
                                litShader.SetVector2("uViewportCenter", viewCenter);
                                litShader.SetVector2("uMapSize", new OpenTK.Mathematics.Vector2(Width * TileWidth, Height * TileHeight));
                                litShader.SetInt("uDebugExport", DebugExportMode);
                                
                                if (light != null)
                                {
                                    // RE-SET LIGHT UNIFORMS (Critical if Shader was changed or flushed)
                                    litShader.SetVector2("uLightPos", light.WorldPosition);
                                    litShader.SetFloat("uLightRange", light.Range);
                                    litShader.SetVector3("uLightColor", light.Color);
                                    litShader.SetFloat("uLightIntensity", light.Intensity);
                                    litShader.SetInt("uLightType", (int)light.Type);
                                    litShader.SetFloat("uLightDirection", light.WorldDirection);
                                    litShader.SetFloat("uSpotAngle", light.SpotAngle);
                                    litShader.SetInt("uShadowEnabled", light.CastShadows ? 1 : 0);
                                    litShader.SetFloat("uShadowSoftness", Math.Clamp(light.ShadowSoftness, 1.0f, 10.0f));
                                    litShader.SetInt("uInfiniteShadows", light.InfiniteShadows ? 1 : 0);
                                    litShader.SetFloat("uShadowLength", light.ShadowLength);
                                    litShader.SetFloat("uLightZ", light.Z);
                                    litShader.SetFloat("uTime", _time);
                                    litShader.SetInt("uFlickerEnabled", light.Flicker ? 1 : 0);
                                    litShader.SetFloat("uFlickerIntensity", light.FlickerIntensity);
                                    litShader.SetInt("uPulseEnabled", light.Pulse ? 1 : 0);
                                    litShader.SetFloat("uPulseIntensity", light.PulseIntensity);
                                    
                                    if (light.CastShadows && light.ShadowMap != null)
                                    {
                                        light.ShadowMap.Use(TextureUnit.Texture1);
                                        litShader.SetInt("uShadowMap", 1);
                                    }
                                    if (light.CookieMap != null)
                                    {
                                        light.CookieMap.Use(TextureUnit.Texture6);
                                        litShader.SetInt("uCookieMap", 6);
                                        litShader.SetInt("uCookieEnabled", 1);
                                    }
                                    else
                                    {
                                        litShader.SetInt("uCookieEnabled", 0);
                                    }
                                }
                                else
                                {
                                    // Default values for debug mode without light
                                    litShader.SetInt("uShadowEnabled", 0);
                                    litShader.SetInt("uCookieEnabled", 0);
                                }

                                litShader.SetInt("uReceiveShadows", sprite.ReceivesShadows ? 1 : 0);
                                
                                currentNormal.Use(TextureUnit.Texture2);
                                litShader.SetInt("uNormalMap", 2);

                                currentDepth.Use(TextureUnit.Texture3);
                                litShader.SetInt("uDepthMap", 3);

                                currentSpec.Use(TextureUnit.Texture4);
                                litShader.SetInt("uSpecularMap", 4);

                                currentEmiss.Use(TextureUnit.Texture5);
                                litShader.SetInt("uEmissiveMap", 5);

                                litShader.SetFloat("uBaseZ", sprite.Z);
                                litShader.SetVector3("uAmbientColor", AmbientColor);

                                lastRecvShadows = sprite.ReceivesShadows;
                                lastNormalMap = currentNormal;
                                lastDepthMap = currentDepth;
                                lastSpecularMap = currentSpec;
                                lastEmissiveMap = currentEmiss;
                                lastZ = (int)sprite.Z;
                            }
                        }

                        renderer.DrawQuad(c1, c2, c3, c4, sprite.Color, frame.ColorMap, OpenTK.Mathematics.Vector2.Zero, OpenTK.Mathematics.Vector2.One, blendMode);
                    }
                }
                
                RenderSpritesRecursive(obj.Children, renderer, camera, viewCenter, litShader, light, blendMode);
            }
        }

        public void RenderCinematic(Draw2D renderer, GameCamera camera, OpenTK.Mathematics.Vector2 viewportSize, Shader cineShader)
        {
            float centerX = viewportSize.X * 0.5f;
            float centerY = viewportSize.Y * 0.5f;
            OpenTK.Mathematics.Vector2 viewCenter = new OpenTK.Mathematics.Vector2(centerX, centerY);
            OpenTK.Mathematics.Vector2 mapSize = new OpenTK.Mathematics.Vector2(Width * TileWidth, Height * TileHeight);

            cineShader.SetInt("uDebugExport", DebugExportMode);

            if (DebugExportMode != 0)
            {
                renderer.Begin();
                renderer.SetShader(cineShader);
                
                cineShader.SetVector2("uCameraPos", camera.Position);
                cineShader.SetFloat("uCameraScale", camera.Scale);
                cineShader.SetFloat("uCameraRotation", camera.Rotation);
                cineShader.SetVector2("uViewportCenter", viewCenter);
                cineShader.SetVector2("uMapSize", mapSize);
                
                // Bind the first available shadow map for debugging purposes if in ShadowMap mode
                if (DebugExportMode == 4)
                {
                    var lightsForDebug = new List<GameLight>();
                    GetAllLightsRecursive(Objects, lightsForDebug);
                    if (lightsForDebug.Count > 0 && lightsForDebug[0].ShadowMap != null)
                    {
                        lightsForDebug[0].ShadowMap.Use(TextureUnit.Texture1);
                        cineShader.SetInt("uShadowMap", 1);
                    }
                }

                // No shadows/lighting needed for other modes
                cineShader.SetInt("uShadowEnabled", 0);
                cineShader.SetInt("uReceiveShadows", 0);
                cineShader.SetInt("uCookieEnabled", 0);

                RenderTilesInternal(renderer, cineShader, camera, viewCenter, BlendMode.Alpha);
                RenderSpritesRecursive(Objects, renderer, camera, viewCenter, cineShader, null, BlendMode.Alpha);
                
                renderer.End();
                return;
            }

            if (!HasAnyLight()) return;
 
            // 1. Generate Shadow Maps (recursive)
            GenerateShadowMapsRecursive(Objects, renderer);

            // 2. Render Scene with Lighting and Shadows
            PostProcesses.Resize((int)viewportSize.X, (int)viewportSize.Y);

            renderer.Begin();
            renderer.SetShader(cineShader);
            
            // Set global cine uniforms
            cineShader.SetVector2("uCameraPos", camera.Position);
            cineShader.SetFloat("uCameraScale", camera.Scale);
            cineShader.SetFloat("uCameraRotation", camera.Rotation);
            cineShader.SetVector2("uViewportCenter", viewCenter);
            cineShader.SetVector2("uMapSize", mapSize);

            var lights = new List<GameLight>();
            GetAllLightsRecursive(Objects, lights);

            // Pass 1: Tiles (Additive accumulation)
            foreach (var light in lights)
            {
                RenderTilesForLight(renderer, cineShader, camera, viewCenter, light);
            }

            // Pass 2: Sprites (First light uses Alpha blend to be solid, subsequent use Additive)
            bool firstLightPass = true;
            foreach (var light in lights)
            {
                RenderSpritesForLight(renderer, cineShader, camera, viewCenter, light, firstLightPass);
                firstLightPass = false;
            }

            renderer.SetShader(null); // Back to default shader

            if (ProjectInfo.CurrentRunMode == RunMode.Playing)
            {
                RenderScriptsRecursive(Objects, renderer);
            }

            RenderParticleEmittersRecursive(ParticleEmitters, renderer, camera, viewportSize);
            RenderParticleEmittersRecursive(Objects, renderer, camera, viewportSize);
            
            renderer.End();
        }

        private void GenerateShadowMapsRecursive(IEnumerable<GameObject> objects, Draw2D renderer)
        {
            if (_shadowDepthShader == null)
            {
                string shaderDir = System.IO.Path.Combine(System.AppDomain.CurrentDomain.BaseDirectory, "Shaders");
                if (!System.IO.Directory.Exists(shaderDir))
                {
                    // Fallback to project-relative path if dev environment
                    shaderDir = @"c:\GameProjects\YGame\Virtual3D\Shaders";
                }
                
                string vertPath = System.IO.Path.Combine(shaderDir, "ShadowDepth.vert");
                string fragPath = System.IO.Path.Combine(shaderDir, "ShadowDepth.frag");
                
                if (System.IO.File.Exists(vertPath) && System.IO.File.Exists(fragPath))
                {
                    _shadowDepthShader = new Shader(vertPath, fragPath);
                }
            }

            OpenTK.Mathematics.Vector2 mapSize = new OpenTK.Mathematics.Vector2(Width * TileWidth, Height * TileHeight);
            foreach (var obj in objects)
            {
                if (obj is GameLight light && light.CastShadows)
                {
                    if (light.ShadowMap == null) light.ShadowMap = new RenderTarget2D(2048, 2048);

                    renderer.PushRenderTarget(light.ShadowMap);
                    
                    GL.ClearColor(0, 0, 0, 1); 
                    GL.Clear(ClearBufferMask.ColorBufferBit);

                    if (_shadowDepthShader != null)
                    {
                        renderer.Begin(BlendMode.Max);
                        renderer.SetShader(_shadowDepthShader);

                        float sx = 2048.0f / Width;
                        float sy = 2048.0f / Height;
                        
                        for (int z = 0; z < Depth; z++)
                        {
                            float baseZ = z * 16.0f; // 16 units per layer height
                            renderer.Flush();
                            _shadowDepthShader.SetFloat("uBaseZ", baseZ);
                            
                            for (int y = 0; y < Height; y++)
                            {
                                for (int x = 0; x < Width; x++)
                                {
                                    var tile = _tiles[x, y, z];
                                    if (tile != null && tile.CastsShadows)
                                    {
                                        float px = x * sx;
                                        float py = y * sy;
                                        
                                        var depthTex = tile.DepthMap ?? GameManager.BlankFloorDepth;
                                        _shadowDepthShader.SetInt("uDepthMap", 0);
                                        renderer.DrawRect(new OpenTK.Mathematics.Vector2(px, py), new OpenTK.Mathematics.Vector2(sx, sy), Vector4.One, depthTex, BlendMode.Max);
                                    }
                                }
                            }
                        }

                        RenderSpritesIntoShadowMapRecursive(Objects, renderer, mapSize);
                        
                        renderer.End();
                    }
                    else
                    {
                        // Fallback if shader missing
                        GL.ClearColor(1, 1, 1, 1);
                        GL.Clear(ClearBufferMask.ColorBufferBit);
                    }

                    renderer.PopRenderTarget();
                }
                
                GenerateShadowMapsRecursive(obj.Children, renderer);
            }
        }

        private void RenderSpritesIntoShadowMapRecursive(IEnumerable<GameObject> objects, Draw2D renderer, OpenTK.Mathematics.Vector2 mapSize)
        {
            foreach (var obj in objects)
            {
                if (!obj.IsActive) continue;

                if (obj is GameSprite sprite && sprite.CastsShadows)
                {
                    var frame = sprite.GetCurrentFrame();
                    if (frame != null)
                    {
                        float sw = sprite.RenderWidth * sprite.WorldScale;
                        float sh = sprite.RenderHeight * sprite.WorldScale;
                        float rot = MathHelper.DegreesToRadians(sprite.WorldRotation);

                        OpenTK.Mathematics.Vector2 p = sprite.WorldPosition;
                        OpenTK.Mathematics.Vector2 halfSize = new OpenTK.Mathematics.Vector2(sw * 0.5f, sh * 0.5f);
 
                        OpenTK.Mathematics.Vector2 c1 = p + GameMaths.RotateVec2(new OpenTK.Mathematics.Vector2(-halfSize.X, -halfSize.Y), rot);
                        OpenTK.Mathematics.Vector2 c2 = p + GameMaths.RotateVec2(new OpenTK.Mathematics.Vector2(-halfSize.X,  halfSize.Y), rot);
                        OpenTK.Mathematics.Vector2 c3 = p + GameMaths.RotateVec2(new OpenTK.Mathematics.Vector2( halfSize.X,  halfSize.Y), rot);
                        OpenTK.Mathematics.Vector2 c4 = p + GameMaths.RotateVec2(new OpenTK.Mathematics.Vector2( halfSize.X, -halfSize.Y), rot);

                        // Project world to shadow map RT (2048x2048)
                        var project = new Func<OpenTK.Mathematics.Vector2, OpenTK.Mathematics.Vector2>(v => new OpenTK.Mathematics.Vector2(
                            (v.X / mapSize.X) * 2048.0f,
                            (v.Y / mapSize.Y) * 2048.0f
                        ));
 
                        if (_shadowDepthShader != null)
                        {
                            renderer.Flush(); // CRITICAL: Flush before changing uniforms for each sprite
                            _shadowDepthShader.Use();
                            _shadowDepthShader.SetFloat("uBaseZ", sprite.Z);
                            var depthTex = frame.DepthMap ?? GameManager.BlankDepth;
                            depthTex.Use(TextureUnit.Texture0);
                            _shadowDepthShader.SetInt("uDepthMap", 0);
                            renderer.DrawQuad(project(c1), project(c2), project(c3), project(c4), Vector4.One, depthTex, OpenTK.Mathematics.Vector2.Zero, OpenTK.Mathematics.Vector2.One, BlendMode.Max);
                        }
                        else
                        {
                            renderer.DrawQuad(project(c1), project(c2), project(c3), project(c4), new Vector4(0, 0, 0, 1), frame.ColorMap, OpenTK.Mathematics.Vector2.Zero, OpenTK.Mathematics.Vector2.One, BlendMode.Alpha);
                        }
                    }
                }
                RenderSpritesIntoShadowMapRecursive(obj.Children, renderer, mapSize);
            }
        }

        private void RenderParticleEmittersRecursive(IEnumerable<GameObject> objects, Draw2D renderer, GameCamera camera, OpenTK.Mathematics.Vector2 viewportSize)
        {
            foreach (var obj in objects)
            {
                if (obj is ParticleEmitter emitter)
                {
                    emitter.Render(renderer, camera, OpenTK.Mathematics.Vector2.Zero, viewportSize);
                }
                RenderParticleEmittersRecursive(obj.Children, renderer, camera, viewportSize);
            }
        }

        private void RenderTilesForLight(Draw2D renderer, Shader cineShader, GameCamera camera, OpenTK.Mathematics.Vector2 viewCenter, GameLight light)
        {
            // Set light uniforms
            cineShader.SetVector2("uLightPos", light.WorldPosition);
            cineShader.SetFloat("uLightRange", light.Range);
            cineShader.SetVector3("uLightColor", light.Color);
            cineShader.SetFloat("uLightIntensity", light.Intensity);
            cineShader.SetVector2("uMapSize", new OpenTK.Mathematics.Vector2(Width * TileWidth, Height * TileHeight));
            cineShader.SetFloat("uLightZ", light.Z);
            cineShader.SetInt("uLightType", (int)light.Type);
            cineShader.SetFloat("uLightDirection", light.WorldDirection);
            cineShader.SetFloat("uSpotAngle", light.SpotAngle);
            cineShader.SetInt("uShadowEnabled", light.CastShadows ? 1 : 0);
            cineShader.SetFloat("uShadowSoftness", Math.Clamp(light.ShadowSoftness, 1.0f, 10.0f));
            cineShader.SetInt("uInfiniteShadows", light.InfiniteShadows ? 1 : 0);
            cineShader.SetFloat("uShadowLength", light.ShadowLength);
            cineShader.SetFloat("uLightZ", light.Z);

            if (light.CastShadows && light.ShadowMap != null)
            {
                light.ShadowMap.Use(TextureUnit.Texture1);
                cineShader.SetInt("uShadowMap", 1);
            }

            cineShader.SetFloat("uTime", _time);
            cineShader.SetInt("uFlickerEnabled", light.Flicker ? 1 : 0);
            cineShader.SetFloat("uFlickerIntensity", light.FlickerIntensity);
            cineShader.SetInt("uPulseEnabled", light.Pulse ? 1 : 0);
            cineShader.SetFloat("uPulseIntensity", light.PulseIntensity);

            if (light.CookieMap != null)
            {
                light.CookieMap.Use(TextureUnit.Texture6);
                cineShader.SetInt("uCookieMap", 6);
                cineShader.SetInt("uCookieEnabled", 1);
            }
            else
            {
                cineShader.SetInt("uCookieEnabled", 0);
            }

            RenderTilesInternal(renderer, cineShader, camera, viewCenter, BlendMode.Additive);
        }

        private void RenderTilesInternal(Draw2D renderer, Shader cineShader, GameCamera camera, OpenTK.Mathematics.Vector2 viewCenter, BlendMode blendMode)
        {
            Tex2D? lastNormalMap = null;
            bool? lastRecvShadows = null;
            Tex2D? lastDepthMap = null;
            Tex2D? lastSpecularMap = null;
            Tex2D? lastEmissiveMap = null;
            int lastZ = -1;

            for (int z = 0; z < Depth; z++)
            {
                for (int y = 0; y < Height; y++)
                {
                    for (int x = 0; x < Width; x++)
                    {
                        var tile = _tiles[x, y, z];
                        if (tile == null || tile.Texture == null) continue;

                        if (lastRecvShadows == null || lastRecvShadows != tile.ReceivesShadows || lastNormalMap != tile.NormalMap || lastDepthMap != tile.DepthMap || lastZ != z)
                        {
                            renderer.End();
                            renderer.Begin();
                            renderer.SetShader(cineShader);
                            cineShader.SetInt("uReceiveShadows", tile.ReceivesShadows ? 1 : 0);
                            cineShader.SetFloat("uBaseZ", z * 16.0f);
                            cineShader.SetFloat("uTime", _time);
                            cineShader.SetVector3("uAmbientColor", AmbientColor);
                            
                            // Re-set global uniforms
                            cineShader.SetVector2("uCameraPos", camera.Position);
                            cineShader.SetFloat("uCameraScale", camera.Scale);
                            cineShader.SetFloat("uCameraRotation", camera.Rotation);
                            cineShader.SetVector2("uViewportCenter", viewCenter);
                            
                            var normTex = tile.NormalMap ?? GameManager.BlankNormal;
                            if (normTex != null)
                            {
                                normTex.Use(TextureUnit.Texture2);
                                cineShader.SetInt("uNormalMap", 2);
                            }

                            var depthTex = tile.DepthMap ?? GameManager.BlankFloorDepth;
                            if (depthTex != null)
                            {
                                depthTex.Use(TextureUnit.Texture3);
                                cineShader.SetInt("uDepthMap", 3);
                            }

                            var specTex = tile.SpecularMap ?? GameManager.BlankBlack;
                            specTex.Use(TextureUnit.Texture4);
                            cineShader.SetInt("uSpecularMap", 4);

                            var emissTex = tile.EmissiveMap ?? GameManager.BlankBlack;
                            emissTex.Use(TextureUnit.Texture5);
                            cineShader.SetInt("uEmissiveMap", 5);

                            lastRecvShadows = tile.ReceivesShadows;
                            lastNormalMap = tile.NormalMap;
                            lastDepthMap = tile.DepthMap;
                            lastSpecularMap = tile.SpecularMap;
                            lastEmissiveMap = tile.EmissiveMap;
                            lastZ = z;
                        }

                        float worldX = x * TileWidth;
                        float worldY = y * TileHeight;
                        float relX = (worldX - camera.Position.X) * camera.Scale;
                        float relY = (worldY - camera.Position.Y) * camera.Scale;
                        float sizeX = TileWidth * camera.Scale;
                        float sizeY = TileHeight * camera.Scale;

                        OpenTK.Mathematics.Vector2 p1 = viewCenter + GameMaths.RotateVec2(new OpenTK.Mathematics.Vector2(relX, relY), camera.Rotation);
                        OpenTK.Mathematics.Vector2 p2 = viewCenter + GameMaths.RotateVec2(new OpenTK.Mathematics.Vector2(relX, relY + sizeY), camera.Rotation);
                        OpenTK.Mathematics.Vector2 p3 = viewCenter + GameMaths.RotateVec2(new OpenTK.Mathematics.Vector2(relX + sizeX, relY + sizeY), camera.Rotation);
                        OpenTK.Mathematics.Vector2 p4 = viewCenter + GameMaths.RotateVec2(new OpenTK.Mathematics.Vector2(relX + sizeX, relY), camera.Rotation);

                        renderer.DrawQuad(p1, p2, p3, p4, Vector4.One, tile.Texture, OpenTK.Mathematics.Vector2.Zero, OpenTK.Mathematics.Vector2.One, blendMode);
                    }
                }
            }
        }

        private void RenderSpritesForLight(Draw2D renderer, Shader cineShader, GameCamera camera, OpenTK.Mathematics.Vector2 viewCenter, GameLight light, bool firstPass)
        {
            if (light.ShadowMap != null)
            {
                light.ShadowMap.Use(OpenTK.Graphics.OpenGL4.TextureUnit.Texture1);
                cineShader.SetInt("uShadowMap", 1);
            }
            // Set light uniforms
            cineShader.SetVector2("uLightPos", light.WorldPosition);
            cineShader.SetVector2("uMapSize", new OpenTK.Mathematics.Vector2(Width * TileWidth, Height * TileHeight));
            cineShader.SetFloat("uLightZ", light.Z);
            cineShader.SetFloat("uLightRange", light.Range);
            cineShader.SetVector3("uLightColor", light.Color);
            cineShader.SetFloat("uLightIntensity", light.Intensity);
            cineShader.SetInt("uLightType", (int)light.Type);
            cineShader.SetFloat("uLightDirection", light.WorldDirection);
            cineShader.SetFloat("uSpotAngle", light.SpotAngle);
            cineShader.SetInt("uShadowEnabled", light.CastShadows ? 1 : 0);
            cineShader.SetFloat("uShadowSoftness", Math.Clamp(light.ShadowSoftness, 1.0f, 10.0f));
            cineShader.SetInt("uInfiniteShadows", light.InfiniteShadows ? 1 : 0);
            cineShader.SetFloat("uShadowLength", light.ShadowLength);
            cineShader.SetFloat("uLightZ", light.Z);

            if (light.CastShadows && light.ShadowMap != null)
            {
                GL.ActiveTexture(TextureUnit.Texture1);
                GL.BindTexture(TextureTarget.Texture2D, light.ShadowMap.Handle);
                cineShader.SetInt("uShadowMap", 1);
            }

            renderer.Begin();
            renderer.SetShader(cineShader);
            RenderSpritesRecursive(Objects, renderer, camera, viewCenter, cineShader, light, firstPass ? BlendMode.Alpha : BlendMode.Additive);
            renderer.End();
        }

        private void RenderScriptsRecursive(IEnumerable<GameObject> objects, Draw2D renderer)
        {
            foreach (var obj in objects)
            {
                if (obj is GameScriptObject script)
                {
                    script.OnRender(renderer);
                }
                RenderScriptsRecursive(obj.Children, renderer);
            }
        }

        public void RenderEditGrid(Draw2D renderer, GameCamera camera, Tex2D gridTexture, OpenTK.Mathematics.Vector2 viewportSize, GameTile? previewTile = null)
        {
            float centerX = viewportSize.X * 0.5f;
            float centerY = viewportSize.Y * 0.5f;
            OpenTK.Mathematics.Vector2 viewCenter = new OpenTK.Mathematics.Vector2(centerX, centerY);

            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    // Calculate world position
                    float worldX = x * TileWidth;
                    float worldY = y * TileHeight;

                    // Relative to camera position
                    float relX = (worldX - camera.Position.X) * camera.Scale;
                    float relY = (worldY - camera.Position.Y) * camera.Scale;
                    
                    float sizeX = TileWidth * camera.Scale;
                    float sizeY = TileHeight * camera.Scale;

                    // Corners relative to camera center
                    OpenTK.Mathematics.Vector2 p1_rel = new OpenTK.Mathematics.Vector2(relX, relY);
                    OpenTK.Mathematics.Vector2 p2_rel = new OpenTK.Mathematics.Vector2(relX, relY + sizeY);
                    OpenTK.Mathematics.Vector2 p3_rel = new OpenTK.Mathematics.Vector2(relX + sizeX, relY + sizeY);
                    OpenTK.Mathematics.Vector2 p4_rel = new OpenTK.Mathematics.Vector2(relX + sizeX, relY);

                    // Rotate corners around viewport center
                    OpenTK.Mathematics.Vector2 p1 = viewCenter + GameMaths.RotateVec2(p1_rel, camera.Rotation);
                    OpenTK.Mathematics.Vector2 p2 = viewCenter + GameMaths.RotateVec2(p2_rel, camera.Rotation);
                    OpenTK.Mathematics.Vector2 p3 = viewCenter + GameMaths.RotateVec2(p3_rel, camera.Rotation);
                    OpenTK.Mathematics.Vector2 p4 = viewCenter + GameMaths.RotateVec2(p4_rel, camera.Rotation);

                    Vector4 color = new Vector4(0.5f, 0.5f, 0.5f, 1.0f);
                    if (SelectedTiles.Count > 0)
                    {
                        for (int i = 0; i < SelectedTiles.Count; i++)
                        {
                            if (SelectedTiles[i].X == x && SelectedTiles[i].Y == y)
                            {
                                color = new Vector4(2.0f, 2.0f, 2.0f, 1.0f); // 2x bright
                                break;
                            }
                        }
                    }

                    if (previewTile != null && previewTile.Texture != null)
                    {
                        bool isSelected = false;
                        for (int i = 0; i < SelectedTiles.Count; i++)
                        {
                            if (SelectedTiles[i].X == x && SelectedTiles[i].Y == y)
                            {
                                isSelected = true;
                                break;
                            }
                        }

                        if (isSelected)
                        {
                            renderer.DrawQuad(p1, p2, p3, p4, new Vector4(1, 1, 1, 0.4f), previewTile.Texture, OpenTK.Mathematics.Vector2.Zero, OpenTK.Mathematics.Vector2.One, BlendMode.Alpha);
                        }
                    }

                    renderer.DrawQuad(p1, p2, p3, p4, color, gridTexture, OpenTK.Mathematics.Vector2.Zero, OpenTK.Mathematics.Vector2.One);
                }
            }
        }
        public void Dispose()
        {
            _accelerator?.Dispose();
            DisposeRecursive(Objects);
        }

        private void DisposeRecursive(IEnumerable<GameObject> objects)
        {
            foreach (var obj in objects)
            {
                if (obj is System.IDisposable disposable) disposable.Dispose();
                DisposeRecursive(obj.Children);
            }
        }
        
        /// <summary>
        /// Renders the cinematic narration/subtitle bar. Handles its own state flushes for robustness.
        /// Uses the scene Gui Settings font (<see cref="GameUI.PlayFont"/> / <see cref="GameGraph.GuiFontPath"/>).
        /// </summary>
        public static void RenderNarration(Draw2D renderer, OpenTK.Mathematics.Vector2 viewportSize)
        {
            if (string.IsNullOrEmpty(GameManager.ActiveNarrationText)) return;

            Font? font = ResolveNarrationFont();
            if (font == null) return;

            renderer.Flush();
            renderer.SetShader(null); // Force default UI shader

            // Authored for 1080p; scale bar + type with output height so it reads the same at any res.
            const float designHeight = 1080f;
            const float baseTextScale = 1.25f * 0.7f * 1.4f; // cinematic, -30%, then +40%
            const float baseBarHeight = 120f * 1.15f; // 15% taller than original 120
            const float baseLeftPad = 16f;
            const float baseRightPad = 16f;
            const float baseVerticalPad = 10f; // keep text near the top of the bar
            const float lineSpacing = 1.12f;

            float uiScale = Math.Max(0.25f, viewportSize.Y / designHeight);
            float textScale = baseTextScale * uiScale;
            float barHeight = baseBarHeight * uiScale;
            float leftPad = baseLeftPad * uiScale;
            float rightPad = baseRightPad * uiScale;
            float verticalPad = baseVerticalPad * uiScale;
            float accentThickness = Math.Max(1f, 2f * uiScale);

            string text = GameManager.ActiveNarrationText;
            float maxTextWidth = Math.Max(32f, viewportSize.X - leftPad - rightPad);
            float lineHeight = font.Height * textScale * lineSpacing;

            var lines = WrapTextByWord(font, text, textScale, maxTextWidth);
            if (lines.Count == 0)
                return;

            OpenTK.Mathematics.Vector2 barSize = new OpenTK.Mathematics.Vector2(viewportSize.X, barHeight);
            OpenTK.Mathematics.Vector2 barPos = new OpenTK.Mathematics.Vector2(0, viewportSize.Y - barHeight);

            renderer.DrawRect(barPos, barSize, new OpenTK.Mathematics.Vector4(0, 0, 0, 0.85f), null, BlendMode.Alpha);
            renderer.DrawRect(barPos, new OpenTK.Mathematics.Vector2(barSize.X, accentThickness), new OpenTK.Mathematics.Vector4(0.4f, 0.8f, 1.0f, 0.9f), null);

            float textX = barPos.X + leftPad;
            // Anchor first line near the top of the panel (not vertically centered).
            float firstLineBaseline = barPos.Y + verticalPad + (font.Ascent * textScale);

            float shadowOffset = Math.Max(1f, uiScale);
            OpenTK.Mathematics.Vector4 textColor = new OpenTK.Mathematics.Vector4(0.5f, 0.9f, 1.0f, 1.0f);
            OpenTK.Mathematics.Vector4 shadowColor = new OpenTK.Mathematics.Vector4(0, 0, 0, 0.7f);

            for (int lineIdx = 0; lineIdx < lines.Count; lineIdx++)
            {
                var line = lines[lineIdx];
                float lineY = firstLineBaseline + lineIdx * lineHeight;
                string lineText = text.Substring(line.SourceStart, line.Length);
                var linePos = new OpenTK.Mathematics.Vector2(textX, lineY);
                font.DrawString(renderer, lineText, linePos + new OpenTK.Mathematics.Vector2(shadowOffset, shadowOffset), textScale, shadowColor);
                font.DrawString(renderer, lineText, linePos, textScale, textColor);
            }
        }

        /// <summary>Prefer Gui Settings play font, else a cached load from the bound scene's GuiFontPath.</summary>
        private static Font? _narrationFontCache;
        private static string? _narrationFontCachePath;
        private static int _narrationFontCacheSize;

        private static Font? ResolveNarrationFont()
        {
            if (Virtual3D.UI.GameUI.PlayFont != null)
                return Virtual3D.UI.GameUI.PlayFont;

            string? guiFontPath = CurrentScene.Graph?.GuiFontPath;
            if (!string.IsNullOrWhiteSpace(guiFontPath))
            {
                int size = (int)Virtual3D.UI.SceneGuiSettings.DefaultGameFontSize;
                if (_narrationFontCache != null
                    && string.Equals(_narrationFontCachePath, guiFontPath, StringComparison.OrdinalIgnoreCase)
                    && _narrationFontCacheSize == size)
                {
                    return _narrationFontCache;
                }

                try
                {
                    var loaded = ResourceManager.LoadFont(guiFontPath, size);
                    if (loaded != null)
                    {
                        _narrationFontCache = loaded;
                        _narrationFontCachePath = guiFontPath;
                        _narrationFontCacheSize = size;
                        return loaded;
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[GameMap.RenderNarration] Gui font load failed: {ex.Message}");
                }
            }

            return Virtual3D.UI.GameUI.NarrationFont ?? Virtual3D.UI.GameUI.CurrentFont;
        }

        private readonly struct NarrationLine
        {
            public readonly int SourceStart;
            public readonly int Length;
            public NarrationLine(int sourceStart, int length)
            {
                SourceStart = sourceStart;
                Length = length;
            }
        }

        /// <summary>Word-wrap <paramref name="text"/>; each line references a contiguous span of the source string.</summary>
        private static List<NarrationLine> WrapTextByWord(Font font, string text, float scale, float maxWidth)
        {
            var lines = new List<NarrationLine>();
            int n = text.Length;
            int i = 0;

            while (i < n)
            {
                // Skip leading whitespace on a new line (spaces stay in the source for progress).
                while (i < n && char.IsWhiteSpace(text[i]))
                    i++;
                if (i >= n)
                    break;

                int lineStart = i;
                int lineEnd = i;   // exclusive end of last word that fits
                int cursor = i;

                while (cursor < n)
                {
                    // Consume one word
                    int wordStart = cursor;
                    while (cursor < n && !char.IsWhiteSpace(text[cursor]))
                        cursor++;
                    int wordEnd = cursor;

                    // Measure lineStart..wordEnd
                    float width = MeasureSpan(font, text, lineStart, wordEnd, scale);
                    if (width <= maxWidth || lineEnd == lineStart)
                    {
                        lineEnd = wordEnd;

                        // Single overlong word: hard-break by character.
                        if (lineEnd == wordEnd && wordStart == lineStart && width > maxWidth)
                        {
                            int breakAt = wordStart + 1;
                            while (breakAt < wordEnd
                                && MeasureSpan(font, text, lineStart, breakAt + 1, scale) <= maxWidth)
                            {
                                breakAt++;
                            }
                            lines.Add(new NarrationLine(lineStart, breakAt - lineStart));
                            i = breakAt;
                            goto NextLine;
                        }

                        // Consume trailing spaces after the word (belong to this line for measuring next).
                        while (cursor < n && char.IsWhiteSpace(text[cursor]))
                            cursor++;

                        if (cursor >= n)
                        {
                            lines.Add(new NarrationLine(lineStart, lineEnd - lineStart));
                            i = n;
                            goto NextLine;
                        }
                    }
                    else
                    {
                        // Current word does not fit â€” emit previous words and wrap before it.
                        lines.Add(new NarrationLine(lineStart, lineEnd - lineStart));
                        i = lineEnd;
                        while (i < n && char.IsWhiteSpace(text[i]))
                            i++;
                        goto NextLine;
                    }
                }

                if (lineEnd > lineStart)
                {
                    lines.Add(new NarrationLine(lineStart, lineEnd - lineStart));
                    i = lineEnd;
                }
                else
                {
                    break;
                }

            NextLine: ;
            }

            return lines;
        }

        private static float MeasureSpan(Font font, string text, int start, int end, float scale)
        {
            if (end <= start) return 0f;
            return font.MeasureString(text.Substring(start, end - start), scale).X;
        }
    }
}

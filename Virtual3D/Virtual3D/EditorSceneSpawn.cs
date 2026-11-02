using System;
using OpenTK.Mathematics;
using Virtual3D.World;
using VirtualEditor.UI;

namespace VirtualEditor
{
    /// <summary>
    /// Shared create/spawn helpers for Create menu and Scene View context menu.
    /// Optional <paramref name="worldPos"/> places at the RMB pick / surface hit.
    /// </summary>
    public static class EditorSceneSpawn
    {
        public static Vector3 GetDefaultSpawnPosition(bool projectToGround)
        {
            if (EditorGlobals.EditorCamera?.Owner != null)
            {
                Vector3 pos = EditorGlobals.EditorCamera.Owner.WorldPosition
                    + EditorGlobals.EditorCamera.Owner.Forward * 5.0f;
                if (projectToGround)
                    pos.Y = 0f;
                return pos;
            }
            return projectToGround ? Vector3.Zero : new Vector3(0, 2, 0);
        }

        public static Vector3 ResolveSpawn(bool projectToGround, Vector3? worldPos)
        {
            if (worldPos.HasValue)
            {
                Vector3 p = worldPos.Value;
                if (projectToGround)
                    p.Y = 0f;
                return p;
            }
            return GetDefaultSpawnPosition(projectToGround);
        }

        public static void CreateTransform(Vector3? at = null)
        {
            if (EditorGlobals.CurrentGraph == null) return;
            int index = 1;
            foreach (var root in EditorGlobals.CurrentGraph.Roots)
                index += CountTransformNodes(root);

            var node = new TransformNode
            {
                Name = index == 1 ? "Transform" : $"Transform {index}",
                LocalPosition = ResolveSpawn(false, at)
            };
            EditorNodeCommands.AddCreatedNode(node);
        }

        public static void CreateCamera(Vector3? at = null)
        {
            if (EditorGlobals.CurrentGraph == null) return;
            var cams = new System.Collections.Generic.List<CameraComponent>();
            FindCameras(EditorGlobals.CurrentGraph, cams);
            int index = cams.Count + 1;

            var camNode = new GraphNode { Name = $"Camera {index}" };
            if (at.HasValue)
            {
                camNode.LocalPosition = at.Value;
                if (EditorGlobals.EditorCamera?.Owner != null)
                    camNode.LocalRotation = EditorGlobals.EditorCamera.Owner.LocalRotation;
            }
            else if (EditorGlobals.EditorCamera?.Owner != null)
            {
                camNode.LocalPosition = EditorGlobals.EditorCamera.Owner.WorldPosition
                    + EditorGlobals.EditorCamera.Owner.Forward * 5.0f;
                camNode.LocalRotation = EditorGlobals.EditorCamera.Owner.LocalRotation;
            }
            else
            {
                camNode.LocalPosition = new Vector3(0, 2, 5);
            }

            camNode.AddComponent<CameraComponent>();
            EditorNodeCommands.AddCreatedNode(camNode);
        }

        public static void CreateSound(Vector3? at = null)
        {
            if (EditorGlobals.CurrentGraph == null) return;
            var soundNode = new SoundNode
            {
                Name = "Sound",
                LocalPosition = ResolveSpawn(false, at)
            };
            EditorNodeCommands.AddCreatedNode(soundNode);
        }

        public static void CreateFpsController(Vector3? at = null)
        {
            if (EditorGlobals.CurrentGraph == null) return;
            int index = 1;
            foreach (var root in EditorGlobals.CurrentGraph.Roots)
            {
                if (root is FPSController)
                    index++;
            }

            var fps = PrefabGen.CreateFPSController();
            fps.Name = index == 1 ? "FPS Controller" : $"FPS Controller {index}";
            Vector3 spawn = ResolveSpawn(true, at);
            spawn.Y = fps.CapsuleHalfHeight;
            fps.LocalPosition = spawn;
            EditorNodeCommands.AddCreatedNode(fps);
        }

        public static void CreateCollisionBox(Vector3? at = null)
        {
            if (EditorGlobals.CurrentGraph == null) return;
            int index = 1;
            foreach (var root in EditorGlobals.CurrentGraph.Roots)
            {
                if (root is CollisionBoxNode)
                    index++;
            }

            var box = PrefabGen.CreateCollisionBox(1.0f);
            box.Name = index == 1 ? "Collision Box" : $"Collision Box {index}";
            Vector3 spawn = ResolveSpawn(true, at);
            spawn.Y = box.HalfExtents.Y;
            box.LocalPosition = spawn;
            EditorNodeCommands.AddCreatedNode(box);
        }

        public static void CreateWaterPlane(Vector3? at = null)
        {
            if (EditorGlobals.CurrentGraph == null) return;
            int index = 1;
            foreach (var root in EditorGlobals.CurrentGraph.Roots)
            {
                if (root.GetComponent<WaterComponent>() != null)
                    index++;
            }

            var water = PrefabGen.CreateWaterPlane();
            water.Name = index == 1 ? "Water Plane" : $"Water Plane {index}";
            Vector3 spawn = ResolveSpawn(true, at);
            spawn.Y = 0f;
            water.LocalPosition = spawn;
            EditorNodeCommands.AddCreatedNode(water);
        }

        public static void CreateLight(Light3DType type, Vector3? at = null)
        {
            if (EditorGlobals.CurrentGraph == null) return;

            var lightNode = new GraphNode { Name = $"{type} Light" };
            lightNode.LocalPosition = ResolveSpawn(false, at);
            if (EditorGlobals.EditorCamera?.Owner != null)
                lightNode.LocalRotation = EditorGlobals.EditorCamera.Owner.LocalRotation;

            var lightComp = lightNode.AddComponent<GameLight3D>();
            lightComp.Type = type;
            lightComp.Intensity = 5.0f;
            lightComp.Range = 20.0f;
            lightComp.EnableVolumetric = false;
            // Match Create menu: start shadowless so ODO/main light path stays inspectable.
            lightComp.CastShadows = false;

            if (type == Light3DType.Spot)
            {
                lightComp.Intensity = 8.0f;
                lightComp.Range = 25.0f;
                lightComp.InnerAngle = 20.0f;
                lightComp.OuterAngle = 30.0f;
            }
            else if (type == Light3DType.Directional)
            {
                lightComp.Intensity = 1.5f;
                lightComp.Range = 1000.0f;
                lightNode.LocalRotation = Matrix4.CreateRotationX(MathHelper.DegreesToRadians(-45f));
            }

            EditorNodeCommands.AddCreatedNode(lightNode);
        }

        public static void CreatePrimitive(string type, Vector3? at = null)
        {
            if (EditorGlobals.CurrentGraph == null) return;

            GraphNode? primNode = type switch
            {
                "Cube" => PrefabGen.CreateCube(1.0f),
                "Sphere" => PrefabGen.CreateSphere(0.5f),
                "Plane" => PrefabGen.CreatePlane(1.0f),
                "Grid" => PrefabGen.CreateGrid(),
                "Torus" => PrefabGen.CreateTorus(0.8f, 0.2f),
                "Capsule" => PrefabGen.CreateCapsule(0.3f, 1.0f),
                "Pyramid" => PrefabGen.CreatePyramid(1.0f, 1.0f),
                _ => null
            };
            if (primNode == null) return;

            primNode.LocalPosition = ResolveSpawn(true, at);
            EditorNodeCommands.AddCreatedNode(primNode);
        }

        private static int CountTransformNodes(GraphNode node)
        {
            int count = node is TransformNode ? 1 : 0;
            foreach (var child in node.Children)
            {
                if (child is GraphNode graphChild)
                    count += CountTransformNodes(graphChild);
            }
            return count;
        }

        private static void FindCameras(GameGraph graph, System.Collections.Generic.List<CameraComponent> list)
        {
            void Walk(GraphNode n)
            {
                var cam = n.GetComponent<CameraComponent>();
                if (cam != null) list.Add(cam);
                foreach (var c in n.Children)
                {
                    if (c is GraphNode gn) Walk(gn);
                }
            }
            foreach (var r in graph.Roots)
            {
                if (r is GraphNode gn) Walk(gn);
            }
        }
    }
}

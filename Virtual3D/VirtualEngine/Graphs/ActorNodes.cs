using System;
using System.Linq;
using Virtual3D.UI;
using Virtual3D.World;
using OpenTK.Mathematics;

namespace Virtual3D.Graphs
{
    [NodeCategory("GraphNode")]
    public abstract class ActorNode : LogicNode
    {
        public ActorNode(string name, string description = "") : base(name, description)
        {
            // Most actor nodes require a target actor
            AddInput("Target", PinType.GraphNode);
        }

        protected GraphNode? GetTarget(LogicContext context)
        {
            var target = GetInputValue<GraphNode>(Inputs[0], context);
            return target ?? context.Self;
        }
    }

    #region Transform Nodes

    [Node("Get Local Transform")]
    public class GetLocalTransformNode : ActorNode
    {
        public GetLocalTransformNode() : base("Get Local Transform", "Returns the local transformation matrix of the actor.")
        {
            AddOutput("Transform", PinType.Mat4);
        }

        public override EditorPin? Execute(LogicContext context)
        {
             var target = GetTarget(context);
             context.SetCachedValue(Outputs[0], target?.LocalMatrix ?? Matrix4.Identity);
             return null;
        }
    }

    [Node("Set Local Transform")]
    public class SetLocalTransformNode : ActorNode
    {
        public SetLocalTransformNode() : base("Set Local Transform", "Sets the local transformation matrix of the actor.")
        {
            AddInput("Exec", PinType.Flow);
            AddInput("Transform", PinType.Mat4);
            AddOutput("Done", PinType.Flow);
        }

        public override EditorPin? Execute(LogicContext context)
        {
            var target = GetTarget(context);
            if (target != null)
            {
                var mat = GetInputValue<Matrix4>(Inputs[1], context);
                target.LocalPosition = mat.ExtractTranslation();
                target.LocalRotation = mat.ClearTranslation().ClearScale();
                target.LocalScale = mat.ExtractScale();
            }
            return Outputs[0];
        }
    }

    [Node("Get World Transform")]
    public class GetWorldTransformNode : ActorNode
    {
        public GetWorldTransformNode() : base("Get World Transform", "Returns the world transformation matrix of the actor.")
        {
            AddOutput("Transform", PinType.Mat4);
        }

        public override EditorPin? Execute(LogicContext context)
        {
             var target = GetTarget(context);
             context.SetCachedValue(Outputs[0], target?.WorldMatrix ?? Matrix4.Identity);
             return null;
        }
    }

    [Node("Set World Transform")]
    public class SetWorldTransformNode : ActorNode
    {
        public SetWorldTransformNode() : base("Set World Transform", "Sets the absolute world transformation matrix of the actor.")
        {
            AddInput("Exec", PinType.Flow);
            AddInput("Transform", PinType.Mat4);
            AddOutput("Done", PinType.Flow);
        }

        public override EditorPin? Execute(LogicContext context)
        {
            var target = GetTarget(context);
            if (target != null)
            {
                var mat = GetInputValue<Matrix4>(Inputs[1], context);
                // World to Local conversion
                if (target.Parent is GraphNode parentNode)
                {
                    var invParent = Matrix4.Invert(parentNode.WorldMatrix);
                    var localMat = mat * invParent;
                    target.LocalPosition = localMat.ExtractTranslation();
                    target.LocalRotation = localMat.ClearTranslation().ClearScale();
                    target.LocalScale = localMat.ExtractScale();
                }
                else
                {
                    target.LocalPosition = mat.ExtractTranslation();
                    target.LocalRotation = mat.ClearTranslation().ClearScale();
                    target.LocalScale = mat.ExtractScale();
                }
            }
            return Outputs[0];
        }
    }

    [Node("Get Location")]
    public class GetActorLocationNode : ActorNode
    {
        public bool WorldSpace { get; set; } = true;

        public GetActorLocationNode() : base("Get Location", "Returns the position of the actor.")
        {
            AddOutput("Location", PinType.Vec3);
        }

        public override EditorPin? Execute(LogicContext context)
        {
            var target = GetTarget(context);
            if (target == null)
            {
                context.SetCachedValue(Outputs[0], Vector3.Zero);
                return null;
            }

            context.SetCachedValue(Outputs[0], WorldSpace ? target.WorldPosition : target.LocalPosition);
            return null;
        }
    }

    [Node("Set Location")]
    public class SetActorLocationNode : ActorNode
    {
        public bool WorldSpace { get; set; } = true;

        public SetActorLocationNode() : base("Set Location", "Sets the position of the actor.")
        {
            AddInput("Exec", PinType.Flow);
            AddInput("Location", PinType.Vec3);
            AddOutput("Done", PinType.Flow);
        }

        public override EditorPin? Execute(LogicContext context)
        {
            var target = GetTarget(context);
            if (target != null)
            {
                var loc = GetInputValue<Vector3>(Inputs[1], context);
                if (WorldSpace)
                {
                    // Calculate local position from world point
                    if (target.Parent is GraphNode parentNode)
                    {
                        var invParent = Matrix4.Invert(parentNode.WorldMatrix);
                        target.LocalPosition = Vector3.TransformPosition(loc, invParent);
                    }
                    else
                    {
                        target.LocalPosition = loc;
                    }
                }
                else
                {
                    target.LocalPosition = loc;
                }
            }
            return Outputs[0];
        }
    }

    [Node("Get Rotation")]
    public class GetActorRotationNode : ActorNode
    {
        public bool WorldSpace { get; set; } = true;

        public GetActorRotationNode() : base("Get Rotation", "Returns the rotation of the actor.")
        {
            AddOutput("Rotation", PinType.Mat4); // We use Matrix4 for rotation to avoid gimbal lock/euler issues in nodes
        }

        public override EditorPin? Execute(LogicContext context)
        {
            var target = GetTarget(context);
            if (target == null)
            {
                context.SetCachedValue(Outputs[0], Matrix4.Identity);
                return null;
            }

            if (WorldSpace)
            {
                context.SetCachedValue(Outputs[0], target.WorldMatrix.ClearTranslation().ClearScale());
            }
            else
            {
                context.SetCachedValue(Outputs[0], target.LocalRotation);
            }
            return null;
        }
    }

    [Node("Set Rotation")]
    public class SetActorRotationNode : ActorNode
    {
        public bool WorldSpace { get; set; } = true;

        public SetActorRotationNode() : base("Set Rotation", "Sets the rotation of the actor.")
        {
            AddInput("Exec", PinType.Flow);
            AddInput("Rotation", PinType.Mat4);
            AddOutput("Done", PinType.Flow);
        }

        public override EditorPin? Execute(LogicContext context)
        {
            var target = GetTarget(context);
            if (target != null)
            {
                var rot = GetInputValue<Matrix4>(Inputs[1], context);
                if (WorldSpace)
                {
                    if (target.Parent is GraphNode parentNode)
                    {
                        var invParent = Matrix4.Invert(parentNode.WorldMatrix.ClearTranslation().ClearScale());
                        target.LocalRotation = rot * invParent;
                    }
                    else
                    {
                        target.LocalRotation = rot;
                    }
                }
                else
                {
                    target.LocalRotation = rot;
                }
            }
            return Outputs[0];
        }
    }

    [Node("Get Scale")]
    public class GetActorScaleNode : ActorNode
    {
        public bool WorldSpace { get; set; } = true;

        public GetActorScaleNode() : base("Get Scale", "Returns the scale of the actor.")
        {
            AddOutput("Scale", PinType.Vec3);
        }

        public override EditorPin? Execute(LogicContext context)
        {
            var target = GetTarget(context);
            if (target == null)
            {
                context.SetCachedValue(Outputs[0], Vector3.One);
                return null;
            }

            context.SetCachedValue(Outputs[0], WorldSpace ? target.WorldMatrix.ExtractScale() : target.LocalScale);
            return null;
        }
    }

    [Node("Set Scale")]
    public class SetActorScaleNode : ActorNode
    {
        public bool WorldSpace { get; set; } = true;

        public SetActorScaleNode() : base("Set Scale", "Sets the scale of the actor.")
        {
            AddInput("Exec", PinType.Flow);
            AddInput("Scale", PinType.Vec3);
            AddOutput("Done", PinType.Flow);
        }

        public override EditorPin? Execute(LogicContext context)
        {
            var target = GetTarget(context);
            if (target != null)
            {
                var scale = GetInputValue<Vector3>(Inputs[1], context);
                if (WorldSpace)
                {
                    if (target.Parent is GraphNode parentNode)
                    {
                        var parentScale = parentNode.WorldMatrix.ExtractScale();
                        target.LocalScale = new Vector3(scale.X / parentScale.X, scale.Y / parentScale.Y, scale.Z / parentScale.Z);
                    }
                    else
                    {
                        target.LocalScale = scale;
                    }
                }
                else
                {
                    target.LocalScale = scale;
                }
            }
            return Outputs[0];
        }
    }

    [Node("Add Actor Local Offset")]
    public class AddActorLocalOffsetNode : ActorNode
    {
        public AddActorLocalOffsetNode() : base("Add Local Offset", "Adds an offset to the actor in its local space.")
        {
            AddInput("Exec", PinType.Flow);
            AddInput("Offset", PinType.Vec3);
            AddOutput("Done", PinType.Flow);
        }

        public override EditorPin? Execute(LogicContext context)
        {
            var target = GetTarget(context);
            if (target != null)
            {
                var offset = GetInputValue<Vector3>(Inputs[1], context);
                target.Move(offset, TransformSpace.Local);
            }
            return Outputs[0];
        }
    }

    [Node("Add Actor World Offset")]
    public class AddActorWorldOffsetNode : ActorNode
    {
        public AddActorWorldOffsetNode() : base("Add World Offset", "Adds an offset to the actor in world space.")
        {
            AddInput("Exec", PinType.Flow);
            AddInput("Offset", PinType.Vec3);
            AddOutput("Done", PinType.Flow);
        }

        public override EditorPin? Execute(LogicContext context)
        {
            var target = GetTarget(context);
            if (target != null)
            {
                var offset = GetInputValue<Vector3>(Inputs[1], context);
                target.Move(offset, TransformSpace.World);
            }
            return Outputs[0];
        }
    }

    [Node("Add Actor Local Rotation")]
    public class AddActorLocalRotationNode : ActorNode
    {
        public AddActorLocalRotationNode() : base("Add Local Rotation", "Applies a rotation offset in local space.")
        {
            AddInput("Exec", PinType.Flow);
            AddInput("Rotation", PinType.Mat4);
            AddOutput("Done", PinType.Flow);
        }

        public override EditorPin? Execute(LogicContext context)
        {
            var target = GetTarget(context);
            if (target != null)
            {
                var rot = GetInputValue<Matrix4>(Inputs[1], context);
                target.LocalRotation *= rot;
            }
            return Outputs[0];
        }
    }

    [Node("Add Actor World Rotation")]
    public class AddActorWorldRotationNode : ActorNode
    {
        public AddActorWorldRotationNode() : base("Add World Rotation", "Applies a rotation offset in world space.")
        {
            AddInput("Exec", PinType.Flow);
            AddInput("Rotation", PinType.Mat4);
            AddOutput("Done", PinType.Flow);
        }

        public override EditorPin? Execute(LogicContext context)
        {
            var target = GetTarget(context);
            if (target != null)
            {
                var rot = GetInputValue<Matrix4>(Inputs[1], context);
                // To rotate in world space, we apply the rotation AFTER the world transform
                if (target.Parent is GraphNode parentNode)
                {
                    var parentRot = parentNode.WorldMatrix.ClearTranslation().ClearScale();
                    var invParentRot = parentRot.Inverted();
                    target.LocalRotation = target.LocalRotation * parentRot * rot * invParentRot;
                }
                else
                {
                    target.LocalRotation *= rot;
                }
            }
            return Outputs[0];
        }
    }

    [Node("Turn Node Local")]
    public class TurnNodeLocalNode : ActorNode
    {
        public TurnNodeLocalNode() : base("Turn Local", "Rotates the actor relative to its current rotation in local space using Euler angles.")
        {
            AddInput("Exec", PinType.Flow);
            AddInput("Rotation (Euler)", PinType.Vec3);
            AddOutput("Done", PinType.Flow);
        }

        public override EditorPin? Execute(LogicContext context)
        {
            var target = GetTarget(context);
            if (target != null)
            {
                var euler = GetInputValue<Vector3>(Inputs[2], context);
                var rot = Matrix4.CreateRotationX(MathHelper.DegreesToRadians(euler.X)) *
                          Matrix4.CreateRotationY(MathHelper.DegreesToRadians(euler.Y)) *
                          Matrix4.CreateRotationZ(MathHelper.DegreesToRadians(euler.Z));
                target.LocalRotation *= rot;
            }
            return Outputs[0];
        }
    }

    [Node("Turn Node World")]
    public class TurnNodeWorldNode : ActorNode
    {
        public TurnNodeWorldNode() : base("Turn World", "Rotates the actor in world space using Euler angles.")
        {
            AddInput("Exec", PinType.Flow);
            AddInput("Rotation (Euler)", PinType.Vec3);
            AddOutput("Done", PinType.Flow);
        }

        public override EditorPin? Execute(LogicContext context)
        {
            var target = GetTarget(context);
            if (target != null)
            {
                var euler = GetInputValue<Vector3>(Inputs[2], context);
                var rot = Matrix4.CreateRotationX(MathHelper.DegreesToRadians(euler.X)) *
                          Matrix4.CreateRotationY(MathHelper.DegreesToRadians(euler.Y)) *
                          Matrix4.CreateRotationZ(MathHelper.DegreesToRadians(euler.Z));
                
                if (target.Parent is GraphNode parentNode)
                {
                    var parentRot = parentNode.WorldMatrix.ClearTranslation().ClearScale();
                    var invParentRot = parentRot.Inverted();
                    target.LocalRotation = target.LocalRotation * parentRot * rot * invParentRot;
                }
                else
                {
                    target.LocalRotation *= rot;
                }
            }
            return Outputs[0];
        }
    }

    [Node("Move Node Local")]
    public class MoveNodeLocalNode : ActorNode
    {
        public MoveNodeLocalNode() : base("Move Local", "Moves the actor relative to its current position and rotation in local space.")
        {
            AddInput("Exec", PinType.Flow);
            AddInput("Movement", PinType.Vec3);
            AddOutput("Done", PinType.Flow);
        }

        public override EditorPin? Execute(LogicContext context)
        {
            var target = GetTarget(context);
            if (target != null)
            {
                var offset = GetInputValue<Vector3>(Inputs[2], context);
                target.Move(offset, TransformSpace.Local);
            }
            return Outputs[0];
        }
    }

    [Node("Move Node World")]
    public class MoveNodeWorldNode : ActorNode
    {
        public MoveNodeWorldNode() : base("Move World", "Moves the actor in world space.")
        {
            AddInput("Exec", PinType.Flow);
            AddInput("Movement", PinType.Vec3);
            AddOutput("Done", PinType.Flow);
        }

        public override EditorPin? Execute(LogicContext context)
        {
            var target = GetTarget(context);
            if (target != null)
            {
                var offset = GetInputValue<Vector3>(Inputs[2], context);
                target.Move(offset, TransformSpace.World);
            }
            return Outputs[0];
        }
    }

    [Node("Get Forward Vector")]
    public class GetForwardVectorNode : ActorNode
    {
        public GetForwardVectorNode() : base("Get Forward Vector")
        {
            AddOutput("Forward", PinType.Vec3);
        }

        public override EditorPin? Execute(LogicContext context)
        {
            var target = GetTarget(context);
            if (target != null)
            {
                // Forward is Z+ (column 2 of rotation matrix)
                var world = target.WorldMatrix;
                context.SetCachedValue(Outputs[0], world.Column2.Xyz.Normalized());
            }
            return null;
        }
    }

    [Node("Get Right Vector")]
    public class GetRightVectorNode : ActorNode
    {
        public GetRightVectorNode() : base("Get Right Vector")
        {
            AddOutput("Right", PinType.Vec3);
        }

        public override EditorPin? Execute(LogicContext context)
        {
            var target = GetTarget(context);
            if (target != null)
            {
                // Right is X+ (column 0 of rotation matrix)
                var world = target.WorldMatrix;
                context.SetCachedValue(Outputs[0], world.Column0.Xyz.Normalized());
            }
            return null;
        }
    }

    [Node("Get Up Vector")]
    public class GetUpVectorNode : ActorNode
    {
        public GetUpVectorNode() : base("Get Up Vector")
        {
            AddOutput("Up", PinType.Vec3);
        }

        public override EditorPin? Execute(LogicContext context)
        {
            var target = GetTarget(context);
            if (target != null)
            {
                // Up is Y+ (column 1 of rotation matrix)
                var world = target.WorldMatrix;
                context.SetCachedValue(Outputs[0], world.Column1.Xyz.Normalized());
            }
            return null;
        }
    }

    [Node("Look At")]
    public class LookAtNode : ActorNode
    {
        public LookAtNode() : base("Look At", "Orient the actor to face a target position or actor.")
        {
            AddInput("Exec", PinType.Flow);
            AddInput("Target Position", PinType.Vec3);
            AddInput("Look At Actor", PinType.GraphNode);
            AddOutput("Done", PinType.Flow);
        }

        public override EditorPin? Execute(LogicContext context)
        {
            var target = GetTarget(context);
            if (target != null)
            {
                Vector3 lookTarget;
                var otherActor = GetInputValue<GraphNode>(Inputs[2], context);
                if (otherActor != null)
                {
                    lookTarget = otherActor.WorldPosition;
                }
                else
                {
                    lookTarget = GetInputValue<Vector3>(Inputs[1], context);
                }

                Vector3 currentPos = target.WorldPosition;
                Vector3 direction = (lookTarget - currentPos);
                if (direction.LengthSquared > 0.001f)
                {
                    direction.Normalize();
                    // Matrix4.LookAt creates a view matrix (camera facing), 
                    // we want a model matrix facing. 
                    // Simplest way is to build a rotation matrix from direction.
                    // Assuming Y is up.
                    Vector3 up = Vector3.UnitY;
                    if (Math.Abs(Vector3.Dot(direction, up)) > 0.99f) up = Vector3.UnitZ;
                    
                    var rot = Matrix4.LookAt(Vector3.Zero, direction, up).Inverted().ClearTranslation();
                    
                    // Set world rotation
                    if (target.Parent is GraphNode parentNode)
                    {
                        var invParent = Matrix4.Invert(parentNode.WorldMatrix.ClearTranslation().ClearScale());
                        target.LocalRotation = rot * invParent;
                    }
                    else
                    {
                        target.LocalRotation = rot;
                    }
                }
            }
            return Outputs[0];
        }
    }

    #endregion

    #region Hierarchy Nodes

    [Node("Parent To")]
    public class ParentToNode : LogicNode
    {
        public ParentToNode() : base("Parent To", "Attach an actor to a new parent actor.")
        {
            AddInput("Exec", PinType.Flow);
            AddInput("Child", PinType.GraphNode);
            AddInput("Parent", PinType.GraphNode);
            AddInput("Preserve World Transform", PinType.Bool);
            AddOutput("Done", PinType.Flow);
        }

        public override EditorPin? Execute(LogicContext context)
        {
            var child = GetInputValue<GraphNode>(Inputs[1], context);
            var parent = GetInputValue<GraphNode>(Inputs[2], context);
            var keepWorld = GetInputValue<bool>(Inputs[3], context);

            if (child != null && parent != null && child != parent)
            {
                parent.AddChild(child, keepWorld);
            }
            return Outputs[0];
        }
    }

    [Node("Get Owner")]
    public class GetOwnerNode : ActorNode
    {
        public GetOwnerNode() : base("Get Owner", "Returns the parent actor of this actor.")
        {
            AddOutput("Owner", PinType.GraphNode);
        }

        public override EditorPin? Execute(LogicContext context)
        {
            var target = GetTarget(context);
            context.SetCachedValue(Outputs[0], target?.Parent as GraphNode);
            return null;
        }
    }

    [Node("Find Child by Name")]
    public class FindChildByNameNode : ActorNode
    {
        public FindChildByNameNode() : base("Find Child by Name", "Searches for a child actor by name.")
        {
            AddInput("Name", PinType.String);
            AddOutput("Child", PinType.GraphNode);
        }

        public override EditorPin? Execute(LogicContext context)
        {
            var target = GetTarget(context);
            var name = GetInputValue<string>(Inputs[1], context);
            if (target != null && !string.IsNullOrEmpty(name))
            {
                var child = target.Children.OfType<GraphNode>().FirstOrDefault(c => c.Name == name);
                context.SetCachedValue(Outputs[0], child);
            }
            return null;
        }
    }

    [Node("Unparent")]
    public class UnparentNode : ActorNode
    {
        public UnparentNode() : base("Unparent", "Detaches the actor from its parent and makes it a root node.")
        {
            AddInput("Exec", PinType.Flow);
            AddInput("Preserve World Transform", PinType.Bool);
            AddOutput("Done", PinType.Flow);
        }

        public override EditorPin? Execute(LogicContext context)
        {
            var target = GetTarget(context);
            var keepWorld = GetInputValue<bool>(Inputs[1], context);

            if (target != null && target.Parent is GraphNode parentNode)
            {
                if (target.Graph != null)
                {
                    parentNode.RemoveChild(target);
                    // Standard RemoveChild handles the unparenting, but doesn't necessarily add to graph roots if it was a child.
                    // Actually, if we remove from parent, we should add it to the graph roots.
                    target.Graph.AddRoot(target);
                }
            }
            return Outputs[0];
        }
    }

    #endregion

    #region Utility & Lifecycle Nodes

    [Node("Set Visibility")]
    public class SetVisibilityNode : ActorNode
    {
        public SetVisibilityNode() : base("Set Visibility", "Show or hide the actor and its components.")
        {
            AddInput("Exec", PinType.Flow);
            AddInput("Visible", PinType.Bool);
            AddOutput("Done", PinType.Flow);
        }

        public override EditorPin? Execute(LogicContext context)
        {
            var target = GetTarget(context);
            if (target != null)
            {
                target.IsActive = GetInputValue<bool>(Inputs[1], context);
            }
            return Outputs[0];
        }
    }

    [Node("Toggle Visibility")]
    public class ToggleVisibilityNode : ActorNode
    {
        public ToggleVisibilityNode() : base("Toggle Visibility", "Flips the active state of the actor.")
        {
            AddInput("Exec", PinType.Flow);
            AddOutput("Done", PinType.Flow);
        }

        public override EditorPin? Execute(LogicContext context)
        {
            var target = GetTarget(context);
            if (target != null)
            {
                target.IsActive = !target.IsActive;
            }
            return Outputs[0];
        }
    }

    [Node("Set Material Recursive")]
    public class SetMaterialRecursiveNode : ActorNode
    {
        public SetMaterialRecursiveNode() : base("Set Material Recursive", "Applies a material to this actor and all its children.")
        {
            AddInput("Exec", PinType.Flow);
            AddInput("Material Path", PinType.String);
            AddOutput("Done", PinType.Flow);
        }

        public override EditorPin? Execute(LogicContext context)
        {
            var target = GetTarget(context);
            var path = GetInputValue<string>(Inputs[1], context);
            if (target != null && !string.IsNullOrEmpty(path))
            {
                var material = Virtual3D.Core.ResourceManager.LoadMaterial(path);
                if (material != null)
                {
                    target.SetMaterial(material);
                }
            }
            return Outputs[0];
        }
    }

    [Node("Spawn Actor from Class")]
    public class SpawnActorNode : LogicNode
    {
        public SpawnActorNode() : base("Spawn Actor", "Creates a new instance of an actor class.")
        {
            AddInput("Exec", PinType.Flow);
            AddInput("Class Name", PinType.String);
            AddInput("Location", PinType.Vec3);
            AddInput("Rotation", PinType.Mat4);
            AddOutput("Done", PinType.Flow);
            AddOutput("Spawned Actor", PinType.GraphNode);
        }

        public override EditorPin? Execute(LogicContext context)
        {
            var className = GetInputValue<string>(Inputs[1], context);
            var pos = GetInputValue<Vector3>(Inputs[2], context);
            var rot = GetInputValue<Matrix4>(Inputs[3], context);

            if (!string.IsNullOrEmpty(className))
            {
                try
                {
                    // For now, search in all loaded assemblies
                    var type = AppDomain.CurrentDomain.GetAssemblies()
                        .SelectMany(a => a.GetTypes())
                        .FirstOrDefault(t => t.Name == className && typeof(GraphNode).IsAssignableFrom(t));

                    if (type != null)
                    {
                        var instance = (GraphNode)Activator.CreateInstance(type)!;
                        instance.LocalPosition = pos;
                        instance.LocalRotation = rot;

                        // Add to current graph
                        if (context.Self != null && context.Self.Graph != null)
                        {
                            context.Self.Graph.AddRoot(instance);
                        }

                        context.SetCachedValue(Outputs[1], instance);
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[SpawnActorNode] Failed to spawn {className}: {ex.Message}");
                }
            }
            return Outputs[0];
        }
    }

    [Node("Destroy Actor")]
    public class DestroyActorNode : ActorNode
    {
        public DestroyActorNode() : base("Destroy Actor", "Removes the actor from the world.")
        {
            AddInput("Exec", PinType.Flow);
            AddOutput("Done", PinType.Flow);
        }

        public override EditorPin? Execute(LogicContext context)
        {
            var target = GetTarget(context);
            if (target != null)
            {
                if (target.Parent != null)
                {
                    target.Parent.RemoveChild(target);
                }
                else if (target.Graph != null)
                {
                    target.Graph.RemoveRoot(target);
                }
                
                target.OnDestroy();
            }
            return Outputs[0];
        }
    }

    [Node("Get Distance To")]
    public class GetDistanceToNode : LogicNode
    {
        public GetDistanceToNode() : base("Get Distance To", "Calculates the distance between two actors or points.")
        {
            AddInput("A", PinType.GraphNode);
            AddInput("B", PinType.GraphNode);
            AddInput("Point A", PinType.Vec3);
            AddInput("Point B", PinType.Vec3);
            AddOutput("Distance", PinType.Float);
        }

        public override EditorPin? Execute(LogicContext context)
        {
            Vector3 posA, posB;
            
            var actorA = GetInputValue<GraphNode>(Inputs[0], context);
            posA = actorA != null ? actorA.WorldPosition : GetInputValue<Vector3>(Inputs[2], context);

            var actorB = GetInputValue<GraphNode>(Inputs[1], context);
            posB = actorB != null ? actorB.WorldPosition : GetInputValue<Vector3>(Inputs[3], context);

            context.SetCachedValue(Outputs[0], Vector3.Distance(posA, posB));
            return null;
        }
    }

    [Node("Teleport")]
    public class TeleportNode : ActorNode
    {
        public TeleportNode() : base("Teleport", "Instantly move and orient an actor in world space.")
        {
            AddInput("Exec", PinType.Flow);
            AddInput("Location", PinType.Vec3);
            AddInput("Rotation", PinType.Mat4);
            AddOutput("Done", PinType.Flow);
        }

        public override EditorPin? Execute(LogicContext context)
        {
            var target = GetTarget(context);
            if (target != null)
            {
                var loc = GetInputValue<Vector3>(Inputs[1], context);
                var rot = GetInputValue<Matrix4>(Inputs[2], context);

                // World to Local conversion
                if (target.Parent is GraphNode parentNode)
                {
                    var invParent = Matrix4.Invert(parentNode.WorldMatrix);
                    target.LocalPosition = Vector3.TransformPosition(loc, invParent);
                    target.LocalRotation = rot * invParent.ClearTranslation().ClearScale();
                }
                else
                {
                    target.LocalPosition = loc;
                    target.LocalRotation = rot;
                }
            }
            return Outputs[0];
        }
    }

    [Node("Interpolate To")]
    public class InterpolateToNode : ActorNode
    {
        public InterpolateToNode() : base("Interpolate To", "Smoothly move and rotate an actor to a target transform over time.")
        {
            AddInput("Exec", PinType.Flow);
            AddInput("Target Location", PinType.Vec3);
            AddInput("Target Rotation", PinType.Mat4);
            AddInput("Duration", PinType.Float, "1.0");
            AddOutput("On Finished", PinType.Flow);
            AddOutput("On Update", PinType.Flow); // Called every frame while interpolating
        }

        public override EditorPin? Execute(LogicContext context)
        {
            // Note: This implementation assumes the interpreter/context 
            // supports latent actions or a specialized tick-callback.
            // If not available, it might currently only set the value once.
            // In a full implementation, this should register a 'Tween' in the LogicContext.
            
            var target = GetTarget(context);
            if (target != null)
            {
                // Basic implementation: set immediately for now (MVP)
                // In a production engine, this would use a Latent Action queue.
                var loc = GetInputValue<Vector3>(Inputs[1], context);
                var rot = GetInputValue<Matrix4>(Inputs[2], context);
                
                target.LocalPosition = loc;
                target.LocalRotation = rot;
            }

            return Outputs[0];
        }
    }

    #endregion
}

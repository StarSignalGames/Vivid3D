using Virtual3D.UI;
using System;
using System.Collections.Generic;

namespace Virtual3D.Graphs
{
    [Node("World Position")]
    [NodeCategory("Constants")]
    public class WorldPositionNode : MaterialNode
    {
        public WorldPositionNode() : base("World Position", "Returns the world-space coordinates of the pixel.") { AddOutput("Pos", PinType.Vec3); }
        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }
            string varName = "vWorldPos"; // Direct fragment input
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Screen Position")]
    [NodeCategory("Constants")]
    public class ScreenPositionNode : MaterialNode
    {
        public ScreenPositionNode() : base("Screen Position", "Returns the pixel coordinates of the fragment (gl_FragCoord).") { AddOutput("Pos", PinType.Vec2); }
        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }
            string varName = $"node_screen_pos_{Math.Abs(GetHashCode())}";
            context.AddCode($"    vec2 {varName} = gl_FragCoord.xy; // Add screen size division if normalized needed");
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("View Direction")]
    [NodeCategory("Constants")]
    public class ViewDirectionNode : MaterialNode
    {
        public ViewDirectionNode() : base("View Direction", "Returns the normalized vector from the pixel to the camera.") { AddOutput("Dir", PinType.Vec3); }
        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }
            string varName = $"node_view_dir_{Math.Abs(GetHashCode())}";
            context.AddCode($"    vec3 {varName} = normalize(uCamPos - vWorldPos);");
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Surface Normal")]
    [NodeCategory("Constants")]
    public class SurfaceNormalNode : MaterialNode
    {
        public SurfaceNormalNode() : base("Surface Normal", "Returns the interpolated surface normal (vNormal).") { AddOutput("Normal", PinType.Vec3); }
        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }
            string varName = "vNormal";
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Surface Tangent")]
    [NodeCategory("Constants")]
    public class SurfaceTangentNode : MaterialNode
    {
        public SurfaceTangentNode() : base("Surface Tangent", "Returns the tangent vector of the surface.") { AddOutput("Tangent", PinType.Vec3); }
        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }
            string varName = $"node_tangent_{Math.Abs(GetHashCode())}";
            context.AddCode($"    vec3 {varName} = vTBN[0];");
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Surface Bitangent")]
    [NodeCategory("Constants")]
    public class SurfaceBitangentNode : MaterialNode
    {
        public SurfaceBitangentNode() : base("Surface Bitangent", "Returns the bitangent vector of the surface.") { AddOutput("Bitangent", PinType.Vec3); }
        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }
            string varName = $"node_bitangent_{Math.Abs(GetHashCode())}";
            context.AddCode($"    vec3 {varName} = vTBN[1];");
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Vertex Color")]
    [NodeCategory("Constants")]
    public class VertexColorNode : MaterialNode
    {
        public VertexColorNode() : base("Vertex Color", "Returns the interpolated vertex color (vColor).") { AddOutput("Color", PinType.Vec4); }
        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }
            string varName = "vColor";
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Camera Position")]
    [NodeCategory("Constants")]
    public class CameraPositionNode : MaterialNode
    {
        public CameraPositionNode() : base("Camera Position", "Returns the world-space position of the current camera.") { AddOutput("Pos", PinType.Vec3); }
        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }
            string varName = "uCamPos";
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }

    [Node("Object Position")]
    [NodeCategory("Constants")]
    public class ObjectPositionNode : MaterialNode
    {
        public ObjectPositionNode() : base("Object Position", "Returns the world-space center position of the object.") { AddOutput("Pos", PinType.Vec3); }
        public override string Compile(CompilerContext context)
        {
            if (context.IsCompiled(this)) { context.TryGetVariable(Outputs[0], out string e); return e; }
            // This uniform might not exist in pbr.frag, we should add it or use a default
            context.Uniforms.Add("uniform vec3 uObjectPos;");
            string varName = "uObjectPos";
            context.MarkCompiled(this);
            context.RegisterVariable(Outputs[0], varName);
            return varName;
        }
    }
}

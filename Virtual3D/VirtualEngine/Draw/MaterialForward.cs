using System;
using OpenTK.Mathematics;

namespace Virtual3D.Draw
{
    public enum ForwardDepthMode
    {
        Disabled,
        TestOnly,
        TestAndWrite
    }

    public enum ForwardBlendMode
    {
        Opaque,
        Alpha,
        Additive
    }

    /// <summary>
    /// Project-authored forward material rendered into scene-linear HDR after deferred lighting.
    /// ShaderStem is relative to the active project. Backends append .vert/.frag (Vulkan)
    /// or .vert.hlsl/.frag.hlsl (DX12).
    /// </summary>
    public sealed class MaterialForward : Material
    {
        private string _shaderStem;

        public string ShaderStem
        {
            get => _shaderStem;
            set => _shaderStem = NormalizeStem(value);
        }

        public Vector4 Parameter0 { get; set; }
        public Vector4 Parameter1 { get; set; }
        public Vector4 Parameter2 { get; set; }
        public Vector4 Parameter3 { get; set; }

        public ForwardDepthMode DepthMode { get; set; } = ForwardDepthMode.TestOnly;
        public ForwardBlendMode BlendMode { get; set; } = ForwardBlendMode.Opaque;
        public bool DoubleSided { get; set; }
        public bool ReceiveShadows { get; set; } = true;

        public MaterialForward(string shaderStem) : base(null)
        {
            _shaderStem = NormalizeStem(shaderStem);
            Name = "MaterialForward";
        }

        public override void Apply(Matrix4 model, Matrix4 view, Matrix4 projection, Matrix4 prevModel)
        {
            // Vulkan and DX12 consume this material from their post-lighting ECS passes.
            // The legacy OpenGL renderer intentionally has no project-shader forward path.
        }

        private static string NormalizeStem(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                throw new ArgumentException("A project-relative shader stem is required.", nameof(value));
            if (System.IO.Path.IsPathRooted(value))
                throw new ArgumentException("ShaderStem must be project-relative.", nameof(value));

            string stem = value.Replace('\\', '/').TrimStart('/');
            foreach (string suffix in new[] { ".vert.hlsl", ".frag.hlsl", ".vert", ".frag" })
                if (stem.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    stem = stem[..^suffix.Length];
            return stem;
        }
    }
}

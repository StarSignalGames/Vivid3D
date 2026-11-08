using OpenTK.Mathematics;
using OpenTK.Graphics.OpenGL4;
using System;
using Virtual3D.World;
using Virtual3D.Core;
using System.IO;
using Silk.NET.Vulkan;

namespace Virtual3D.Draw
{
    public static class ShaderRegistry
    {
        private static Shader? _pbrShader;
        private static Shader? _simpleShader;
        private static Shader? _waterShader;
        private static Shader? _deferredGeomShader;
        private static Shader? _deferredLightShader;

        private static string GetShaderPath(string name)
        {
            // Redirect legacy names to new Vulkan-compatible shaders
            if (name == "pbr.vert") name = "pbrbf.vert";
            if (name == "pbr.frag") name = "pbrbf.frag";

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string devShadersVk = VulkanShaderCompiler.SHADER_DIR;
            string devShaders = Path.Combine(Path.GetDirectoryName(devShadersVk) ?? "", "Shaders");

            (string dir, string vfsPrefix)[] searchRoots =
            {
                (Path.Combine(baseDir, "ShadersVK"), "ShadersVK"),
                (Path.Combine(baseDir, "Shaders"), "Shaders"),
                (devShadersVk, "ShadersVK"),
                (devShaders, "Shaders"),
            };

            foreach (var (dir, _) in searchRoots)
            {
                if (string.IsNullOrEmpty(dir)) continue;
                string path = Path.Combine(dir, name);
                if (File.Exists(path)) return path;
            }

            foreach (string prefix in new[] { "ShadersVK/", "Shaders/" })
            {
                string vfsPath = prefix + name;
                if (ResourceManager.EngineFileExists(vfsPath))
                    return vfsPath;
            }

            return Path.Combine(baseDir, "Shaders", name);
        }

        public static Shader DeferredGeomShader
        {
            get
            {
                if (_deferredGeomShader == null)
                {
                    _deferredGeomShader = new Shader(GetShaderPath("deferred_geom.vert"), GetShaderPath("deferred_geom.frag"));
                }
                return _deferredGeomShader;
            }
        }

        public static Shader DeferredLightShader
        {
            get
            {
                if (_deferredLightShader == null)
                {
                    _deferredLightShader = new Shader(GetShaderPath("deferred_light.vert"), GetShaderPath("deferred_light.frag"));
                }
                return _deferredLightShader;
            }
        }

        private static Shader? _lightVolumeShader;
        public static Shader LightVolumeShader
        {
            get
            {
                if (_lightVolumeShader == null)
                {
                    _lightVolumeShader = new Shader(GetShaderPath("light_volume.vert"), GetShaderPath("deferred_light.frag"));
                }
                return _lightVolumeShader;
            }
        }

        private static Shader? _clusterGenShader;
        public static Shader ClusterGenShader
        {
            get
            {
                if (_clusterGenShader == null)
                    _clusterGenShader = new Shader(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Shaders/cluster_generate.comp"));
                return _clusterGenShader;
            }
        }

        private static Shader? _clusterCullShader;
        public static Shader ClusterCullShader
        {
            get
            {
                if (_clusterCullShader == null)
                    _clusterCullShader = new Shader(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Shaders/cluster_cull.comp"));
                return _clusterCullShader;
            }
        }

        private static Shader? _deferredClusteredShader;
        public static Shader DeferredClusteredShader
        {
            get
            {
                if (_deferredClusteredShader == null)
                {
                    _deferredClusteredShader = new Shader(GetShaderPath("deferred_light.vert"), GetShaderPath("deferred_light_clustered.frag"));
                }
                return _deferredClusteredShader;
            }
        }

        public static Shader PBRShader
        {
            get
            {
                if (_pbrShader == null)
                {
                    _pbrShader = new Shader(GetShaderPath("pbrbf.vert"), GetShaderPath("pbrbf.frag"));
                }
                return _pbrShader;
            }
        }

        public static Shader Simple3DShader
        {
            get
            {
                if (_simpleShader == null)
                {
                    _simpleShader = new Shader(GetShaderPath("simple3d.vert"), GetShaderPath("simple3d.frag"));
                }
                return _simpleShader;
            }
        }

        public static Shader WaterShader
        {
            get
            {
                if (_waterShader == null)
                {
                    _waterShader = new Shader(GetShaderPath("water.vert"), GetShaderPath("water.frag"));
                }
                return _waterShader;
            }
        }

        public static void Dispose()
        {
            _pbrShader?.Dispose();
            _simpleShader?.Dispose();
            _waterShader?.Dispose();
            _pbrShader = null;
            _simpleShader = null;
            _waterShader = null;
        }
    }

    public abstract class Material
    {
        private static uint _nextMaterialId = 1;

        public Shader? Shader { get; set; }
        public string Name { get; set; } = "Material";
        public string? FilePath { get; set; }
        public bool IsPostProcess { get; set; } = false;

        public uint MaterialId { get; protected set; }
        public Pipeline Pipeline { get; protected set; }
        public PipelineLayout PipelineLayout { get; protected set; }

        public Material(Shader? shader)
        {
            Shader = shader;
            MaterialId = (uint)System.Threading.Interlocked.Increment(ref _nextMaterialId);
        }

        public abstract void Apply(Matrix4 model, Matrix4 view, Matrix4 projection, Matrix4 prevModel);
        public virtual void ApplyBase(Matrix4 view, Matrix4 projection, Vector2 currentJitter, Vector2 prevJitter) { }
        public virtual void ApplyInstance(Matrix4 model, Matrix4 prevModel) { }

        public virtual void Bind(CommandBuffer cmdBuffer) { }
    }

    public class MaterialSimple : Material
    {
        public Vector4 Color { get; set; } = Vector4.One;
        public Tex2D? DiffuseTexture { get; set; }
        public Tex2D? NormalMap { get; set; }

        public MaterialSimple(Shader? shader = null) : base(shader ?? ShaderRegistry.Simple3DShader)
        {
            Name = "MaterialSimple";
        }

        public override void ApplyBase(Matrix4 view, Matrix4 projection, Vector2 currentJitter, Vector2 prevJitter)
        {
            if (Shader == null) return;
            if (Renderer.IsShadowPass) return;

            Shader.Use();
            Shader.SetMatrix4("uView", view);
            Shader.SetMatrix4("uProjection", projection);
            Shader.SetVector4("uColor", Color);
            Shader.SetVector4("uClipPlane", Renderer.GlobalClipPlane);
            Shader.SetBool("uIsInstanced", Renderer.IsInstancedPass);

            if (DiffuseTexture != null)
            {
                DiffuseTexture.Use(TextureUnit.Texture0);
                Shader.SetInt("uDiffuseTex", 0);
                Shader.SetBool("uHasDiffuseTex", true);
            }
            else
            {
                Shader.SetBool("uHasDiffuseTex", false);
            }

            if (NormalMap != null)
            {
                NormalMap.Use(TextureUnit.Texture1);
                Shader.SetInt("uNormalMap", 1);
                Shader.SetBool("uHasNormalMap", true);
            }
            else
            {
                Shader.SetBool("uHasNormalMap", false);
            }
        }

        public override void ApplyInstance(Matrix4 model, Matrix4 prevModel)
        {
            if (Renderer.IsShadowPass)
            {
                Renderer.ShadowShader?.SetMatrix4("uModel", model);
                return;
            }
            if (Shader == null) return;
            Shader.SetMatrix4("uModel", model);
        }

        public override void Apply(Matrix4 model, Matrix4 view, Matrix4 projection, Matrix4 prevModel)
        {
            ApplyBase(view, projection, Renderer.CurrentJitter, Renderer.PrevJitter);
            ApplyInstance(model, prevModel);
        }
    }

    public class MaterialPBR : Material
    {
        public Vector4 AlbedoColor { get; set; } = Vector4.One;
        /// <summary>Dielectric default — Sketchfab/glTF missing metalness is 0.0.</summary>
        public float Metallic { get; set; } = 0.0f;
        /// <summary>Neutral mid-rough default when no roughness map is bound.</summary>
        public float Roughness { get; set; } = 0.5f;
        public float AO { get; set; } = 1.0f;

        /// <summary>
        /// Linear HDR emissive factor. Values above 1 are overdrive (e.g. 33,55,55 for neon).
        /// Color picker preserves intensity via a separate Intensity field.
        /// </summary>
        [System.ComponentModel.DisplayName("Emissive Color")]
        [System.ComponentModel.Description("Linear HDR emissive RGB. Use values above 1 for strong glow/bloom (Intensity in the color picker).")]
        [Virtual3D.UI.Range(0f, 256f)]
        public Vector3 EmissiveColor { get; set; } = Vector3.Zero;
        public bool UsePOM { get; set; } = false;
        public bool UseSelfShadows { get; set; } = false;

        /// <summary>
        /// When true, albedo alpha is blended in a forward pass after deferred lighting,
        /// the same way the material editor Transparent Path blends a graph material.
        /// When false, the mesh stays on the opaque deferred path.
        /// </summary>
        [System.ComponentModel.DisplayName("Transparent")]
        [System.ComponentModel.Description("Blend this mesh after lighting, like the material editor Transparent Path. Opacity, Albedo Color alpha, and the albedo map alpha multiply together. Static meshes.")]
        public bool Transparent { get; set; } = false;

        /// <summary>
        /// Whole-surface fade used while <see cref="Transparent"/> is on.
        /// 1 keeps the albedo alpha as authored; lower values show the scene through the tint.
        /// </summary>
        [Virtual3D.UI.Range(0f, 1f)]
        [System.ComponentModel.DisplayName("Opacity")]
        [System.ComponentModel.Description("Used when Transparent is on. 1 is a solid tint, 0 is invisible. Multiplied by Albedo Color alpha and the albedo map alpha.")]
        public float Opacity { get; set; } = 0.5f;

        /// <summary>
        /// Used when <see cref="Transparent"/> is on. Adds the surface's light to what is behind it
        /// (colour x alpha + background) instead of covering it. For glows, stars, fire and gas.
        /// </summary>
        [System.ComponentModel.DisplayName("Additive Blend")]
        [System.ComponentModel.Description("Used when Transparent is on. Adds this surface's light to what is behind it instead of covering it, for glows, stars, fire and gas.")]
        public bool AdditiveBlend { get; set; } = false;

        public Tex2D? AlbedoMap { get; set; }
        /// <summary>
        /// Original albedo/diffuse path from the source asset (Assimp), even when load failed.
        /// Used for skeletal import error messages.
        /// </summary>
        public string? ImportedAlbedoSourcePath { get; set; }
        public Tex2D? NormalMap { get; set; }
        public Tex2D? MetallicMap { get; set; }
        public Tex2D? RoughnessMap { get; set; }
        public Tex2D? AOMap { get; set; }
        public Tex2D? EmissiveMap { get; set; }
        public Tex2D? HeightMap { get; set; }
        /// <summary>Primary / atlas-0 lightmap. Prefer <see cref="LightmapMaps"/> when multi-atlas.</summary>
        public Tex2D? LightmapMap { get; set; }
        /// <summary>
        /// Per-atlas lightmaps for large meshes (BoneWeights.z = atlas index).
        /// When non-null/non-empty, <see cref="LightmapMap"/> mirrors index 0.
        /// </summary>
        public Tex2D[]? LightmapMaps { get; set; }
        public float HeightScale { get; set; } = 0.1f;
        public Matrix4[]? BoneMatrices { get; set; }
        public bool IsSkeletal { get; set; } = false;
        public bool DisableCulling { get; set; } = false;

        public MaterialPBR(Shader? shader = null) : base(shader ?? ShaderRegistry.PBRShader)
        {
            Name = "MaterialPBR";
        }

        /// <summary>
        /// glTF-style import helper: when an emissive map exists but factor was never set,
        /// use white so the map is visible. Call only at import/load — never every frame
        /// (that would fight intentional black emissive in the properties editor).
        /// </summary>
        public static void EnsureEmissiveDefaults(MaterialPBR mat)
        {
            if (mat.EmissiveMap != null && mat.EmissiveColor.LengthSquared < 0.0001f)
                mat.EmissiveColor = Vector3.One;
        }

        public override void ApplyBase(Matrix4 view, Matrix4 projection, Vector2 currentJitter, Vector2 prevJitter)
        {
            if (Renderer.IsShadowPass) return;
            Shader activeShader = Renderer.IsDeferredPass ? ShaderRegistry.DeferredGeomShader : Shader;
            if (activeShader == null) return;

            activeShader.Use();
            activeShader.SetMatrix4("uView", view);
            activeShader.SetMatrix4("uProjection", projection);
            activeShader.SetMatrix4("uPrevView", Renderer.PrevViewMatrix);
            activeShader.SetMatrix4("uPrevProjection", Renderer.PrevProjectionMatrix);
            activeShader.SetVector2("uCurrentJitter", currentJitter);
            activeShader.SetVector2("uPrevJitter", prevJitter);
            activeShader.SetVector3("uCamPos", Renderer.CameraPosition);
            activeShader.SetVector4("uClipPlane", Renderer.GlobalClipPlane);
            
            if (!Renderer.IsDeferredPass)
            {
                activeShader.SetBool("uIsAdditivePass", Renderer.IsAdditivePass);
                
                var light = Renderer.CurrentLight;
                if (light != null && light.Owner != null)
                {
                    activeShader.SetVector3("uLight.Position", light.Owner.WorldPosition);
                    activeShader.SetVector3("uLight.Color", light.Color);
                    activeShader.SetFloat("uLight.Intensity", light.Intensity);
                    activeShader.SetFloat("uLight.Range", light.Range);
                    activeShader.SetInt("uLight.Type", (int)light.Type);

                    if (light.CastShadows && light.ShadowMap != null)
                    {
                        GL.ActiveTexture(TextureUnit.Texture7);
                        GL.BindTexture(TextureTarget.TextureCubeMap, light.ShadowMap.Handle);
                        activeShader.SetInt("uShadowMap", 7);
                        activeShader.SetBool("uHasShadowMap", true);
                        activeShader.SetFloat("uShadowBias", light.ShadowBias);
                    }
                    else
                    {
                        activeShader.SetBool("uHasShadowMap", false);
                    }
                }
                else
                {
                    activeShader.SetBool("uHasShadowMap", false);
                }
            }

            activeShader.SetVector4("uAlbedoColor", AlbedoColor);
            activeShader.SetFloat("uMetallic", Metallic);
            activeShader.SetFloat("uRoughness", Roughness);
            activeShader.SetFloat("uAO", AO);
            activeShader.SetVector3("uEmissiveColor", EmissiveColor);
            activeShader.SetBool("uUsePOM", UsePOM);
            activeShader.SetBool("uIsInstanced", Renderer.IsInstancedPass); // New flag in Renderer to coordinate
            
            if (!Renderer.IsDeferredPass) activeShader.SetBool("uUseSelfShadows", UseSelfShadows);

            BindTexture(activeShader, AlbedoMap ?? GameManager.BlankWhite, 0, "uAlbedoMap", "uHasAlbedoMap");
            BindTexture(activeShader, NormalMap ?? GameManager.BlankNormal, 1, "uNormalMap", "uHasNormalMap");
            BindTexture(activeShader, MetallicMap, 2, "uMetallicMap", "uHasMetallicMap");
            BindTexture(activeShader, RoughnessMap, 3, "uRoughnessMap", "uHasRoughnessMap");
            BindTexture(activeShader, AOMap ?? GameManager.BlankWhite, 4, "uAOMap", "uHasAOMap");
            BindTexture(activeShader, EmissiveMap ?? GameManager.BlankBlack, 5, "uEmissiveMap", "uHasEmissiveMap");
            BindTexture(activeShader, HeightMap ?? GameManager.BlankBlack, 10, "uHeightMap", "uHasHeightMap");
            activeShader.SetFloat("uHeightScale", HeightScale);

            if (!Renderer.IsAdditivePass)
            {
                bool hasIBL = Renderer.IrradianceMap != null && Renderer.PrefilterMap != null && Renderer.BrdfLUT != null;
                activeShader.SetVector3("uAmbientColor", Renderer.AmbientColor);
                activeShader.SetBool("uHasEnvironmentMap", hasIBL);
                
                if (hasIBL)
                {
                    Renderer.IrradianceMap!.Use(TextureUnit.Texture6);
                    activeShader.SetInt("uIrradianceMap", 6);
                    
                    Renderer.PrefilterMap!.Use(TextureUnit.Texture8);
                    activeShader.SetInt("uPrefilterMap", 8);
                    
                    GL.ActiveTexture(TextureUnit.Texture9);
                    GL.BindTexture(TextureTarget.Texture2D, (int)Renderer.BrdfLUT!.Handle);
                    activeShader.SetInt("uBrdfLut", 9);
                    
                    activeShader.SetFloat("uEnvironmentIntensity", Renderer.EffectiveEnvironmentIntensity);
                }
            }
            else if (!Renderer.IsDeferredPass)
            {
                activeShader.SetBool("uHasEnvironmentMap", false);
            }
        }

        public override void ApplyInstance(Matrix4 model, Matrix4 prevModel)
        {
            if (Renderer.IsShadowPass)
            {
                Renderer.ShadowShader?.SetMatrix4("uModel", model);
                Renderer.ShadowShader?.SetBool("uIsSkeletal", IsSkeletal);
                if (IsSkeletal && BoneMatrices != null)
                {
                    Renderer.ShadowShader?.SetMatrix4Array("uBoneMatrices[0]", BoneMatrices);
                }
                return;
            }

            Shader activeShader = Renderer.IsDeferredPass ? ShaderRegistry.DeferredGeomShader : Shader;
            if (activeShader == null) return;
            
            activeShader.SetMatrix4("uModel", model);
            activeShader.SetMatrix4("uPrevModel", prevModel);
            activeShader.SetBool("uIsSkeletal", IsSkeletal);
            if (IsSkeletal && BoneMatrices != null)
            {
                activeShader.SetMatrix4Array("uBoneMatrices[0]", BoneMatrices);
            }
        }

        public override void Apply(Matrix4 model, Matrix4 view, Matrix4 projection, Matrix4 prevModel)
        {
            ApplyBase(view, projection, Renderer.CurrentJitter, Renderer.PrevJitter);
            ApplyInstance(model, prevModel);
        }

        private void BindTexture(Shader activeShader, Tex2D? tex, int unit, string samplerName, string boolName)
        {
            if (tex != null)
            {
                tex.Use(TextureUnit.Texture0 + unit);
                activeShader.SetInt(samplerName, unit);
                activeShader.SetBool(boolName, true);
            }
            else
            {
                activeShader.SetBool(boolName, false);
            }
        }
    }

    public class MaterialWater : Material
    {
        public Vector4 AlbedoColor { get; set; } = new Vector4(0.05f, 0.15f, 0.25f, 1.0f);
        public float Metallic { get; set; } = 0.95f;
        public float Roughness { get; set; } = 0.08f;
        public float Time { get; set; } = 0.0f;
        
        public Tex2D? NormalMap { get; set; }
        
        public Vector2 Tiling1 { get; set; } = new Vector2(6.0f, 6.0f);
        public Vector2 Tiling2 { get; set; } = new Vector2(4.0f, 4.0f);
        public Vector2 Speed1 { get; set; } = new Vector2(0.05f, 0.04f);
        public Vector2 Speed2 { get; set; } = new Vector2(-0.03f, -0.02f);
        /// <summary>World-XZ UV density (repeats per metre). Set by <see cref="World.WaterComponent"/>.</summary>
        public Vector2 WorldUvScale1 { get; set; } = new Vector2(0.06f, 0.06f);
        public Vector2 WorldUvScale2 { get; set; } = new Vector2(0.04f, 0.04f);

        // Refraction / Appearance
        public float RefractionStrength { get; set; } = 0.02f;
        public float DepthFade { get; set; } = 1.0f;
        public Vector3 AbsorptionColor { get; set; } = new Vector3(0.1f, 0.3f, 0.5f);

        public MaterialWater(Shader? shader = null) : base(shader ?? ShaderRegistry.WaterShader)
        {
            Name = "MaterialWater";
        }

        public override void ApplyBase(Matrix4 view, Matrix4 projection, Vector2 currentJitter, Vector2 prevJitter)
        {
            if (Shader == null || Renderer.IsShadowPass) return;
            Shader.Use();

            Shader.SetMatrix4("uView", view);
            Shader.SetMatrix4("uProjection", projection);
            Shader.SetMatrix4("uPrevView", Renderer.PrevViewMatrix);
            Shader.SetMatrix4("uPrevProjection", Renderer.PrevProjectionMatrix);
            Shader.SetVector3("uCamPos", Renderer.CameraPosition);
            Shader.SetFloat("uNear", Renderer.NearPlane);
            Shader.SetFloat("uFar", Renderer.FarPlane);
            Shader.SetVector4("uClipPlane", Renderer.GlobalClipPlane);

            Shader.SetVector4("uAlbedoColor", AlbedoColor);
            Shader.SetFloat("uMetallic", Metallic);
            Shader.SetFloat("uRoughness", Roughness);
            Shader.SetFloat("uTime", Time);

            Shader.SetVector2("uSpeed1", Speed1);
            Shader.SetVector2("uSpeed2", Speed2);
            Shader.SetVector2("uWorldUvScale1", WorldUvScale1);
            Shader.SetVector2("uWorldUvScale2", WorldUvScale2);
            
            Shader.SetFloat("uRefractionStrength", RefractionStrength);
            Shader.SetFloat("uDepthFade", DepthFade);
            Shader.SetVector3("uAbsorptionColor", AbsorptionColor);

            if (NormalMap != null)
            {
                NormalMap.Use(TextureUnit.Texture0);
                Shader.SetInt("uNormalMap", 0);
            }

            // Refraction Grab Pass textures
            if (Renderer.RefractionTarget != null)
            {
                GL.ActiveTexture(TextureUnit.Texture2);
                GL.BindTexture(TextureTarget.Texture2D, Renderer.RefractionTarget.Handle);
                Shader.SetInt("uRefractionMap", 2);

                GL.ActiveTexture(TextureUnit.Texture3);
                GL.BindTexture(TextureTarget.Texture2D, Renderer.RefractionTarget.DepthBufferHandle);
                Shader.SetInt("uRefractionDepthMap", 3);
            }

            if (Renderer.ReflectionTarget != null)
            {
                GL.ActiveTexture(TextureUnit.Texture4);
                GL.BindTexture(TextureTarget.Texture2D, Renderer.ReflectionTarget.Handle);
                Shader.SetInt("uReflectionMap", 4);
                Shader.SetBool("uHasReflectionMap", true);
            }
            else
            {
                Shader.SetBool("uHasReflectionMap", false);
            }

            // IBL
            bool hasIBL = Renderer.IrradianceMap != null && Renderer.PrefilterMap != null && Renderer.BrdfLUT != null;
            Shader.SetBool("uHasEnvironmentMap", hasIBL);
            if (hasIBL)
            {
                Renderer.IrradianceMap!.Use(TextureUnit.Texture6);
                Shader.SetInt("uIrradianceMap", 6);
                Renderer.PrefilterMap!.Use(TextureUnit.Texture8);
                Shader.SetInt("uPrefilterMap", 8);
                GL.ActiveTexture(TextureUnit.Texture9);
                GL.BindTexture(TextureTarget.Texture2D, (int)Renderer.BrdfLUT!.Handle);
                Shader.SetInt("uBrdfLut", 9);
                Shader.SetFloat("uEnvironmentIntensity", Renderer.EffectiveEnvironmentIntensity);
            }
            Shader.SetVector3("uAmbientColor", Renderer.AmbientColor);
            
            // Shared Light Uniforms from Renderer
            var light = Renderer.CurrentLight;
            if (light != null && light.Owner != null)
            {
                Shader.SetVector3("uLight.Position", light.Owner.WorldPosition);
                Shader.SetVector3("uLight.Color", light.Color);
                Shader.SetFloat("uLight.Intensity", light.Intensity);
                Shader.SetFloat("uLight.Range", light.Range);
                Shader.SetInt("uLight.Type", (int)light.Type);
            }
        }

        public override void ApplyInstance(Matrix4 model, Matrix4 prevModel)
        {
            if (Renderer.IsShadowPass)
            {
                Renderer.ShadowShader?.SetMatrix4("uModel", model);
                return;
            }
            if (Shader == null) return;
            Shader.SetMatrix4("uModel", model);
            Shader.SetMatrix4("uPrevModel", prevModel);
        }

        public override void Apply(Matrix4 model, Matrix4 view, Matrix4 projection, Matrix4 prevModel)
        {
            ApplyBase(view, projection, Renderer.CurrentJitter, Renderer.PrevJitter);
            ApplyInstance(model, prevModel);
        }
    }
}

using System;
using System.IO;
using StbImageSharp;
using OpenTK.Mathematics;
using Virtual3D.Draw;

namespace Virtual3D.World
{
    // -------------------------------------------------------------------------
    // TerrainLayer
    // -------------------------------------------------------------------------

    /// <summary>
    /// One material layer on the terrain. Albedo/normal/specular are tiled across
    /// the surface; the layer map controls how strongly this layer blends in at each
    /// terrain pixel (0 = invisible, 1 = full strength).
    /// </summary>
    public class TerrainLayer
    {
        /// <summary>Tiled albedo texture for this layer.</summary>
        public Tex2D? AlbedoMap  { get; set; }
        /// <summary>Tiled normal map for this layer.</summary>
        public Tex2D? NormalMap  { get; set; }
        /// <summary>Tiled specular map for this layer.</summary>
        public Tex2D? SpecularMap { get; set; }

        /// <summary>
        /// How many times the albedo/normal/specular tile across the full terrain.
        /// e.g. 4 means 4 repeats in each axis over the terrain extents.
        /// </summary>
        public float TileScale { get; set; } = 4.0f;

        /// <summary>
        /// Whether this layer slot has been configured and should participate in
        /// blending. Layer 0 is always active as the base layer.
        /// </summary>
        public bool IsActive { get; set; }

        /// <summary>CPU-side influence map, row-major [z * width + x], values 0..1.</summary>
        public float[] LayerMap { get; private set; } = Array.Empty<float>();
        public int LayerMapWidth  { get; private set; }
        public int LayerMapHeight { get; private set; }

        /// <summary>
        /// GPU texture for the layer map (R8G8B8A8Unorm, grayscale — R channel holds the influence).
        /// Updated via <see cref="UploadLayerMapTexture"/> after CPU modifications.
        /// </summary>
        public Tex2D? LayerMapTexture { get; private set; }

        // -----------------------------------------------------------------------

        /// <summary>
        /// Allocate the CPU-side layer map and mark the layer active.
        /// </summary>
        /// <param name="width">Pixels in the X direction.</param>
        /// <param name="height">Pixels in the Z direction.</param>
        /// <param name="initialValue">Starting influence value (0..1).</param>
        public void InitLayerMap(int width, int height, float initialValue = 0f)
        {
            LayerMapWidth  = width;
            LayerMapHeight = height;
            LayerMap       = new float[width * height];
            IsActive       = true;

            if (initialValue > 0f)
                Array.Fill(LayerMap, initialValue);
        }

        /// <summary>Replace the CPU layer map (used when loading a scene) and upload to GPU.</summary>
        public void SetLayerMap(float[] data, int width, int height)
        {
            if (data == null || width < 1 || height < 1)
                return;

            InitLayerMap(width, height, 0f);
            int n = Math.Min(LayerMap.Length, data.Length);
            Array.Copy(data, LayerMap, n);
            UploadLayerMapTexture();
        }

        /// <summary>
        /// Push the current CPU <see cref="LayerMap"/> to the GPU texture.
        /// Creates the texture on the first call; refreshes pending pixels when the GPU
        /// image does not exist yet; does an in-place update only when a live texture exists.
        /// </summary>
        public void UploadLayerMapTexture()
        {
            byte[] bytes = LayerMapToBytes();
            if (LayerMapTexture == null)
            {
                var tex = new Tex2D { GenerateMipmaps = false };
                tex.SetLoadingData(LayerMapWidth, LayerMapHeight, bytes);
                LayerMapTexture = tex;
                return;
            }

            // GetOrImportTexture may assign a WRAPPER VulkanTexture (IsWrapper=true)
            // whose UpdateData is a no-op. Clear it so we can stage real pixels.
            if (LayerMapTexture.VulkanTexture?.IsWrapper == true)
                LayerMapTexture.VulkanTexture = null;

            // No live GPU image yet — keep pixels pending. Eager Tex2D.Update → VulkanTexture
            // ctor does a one-shot QueueSubmit and is unsafe during background scene deserialize
            // (races the present thread → ErrorDeviceLost). Bake / ProcessPendingTextureImports
            // uploads on the main thread later.
            if (LayerMapTexture.VulkanTexture == null)
            {
                LayerMapTexture.SetLoadingData(LayerMapWidth, LayerMapHeight, bytes);
                return;
            }

            LayerMapTexture.Update(bytes);
        }

        /// <summary>
        /// Uploads only the dirty sub-rectangle <c>[x, x+w) × [y, y+h)</c> of the
        /// layer map to the GPU.  Falls back to a full <see cref="UploadLayerMapTexture"/>
        /// when the <see cref="Tex2D"/> is not yet initialised or still holds a wrapper.
        /// </summary>
        public void UploadLayerMapRegion(int x, int y, int w, int h)
        {
            // Clamp to valid range.
            x = Math.Max(0, x);
            y = Math.Max(0, y);
            w = Math.Min(LayerMapWidth  - x, w);
            h = Math.Min(LayerMapHeight - y, h);
            if (w <= 0 || h <= 0) return;

            // If the Tex2D doesn't exist yet, or if its VulkanTexture is still a
            // wrapper / null, we must do a full upload to create a real GPU texture first.
            if (LayerMapTexture == null
                || LayerMapTexture.VulkanTexture == null
                || LayerMapTexture.VulkanTexture.IsWrapper)
            {
                UploadLayerMapTexture();
                return;
            }

            byte[] subData = LayerMapToBytesRegion(x, y, w, h);
            LayerMapTexture.UpdateSubRegion(x, y, w, h, subData);
        }

        private byte[] LayerMapToBytesRegion(int x, int y, int w, int h)
        {
            byte[] bytes = new byte[w * h * 4];
            int dst = 0;
            for (int row = y; row < y + h; row++)
            {
                int rowBase = row * LayerMapWidth;
                for (int col = x; col < x + w; col++)
                {
                    byte v = (byte)(Math.Clamp(LayerMap[rowBase + col], 0f, 1f) * 255f);
                    bytes[dst]     = v;
                    bytes[dst + 1] = v;
                    bytes[dst + 2] = v;
                    bytes[dst + 3] = 255;
                    dst += 4;
                }
            }
            return bytes;
        }

        // -----------------------------------------------------------------------
        // Default albedo

        /// <summary>
        /// Generates a placeholder grid albedo texture for layer 0, similar to Unreal Engine's
        /// default terrain appearance before real textures are assigned.
        /// <para>The texture tiles a muted olive-green base with a 1-pixel darker grid.</para>
        /// </summary>
        /// <param name="size">Texture resolution (square). Default 1024.</param>
        /// <param name="cellSize">Texel size of each grid cell (1px seams). Default 64.</param>
        public static Tex2D GenerateDefaultGridAlbedo(int size = 1024, int cellSize = 64)
        {
            // Base: warm olive-gray (matches Unreal's "unset terrain" look)
            const byte baseR = 138, baseG = 148, baseB = 112;
            // Grid lines: slightly darker
            const byte lineR = 98,  lineG = 105, lineB = 80;

            var pixels = new byte[size * size * 4];
            for (int y = 0; y < size; y++)
            {
                bool onRow = (y % cellSize == 0);
                for (int x = 0; x < size; x++)
                {
                    bool onLine = onRow || (x % cellSize == 0);
                    int i = (y * size + x) * 4;
                    pixels[i]     = onLine ? lineR : baseR;
                    pixels[i + 1] = onLine ? lineG : baseG;
                    pixels[i + 2] = onLine ? lineB : baseB;
                    pixels[i + 3] = 255;
                }
            }
            return CreateCpuTexture(size, size, pixels);
        }

        private static Tex2D? _sharedWhiteTexture;

        /// <summary>Shared 16×16 white RGBA texture used as the default albedo and specular for un-painted layers.</summary>
        public static Tex2D GetDefaultWhiteTexture()
        {
            if (_sharedWhiteTexture == null)
            {
                byte[] pixels = new byte[16 * 16 * 4];
                for (int i = 0; i < pixels.Length; i++) pixels[i] = 255;
                _sharedWhiteTexture = CreateCpuTexture(16, 16, pixels);
                _sharedWhiteTexture.GenerateMipmaps = false;
            }
            return _sharedWhiteTexture;
        }

        private static Tex2D? _sharedFlatNormal;

        /// <summary>Shared 32×32 flat normal map (128, 128, 255) used until a layer gets a custom normal.</summary>
        public static Tex2D GetDefaultFlatNormal()
        {
            if (_sharedFlatNormal == null)
                _sharedFlatNormal = GenerateDefaultFlatNormal();
            return _sharedFlatNormal;
        }

        /// <summary>Creates a flat tangent-space normal texture (points +Z → RGB 128,128,255).</summary>
        public static Tex2D GenerateDefaultFlatNormal(int size = 32)
        {
            byte[] pixels = new byte[size * size * 4];
            for (int i = 0; i < pixels.Length; i += 4)
            {
                pixels[i]     = 128;
                pixels[i + 1] = 128;
                pixels[i + 2] = 255;
                pixels[i + 3] = 255;
            }
            return CreateCpuTexture(size, size, pixels);
        }

        private static Tex2D CreateCpuTexture(int width, int height, byte[] pixels, bool mipmaps = false)
        {
            var tex = new Tex2D { GenerateMipmaps = mipmaps };
            tex.SetLoadingData(width, height, pixels);
            return tex;
        }

        // -----------------------------------------------------------------------
        // Helpers

        private byte[] LayerMapToBytes()
        {
            int n = LayerMapWidth * LayerMapHeight;
            byte[] bytes = new byte[n * 4]; // RGBA8
            for (int i = 0; i < n; i++)
            {
                byte v = (byte)(Math.Clamp(LayerMap[i], 0f, 1f) * 255f);
                int b = i * 4;
                bytes[b]     = v; // R
                bytes[b + 1] = v; // G (mirror for convenience)
                bytes[b + 2] = v; // B
                bytes[b + 3] = 255; // A
            }
            return bytes;
        }
    }

    // -------------------------------------------------------------------------
    // TerrainData
    // -------------------------------------------------------------------------

    /// <summary>
    /// A height-field terrain node with up to <see cref="MaxLayers"/> blended
    /// material layers.
    ///
    /// <para>The heightmap is stored CPU-side as a float array (row-major,
    /// values 0..1); world heights are obtained by multiplying by
    /// <see cref="HeightScale"/>.</para>
    ///
    /// <para>Each layer owns a <em>layer map</em> of the same resolution as the
    /// heightmap. A layer-map value of 1 means the layer's textures are drawn at
    /// full strength at that pixel; 0 means invisible.</para>
    ///
    /// <para>After calling <see cref="Sculpt"/> or <see cref="Paint"/> you should
    /// call <c>gameRenderer.Bake(graph)</c> (or <c>SyncFromGraph</c>) to upload
    /// the regenerated mesh / updated layer-map textures to the GPU.</para>
    /// </summary>
    public class TerrainData : GraphNode
    {
        public const int MaxLayers = 6;
        /// <summary>Resolution of every layer-map texture, fixed at 4K regardless of heightmap size.</summary>
        public const int LayerMapResolution = 4096;

        // -----------------------------------------------------------------------
        // Configuration (read-only after construction)

        /// <summary>Number of vertices in X.</summary>
        public int HeightmapWidth  { get; }
        /// <summary>Number of vertices in Z.</summary>
        public int HeightmapHeight { get; }
        /// <summary>World-space extent in X.</summary>
        public float WorldWidth  { get; }
        /// <summary>World-space extent in Z.</summary>
        public float WorldDepth  { get; }
        /// <summary>Multiplier applied to the 0..1 heightmap values to get world-space Y.</summary>
        public float HeightScale { get; set; } = 50.0f;

        /// <summary>
        /// Local-space position that the terrain is centred on.
        /// Defaults to <see cref="Vector3.Zero"/> so that the terrain is centred on its node
        /// origin and world origin (0,0,0) sits in the middle of a terrain placed at
        /// <c>LocalPosition = Vector3.Zero</c>.
        /// </summary>
        public Vector3 CentrePosition { get; }

        // -----------------------------------------------------------------------
        // Data

        /// <summary>
        /// CPU heightmap, row-major: index = <c>z * HeightmapWidth + x</c>.
        /// Values are in [0, 1]; multiply by <see cref="HeightScale"/> for world Y.
        /// </summary>
        public float[] Heightmap { get; }

        /// <summary>
        /// The six material layers. Layer 0 is the base (initialised to full
        /// coverage); layers 1-5 start empty.
        /// </summary>
        public TerrainLayer[] Layers { get; } = new TerrainLayer[MaxLayers];

        // -----------------------------------------------------------------------
        // Internal

        private readonly StaticMeshComponent _meshComp;

        // -----------------------------------------------------------------------
        // Construction

        /// <param name="heightmapWidth">Vertex count in X (e.g. 129 for 128 quads).</param>
        /// <param name="heightmapHeight">Vertex count in Z.</param>
        /// <param name="worldWidth">World-space size in X.</param>
        /// <param name="worldDepth">World-space size in Z.</param>
        /// <param name="centrePosition">
        /// Local-space point around which the mesh is centred.  Pass <see cref="Vector3.Zero"/>
        /// (the default) to centre the terrain on its own node origin so that world-space
        /// (0,0,0) lands in the middle when the node is placed at the scene origin.
        /// </param>
        public TerrainData(int heightmapWidth = 129, int heightmapHeight = 129,
                           float worldWidth = 100f, float worldDepth = 100f,
                           Vector3 centrePosition = default)
        {
            Name           = "Terrain";
            HeightmapWidth  = heightmapWidth;
            HeightmapHeight = heightmapHeight;
            WorldWidth      = worldWidth;
            WorldDepth      = worldDepth;
            CentrePosition  = centrePosition;
            Heightmap       = new float[heightmapWidth * heightmapHeight];
            PhysicsType     = PhysicsType.Terrain;
            IsStatic        = true;

            for (int i = 0; i < MaxLayers; i++)
            {
                Layers[i] = new TerrainLayer();
                Layers[i].InitLayerMap(LayerMapResolution, LayerMapResolution,
                    initialValue: i == 0 ? 1.0f : 0.0f);
            }
            Layers[0].IsActive  = true;
            // Layer 0 gets a procedural grid placeholder so the terrain is immediately visible.
            Layers[0].AlbedoMap = TerrainLayer.GenerateDefaultGridAlbedo();
            Layers[0].TileScale = 128f;

            // Layers 1-5 start with plain white so painted areas are visible immediately.
            var defaultWhite = TerrainLayer.GetDefaultWhiteTexture();
            for (int i = 1; i < MaxLayers; i++)
                Layers[i].AlbedoMap = defaultWhite;

            // All layers get a default flat normal and white specular.
            var defaultNormal   = TerrainLayer.GetDefaultFlatNormal();
            var defaultSpecular = defaultWhite;
            for (int i = 0; i < MaxLayers; i++)
            {
                Layers[i].NormalMap   = defaultNormal;
                Layers[i].SpecularMap = defaultSpecular;
            }

            // CPU layer maps; GPU upload is deferred to GameRenderer.Bake().
            for (int i = 0; i < MaxLayers; i++)
                Layers[i].UploadLayerMapTexture();

            // Sync layer 0 grid into the dedicated terrain material used by the terrain G-buffer pass.
            _meshComp = new StaticMeshComponent { Material = new MaterialTerrain(this) };
            RegenerateMesh();
            AddComponent(_meshComp);
        }

        // -----------------------------------------------------------------------
        // Public accessors

        /// <summary>The mesh component that holds the current heightmap geometry.</summary>
        public StaticMeshComponent MeshComponent => _meshComp;

        /// <summary>
        /// No-op for the dedicated terrain pass — albedo is read from <see cref="Layers"/> each frame.
        /// Kept for callers that update a layer albedo at runtime.
        /// </summary>
        public void SyncLayerAlbedoToMaterial(int layerIndex = 0)
        {
            _ = layerIndex;
        }

        // -----------------------------------------------------------------------
        // Sculpt

        /// <summary>
        /// Raise (positive strength) or lower (negative strength) the terrain
        /// around (<paramref name="worldX"/>, <paramref name="worldZ"/>).
        /// Automatically regenerates the mesh and marks the node dirty.
        /// </summary>
        /// <param name="worldX">World-space X position of the brush centre.</param>
        /// <param name="worldZ">World-space Z position of the brush centre.</param>
        /// <param name="strength">Change applied at the brush centre per call (positive = raise, negative = lower).</param>
        /// <param name="radius">World-space radius of the brush.</param>
        public void Sculpt(float worldX, float worldZ, float strength, float radius)
        {
            if (radius <= 0f) return;

            // Map world centre to heightmap space
            float cx = WorldToHeightmapX(worldX);
            float cz = WorldToHeightmapZ(worldZ);

            // How many heightmap cells fit in `radius`?
            float cellX = (HeightmapWidth  - 1) / WorldWidth;
            float cellZ = (HeightmapHeight - 1) / WorldDepth;
            int   rx    = (int)Math.Ceiling(radius * cellX) + 1;
            int   rz    = (int)Math.Ceiling(radius * cellZ) + 1;

            int   ix0   = Math.Max(0, (int)cx - rx);
            int   ix1   = Math.Min(HeightmapWidth  - 1, (int)cx + rx);
            int   iz0   = Math.Max(0, (int)cz - rz);
            int   iz1   = Math.Min(HeightmapHeight - 1, (int)cz + rz);

            float localEdgeX = LocalPosition.X + CentrePosition.X - WorldWidth  * 0.5f;
            float localEdgeZ = LocalPosition.Z + CentrePosition.Z - WorldDepth  * 0.5f;

            for (int z = iz0; z <= iz1; z++)
            {
                for (int x = ix0; x <= ix1; x++)
                {
                    // Convert heightmap index back to world space for distance test
                    float wx   = localEdgeX + x / cellX;
                    float wz   = localEdgeZ + z / cellZ;
                    float dist = MathF.Sqrt((wx - worldX) * (wx - worldX) + (wz - worldZ) * (wz - worldZ));
                    if (dist >= radius) continue;

                    float t       = dist / radius;
                    float falloff = 1f - t * t * (3f - 2f * t); // smooth-step
                    Heightmap[z * HeightmapWidth + x] =
                        Math.Clamp(Heightmap[z * HeightmapWidth + x] + strength * falloff, 0f, 1f);
                }
            }

            RegenerateMesh();
            MarkDirty();
        }

        // -----------------------------------------------------------------------
        // Paint

        /// <summary>
        /// Paint <paramref name="layerIndex"/> onto the terrain, increasing its
        /// layer-map influence within <paramref name="radius"/> and reducing all
        /// other active layers by the same amount.
        /// Automatically uploads updated layer-map textures to the GPU.
        /// </summary>
        /// <param name="worldX">World-space X position of the brush centre.</param>
        /// <param name="worldZ">World-space Z position of the brush centre.</param>
        /// <param name="layerIndex">Which layer to paint (0 .. MaxLayers-1).</param>
        /// <param name="strength">Amount added to the active layer at the brush centre per call.</param>
        /// <param name="radius">World-space radius of the brush.</param>
        public void Paint(float worldX, float worldZ, int layerIndex, float strength, float radius)
        {
            if (radius <= 0f) return;
            if (layerIndex < 0 || layerIndex >= MaxLayers) return;

            Layers[layerIndex].IsActive = true;

            // Use layer-map dimensions (may differ from heightmap dimensions).
            int   lmW      = Layers[layerIndex].LayerMapWidth;
            int   lmH      = Layers[layerIndex].LayerMapHeight;
            float lmCellX  = (lmW - 1) / WorldWidth;
            float lmCellZ  = (lmH - 1) / WorldDepth;

            float localEdgeXp = LocalPosition.X + CentrePosition.X - WorldWidth  * 0.5f;
            float localEdgeZp = LocalPosition.Z + CentrePosition.Z - WorldDepth  * 0.5f;

            // Centre in layer-map space
            float cx = (worldX - localEdgeXp) * lmCellX;
            float cz = (worldZ - localEdgeZp) * lmCellZ;

            int rx  = (int)Math.Ceiling(radius * lmCellX) + 1;
            int rz  = (int)Math.Ceiling(radius * lmCellZ) + 1;
            int ix0 = Math.Max(0, (int)cx - rx);
            int ix1 = Math.Min(lmW - 1, (int)cx + rx);
            int iz0 = Math.Max(0, (int)cz - rz);
            int iz1 = Math.Min(lmH - 1, (int)cz + rz);

            bool[] layerDirty = new bool[MaxLayers];

            for (int z = iz0; z <= iz1; z++)
            {
                for (int x = ix0; x <= ix1; x++)
                {
                    float wx   = localEdgeXp + x / lmCellX;
                    float wz   = localEdgeZp + z / lmCellZ;
                    float dist = MathF.Sqrt((wx - worldX) * (wx - worldX) + (wz - worldZ) * (wz - worldZ));
                    if (dist >= radius) continue;

                    float t       = dist / radius;
                    float falloff = 1f - t * t * (3f - 2f * t);
                    float delta   = strength * falloff;

                    int idx = z * lmW + x;

                    Layers[layerIndex].LayerMap[idx] =
                        Math.Clamp(Layers[layerIndex].LayerMap[idx] + delta, 0f, 1f);
                    layerDirty[layerIndex] = true;

                    for (int i = 0; i < MaxLayers; i++)
                    {
                        if (i == layerIndex || !Layers[i].IsActive) continue;
                        // Other layers may have a different lmW — use their own width
                        int otherLmW = Layers[i].LayerMapWidth;
                        int otherIdx = z * otherLmW + x;
                        if (otherIdx >= 0 && otherIdx < Layers[i].LayerMap.Length)
                        {
                            Layers[i].LayerMap[otherIdx] =
                                Math.Clamp(Layers[i].LayerMap[otherIdx] - delta, 0f, 1f);
                            layerDirty[i] = true;
                        }
                    }
                }
            }

            // Upload only the dirty sub-rectangle of each modified layer map.
            for (int i = 0; i < MaxLayers; i++)
            {
                if (layerDirty[i])
                    Layers[i].UploadLayerMapRegion(ix0, iz0, ix1 - ix0 + 1, iz1 - iz0 + 1);
            }
        }

        // -----------------------------------------------------------------------
        // Layer map texture upload

        /// <summary>
        /// Force all active layer-map textures to be uploaded to the GPU.
        /// Call once after construction if you want layer maps available for
        /// the shader before the first Paint operation.
        /// </summary>
        public void UploadAllLayerMaps()
        {
            for (int i = 0; i < MaxLayers; i++)
            {
                if (Layers[i].IsActive && Layers[i].LayerMap.Length > 0)
                    Layers[i].UploadLayerMapTexture();
            }
        }

        // -----------------------------------------------------------------------
        // Public mesh / data operations

        /// <summary>
        /// Reload the mesh from the current <see cref="Heightmap"/> and mark the node dirty.
        /// Call after bulk-editing <see cref="Heightmap"/> directly.
        /// </summary>
        public void RebuildMesh()
        {
            RegenerateMesh();
            MarkDirty();
        }

        /// <summary>
        /// Copy a saved heightmap into this terrain. Same resolution copies directly;
        /// a different size is bilinear-resampled.
        /// </summary>
        public void ReplaceHeightmap(float[] data, int srcWidth, int srcHeight)
        {
            if (data == null || srcWidth < 1 || srcHeight < 1)
                return;

            if (srcWidth == HeightmapWidth && srcHeight == HeightmapHeight && data.Length >= Heightmap.Length)
            {
                Array.Copy(data, Heightmap, Heightmap.Length);
                RebuildMesh();
                return;
            }

            LoadHeightmapData(data, srcWidth, srcHeight, smooth: false);
        }

        /// <summary>
        /// Fill the heightmap by resampling a source float array (values 0..1)
        /// that covers a different resolution.  Regenerates the mesh and marks the node dirty.
        /// </summary>
        /// <param name="srcData">Source heightmap, row-major float[srcWidth * srcHeight], values 0..1.</param>
        /// <param name="srcWidth">Column count of the source data.</param>
        /// <param name="srcHeight">Row count of the source data.</param>
        /// <param name="quality">Mesh quality preset — controls smoothing strength when <paramref name="smooth"/> is true.</param>
        /// <param name="smooth">
        /// When true, resamples using quality-tiered filtering (bicubic + blur passes) so height
        /// transitions are smooth regardless of source image resolution.
        /// </param>
        public void LoadHeightmapData(float[] srcData, int srcWidth, int srcHeight,
            TerrainHeightmapQuality quality, bool smooth)
        {
            if (srcData == null || srcWidth < 1 || srcHeight < 1) return;

            var profile = smooth
                ? TerrainHeightmapSettings.GetSmoothProfile(quality)
                : TerrainHeightmapSettings.GetSmoothProfile(TerrainHeightmapQuality.Low, enabled: false);

            float[] sampleData = srcData;
            float[]? filteredSource = null;
            int gridMax = Math.Max(HeightmapWidth, HeightmapHeight);
            int srcMax = Math.Max(srcWidth, srcHeight);

            if (profile.SourcePrefilterPasses > 0 && srcMax > gridMax)
            {
                filteredSource = (float[])srcData.Clone();
                for (int pass = 0; pass < profile.SourcePrefilterPasses; pass++)
                    GaussianSmoothHeightmap(filteredSource, srcWidth, srcHeight);
                sampleData = filteredSource;
            }

            for (int z = 0; z < HeightmapHeight; z++)
            {
                for (int x = 0; x < HeightmapWidth; x++)
                {
                    float u = (float)x / (HeightmapWidth  - 1) * (srcWidth  - 1);
                    float v = (float)z / (HeightmapHeight - 1) * (srcHeight - 1);

                    Heightmap[z * HeightmapWidth + x] = profile.UseBicubic
                        ? SampleHeightmapBicubic(sampleData, srcWidth, srcHeight, u, v)
                        : SampleHeightmapBilinear(sampleData, srcWidth, srcHeight, u, v);
                }
            }

            for (int pass = 0; pass < profile.DestinationBlurPasses; pass++)
                GaussianSmoothHeightmap(Heightmap, HeightmapWidth, HeightmapHeight);

            RegenerateMesh();
            MarkDirty();
        }

        /// <inheritdoc cref="LoadHeightmapData(float[], int, int, TerrainHeightmapQuality, bool)"/>
        public void LoadHeightmapData(float[] srcData, int srcWidth, int srcHeight, bool smooth = false) =>
            LoadHeightmapData(srcData, srcWidth, srcHeight, TerrainHeightmapQuality.Mid, smooth);

        /// <summary>
        /// Height samples for Jolt <c>HeightFieldShape</c> in this node's local space:
        /// <c>offset + scale * (x, samples[z * n + x], z)</c>, matching the render mesh.
        /// Sample count is square and even (Jolt block-size requirement).
        /// </summary>
        public float[] CreatePhysicsHeightField(out int sampleCount, out Vector3 localOffset, out Vector3 localScale)
        {
            sampleCount = ChoosePhysicsSampleCount(HeightmapWidth, HeightmapHeight);
            localOffset = new Vector3(
                CentrePosition.X - WorldWidth * 0.5f,
                CentrePosition.Y,
                CentrePosition.Z - WorldDepth * 0.5f);

            float denom = Math.Max(1, sampleCount - 1);
            localScale = new Vector3(
                WorldWidth / denom,
                HeightScale,
                WorldDepth / denom);

            var samples = new float[sampleCount * sampleCount];
            if (sampleCount == HeightmapWidth && sampleCount == HeightmapHeight)
            {
                Array.Copy(Heightmap, samples, samples.Length);
                return samples;
            }

            for (int z = 0; z < sampleCount; z++)
            {
                float v = (float)z / denom * (HeightmapHeight - 1);
                for (int x = 0; x < sampleCount; x++)
                {
                    float u = (float)x / denom * (HeightmapWidth - 1);
                    samples[z * sampleCount + x] = SampleHeightmapBilinear(Heightmap, HeightmapWidth, HeightmapHeight, u, v);
                }
            }
            return samples;
        }

        /// <summary>
        /// Jolt requires a square grid; sampleCount / blockSize (2) must be an integer ≥ 2.
        /// </summary>
        private static int ChoosePhysicsSampleCount(int width, int height)
        {
            int n = Math.Max(Math.Max(width, height), 4);
            if ((n & 1) != 0)
                n++;
            return n;
        }

        private static float SampleHeightmapBilinear(float[] src, int srcWidth, int srcHeight, float u, float v)
        {
            int x0 = Math.Clamp((int)u,       0, srcWidth  - 1);
            int x1 = Math.Clamp((int)u + 1,   0, srcWidth  - 1);
            int z0 = Math.Clamp((int)v,       0, srcHeight - 1);
            int z1 = Math.Clamp((int)v + 1,   0, srcHeight - 1);

            float fu = u - (int)u;
            float fv = v - (int)v;

            float h00 = src[z0 * srcWidth + x0];
            float h10 = src[z0 * srcWidth + x1];
            float h01 = src[z1 * srcWidth + x0];
            float h11 = src[z1 * srcWidth + x1];

            return h00 * (1f - fu) * (1f - fv)
                 + h10 *       fu  * (1f - fv)
                 + h01 * (1f - fu) *       fv
                 + h11 *       fu  *       fv;
        }

        private static float SampleHeightmapBicubic(float[] src, int srcWidth, int srcHeight, float u, float v)
        {
            int ix = (int)MathF.Floor(u);
            int iy = (int)MathF.Floor(v);
            float fx = u - ix;
            float fy = v - iy;

            Span<float> cols = stackalloc float[4];
            for (int j = -1; j <= 2; j++)
            {
                cols[j + 1] = CatmullRom(
                    GetHeightmapSample(src, srcWidth, srcHeight, ix - 1, iy + j),
                    GetHeightmapSample(src, srcWidth, srcHeight, ix,     iy + j),
                    GetHeightmapSample(src, srcWidth, srcHeight, ix + 1, iy + j),
                    GetHeightmapSample(src, srcWidth, srcHeight, ix + 2, iy + j),
                    fx);
            }

            return CatmullRom(cols[0], cols[1], cols[2], cols[3], fy);
        }

        private static float GetHeightmapSample(float[] src, int width, int height, int x, int y)
        {
            x = Math.Clamp(x, 0, width - 1);
            y = Math.Clamp(y, 0, height - 1);
            return src[y * width + x];
        }

        private static float CatmullRom(float p0, float p1, float p2, float p3, float t)
        {
            float t2 = t * t;
            float t3 = t2 * t;
            return 0.5f * ((2f * p1) +
                           (-p0 + p2) * t +
                           (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 +
                           (-p0 + 3f * p1 - 3f * p2 + p3) * t3);
        }

        private static void GaussianSmoothHeightmap(float[] heightmap, int width, int height)
        {
            var temp = new float[heightmap.Length];
            ReadOnlySpan<float> kernel = stackalloc float[] { 0.25f, 0.5f, 0.25f };

            // Horizontal pass
            for (int z = 0; z < height; z++)
            {
                for (int x = 0; x < width; x++)
                {
                    float sum = 0f;
                    for (int k = -1; k <= 1; k++)
                        sum += GetHeightmapSample(heightmap, width, height, x + k, z) * kernel[k + 1];
                    temp[z * width + x] = sum;
                }
            }

            // Vertical pass
            for (int z = 0; z < height; z++)
            {
                for (int x = 0; x < width; x++)
                {
                    float sum = 0f;
                    for (int k = -1; k <= 1; k++)
                        sum += GetHeightmapSample(temp, width, height, x, z + k) * kernel[k + 1];
                    heightmap[z * width + x] = sum;
                }
            }
        }

        /// <summary>Triangle count for a regular grid heightmap mesh.</summary>
        public static int ComputeTriangleCount(int heightmapWidth, int heightmapHeight) =>
            2 * Math.Max(0, heightmapWidth - 1) * Math.Max(0, heightmapHeight - 1);

        /// <summary>
        /// Fills the heightmap from a noise function and regenerates the mesh.
        /// </summary>
        public void ApplyNoise(TerrainNoiseSettings settings)
        {
            TerrainNoise.FillHeightmap(Heightmap, HeightmapWidth, HeightmapHeight,
                                       WorldWidth, WorldDepth, settings);
            RegenerateMesh();
            MarkDirty();
        }

        // -----------------------------------------------------------------------
        // Static file / preview helpers

        /// <summary>Mesh quality presets used when importing heightmap terrain.</summary>
        public enum TerrainHeightmapQuality
        {
            Low,
            Mid,
            High,
            Ultra
        }

        /// <summary>Target triangle budgets and grid resolution helpers for heightmap import.</summary>
        public static class TerrainHeightmapSettings
        {
            /// <summary>Filtering applied when importing a heightmap with smoothing enabled.</summary>
            public readonly struct SmoothProfile
            {
                public bool UseBicubic { get; init; }
                /// <summary>Gaussian blur passes on the destination heightmap after resampling.</summary>
                public int DestinationBlurPasses { get; init; }
                /// <summary>Gaussian blur passes on the source image before downsampling.</summary>
                public int SourcePrefilterPasses { get; init; }
            }

            /// <summary>Target rendered triangle count for each quality preset.</summary>
            public static int TargetTriangleCount(TerrainHeightmapQuality quality) => quality switch
            {
                TerrainHeightmapQuality.Low   => 8_192,
                TerrainHeightmapQuality.Mid   => 32_768,
                TerrainHeightmapQuality.High  => 131_072,
                TerrainHeightmapQuality.Ultra => 524_288,
                _ => 32_768
            };

            /// <summary>Heightmap grid resolution (vertices per axis) for a triangle budget.</summary>
            public static int GridResolution(TerrainHeightmapQuality quality) =>
                GridResolutionFromTargetTris(TargetTriangleCount(quality));

            public static int GridResolutionFromTargetTris(int targetTris)
            {
                int quads = Math.Max(1, targetTris / 2);
                int edge = (int)MathF.Floor(MathF.Sqrt(quads)) + 1;
                return Math.Clamp(edge, 3, 2049);
            }

            /// <summary>Smoothing strength for a quality preset. Works at any source resolution.</summary>
            public static SmoothProfile GetSmoothProfile(TerrainHeightmapQuality quality, bool enabled = true)
            {
                if (!enabled)
                    return new SmoothProfile();

                return quality switch
                {
                    // Low: bilinear only — not enough tris for heavy filtering.
                    TerrainHeightmapQuality.Low => new SmoothProfile
                    {
                        UseBicubic = false,
                        DestinationBlurPasses = 0,
                        SourcePrefilterPasses = 0
                    },
                    TerrainHeightmapQuality.Mid => new SmoothProfile
                    {
                        UseBicubic = true,
                        DestinationBlurPasses = 1,
                        SourcePrefilterPasses = 1
                    },
                    TerrainHeightmapQuality.High => new SmoothProfile
                    {
                        UseBicubic = true,
                        DestinationBlurPasses = 2,
                        SourcePrefilterPasses = 2
                    },
                    TerrainHeightmapQuality.Ultra => new SmoothProfile
                    {
                        UseBicubic = true,
                        DestinationBlurPasses = 3,
                        SourcePrefilterPasses = 3
                    },
                    _ => new SmoothProfile { UseBicubic = true, DestinationBlurPasses = 1, SourcePrefilterPasses = 1 }
                };
            }

            public static string SmoothDescription(TerrainHeightmapQuality quality) => quality switch
            {
                TerrainHeightmapQuality.Low   => "smooth (light)",
                TerrainHeightmapQuality.Mid   => "smooth",
                TerrainHeightmapQuality.High  => "smooth (high)",
                TerrainHeightmapQuality.Ultra => "smooth (max)",
                _ => "smooth"
            };
        }

        /// <summary>
        /// Loads a grayscale heightmap image from disk (PNG, JPG, BMP, TGA …)
        /// and returns it as a float[width * height] array with values in [0, 1],
        /// where 0 = black (lowest) and 1 = white (highest).
        /// </summary>
        public static float[] LoadHeightmapFromFile(string path, out int width, out int height)
        {
            using var stream = File.OpenRead(path);
            var img = ImageResult.FromStream(stream, ColorComponents.RedGreenBlueAlpha);
            width  = img.Width;
            height = img.Height;
            int n = width * height;
            var data = new float[n];
            for (int i = 0; i < n; i++)
                data[i] = img.Data[i * 4] / 255f; // R channel → luminance
            return data;
        }

        /// <summary>
        /// Converts a float[width * height] heightmap (values 0..1) into an RGBA8
        /// grayscale byte array suitable for creating or updating a <see cref="Tex2D"/>
        /// preview texture.
        /// </summary>
        public static byte[] HeightmapToPreviewRGBA(float[] heightmap, int width, int height)
        {
            var bytes = new byte[width * height * 4];
            for (int i = 0; i < width * height; i++)
            {
                byte v = (byte)(Math.Clamp(heightmap[i], 0f, 1f) * 255f);
                int b = i * 4;
                bytes[b]     = v;
                bytes[b + 1] = v;
                bytes[b + 2] = v;
                bytes[b + 3] = 255;
            }
            return bytes;
        }

        // -----------------------------------------------------------------------
        // Mesh generation (private)

        private void RegenerateMesh()
        {
            int   nx    = HeightmapWidth;
            int   nz    = HeightmapHeight;
            float dx    = WorldWidth  / (nx - 1);
            float dz    = WorldDepth  / (nz - 1);
            // Bottom-left corner in local space so that CentrePosition is the mesh centre.
            float baseX = CentrePosition.X - WorldWidth  * 0.5f;
            float baseZ = CentrePosition.Z - WorldDepth  * 0.5f;
            float baseY = CentrePosition.Y;

            var vertices = new Vertex[nx * nz];

            for (int z = 0; z < nz; z++)
            {
                for (int x = 0; x < nx; x++)
                {
                    float py  = baseY + Heightmap[z * nx + x] * HeightScale;
                    var pos   = new Vector3(baseX + x * dx, py, baseZ + z * dz);
                    var norm  = ComputeVertexNormal(x, z, dx, dz);
                    var tang  = ComputeVertexTangent(x, z, dx, dz);
                    // UV: normalized [0,1] over the terrain (for layer map sampling in the shader)
                    var uv    = new Vector2((float)x / (nx - 1), (float)z / (nz - 1));

                    vertices[z * nx + x] = new Vertex(pos, norm, uv, tang, Vector4.One);
                }
            }

            int quadCount = (nx - 1) * (nz - 1);
            var indices   = new uint[quadCount * 6];
            int idx       = 0;

            for (int z = 0; z < nz - 1; z++)
            {
                for (int x = 0; x < nx - 1; x++)
                {
                    uint tl = (uint)( z      * nx + x    );
                    uint tr = (uint)( z      * nx + x + 1);
                    uint bl = (uint)((z + 1) * nx + x    );
                    uint br = (uint)((z + 1) * nx + x + 1);

                    // Triangle 1: TL, BL, TR
                    indices[idx++] = tl;
                    indices[idx++] = bl;
                    indices[idx++] = tr;
                    // Triangle 2: TR, BL, BR
                    indices[idx++] = tr;
                    indices[idx++] = bl;
                    indices[idx++] = br;
                }
            }

            var oldMesh = _meshComp.Mesh;
            _meshComp.Mesh = new Mesh(vertices, indices);
            oldMesh?.Dispose();
        }

        // -----------------------------------------------------------------------
        // Normal / tangent computation

        private Vector3 ComputeVertexNormal(int x, int z, float dx, float dz)
        {
            // Finite-difference surface normal from neighbouring heightmap samples
            float hL = GetWorldHeight(x - 1, z);
            float hR = GetWorldHeight(x + 1, z);
            float hD = GetWorldHeight(x, z - 1);
            float hU = GetWorldHeight(x, z + 1);

            // Approximate partial derivatives
            float sx = (hR - hL) / (2f * dx);
            float sz = (hU - hD) / (2f * dz);
            return Vector3.Normalize(new Vector3(-sx, 1f, -sz));
        }

        private Vector3 ComputeVertexTangent(int x, int z, float dx, float dz)
        {
            // Tangent along +X, accounting for height change
            float hL = GetWorldHeight(x - 1, z);
            float hR = GetWorldHeight(x + 1, z);
            float deltaY = (hR - hL) / (2f * dx);
            return Vector3.Normalize(new Vector3(1f, deltaY, 0f));
        }

        /// <summary>Returns world-space Y of heightmap position (x, z), clamping at edges.</summary>
        private float GetWorldHeight(int x, int z)
        {
            x = Math.Clamp(x, 0, HeightmapWidth  - 1);
            z = Math.Clamp(z, 0, HeightmapHeight - 1);
            return Heightmap[z * HeightmapWidth + x] * HeightScale;
        }

        // -----------------------------------------------------------------------
        // Coordinate helpers

        /// <summary>World X → heightmap column (floating point).</summary>
        private float WorldToHeightmapX(float worldX)
        {
            // Local X of the left edge = CentrePosition.X - WorldWidth/2
            float localEdgeX = LocalPosition.X + CentrePosition.X - WorldWidth * 0.5f;
            return (worldX - localEdgeX) / WorldWidth * (HeightmapWidth - 1);
        }

        /// <summary>World Z → heightmap row (floating point).</summary>
        private float WorldToHeightmapZ(float worldZ)
        {
            float localEdgeZ = LocalPosition.Z + CentrePosition.Z - WorldDepth * 0.5f;
            return (worldZ - localEdgeZ) / WorldDepth * (HeightmapHeight - 1);
        }

        // -----------------------------------------------------------------------
        // Public height/ray query

        /// <summary>
        /// Returns the world-space Y height of the terrain at the given world-space (X, Z).
        /// Returns <c>CentrePosition.Y</c> when the point is outside the terrain footprint.
        /// </summary>
        public float GetHeightAtWorld(float worldX, float worldZ)
        {
            float fx = WorldToHeightmapX(worldX);
            float fz = WorldToHeightmapZ(worldZ);

            int x0 = (int)fx;
            int z0 = (int)fz;
            int x1 = x0 + 1;
            int z1 = z0 + 1;

            if (x0 < 0 || z0 < 0 || x1 >= HeightmapWidth || z1 >= HeightmapHeight)
                return LocalPosition.Y + CentrePosition.Y;

            float tx = fx - x0;
            float tz = fz - z0;

            float h00 = GetWorldHeight(x0, z0);
            float h10 = GetWorldHeight(x1, z0);
            float h01 = GetWorldHeight(x0, z1);
            float h11 = GetWorldHeight(x1, z1);

            float h = h00 * (1 - tx) * (1 - tz)
                    + h10 * tx       * (1 - tz)
                    + h01 * (1 - tx) * tz
                    + h11 * tx       * tz;

            return LocalPosition.Y + CentrePosition.Y + h;
        }

        /// <summary>
        /// Like <see cref="GetHeightAtWorld"/> but returns false when (X, Z) is outside the heightmap.
        /// </summary>
        public bool TryGetHeightAtWorld(float worldX, float worldZ, out float height)
        {
            float fx = WorldToHeightmapX(worldX);
            float fz = WorldToHeightmapZ(worldZ);
            int x0 = (int)fx;
            int z0 = (int)fz;
            if (x0 < 0 || z0 < 0 || x0 + 1 >= HeightmapWidth || z0 + 1 >= HeightmapHeight)
            {
                height = LocalPosition.Y + CentrePosition.Y;
                return false;
            }

            height = GetHeightAtWorld(worldX, worldZ);
            return true;
        }

        /// <summary>
        /// Intersects a world-space ray with the terrain heightmap using binary search.
        /// Returns true and sets <paramref name="hitPoint"/> when the ray hits.
        /// </summary>
        public bool RayIntersect(Vector3 rayOrigin, Vector3 rayDir, out Vector3 hitPoint, int steps = 256, float maxDist = 5000f)
        {
            hitPoint = Vector3.Zero;
            if (rayDir.LengthSquared < 1e-8f) return false;

            float edgeX0 = LocalPosition.X + CentrePosition.X - WorldWidth  * 0.5f;
            float edgeX1 = edgeX0 + WorldWidth;
            float edgeZ0 = LocalPosition.Z + CentrePosition.Z - WorldDepth  * 0.5f;
            float edgeZ1 = edgeZ0 + WorldDepth;
            float minY   = LocalPosition.Y + CentrePosition.Y;
            float maxY   = minY + HeightScale;

            // Coarse linear march to bracket a sign change
            float stepSize = maxDist / steps;
            float prevSign = float.NaN;
            float prevT = 0f;

            for (int i = 0; i <= steps; i++)
            {
                float t = i * stepSize;
                Vector3 p = rayOrigin + rayDir * t;

                // Cheap AABB early-out
                if (p.X < edgeX0 || p.X > edgeX1 || p.Z < edgeZ0 || p.Z > edgeZ1) { prevSign = float.NaN; prevT = t; continue; }

                float terrainY = GetHeightAtWorld(p.X, p.Z);
                float sign = p.Y - terrainY;

                if (!float.IsNaN(prevSign) && prevSign > 0f && sign <= 0f)
                {
                    // Refine with binary search
                    float lo = prevT, hi = t;
                    for (int j = 0; j < 16; j++)
                    {
                        float mid = (lo + hi) * 0.5f;
                        Vector3 mp = rayOrigin + rayDir * mid;
                        float mY = mp.Y - GetHeightAtWorld(mp.X, mp.Z);
                        if (mY > 0f) lo = mid; else hi = mid;
                    }
                    float ft = (lo + hi) * 0.5f;
                    hitPoint = rayOrigin + rayDir * ft;
                    hitPoint.Y = GetHeightAtWorld(hitPoint.X, hitPoint.Z);
                    return true;
                }

                prevSign = sign;
                prevT = t;
            }
            return false;
        }

        // -----------------------------------------------------------------------
        // Dirty signalling

        private void MarkDirty()
        {
            HasMoved = true;
            if (Graph != null)
                Graph.IsDirty = true;
        }
    }
}

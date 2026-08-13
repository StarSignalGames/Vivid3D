using System;
using System.IO;
using System.Text;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.Draw;
using Virtual3D.World;
using Virtual3D.Core;

namespace Virtual3D.IO
{
    public class BSPLoader
    {
        private struct Lump
        {
            public int Offset;
            public int Length;
        }

        private struct Q3Texture
        {
            public string Name;
            public int Flags;
            public int Contents;
        }

        private struct Q3Face
        {
            public int ShaderNum;
            public int EffectNum;
            public int Type; // 1 = polygon, 2 = patch, 3 = mesh, 4 = billboard
            public int VertexNum;
            public int NumVertices;
            public int MeshVertNum;
            public int NumMeshVerts;
            public int LmIndex;
            public int[] LmStart; // 2
            public int[] LmSize;  // 2
            public Vector3 LmOrigin;
            public Vector3[] LmVecs; // 2
            public Vector3 Normal;
            public int[] Size; // 2 (patch width, height)
        }

        private struct Q3Light
        {
            public Vector3 Position;
            public Vector3 Color;
            public float Intensity;
        }

        public static GraphNode LoadMap(byte[] bspData, Func<string, byte[]?> getFileBytes, out List<string> failedTextures, out string entityString)
        {
            failedTextures = new List<string>();
            entityString = "";
            Console.WriteLine("[BSPLoader] Beginning BSP parsing...");
            
            using var ms = new MemoryStream(bspData);
            using var reader = new BinaryReader(ms);

            // 1. Header
            int magic = reader.ReadInt32();
            int version = reader.ReadInt32();
            if (magic != 0x50534249) // "IBSP"
            {
                throw new Exception($"Invalid BSP Magic Number: 0x{magic:X}");
            }
            if (version != 46)
            {
                Console.WriteLine($"[BSPLoader] Warning: Unexpected BSP version {version}, expected 46");
            }

            // 2. Lumps
            Lump[] lumps = new Lump[17];
            for (int i = 0; i < 17; i++)
            {
                lumps[i] = new Lump
                {
                    Offset = reader.ReadInt32(),
                    Length = reader.ReadInt32()
                };
            }

            // 2b. Parse Entities (Lump 0)
            List<Q3Light> q3Lights = new List<Q3Light>();
            if (lumps[0].Length > 0)
            {
                ms.Seek(lumps[0].Offset, SeekOrigin.Begin);
                byte[] entityBytes = reader.ReadBytes(lumps[0].Length);
                // Q3 Entity lump is null-terminated ASCII text
                int len = lumps[0].Length;
                while (len > 0 && entityBytes[len - 1] == 0) len--;
                entityString = Encoding.ASCII.GetString(entityBytes, 0, len);

                // Debug: print the first 1000 chars of the entity lump so we can inspect classnames
                string entityPreview = entityString.Length > 1000 ? entityString.Substring(0, 1000) : entityString;
                Console.WriteLine($"[BSPLoader] Entity lump preview (first 1000 chars):\n{entityPreview}");

                ParseEntities(entityString, q3Lights);
                Console.WriteLine($"[BSPLoader] Parsed {q3Lights.Count} lights from entities lump.");
            }

            // 3. Load Textures (Lump 1)
            ms.Seek(lumps[1].Offset, SeekOrigin.Begin);
            int numTextures = lumps[1].Length / 72;
            Q3Texture[] q3Textures = new Q3Texture[numTextures];
            for (int i = 0; i < numTextures; i++)
            {
                byte[] nameBytes = reader.ReadBytes(64);
                int endIdx = Array.IndexOf(nameBytes, (byte)0);
                string name = Encoding.UTF8.GetString(nameBytes, 0, endIdx >= 0 ? endIdx : 64).Trim();
                int flags = reader.ReadInt32();
                int contents = reader.ReadInt32();
                q3Textures[i] = new Q3Texture { Name = name, Flags = flags, Contents = contents };
            }
            Console.WriteLine($"[BSPLoader] Parsed {numTextures} texture entries.");

            // 4. Load Vertices (Lump 10)
            ms.Seek(lumps[10].Offset, SeekOrigin.Begin);
            int numVertices = lumps[10].Length / 44;
            Vertex[] bspVertices = new Vertex[numVertices];
            for (int i = 0; i < numVertices; i++)
            {
                float px = reader.ReadSingle();
                float py = reader.ReadSingle();
                float pz = reader.ReadSingle();

                float tu = reader.ReadSingle();
                float tv = reader.ReadSingle();

                float lmu = reader.ReadSingle();
                float lmv = reader.ReadSingle();

                float nx = reader.ReadSingle();
                float ny = reader.ReadSingle();
                float nz = reader.ReadSingle();

                byte cr = reader.ReadByte();
                byte cg = reader.ReadByte();
                byte cb = reader.ReadByte();
                byte ca = reader.ReadByte();

                // Swap coordinate systems: Q3 is Z-up, Virtual3D is Y-up. Scale by 0.03
                Vector3 pos = new Vector3(px, pz, -py) * 0.03f;
                Vector3 normal = new Vector3(nx, nz, -ny).Normalized();
                
                // Pack standard tangent
                Vector3 tangent = Vector3.Cross(normal, Vector3.UnitY);
                if (tangent.LengthSquared < 0.01f)
                    tangent = Vector3.Cross(normal, Vector3.UnitZ);
                tangent.Normalize();

                Vector2 uv = new Vector2(tu, tv);
                Vector4 color = new Vector4(cr / 255.0f, cg / 255.0f, cb / 255.0f, ca / 255.0f);

                Vertex vertex = new Vertex(pos, normal, uv, tangent, color);
                vertex.BoneWeights = new Vector4(lmu, lmv, 0.0f, 0.0f);
                bspVertices[i] = vertex;
            }
            Console.WriteLine($"[BSPLoader] Parsed {numVertices} vertices.");

            // 5. Load MeshVerts (Lump 11)
            ms.Seek(lumps[11].Offset, SeekOrigin.Begin);
            int numMeshVerts = lumps[11].Length / 4;
            int[] meshVerts = new int[numMeshVerts];
            for (int i = 0; i < numMeshVerts; i++)
            {
                meshVerts[i] = reader.ReadInt32();
            }
            Console.WriteLine($"[BSPLoader] Parsed {numMeshVerts} meshvert index offsets.");

            // 6. Load Faces (Lump 13)
            ms.Seek(lumps[13].Offset, SeekOrigin.Begin);
            int numFaces = lumps[13].Length / 104;
            Q3Face[] q3Faces = new Q3Face[numFaces];
            for (int i = 0; i < numFaces; i++)
            {
                q3Faces[i] = new Q3Face
                {
                    ShaderNum = reader.ReadInt32(),
                    EffectNum = reader.ReadInt32(),
                    Type = reader.ReadInt32(),
                    VertexNum = reader.ReadInt32(),
                    NumVertices = reader.ReadInt32(),
                    MeshVertNum = reader.ReadInt32(),
                    NumMeshVerts = reader.ReadInt32(),
                    LmIndex = reader.ReadInt32(),
                    LmStart = new int[] { reader.ReadInt32(), reader.ReadInt32() },
                    LmSize = new int[] { reader.ReadInt32(), reader.ReadInt32() },
                    LmOrigin = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()),
                    LmVecs = new Vector3[] {
                        new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()),
                        new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle())
                    },
                    Normal = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()),
                    Size = new int[] { reader.ReadInt32(), reader.ReadInt32() }
                };
            }
            Console.WriteLine($"[BSPLoader] Parsed {numFaces} faces.");

            // 7. Pre-load referenced textures from the PK3
            Console.WriteLine("[BSPLoader] Loading referenced textures from PK3 archive...");
            Dictionary<int, Tex2D> albedoTextures = new Dictionary<int, Tex2D>();
            var textureCache = new Dictionary<string, Tex2D>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < numTextures; i++)
            {
                string texturePath = q3Textures[i].Name;
                if (string.IsNullOrEmpty(texturePath)) continue;

                // Strip extension if it already has one to avoid double-extension issues (e.g. wall.tga.tga)
                string baseTexturePath = texturePath;
                if (baseTexturePath.EndsWith(".tga", StringComparison.OrdinalIgnoreCase) ||
                    baseTexturePath.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
                    baseTexturePath.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) ||
                    baseTexturePath.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                {
                    int lastDot = baseTexturePath.LastIndexOf('.');
                    if (lastDot >= 0)
                    {
                        baseTexturePath = baseTexturePath.Substring(0, lastDot);
                    }
                }

                byte[]? imgData = null;
                string matchedPath = "";

                // First try direct lookup if it had an extension
                if (baseTexturePath != texturePath)
                {
                    imgData = getFileBytes(texturePath);
                    if (imgData != null) matchedPath = texturePath;
                    else
                    {
                        imgData = getFileBytes(texturePath.ToLowerInvariant());
                        if (imgData != null) matchedPath = texturePath.ToLowerInvariant();
                        else
                        {
                            imgData = getFileBytes(texturePath.ToUpperInvariant());
                            if (imgData != null) matchedPath = texturePath.ToUpperInvariant();
                        }
                    }
                }

                // If not found, try base path with all extensions
                if (imgData == null)
                {
                    string[] exts = { ".tga", ".jpg", ".png", ".jpeg" };
                    foreach (var ext in exts)
                    {
                        string fullPath = baseTexturePath + ext;
                        imgData = getFileBytes(fullPath);
                        if (imgData != null) { matchedPath = fullPath; break; }
                        
                        imgData = getFileBytes(fullPath.ToLowerInvariant());
                        if (imgData != null) { matchedPath = fullPath.ToLowerInvariant(); break; }
                        imgData = getFileBytes(fullPath.ToUpperInvariant());
                        if (imgData != null) { matchedPath = fullPath.ToUpperInvariant(); break; }
                    }
                }

                if (imgData != null)
                {
                    Console.WriteLine($"[BSPLoader] Found texture data for '{texturePath}' under '{matchedPath}' ({imgData.Length} bytes)");
                    try
                    {
                        if (textureCache.TryGetValue(matchedPath, out var cachedTex))
                        {
                            albedoTextures[i] = cachedTex;
                        }
                        else
                        {
                            Tex2D tex = new Tex2D(imgData);
                            tex.Path = matchedPath;
                            textureCache[matchedPath] = tex;
                            albedoTextures[i] = tex;
                        }
                    }
                    catch (Exception ex)
                    {
                        string err = $"Error decoding texture {texturePath} from {matchedPath}: {ex.Message}";
                        Console.WriteLine($"[BSPLoader] {err}");
                        failedTextures.Add($"{texturePath} ({err})");
                    }
                }
                else
                {
                    string err = $"Texture NOT found in archive: '{texturePath}' (tried base path '{baseTexturePath}')";
                    Console.WriteLine($"[BSPLoader] {err}");
                    failedTextures.Add(texturePath);
                }
            }

            // 8. Build combined mesh data grouped by Albedo Texture (lightmaps discarded)
            var groups = new Dictionary<Tex2D, (List<Vertex> verts, List<uint> indices)>();

            for (int f = 0; f < numFaces; f++)
            {
                Q3Face face = q3Faces[f];
                if (face.Type != 1 && face.Type != 2 && face.Type != 3) continue; // Skip billboards, etc.

                Tex2D tex;
                if (albedoTextures.TryGetValue(face.ShaderNum, out var resolvedTex))
                {
                    tex = resolvedTex;
                }
                else
                {
                    tex = GameManager.BlankWhite;
                }

                if (!groups.ContainsKey(tex))
                {
                    groups[tex] = (new List<Vertex>(), new List<uint>());
                }
                var group = groups[tex];

                if (face.Type == 1 || face.Type == 3) // Polygon or Mesh face
                {
                    int startVert = group.verts.Count;
                    for (int v = 0; v < face.NumVertices; v++)
                    {
                        group.verts.Add(bspVertices[face.VertexNum + v]);
                    }

                    for (int mv = 0; mv < face.NumMeshVerts; mv++)
                    {
                        int indexOffset = meshVerts[face.MeshVertNum + mv];
                        group.indices.Add((uint)(startVert + indexOffset));
                    }
                }
                else if (face.Type == 2) // Bezier Patch
                {
                    int width = face.Size[0];
                    int height = face.Size[1];
                    Vertex[,] ctrl = new Vertex[width, height];
                    for (int r = 0; r < height; r++)
                    {
                        for (int c = 0; c < width; c++)
                        {
                            ctrl[c, r] = bspVertices[face.VertexNum + r * width + c];
                        }
                    }

                    int subdivisions = 8;
                    for (int y = 0; y < height - 1; y += 2)
                    {
                        for (int x = 0; x < width - 1; x += 2)
                        {
                            int baseIdx = group.verts.Count;
                            int stride = subdivisions + 1;
                            for (int j = 0; j <= subdivisions; j++)
                            {
                                float vVal = (float)j / subdivisions;
                                for (int i = 0; i <= subdivisions; i++)
                                {
                                    float uVal = (float)i / subdivisions;
                                    Vertex eval = EvaluateBezier(ctrl, x, y, uVal, vVal);
                                    group.verts.Add(eval);
                                }
                            }

                            for (int j = 0; j < subdivisions; j++)
                            {
                                for (int i = 0; i < subdivisions; i++)
                                {
                                    int i0 = baseIdx + j * stride + i;
                                    int i1 = i0 + 1;
                                    int i2 = baseIdx + (j + 1) * stride + i;
                                    int i3 = i2 + 1;

                                    group.indices.Add((uint)i0);
                                    group.indices.Add((uint)i2);
                                    group.indices.Add((uint)i1);

                                    group.indices.Add((uint)i1);
                                    group.indices.Add((uint)i2);
                                    group.indices.Add((uint)i3);
                                }
                            }
                        }
                    }
                }
            }

            // 9. Construct one single output GraphNode for the map
            GraphNode rootNode  = new GraphNode { Name = "BSP_Map" };

            int submeshCount = 0;

            foreach (var pair in groups)
            {
                Tex2D albedo = pair.Key;
                var data = pair.Value;
                if (data.verts.Count == 0 || data.indices.Count == 0) continue;

                // Create Mesh
                Mesh mesh = new Mesh(data.verts.ToArray(), data.indices.ToArray());

                // Create standard MaterialPBR compatible with standard visibility and resolve passes
                MaterialPBR mat = new MaterialPBR
                {
                    Roughness = 0.8f,
                    Metallic = 0.0f,
                    AO = 1.0f,
                    DisableCulling = true  // BSP geometry may have faces winding in either direction
                };

                string textureName = albedo.Path ?? "blank_white";
                mat.Name = textureName;
                mat.AlbedoMap = albedo;

                // Standard Blank/Default PBR maps to align with engine standards
                mat.NormalMap = GameManager.BlankNormal;
                mat.MetallicMap = GameManager.DefaultMetallic;
                mat.RoughnessMap = GameManager.DefaultRoughness;
                mat.AOMap = GameManager.BlankWhite;

                // Create StaticMeshComponent directly on the rootNode
                StaticMeshComponent smc = new StaticMeshComponent { Name = $"Submesh_{submeshCount++}_{Path.GetFileNameWithoutExtension(textureName)}" };
                smc.Mesh = mesh;
                smc.Material = mat;
                rootNode.AddComponent(smc);
            }

            // 10. Instantiate Point Lights directly as children under the rootNode
            int lightCount = 0;
            foreach (var q3L in q3Lights)
            {
                var lightNode = new GraphNode { Name = $"Light_{lightCount++}" };
                lightNode.LocalPosition = q3L.Position;

                var lComp = lightNode.AddComponent<GameLight3D>();
                lComp.Color = q3L.Color;
                // Fixed PBR intensity - Q3 light values are bake-time energy, not runtime intensity (amplified another 2x to 50.0f * 1.5 = 75.0f)
                lComp.Intensity = 75.0f;
                // Range: Q3 uses inverse-square falloff, so the perceptible radius scales as sqrt(energy).
                // sqrt(intensity) * 0.6 maps light=30 → ~3.3m, light=300 → ~10m, light=1000 → ~19m.
                // Amplified by 8x * 2x = 16x.
                lComp.Range = MathF.Sqrt(q3L.Intensity) * 0.6f * 16.0f;
                lComp.CastShadows = true;       // Shadow-casting point lights
                lComp.EnableVolumetric = false; // No volumetric scattering
                lComp.HasSpecular = false;      // Disable specular for Quake maps

                rootNode.AddChild(lightNode);
            }

            Console.WriteLine($"[BSPLoader] Map loading completed. Created {submeshCount} rendering submeshes and {lightCount} lights directly under the root node.");
            return rootNode;
        }

        private static void ParseEntities(string entityString, List<Q3Light> lights)
        {
            var culture = System.Globalization.CultureInfo.InvariantCulture;
            int index = 0;

            // First pass: collect all classnames for debug (helps identify missing-light maps)
            var allClassnames = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int scanIdx = 0;
            while (scanIdx < entityString.Length)
            {
                int s = entityString.IndexOf('{', scanIdx);
                if (s == -1) break;
                int e = entityString.IndexOf('}', s);
                if (e == -1) break;
                string body = entityString.Substring(s + 1, e - s - 1);
                scanIdx = e + 1;
                foreach (var ln in body.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var p = SplitKeyValue(ln);
                    if (p.Length == 2 && p[0].Equals("classname", StringComparison.OrdinalIgnoreCase))
                        allClassnames.Add(p[1]);
                }
            }
            Console.WriteLine($"[BSPLoader] All entity classnames in map: {string.Join(", ", allClassnames)}");

            while (index < entityString.Length)
            {
                int start = entityString.IndexOf('{', index);
                if (start == -1) break;
                int end = entityString.IndexOf('}', start);
                if (end == -1) break;

                string body = entityString.Substring(start + 1, end - start - 1);
                index = end + 1;

                var kv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var lines = body.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (var line in lines)
                {
                    var parts = SplitKeyValue(line);
                    if (parts.Length == 2)
                        kv[parts[0]] = parts[1];
                }

                if (!kv.TryGetValue("classname", out var classname)) continue;

                // Match all light entity types: light, light_spot, light_environment, etc.
                bool isLight = classname.StartsWith("light", StringComparison.OrdinalIgnoreCase);
                if (!isLight) continue;

                // Skip sunlight / directional lights (they use _sun = 1 or classname light_environment)
                if (kv.TryGetValue("_sun", out var sunVal) && sunVal.Trim() == "1") continue;

                // --- Position ---
                Vector3 pos = Vector3.Zero;
                if (kv.TryGetValue("origin", out var originStr))
                {
                    var tokens = originStr.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    if (tokens.Length >= 3 &&
                        float.TryParse(tokens[0], System.Globalization.NumberStyles.Float, culture, out float x) &&
                        float.TryParse(tokens[1], System.Globalization.NumberStyles.Float, culture, out float y) &&
                        float.TryParse(tokens[2], System.Globalization.NumberStyles.Float, culture, out float z))
                    {
                        pos = new Vector3(x, z, -y) * 0.03f;
                    }
                }

                // --- Color: try _color first (0-1 floats), then color (may be 0-255 ints) ---
                Vector3 color = Vector3.One;
                if (kv.TryGetValue("_color", out var colorStr) || kv.TryGetValue("color", out colorStr))
                {
                    var tokens = colorStr.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    if (tokens.Length >= 3 &&
                        float.TryParse(tokens[0], System.Globalization.NumberStyles.Float, culture, out float r) &&
                        float.TryParse(tokens[1], System.Globalization.NumberStyles.Float, culture, out float g) &&
                        float.TryParse(tokens[2], System.Globalization.NumberStyles.Float, culture, out float b))
                    {
                        // Q3 _color is 0-1; some compilers write 0-255 integers under 'color'
                        if (r > 1.0f || g > 1.0f || b > 1.0f) { r /= 255f; g /= 255f; b /= 255f; }
                        color = new Vector3(r, g, b);
                    }
                }

                // --- Intensity: 'light' key, fallback to '_light'; default 300 ---
                float intensity = 300.0f;
                string? intensityStr = null;
                if (!kv.TryGetValue("light", out intensityStr))
                    kv.TryGetValue("_light", out intensityStr);
                if (intensityStr != null)
                    float.TryParse(intensityStr, System.Globalization.NumberStyles.Float, culture, out intensity);

                Console.WriteLine($"[BSPLoader] Light entity: classname={classname}  pos={pos}  color={color}  intensity={intensity}");
                lights.Add(new Q3Light { Position = pos, Color = color, Intensity = intensity });
            }
        }

        private static string[] SplitKeyValue(string line)
        {
            var result = new List<string>();
            int i = 0;
            while (i < line.Length)
            {
                int startQuote = line.IndexOf('"', i);
                if (startQuote == -1) break;
                int endQuote = line.IndexOf('"', startQuote + 1);
                if (endQuote == -1) break;

                result.Add(line.Substring(startQuote + 1, endQuote - startQuote - 1));
                i = endQuote + 1;
            }
            return result.ToArray();
        }

        private static Vertex EvaluateBezier(Vertex[,] ctrl, int x, int y, float u, float v)
        {
            float u0 = (1 - u) * (1 - u);
            float u1 = 2 * u * (1 - u);
            float u2 = u * u;

            float v0 = (1 - v) * (1 - v);
            float v1 = 2 * v * (1 - v);
            float v2 = v * v;

            Vertex row0 = Interpolate(ctrl[x, y], ctrl[x + 1, y], ctrl[x + 2, y], u0, u1, u2);
            Vertex row1 = Interpolate(ctrl[x, y + 1], ctrl[x + 1, y + 1], ctrl[x + 2, y + 1], u0, u1, u2);
            Vertex row2 = Interpolate(ctrl[x, y + 2], ctrl[x + 1, y + 2], ctrl[x + 2, y + 2], u0, u1, u2);

            return Interpolate(row0, row1, row2, v0, v1, v2);
        }

        private static Vertex Interpolate(Vertex v0, Vertex v1, Vertex v2, float f0, float f1, float f2)
        {
            Vector3 pos = v0.Position * f0 + v1.Position * f1 + v2.Position * f2;
            Vector2 uv = v0.UV * f0 + v1.UV * f1 + v2.UV * f2;
            Vector4 boneWeights = v0.BoneWeights * f0 + v1.BoneWeights * f1 + v2.BoneWeights * f2;

            Vector3 n0 = UnpackNormal(v0.PackedNormal);
            Vector3 n1 = UnpackNormal(v1.PackedNormal);
            Vector3 n2 = UnpackNormal(v2.PackedNormal);
            Vector3 normal = (n0 * f0 + n1 * f1 + n2 * f2).Normalized();

            Vector3 t0 = UnpackNormal(v0.PackedTangent);
            Vector3 t1 = UnpackNormal(v1.PackedTangent);
            Vector3 t2 = UnpackNormal(v2.PackedTangent);
            Vector3 tangent = (t0 * f0 + t1 * f1 + t2 * f2).Normalized();

            Vector4 c0 = UnpackColor(v0.PackedColor);
            Vector4 c1 = UnpackColor(v1.PackedColor);
            Vector4 c2 = UnpackColor(v2.PackedColor);
            Vector4 color = c0 * f0 + c1 * f1 + c2 * f2;

            Vertex result = new Vertex(pos, normal, uv, tangent, color);
            result.BoneWeights = boneWeights;
            return result;
        }

        private static Vector3 UnpackNormal(uint packed)
        {
            float x = (packed & 1023) / 1023.0f * 2.0f - 1.0f;
            float y = ((packed >> 10) & 1023) / 1023.0f * 2.0f - 1.0f;
            float z = ((packed >> 20) & 1023) / 1023.0f * 2.0f - 1.0f;
            return new Vector3(x, y, z);
        }

        private static Vector4 UnpackColor(uint packed)
        {
            float r = (packed & 255) / 255.0f;
            float g = ((packed >> 8) & 255) / 255.0f;
            float b = ((packed >> 16) & 255) / 255.0f;
            float a = ((packed >> 24) & 255) / 255.0f;
            return new Vector4(r, g, b, a);
        }
    }
}

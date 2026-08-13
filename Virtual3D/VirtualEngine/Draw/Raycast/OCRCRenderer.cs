using Virtual3D.Draw;
using Virtual3D.World;
using OpenTK.Mathematics;
using Silk.NET.OpenCL;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Virtual3D.Draw.Raycast
{
    [StructLayout(LayoutKind.Sequential, Pack = 16)]
    public struct TextureMetadata
    {
        public int Width;
        public int Height;
        public int Offset;
        public int Padding;
    }

    public unsafe class OCRCRenderer : RCRenderer
    {
        private CL _cl;
        private nint _device;
        private nint _context;
        private nint _queue;
        private nint _program;
        private nint _kernel;

        private bool _isInitialized = false;

        // GPU Buffers
        private nint _mapBuffer;
        private nint _lightBuffer;
        private nint _outputBuffer;
        private nint _atlasBuffer;
        private nint _metadataBuffer;
        private nint _tileTexMapBuffer;

        private int _lastMapWidth = -1;
        private int _lastMapHeight = -1;
        private int _lastMapDepth = -1;
        
        // Asset Tracking
        private Dictionary<int, int> _textureToAtlasIndex = new Dictionary<int, int>();
        private int _lastMapRevision = -1;

        public OCRCRenderer(int width, int height) : base(width, height)
        {
            _cl = CL.GetApi();
            InitializeOpenCL();
        }

        private void InitializeOpenCL()
        {
            try
            {
                uint platformCount = 0;
                _cl.GetPlatformIDs(0, (nint*)null, &platformCount);
                if (platformCount == 0) throw new Exception("No OpenCL platforms found.");

                nint[] platforms = new nint[platformCount];
                fixed (nint* pPlatforms = platforms)
                {
                    _cl.GetPlatformIDs(platformCount, pPlatforms, (uint*)null);
                }

                _device = 0;
                foreach (var p in platforms)
                {
                    uint deviceCount = 0;
                    _cl.GetDeviceIDs(p, DeviceType.Gpu, 0, (nint*)null, &deviceCount);
                    if (deviceCount > 0)
                    {
                        nint[] devices = new nint[deviceCount];
                        fixed (nint* pDevices = devices)
                        {
                            _cl.GetDeviceIDs(p, DeviceType.Gpu, deviceCount, pDevices, (uint*)null);
                        }
                        
                        foreach (var d in devices)
                        {
                            nuint nameSize = 0;
                            _cl.GetDeviceInfo(d, (uint)DeviceInfo.Name, 0, null, &nameSize);
                            byte[] nameData = new byte[nameSize];
                            fixed (byte* pName = nameData)
                            {
                                _cl.GetDeviceInfo(d, (uint)DeviceInfo.Name, nameSize, pName, (nuint*)null);
                            }
                            string name = Encoding.UTF8.GetString(nameData).TrimEnd('\0');
                            Console.WriteLine($"[OpenCL] Found Device: {name}");
                            
                            if (name.Contains("AMD") || name.Contains("Radeon"))
                            {
                                _device = d;
                                break;
                            }
                            if (_device == 0) _device = d;
                        }
                    }
                    if (_device != 0) break;
                }

                if (_device == 0) throw new Exception("No suitable GPU found.");

                int err;
                nint device = _device;
                _context = _cl.CreateContext((nint*)null, 1, &device, default(NotifyCallback), null, &err);
                if (err != 0) throw new Exception($"Failed to create context: {err}");

                _queue = _cl.CreateCommandQueueWithProperties(_context, _device, (QueueProperties*)null, &err);
                if (err != 0) throw new Exception($"Failed to create queue: {err}");

                CompileKernel();
                _isInitialized = true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[OpenCL] Initialization failed: {ex.Message}");
            }
        }

        private void CompileKernel()
        {
            string source = GetKernelSource();
            byte* pSource = (byte*)Marshal.StringToHGlobalAnsi(source);
            nuint length = (nuint)source.Length;
            
            int err;
            _program = _cl.CreateProgramWithSource(_context, 1, &pSource, &length, &err);
            Marshal.FreeHGlobal((nint)pSource);

            nint device = _device;
            err = _cl.BuildProgram(_program, 1, &device, (byte*)null, default(ObjectNotifyCallback), null);
            if (err != 0)
            {
                nuint logSize;
                _cl.GetProgramBuildInfo(_program, _device, (uint)ProgramBuildInfo.BuildLog, 0, null, &logSize);
                byte[] log = new byte[logSize];
                fixed (byte* pLog = log)
                {
                    _cl.GetProgramBuildInfo(_program, _device, (uint)ProgramBuildInfo.BuildLog, logSize, pLog, (nuint*)null);
                }
                string logStr = Encoding.UTF8.GetString(log);
                throw new Exception($"OpenCL Build Error: {logStr}");
            }

            _kernel = _cl.CreateKernel(_program, "raycast_kernel", &err);
        }

        private string GetKernelSource()
        {
            return @"
typedef struct {
    float2 position;
    float z;
    float pad1;
    float4 color;
    float intensity;
    float range;
    int type;
    float direction;
    float spotAngle;
    float pad2, pad3, pad4;
} Light;

typedef struct {
    int width;
    int height;
    int offset;
    int padding;
} TextureMetadata;

bool is_shadowed(float2 from, float2 to, float2 normal, __global const int* colliderMap, int mapW, int mapH, int mapD, float tileWidth, float tileHeight) {
    float2 dir = to - from;
    float dist = length(dir);
    if(dist < 1.0f) return false;
    dir /= dist;

    // Bias start point slightly away from the exact wall edge using the surface normal
    // and slightly towards the light source to navigate discrete map cells correctly.
    float2 start = (from + normal * 0.1f + dir * 0.05f) / (float2)(tileWidth, tileHeight);
    float mapDist = dist / tileWidth;

    float posX = start.x;
    float posY = start.y;
    int mapX = (int)floor(posX);
    int mapY = (int)floor(posY);

    // Avoid division by zero
    float deltaDistX = fabs(dir.x) < 1e-6f ? 1e10f : fabs(1.0f / dir.x);
    float deltaDistY = fabs(dir.y) < 1e-6f ? 1e10f : fabs(1.0f / dir.y);

    float sideDistX;
    float sideDistY;
    int stepX, stepY;

    if (dir.x < 0) { stepX = -1; sideDistX = (posX - mapX) * deltaDistX; }
    else { stepX = 1; sideDistX = (mapX + 1.0f - posX) * deltaDistX; }

    if (dir.y < 0) { stepY = -1; sideDistY = (posY - mapY) * deltaDistY; }
    else { stepY = 1; sideDistY = (mapY + 1.0f - posY) * deltaDistY; }

    float traveled = 0;
    for(int i = 0; i < 50; i++) {
        // Check current tile BEFORE stepping
        if (mapX >= 0 && mapX < mapW && mapY >= 0 && mapY < mapH) {
            if (i > 0) { // Skip first tile to avoid self-intersection
                for (int z = 0; z < mapD; z++) {
                    if (colliderMap[z * mapW * mapH + mapY * mapW + mapX] > 0) return true;
                }
            }
        }

        if (sideDistX < sideDistY) { traveled = sideDistX; sideDistX += deltaDistX; mapX += stepX; }
        else { traveled = sideDistY; sideDistY += deltaDistY; mapY += stepY; }

        if (traveled >= mapDist) break;
        if (mapX < 0 || mapX >= mapW || mapY < 0 || mapY >= mapH) break;
    }
    return false;
}

float3 compute_lighting(float2 worldPos, float z, float2 normal, __global Light* lights, int lightCount, __global const int* colliderMap, int mapW, int mapH, int mapD, float tileWidth, float tileHeight) {
    float3 total = (float3)(0.05f, 0.05f, 0.05f); // Ambient base
    for(int i = 0; i < lightCount; i++) {
        Light l = lights[i];
        float dx = worldPos.x - l.position.x;
        float dy = worldPos.y - l.position.y;
        float distSq = dx*dx + dy*dy;
        float rangeSq = l.range * l.range;
        
        if(distSq < rangeSq) {
            float dist = sqrt(distSq);
            
            // Shadow Check
            if (is_shadowed(worldPos, l.position, normal, colliderMap, mapW, mapH, mapD, tileWidth, tileHeight)) continue;

            float attenuation = 1.0f - (dist / l.range);
            
            if(l.type == 1 && dist > 0.001f) {
                float radDir = l.direction * 3.14159f / 180.0f;
                float2 spotDir = (float2)(cos(radDir), sin(radDir));
                float2 dirToPixel = (float2)(dx / dist, dy / dist);
                float cosTheta = dot(dirToPixel, spotDir);
                float cosCutoff = cos(l.spotAngle * 0.5f * 3.14159f / 180.0f);
                float cosOuterCutoff = cos((l.spotAngle * 0.5f + 5.0f) * 3.14159f / 180.0f);
                float epsilon = cosCutoff - cosOuterCutoff;
                float spotIntensity = clamp((cosTheta - cosOuterCutoff) / epsilon, 0.0f, 1.0f);
                attenuation *= spotIntensity;
            }
            total += l.color.xyz * max(0.0f, attenuation) * l.intensity;
        }
    }
    return total;
}

uchar4 sample_atlas(__global const uchar4* atlas, __global const TextureMetadata* meta, int texIdx, float u, float v) {
    if(texIdx < 0) return (uchar4)(0, 0, 0, 255);
    TextureMetadata m = meta[texIdx];
    int tx = (int)(u * m.width) % m.width;
    int ty = (int)(v * m.height) % m.height;
    if(tx < 0) tx += m.width;
    if(ty < 0) ty += m.height;
    return atlas[m.offset + ty * m.width + tx];
}

__kernel void raycast_kernel(
    const float2 camPos,
    const float camRot,
    const int width,
    const int height,
    const float tileWidth,
    const float tileHeight,
    const int mapW,
    const int mapH,
    const int mapD,
    __global const int* colliderMap,
    __global const int* textureMap,
    __global const TextureMetadata* texMeta,
    __global const uchar4* texAtlas,
    __global const Light* lights,
    const int lightCount,
    __global uchar4* output
) {
    int x = get_global_id(0);
    if(x >= width) return;

    float2 dir = (float2)(cos(camRot), sin(camRot));
    float2 plane = (float2)(cos(camRot + 1.57079f), sin(camRot + 1.57079f)) * 0.66f;

    float cameraX = 2.0f * x / (float)width - 1.0f;
    float rayDirX = dir.x + plane.x * cameraX;
    float rayDirY = dir.y + plane.y * cameraX;

    float posX = camPos.x / tileWidth;
    float posY = camPos.y / tileHeight;

    int mapX = (int)floor(posX);
    int mapY = (int)floor(posY);

    float deltaDistX = fabs(1.0f / rayDirX);
    float deltaDistY = fabs(1.0f / rayDirY);

    float sideDistX;
    float sideDistY;
    int stepX, stepY;

    if (rayDirX < 0) { stepX = -1; sideDistX = (posX - mapX) * deltaDistX; }
    else { stepX = 1; sideDistX = (mapX + 1.0f - posX) * deltaDistX; }

    if (rayDirY < 0) { stepY = -1; sideDistY = (posY - mapY) * deltaDistY; }
    else { stepY = 1; sideDistY = (mapY + 1.0f - posY) * deltaDistY; }

    int hit = 0;
    int side = 0;
    int hitTexIdx = -1;

    for (int i = 0; i < 200; i++) {
        if (sideDistX < sideDistY) { sideDistX += deltaDistX; mapX += stepX; side = 0; }
        else { sideDistY += deltaDistY; mapY += stepY; side = 1; }

        if (mapX < 0 || mapX >= mapW || mapY < 0 || mapY >= mapH) {
            hit = 1;
            hitTexIdx = -2; // Boundary marker
            break;
        }

        for (int z = mapD - 1; z >= 0; z--) {
            int idx = z * mapW * mapH + mapY * mapW + mapX;
            if (colliderMap[idx] > 0) {
                hit = 1;
                hitTexIdx = textureMap[idx];
                break;
            }
        }
        if (hit == 1) break;
    }

    float perpWallDist = 100.0f;
    if (hit == 1) {
        if (side == 0) perpWallDist = (mapX - posX + (1.0f - stepX) / 2.0f) / rayDirX;
        else           perpWallDist = (mapY - posY + (1.0f - stepY) / 2.0f) / rayDirY;
    }

    if (perpWallDist <= 0.0001f) perpWallDist = 0.01f;

    int lineHeight = (int)(height / perpWallDist);
    int drawStart = -lineHeight / 2 + height / 2;
    int drawEnd = lineHeight / 2 + height / 2;
    if (drawStart < 0) drawStart = 0;
    if (drawEnd >= height) drawEnd = height - 1;

    float wallX;
    if (side == 0) wallX = posY + perpWallDist * rayDirY;
    else           wallX = posX + perpWallDist * rayDirX;
    wallX -= floor(wallX);

    float2 worldHitPos = (camPos / tileWidth) + (float2)(rayDirX, rayDirY) * (perpWallDist - 0.01f);
    worldHitPos *= tileWidth;

    // BACKGROUND
    for(int y=0; y<height; y++) output[y * width + x] = (uchar4)(0,0,0,255);

    // WALLS
    if(hit == 1) {
        float2 wallNormal = (side == 0) ? (float2)(-stepX, 0) : (float2)(0, -stepY);
        for (int y = drawStart; y <= drawEnd; y++) {
            float hitZ = (drawEnd - y) / (float)lineHeight * 64.0f;
            float3 light = compute_lighting(worldHitPos, hitZ, wallNormal, lights, lightCount, colliderMap, mapW, mapH, mapD, tileWidth, tileHeight);
            float sh = (side == 1) ? 0.8f : 1.0f;
            
            uchar4 texColor;
            if (hitTexIdx == -2) {
                texColor = (uchar4)(40, 40, 40, 255);
            } else {
                float v = (float)(y - (-lineHeight / 2 + height / 2)) / (float)lineHeight;
                texColor = sample_atlas(texAtlas, texMeta, hitTexIdx, wallX, v);
            }

            output[y * width + x] = (uchar4)((uchar)clamp(texColor.x * sh * light.x, 0.0f, 255.0f), 
                                             (uchar)clamp(texColor.y * sh * light.y, 0.0f, 255.0f), 
                                             (uchar)clamp(texColor.z * sh * light.z, 0.0f, 255.0f), 255);
        }
    }

    // FLOOR & CEILING (Row Casting)
    float floorXWall, floorYWall;
    if (side == 0 && rayDirX > 0) { floorXWall = mapX; floorYWall = mapY + wallX; }
    else if (side == 0 && rayDirX < 0) { floorXWall = mapX + 1.0f; floorYWall = mapY + wallX; }
    else if (side == 1 && rayDirY > 0) { floorXWall = mapX + wallX; floorYWall = mapY; }
    else { floorXWall = mapX + wallX; floorYWall = mapY + 1.0f; }

    for (int y = drawEnd + 1; y < height; y++) {
        float currentDist = height / (2.0f * y - height);
        float weight = currentDist / perpWallDist;

        float currentFloorX = weight * floorXWall + (1.0f - weight) * posX;
        float currentFloorY = weight * floorYWall + (1.0f - weight) * posY;

        int fIdxX = (int)floor(currentFloorX);
        int fIdxY = (int)floor(currentFloorY);
        
        // Clamp for safety
        if(fIdxX < 0) fIdxX = 0; if(fIdxX >= mapW) fIdxX = mapW - 1;
        if(fIdxY < 0) fIdxY = 0; if(fIdxY >= mapH) fIdxY = mapH - 1;
        
        int fTexIdx = textureMap[fIdxY * mapW + fIdxX];

        float u = currentFloorX - floor(currentFloorX);
        float v = currentFloorY - floor(currentFloorY);

        float2 fWorld = (float2)(currentFloorX * tileWidth, currentFloorY * tileHeight);
        
        // Floor
        float3 fLight = compute_lighting(fWorld, 0, (float2)(0,0), lights, lightCount, colliderMap, mapW, mapH, mapD, tileWidth, tileHeight);
        uchar4 fTex = sample_atlas(texAtlas, texMeta, fTexIdx, u, v);
        output[y * width + x] = (uchar4)((uchar)clamp(fTex.x * fLight.x, 0.0f, 255.0f),
                                         (uchar)clamp(fTex.y * fLight.y, 0.0f, 255.0f),
                                         (uchar)clamp(fTex.z * fLight.z, 0.0f, 255.0f), 255);
        
        // Ceiling
        float3 cLight = compute_lighting(fWorld, 64, (float2)(0,0), lights, lightCount, colliderMap, mapW, mapH, mapD, tileWidth, tileHeight);
        output[(height - y) * width + x] = (uchar4)((uchar)clamp(fTex.x * 0.4f * cLight.x, 0.0f, 255.0f),
                                                    (uchar)clamp(fTex.y * 0.4f * cLight.y, 0.0f, 255.0f),
                                                    (uchar)clamp(fTex.z * 0.4f * cLight.z, 0.0f, 255.0f), 255);
    }
}
";
        }

        public override void Render(Vector2 camPos, float camRot, byte[] outputBuffer, List<LightSnapshot> lights)
        {
            if (!_isInitialized || _map == null) return;

            UpdateBuffers(lights);

            int lightCount = lights.Count;
            float tileW = _map.TileWidth;
            float tileH = _map.TileHeight;
            int mW = _map.Width;
            int mH = _map.Height;
            int mD = _map.Depth;

            Vector2 cPos = camPos;
            float cRot = camRot;
            int w = Width;
            int h = Height;

            // Locals are already fixed on stack
            void* pPos = &cPos;
            void* pRot = &cRot;
            void* pW = &w;
            void* pH = &h;
            void* pTW = &tileW;
            void* pTH = &tileH;
            void* pMW = &mW;
            void* pMH = &mH;
            void* pMD = &mD;
            void* pLC = &lightCount;

            // Fields need fixed
            fixed (nint* pMap = &_mapBuffer)
            fixed (nint* pTexMap = &_tileTexMapBuffer)
            fixed (nint* pMeta = &_metadataBuffer)
            fixed (nint* pAtlas = &_atlasBuffer)
            fixed (nint* pLight = &_lightBuffer)
            fixed (nint* pOut = &_outputBuffer)
            {
                _cl.SetKernelArg(_kernel, 0, (nuint)sizeof(Vector2), pPos);
                _cl.SetKernelArg(_kernel, 1, (nuint)sizeof(float), pRot);
                _cl.SetKernelArg(_kernel, 2, (nuint)sizeof(int), pW);
                _cl.SetKernelArg(_kernel, 3, (nuint)sizeof(int), pH);
                _cl.SetKernelArg(_kernel, 4, (nuint)sizeof(float), pTW);
                _cl.SetKernelArg(_kernel, 5, (nuint)sizeof(float), pTH);
                _cl.SetKernelArg(_kernel, 6, (nuint)sizeof(int), pMW);
                _cl.SetKernelArg(_kernel, 7, (nuint)sizeof(int), pMH);
                _cl.SetKernelArg(_kernel, 8, (nuint)sizeof(int), pMD);
                _cl.SetKernelArg(_kernel, 9, (nuint)sizeof(nint), pMap);
                _cl.SetKernelArg(_kernel, 10, (nuint)sizeof(nint), pTexMap);
                _cl.SetKernelArg(_kernel, 11, (nuint)sizeof(nint), pMeta);
                _cl.SetKernelArg(_kernel, 12, (nuint)sizeof(nint), pAtlas);
                _cl.SetKernelArg(_kernel, 13, (nuint)sizeof(nint), pLight);
                _cl.SetKernelArg(_kernel, 14, (nuint)sizeof(int), pLC);
                _cl.SetKernelArg(_kernel, 15, (nuint)sizeof(nint), pOut);
            }

            nuint globalWorkSize = (nuint)Width;
            _cl.EnqueueNdrangeKernel(_queue, _kernel, 1, (nuint*)null, &globalWorkSize, (nuint*)null, 0, (nint*)null, (nint*)null);

            fixed (byte* pBuf = outputBuffer)
            {
                _cl.EnqueueReadBuffer(_queue, _outputBuffer, true, 0, (nuint)(Width * Height * 4), pBuf, 0, (nint*)null, (nint*)null);
            }
        }

        private void UpdateBuffers(List<LightSnapshot> lights)
        {
            if (_map == null) return;

            bool mapStructureChanged = (_map.Width != _lastMapWidth || _map.Height != _lastMapHeight || _map.Depth != _lastMapDepth);
            
            if (mapStructureChanged)
            {
                if (_mapBuffer != 0) _cl.ReleaseMemObject(_mapBuffer);
                if (_tileTexMapBuffer != 0) _cl.ReleaseMemObject(_tileTexMapBuffer);
                
                BuildTextureAtlas();

                int[] colliderGrid = new int[_map.Width * _map.Height * _map.Depth];
                int[] texGrid = new int[_map.Width * _map.Height * _map.Depth];

                for(int z=0; z<_map.Depth; z++)
                    for(int y=0; y<_map.Height; y++)
                        for(int x=0; x<_map.Width; x++)
                        {
                            var tile = _map.GetTile(x, y, z);
                            int idx = z * _map.Width * _map.Height + y * _map.Width + x;
                            colliderGrid[idx] = (tile != null && tile.HasCollider) ? 1 : 0;
                            
                            if (tile != null && tile.Texture != null)
                            {
                                if (_textureToAtlasIndex.TryGetValue(tile.Texture.Handle, out int atlasIdx))
                                    texGrid[idx] = atlasIdx;
                                else
                                    texGrid[idx] = -1;
                            }
                            else texGrid[idx] = -1;
                        }

                int err;
                fixed (int* pCol = colliderGrid)
                {
                    _mapBuffer = _cl.CreateBuffer(_context, MemFlags.ReadOnly | MemFlags.CopyHostPtr, (nuint)(colliderGrid.Length * sizeof(int)), pCol, &err);
                }
                fixed (int* pTex = texGrid)
                {
                    _tileTexMapBuffer = _cl.CreateBuffer(_context, MemFlags.ReadOnly | MemFlags.CopyHostPtr, (nuint)(texGrid.Length * sizeof(int)), pTex, &err);
                }

                _lastMapWidth = _map.Width;
                _lastMapHeight = _map.Height;
                _lastMapDepth = _map.Depth;
            }

            // Light Buffer
            if (_lightBuffer != 0) _cl.ReleaseMemObject(_lightBuffer);
            int errL;
            fixed (LightSnapshot* pLights = CollectionsMarshal.AsSpan(lights))
            {
                _lightBuffer = _cl.CreateBuffer(_context, MemFlags.ReadOnly | MemFlags.CopyHostPtr, (nuint)(lights.Count * sizeof(LightSnapshot)), pLights, &errL);
            }

            // Output Buffer
            if (_outputBuffer == 0)
            {
                int errO;
                _outputBuffer = _cl.CreateBuffer(_context, MemFlags.WriteOnly, (nuint)(Width * Height * 4), null, &errO);
            }
        }

        private void BuildTextureAtlas()
        {
            // Collect unique textures
            var uniqueTextures = new List<Tex2D>();
            var seen = new HashSet<int>();

            for (int z = 0; z < _map.Depth; z++)
                for (int y = 0; y < _map.Height; y++)
                    for (int x = 0; x < _map.Width; x++)
                    {
                        var tile = _map.GetTile(x, y, z);
                        if (tile != null && tile.Texture != null && seen.Add(tile.Texture.Handle))
                        {
                            uniqueTextures.Add(tile.Texture);
                        }
                    }

            _textureToAtlasIndex.Clear();
            List<byte> atlasData = new List<byte>();
            List<TextureMetadata> metaList = new List<TextureMetadata>();

            int currentOffset = 0;
            for (int i = 0; i < uniqueTextures.Count; i++)
            {
                var tex = uniqueTextures[i];
                _textureToAtlasIndex[tex.Handle] = i;

                byte[] pixels = tex.GetPixelData();
                atlasData.AddRange(pixels);

                metaList.Add(new TextureMetadata
                {
                    Width = tex.Width,
                    Height = tex.Height,
                    Offset = currentOffset,
                    Padding = 0
                });

                currentOffset += (tex.Width * tex.Height); // offset is in uchar4
            }

            if (_atlasBuffer != 0) _cl.ReleaseMemObject(_atlasBuffer);
            if (_metadataBuffer != 0) _cl.ReleaseMemObject(_metadataBuffer);

            int err;
            if (atlasData.Count > 0)
            {
                byte[] atlasArr = atlasData.ToArray();
                fixed (byte* pAtlas = atlasArr)
                {
                    _atlasBuffer = _cl.CreateBuffer(_context, MemFlags.ReadOnly | MemFlags.CopyHostPtr, (nuint)atlasArr.Length, pAtlas, &err);
                }
                fixed (TextureMetadata* pMeta = CollectionsMarshal.AsSpan(metaList))
                {
                    _metadataBuffer = _cl.CreateBuffer(_context, MemFlags.ReadOnly | MemFlags.CopyHostPtr, (nuint)(metaList.Count * sizeof(TextureMetadata)), pMeta, &err);
                }
            }
            else
            {
                _atlasBuffer = _cl.CreateBuffer(_context, MemFlags.ReadOnly, 16, null, &err);
                _metadataBuffer = _cl.CreateBuffer(_context, MemFlags.ReadOnly, 16, null, &err);
            }
        }

        public override void Dispose()
        {
            if (!_isInitialized) return;

            if (_mapBuffer != 0) _cl.ReleaseMemObject(_mapBuffer);
            if (_lightBuffer != 0) _cl.ReleaseMemObject(_lightBuffer);
            if (_outputBuffer != 0) _cl.ReleaseMemObject(_outputBuffer);
            if (_atlasBuffer != 0) _cl.ReleaseMemObject(_atlasBuffer);
            if (_metadataBuffer != 0) _cl.ReleaseMemObject(_metadataBuffer);
            if (_tileTexMapBuffer != 0) _cl.ReleaseMemObject(_tileTexMapBuffer);

            if (_kernel != 0) _cl.ReleaseKernel(_kernel);
            if (_program != 0) _cl.ReleaseProgram(_program);
            if (_queue != 0) _cl.ReleaseCommandQueue(_queue);
            if (_context != 0) _cl.ReleaseContext(_context);
            
            _isInitialized = false;
        }
    }
}

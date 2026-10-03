using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Virtual3D.Core;
using Virtual3D.Draw.Raycast;
using OpenTK.Mathematics;
using Silk.NET.OpenCL;

namespace Virtual3D.World
{
    public unsafe class MapAccelerator : IDisposable
    {
        private GameMap _map;
        private CL _cl;
        private nint _device;
        private nint _context;
        private nint _queue;
        private nint _program;
        private nint _kernel;

        private bool _isGpuInitialized = false;

        // GPU Buffers for Map Data
        private nint _tileColliderBuffer;
        private nint _spriteBuffer;
        
        // GPU Buffers for Batching
        private nint _rayStartBuffer;
        private nint _rayEndBuffer;
        private nint _resultsBuffer;

        private int _lastMapRevision = -1;
        private byte[]? _cpuTileGrid;
        private int _mapW, _mapH;
        private float _tileW, _tileH;

        // GPU Buffer Reuse
        private nint _gpuStartsBuffer;
        private nint _gpuEndsBuffer;
        private nint _gpuResultsBuffer;
        private int _gpuBufferSize = 0;

        public MapAccelerator(GameMap map)
        {
            _map = map;
            _cl = CL.GetApi();
            TryInitializeOpenCL();
        }

        private void TryInitializeOpenCL()
        {
            try
            {
                uint platformCount = 0;
                _cl.GetPlatformIDs(0, (nint*)null, &platformCount);
                if (platformCount == 0) return;

                nint[] platforms = new nint[platformCount];
                fixed (nint* pPlatforms = platforms) _cl.GetPlatformIDs(platformCount, pPlatforms, (uint*)null);

                foreach (var p in platforms)
                {
                    uint deviceCount = 0;
                    _cl.GetDeviceIDs(p, DeviceType.Gpu, 0, (nint*)null, &deviceCount);
                    if (deviceCount > 0)
                    {
                        nint[] devices = new nint[deviceCount];
                        fixed (nint* pDevices = devices) _cl.GetDeviceIDs(p, DeviceType.Gpu, deviceCount, pDevices, (uint*)null);
                        _device = devices[0];
                        break;
                    }
                }

                if (_device == 0) return;

                int err;
                fixed (nint* pDev = &_device)
                {
                    _context = _cl.CreateContext((nint*)null, 1, pDev, default(NotifyCallback), null, &err);
                }
                _queue = _cl.CreateCommandQueueWithProperties(_context, _device, (QueueProperties*)null, &err);

                string source = GetKernelSource();
                byte[] srcBytes = System.Text.Encoding.UTF8.GetBytes(source);
                fixed (byte* pSrc = srcBytes)
                {
                    byte*[] srcArrays = { pSrc };
                    nuint length = (nuint)srcBytes.Length;
                    fixed (byte** ppSrc = srcArrays)
                    {
                        _program = _cl.CreateProgramWithSource(_context, 1, ppSrc, &length, &err);
                    }
                }

                fixed (nint* pDev = &_device)
                {
                    _cl.BuildProgram(_program, 1, pDev, (byte*)null, default(ObjectNotifyCallback), null);
                }

                _kernel = _cl.CreateKernel(_program, "batch_raycast", &err);

                _isGpuInitialized = true;
                Console.WriteLine("[MapAccelerator] OpenCL GPU acceleration initialized.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[MapAccelerator] Failed to initialize OpenCL: {ex.Message}");
                _isGpuInitialized = false;
            }
        }

        private string GetKernelSource()
        {
            return @"
typedef struct {
    float2 hitPoint;
    float2 hitNormal;
    float fraction;
    int hitType;
    int hitIndex;
    int padding; // Align to 32 bytes
} RayHit;

__kernel void batch_raycast(
    __global const float2* starts,
    __global const float2* ends,
    __global const int* tileGrid,
    int mapW, int mapH,
    float tileW, float tileH,
    __global RayHit* results,
    int rayCount)
{
    int id = get_global_id(0);
    if (id >= rayCount) return;

    float2 start = starts[id];
    float2 end = ends[id];
    float2 dir = end - start;
    float dist = length(dir);
    if (dist < 0.0001f) {
        results[id].hitType = 0;
        return;
    }
    dir /= dist;

    // DDA Setup
    float2 pos = start / (float2)(tileW, tileH);
    int mapX = (int)floor(pos.x);
    int mapY = (int)floor(pos.y);

    // Guard against division by zero
    float2 deltaDist;
    deltaDist.x = (dir.x == 0.0f) ? 1e10f : fabs(1.0f / dir.x);
    deltaDist.y = (dir.y == 0.0f) ? 1e10f : fabs(1.0f / dir.y);

    int stepX = (dir.x < 0) ? -1 : 1;
    int stepY = (dir.y < 0) ? -1 : 1;

    float2 sideDist;
    sideDist.x = (dir.x < 0) ? (pos.x - mapX) * deltaDist.x : (mapX + 1.0f - pos.x) * deltaDist.x;
    sideDist.y = (dir.y < 0) ? (pos.y - mapY) * deltaDist.y : (mapY + 1.0f - pos.y) * deltaDist.y;

    int hit = 0;
    int side = 0;
    float maxDistTiles = dist / tileW;

    // Initial check
    if (mapX >= 0 && mapX < mapW && mapY >= 0 && mapY < mapH) {
        if (tileGrid[mapY * mapW + mapX] == 1) {
            results[id].hitPoint = start;
            results[id].hitNormal = -dir;
            results[id].fraction = 0;
            results[id].hitType = 1;
            results[id].hitIndex = mapY * mapW + mapX;
            return;
        }
    }

    // Traversal
    for (int i=0; i < 256; i++) { // Max steps to prevent TDR
        if (sideDist.x < sideDist.y) {
            sideDist.x += deltaDist.x;
            mapX += stepX;
            side = 0;
        } else {
            sideDist.y += deltaDist.y;
            mapY += stepY;
            side = 1;
        }

        if (mapX < 0 || mapX >= mapW || mapY < 0 || mapY >= mapH) break;
        
        float currentDist = (side == 0) ? (sideDist.x - deltaDist.x) : (sideDist.y - deltaDist.y);
        if (currentDist > maxDistTiles) break;

        if (tileGrid[mapY * mapW + mapX] == 1) {
            hit = 1;
            break;
        }
    }

    if (hit == 1) {
        float perpWallDist = (side == 0) ? (sideDist.x - deltaDist.x) : (sideDist.y - deltaDist.y);
        results[id].hitPoint = start + dir * (perpWallDist * tileW);
        results[id].hitNormal = (side == 0) ? (float2)(-stepX, 0) : (float2)(0, -stepY);
        results[id].fraction = perpWallDist * tileW / dist;
        results[id].hitType = 1;
        results[id].hitIndex = mapY * mapW + mapX;
    } else {
        results[id].hitType = 0;
    }
}
";
        }

        public void BatchRaycast(Vector2[] starts, Vector2[] ends, GameMap.RayCastResult?[] results)
        {
            if (_map.RaycastMode == RaycastMode.Gpu && _isGpuInitialized)
            {
                RunGpuBatch(starts, ends, results);
            }
            else
            {
                RunCpuBatch(starts, ends, results);
            }
        }

        public GameMap.RayCastResult? Raycast(Vector2 start, Vector2 end)
        {
            var starts = new Vector2[] { start };
            var ends = new Vector2[] { end };
            var results = new GameMap.RayCastResult?[1];
            BatchRaycast(starts, ends, results);
            return results[0];
        }

        private void RunCpuBatch(Vector2[] starts, Vector2[] ends, GameMap.RayCastResult?[] results)
        {
            UpdateMapBuffers();
            if (_cpuTileGrid == null) return;

            EngineJobSystem.ParallelFor(starts.Length, i =>
            {
                results[i] = CastCpuRay(starts[i], ends[i]);
            });
        }

        private GameMap.RayCastResult? CastCpuRay(Vector2 start, Vector2 end)
        {
            Vector2 dir = end - start;
            float dist = dir.Length;
            if (dist < 0.0001f) return null;
            dir /= dist;

            float posX = start.X / _tileW;
            float posY = start.Y / _tileH;
            int mapX = (int)Math.Floor(posX);
            int mapY = (int)Math.Floor(posY);

            float deltaDistX = Math.Abs(1.0f / dir.X);
            float deltaDistY = Math.Abs(1.0f / dir.Y);

            int stepX = (dir.X < 0) ? -1 : 1;
            int stepY = (dir.Y < 0) ? -1 : 1;

            float sideDistX = (dir.X < 0) ? (posX - mapX) * deltaDistX : (mapX + 1.0f - posX) * deltaDistX;
            float sideDistY = (dir.Y < 0) ? (posY - mapY) * deltaDistY : (mapY + 1.0f - posY) * deltaDistY;

            int side = 0;
            float maxDistTiles = dist / _tileW;

            while (true)
            {
                if (sideDistX < sideDistY)
                {
                    sideDistX += deltaDistX;
                    mapX += stepX;
                    side = 0;
                }
                else
                {
                    sideDistY += deltaDistY;
                    mapY += stepY;
                    side = 1;
                }

                if (mapX < 0 || mapX >= _mapW || mapY < 0 || mapY >= _mapH) break;
                
                float currentDist = (side == 0) ? (sideDistX - deltaDistX) : (sideDistY - deltaDistY);
                if (currentDist > maxDistTiles) break;

                if (_cpuTileGrid[mapY * _mapW + mapX] == 1)
                {
                    float perpWallDist = (side == 0) ? (sideDistX - deltaDistX) : (sideDistY - deltaDistY);
                    return new GameMap.RayCastResult
                    {
                        HitPoint = start + dir * (perpWallDist * _tileW),
                        HitNormal = (side == 0) ? new Vector2(-stepX, 0) : new Vector2(0, -stepY),
                        Fraction = perpWallDist * _tileW / dist
                    };
                }
            }

            return null;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 8)]
        struct RayHitGPU
        {
            public Vector2 HitPoint;
            public Vector2 HitNormal;
            public float Fraction;
            public int HitType;
            public int HitIndex;
            public int Padding; // Pad to 32 bytes
        }

        private void RunGpuBatch(Vector2[] starts, Vector2[] ends, GameMap.RayCastResult?[] results)
        {
            int count = starts.Length;
            if (count == 0) return;

            UpdateMapBuffers();
            if (!_isGpuInitialized) return;

            // Ensure buffers are large enough
            if (_gpuBufferSize < count)
            {
                if (_gpuStartsBuffer != 0) _cl.ReleaseMemObject(_gpuStartsBuffer);
                if (_gpuEndsBuffer != 0) _cl.ReleaseMemObject(_gpuEndsBuffer);
                if (_gpuResultsBuffer != 0) _cl.ReleaseMemObject(_gpuResultsBuffer);

                // Pre-allocate a bit more to avoid frequent resizing
                int newSize = Math.Max(count, _gpuBufferSize * 2);
                newSize = Math.Max(newSize, 4096);

                _gpuStartsBuffer = _cl.CreateBuffer(_context, MemFlags.ReadWrite, (nuint)(sizeof(Vector2) * newSize), (void*)null, (int*)null);
                _gpuEndsBuffer = _cl.CreateBuffer(_context, MemFlags.ReadWrite, (nuint)(sizeof(Vector2) * newSize), (void*)null, (int*)null);
                _gpuResultsBuffer = _cl.CreateBuffer(_context, MemFlags.ReadWrite, (nuint)(sizeof(RayHitGPU) * newSize), (void*)null, (int*)null);
                _gpuBufferSize = newSize;
            }

            // 1. Upload Data
            fixed (Vector2* pS = starts, pE = ends)
            {
                _cl.EnqueueWriteBuffer(_queue, _gpuStartsBuffer, true, 0, (nuint)(sizeof(Vector2) * count), pS, 0, (nint*)null, (nint*)null);
                _cl.EnqueueWriteBuffer(_queue, _gpuEndsBuffer, true, 0, (nuint)(sizeof(Vector2) * count), pE, 0, (nint*)null, (nint*)null);
            }

            // 2. Set Arguments
            int mapW = _mapW;
            int mapH = _mapH;
            float tileW = _tileW;
            float tileH = _tileH;
            
            nint startB = _gpuStartsBuffer;
            nint endB = _gpuEndsBuffer;
            nint colB = _tileColliderBuffer;
            nint resB = _gpuResultsBuffer;

            _cl.SetKernelArg(_kernel, 0, (nuint)sizeof(nint), &startB);
            _cl.SetKernelArg(_kernel, 1, (nuint)sizeof(nint), &endB);
            _cl.SetKernelArg(_kernel, 2, (nuint)sizeof(nint), &colB);
            _cl.SetKernelArg(_kernel, 3, (nuint)sizeof(int), &mapW);
            _cl.SetKernelArg(_kernel, 4, (nuint)sizeof(int), &mapH);
            _cl.SetKernelArg(_kernel, 5, (nuint)sizeof(float), &tileW);
            _cl.SetKernelArg(_kernel, 6, (nuint)sizeof(float), &tileH);
            _cl.SetKernelArg(_kernel, 7, (nuint)sizeof(nint), &resB);
            _cl.SetKernelArg(_kernel, 8, (nuint)sizeof(int), &count);

            // 3. Execute
            nuint globalWorkSize = (nuint)count;
            _cl.EnqueueNdrangeKernel(_queue, _kernel, 1, (nuint*)null, &globalWorkSize, (nuint*)null, 0, (nint*)null, (nint*)null);

            // 4. Readback
            RayHitGPU[] hitData = new RayHitGPU[count];
            fixed (RayHitGPU* pHit = hitData)
            {
                _cl.EnqueueReadBuffer(_queue, _gpuResultsBuffer, true, 0, (nuint)(sizeof(RayHitGPU) * count), pHit, 0, (nint*)null, (nint*)null);
            }

            // 5. Convert
            for (int i = 0; i < count; i++)
            {
                if (hitData[i].HitType > 0)
                {
                    results[i] = new GameMap.RayCastResult
                    {
                        HitPoint = hitData[i].HitPoint,
                        HitNormal = hitData[i].HitNormal,
                        Fraction = hitData[i].Fraction
                    };
                }
                else
                {
                    results[i] = null;
                }
            }
        }

        private void UpdateMapBuffers()
        {
            if (_cpuTileGrid == null || _lastMapRevision != _map.Revision)
            {
                _mapW = _map.Width;
                _mapH = _map.Height;
                _tileW = _map.TileWidth;
                _tileH = _map.TileHeight;

                _cpuTileGrid = new byte[_mapW * _mapH];
                for (int y = 0; y < _mapH; y++)
                {
                    for (int x = 0; x < _mapW; x++)
                    {
                        bool blocked = false;
                        for (int z = 0; z < _map.Depth; z++)
                        {
                            var tile = _map.GetTile(x, y, z);
                            if (tile != null && tile.HasCollider) { blocked = true; break; }
                        }
                        _cpuTileGrid[y * _mapW + x] = (byte)(blocked ? 1 : 0);
                    }
                }

                if (_isGpuInitialized)
                {
                    if (_tileColliderBuffer != 0) _cl.ReleaseMemObject(_tileColliderBuffer);
                    
                    int[] collidersInt = new int[_cpuTileGrid.Length];
                    for(int i=0; i<collidersInt.Length; i++) collidersInt[i] = _cpuTileGrid[i];

                    nuint size = (nuint)(sizeof(int) * collidersInt.Length);
                    fixed (int* pCol = collidersInt)
                    {
                        _tileColliderBuffer = _cl.CreateBuffer(_context, MemFlags.ReadOnly | MemFlags.CopyHostPtr, size, pCol, (int*)null);
                    }
                }
                _lastMapRevision = _map.Revision;
            }
        }

        public void Dispose()
        {
            if (_isGpuInitialized)
            {
                if (_tileColliderBuffer != 0) _cl.ReleaseMemObject(_tileColliderBuffer);
                if (_gpuStartsBuffer != 0) _cl.ReleaseMemObject(_gpuStartsBuffer);
                if (_gpuEndsBuffer != 0) _cl.ReleaseMemObject(_gpuEndsBuffer);
                if (_gpuResultsBuffer != 0) _cl.ReleaseMemObject(_gpuResultsBuffer);
                
                _cl.ReleaseKernel(_kernel);
                _cl.ReleaseProgram(_program);
                _cl.ReleaseCommandQueue(_queue);
                _cl.ReleaseContext(_context);
            }
        }
    }
}

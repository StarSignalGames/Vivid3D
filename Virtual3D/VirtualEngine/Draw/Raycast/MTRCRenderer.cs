using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.World;
using OpenTK.Mathematics;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace Virtual3D.Draw.Raycast
{
    public class MTRCRenderer : RCRenderer
    {
        private ConcurrentDictionary<int, byte[]> _textureCache = new ConcurrentDictionary<int, byte[]>();
        private ConcurrentDictionary<int, (int w, int h)> _textureSizes = new ConcurrentDictionary<int, (int w, int h)>();

        public MTRCRenderer(int width, int height) : base(width, height) { }

        public override void SetMap(GameMap map)
        {
            base.SetMap(map);
            _textureCache.Clear();
            _textureSizes.Clear();
        }

        private (byte[] data, int w, int h) GetTextureData(Tex2D tex)
        {
            if (_textureCache.TryGetValue(tex.Handle, out byte[]? data) && 
                _textureSizes.TryGetValue(tex.Handle, out (int w, int h) size))
            {
                return (data, size.w, size.h);
            }

            // Only lock for the actual data fetching
            data = tex.GetPixelData();
            _textureCache[tex.Handle] = data;
            _textureSizes[tex.Handle] = (tex.Width, tex.Height);
            return (data, tex.Width, tex.Height);
        }

        public override void Render(Vector2 camPos, float camRot, byte[] outputBuffer, List<LightSnapshot> lights)
        {
            if (_map == null) return;

            // 1. Single-threaded pre-fetch of all textures in map to avoid race conditions (GL calls)
            for (int z = 0; z < _map.Depth; z++)
                for (int y = 0; y < _map.Height; y++)
                    for (int x = 0; x < _map.Width; x++)
                    {
                        var tile = _map.GetTile(x, y, z);
                        if (tile != null && tile.Texture != null) GetTextureData(tile.Texture);
                    }

            float tileWidth = _map.TileWidth;
            float tileHeight = _map.TileHeight;

            Vector2 dir = new Vector2((float)Math.Cos(camRot), (float)Math.Sin(camRot));
            Vector2 plane = new Vector2((float)Math.Cos(camRot + MathHelper.PiOver2), (float)Math.Sin(camRot + MathHelper.PiOver2)) * 0.66f;

            EngineJobSystem.ParallelFor(Width, x =>
            {
                float cameraX = 2 * x / (float)Width - 1;
                float rayDirX = dir.X + plane.X * cameraX;
                float rayDirY = dir.Y + plane.Y * cameraX;

                float posX = camPos.X / tileWidth;
                float posY = camPos.Y / tileHeight;

                int mapX = (int)Math.Floor(posX);
                int mapY = (int)Math.Floor(posY);

                float deltaDistX = (float)Math.Abs(1 / rayDirX);
                float deltaDistY = (float)Math.Abs(1 / rayDirY);

                float sideDistX;
                float sideDistY;
                int stepX, stepY;

                if (rayDirX < 0)
                {
                    stepX = -1;
                    sideDistX = (posX - mapX) * deltaDistX;
                }
                else
                {
                    stepX = 1;
                    sideDistX = (mapX + 1.0f - posX) * deltaDistX;
                }

                if (rayDirY < 0)
                {
                    stepY = -1;
                    sideDistY = (posY - mapY) * deltaDistY;
                }
                else
                {
                    stepY = 1;
                    sideDistY = (mapY + 1.0f - posY) * deltaDistY;
                }

                int hit = 0;
                int side = 0;
                GameTile? hitTile = null;

                // DDA Loop
                for (int i = 0; i < 500; i++)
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

                    if (mapX < 0 || mapX >= _map.Width || mapY < 0 || mapY >= _map.Height)
                    {
                        hit = 1;
                        break;
                    }

                    for (int z = _map.Depth - 1; z >= 0; z--)
                    {
                        var tile = _map.GetTile(mapX, mapY, z);
                        if (tile != null && tile.HasCollider)
                        {
                            hit = 1;
                            hitTile = tile;
                            break;
                        }
                    }
                    if (hit == 1) break;
                }

                float perpWallDist;
                if (hit == 1)
                {
                    if (side == 0) perpWallDist = (mapX - posX + (1 - stepX) / 2.0f) / rayDirX;
                    else           perpWallDist = (mapY - posY + (1 - stepY) / 2.0f) / rayDirY;
                }
                else
                {
                    perpWallDist = 100.0f;
                }

                if (perpWallDist <= 0.0001f || float.IsNaN(perpWallDist)) perpWallDist = 0.01f;

                int lineHeight = (int)(Height / perpWallDist);
                int drawStart = -lineHeight / 2 + Height / 2;
                if (drawStart < 0) drawStart = 0;
                int drawEnd = lineHeight / 2 + Height / 2;
                if (drawEnd >= Height) drawEnd = Height - 1;

                float wallX;
                if (side == 0) wallX = posY + perpWallDist * rayDirY;
                else           wallX = posX + perpWallDist * rayDirX;
                wallX -= (float)Math.Floor(wallX);

                // Calculate world hit position for lighting
                Vector2 worldHitPos = (camPos / tileWidth) + (new Vector2(rayDirX, rayDirY) * perpWallDist);
                worldHitPos *= tileWidth;

                // CLEAR BACKGROUND
                for (int y = 0; y < Height; y++)
                {
                    int oIdx = (y * Width + x) * 4;
                    outputBuffer[oIdx + 0] = 0;
                    outputBuffer[oIdx + 1] = 0;
                    outputBuffer[oIdx + 2] = 0;
                    outputBuffer[oIdx + 3] = 255;
                }

                if (hit == 1)
                {
                    if (hitTile != null && hitTile.Texture != null)
                    {
                        var (texPixels, texW, texH) = GetTextureData(hitTile.Texture);

                        int texX = (int)(wallX * (float)texW);
                        if (side == 0 && rayDirX > 0) texX = texW - texX - 1;
                        if (side == 1 && rayDirY < 0) texX = texW - texX - 1;

                        float stepSize = 1.0f * texH / lineHeight;
                        float texPos = (drawStart - Height / 2 + lineHeight / 2) * stepSize;
                        float sh = (side == 1) ? 0.8f : 1.0f;

                        for (int y = drawStart; y <= drawEnd; y++)
                        {
                            int texY = (int)texPos % texH;
                            if (texY < 0) texY = 0;
                            texPos += stepSize;

                            float hitZ = (float)(drawEnd - y) / lineHeight * 64.0f;
                            Vector2 wallNormal = (side == 0) ? new Vector2(-stepX, 0) : new Vector2(0, -stepY);
                            Vector3 light = ComputeLighting(worldHitPos, hitZ, wallNormal, lights);

                            int pixelIdx = (texY * texW + texX) * 4;
                            int outIdx = (y * Width + x) * 4;

                            outputBuffer[outIdx + 0] = (byte)Math.Clamp(texPixels[pixelIdx + 0] * sh * light.X, 0, 255);
                            outputBuffer[outIdx + 1] = (byte)Math.Clamp(texPixels[pixelIdx + 1] * sh * light.Y, 0, 255);
                            outputBuffer[outIdx + 2] = (byte)Math.Clamp(texPixels[pixelIdx + 2] * sh * light.Z, 0, 255);
                            outputBuffer[outIdx + 3] = 255;
                        }
                    }
                    else
                    {
                        for (int y = drawStart; y <= drawEnd; y++)
                        {
                            float hitZ = (float)(drawEnd - y) / lineHeight * 64.0f;
                            Vector2 wallNormal = (side == 0) ? new Vector2(-stepX, 0) : new Vector2(0, -stepY);
                            Vector3 light = ComputeLighting(worldHitPos, hitZ, wallNormal, lights);
                            int outIdx = (y * Width + x) * 4;
                            outputBuffer[outIdx + 0] = (byte)Math.Clamp(40 * light.X, 0, 255);
                            outputBuffer[outIdx + 1] = (byte)Math.Clamp(40 * light.Y, 0, 255);
                            outputBuffer[outIdx + 2] = (byte)Math.Clamp(40 * light.Z, 0, 255);
                            outputBuffer[outIdx + 3] = 255;
                        }
                    }
                }

                // FLOOR & CEILING
                float floorXWall, floorYWall;
                if (side == 0 && rayDirX > 0) { floorXWall = mapX; floorYWall = mapY + wallX; }
                else if (side == 0 && rayDirX < 0) { floorXWall = mapX + 1.0f; floorYWall = mapY + wallX; }
                else if (side == 1 && rayDirY > 0) { floorXWall = mapX + wallX; floorYWall = mapY; }
                else { floorXWall = mapX + wallX; floorYWall = mapY + 1.0f; }

                for (int y = drawEnd + 1; y < Height; y++)
                {
                    float currentDist = Height / (2.0f * y - Height);
                    float weight = currentDist / perpWallDist;

                    float currentFloorX = weight * floorXWall + (1.0f - weight) * posX;
                    float currentFloorY = weight * floorYWall + (1.0f - weight) * posY;

                    int fMapX = (int)Math.Floor(currentFloorX);
                    int fMapY = (int)Math.Floor(currentFloorY);

                    int oIdx = (y * Width + x) * 4;
                    int cIdx = ((Height - y) * Width + x) * 4;

                    if (fMapX >= 0 && fMapX < _map.Width && fMapY >= 0 && fMapY < _map.Height)
                    {
                        var fTile = _map.GetTile(fMapX, fMapY, 0);
                        if (fTile != null && fTile.Texture != null)
                        {
                            var (fTex, fw, fh) = GetTextureData(fTile.Texture);
                            int fx = (int)((currentFloorX - fMapX) * fw) % fw;
                            int fy = (int)((currentFloorY - fMapY) * fh) % fh;

                            Vector2 fWorld = new Vector2(currentFloorX * tileWidth, currentFloorY * tileHeight);
                            Vector3 fLight = ComputeLighting(fWorld, 0, Vector2.Zero, lights);
                            int pIdx = (fy * fw + fx) * 4;

                            outputBuffer[oIdx + 0] = (byte)Math.Clamp(fTex[pIdx + 0] * fLight.X, 0, 255);
                            outputBuffer[oIdx + 1] = (byte)Math.Clamp(fTex[pIdx + 1] * fLight.Y, 0, 255);
                            outputBuffer[oIdx + 2] = (byte)Math.Clamp(fTex[pIdx + 2] * fLight.Z, 0, 255);
                            outputBuffer[oIdx + 3] = 255;

                            Vector3 cLight = ComputeLighting(fWorld, 64, Vector2.Zero, lights);
                            outputBuffer[cIdx + 0] = (byte)Math.Clamp(fTex[pIdx + 0] * 0.4f * cLight.X, 0, 255);
                            outputBuffer[cIdx + 1] = (byte)Math.Clamp(fTex[pIdx + 1] * 0.4f * cLight.Y, 0, 255);
                            outputBuffer[cIdx + 2] = (byte)Math.Clamp(fTex[pIdx + 2] * 0.4f * cLight.Z, 0, 255);
                            outputBuffer[cIdx + 3] = 255;
                        }
                        else
                        {
                            // Fallback solid floor/ceiling color
                            Vector2 fWorld = new Vector2(currentFloorX * tileWidth, currentFloorY * tileHeight);
                            Vector3 fLight = ComputeLighting(fWorld, 0, Vector2.Zero, lights);
                            outputBuffer[oIdx + 0] = (byte)Math.Clamp(20 * fLight.X, 0, 255);
                            outputBuffer[oIdx + 1] = (byte)Math.Clamp(20 * fLight.Y, 0, 255);
                            outputBuffer[oIdx + 2] = (byte)Math.Clamp(20 * fLight.Z, 0, 255);
                            outputBuffer[oIdx + 3] = 255;

                            Vector3 cLight = ComputeLighting(fWorld, 64, Vector2.Zero, lights);
                            outputBuffer[cIdx + 0] = (byte)Math.Clamp(10 * cLight.X, 0, 255);
                            outputBuffer[cIdx + 1] = (byte)Math.Clamp(10 * cLight.Y, 0, 255);
                            outputBuffer[cIdx + 2] = (byte)Math.Clamp(10 * cLight.Z, 0, 255);
                            outputBuffer[cIdx + 3] = 255;
                        }
                    }
                }
            });
        }

        private Vector3 ComputeLighting(Vector2 worldPos, float z, Vector2 normal, List<LightSnapshot> lights)
        {
            Vector3 total = new Vector3(0.05f, 0.05f, 0.05f); // Ambient base
            foreach (var l in lights)
            {
                float dx = worldPos.X - l.Position.X;
                float dy = worldPos.Y - l.Position.Y;
                float distSq = dx * dx + dy * dy;
                float rangeSq = l.Range * l.Range;

                if (distSq < rangeSq)
                {
                    float dist = (float)Math.Sqrt(distSq);
                    
                    // Shadow Check
                    if (IsShadowed(worldPos, l.Position, normal)) continue;

                    float attenuation = (1.0f - (dist / l.Range));

                    if (l.Type == Virtual3D.World.LightType.Spot && dist > 0.001f)
                    {
                        float radDir = MathHelper.DegreesToRadians(l.Direction);
                        Vector2 spotDir = new Vector2((float)Math.Cos(radDir), (float)Math.Sin(radDir));
                        Vector2 dirToPixel = new Vector2(dx / dist, dy / dist);
                        float cosTheta = Vector2.Dot(dirToPixel, spotDir);
                        float cosCutoff = (float)Math.Cos(MathHelper.DegreesToRadians(l.SpotAngle * 0.5f));
                        float cosOuterCutoff = (float)Math.Cos(MathHelper.DegreesToRadians(l.SpotAngle * 0.5f + 5.0f));
                        float epsilon = cosCutoff - cosOuterCutoff;
                        float spotIntensity = Math.Clamp((cosTheta - cosOuterCutoff) / epsilon, 0.0f, 1.0f);
                        attenuation *= spotIntensity;
                    }

                    total += l.Color.Xyz * Math.Max(0, attenuation) * l.Intensity;
                }
            }
            return total;
        }

        private bool IsShadowed(Vector2 from, Vector2 to, Vector2 normal)
        {
            if (_map == null) return false;

            float tileWidth = _map.TileWidth;
            float tileHeight = _map.TileHeight;

            Vector2 dir = to - from;
            float distance = dir.Length;
            if (distance < 1.0f) return false; // Too close to shadow
            dir /= distance;
            
            // Bias: Push start point slightly away from the exact wall edge using the surface normal
            // and slightly towards the light source to navigate discrete map cells correctly.
            Vector2 start = (from + normal * 0.1f + dir * 0.05f) / new Vector2(tileWidth, tileHeight);
            float mapDist = distance / tileWidth;

            float posX = start.X;
            float posY = start.Y;
            int mapX = (int)Math.Floor(posX);
            int mapY = (int)Math.Floor(posY);

            // Avoid division by zero
            float deltaDistX = (float)Math.Abs(dir.X) < 1e-6f ? 1e10f : (float)Math.Abs(1 / dir.X);
            float deltaDistY = (float)Math.Abs(dir.Y) < 1e-6f ? 1e10f : (float)Math.Abs(1 / dir.Y);

            float sideDistX;
            float sideDistY;
            int stepX, stepY;

            if (dir.X < 0) { stepX = -1; sideDistX = (posX - mapX) * deltaDistX; }
            else { stepX = 1; sideDistX = (mapX + 1.0f - posX) * deltaDistX; }

            if (dir.Y < 0) { stepY = -1; sideDistY = (posY - mapY) * deltaDistY; }
            else { stepY = 1; sideDistY = (mapY + 1.0f - posY) * deltaDistY; }

            float traveled = 0;
            for (int i = 0; i < 50; i++) // Shadow steps can be fewer
            {
                // Check current tile BEFORE stepping
                if (mapX >= 0 && mapX < _map.Width && mapY >= 0 && mapY < _map.Height)
                {
                    // Don't check the VERY FIRST tile if we are on a wall surface, 
                    // because the bias might not be enough to get out of it but we want to skip it anyway.
                    // But we MUST check it if we are on floor/ceiling.
                    // Actually, a simpler way: Check if the collision tile is NOT the one we started at if traveled is very small.
                    
                    bool skipCurrent = (i == 0); // Skip first tile to avoid self-intersection on the originating wall
                    
                    if (!skipCurrent)
                    {
                        for (int z = 0; z < _map.Depth; z++)
                        {
                            var tile = _map.GetTile(mapX, mapY, z);
                            if (tile != null && tile.HasCollider) return true;
                        }
                    }
                }

                if (sideDistX < sideDistY)
                {
                    traveled = sideDistX;
                    sideDistX += deltaDistX;
                    mapX += stepX;
                }
                else
                {
                    traveled = sideDistY;
                    sideDistY += deltaDistY;
                    mapY += stepY;
                }

                if (traveled >= mapDist) break;
                if (mapX < 0 || mapX >= _map.Width || mapY < 0 || mapY >= _map.Height) break;
            }
            return false;
        }
    }
}

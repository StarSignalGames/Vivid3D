using Virtual3D.Draw;
using Virtual3D.World;
using OpenTK.Mathematics;
using System;
using System.Collections.Generic;

namespace VirtualEditor.Utils
{
    public class RCMapRenderer
    {
        public int Width { get; } = 640;
        public int Height { get; } = 480;

        private GameMap? _map;
        private Dictionary<int, byte[]> _textureCache = new Dictionary<int, byte[]>();
        private Dictionary<int, (int w, int h)> _textureSizes = new Dictionary<int, (int w, int h)>();

        public RCMapRenderer() { }

        public void SetMap(GameMap map)
        {
            _map = map;
            _textureCache.Clear();
            _textureSizes.Clear();
        }

        private byte[] GetTexturePixels(Tex2D tex)
        {
            if (_textureCache.TryGetValue(tex.Handle, out byte[]? cached)) return cached;
            
            byte[] data = tex.GetPixelData();
            _textureCache[tex.Handle] = data;
            _textureSizes[tex.Handle] = (tex.Width, tex.Height);
            return data;
        }

        public void Render(Vector2 camPos, float camRot, byte[] outputBuffer)
        {
            if (_map == null) return;

            // Clear buffer (Floor/Ceiling)
            for (int i = 0; i < Width * Height; i++)
            {
                int y = i / Width;
                // Ceiling (Gray)
                if (y < Height / 2)
                {
                    outputBuffer[i * 4 + 0] = 50;
                    outputBuffer[i * 4 + 1] = 50;
                    outputBuffer[i * 4 + 2] = 50;
                    outputBuffer[i * 4 + 3] = 255;
                }
                // Floor (Dark Gray)
                else
                {
                    outputBuffer[i * 4 + 0] = 30;
                    outputBuffer[i * 4 + 1] = 30;
                    outputBuffer[i * 4 + 2] = 30;
                    outputBuffer[i * 4 + 3] = 255;
                }
            }

            // Software Raycasting DDA Algorithm
            // Map units are in tile units (0,0) to (Width, Height)
            // World units (from camPos) converted to tile units

            float tileWidth = _map.TileWidth;
            float tileHeight = _map.TileHeight;

            Vector2 dir = new Vector2((float)Math.Cos(camRot), (float)Math.Sin(camRot));
            Vector2 plane = new Vector2((float)Math.Cos(camRot + MathHelper.PiOver2), (float)Math.Sin(camRot + MathHelper.PiOver2)) * 0.66f;

            for (int x = 0; x < Width; x++)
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

                // 1. Initial Check (Current Tile)
                if (mapX >= 0 && mapX < _map.Width && mapY >= 0 && mapY < _map.Height)
                {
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
                }

                // DDA Loop
                if (hit == 0)
                {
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

                        // Check ALL layers for colliders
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
                }

                float perpWallDist;
                if (hit == 1)
                {
                    if (side == 0) perpWallDist = (mapX - posX + (1 - stepX) / 2) / rayDirX;
                    else           perpWallDist = (mapY - posY + (1 - stepY) / 2) / rayDirY;
                }
                else
                {
                    perpWallDist = 100.0f;
                }

                // Safety: Avoid division by zero or negative dist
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

                if (hit == 1)
                {
                    if (hitTile != null && hitTile.Texture != null)
                    {
                        byte[] texPixels = GetTexturePixels(hitTile.Texture);
                        var (texW, texH) = _textureSizes[hitTile.Texture.Handle];

                        int texX = (int)(wallX * (float)texW);
                        if (side == 0 && rayDirX > 0) texX = texW - texX - 1;
                        if (side == 1 && rayDirY < 0) texX = texW - texX - 1;

                        float stepSize = 1.0f * texH / lineHeight;
                        float texPos = (drawStart - Height / 2 + lineHeight / 2) * stepSize;

                        for (int y = drawStart; y <= drawEnd; y++)
                        {
                            int texY = (int)texPos % texH;
                            if (texY < 0) texY = 0;
                            texPos += stepSize;

                            int pixelIdx = (texY * texW + texX) * 4;
                            int outIdx = (y * Width + x) * 4;

                            float sh = (side == 1) ? 0.7f : 1.0f;
                            float distFactor = 1.0f / (1.0f + perpWallDist * perpWallDist * 0.05f);
                            float finalSh = sh * distFactor;

                            outputBuffer[outIdx + 0] = (byte)(texPixels[pixelIdx + 0] * finalSh);
                            outputBuffer[outIdx + 1] = (byte)(texPixels[pixelIdx + 1] * finalSh);
                            outputBuffer[outIdx + 2] = (byte)(texPixels[pixelIdx + 2] * finalSh);
                            outputBuffer[outIdx + 3] = 255;
                        }
                    }
                    else
                    {
                        // Boundary Wall (Flat dark color)
                        for (int y = drawStart; y <= drawEnd; y++)
                        {
                            int outIdx = (y * Width + x) * 4;
                            float distFactor = 1.0f / (1.0f + perpWallDist * perpWallDist * 0.05f);
                            byte grey = (byte)(40 * distFactor);
                            outputBuffer[outIdx + 0] = grey;
                            outputBuffer[outIdx + 1] = grey;
                            outputBuffer[outIdx + 2] = grey;
                            outputBuffer[outIdx + 3] = 255;
                        }
                    }
                }

                // --- FLOOR & CEILING CASTING ---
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

                    if (fMapX >= 0 && fMapX < _map.Width && fMapY >= 0 && fMapY < _map.Height)
                    {
                        var fTile = _map.GetTile(fMapX, fMapY, 0);
                        if (fTile != null && fTile.Texture != null)
                        {
                            byte[] fTex = GetTexturePixels(fTile.Texture);
                            var (fw, fh) = _textureSizes[fTile.Texture.Handle];
                            int fx = (int)((currentFloorX - fMapX) * fw) % fw;
                            int fy = (int)((currentFloorY - fMapY) * fh) % fh;

                            float fdf = 1.0f / (1.0f + currentDist * currentDist * 0.05f);
                            int pIdx = (fy * fw + fx) * 4;
                            int oIdx = (y * Width + x) * 4;

                            outputBuffer[oIdx + 0] = (byte)(fTex[pIdx + 0] * fdf);
                            outputBuffer[oIdx + 1] = (byte)(fTex[pIdx + 1] * fdf);
                            outputBuffer[oIdx + 2] = (byte)(fTex[pIdx + 2] * fdf);
                            outputBuffer[oIdx + 3] = 255;

                            int cIdx = ((Height - y) * Width + x) * 4;
                            outputBuffer[cIdx + 0] = (byte)(fTex[pIdx + 0] * 0.4f * fdf);
                            outputBuffer[cIdx + 1] = (byte)(fTex[pIdx + 1] * 0.4f * fdf);
                            outputBuffer[cIdx + 2] = (byte)(fTex[pIdx + 2] * 0.4f * fdf);
                            outputBuffer[cIdx + 3] = 255;
                        }
                    }
                }
            }
        }
    }
}

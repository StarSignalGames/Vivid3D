using Virtual3D.Draw;
using System.Collections.Generic;
using OpenCvSharp;
using System.Runtime.InteropServices;
using System;
using System.IO;

namespace VirtualEditor.Utils
{
    public class TileCutter
    {
        public static List<Tex2D> CutTiles(string imagePath)
        {
            List<Tex2D> tiles = new List<Tex2D>();

            // 1. Load the image
            using var srcImage = new Mat(imagePath, ImreadModes.Unchanged);
            if (srcImage.Empty())
            {
                Console.WriteLine($"Failed to load image: {imagePath}");
                return tiles;
            }

            // Convert to RGBA for output
            using var rgbaImage = new Mat();
            if (srcImage.Channels() == 4)
                Cv2.CvtColor(srcImage, rgbaImage, ColorConversionCodes.BGRA2RGBA);
            else if (srcImage.Channels() == 3)
                Cv2.CvtColor(srcImage, rgbaImage, ColorConversionCodes.BGR2RGBA);
            else
                Cv2.CvtColor(srcImage, rgbaImage, ColorConversionCodes.GRAY2RGBA);

            // 2. We need to isolate non-black pixels. 
            // OpenCV FindContours finds WHITE objects on BLACK background.
            // Our lines are BLACK, our tiles are colorful (or white).
            // So we need to make tiles = WHITE (255), lines = BLACK (0)
            
            using var grayImage = new Mat();
            if (srcImage.Channels() == 4 || srcImage.Channels() == 3)
                Cv2.CvtColor(srcImage, grayImage, srcImage.Channels() == 4 ? ColorConversionCodes.BGRA2GRAY : ColorConversionCodes.BGR2GRAY);
            else
                srcImage.CopyTo(grayImage);

            using var binaryImage = new Mat();
            // Threshold: anything > 30 (not black) becomes 255 (white). Black lines stay 0 (black).
            Cv2.Threshold(grayImage, binaryImage, 30, 255, ThresholdTypes.Binary);

            // Save debug images so we can see what OpenCV is seeing
            string debugPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "editor", "debug_binary.png");
            Cv2.ImWrite(debugPath, binaryImage);

            // 3. Find the contours (the white tile regions)
            Cv2.FindContours(binaryImage, out var contours, out var hierarchy, 
                             RetrievalModes.External, ContourApproximationModes.ApproxSimple);

            List<Rect> rects = new List<Rect>();
            foreach (var contour in contours)
            {
                Rect boundingRect = Cv2.BoundingRect(contour);
                // Filter out noise
                if (boundingRect.Width > 5 && boundingRect.Height > 5)
                {
                    rects.Add(boundingRect);
                }
            }
            
            if (rects.Count > 0)
            {
                long totalWidth = 0;
                long totalHeight = 0;
                foreach (var r in rects)
                {
                    totalWidth += r.Width;
                    totalHeight += r.Height;
                }
                int avgWidth = (int)(totalWidth / rects.Count);
                int avgHeight = (int)(totalHeight / rects.Count);
                
                // Remove tiles that are 10 pixels bigger or smaller than the average size
                rects.RemoveAll(r => Math.Abs(r.Width - avgWidth) > 10 || Math.Abs(r.Height - avgHeight) > 10);
            }

            // Sort top-to-bottom, left-to-right
            rects.Sort((a, b) =>
            {
                if (Math.Abs(a.Y - b.Y) > 10) 
                    return a.Y.CompareTo(b.Y);
                return a.X.CompareTo(b.X);
            });

            Console.WriteLine($"Found {rects.Count} tiles.");

            // 4. Extract
            foreach (var boundingRect in rects)
            {
                using Mat croppedTileRoi = new Mat(rgbaImage, boundingRect);
                using Mat croppedTile = croppedTileRoi.Clone(); 
                
                if (croppedTile.IsContinuous())
                {
                    byte[] tileData = new byte[croppedTile.Total() * croppedTile.ElemSize()];
                    Marshal.Copy(croppedTile.Data, tileData, 0, tileData.Length);
                    tiles.Add(new Tex2D(croppedTile.Width, croppedTile.Height, tileData));
                }
            }

            return tiles;
        }
    }
}

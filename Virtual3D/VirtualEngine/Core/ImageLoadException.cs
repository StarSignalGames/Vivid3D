using System;

namespace Virtual3D.Core;

/// <summary>Thrown when a required image/texture cannot be resolved or decoded.</summary>
public sealed class ImageLoadException : Exception
{
    public string ImagePath { get; }

    public ImageLoadException(string imagePath, string message)
        : base(message)
    {
        ImagePath = imagePath;
    }

    public ImageLoadException(string imagePath, string message, Exception innerException)
        : base(message, innerException)
    {
        ImagePath = imagePath;
    }

    public static void ThrowIfMissing(string imagePath, bool exists)
    {
        if (!exists)
        {
            throw new ImageLoadException(
                imagePath,
                $"Required image failed to load: '{imagePath}' was not found in the project folder or engine VFS.");
        }
    }

    public static void ThrowOnFailure(string imagePath, Exception cause)
    {
        throw new ImageLoadException(
            imagePath,
            $"Required image failed to load: '{imagePath}'. {cause.Message}",
            cause);
    }
}

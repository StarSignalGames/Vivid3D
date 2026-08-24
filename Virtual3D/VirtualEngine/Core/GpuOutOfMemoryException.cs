using System;

namespace Virtual3D.Core
{
    /// <summary>Thrown when a GPU buffer/image allocation fails because VRAM or host GPU memory is exhausted.</summary>
    public sealed class GpuOutOfMemoryException : Exception
    {
        public GpuOutOfMemoryException(string message)
            : base(message)
        {
        }

        public GpuOutOfMemoryException(string message, Exception inner)
            : base(message, inner)
        {
        }
    }
}

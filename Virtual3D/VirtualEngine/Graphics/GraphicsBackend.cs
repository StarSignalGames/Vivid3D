namespace Virtual3D.Graphics
{
    /// <summary>
    /// Selects the active hardware graphics backend.
    /// </summary>
    public enum GraphicsBackend : byte
    {
        Vulkan = 0,
        DX12 = 1,
    }
}

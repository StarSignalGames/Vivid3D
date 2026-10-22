using System;
using System.Collections.Generic;
using System.IO;
using Silk.NET.Vulkan;
using StbImageSharp;
using Virtual3D.Core;
using Virtual3D.Vulkan;

namespace Virtual3D.Draw
{
    public class Tex2D : IDisposable
    {
        private static Tex2D? _whiteTexture;
        public static Tex2D WhiteTexture
        {
            get
            {
                if (_whiteTexture == null)
                {
                    byte[] data = new byte[16 * 16 * 4];
                    for (int i = 0; i < data.Length; i++) data[i] = 255;
                    _whiteTexture = new Tex2D(16, 16, data);
                }
                return _whiteTexture;
            }
        }

        public VulkanTexture? VulkanTexture { get; set; }
        public Virtual3D.Graphics.Texture? HalTexture { get; set; }
        public int Width { get; protected set; }
        public int Height { get; protected set; }
        public string? Path { get; set; }
        public int Handle { get; set; }

        /// <summary>
        /// When true, this Tex2D was loaded solely for GUI/UI preview purposes.
        /// VulkanRTManager will NOT cache/reuse this instance for 3D material rendering,
        /// preventing descriptor set collisions that caused AMD driver timeouts.
        /// </summary>
        public bool IsGuiPreview { get; set; } = false;

        /// <summary>
        /// When true, this texture was loaded for 3D model materials and respects
        /// <see cref="EngineSettings.TextureQuality"/> (GPU should trust the cooked size).
        /// </summary>
        public bool UsesTextureQuality { get; set; }

        /// <summary>
        /// Quality tier applied when this texture's pixels were last cooked.
        /// Null when the texture is not quality-managed (GUI / particles / procedural).
        /// </summary>
        public TextureQuality? LoadedTextureQuality { get; set; }

        public OpenTK.Mathematics.Vector2 Hotspot { get; set; } = new OpenTK.Mathematics.Vector2(16, 16);

        /// <summary>Drops owned GPU images so the next import uploads current CPU pixels.</summary>
        public void InvalidateGpu()
        {
            if (VulkanTexture != null && !VulkanTexture.IsWrapper)
            {
                try { VulkanTexture.Dispose(); }
                catch { /* ignore */ }
            }
            VulkanTexture = null;
            HalTexture = null;
        }

        public static Tex2D FromHandle(int handle, int width, int height) => new Tex2D() { Handle = handle, Width = width, Height = height };
        public static Tex2D FromHal(Virtual3D.Graphics.Texture tex)
            => new Tex2D
            {
                HalTexture = tex ?? throw new ArgumentNullException(nameof(tex)),
                Width = (int)tex.Width,
                Height = (int)tex.Height
            };
        public static implicit operator Tex2D?(VulkanTexture? vkTex) => vkTex != null ? new Tex2D() { VulkanTexture = vkTex, Width = (int)vkTex.Width, Height = (int)vkTex.Height } : null;

        private byte[]? _pendingData;
        private float[]? _pendingFloatData;
        /// <summary>CPU copy kept for procedural textures so material import can re-upload after early GPU upload.</summary>
        private byte[]? _retainedPixelData;
        private bool _isLoading = false;
        private object _lock = new object();

        public bool IsLoading => _isLoading;
        public bool GenerateMipmaps { get; set; } = true;
        /// <summary>When true, GPU sampler uses ClampToEdge (lightmaps — avoid Repeat bleed).</summary>
        public bool ClampUVs { get; set; }

        /// <summary>CPU bytes still held in pending/retained pixel buffers (for MemDiag).</summary>
        public long EstimatedCpuPixelBytes
        {
            get
            {
                lock (_lock)
                {
                    long n = 0;
                    if (_pendingData != null) n += _pendingData.Length;
                    else if (_retainedPixelData != null) n += _retainedPixelData.Length;
                    if (_pendingFloatData != null) n += _pendingFloatData.Length * 4L;
                    return n;
                }
            }
        }

        /// <summary>CPU RGBA8 copy of a loaded image, for UI atlases. Null while still loading.</summary>
        public byte[]? CopyRgba(out int width, out int height)
        {
            lock (_lock)
            {
                byte[]? src = _pendingData ?? _retainedPixelData;
                width = Width;
                height = Height;
                if (src == null || width <= 0 || height <= 0 || src.Length < width * height * 4)
                    return null;
                var copy = new byte[width * height * 4];
                System.Buffer.BlockCopy(src, 0, copy, 0, copy.Length);
                return copy;
            }
        }

        public Tex2D() { }

        public static Tex2D CreateLoading()
        {
            var tex = new Tex2D();
            tex._isLoading = true;
            return tex;
        }

        public void SetLoadingData(int width, int height, byte[] data)
        {
            lock (_lock)
            {
                Width = width;
                Height = height;
                _pendingData = data;
                _retainedPixelData = data;
                _pendingFloatData = null;
                _isLoading = false;
            }

            try
            {
                ResourceLoadTrace.NoteTextureCpu(Path, width, height, data?.Length ?? (long)width * height * 4L, IsGuiPreview);
            }
            catch { /* ignore */ }
        }

        public void SetLoadingData(int width, int height, float[] data)
        {
            lock (_lock)
            {
                Width = width;
                Height = height;
                _pendingFloatData = data;
                _pendingData = null;
                _isLoading = false;
            }

            try
            {
                long bytes = data != null ? data.Length * 4L : (long)width * height * 16L;
                ResourceLoadTrace.NoteTextureCpu(Path, width, height, bytes, IsGuiPreview, "float");
            }
            catch { /* ignore */ }
        }

        public Tex2D(string path)
        {
            Path = path;
            bool onDisk = File.Exists(path);
            bool inVfs = !onDisk && ResourceManager.VFileExists(path);
            ImageLoadException.ThrowIfMissing(path, onDisk || inVfs);

            _isLoading = true;
            GenerateMipmaps = true;
            bool isHDR = path.EndsWith(".hdr", StringComparison.OrdinalIgnoreCase);
            
            System.Threading.Tasks.Task.Run(() => {
                try
                {
                    if (!isHDR && onDisk && TexDiskCache.TryLoad(path, out int cacheW, out int cacheH, out byte[] cacheRgba))
                    {
                        SetLoadingData(cacheW, cacheH, cacheRgba);
                        return;
                    }

                    if (!TryOpenImageStream(path, out Stream? stream) || stream == null)
                    {
                        Console.WriteLine($"[Tex2D] Load failed '{path}': not found on disk or in VFS.");
                        lock (_lock) { _isLoading = false; }
                        return;
                    }

                    using (stream)
                    {
                        if (isHDR)
                        {
                            var image = ImageResultFloat.FromStream(stream, ColorComponents.RedGreenBlueAlpha);
                            SetLoadingData(image.Width, image.Height, image.Data);
                        }
                        else
                        {
                            var image = ImageResult.FromStream(stream, ColorComponents.RedGreenBlueAlpha);
                            SetLoadingData(image.Width, image.Height, image.Data);
                            if (onDisk)
                                TexDiskCache.SaveAsync(path, image.Width, image.Height, image.Data);
                        }
                    }
                }
                catch (Exception ex)
                {
                    // Always clear IsLoading — otherwise IBL's while(IsLoading) spin hangs forever.
                    Console.WriteLine($"[Tex2D] Load failed '{path}': {ex.Message}");
                    lock (_lock) { _isLoading = false; }
                }
            });
        }

        public static Tex2D LoadHDR(string path)
        {
            var tex = CreateLoading();
            tex.Path = path;
            tex.GenerateMipmaps = true;
            
            System.Threading.Tasks.Task.Run(() => {
                try
                {
                    if (!TryOpenImageStream(path, out Stream? stream) || stream == null)
                    {
                        Console.WriteLine($"[Tex2D] HDR file not found: {path}");
                        lock (tex._lock) { tex._isLoading = false; }
                        return;
                    }

                    using (stream)
                    {
                        var image = ImageResultFloat.FromStream(stream, ColorComponents.RedGreenBlueAlpha);
                        tex.SetLoadingData(image.Width, image.Height, image.Data);
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Tex2D] Error loading HDR {path}: {ex.Message}");
                    lock (tex._lock) { tex._isLoading = false; }
                }
            });
            return tex;
        }

        /// <summary>
        /// Opens an image from disk first, then project/engine VFS (packed game builds).
        /// </summary>
        private static bool TryOpenImageStream(string path, out Stream? stream)
        {
            stream = null;
            if (string.IsNullOrWhiteSpace(path))
                return false;

            if (File.Exists(path))
            {
                stream = File.OpenRead(path);
                return true;
            }

            byte[]? data = ResourceManager.LoadVFileData(path);
            if (data == null || data.Length == 0)
                return false;

            stream = new MemoryStream(data, writable: false);
            return true;
        }

        public Tex2D(byte[] encodedData)
        {
            if (encodedData == null || encodedData.Length == 0)
                throw new ImageLoadException("<bytes>", "Required image byte buffer is empty.");

            _isLoading = true;
            GenerateMipmaps = true;
            
            System.Threading.Tasks.Task.Run(() => {
                try
                {
                    using (MemoryStream ms = new MemoryStream(encodedData))
                    {
                        ImageResult image = ImageResult.FromStream(ms, ColorComponents.RedGreenBlueAlpha);
                        SetLoadingData(image.Width, image.Height, image.Data);
                    }
                }
                catch (Exception ex) when (ex is not ImageLoadException)
                {
                    ImageLoadException.ThrowOnFailure("<bytes>", ex);
                }
            });
        }

        public Tex2D(VulkanTexture vulkanTexture)
        {
            VulkanTexture = vulkanTexture;
            Width = (int)vulkanTexture.Width;
            Height = (int)vulkanTexture.Height;
        }

        /// <summary>Wrap an existing HAL texture for Draw2D sampling (DX12 / Vulkan HAL).</summary>
        public Tex2D(Virtual3D.Graphics.Texture halTexture)
        {
            HalTexture = halTexture ?? throw new ArgumentNullException(nameof(halTexture));
            Width = (int)halTexture.Width;
            Height = (int)halTexture.Height;
        }

        public Tex2D(int width, int height, byte[]? data)
        {
            Width = width;
            Height = height;
            GenerateMipmaps = true;
            
            if (data != null)
            {
                lock (_lock)
                {
                    _retainedPixelData = data;
                }

                if (VulkanEngine.Context != null)
                {
                    TryUploadPixelData(data);
                }
                else
                {
                    lock (_lock)
                    {
                        _pendingData = data;
                    }
                }
            }

            try
            {
                long bytes = data?.Length ?? (long)width * height * 4L;
                ResourceLoadTrace.NoteTextureCpu(Path ?? $"(procedural {width}x{height})", width, height, bytes, IsGuiPreview, "procedural");
            }
            catch { /* ignore */ }
        }

        /// <summary>Small UI/procedural icon — no mipmaps, deferred GPU upload until explicitly requested.</summary>
        public static Tex2D CreateUiIcon(int width, int height, byte[] data)
        {
            var tex = new Tex2D
            {
                Width = width,
                Height = height,
                GenerateMipmaps = false,
                IsGuiPreview = true
            };
            lock (tex._lock)
            {
                tex._pendingData = data;
            }
            try
            {
                ResourceLoadTrace.NoteTextureCpu($"(ui-icon {width}x{height})", width, height, data?.Length ?? 0, guiPreview: true, "ui-icon");
            }
            catch { /* ignore */ }
            return tex;
        }

        /// <summary>
        /// Material/lightmap pixels kept on CPU only — call <see cref="EnsureGpuUpload"/> from the
        /// main/render thread after OpenCL (or other) GPU work finishes. Avoids QueueSubmit races
        /// that cause ErrorDeviceLost during lightmap bake.
        /// </summary>
        public static Tex2D CreateDeferredCpu(int width, int height, byte[] data, bool clampUVs = false)
        {
            var tex = new Tex2D
            {
                Width = width,
                Height = height,
                GenerateMipmaps = false,
                ClampUVs = clampUVs
            };
            lock (tex._lock)
            {
                tex._retainedPixelData = data;
                tex._pendingData = data;
            }
            try
            {
                ResourceLoadTrace.NoteTextureCpu($"(deferred {width}x{height})", width, height, data?.Length ?? 0, guiPreview: false, "deferred-cpu");
            }
            catch { /* ignore */ }
            return tex;
        }

        /// <summary>Upload pending pixel data to the GPU. Safe to call multiple times; failures are logged, not thrown.</summary>
        public void EnsureGpuUpload()
        {
            if (_isLoading || VulkanTexture != null)
            {
                if (VulkanTexture != null)
                    NotifyGpuResident();
                return;
            }
            PrepareVulkanTexture();
        }

        /// <summary>Report this texture's device-local VRAM to <see cref="ResourceLoadTrace"/>.</summary>
        public void NotifyGpuResident()
        {
            try
            {
                if (VulkanTexture != null)
                {
                    int mips = (int)Math.Max(1u, VulkanTexture.MipLevels);
                    long bytes = VulkanTexture.DeviceMemoryBytes > 0
                        ? (long)VulkanTexture.DeviceMemoryBytes
                        : ResourceLoadTrace.EstimateMipChainBytes(
                            (int)VulkanTexture.Width,
                            (int)VulkanTexture.Height,
                            mips,
                            BytesPerPixel(VulkanTexture.Format));
                    ResourceLoadTrace.NoteTextureGpu(
                        Path ?? $"(procedural {VulkanTexture.Width}x{VulkanTexture.Height})",
                        (int)VulkanTexture.Width,
                        (int)VulkanTexture.Height,
                        mips,
                        bytes,
                        IsGuiPreview);
                    return;
                }

                if (HalTexture != null && HalTexture.Width > 0 && HalTexture.Height > 0)
                {
                    int mips = GenerateMipmaps
                        ? (int)(Math.Floor(Math.Log2(Math.Max(HalTexture.Width, HalTexture.Height))) + 1)
                        : 1;
                    long bytes = ResourceLoadTrace.EstimateMipChainBytes((int)HalTexture.Width, (int)HalTexture.Height, mips, 4);
                    ResourceLoadTrace.NoteTextureGpu(
                        Path ?? $"(hal {HalTexture.Width}x{HalTexture.Height})",
                        (int)HalTexture.Width,
                        (int)HalTexture.Height,
                        mips,
                        bytes,
                        IsGuiPreview);
                }
            }
            catch { /* ignore */ }
        }

        private static int BytesPerPixel(Format format) => format switch
        {
            Format.R8G8B8A8Unorm or Format.B8G8R8A8Unorm or Format.R8G8B8A8Srgb => 4,
            Format.R16G16B16A16Sfloat => 8,
            Format.R32G32B32A32Sfloat => 16,
            Format.R32Sfloat => 4,
            Format.R16Sfloat => 2,
            Format.R8Unorm => 1,
            _ => 4
        };

        /// <summary>Ensure a GPU texture exists for framebuffer region capture.</summary>
        public void EnsureGpuCopyTarget(uint width, uint height, Silk.NET.Vulkan.Format format)
            => EnsureGpuCopyTarget(width, height, format, allowBucket: true);

        /// <param name="allowBucket">
        /// When true (IBlurBG), reuse a larger power-of-two target to avoid mid-frame frees.
        /// When false (DigitalGlitchFilter), allocate exact size so UV 0–1 matches the copy.
        /// </param>
        public void EnsureGpuCopyTarget(uint width, uint height, Silk.NET.Vulkan.Format format, bool allowBucket)
        {
            ReleaseRetiredCopyTargets();
            GenerateMipmaps = false;
            width = Math.Clamp(width, 1u, 4096u);
            height = Math.Clamp(height, 1u, 4096u);

            uint allocW = allowBucket ? BucketCopySize(width) : width;
            uint allocH = allowBucket ? BucketCopySize(height) : height;

            // Reuse a texture that is already large enough. Recreating on every blur-factor
            // tick frees an image the in-flight command buffer is still sampling.
            if (VulkanTexture != null
                && VulkanTexture.Format == format
                && VulkanTexture.Width >= allocW
                && VulkanTexture.Height >= allocH
                && (allowBucket || (VulkanTexture.Width == allocW && VulkanTexture.Height == allocH)))
            {
                // Keep managed size in sync with the GPU image (callers map content UVs from this).
                Width = (int)VulkanTexture.Width;
                Height = (int)VulkanTexture.Height;
                return;
            }

            if (VulkanEngine.Context == null || VulkanEngine.Transfer == null)
                return;

            VulkanTexture? previous = VulkanTexture;
            try
            {
                VulkanTexture = Vulkan.VulkanTexture.CreateEmptyCopyTarget(
                    VulkanEngine.Context,
                    allocW,
                    allocH,
                    format);
            }
            catch
            {
                VulkanTexture = previous;
                return;
            }

            Width = (int)allocW;
            Height = (int)allocH;
            _isColorTarget = false;
            NotifyGpuResident();
            if (previous != null)
                RetireCopyTarget(previous);
        }

        private static uint BucketCopySize(uint value)
        {
            uint bucket = 64;
            while (bucket < value)
            {
                if (bucket >= 2048)
                    return Math.Max(value, bucket);
                bucket <<= 1;
            }
            return bucket;
        }

        private static readonly List<(Vulkan.VulkanTexture Texture, int FreeAfterFrame)> RetiredCopyTargets = new();

        private static void RetireCopyTarget(Vulkan.VulkanTexture texture)
        {
            int frame = Draw2D.Current?.BeginSerial ?? 0;
            RetiredCopyTargets.Add((texture, frame + 4));
        }

        private static void ReleaseRetiredCopyTargets()
        {
            if (RetiredCopyTargets.Count == 0)
                return;
            int frame = Draw2D.Current?.BeginSerial ?? 0;
            for (int i = RetiredCopyTargets.Count - 1; i >= 0; i--)
            {
                if (frame < RetiredCopyTargets[i].FreeAfterFrame)
                    continue;
                RetiredCopyTargets[i].Texture.Dispose();
                RetiredCopyTargets.RemoveAt(i);
            }
        }

        /// <summary>Ensure a GPU texture exists that can be rendered into and sampled (UI blur targets).</summary>
        public void EnsureGpuColorTarget(uint width, uint height, Silk.NET.Vulkan.Format format = Silk.NET.Vulkan.Format.B8G8R8A8Unorm)
        {
            Width = (int)width;
            Height = (int)height;
            GenerateMipmaps = false;
            if (VulkanTexture != null
                && VulkanTexture.Width == width
                && VulkanTexture.Height == height
                && VulkanTexture.Format == format
                && _isColorTarget)
                return;
            if (VulkanEngine.Context == null)
                return;

            VulkanTexture?.Dispose();
            VulkanTexture = Vulkan.VulkanTexture.CreateEmptyColorTarget(
                VulkanEngine.Context,
                width,
                height,
                format);
            _isColorTarget = true;
            NotifyGpuResident();
        }

        private bool _isColorTarget;

        private void TryUploadPixelData(byte[] data)
        {
            if (VulkanEngine.DeviceLost)
            {
                lock (_lock) { _pendingData = data; }
                return;
            }
            try
            {
                VulkanTexture = new VulkanTexture(
                    VulkanEngine.Context!, VulkanEngine.Transfer, (uint)Width, (uint)Height, data,
                    GenerateMipmaps, Format.R8G8B8A8Unorm, clampToEdge: ClampUVs);
                NotifyGpuResident();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Tex2D] GPU upload failed ({Width}x{Height}): {ex.Message}");
                if (ex.Message.Contains("DeviceLost", StringComparison.OrdinalIgnoreCase))
                    VulkanEngine.MarkDeviceLost($"Tex2D upload {Width}x{Height}");
                lock (_lock)
                {
                    _pendingData = data;
                }
            }
        }

        public long GetBindlessHandle()
        {
            return 0; // Legacy GL interop, ignored in pure Vulkan for now unless descriptor indexing is used
        }

        /// <summary>
        /// Drops the CPU pixel copy after GPU upload. Game builds keep full-res sources on the
        /// GPU only (2K-capped when loaded from .tex) so scene load does not retain multi-GB mirrors.
        /// </summary>
        public void ReleaseRetainedCpuPixels()
        {
            lock (_lock)
            {
                if (_pendingData != null || _pendingFloatData != null)
                    return;
                _retainedPixelData = null;
            }
        }

        public void PrepareVulkanTexture()
        {
            if (_isLoading) return;

            lock (_lock)
            {
                if (_pendingData != null && VulkanEngine.Context != null)
                {
                    byte[] data = _pendingData;
                    try
                    {
                        VulkanTexture?.Dispose();
                        VulkanTexture = new VulkanTexture(
                            VulkanEngine.Context, VulkanEngine.Transfer, (uint)Width, (uint)Height, data,
                            GenerateMipmaps, Format.R8G8B8A8Unorm, clampToEdge: ClampUVs);
                        _pendingData = null;
                        // Editor Test Project is Mode=Editor but RunMode=Playing — still drop CPU
                        // mirrors so logos/TitleScreen/materials do not keep multi-GB RGBA copies.
                        if (IsGuiPreview
                            || ProjectInfo.Mode == EngineMode.Game
                            || ProjectInfo.CurrentRunMode == RunMode.Playing)
                            _retainedPixelData = null;
                        NotifyGpuResident();
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[Tex2D] PrepareVulkanTexture failed ({Width}x{Height}): {ex.Message}");
                    }
                }
                else if (_pendingFloatData != null && VulkanEngine.Context != null)
                {
                    byte[] bytes = new byte[_pendingFloatData.Length * 4];
                    System.Buffer.BlockCopy(_pendingFloatData, 0, bytes, 0, bytes.Length);
                    try
                    {
                        VulkanTexture?.Dispose();
                        VulkanTexture = new VulkanTexture(VulkanEngine.Context, VulkanEngine.Transfer, (uint)Width, (uint)Height, bytes, GenerateMipmaps, Format.R32G32B32A32Sfloat);
                        _pendingFloatData = null;
                        NotifyGpuResident();
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[Tex2D] PrepareVulkanTexture (HDR) failed ({Width}x{Height}): {ex.Message}");
                    }
                }
            }
        }

        /// <summary>Upload pending RGBA8 or HDR float pixels through the active HAL backend.</summary>
        public void PrepareHalTexture(Virtual3D.Graphics.GraphicsAPI api)
        {
            if (_isLoading || api == null) return;
            lock (_lock)
            {
                // Already uploaded — do not re-create from retained pixels every draw
                // (that caused hub TDR via per-flush ExecuteImmediate + descriptor churn).
                if (HalTexture != null)
                    return;
                if (Width <= 0 || Height <= 0)
                    return;
                try
                {
                    if (_pendingFloatData != null)
                    {
                        HalTexture = api.CreateTexture(new Virtual3D.Graphics.TextureDesc
                        {
                            Width = (uint)Width,
                            Height = (uint)Height,
                            Depth = 1,
                            MipLevels = 1,
                            ArrayLayers = 1,
                            Format = Virtual3D.Graphics.GPUFormat.R32G32B32A32Sfloat,
                            Usage = Virtual3D.Graphics.TextureUsage.Sampled,
                            Dimension = Virtual3D.Graphics.TextureDimension.Tex2D
                        });
                        HalTexture.UploadFloatRGBA(_pendingFloatData);
                        _pendingFloatData = null;
                        NotifyGpuResident();
                        return;
                    }

                    if (_pendingData == null)
                    {
                        // Vulkan may have already consumed pending pixels; recover from retained/path.
                        if (_retainedPixelData != null)
                            _pendingData = _retainedPixelData;
                        else if (!string.IsNullOrEmpty(Path))
                        {
                            try
                            {
                                string diskPath = File.Exists(Path) ? Path : Virtual3D.Core.ResourceManager.GetPath(Path);
                                if (TexDiskCache.TryLoad(diskPath, out int cacheW, out int cacheH, out byte[] cacheRgba))
                                {
                                    Width = cacheW;
                                    Height = cacheH;
                                    _pendingData = cacheRgba;
                                    _retainedPixelData = cacheRgba;
                                }
                                else
                                {
                                    byte[]? encodedData = Virtual3D.Core.ResourceManager.LoadVFileData(Path);
                                    if (encodedData != null)
                                    {
                                        using var ms = new MemoryStream(encodedData);
                                        var image = ImageResult.FromStream(ms, ColorComponents.RedGreenBlueAlpha);
                                        Width = image.Width;
                                        Height = image.Height;
                                        _pendingData = image.Data;
                                        _retainedPixelData = image.Data;
                                        if (!string.IsNullOrEmpty(diskPath) && File.Exists(diskPath))
                                            TexDiskCache.SaveAsync(diskPath, image.Width, image.Height, image.Data);
                                    }
                                }
                            }
                            catch (Exception ex)
                            {
                                Console.WriteLine($"[Tex2D] PrepareHalTexture path reload failed ({Path}): {ex.Message}");
                            }
                        }
                    }
                    if (_pendingData == null)
                        return;
                    // Match VulkanTexture: full mip chain when GenerateMipmaps (roughness filtering at graze).
                    if (api is Virtual3D.Graphics.DX12.GraphicsAPIDX12 dxApi)
                        HalTexture = dxApi.CreateTexture2D((uint)Width, (uint)Height, GenerateMipmaps);
                    else
                        HalTexture = api.CreateTexture2D((uint)Width, (uint)Height);
                    HalTexture.UploadRGBA8(_pendingData);
                    _pendingData = null;
                    if (IsGuiPreview
                        || ProjectInfo.Mode == EngineMode.Game
                        || ProjectInfo.CurrentRunMode == RunMode.Playing)
                        _retainedPixelData = null;
                    NotifyGpuResident();
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Tex2D] PrepareHalTexture failed ({Width}x{Height}): {ex.Message}");
                }
            }
        }

        public void Use() // Legacy no-arg used for API parity temporarily
        {
            PrepareVulkanTexture();
        }

        public void Use(OpenTK.Graphics.OpenGL4.TextureUnit unit)
        {
            // Dummy for compilation
        }

        public byte[] GetPixelData()
        {
            lock (_lock)
            {
                if (_pendingData != null) return _pendingData;
                if (_retainedPixelData != null) return _retainedPixelData;
                if (!string.IsNullOrEmpty(Path))
                {
                    try
                    {
                        string diskPath = Path;
                        if (!File.Exists(diskPath))
                            diskPath = Virtual3D.Core.ResourceManager.GetPath(Path);

                        if (TexDiskCache.TryLoad(diskPath, out int cacheW, out int cacheH, out byte[] cacheRgba))
                        {
                            Width = cacheW;
                            Height = cacheH;
                            _retainedPixelData = cacheRgba;
                            return cacheRgba;
                        }

                        byte[]? encodedData = Virtual3D.Core.ResourceManager.LoadVFileData(Path);
                        if (encodedData != null)
                        {
                            using (MemoryStream ms = new MemoryStream(encodedData))
                            {
                                var image = StbImageSharp.ImageResult.FromStream(ms, ColorComponents.RedGreenBlueAlpha);
                                if (!string.IsNullOrEmpty(diskPath) && File.Exists(diskPath))
                                    TexDiskCache.SaveAsync(diskPath, image.Width, image.Height, image.Data);
                                return image.Data;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[Tex2D] Error reading pixel data from VFS/disk for {Path}: {ex.Message}");
                    }
                }
                return new byte[Width * Height * 4];
            }
        }

        public Tex2D(int width, int height, byte[]? data, OpenTK.Graphics.OpenGL4.PixelInternalFormat format)
        {
            Width = width;
            Height = height;
        }

        public Tex2D(int width, int height, byte[]? data, OpenTK.Graphics.OpenGL4.PixelInternalFormat format, bool dummy)
        {
            Width = width;
            Height = height;
        }

        public Tex2D(IntPtr handle, int width, int height, ulong size, OpenTK.Graphics.OpenGL4.PixelInternalFormat format)
        {
            Width = width;
            Height = height;
        }

        public void SetFilter(OpenTK.Graphics.OpenGL4.TextureMinFilter minFilter, OpenTK.Graphics.OpenGL4.TextureMagFilter magFilter)
        {
        }

        public virtual void Resize(int width, int height)
        {
            if (Width == width && Height == height) return;
            Width = width;
            Height = height;
            
            if (VulkanTexture != null)
            {
                VulkanTexture.Dispose();
                VulkanTexture = null;
            }
        }

        public void Update(byte[] data)
        {
            UpdateRgba8Pixels(data);
        }

        /// <summary>
        /// Push full RGBA8 pixels to the live GPU texture.
        /// Dynamic atlases must use this: CreateUiIcon defers upload, and UpdateSubRegion
        /// is a no-op until the Vulkan texture exists — so later glyph blits never reached the GPU.
        /// </summary>
        public void UpdateRgba8Pixels(byte[] data)
        {
            if (data == null)
                return;

            lock (_lock)
            {
                _pendingData = data;
                _retainedPixelData = data;
            }

            if (HalTexture != null)
            {
                if (HalTexture.Width == (uint)Width && HalTexture.Height == (uint)Height)
                    HalTexture.UploadRGBA8(data);
                else
                {
                    HalTexture.Dispose();
                    HalTexture = null;
                }
            }

            if (VulkanEngine.Context == null)
                return;

            if (VulkanTexture != null && !VulkanTexture.IsWrapper
                && VulkanTexture.Width == Width && VulkanTexture.Height == Height
                && VulkanTexture.Format == Format.R8G8B8A8Unorm)
            {
                VulkanTexture.UpdateData(VulkanEngine.Transfer, data);
            }
            else
            {
                VulkanTexture?.Dispose();
                VulkanTexture = new VulkanTexture(
                    VulkanEngine.Context,
                    VulkanEngine.Transfer,
                    (uint)Width,
                    (uint)Height,
                    data,
                    GenerateMipmaps,
                    Format.R8G8B8A8Unorm);
            }

            lock (_lock)
            {
                _pendingData = null;
            }
            NotifyGpuResident();
        }

        /// <summary>
        /// Uploads a sub-rectangle to an already-live Vulkan texture. No-op if the GPU
        /// texture does not exist yet — use <see cref="UpdateRgba8Pixels"/> for atlases.
        /// </summary>
        public void UpdateSubRegion(int x, int y, int w, int h, byte[] subData)
        {
            if (VulkanEngine.Context == null) return;
            if (VulkanTexture != null && !VulkanTexture.IsWrapper
                && VulkanTexture.Width == Width && VulkanTexture.Height == Height
                && VulkanTexture.Format == Format.R8G8B8A8Unorm)
            {
                VulkanTexture.UpdateSubData(VulkanEngine.Transfer, subData, x, y, w, h);
            }
        }

        public void Update(byte[] data, Format format)
        {
            if (VulkanEngine.Context == null) return;
            if (VulkanTexture != null && VulkanTexture.Width == Width && VulkanTexture.Height == Height && VulkanTexture.Format == format)
            {
                VulkanTexture.UpdateData(VulkanEngine.Transfer, data);
            }
            else
            {
                VulkanTexture?.Dispose();
                VulkanTexture = new VulkanTexture(VulkanEngine.Context, VulkanEngine.Transfer, (uint)Width, (uint)Height, data, GenerateMipmaps, format);
            }
            NotifyGpuResident();
        }


        public virtual void Dispose()
        {
            try
            {
                ResourceLoadTrace.ClearTextureLive(
                    Path ?? $"(procedural {Width}x{Height})",
                    IsGuiPreview);
            }
            catch { /* ignore */ }

            VulkanTexture?.Dispose();
            VulkanTexture = null;
            HalTexture?.Dispose();
            HalTexture = null;
            lock (_lock)
            {
                _pendingData = null;
                _pendingFloatData = null;
                _retainedPixelData = null;
            }
        }
    }
}

using System;
using System.IO;
using Virtual3D.Core;
using Virtual3D.Graphics;

namespace Virtual3D.Draw
{
    /// <summary>
    /// Owns HDR → cubemap IBL bake for hosts that are not SceneView
    /// (GameState / Game Preview / standalone GamePlayer).
    /// Binds results onto static <see cref="GameRenderer.EnvironmentMap"/> etc.
    /// </summary>
    public sealed class EnvironmentIblHost : IDisposable
    {
        private IBLTask? _iblTask;
        private string? _iblResolvedPath;
        private bool _loggedMissingHdr;
        private bool _wasPbrSkyOwnsIbl;
        private VulkanRTManager? _rt;
        private bool _processorInited;

        public void SetRenderContext(VulkanRTManager? rt) => _rt = rt;

        /// <summary>
        /// Resolve HDR for IBL. Prefers <see cref="GameRenderer.EnvironmentHdrPath"/> when set;
        /// otherwise falls back to project <c>test/test5.hdr</c> / <c>test/test.hdr</c>.
        /// Returns a disk path when available, otherwise a VFS-relative key so packed game builds
        /// can load CubeMap skies from <c>data.content</c>.
        /// </summary>
        public static string? ResolveHdrPath()
        {
            string authored = GameRenderer.EnvironmentHdrPath ?? "";
            if (!string.IsNullOrWhiteSpace(authored))
            {
                string normalized = ResourceManager.NormalizePath(authored);
                string? physical = ResourceManager.ResolvePhysicalAssetPath(normalized);
                if (!string.IsNullOrEmpty(physical) && File.Exists(physical))
                    return physical;
                if (File.Exists(authored))
                    return authored;
                if (File.Exists(normalized))
                    return normalized;
                // Packed game builds: HDR lives only in the project VFS.
                if (ResourceManager.VFileExists(normalized))
                    return normalized;
                if (ResourceManager.VFileExists(authored))
                    return ResourceManager.NormalizePath(authored);
            }

            string[] roots =
            {
                GameManager.ProjectPath ?? "",
                ProjectInfo.CurrentProjectPath ?? "",
            };
            foreach (string root in roots)
            {
                if (string.IsNullOrWhiteSpace(root)) continue;
                string candidate = Path.Combine(root, "test", "test5.hdr");
                if (File.Exists(candidate))
                    return candidate;
                candidate = Path.Combine(root, "test", "test.hdr");
                if (File.Exists(candidate))
                    return candidate;
            }

            if (ResourceManager.VFileExists("test/test5.hdr"))
                return "test/test5.hdr";
            if (ResourceManager.VFileExists("test/test.hdr"))
                return "test/test.hdr";
            return null;
        }

        public void EnsureProcessorInited()
        {
            if (_processorInited)
                return;

            try
            {
                if (Virtual3D.Graphics.Graphics.IsInitialized && Virtual3D.Graphics.Graphics.Backend == GraphicsBackend.DX12)
                {
                    IBLProcessorDX12.Init(Virtual3D.Graphics.Graphics.API);
                }
                else
                {
                    var ctx = _rt?.Context ?? Vulkan.VulkanEngine.Context;
                    if (ctx != null)
                        IBLProcessor.Init(ctx);
                }
                _processorInited = true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[EnvironmentIblHost] IBL processor init failed: {ex.Message}");
            }
        }

        /// <summary>Restart bake when scene HDR / env type changes.</summary>
        public void NotifySceneEnvironmentChanged()
        {
            string? desired = ResolveHdrPath();
            if (_iblTask != null
                && _iblTask.State == IBLState.Finished
                && desired != null
                && string.Equals(_iblResolvedPath, desired, StringComparison.OrdinalIgnoreCase))
                return;

            RequestReload();
        }

        public void RequestReload()
        {
            GameRenderer.EnvironmentMap = null;
            GameRenderer.IrradianceMap = null;
            GameRenderer.PrefilterMap = null;
            if (_rt != null)
                _rt.EnvMapView = default;
            else if (VulkanRTManager.Current != null)
                VulkanRTManager.Current.EnvMapView = default;

            if (_rt != null)
                GameRenderer.WaitForRenderTasksUsingRt(_rt);
            VulkanRasterManager.RebindEnvironmentDescriptorsToDummy();

            try { _iblTask?.Dispose(); }
            catch { /* best effort */ }
            _iblTask = null;
            _iblResolvedPath = null;
            _loggedMissingHdr = false;
        }

        /// <summary>Create/update IBL task and bind progressive cubemap results for sky + lighting.</summary>
        public void Tick()
        {
            if (GameRenderer.UsesPbrSky && string.IsNullOrWhiteSpace(GameRenderer.EnvironmentHdrPath))
                return;

            EnsureProcessorInited();
            bool useDx12 = Virtual3D.Graphics.Graphics.IsInitialized && Virtual3D.Graphics.Graphics.Backend == GraphicsBackend.DX12;
            EnsureIblTask(useDx12);

            if (_iblTask == null)
                return;

            bool pbrSkyOwnsIbl = GameRenderer.UsesPbrSky;
            bool leavingPbrSky = _wasPbrSkyOwnsIbl && !pbrSkyOwnsIbl;
            bool wasFinished = _iblTask.State == IBLState.Finished;

            if (!pbrSkyOwnsIbl && (useDx12 || !wasFinished))
            {
                try
                {
                    if (useDx12)
                        IBLProcessorDX12.Update(_iblTask);
                    else
                        IBLProcessor.Update(_iblTask);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[EnvironmentIblHost] IBL Update failed (state={_iblTask.State}): {ex.Message}");
                }

                if (_iblTask.HasFailed)
                    Console.WriteLine($"[EnvironmentIblHost] IBL bake failed for '{_iblResolvedPath}'.");
            }

            bool justFinished = !wasFinished && _iblTask.State == IBLState.Finished;

            if (!pbrSkyOwnsIbl)
            {
                if (_iblTask.EnvMapHal != null && GameRenderer.EnvironmentMap?.HalTexture != _iblTask.EnvMapHal)
                    GameRenderer.EnvironmentMap = TexCube.FromHal(_iblTask.EnvMapHal);
                else if (_iblTask.EnvMap != null && GameRenderer.EnvironmentMap?.VulkanTexture != _iblTask.EnvMap)
                    GameRenderer.EnvironmentMap = _iblTask.EnvMap;

                if (_iblTask.IrradianceMapHal != null && GameRenderer.IrradianceMap?.HalTexture != _iblTask.IrradianceMapHal)
                    GameRenderer.IrradianceMap = TexCube.FromHal(_iblTask.IrradianceMapHal);
                else if (_iblTask.IrradianceMap != null && GameRenderer.IrradianceMap?.VulkanTexture != _iblTask.IrradianceMap)
                    GameRenderer.IrradianceMap = _iblTask.IrradianceMap;

                if (_iblTask.PrefilterMapHal != null && GameRenderer.PrefilterMap?.HalTexture != _iblTask.PrefilterMapHal)
                    GameRenderer.PrefilterMap = TexCube.FromHal(_iblTask.PrefilterMapHal);
                else if (_iblTask.PrefilterMap != null && GameRenderer.PrefilterMap?.VulkanTexture != _iblTask.PrefilterMap)
                    GameRenderer.PrefilterMap = _iblTask.PrefilterMap;
            }

            if (leavingPbrSky)
                GameRenderer.InvalidateAllCaches();

            _wasPbrSkyOwnsIbl = pbrSkyOwnsIbl;

            if (_iblTask.BrdfLUTHal != null && GameRenderer.BrdfLUT?.HalTexture != _iblTask.BrdfLUTHal)
                GameRenderer.BrdfLUT = Tex2D.FromHal(_iblTask.BrdfLUTHal);
            else if (_iblTask.BrdfLUT != null && GameRenderer.BrdfLUT?.VulkanTexture != _iblTask.BrdfLUT)
                GameRenderer.BrdfLUT = _iblTask.BrdfLUT;

            if (justFinished && !pbrSkyOwnsIbl)
            {
                GameRenderer.Current?.InvalidateCache();
                Console.WriteLine("[EnvironmentIblHost] IBL Task Completed Successfully.");
            }
        }

        private void EnsureIblTask(bool useDx12)
        {
            string? hdrPath = ResolveHdrPath();
            if (hdrPath == null)
            {
                if (_iblTask != null)
                    RequestReload();

                if (!_loggedMissingHdr)
                {
                    _loggedMissingHdr = true;
                    Console.WriteLine(
                        $"[EnvironmentIblHost] No HDR found for IBL (EnvironmentHdrPath='{GameRenderer.EnvironmentHdrPath}', " +
                        $"GameManager.ProjectPath='{GameManager.ProjectPath}', " +
                        $"ProjectInfo='{ProjectInfo.CurrentProjectPath}'). Skybox/IBL will stay empty until one is available.");
                }
                return;
            }

            if (_iblTask != null
                && string.Equals(_iblResolvedPath, hdrPath, StringComparison.OrdinalIgnoreCase))
                return;

            try { _iblTask?.Dispose(); }
            catch { /* best effort */ }
            _iblTask = null;

            _loggedMissingHdr = false;
            _iblResolvedPath = hdrPath;
            _iblTask = useDx12
                ? IBLProcessorDX12.CreateTask(hdrPath)
                : IBLProcessor.CreateTask(hdrPath);
            Console.WriteLine($"[EnvironmentIblHost] IBL task started ({(useDx12 ? "DX12" : "VK")}): {hdrPath}");
        }

        public void Dispose()
        {
            RequestReload();
        }
    }
}

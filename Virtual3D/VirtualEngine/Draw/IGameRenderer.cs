using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.ECS;
using Virtual3D.Graphics;
using Virtual3D.World;

namespace Virtual3D.Draw
{
    /// <summary>
    /// Shared renderer contract implemented by <see cref="GameRenderer"/> and <see cref="GameRendererRust"/>.
    /// </summary>
    public interface IGameRenderer : IDisposable
    {
        ECSWorld World { get; }
        bool HasAnyRTNodes { get; }
        bool HasSkeletalNodes { get; }
        List<PostProcess> InstancePostProcesses { get; }
        Dictionary<GameRenderer.UpScalingType, IUpscaler> Upscalers { get; }
        GameRenderer.UpScalingType Upscaling { get; set; }
        int LastActiveTriangleCount { get; }
        int LastOdoFrontierTriangleCount { get; }
        int LastMaxActiveLodIndex { get; }
        int LastActiveUniqueLodCount { get; }
        int LastSceneMaxLodLevels { get; }
        int LastOdoCandidateCount { get; }
        int LastOdoRegisteredClusterCount { get; }
        string LastOdoSkipSummary { get; }
        float RenderScale { get; set; }
        IRasterManager? RasterManager { get; }
        /// <summary>True when this renderer delegates the frame loop through VirtualRust.dll.</summary>
        bool IsRustBackend { get; }
        string BackendName { get; }

        void Bake(GameGraph graph);
        void SyncFromGraph(GameGraph graph);
        void Update(float dt);
        void Wait();
        void WaitForPresentationComplete();
        void Render(IRenderContext ctx, CameraComponent camera, GameGraph graph);
        void InvalidateCache();
        void SetRenderScale(float scale, int width, int height);
        void ToggleUpscaling();

        /// <summary>
        /// Frame timeline semaphore. Wait on <see cref="GetRenderFinishedTimelineValue"/>.
        /// </summary>
        TimelineSemaphore? GetRenderFinishedSemaphore();
        ulong GetRenderFinishedTimelineValue();
    }
}

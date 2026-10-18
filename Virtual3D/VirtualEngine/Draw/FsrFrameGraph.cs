using System;

namespace Virtual3D.Draw
{
    /// <summary>
    /// Lifecycle for FSR3 upscale-only. Native (Off) is the hot path — no FSR fences,
    /// present defer, or context allocation. Frame Generation is out of scope.
    /// </summary>
    public enum FsrLifecycleState
    {
        /// <summary>Upscaling=None; PP owns PresentationReady; no FSR GPU work.</summary>
        Off = 0,
        /// <summary>Scale/resize settling; Upscaling still None; native Init not yet done.</summary>
        Resizing = 1,
        /// <summary>Native context ready; Upscaling=FSR3; PP owns present until first good dispatch.</summary>
        Ready = 2,
        /// <summary>At least one successful FSR submit; FSR owns PresentationReady.</summary>
        Dispatching = 3,
    }

    /// <summary>
    /// Frame-graph contract for SceneView / GameRenderer present ownership.
    /// Stages: RasterComplete → PostComplete → (optional UpscaleComplete) → PresentReady.
    /// </summary>
    public static class FsrFrameGraph
    {
        /// <summary>
        /// AMD Post-A (render res, before FSR): SSR, SSAO, denoisers, optional exposure.
        /// AMD Post-B (display res, after FSR): tonemap, bloom, grain, vignette, chromatic aberration.
        /// Native (FSR off) runs the full stack at a single resolution.
        /// </summary>
        public const string PostSplitNotes =
            "PostA@render → FSR → PostB@display when FSR on; full stack @ native when Off.";

        public static bool IsActive(FsrLifecycleState state)
            => state == FsrLifecycleState.Ready || state == FsrLifecycleState.Dispatching;

        public static bool OwnsPresentation(FsrLifecycleState state)
            => state == FsrLifecycleState.Dispatching;

        public static bool ShouldDeferPpPresent(FsrLifecycleState state)
            => OwnsPresentation(state);

        public static bool MayTouchFsrGpu(FsrLifecycleState state)
            => IsActive(state);
    }
}

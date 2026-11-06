namespace ResonanceLang.Runtime;

/// <summary>
/// Master switch for RL diagnostics: the host-call counter, the exception watch, and the HUD timers.
/// Set to false for shipped games so none of their cost is paid. Benchmarks and the profiler UI do not need it.
/// </summary>
public static class RlProfiling
{
    public const bool Enabled = false;
}
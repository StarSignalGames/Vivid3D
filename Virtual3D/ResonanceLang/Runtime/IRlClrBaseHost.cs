namespace ResonanceLang.Runtime;

/// <summary>
/// Host that can run a CLR <c>base.Method</c> without re-entering the RL override
/// (depth flag around the virtual call).
/// </summary>
public interface IRlClrBaseHost
{
    bool IsInClrBaseDispatch { get; }
    void EnterClrBaseDispatch();
    void ExitClrBaseDispatch();
}

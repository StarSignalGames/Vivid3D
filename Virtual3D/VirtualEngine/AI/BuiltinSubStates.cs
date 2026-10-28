namespace Virtual3D.AI
{
    /// <summary>
    /// Waits a random beat then <see cref="GameSubState.Complete"/>.
    /// Wire OnComplete edges in the editor (optionally with weights) for Idle→Patrol etc.
    /// </summary>
    [GameSubState("Wait Then Complete", Category = "Builtin",
        Description = "WaitThenCompleteRandom then Complete — graph chooses the next state.")]
    public sealed class WaitThenCompleteSubState : GameSubState
    {
        public float MinSeconds { get; set; } = 2f;
        public float MaxSeconds { get; set; } = 5f;

        public override void OnEnter()
            => WaitThenCompleteRandom(MinSeconds, MaxSeconds);
    }

    /// <summary>Stays until an external event or another edge moves the machine.</summary>
    [GameSubState("Hold", Category = "Builtin",
        Description = "Does nothing until an OnEvent / GoTo moves away.")]
    public sealed class HoldSubState : GameSubState
    {
    }
}

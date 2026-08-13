using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.World;
using System;

/// <summary>
/// Continuously rotates the owner node around its local X axis.
/// On/off is driven by global register <c>FanOn</c> (missing = off).
/// Assign <see cref="FanSound"/> to a scene <see cref="SoundNode"/> to drive its
/// volume/pitch from the fan's current spin (full speed = 1, stopped = 0).
/// Assign <see cref="Smoke"/> to a <see cref="ParticleFXNode"/> to emit only while the fan is on.
/// </summary>
public class FanInteraction : NodeInteraction
{
    /// <summary>
    /// Mirrored from register <c>FanOn</c> each update (1 = on, 0 = off). Read-only for debugging.
    /// </summary>
    public float FanSpeed { get; private set; } = 0;

    public float ActualSpeed { get; set; } = 0;

    /// <summary>
    /// Optional 3D sound emitter. Drop a <see cref="SoundNode"/> from the scene graph.
    /// Volume and pitch track normalized fan speed (1 at full, 0 when stopped).
    /// </summary>
    public SoundNode? FanSound { get; set; }

    /// <summary>
    /// Optional smoke FX. Drop a scene <see cref="ParticleFXNode"/> here.
    /// Particle output is stopped while FanOn is false and restarted when true.
    /// Prefer Wait scene-begin mode on the FX so the fan owns playback.
    /// </summary>
    public ParticleFXNode? Smoke { get; set; }

    /// <summary>Angular speed (deg/s) treated as "full" when FanOn is true.</summary>
    private const float FullAngularSpeed = 500f;

    private bool? _smokeWasOn;

    public FanInteraction()
    {
        Name = "FanInteraction";
    }

    /// <summary>True when register FanOn is set true; missing register counts as false.</summary>
    public static bool IsFanOn => Register.GetOrDefault("FanOn", false);

    public override void UpdateInteraction(float dt)
    {
        GraphNode? owner = GetOwnerNode();
        if (owner == null) return;

        bool fanOn = IsFanOn;
        FanSpeed = fanOn ? 1f : 0f;

        Vector3 euler = owner.EulerRotation;
        euler.X += ActualSpeed * dt;
        owner.EulerRotation = euler;

        float ts = FanSpeed * FullAngularSpeed;
        ActualSpeed = ActualSpeed + (ts - ActualSpeed) * (0.8f * dt);

        UpdateFanSound();
        UpdateSmokeFx(fanOn);
    }

    private void UpdateFanSound()
    {
        if (FanSound == null)
            return;

        // 0 = stopped, 1 = full spin (FanOn and ActualSpeed reached FullAngularSpeed).
        float factor = Math.Clamp(Math.Abs(ActualSpeed) / FullAngularSpeed, 0f, 1f);

        if (factor > 0.001f)
        {
            if (!FanSound.IsSoundPlaying)
                FanSound.Play();
            FanSound.Volume = factor;
            FanSound.Pitch = factor;
        }
        else
        {
            FanSound.Volume = 0f;
            FanSound.Pitch = 0f;
        }
    }

    private void UpdateSmokeFx(bool wantOn)
    {
        if (Smoke == null)
            return;

        if (!wantOn)
        {
            // Fan off / FanOn missing: always force-stop so scene-begin or other
            // restarts cannot leave smoke running while the fan is idle.
            Smoke.Stop();
            _smokeWasOn = false;
            return;
        }

        if (_smokeWasOn == true)
            return;

        _smokeWasOn = true;
        Smoke.Begin();
    }
}
